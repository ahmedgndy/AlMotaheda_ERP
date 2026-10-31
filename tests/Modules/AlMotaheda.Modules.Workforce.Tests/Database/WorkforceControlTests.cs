using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Workspace;
using AlMotaheda.Modules.Workforce.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Workforce.Tests.Database.WorkforceApi;

namespace AlMotaheda.Modules.Workforce.Tests.Database;

/// <summary>
/// The daily team end to end on SQL Server (03-workforce.md §8): an engineer registers a worker (one company-wide
/// identity, the Executives told), records today's team on real project items, a manager approves it, the agreed rates
/// of each day stand, the week is paid partly from the engineer's custody once, an approved day is corrected by someone
/// else, and every screen (item, statement, week, custody) reconciles.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class WorkforceControlTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task An_engineer_registers_a_worker_once_the_executive_is_told_and_another_project_reuses_the_same_person()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-REG-001");
        var otherProject = await api.CreateProjectAsync(cast, "BDR-REG-002");

        // A: name, phone, trade, agreed daily rate, for the engineer's own project.
        var registered = await api.SendAsync(HttpMethod.Post, "/api/workers", cast.Engineer, new
        {
            nameAr = "أحمد سيد", nameEn = "Ahmed Sayed", phone = "+20 100 123 4567", tradeId = Mason, dailyRate = 500m, projectId = cast.ProjectId,
        });
        await EnsureStatus(registered, HttpStatusCode.Created);
        var ahmed = (await Json(registered)).Id();

        // Without a project an engineer can't register (only a workers editor keeps a worker off every project).
        var noProject = await api.SendAsync(HttpMethod.Post, "/api/workers", cast.Engineer, new { nameAr = "س", nameEn = "Someone", tradeId = Mason });
        Assert.Equal(HttpStatusCode.BadRequest, noProject.StatusCode);

        // The same phone written another way is caught before a second identity is made; a confirmed different person is allowed.
        var duplicates = await Json(await api.SendAsync(HttpMethod.Get, "/api/workers/duplicates?phone=01001234567", cast.Engineer));
        var candidate = Assert.Single(duplicates.GetProperty("items").EnumerateArray());
        Assert.Equal((ahmed, true, "567"), (candidate.Id(), candidate.GetProperty("samePhone").GetBoolean(), candidate.GetProperty("phoneEnding").GetString()));
        var twice = await api.SendAsync(HttpMethod.Post, "/api/workers", cast.Engineer, new
        {
            nameAr = "أحمد سيد علي", nameEn = "Ahmed Sayed Ali", phone = "0020 100 123 4567", tradeId = Mason, dailyRate = 500m, projectId = cast.ProjectId,
        });
        Assert.Equal((HttpStatusCode.Conflict, "possible_duplicate"), (twice.StatusCode, await CodeOf(twice)));
        var sharedPhone = await api.SendAsync(HttpMethod.Post, "/api/workers", cast.Engineer, new
        {
            nameAr = "محمود سيد", nameEn = "Mahmoud Sayed", phone = "01001234567", tradeId = Guard, dailyRate = 400m, projectId = cast.ProjectId, confirmNotDuplicate = true,
        });
        await EnsureStatus(sharedPhone, HttpStatusCode.Created);

        // B: the Executive is told (a persistent alert row per Executive, never the engineer) and can open the worker.
        var told = await api.WithServiceAsync<WorkforceDbContext, List<int>>(db =>
            db.WorkerAlerts.Where(alert => alert.WorkerId == ahmed).Select(alert => alert.RecipientUserId).ToListAsync());
        Assert.Contains(cast.Executive.UserId, told);
        Assert.DoesNotContain(cast.EngineerId, told);
        var forExecutive = await Json(await api.SendAsync(HttpMethod.Get, $"/api/workers/{ahmed}", cast.Executive));
        Assert.Equal("Ahmed Sayed", forExecutive.GetProperty("worker").GetProperty("nameEn").GetString());

        // The agreed rate starts the history; the worker is on the engineer's project.
        var rates = await Json(await api.SendAsync(HttpMethod.Get, $"/api/workers/{ahmed}/rates", cast.Executive));
        Assert.Equal(500m, Assert.Single(rates.GetProperty("items").EnumerateArray()).Money("dailyRate"));

        // C: the same person on another project is an assignment, not a second worker; an engineer can't agree a project rate.
        var withRate = await api.SendAsync(HttpMethod.Post, $"/api/projects/{otherProject}/workers", cast.Engineer, new { workerId = ahmed, dailyRate = 900m });
        Assert.Equal(HttpStatusCode.Forbidden, withRate.StatusCode);
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{otherProject}/workers", cast.Engineer,
            new { workerId = ahmed, startDate = api.Today().AddDays(-3).Iso() }), HttpStatusCode.Created);
        var people = await api.WithServiceAsync<WorkforceDbContext, int>(db => db.Workers.CountAsync(worker => worker.NameEn.StartsWith("Ahmed")));
        Assert.Equal(1, people);
        await api.RecordApprovedSheetAsync(cast, otherProject, api.Today().AddDays(-1), Line(ahmed));
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today(), Line(ahmed));
        var account = await api.AccountAsync(cast.Executive, ahmed);
        Assert.Equal(1_000m, account.Money("approvedPay"));
    }

    [DatabaseFact]
    public async Task Todays_team_is_costed_per_worker_and_item_pending_until_a_manager_approves_and_counted_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-TEAM-001");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var excavation = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Excavation", "Excavation");
        var ahmed = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Ahmed", dailyRate: 500m);
        var omar = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Omar", dailyRate: 400m);
        var guard = await api.HireAsync(cast.Executive, cast.ProjectId, Guard, "Guard", dailyRate: 300m);
        var day = api.Today().AddDays(-1);

        // D: three workers today, each on a real item; Omar's day is split; the guard gets an approved allowance.
        var recorded = await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, day, submit: true,
            Line(ahmed, allocations: [(concrete, 1m)]),
            Line(omar, allocations: [(concrete, 0.5m), (excavation, 0.5m)]),
            Line(guard, allocations: [(excavation, 1m)], adjustments: [("Allowance", "Night", 100m, null)]));
        await EnsureStatus(recorded, HttpStatusCode.Created);
        var sheet = await Json(recorded);

        // E: the engineer who recorded it sees each worker's cost and the day's total (a preview until approval).
        var lines = sheet.LinesByWorker();
        Assert.Equal((500m, 400m, 400m), (lines[ahmed].Money("netAmount"), lines[omar].Money("netAmount"), lines[guard].Money("netAmount")));
        Assert.Equal(1_300m, sheet.GetProperty("totals").Money("netAmount"));
        Assert.True(sheet.GetProperty("payIsPreview").GetBoolean());

        // F: submitted is not approved: the manager and the Executive are told, never the engineer.
        var told = await api.WithServiceAsync<WorkforceDbContext, List<int>>(db =>
            db.SheetAlerts.Where(alert => alert.SheetId == sheet.Id()).Select(alert => alert.RecipientUserId).ToListAsync());
        Assert.Contains(cast.ManagerId, told);
        Assert.Contains(cast.Executive.UserId, told);
        Assert.DoesNotContain(cast.EngineerId, told);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ReviewAsync(cast.Engineer, cast.ProjectId, sheet, "approve")).StatusCode);

        // G: pending work is shown apart and is not payable.
        var pendingItem = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        Assert.Equal((0m, 700m, 2), (pendingItem.Money("approved"), pendingItem.Money("pending"), pendingItem.GetProperty("pendingDays").GetInt32()));
        var week = $"from={day.Iso()}&to={api.Today().Iso()}";
        var pendingWeek = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/payable?{week}", cast.Executive));
        Assert.Equal((0m, 0m, 1_300m), (pendingWeek.Money("approved"), pendingWeek.Money("outstanding"), pendingWeek.Money("waitingAmount")));

        // H: approval makes it cost and payable, exactly once, per item and per worker.
        var approved = await api.ReviewAsync(cast.Manager, cast.ProjectId, sheet, "approve");
        await EnsureStatus(approved, HttpStatusCode.OK);
        var concreteLabor = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        Assert.Equal((700m, 0m, 700m, 0m), (concreteLabor.Money("approved"), concreteLabor.Money("paid"), concreteLabor.Money("outstanding"), concreteLabor.Money("pending")));
        var byWorker = concreteLabor.GetProperty("workers").EnumerateArray().ToDictionary(worker => worker.GetProperty("workerId").GetInt32());
        Assert.Equal((500m, 200m), (byWorker[ahmed].Money("approved"), byWorker[omar].Money("approved")));
        var excavationLabor = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{excavation}/labor", cast.Executive));
        Assert.Equal(600m, excavationLabor.Money("approved"));
        var itemRow = await api.ItemRowAsync(cast.Executive, cast.ProjectId, concrete);
        Assert.Equal(700m, itemRow.Dec("laborCost"));

        var approvedWeek = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/payable?{week}", cast.Executive));
        Assert.Equal((1_300m, 1_300m, 0m), (approvedWeek.Money("approved"), approvedWeek.Money("outstanding"), approvedWeek.Money("waitingAmount")));
        var guardRow = approvedWeek.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("workerId").GetInt32() == guard);
        Assert.Equal((400m, 100m), (guardRow.Money("approved"), guardRow.Money("allowances")));

        // A rejected sheet's days are never pending nor payable.
        var other = await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, api.Today(), submit: true, Line(ahmed, allocations: [(concrete, 1m)]));
        var rejected = await api.ReviewAsync(cast.Manager, cast.ProjectId, await Json(other), "reject", "Not on site");
        await EnsureStatus(rejected, HttpStatusCode.OK);
        var afterReject = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/payable?{week}", cast.Executive));
        Assert.Equal((1_300m, 0m), (afterReject.Money("approved"), afterReject.Money("waitingAmount")));

        // Yesterday's team is offered as a start (who, trade, items), never the figures.
        var previous = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/previous-team?date={api.Today().Iso()}", cast.Engineer));
        Assert.Equal(3, previous.GetProperty("workers").GetArrayLength());
        Assert.All(previous.GetProperty("workers").EnumerateArray(), member => Assert.True(member.GetProperty("available").GetBoolean()));
    }

    [DatabaseFact]
    public async Task Each_day_keeps_its_agreed_rate_a_later_change_never_rewrites_it_and_a_day_rate_needs_a_reason()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-RATE-001");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var ahmed = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Ahmed", dailyRate: 500m);

        // Day 1 at the agreed 500.
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-3), Line(ahmed, allocations: [(concrete, 1m)]));

        // A new agreement of 600 from day 2.
        var raised = await api.SendAsync(HttpMethod.Post, $"/api/workers/{ahmed}/rates", cast.Executive, new
        {
            dailyRate = 600m, effectiveFrom = api.Today().AddDays(-2).Iso(), reason = "Raise after the first week",
        });
        await EnsureStatus(raised, HttpStatusCode.Created);
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-2), Line(ahmed, allocations: [(concrete, 1m)]));

        // Day 3 is special: 800 for this day only, with its reason; without the reason it is refused.
        var noReason = await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, api.Today().AddDays(-1), submit: true,
            new { workerId = ahmed, days = 1m, dailyRate = 800m, allocations = new[] { new { itemId = concrete, portion = 1m } } });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var special = await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, api.Today().AddDays(-1), submit: true,
            new { workerId = ahmed, days = 1m, dailyRate = 800m, rateReason = "Night pour, agreed with the manager", allocations = new[] { new { itemId = concrete, portion = 1m } } });
        await EnsureStatus(special, HttpStatusCode.Created);
        var specialSheet = await Json(special);
        var specialLine = specialSheet.LinesByWorker()[ahmed];
        Assert.True(specialLine.GetProperty("rateOverridden").GetBoolean());

        // While that day waits for review, a rate change reaching it is refused (the reviewer would approve another amount).
        var backdated = await api.SendAsync(HttpMethod.Post, $"/api/workers/{ahmed}/rates", cast.Executive, new
        {
            dailyRate = 650m, effectiveFrom = api.Today().AddDays(-3).Iso(), reason = "Back pay",
        });
        Assert.Equal(HttpStatusCode.Created, backdated.StatusCode); // the special day has its own rate, and approved days are frozen
        var other = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Other", dailyRate: 300m);
        var waiting = await api.RecordSheetAsync(cast.Engineer, cast.ProjectId, api.Today(), submit: true, Line(other));
        await EnsureStatus(waiting, HttpStatusCode.Created);
        var blocked = await api.SendAsync(HttpMethod.Post, $"/api/workers/{other}/rates", cast.Executive, new
        {
            dailyRate = 350m, effectiveFrom = api.Today().Iso(), reason = "Raise",
        });
        Assert.Equal((HttpStatusCode.Conflict, "rate_affects_submitted"), (blocked.StatusCode, await CodeOf(blocked)));

        await EnsureStatus(await api.ReviewAsync(cast.Manager, cast.ProjectId, specialSheet, "approve"), HttpStatusCode.OK);

        // I: 500 + 600 + 800 = 1,900, whatever the rates agreed since.
        var statement = await Json(await api.SendAsync(HttpMethod.Get,
            $"/api/projects/{cast.ProjectId}/labor/workers/{ahmed}/statement?from={api.Today().AddDays(-6).Iso()}&to={api.Today().Iso()}", cast.Executive));
        Assert.Equal(1_900m, statement.Money("approved"));
        Assert.Equal([500m, 600m, 800m], statement.GetProperty("days").EnumerateArray().Select(day => day.Money("net")));
        var item = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        Assert.Equal(1_900m, item.GetProperty("workers").EnumerateArray().Single(worker => worker.GetProperty("workerId").GetInt32() == ahmed).Money("approved"));
    }

    [DatabaseFact]
    public async Task A_partial_cash_payment_from_custody_leaves_the_rest_owed_and_moves_the_cash_exactly_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-PART-001");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var worker = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Hassan", dailyRate: 120m);
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-1), Line(worker, allocations: [(concrete, 1m)]));
        await api.FundAsync(cast.Engineer, cast.Accountant, cast.ProjectId, 1_000m);

        // J, K, L: 100 of 120 now, from the engineer's custody; the form is sent twice.
        var key = Guid.NewGuid();
        var body = new
        {
            periodFrom = api.Today().AddDays(-6).Iso(), periodTo = api.Today().Iso(), paidOn = api.Today().Iso(), reference = "Hassan, partial",
            idempotencyKey = key.ToString(), lines = new[] { new { workerId = worker, amount = 100m } },
        };
        var first = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements", cast.Engineer, body);
        await EnsureStatus(first, HttpStatusCode.Created);
        var retry = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements", cast.Engineer, body);
        await EnsureStatus(retry, HttpStatusCode.OK);
        var settlement = await Json(first);
        Assert.Equal(settlement.Id(), (await Json(retry)).Id());
        Assert.Equal("Pending", settlement.GetProperty("status").GetString());

        // Not paid yet: the cash is out of the custody once, the 100 is held, the worker isn't "paid".
        Assert.Equal(900m, await api.BalanceAsync(cast.Accountant, cast.ProjectId, cast.EngineerId));
        var held = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/workers/{worker}/statement", cast.Engineer));
        Assert.Equal((0m, 100m, 20m), (held.Money("paid"), held.Money("held"), held.Money("outstanding")));
        var tooMuch = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements", cast.Engineer, new
        {
            periodFrom = api.Today().AddDays(-6).Iso(), periodTo = api.Today().Iso(), paidOn = api.Today().Iso(),
            idempotencyKey = Guid.NewGuid().ToString(), lines = new[] { new { workerId = worker, amount = 50m } },
        });
        Assert.Equal("over_payment", await CodeOf(tooMuch));

        // The accountant confirms: 100 paid, 20 still owed, the custody outflow posted (one entry, never two).
        var confirmed = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements/{settlement.Id()}/confirm", cast.Accountant,
            new { rowVersion = settlement.GetProperty("rowVersion").GetString() });
        await EnsureStatus(confirmed, HttpStatusCode.OK);
        var after = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/workers/{worker}/statement", cast.Engineer));
        Assert.Equal((120m, 100m, 0m, 20m), (after.Money("approved"), after.Money("paid"), after.Money("held"), after.Money("outstanding")));
        var account = await api.AccountAsync(cast.Accountant, worker);
        Assert.Equal((120m, 100m, 20m), (account.Money("approvedPay"), account.Money("paid"), account.Money("outstanding")));
        Assert.Equal(900m, await api.BalanceAsync(cast.Accountant, cast.ProjectId, cast.EngineerId));
        var entries = await api.QueryAsync(db => db.CustodyEntries.CountAsync(entry => entry.SourceType == "PayrollSettlement" && entry.SourceId == settlement.Id()));
        Assert.Equal(1, entries);
        var item = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        Assert.Equal((120m, 100m, 20m), (item.Money("approved"), item.Money("paid"), item.Money("outstanding")));
    }

    [DatabaseFact]
    public async Task A_worker_on_two_items_and_two_projects_reconciles_and_payables_above_custody_show_the_shortfall()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-MULTI-001");
        var otherProject = await api.CreateProjectAsync(cast, "BDR-MULTI-002");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var masonry = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Masonry", "Brickwork");
        var worker = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Saber", dailyRate: 600m);
        await api.AssignAsync(cast.Executive, otherProject, worker);
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-2), Line(worker, allocations: [(concrete, 0.5m), (masonry, 0.5m)]));
        await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-1), Line(worker, allocations: [(concrete, 1m)]));
        await api.RecordApprovedSheetAsync(cast, otherProject, api.Today(), Line(worker));

        // M: the items add up to the worker's approved pay on this project; the account adds both projects once.
        var onConcrete = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        var onMasonry = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{masonry}/labor", cast.Executive));
        Assert.Equal((900m, 300m), (onConcrete.Money("approved"), onMasonry.Money("approved")));
        var statement = await Json(await api.SendAsync(HttpMethod.Get,
            $"/api/projects/{cast.ProjectId}/labor/workers/{worker}/statement?from={api.Today().AddDays(-6).Iso()}&to={api.Today().Iso()}", cast.Executive));
        Assert.Equal(1_200m, statement.Money("approved"));
        Assert.Equal(1_800m, (await api.AccountAsync(cast.Executive, worker)).Money("approvedPay"));

        // O: 1,200 owed on this project, 500 in the engineer's custody: a shortfall of 700, nothing marked paid.
        // The holder sees the balance and the shortfall with custody View (an engineer's default since decision P5b).
        await api.FundAsync(cast.Engineer, cast.Accountant, cast.ProjectId, 500m);
        var holder = await api.GrantAsync(cast.Executive, cast.Engineer, "custody", "View", "Create");
        var payable = await Json(await api.SendAsync(HttpMethod.Get,
            $"/api/projects/{cast.ProjectId}/labor/payable?from={api.Today().AddDays(-6).Iso()}&to={api.Today().Iso()}", holder));
        Assert.Equal((1_200m, 500m, 700m, 0m), (payable.Money("outstanding"), payable.Money("custodyBalance"), payable.Money("shortfall"), payable.Money("paid")));
    }

    [DatabaseFact]
    public async Task An_approved_day_is_corrected_only_by_someone_else_never_below_what_is_paid_and_the_original_is_kept()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-CORR-001");
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var worker = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Karim", dailyRate: 500m);
        var sheet = await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-1), Line(worker, allocations: [(concrete, 1m)]));
        var lineId = sheet.LinesByWorker()[worker].Id();
        await api.FundAsync(cast.Engineer, cast.Accountant, cast.ProjectId, 1_000m);
        var paid = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements", cast.Engineer, new
        {
            periodFrom = api.Today().AddDays(-6).Iso(), periodTo = api.Today().Iso(), paidOn = api.Today().Iso(),
            idempotencyKey = Guid.NewGuid().ToString(), lines = new[] { new { workerId = worker, amount = 300m } },
        });
        await EnsureStatus(paid, HttpStatusCode.Created);

        // The engineer who recorded the day asks; too low for what is already held for payment is refused at decision.
        var tooLow = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/lines/{lineId}/corrections", cast.Engineer,
            new { days = 0.5m, overtimeHours = 0m, dailyRate = 500m, reason = "Left at noon" });
        await EnsureStatus(tooLow, HttpStatusCode.Created);
        var lowCorrection = await Json(tooLow);
        var second = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/lines/{lineId}/corrections", cast.Engineer,
            new { days = 1m, overtimeHours = 2m, dailyRate = 500m, reason = "Overtime" });
        Assert.Equal("correction_pending", await CodeOf(second));
        var refused = await DecideAsync(api, cast.Manager, cast.ProjectId, lowCorrection, "approve");
        Assert.Equal("correction_below_paid", await CodeOf(refused));
        await EnsureStatus(await DecideAsync(api, cast.Manager, cast.ProjectId, lowCorrection, "reject", "Paid already"), HttpStatusCode.OK);

        // N: a correction up (two hours overtime): the requester can't decide it, the manager does.
        var asked = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/lines/{lineId}/corrections", cast.Engineer,
            new { days = 1m, overtimeHours = 2m, dailyRate = 500m, reason = "Two hours of overtime were left out" });
        await EnsureStatus(asked, HttpStatusCode.Created);
        var correction = await Json(asked);
        Assert.Equal((500m, 687.5m), (correction.Money("beforeNet"), correction.Money("net")));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Engineer, cast.ProjectId, correction, "approve")).StatusCode);
        var corrected = await DecideAsync(api, cast.Manager, cast.ProjectId, correction, "approve");
        await EnsureStatus(corrected, HttpStatusCode.OK);

        // The day, the item and the week follow; the payment and the original figures are untouched.
        var item = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", cast.Executive));
        Assert.Equal((687.5m, 0m), (item.Money("approved"), item.Money("paid")));
        var statement = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/workers/{worker}/statement", cast.Executive));
        var day = Assert.Single(statement.GetProperty("days").EnumerateArray());
        Assert.Equal((687.5m, 300m, 387.5m, 1), (day.Money("net"), day.Money("held"), day.Money("outstanding"), day.GetProperty("corrections").GetInt32()));
        var history = await api.WithServiceAsync<WorkforceDbContext, List<(string Status, decimal Before, decimal After)>>(async db =>
            (await db.LineCorrections.Where(row => row.LineId == lineId).OrderBy(row => row.Id).ToListAsync())
                .Select(row => (row.Status.ToString(), row.BeforeNet, row.Net)).ToList());
        Assert.Equal([("Rejected", 500m, 250m), ("Approved", 500m, 687.5m)], history);
        var reviewers = await api.WithServiceAsync<WorkforceDbContext, List<int>>(db =>
            db.CorrectionAlerts.Where(alert => alert.CorrectionId == correction.Id()).Select(alert => alert.RecipientUserId).ToListAsync());
        Assert.Contains(cast.ManagerId, reviewers);
        Assert.DoesNotContain(cast.EngineerId, reviewers);
    }

    [DatabaseFact]
    public async Task Outsiders_and_engineers_cant_approve_pay_or_take_another_custody()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-AUTH-001");
        var (outsiderId, outsider) = await api.CreateSignedInUserAsync(cast.Executive, "engineer");
        _ = outsiderId;
        var concrete = await api.CreateItemAsync(cast.Manager, cast.ProjectId, "Reinforced concrete", "Concrete");
        var worker = await api.HireAsync(cast.Executive, cast.ProjectId, Mason, "Tarek", dailyRate: 500m);
        var sheet = await api.RecordApprovedSheetAsync(cast, cast.ProjectId, api.Today().AddDays(-1), Line(worker, allocations: [(concrete, 1m)]));

        // P: an engineer pays only through their own custody, never a Finance request, never someone else's custody.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PayAsync(cast.Engineer, worker, 100m)).StatusCode);
        var otherCustody = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/settlements", cast.Engineer, new
        {
            periodFrom = api.Today().AddDays(-6).Iso(), periodTo = api.Today().Iso(), paidOn = api.Today().Iso(), paidByUserId = cast.ManagerId,
            idempotencyKey = Guid.NewGuid().ToString(), lines = new[] { new { workerId = worker, amount = 100m } },
        });
        Assert.Equal(HttpStatusCode.Forbidden, otherCustody.StatusCode);

        // An engineer can't set rates or decide corrections; an outsider sees neither the project's items nor its workers' days.
        var rate = await api.SendAsync(HttpMethod.Post, $"/api/workers/{worker}/rates", cast.Engineer, new { dailyRate = 900m, reason = "Mine" });
        Assert.Equal(HttpStatusCode.Forbidden, rate.StatusCode);
        var asked = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/lines/{sheet.LinesByWorker()[worker].Id()}/corrections", cast.Engineer,
            new { days = 0.5m, dailyRate = 500m, reason = "Half day" });
        var correction = await Json(asked);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Engineer, cast.ProjectId, correction, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/items/{concrete}/labor", outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/labor/workers/{worker}/statement", outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/labor/lines/{sheet.LinesByWorker()[worker].Id()}/corrections", outsider,
            new { days = 0.5m, dailyRate = 500m, reason = "Half day" })).StatusCode);

        // A worker registered by an outsider can't be put on a project they don't see.
        var hidden = await api.SendAsync(HttpMethod.Post, "/api/workers", outsider, new { nameAr = "خفي", nameEn = "Hidden", phone = "01009998887", tradeId = Mason, dailyRate = 500m, projectId = cast.ProjectId });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    private static Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, JsonElement correction, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/labor/corrections/{correction.Id()}/{action}", session,
            new { note, rowVersion = correction.GetProperty("rowVersion").GetString() });
}
