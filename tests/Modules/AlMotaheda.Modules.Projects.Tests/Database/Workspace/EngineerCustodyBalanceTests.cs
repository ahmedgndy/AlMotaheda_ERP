using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.Workspace;

/// <summary>
/// The engineer's own custody balance (decision P5b): an expense paid from custody is reserved out of the available
/// balance when it is recorded, a rejection puts it back exactly once, an approval makes it final without a second
/// deduction. The figures come from the custody ledger, read by the engineer on their own home page.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EngineerCustodyBalanceTests(SqlServerFixture database)
{
    private static Dictionary<string, object?> Expense(decimal amount) => new()
    {
        ["kind"] = "Expense",
        ["expenseDate"] = "2026-01-10",
        ["category"] = "Meals",
        ["description"] = "Lunch for the site team",
        ["amount"] = amount,
        ["channel"] = "Custody",
        ["idempotencyKey"] = Guid.NewGuid().ToString(),
    };

    private static async Task<JsonElement> OverviewAsync(ProjectsApi api, Session session)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/me/overview", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    /// <summary>The engineer's own figures on the project, as their home page shows them.</summary>
    private static async Task<JsonElement> MyCustodyAsync(ProjectsApi api, Session engineer, int projectId) =>
        (await OverviewAsync(api, engineer)).GetProperty("custody").EnumerateArray().Single(row => row.GetProperty("projectId").GetInt32() == projectId);

    private static async Task<FinancialWorkspaceApi.Team> FundedTeamAsync(ProjectsApi api, string code)
    {
        var team = await api.TeamAsync(code);
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 100_000m);
        Assert.Equal(100_000m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));
        return team;
    }

    [DatabaseFact]
    public async Task An_expense_reserves_100_of_100000_and_an_accountant_rejection_restores_it_exactly_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-001");

        var expense = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100m));
        Assert.Equal("Recorded", expense.GetProperty("status").GetString());

        var reserved = await MyCustodyAsync(api, team.Engineer, team.ProjectId);
        Assert.Equal(99_900m, reserved.Money("balance"));
        Assert.Equal(100m, reserved.Money("spentPending"));
        Assert.Equal(0m, reserved.Money("spentApproved"));
        Assert.Equal(100_000m, reserved.Money("confirmedBalance"));
        var overview = await OverviewAsync(api, team.Engineer);
        Assert.Contains(overview.GetProperty("pendingExpenses").EnumerateArray(), row => row.GetProperty("expenseId").GetInt32() == expense.Id() && row.GetProperty("status").GetString() == "Recorded");
        Assert.Contains(overview.GetProperty("recentMovements").EnumerateArray(), row => row.GetProperty("sourceId").GetInt32() == expense.Id() && row.GetProperty("pending").GetBoolean());

        await EnsureStatus(await api.ReviewAsync(team.Accountant, team.ProjectId, expense, "reject", "No receipt"), HttpStatusCode.OK);
        // A second rejection (a retry, a double tap, another reviewer) is refused and restores nothing again.
        var again = await api.ReviewAsync(team.Accountant, team.ProjectId, expense, "reject", "No receipt");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var restored = await MyCustodyAsync(api, team.Engineer, team.ProjectId);
        Assert.Equal(100_000m, restored.Money("balance"));
        Assert.Equal(0m, restored.Money("spentPending"));
        var rejected = Assert.Single((await OverviewAsync(api, team.Engineer)).GetProperty("rejectedExpenses").EnumerateArray());
        Assert.Equal(expense.Id(), rejected.GetProperty("expenseId").GetInt32());
        Assert.Equal(100m, rejected.Money("restoredAmount"));
        Assert.Equal("No receipt", rejected.GetProperty("reviewNote").GetString());

        // The record and its history are kept, rejected; nothing was written over.
        var stored = await api.QueryAsync(db => db.ProjectExpenses.AsNoTracking().SingleAsync(row => row.Id == expense.Id()));
        Assert.Equal(ExpenseStatus.Rejected, stored.Status);
        Assert.Equal(100m, stored.Amount);
        Assert.NotNull(stored.ReviewedAt);
    }

    [DatabaseFact]
    public async Task The_executive_and_a_manager_allowed_to_approve_restore_it_too()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-002");

        var first = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100m));
        await EnsureStatus(await api.ReviewAsync(team.Executive, team.ProjectId, first, "reject", "Duplicate"), HttpStatusCode.OK);
        Assert.Equal(100_000m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));

        // The project manager decides only once the Executive allows them to approve project records.
        var second = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100m));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(team.Manager, team.ProjectId, second, "reject", "Not needed")).StatusCode);
        var manager = await api.GrantAsync(team.Executive, team.Manager, "projects", "View", "Create", "Edit", "Approve", "SeeMoney");
        await EnsureStatus(await api.ReviewAsync(manager, team.ProjectId, second, "reject", "Not needed"), HttpStatusCode.OK);
        Assert.Equal(100_000m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));
    }

    [DatabaseFact]
    public async Task Nobody_else_rejects_it_or_sees_or_moves_another_engineers_custody()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-003");
        var (otherId, other) = await api.CreateSignedInUserAsync(team.Executive, "engineer");
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/members", team.Executive,
            new { userId = otherId, responsibility = "SiteEngineer" }), HttpStatusCode.Created);
        var expense = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100m));

        // Neither engineer may decide it, the recorder included.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(other, team.ProjectId, expense, "reject", "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(team.Engineer, team.ProjectId, expense, "approve")).StatusCode);

        // Each engineer sees their own custody; another holder's is not found.
        await EnsureStatus(await api.SendAsync(HttpMethod.Get, $"/api/projects/{team.ProjectId}/custody/{team.EngineerId}", team.Engineer), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{team.ProjectId}/custody/{team.EngineerId}", other)).StatusCode);
        var list = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{team.ProjectId}/custody", other));
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), row => row.GetProperty("holderUserId").GetInt32() == team.EngineerId);

        // An expense is always charged to its recorder's custody: there is no custody to name, so none can be swapped.
        var named = Expense(100m);
        named["holderUserId"] = team.EngineerId;
        await api.FundAsync(other, team.Executive, team.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await api.RecordAsync(other, team.ProjectId, named);
        Assert.Equal(99_900m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));
    }

    [DatabaseFact]
    public async Task An_approval_makes_the_reserved_amount_final_without_a_second_deduction()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-004");
        var expense = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100m));

        var approved = await api.ApproveAsync(team.Accountant, team.ProjectId, expense);
        Assert.Equal(HttpStatusCode.Conflict, (await api.ReviewAsync(team.Executive, team.ProjectId, approved, "approve")).StatusCode);
        // Once approved, a normal rejection can't change its history.
        Assert.Equal(HttpStatusCode.Conflict, (await api.ReviewAsync(team.Executive, team.ProjectId, approved, "reject", "Too late")).StatusCode);

        var final = await MyCustodyAsync(api, team.Engineer, team.ProjectId);
        Assert.Equal(99_900m, final.Money("balance"));
        Assert.Equal(99_900m, final.Money("confirmedBalance"));
        Assert.Equal(100m, final.Money("spentApproved"));
        Assert.Equal(0m, final.Money("spentPending"));
    }

    [DatabaseFact]
    public async Task A_refused_or_invalid_submission_leaves_the_balance_as_it_was()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:CustodyBalanceCheck"] = "Block" });
        var team = await FundedTeamAsync(api, "BDR-ECB-005");
        var path = $"/api/projects/{team.ProjectId}/expenses";

        var tooMuch = await api.SendAsync(HttpMethod.Post, path, team.Engineer, Expense(100_000.01m));
        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        Assert.Equal("custody_insufficient", await CodeOf(tooMuch));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, path, team.Engineer, Expense(0m))).StatusCode);

        Assert.Equal(0, await api.QueryAsync(db => db.ProjectExpenses.CountAsync(row => row.ProjectId == team.ProjectId)));
        Assert.Equal(100_000m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));

        // The whole custody may be spent; a cent more may not.
        await api.RecordAsync(team.Engineer, team.ProjectId, Expense(100_000m));
        Assert.Equal(0m, (await MyCustodyAsync(api, team.Engineer, team.ProjectId)).Money("balance"));
    }

    [DatabaseFact]
    public async Task An_engineer_who_leaves_the_project_keeps_the_custody_and_the_line_names_the_project()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-007");
        var expense = await api.RecordAsync(team.Engineer, team.ProjectId, Expense(3_000m));

        // S13: the Executive ends the engineer's membership (a reassignment); the custody stays the person's.
        var member = await api.QueryAsync(db => db.ProjectMembers.AsNoTracking().SingleAsync(row => row.ProjectId == team.ProjectId && row.UserId == team.EngineerId));
        var ended = await api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/members/{member.Id}/end", team.Executive,
            new { reason = "Moved to another site", rowVersion = Convert.ToBase64String(member.RowVersion) });
        await EnsureStatus(ended, HttpStatusCode.OK);

        var overview = await OverviewAsync(api, team.Engineer);
        Assert.Equal(97_000m, overview.GetProperty("personCustody").Money("balance"));
        var line = Assert.Single(overview.GetProperty("recentMovements").EnumerateArray(), row => row.GetProperty("sourceId").GetInt32() == expense.Id() && row.GetProperty("sourceType").GetString() == "ProjectExpense");
        Assert.Equal(team.ProjectId, line.GetProperty("projectId").GetInt32());
        Assert.Equal("BDR-ECB-007", line.GetProperty("projectCode").GetString());
    }

    [DatabaseFact]
    public async Task Movements_on_the_same_date_come_newest_first_with_the_time_they_were_recorded()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await FundedTeamAsync(api, "BDR-ECB-006");

        var ids = new List<int>();
        foreach (var amount in new[] { 10m, 20m, 30m })
        {
            ids.Add((await api.RecordAsync(team.Engineer, team.ProjectId, Expense(amount))).Id());
        }

        for (var read = 0; read < 2; read++)
        {
            var sameDay = (await OverviewAsync(api, team.Engineer)).GetProperty("recentMovements").EnumerateArray()
                .Where(row => row.GetProperty("sourceType").GetString() == "ProjectExpense").ToList();
            Assert.Equal(ids.AsEnumerable().Reverse(), sameDay.Select(row => row.GetProperty("sourceId").GetInt32()));
            var times = sameDay.Select(row => row.GetProperty("recordedAt").GetDateTime()).ToList();
            Assert.All(times, time => Assert.Equal(DateTimeKind.Utc, time.Kind));
            Assert.Equal(times.OrderByDescending(time => time), times);
        }
    }
}
