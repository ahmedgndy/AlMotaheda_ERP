using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Finance.Data.Migrations;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Finance.Tests.Database.TreasuryCustodyTests;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// S13: custody belongs to the employee, not to a project. One custody per person, funded with no project, spent on any
/// project the person works on (each line keeps its project), never overdrawn, and untouched by moving between projects
/// or deleting one. Transfers move each side once; the old per-project custodies merge into the person's.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeCustodyTests(SqlServerFixture database)
{
    private static object Transfer(object source, object destination, decimal amount, Guid? key = null) => new
    {
        amount, purpose = "CustodyAdvance", source, destination, notes = "Employee custody", reference = "REF-E", idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
    };

    private static object Custody(int accountId) => new { kind = "Custody", accountId };

    private static readonly object Cash = new { kind = "Treasury", treasuryAccount = "Cash" };

    private static async Task<JsonElement> RequestedAsync(ProjectsApi api, Session session, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", session, body);
        await EnsureStatus(response, expected);
        return await Json(response);
    }

    private static async Task<JsonElement> DetailAsync(ProjectsApi api, Session session, int accountId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{accountId}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static Task<int> CountAsync(ProjectsApi api, string sql) =>
        api.Access.QueryAsync(db => db.Database.SqlQueryRaw<int>(sql).SingleAsync());

    /// <summary>A site expense paid from the recorder's custody.</summary>
    private static object CustodyExpense(decimal amount, string description) => new
    {
        kind = "Expense", expenseDate = "2026-01-10", category = "Lab", description, amount, channel = "Custody",
    };

    private static async Task<JsonElement> RecordAsync(ProjectsApi api, Session session, int projectId, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/expenses", session, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    [DatabaseFact]
    public async Task One_custody_per_employee_is_spent_on_any_of_their_projects_and_survives_project_changes()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (_, otherEngineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var projectA = (await api.CreateProjectAsync(executive, "EMP-A", managerId, siteEngineers: [engineerId])).Id();
        var projectB = (await api.CreateProjectAsync(executive, "EMP-B", managerId, siteEngineers: [engineerId])).Id();
        await OpenTreasuryAsync(api, executive, 1_000_000m);
        var accountantAccount = (await OpenAccountAsync(api, executive, accountant.UserId)).Id();

        // 1, 11. The employee receives custody: the Executive's own transfer needs nobody's approval, and the person's
        // custody is opened on the way, with no project.
        var funding = await RequestedAsync(api, executive, Transfer(Cash, new { kind = "Custody", accountKind = "Employee", holderUserId = engineerId }, 50_000m));
        Assert.Equal("Disbursed", funding.GetProperty("status").GetString());
        funding = await Stepped(api, engineer, funding, "receive");
        var account = funding.GetProperty("destinationAccountId").GetInt32();
        var mine = await Account(api, engineer, account);
        Assert.Equal("Employee", mine.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("referenceId").ValueKind);
        Assert.Equal(50_000m, mine.Money("posted"));

        // An older screen asking for a project custody reaches the same person's custody, never a second one.
        var legacy = await RequestedAsync(api, executive, Transfer(Cash, new { kind = "Custody", accountKind = "EngineerProject", holderUserId = engineerId, referenceId = projectB }, 1_000m));
        Assert.Equal(account, legacy.GetProperty("destinationAccountId").GetInt32());
        await Stepped(api, engineer, legacy, "receive");
        Assert.Equal(1, await CountAsync(api, $"SELECT COUNT(*) AS [Value] FROM finance.CustodyAccount WHERE HolderUserId = {engineerId} AND Status = 'Active'"));

        // 2, 3, 5. The same balance pays for Project A and Project B; each expense is the project's, each line names it.
        var onA = await RecordAsync(api, engineer, projectA, CustodyExpense(5_000m, "Site A cement"));
        var onB = await RecordAsync(api, engineer, projectB, CustodyExpense(3_000m, "Site B rebar"));
        mine = await Account(api, engineer, account);
        Assert.Equal(43_000m, mine.Money("available"));
        Assert.Equal(5_000, await CountAsync(api, $"SELECT CAST(SUM(Amount) AS int) AS [Value] FROM projects.ProjectExpense WHERE ProjectId = {projectA} AND Channel = 'Custody'"));
        Assert.Equal(3_000, await CountAsync(api, $"SELECT CAST(SUM(Amount) AS int) AS [Value] FROM projects.ProjectExpense WHERE ProjectId = {projectB} AND Channel = 'Custody'"));
        var statement = await DetailAsync(api, engineer, account);
        var lines = statement.GetProperty("movements").EnumerateArray().ToList();
        Assert.Contains(lines, line => line.GetProperty("sourceId").GetInt32() == onA.Id() && line.GetProperty("project").GetProperty("id").GetInt32() == projectA);
        Assert.Contains(lines, line => line.GetProperty("sourceId").GetInt32() == onB.Id() && line.GetProperty("project").GetProperty("id").GetInt32() == projectB);
        Assert.Equal(51_000m, statement.Money("received"));
        Assert.Equal(0m, statement.Money("sent"));

        // 8. Never more than the custody holds, on any project (the company's policy is Warn here).
        var over = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectB}/expenses", engineer, CustodyExpense(43_000.01m, "Too much"));
        Assert.Equal("custody_insufficient", await CodeOf(over));

        // 4. Moving off Project A keeps the custody and its history.
        await api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(
            $"UPDATE projects.ProjectMember SET EndDate = StartDate, EndedAt = SYSUTCDATETIME(), EndedBy = {executive.UserId}, EndReason = N'Moved to EMP-B' WHERE ProjectId = {projectA} AND UserId = {engineerId}"));
        Assert.Equal(43_000m, (await Account(api, engineer, account)).Money("available"));

        // 6, 7. Deleting Project A changes nothing in the custody: the balance, the account and the line naming A stay.
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectA}/delete", executive, new { reason = "Closed site", rowVersion = (string?)null }), HttpStatusCode.OK);
        mine = await Account(api, engineer, account);
        Assert.Equal("Active", mine.GetProperty("status").GetString());
        Assert.Equal(43_000m, mine.Money("available"));
        lines = (await DetailAsync(api, executive, account)).GetProperty("movements").EnumerateArray().ToList();
        Assert.Contains(lines, line => line.GetProperty("sourceId").GetInt32() == onA.Id() && line.GetProperty("project").GetProperty("code").GetString() == "EMP-A");

        // 9. A transfer out debits the employee once and credits the accountant once, at once (S14).
        var back = await RequestedAsync(api, engineer, Transfer(Custody(account), Custody(accountantAccount), 1_000m));
        Assert.Equal("Received", back.GetProperty("status").GetString());
        Assert.Equal(1, await CountAsync(api, $"SELECT COUNT(*) AS [Value] FROM projects.CustodyEntry WHERE SourceType = 'CustodyTransfer' AND SourceId = {back.Id()}"));
        Assert.Equal(1, await CountAsync(api, $"SELECT COUNT(*) AS [Value] FROM finance.CustodyMovement WHERE TransferId = {back.Id()}"));
        Assert.Equal(42_000m, (await Account(api, engineer, account)).Money("available"));
        Assert.Equal(1_000m, (await DetailAsync(api, engineer, account)).Money("sent"));

        // 10. Another employee neither sees nor draws on it.
        Assert.NotEqual(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{account}", otherEngineer)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", otherEngineer, Transfer(Custody(account), Custody(accountantAccount), 100m))).StatusCode);

        // No project custody is opened any more.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-accounts", executive,
            new { kind = "EngineerProject", holderUserId = engineerId, referenceId = projectB, parentAccountId = accountantAccount })).StatusCode);
    }

    [DatabaseFact]
    public async Task The_old_project_custodies_of_a_person_merge_into_one_without_moving_money()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var projectA = (await api.CreateProjectAsync(executive, "MRG-A", managerId, siteEngineers: [engineerId])).Id();
        var projectB = (await api.CreateProjectAsync(executive, "MRG-B", managerId, siteEngineers: [engineerId])).Id();

        // Two custodies as they were before S13: one per project, each with its own lines.
        var (first, second) = await api.Access.QueryAsync(async db =>
        {
            foreach (var project in new[] { projectA, projectB })
            {
                await db.Database.ExecuteSqlRawAsync(
                    $"INSERT INTO finance.CustodyAccount (Kind, HolderUserId, ReferenceId, NameAr, NameEn, Status, OpenedAt, OpenedBy) VALUES ('EngineerProject', {engineerId}, {project}, N'عهدة موقع', 'Site custody', 'Active', SYSUTCDATETIME(), {executive.UserId})");
                await db.Database.ExecuteSqlRawAsync(
                    $"INSERT INTO projects.CustodyEntry (ProjectId, HolderUserId, Kind, Amount, EntryDate, Method, Status, CreatedAt, CreatedBy) VALUES ({project}, {engineerId}, 'Funding', 4000, '2026-01-05', 'Cash', 'Posted', SYSUTCDATETIME(), {executive.UserId})");
            }

            // The Executive's custody as S12 ledgered it: one posted Finance movement, carried to the person ledger once.
            // (S14's migration may already have opened it: one custody per person, so it is reused.)
            await db.Database.ExecuteSqlRawAsync(
                $"IF NOT EXISTS (SELECT 1 FROM finance.CustodyAccount WHERE Kind = 'Executive' AND HolderUserId = {executive.UserId} AND Status = 'Active') INSERT INTO finance.CustodyAccount (Kind, HolderUserId, ReferenceId, NameAr, NameEn, Status, OpenedAt, OpenedBy) VALUES ('Executive', {executive.UserId}, NULL, N'عهدة المدير التنفيذي', 'Executive custody', 'Active', SYSUTCDATETIME(), {executive.UserId})");
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO finance.CustodyMovement (AccountId, EntryDate, Amount, Kind, Status, SourceType, SourceId, Reason, CreatedAt, CreatedBy) SELECT Id, '2026-01-06', 3000, 'TransferIn', 'Posted', 'CustodyTransfer', 999, N'CT-000999', SYSUTCDATETIME(), {executive.UserId} FROM finance.CustodyAccount WHERE Kind = 'Executive' AND HolderUserId = {executive.UserId}");

            var ids = await db.Database.SqlQueryRaw<int>($"SELECT Id AS [Value] FROM finance.CustodyAccount WHERE HolderUserId = {engineerId} ORDER BY Id").ToListAsync();
            return (ids[0], ids[1]);
        });

        // The migration's step, twice: the second run changes nothing.
        await api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(EmployeeCustody.MergeSql));
        await api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(EmployeeCustody.MergeSql));

        var kept = await Account(api, executive, first);
        Assert.Equal("Employee", kept.GetProperty("kind").GetString());
        Assert.Equal("Active", kept.GetProperty("status").GetString());
        Assert.Equal(8_000m, kept.Money("posted"));
        var merged = await Account(api, executive, second);
        Assert.Equal("Closed", merged.GetProperty("status").GetString());
        Assert.Contains("Merged into", merged.GetProperty("closeReason").GetString());
        Assert.Equal(2, await CountAsync(api, $"SELECT COUNT(*) AS [Value] FROM projects.CustodyEntry WHERE HolderUserId = {engineerId}"));
        Assert.Equal(8_000m, (await Account(api, engineer, first)).Money("available"));

        Assert.Equal(1, await CountAsync(api, $"SELECT COUNT(*) AS [Value] FROM projects.CustodyEntry WHERE HolderUserId = {executive.UserId} AND ProjectId IS NULL AND Kind = 'Funding' AND Amount = 3000"));
        var executives = await CountAsync(api, $"SELECT Id AS [Value] FROM finance.CustodyAccount WHERE Kind = 'Executive' AND HolderUserId = {executive.UserId}");
        Assert.Equal(3_000m, (await Account(api, executive, executives)).Money("posted"));
    }
}
