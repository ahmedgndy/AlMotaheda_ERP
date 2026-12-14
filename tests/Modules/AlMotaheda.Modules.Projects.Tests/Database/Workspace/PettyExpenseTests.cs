using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.Workspace;

/// <summary>
/// Project petty expenses (مصاريف النثريات, 21-petty-expenses.md), end to end on SQL Server: every amount waits for an
/// authorized reviewer, and only an approval deducts it from the engineer's custody, once.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PettyExpenseTests(SqlServerFixture database)
{
    private static Dictionary<string, object?> PettyBody(decimal amount, string category = "Meals", string description = "Lunch for the site team", Guid? key = null) => new()
    {
        ["kind"] = "Expense",
        ["expenseDate"] = "2026-01-10",
        ["category"] = category,
        ["description"] = description,
        ["amount"] = amount,
        ["channel"] = "Custody",
        ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
    };

    private static async Task<JsonElement> PettyListAsync(ProjectsApi api, Session session, string query = "")
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/petty-expenses{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static async Task<JsonElement> FiguresAsync(ProjectsApi api, Session session, int projectId, int holderUserId) =>
        (await api.CustodyAsync(session, projectId, holderUserId)).GetProperty("custody");

    [DatabaseFact]
    public async Task Every_petty_expense_even_one_pound_waits_for_review_and_only_an_approval_deducts_it_from_the_custody_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-001");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 1_000m);

        // A client that claims the record is approved changes nothing: there is no amount below which review is skipped.
        var onePound = PettyBody(1m, "DrinkingWater", "Drinking water for the workers");
        onePound["status"] = "Approved";
        var water = await api.RecordAsync(team.Engineer, team.ProjectId, onePound);
        var meals = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(500m, "Meals", "Meals for the concrete pour team"));
        Assert.Equal("Recorded", water.GetProperty("status").GetString());
        Assert.Equal("Recorded", meals.GetProperty("status").GetString());
        Assert.Equal(0m, water.Money("recognized"));
        Assert.Equal("Custody", water.GetProperty("channel").GetString());

        // Pending: nothing is a finalized deduction (the cash is shown as spent, waiting for review).
        var pending = await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId);
        Assert.Equal(0m, pending.Money("spentApproved"));
        Assert.Equal(501m, pending.Money("spentPending"));
        Assert.Equal(1_000m, pending.Money("confirmedBalance"));

        // Rejected: counts nowhere.
        await EnsureStatus(await api.ReviewAsync(team.Accountant, team.ProjectId, meals, "reject", "No receipt for such an amount"), HttpStatusCode.OK);
        var afterReject = await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId);
        Assert.Equal(0m, afterReject.Money("spentApproved"));
        Assert.Equal(1m, afterReject.Money("spentPending"));
        Assert.Equal(1_000m, afterReject.Money("confirmedBalance"));

        // Approved: deducted once, by the exact amount; approving again (a retry, a second reviewer) is refused.
        var approved = await api.ApproveAsync(team.Accountant, team.ProjectId, water);
        Assert.Equal(1m, approved.Money("recognized"));
        var again = await api.ReviewAsync(team.Executive, team.ProjectId, water, "approve");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var retry = await api.ReviewAsync(team.Executive, team.ProjectId, approved, "approve");
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal("invalid_status", await CodeOf(retry));

        var final = await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId);
        Assert.Equal(1m, final.Money("spentApproved"));
        Assert.Equal(0m, final.Money("spentPending"));
        Assert.Equal(999m, final.Money("balance"));
        Assert.Equal(999m, final.Money("confirmedBalance"));

        // The project's cost counts it once, and the other engineer's custody is untouched.
        var summary = (await api.ListExpensesAsync(team.Executive, team.ProjectId)).GetProperty("summary");
        Assert.Equal(1m, summary.Money("expensesRecognized"));
        Assert.Equal(1, await api.QueryAsync(db => db.ProjectExpenses.CountAsync(expense => expense.ProjectId == team.ProjectId && expense.Status == ExpenseStatus.Approved)));

        // The engineer's own list: both records, what was deducted, and their figures.
        var mine = await PettyListAsync(api, team.Engineer, "?scope=mine");
        Assert.Equal(2, mine.GetProperty("totalCount").GetInt32());
        var byId = mine.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("expense").Id());
        Assert.Equal(1m, byId[water.Id()].Money("custodyDeducted"));
        Assert.Equal(0m, byId[meals.Id()].Money("custodyDeducted"));
        Assert.Equal("BDR-PET-001", byId[water.Id()].GetProperty("projectCode").GetString());
        Assert.False(byId[water.Id()].GetProperty("canReview").GetBoolean());
        var figures = mine.GetProperty("mine");
        Assert.Equal(1m, figures.Money("deductedAmount"));
        Assert.Equal(0m, figures.Money("pendingAmount"));
        Assert.Equal(1, figures.GetProperty("rejectedCount").GetInt32());
        Assert.False(mine.GetProperty("canReview").GetBoolean());
    }

    [DatabaseFact]
    public async Task A_returned_petty_expense_deducts_nothing_until_it_is_fixed_resubmitted_and_approved()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-002");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 500m);

        var recorded = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(120m, "Hospitality", "Tea and sugar for the visitors"));
        var returned = await Json(await api.ReviewAsync(team.Accountant, team.ProjectId, recorded, "return", "Write which visitors"));
        Assert.Equal("Returned", returned.GetProperty("status").GetString());
        Assert.Equal(0m, (await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId)).Money("spentApproved"));
        Assert.Equal(500m, (await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId)).Money("confirmedBalance"));

        var resubmitted = await api.SendAsync(HttpMethod.Put, $"/api/projects/{team.ProjectId}/expenses/{returned.Id()}", team.Engineer,
            EditBody(returned, new() { ["description"] = "Tea and sugar for the consultant's site visit" }));
        await EnsureStatus(resubmitted, HttpStatusCode.OK);
        var fixedRecord = await Json(resubmitted);
        Assert.Equal("Recorded", fixedRecord.GetProperty("status").GetString());

        await api.ApproveAsync(team.Executive, team.ProjectId, fixedRecord);
        var figures = await FiguresAsync(api, team.Accountant, team.ProjectId, team.EngineerId);
        Assert.Equal(120m, figures.Money("spentApproved"));
        Assert.Equal(380m, figures.Money("confirmedBalance"));
    }

    [DatabaseFact]
    public async Task Only_a_reviewer_with_projects_approve_on_the_project_decides_and_never_their_own_record()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-003");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 1_000m); // S13: custody spending needs the cash first
        var recorded = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(40m, "Consumables", "Nails and wire for the formwork"));

        // The engineer and, by default, the project manager have no projects Approve.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(team.Engineer, team.ProjectId, recorded, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(team.Manager, team.ProjectId, recorded, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/petty-expenses?scope=review", team.Engineer)).StatusCode);

        // An accountant sees it in the review queue; the Executive can't approve a petty expense they recorded.
        var queue = await PettyListAsync(api, team.Accountant, "?scope=review");
        var item = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.True(item.GetProperty("canReview").GetBoolean());
        Assert.Equal(team.EngineerId, item.GetProperty("expense").GetProperty("recorder").GetProperty("userId").GetInt32());

        // S13: the Executive's own custody holds cash (a funding to the person, no project) before they spend from it.
        await api.QueryAsync(db =>
        {
            db.CustodyEntries.Add(new CustodyEntry
            {
                HolderUserId = team.Executive.UserId, Kind = CustodyEntryKind.Funding, Amount = 1_000m, EntryDate = new DateOnly(2026, 1, 5), Method = "Cash",
                CreatedAt = DateTime.UtcNow, CreatedBy = team.Executive.UserId,
            });
            return db.SaveChangesAsync();
        });
        var executiveOwn = await api.RecordAsync(team.Executive, team.ProjectId, PettyBody(10m));
        var own = await api.ReviewAsync(team.Executive, team.ProjectId, executiveOwn, "approve");
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Equal("own_record", await CodeOf(own));
        Assert.DoesNotContain((await PettyListAsync(api, team.Executive, "?scope=review")).GetProperty("items").EnumerateArray(),
            row => row.GetProperty("expense").Id() == executiveOwn.Id());

        // A manager the Executive allows to approve may review the petty expenses of their project.
        var manager = await api.GrantAsync(team.Executive, team.Manager, "projects", "View", "Create", "Edit", "Approve", "SeeMoney");
        var approved = await api.ApproveAsync(manager, team.ProjectId, recorded);
        Assert.Equal(team.ManagerId, approved.GetProperty("reviewer").GetProperty("userId").GetInt32());
    }

    [DatabaseFact]
    public async Task An_engineer_off_the_project_can_neither_record_nor_see_its_petty_expenses()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-004");
        var (_, outsider) = await api.CreateSignedInUserAsync(team.Executive, "engineer");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 1_000m); // S13: custody spending needs the cash first
        await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(25m));

        var refused = await api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/expenses", outsider, PettyBody(25m));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(0, (await PettyListAsync(api, outsider)).GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await PettyListAsync(api, outsider, $"?projectId={team.ProjectId}")).GetProperty("totalCount").GetInt32());

        // A second engineer on the project sees only their own (no projects See money), never the first one's.
        var (secondId, second) = await api.CreateSignedInUserAsync(team.Executive, "engineer");
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/members", team.Executive,
            new { userId = secondId, responsibility = "SiteEngineer" }), HttpStatusCode.Created);
        Assert.Equal(0, (await PettyListAsync(api, second)).GetProperty("totalCount").GetInt32());
    }

    [DatabaseFact]
    public async Task The_form_is_checked_on_the_server_and_a_resend_records_it_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-005");
        var path = $"/api/projects/{team.ProjectId}/expenses";

        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, path, team.Engineer, PettyBody(0m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, path, team.Engineer, PettyBody(-5m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, path, team.Engineer, PettyBody(20m, "PettyCash", "tea"))).StatusCode);
        var onCredit = PettyBody(20m);
        onCredit["channel"] = "Credit";
        var credit = await api.SendAsync(HttpMethod.Post, path, team.Engineer, onCredit);
        Assert.Equal(HttpStatusCode.BadRequest, credit.StatusCode);
        Assert.Contains("channel", (await Json(credit)).GetProperty("errors").EnumerateObject().Select(field => field.Name));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Get, "/api/petty-expenses?category=Lab", team.Engineer)).StatusCode);

        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 1_000m); // S13: custody spending needs the cash first
        var key = Guid.NewGuid();
        var first = await api.SendAsync(HttpMethod.Post, path, team.Engineer, PettyBody(35m, key: key));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var resend = await api.SendAsync(HttpMethod.Post, path, team.Engineer, PettyBody(35m, key: key));
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal((await Json(first)).Id(), (await Json(resend)).Id());
        Assert.Equal(1, await api.QueryAsync(db => db.ProjectExpenses.CountAsync(expense => expense.ProjectId == team.ProjectId)));
    }

    [DatabaseFact]
    public async Task Two_reviewers_deciding_at_once_leave_one_decision()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-006");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 1_000m); // S13: custody spending needs the cash first
        var recorded = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(60m));

        var decisions = await Task.WhenAll(
            api.ReviewAsync(team.Accountant, team.ProjectId, recorded, "approve"),
            api.ReviewAsync(team.Executive, team.ProjectId, recorded, "reject", "Duplicate of yesterday's lunch"));
        // The loser waits for the project lock and finds the record decided (409), or gives up waiting (503).
        Assert.Single(decisions, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(decisions, response => response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable);

        var status = await api.QueryAsync(db => db.ProjectExpenses.Where(expense => expense.Id == recorded.Id()).Select(expense => expense.Status).SingleAsync());
        Assert.Contains(status, new[] { ExpenseStatus.Approved, ExpenseStatus.Rejected });
    }

    [DatabaseFact]
    public async Task Under_the_block_policy_a_petty_expense_above_the_custody_is_refused()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:CustodyBalanceCheck"] = "Block" });
        var team = await api.TeamAsync("BDR-PET-007");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 100m);

        var refused = await api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/expenses", team.Engineer, PettyBody(150m));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("custody_insufficient", await CodeOf(refused));
        await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(100m));
    }

    [DatabaseFact]
    public async Task A_retry_sent_while_the_first_save_still_runs_answers_with_it_even_when_the_custody_is_now_empty()
    {
        // Engineering audit 2026-12-13: the twin of a save that spends (or returns) the whole custody waited for the
        // custody lock, then found the cash gone and answered "custody_insufficient"; the app marked the entry for
        // correction and re-entering it recorded it twice. Under the lock the twin now answers with the first.
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:CustodyBalanceCheck"] = "Block" });
        var team = await api.TeamAsync("BDR-PET-TWN");
        for (var round = 0; round < 4; round++)
        {
            await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 100m);
            var body = PettyBody(100m, key: Guid.NewGuid());
            var twins = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => api.SendAsync(HttpMethod.Post, $"/api/projects/{team.ProjectId}/expenses", team.Engineer, body)));
            Assert.All(twins, twin => Assert.True(twin.IsSuccessStatusCode, $"round {round}: {(int)twin.StatusCode}"));
            Assert.Single((await Task.WhenAll(twins.Select(Json))).Select(twin => twin.Id()).Distinct());
        }

        Assert.Equal(4, await api.QueryAsync(db => db.ProjectExpenses.CountAsync(expense => expense.ProjectId == team.ProjectId)));
        Assert.Equal(0m, await api.BalanceAsync(team.Accountant, team.ProjectId, team.EngineerId));

        for (var round = 0; round < 4; round++)
        {
            await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 50m);
            var key = Guid.NewGuid();
            var twins = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => api.ReturnAsync(team.Accountant, team.ProjectId, team.EngineerId, 50m, key)));
            Assert.All(twins, twin => Assert.True(twin.IsSuccessStatusCode, $"return round {round}: {(int)twin.StatusCode}"));
        }

        Assert.Equal(4, await api.QueryAsync(db => db.CustodyEntries.CountAsync(entry => entry.ProjectId == team.ProjectId && entry.Kind == CustodyEntryKind.Return)));
        Assert.Equal(0m, await api.BalanceAsync(team.Accountant, team.ProjectId, team.EngineerId));
    }

    [DatabaseFact]
    public async Task The_reviewers_hear_of_a_petty_expense_and_the_engineer_hears_the_decision_once_and_truly()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var team = await api.TeamAsync("BDR-PET-008");
        await api.FundAsync(team.Engineer, team.Executive, team.ProjectId, 300m);

        var water = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(50m, "DrinkingWater", "Water bottles for the site"));
        var submitted = await WaitForAsync(api, team.Accountant, "CostRecorded");
        Assert.Contains("مصروف نثريات", submitted);
        Assert.Contains("بقيمة 50 جنيه", submitted);
        Assert.Contains("BDR-PET-008", submitted);
        Assert.DoesNotContain("خصم", submitted);
        Assert.Empty(await TitlesAsync(api, team.Engineer, "CostRecorded"));

        var lunch = await api.RecordAsync(team.Engineer, team.ProjectId, PettyBody(80m));
        await api.ReviewAsync(team.Accountant, team.ProjectId, lunch, "reject", "Personal lunch");
        var rejected = await WaitForAsync(api, team.Engineer, "RecordRejected");
        Assert.Contains("Personal lunch", rejected);
        Assert.Contains("وأُعيد مبلغ 80 جنيه إلى رصيد عهدتك", rejected);

        var approved = await api.ApproveAsync(team.Accountant, team.ProjectId, water);
        var told = await WaitForAsync(api, team.Engineer, "RecordApproved");
        Assert.Contains("بقيمة 50 جنيه", told);
        Assert.Contains("وأصبح خصمه من العهدة نهائيًا", told);

        // A repeated approval changes nothing and tells nobody again; the texts never carry the custody balance.
        await api.ReviewAsync(team.Accountant, team.ProjectId, approved, "approve");
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Single(await TitlesAsync(api, team.Engineer, "RecordApproved"));
        Assert.Single(await TitlesAsync(api, team.Accountant, "CostRecorded"), title => title.Contains("50"));
        Assert.DoesNotContain(await TitlesAsync(api, team.Engineer, "RecordApproved"), title => title.Contains("250"));
    }

    private static async Task<List<string>> TitlesAsync(ProjectsApi api, Session session, string type)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/notifications?pageSize=50", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == type)
            .Select(item => item.GetProperty("titleAr").GetString()!)
            .ToList();
    }

    private static async Task<string> WaitForAsync(ProjectsApi api, Session session, string type)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if ((await TitlesAsync(api, session, type)).FirstOrDefault() is { } title)
            {
                return title;
            }

            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30), $"No {type} notification within 30 s.");
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }
}
