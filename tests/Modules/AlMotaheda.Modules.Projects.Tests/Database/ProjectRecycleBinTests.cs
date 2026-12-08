using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Workspace;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Projects.Tests.Database;

/// <summary>
/// Deleting a project moves it to the Recycle Bin: it leaves the active lists and screens, keeps every record, and
/// comes back whole when restored within 90 days. Executive only. After 90 days an empty project is removed and one
/// with records is kept with them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ProjectRecycleBinTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task An_executive_deletes_a_project_it_leaves_the_lists_and_waits_in_the_recycle_bin()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-TEST-001");
        var other = await api.CreateProjectAsync(cast.Executive, "KEEP-001", cast.Executive.UserId);

        var detail = await api.GetProjectAsync(cast.Executive, cast.ProjectId);
        Assert.True(detail.GetProperty("can").GetProperty("delete").GetBoolean());

        var deleted = await DeleteAsync(api, cast.Executive, cast.ProjectId, "Created by mistake", detail.GetProperty("rowVersion").GetString());
        await EnsureStatus(deleted, HttpStatusCode.OK);
        var item = await Json(deleted);
        Assert.Equal("DEL-TEST-001", item.GetProperty("code").GetString());
        Assert.Equal("Created by mistake", item.GetProperty("reason").GetString());
        Assert.Equal(cast.Executive.UserId, item.GetProperty("deletedBy").GetProperty("userId").GetInt32());
        Assert.InRange(item.GetProperty("daysLeft").GetInt32(), 89, 90);
        Assert.True(item.GetProperty("canRestore").GetBoolean());

        // Gone from every active list and screen, for the Executive and for the project's own team.
        Assert.Equal(["KEEP-001"], await api.VisibleCodesAsync(cast.Executive));
        Assert.Empty(await api.VisibleCodesAsync(cast.Manager));
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}", cast.Executive)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}", cast.Manager)).StatusCode);
        // No new work on it.
        var expense = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, ExpenseBody(50m, "Custody"));
        Assert.Equal(HttpStatusCode.NotFound, expense.StatusCode);

        // Waiting in the Recycle Bin, found by name or code.
        var bin = await BinAsync(api, cast.Executive);
        var row = Assert.Single(bin);
        Assert.Equal(cast.ProjectId, row.Id());
        Assert.Single(await BinAsync(api, cast.Executive, "?search=del-test"));
        Assert.Empty(await BinAsync(api, cast.Executive, "?search=KEEP"));

        var stored = await api.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(project => project.Id == cast.ProjectId));
        Assert.Equal(cast.Executive.UserId, stored.DeletedBy);
        Assert.Equal(stored.DeletedAt!.Value.AddDays(90), stored.RetainUntil);
        Assert.Equal(other.Id(), (await api.QueryAsync(db => db.Projects.AsNoTracking().Where(project => project.DeletedAt == null).SingleAsync())).Id);
    }

    [DatabaseFact]
    public async Task Nobody_but_an_executive_deletes_restores_or_sees_the_recycle_bin()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-AUTH-001");

        // The project's own manager, with projects Edit, can't delete it; nor can the Accountant.
        var detail = await api.GetProjectAsync(cast.Manager, cast.ProjectId);
        Assert.False(detail.GetProperty("can").GetProperty("delete").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(api, cast.Manager, cast.ProjectId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(api, cast.Accountant, cast.ProjectId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/projects/recycle-bin", cast.Manager)).StatusCode);
        Assert.Null(await api.QueryAsync(db => db.Projects.AsNoTracking().Where(project => project.Id == cast.ProjectId).Select(project => project.DeletedAt).SingleAsync()));

        await EnsureStatus(await DeleteAsync(api, cast.Executive, cast.ProjectId), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Forbidden, (await RestoreAsync(api, cast.Manager, cast.ProjectId)).StatusCode);
        Assert.NotNull(await api.QueryAsync(db => db.Projects.AsNoTracking().Where(project => project.Id == cast.ProjectId).Select(project => project.DeletedAt).SingleAsync()));
    }

    [DatabaseFact]
    public async Task A_restored_project_comes_back_with_the_same_id_team_and_money_nothing_lost_or_doubled()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-MONEY-001");
        var cemex = await api.CreateSupplierAsync(cast.Executive, "Cemex");
        var invoice = await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, SupplyBody(cemex, 10m, 100m, "Credit"));
        await api.PaidAsync(cast.Accountant, cast.ProjectId, cemex, 400m, (invoice.Id(), 400m));
        var membersBefore = await MemberIdsAsync(api, cast.ProjectId);
        var balanceBefore = Assert.Single((await api.BalancesAsync(cast.Executive, cast.ProjectId)).GetProperty("items").EnumerateArray());
        var before = await CountsAsync(api, cast.ProjectId);

        await EnsureStatus(await DeleteAsync(api, cast.Executive, cast.ProjectId, "Paused"), HttpStatusCode.OK);
        // While deleted, every record is still there: nothing cascades.
        Assert.Equal(before, await CountsAsync(api, cast.ProjectId));

        var restored = await RestoreAsync(api, cast.Executive, cast.ProjectId);
        await EnsureStatus(restored, HttpStatusCode.OK);
        var project = await Json(restored);
        Assert.Equal(cast.ProjectId, project.Id());
        Assert.Equal("DEL-MONEY-001", project.GetProperty("code").GetString());

        Assert.Contains("DEL-MONEY-001", await api.VisibleCodesAsync(cast.Executive));
        Assert.Contains("DEL-MONEY-001", await api.VisibleCodesAsync(cast.Manager));
        Assert.Empty(await BinAsync(api, cast.Executive));
        Assert.Equal(membersBefore, await MemberIdsAsync(api, cast.ProjectId));
        Assert.Equal(before, await CountsAsync(api, cast.ProjectId));

        var balanceAfter = Assert.Single((await api.BalancesAsync(cast.Executive, cast.ProjectId)).GetProperty("items").EnumerateArray());
        Assert.Equal(balanceBefore.Money("paid"), balanceAfter.Money("paid"));
        Assert.Equal(balanceBefore.Money("outstanding"), balanceAfter.Money("outstanding"));
        Assert.Equal("PartiallyPaid", (await api.GetExpenseAsync(cast.Executive, cast.ProjectId, invoice.Id())).GetProperty("paymentState").GetString());

        var stored = await api.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(row => row.Id == cast.ProjectId));
        Assert.Null(stored.DeletedAt);
        Assert.Equal(cast.Executive.UserId, stored.RestoredBy);
        Assert.NotNull(stored.RestoredAt);

        // Work goes on as before.
        await api.FundAsync(cast.Engineer, cast.Executive, cast.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, ExpenseBody(50m, "Custody")), HttpStatusCode.Created);
    }

    [DatabaseFact]
    public async Task A_second_delete_or_restore_and_two_at_once_change_the_project_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var project = await api.CreateProjectAsync(executive, "DEL-RACE-001", executive.UserId);
        var id = project.Id();

        // A delete based on an old read is refused.
        var edited = await api.SendAsync(HttpMethod.Put, $"/api/projects/{id}", executive, ProjectsApi.EditBody(project, new() { ["notes"] = "changed" }));
        await EnsureStatus(edited, HttpStatusCode.OK);
        var stale = await DeleteAsync(api, executive, id, rowVersion: project.GetProperty("rowVersion").GetString());
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("concurrency_conflict", await CodeOf(stale));

        var deletes = await Task.WhenAll(DeleteAsync(api, executive, id), DeleteAsync(api, executive, id));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], deletes.Select(response => response.StatusCode).Order());
        Assert.Equal("project_deleted", await CodeOf(deletes.Single(response => response.StatusCode == HttpStatusCode.Conflict)));

        var restores = await Task.WhenAll(RestoreAsync(api, executive, id), RestoreAsync(api, executive, id));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], restores.Select(response => response.StatusCode).Order());
        Assert.Equal("project_not_deleted", await CodeOf(restores.Single(response => response.StatusCode == HttpStatusCode.Conflict)));

        Assert.Equal(1, await api.QueryAsync(db => db.Projects.CountAsync()));
        Assert.Equal(1, await api.QueryAsync(db => db.ProjectMembers.CountAsync(member => member.ProjectId == id)));
    }

    [DatabaseFact]
    public async Task A_new_project_may_take_a_deleted_code_and_the_old_one_is_then_not_restored_over_it()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var old = await api.CreateProjectAsync(executive, "DEL-CODE-001", executive.UserId);
        await EnsureStatus(await DeleteAsync(api, executive, old.Id()), HttpStatusCode.OK);

        var replacement = await api.CreateProjectAsync(executive, "DEL-CODE-001", executive.UserId);
        Assert.NotEqual(old.Id(), replacement.Id());

        var refused = await RestoreAsync(api, executive, old.Id());
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("project_code_taken", await CodeOf(refused));
        Assert.Contains("DEL-CODE-001", (await Json(refused)).GetProperty("title").GetString());
        Assert.NotNull(await api.QueryAsync(db => db.Projects.AsNoTracking().Where(project => project.Id == old.Id()).Select(project => project.DeletedAt).SingleAsync()));

        // Once the new project's code changes, the old one comes back.
        var current = await api.GetProjectAsync(executive, replacement.Id());
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, $"/api/projects/{replacement.Id()}", executive, ProjectsApi.EditBody(current, new() { ["code"] = "DEL-CODE-002" })), HttpStatusCode.OK);
        await EnsureStatus(await RestoreAsync(api, executive, old.Id()), HttpStatusCode.OK);
        Assert.Equal(["DEL-CODE-001", "DEL-CODE-002"], await api.VisibleCodesAsync(executive));
    }

    [DatabaseFact]
    public async Task After_90_days_an_empty_project_is_removed_and_one_with_records_is_kept_and_no_longer_restorable()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-HIST-001");
        await api.FundAsync(cast.Engineer, cast.Executive, cast.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, ExpenseBody(75m, "Custody"));
        var empty = await api.CreateProjectAsync(cast.Executive, "DEL-EMPTY-001", cast.Executive.UserId);
        var inUse = await api.CreateProjectAsync(cast.Executive, "DEL-INUSE-001", cast.Executive.UserId);
        var expensesBefore = await api.QueryAsync(db => db.ProjectExpenses.CountAsync(expense => expense.ProjectId == cast.ProjectId));

        await EnsureStatus(await DeleteAsync(api, cast.Executive, cast.ProjectId), HttpStatusCode.OK);
        await EnsureStatus(await DeleteAsync(api, cast.Executive, empty.Id()), HttpStatusCode.OK);
        var deletedAt = await api.QueryAsync(db => db.Projects.AsNoTracking().Where(project => project.Id == empty.Id()).Select(project => project.DeletedAt!.Value).SingleAsync());

        // Before the 90 days end nothing happens.
        Assert.Equal((0, 0), await RetentionAsync(api, deletedAt.AddDays(89)));

        Assert.Equal((1, 1), await RetentionAsync(api, deletedAt.AddDays(91)));

        // The empty project and its team list are gone.
        Assert.False(await api.QueryAsync(db => db.Projects.AnyAsync(project => project.Id == empty.Id())));
        Assert.False(await api.QueryAsync(db => db.ProjectMembers.AnyAsync(member => member.ProjectId == empty.Id())));

        // The one with an expense is kept, with the expense, and can't be restored any more.
        var kept = await api.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(project => project.Id == cast.ProjectId));
        Assert.NotNull(kept.ArchivedAt);
        Assert.Equal(expensesBefore, await api.QueryAsync(db => db.ProjectExpenses.CountAsync(expense => expense.ProjectId == cast.ProjectId)));
        Assert.True(await api.QueryAsync(db => db.ProjectMembers.AnyAsync(member => member.ProjectId == cast.ProjectId)));

        // A project in use is never touched, however old.
        var untouched = await api.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(project => project.Id == inUse.Id()));
        Assert.Null(untouched.DeletedAt);
        Assert.Null(untouched.ArchivedAt);

        // A second round changes nothing.
        Assert.Equal((0, 0), await RetentionAsync(api, deletedAt.AddDays(91)));
    }

    [DatabaseFact]
    public async Task A_project_whose_90_days_ended_is_shown_as_kept_and_its_restore_is_refused()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-OLD-001");
        await api.FundAsync(cast.Engineer, cast.Executive, cast.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, ExpenseBody(75m, "Custody"));
        await EnsureStatus(await DeleteAsync(api, cast.Executive, cast.ProjectId), HttpStatusCode.OK);

        // Its 90 days ended (moved back in time, as the clock would).
        await api.QueryAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE [projects].[Project] SET [DeletedAt] = DATEADD(day, -95, [DeletedAt]), [RetainUntil] = DATEADD(day, -95, [RetainUntil]) WHERE [Id] = {0}", cast.ProjectId));

        var row = Assert.Single(await BinAsync(api, cast.Executive));
        Assert.False(row.GetProperty("canRestore").GetBoolean());
        Assert.Equal(0, row.GetProperty("daysLeft").GetInt32());

        var refused = await RestoreAsync(api, cast.Executive, cast.ProjectId);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("retention_ended", await CodeOf(refused));

        var now = DateTime.UtcNow;
        Assert.Equal((0, 1), await RetentionAsync(api, now));
        Assert.True(Assert.Single(await BinAsync(api, cast.Executive)).GetProperty("archived").GetBoolean());
    }

    [DatabaseFact]
    public async Task The_database_finds_a_projects_records_in_any_module()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("DEL-SCAN-001");
        var empty = await api.CreateProjectAsync(cast.Executive, "DEL-SCAN-002", cast.Executive.UserId);
        await api.FundAsync(cast.Engineer, cast.Executive, cast.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, ExpenseBody(10m, "Custody"));

        await using var scope = api.Access.App.Services.CreateAsyncScope();
        var retention = scope.ServiceProvider.GetRequiredService<ProjectRetention>();
        // The expense (and what it brought with it) is a record of the project; only the team list doesn't count.
        // S13: the custody funding comes first, so its treasury row (another module) may be the first record found.
        Assert.NotNull(await retention.FirstRecordAsync(cast.ProjectId, CancellationToken.None));
        Assert.Null(await retention.FirstRecordAsync(empty.Id(), CancellationToken.None));
    }

    private static Task<HttpResponseMessage> DeleteAsync(ProjectsApi api, Session session, int projectId, string? reason = null, string? rowVersion = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/delete", session, new { reason, rowVersion });

    private static Task<HttpResponseMessage> RestoreAsync(ProjectsApi api, Session session, int projectId) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/restore", session, new { });

    private static async Task<List<JsonElement>> BinAsync(ProjectsApi api, Session session, string query = "")
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/projects/recycle-bin{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<(int Removed, int Kept)> RetentionAsync(ProjectsApi api, DateTime now)
    {
        await using var scope = api.Access.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProjectRetention>().RunAsync(now, CancellationToken.None);
    }

    private static Task<List<int>> MemberIdsAsync(ProjectsApi api, int projectId) =>
        api.QueryAsync(db => db.ProjectMembers.AsNoTracking().Where(member => member.ProjectId == projectId).OrderBy(member => member.Id).Select(member => member.Id).ToListAsync());

    /// <summary>Expenses, supplier payments, custody entries and finance ledger lines of the project, and the ledger total.</summary>
    private static Task<(int Expenses, int Payments, int Custody, int Ledger, decimal LedgerTotal)> CountsAsync(ProjectsApi api, int projectId) =>
        api.QueryAsync(async db => (
            await db.ProjectExpenses.CountAsync(expense => expense.ProjectId == projectId),
            await db.SupplierPayments.CountAsync(payment => payment.ProjectId == projectId),
            await db.CustodyEntries.CountAsync(entry => entry.ProjectId == projectId),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [finance].[LedgerEntry] WHERE [ProjectId] = {0}", projectId).SingleAsync(),
            await db.Database.SqlQueryRaw<decimal>("SELECT ISNULL(SUM([Amount]), 0) AS [Value] FROM [finance].[LedgerEntry] WHERE [ProjectId] = {0}", projectId).SingleAsync()));
}
