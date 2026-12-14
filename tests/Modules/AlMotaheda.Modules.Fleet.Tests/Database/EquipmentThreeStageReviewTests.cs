using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// Engineer equipment operations on SQL Server (owner requests 2026-12-14): a site engineer registers a rented
/// excavator, the machine is shared by every engineer of the project once its registration is approved (stage 1), each
/// day's operation is priced by a Price Control item ("Excavator daily rate", per Day) — an approved price, or a
/// proposal the Executive decides in the Price Control Center (stage 2) — and each operation is approved as money by an
/// Accountant or an Executive, once (stage 3). The numbers in the comments are the owner's list of required tests.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EquipmentThreeStageReviewTests(SqlServerFixture database)
{
    private static readonly Dictionary<string, string?> Policy = new() { ["Projects:PriceCheckPolicy"] = "ExecutiveApproval" };

    [DatabaseFact]
    public async Task Two_engineers_share_an_approved_excavator_and_each_day_keeps_its_engineer_and_price()
    {
        await using var api = await ProjectsApi.StartAsync(database, Policy);
        var team = await TeamAsync(api);
        var dailyRate = await DailyRateItemAsync(api, team.Executive, 900m, 1_000m);

        // The engineers pick the rate from Price Control: the item and its approved price.
        var items = await Ok(await api.SendAsync(HttpMethod.Get, "/api/equipment-rate-items?date=2026-01-10", team.EngineerA));
        var item = items.EnumerateArray().Single(candidate => candidate.Id() == dailyRate);
        Assert.Equal(("Day", 900m, 1_000m), (item.GetProperty("unit").GetString(), item.Money("minPrice"), item.Money("maxPrice")));

        // 1. Engineer A adds the owner and submits a new excavator for its registration review: never approved at once.
        var owner = (await CreatedAsync(api, team.EngineerA, "/api/equipment-owners", OwnerBody("Upper Egypt Excavators"))).Id();
        var rental = await CreatedAsync(api, team.EngineerA, $"/api/projects/{team.Project}/equipment-rentals", NewMachineRental(owner, "Excavator CAT 320", 1_000m, dailyRate));
        var agreementId = rental.Id();
        var equipmentId = rental.GetProperty("equipmentId").GetInt32();
        Assert.Equal(("Pending", "Registration"), (rental.GetProperty("summary").GetProperty("registrationStatus").GetString(),
            rental.GetProperty("summary").GetProperty("waitingFor").GetString()));

        // 11. Nobody bypasses stage 1: the engineer can't approve the registration, and the pending machine counts nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideRegistrationAsync(api, team.EngineerA, equipmentId, "approve")).StatusCode);
        var early = await Created(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-01", 1_000m));
        Assert.Equal("Registration", early.GetProperty("usage")[0].GetProperty("waitingFor").GetString());
        Assert.Equal("earlier_stage_pending", await CodeOf(await ReviewAsync(api, team.Accountant, team.Project, agreementId, early.GetProperty("usage")[0], "approve")));

        // The project manager (equipment Approve) approves the registration; a second decision is refused with who decided.
        await Ok(await DecideRegistrationAsync(api, team.Manager, equipmentId, "approve"));
        Assert.Equal("already_decided", await CodeOf(await DecideRegistrationAsync(api, team.Executive, equipmentId, "approve")));

        // 2. Engineer B finds the approved excavator on the project: one shared machine and rental, not one per engineer.
        var listed = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{team.Project}/equipment-rentals", team.EngineerB));
        Assert.Equal(equipmentId, listed.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("agreement").Id() == agreementId).GetProperty("equipmentId").GetInt32());
        Assert.Equal(1, await api.FleetQueryAsync(db => db.Equipment.CountAsync(machine => machine.NameEn == "Excavator CAT 320")));

        // 3. Engineer B records day 2 on engineer A's excavator at 900; 4. engineer A records day 3 at 900 too.
        var key = Guid.NewGuid();
        await Created(await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-02", 900m, key: key));
        var account = await Created(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-03", 900m));

        // 10. A resend of the same form creates nothing.
        Assert.Equal(HttpStatusCode.OK, (await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-02", 900m, key: key)).StatusCode);
        Assert.Equal(3, await api.FleetQueryAsync(db => db.EquipmentUsages.CountAsync(usage => usage.AgreementId == agreementId)));

        // 5. Each day keeps its own engineer, item, rate and amount; both engineers see the whole shared history.
        foreach (var engineer in new[] { team.EngineerA, team.EngineerB })
        {
            var history = (await AccountAsync(api, engineer, team.Project, agreementId)).GetProperty("usage").EnumerateArray()
                .Select(row => (row.GetProperty("workDate").GetString(), row.GetProperty("review").GetProperty("recordedBy").GetProperty("userId").GetInt32(),
                    row.Money("rate"), row.Money("amount"), row.GetProperty("priceItemId").GetInt32(), row.GetProperty("priceStatus").GetString(),
                    row.GetProperty("waitingFor").ValueKind))
                .ToArray();
            Assert.Equal(
                [
                    ("2026-01-01", team.EngineerAId, 1_000m, 1_000m, dailyRate, "Approved", JsonValueKind.Null),
                    ("2026-01-02", team.EngineerBId, 900m, 900m, dailyRate, "Approved", JsonValueKind.Null),
                    ("2026-01-03", team.EngineerAId, 900m, 900m, dailyRate, "Approved", JsonValueKind.Null),
                ],
                history);
        }

        // 11. Engineers approve no money; a manager is no financial reviewer; an engineer outside the project can't record.
        var days = account.GetProperty("usage").EnumerateArray().ToArray();
        Assert.Equal(HttpStatusCode.Forbidden, (await ReviewAsync(api, team.EngineerB, team.Project, agreementId, days[2], "approve")).StatusCode);
        Assert.Equal("financial_reviewer_required", await CodeOf(await ReviewAsync(api, team.Manager, team.Project, agreementId, days[2], "approve")));
        Assert.Equal(HttpStatusCode.NotFound, (await UsageAsync(api, team.Outsider, team.Project, agreementId, "2026-01-04", 900m)).StatusCode);

        // 9. One financial approval each, by the Accountant OR the Executive; the second reviewer is told who approved and when.
        await Ok(await ReviewAsync(api, team.Accountant, team.Project, agreementId, days[0], "approve"));
        await Ok(await ReviewAsync(api, team.Executive, team.Project, agreementId, days[1], "approve"));
        await Ok(await ReviewAsync(api, team.Accountant, team.Project, agreementId, days[2], "approve"));
        var second = await ReviewAsync(api, team.Executive, team.Project, agreementId, days[0], "approve");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var refusal = await Json(second);
        Assert.Equal("already_decided", refusal.GetProperty("code").GetString());
        Assert.Contains("(accountant)", refusal.GetProperty("title").GetString());

        // 8 and 10. The approved days reach the owner's account and the project's equipment cost exactly once.
        account = await AccountAsync(api, team.Executive, team.Project, agreementId);
        Assert.Equal(2_800m, account.GetProperty("balance").Money("rental"));
        Assert.Equal(2_800m, (await EquipmentGroupAsync(api, team.Executive, team.Project)).Money("recognized"));
        Assert.Equal(3, await api.FleetQueryAsync(db => db.EquipmentUsages.CountAsync(usage => usage.AgreementId == agreementId && usage.Status == RecordStatus.Approved
                                                                                                 && usage.PriceItemId == dailyRate)));
    }

    [DatabaseFact]
    public async Task A_rate_outside_the_approved_price_counts_only_after_the_price_control_center_approves_it()
    {
        await using var api = await ProjectsApi.StartAsync(database, Policy);
        var team = await TeamAsync(api);
        var dailyRate = await DailyRateItemAsync(api, team.Executive, 900m, 1_000m);
        var owner = (await CreatedAsync(api, team.Executive, "/api/equipment-owners", OwnerBody("Delta Excavators"))).Id();
        var agreementId = (await CreatedAsync(api, team.Executive, $"/api/projects/{team.Project}/equipment-rentals", NewMachineRental(owner, "Excavator JCB", 1_000m, dailyRate))).Id();

        // Day 1 at the approved 1,000 and day 2 at 900 (engineer B): both approved prices.
        await Created(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-05", 1_000m));
        await Created(await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-06", 900m));

        // A rate above the approved price is a proposal: it needs its reason and opens a case in the Price Control Center.
        Assert.Contains("priceReason", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-07", 1_200m)));
        var account = await Created(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-07", 1_200m, reason: "Rock breaking all day"));
        var proposal = Day(account, "2026-01-07");
        Assert.Equal(("AboveRange", "Pending", "Price", 1_200m), (proposal.GetProperty("priceCheck").GetString(), proposal.GetProperty("priceStatus").GetString(),
            proposal.GetProperty("waitingFor").GetString(), proposal.Money("amount")));
        var caseId = proposal.GetProperty("priceExceptionId").GetInt32();
        var priceCase = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", team.Executive));
        Assert.Equal(("EquipmentUsage", proposal.Id(), "Pending", "Rock breaking all day"), (priceCase.GetProperty("sourceType").GetString(),
            priceCase.GetProperty("sourceId").GetInt32(), priceCase.GetProperty("status").GetString(), priceCase.GetProperty("reason").GetString()));

        // 6. An unapproved price never becomes an approved charge: neither the Accountant nor the Executive can approve the day.
        Assert.Equal("earlier_stage_pending", await CodeOf(await ReviewAsync(api, team.Accountant, team.Project, agreementId, proposal, "approve")));
        Assert.Equal("earlier_stage_pending", await CodeOf(await ReviewAsync(api, team.Executive, team.Project, agreementId, proposal, "approve")));

        // 11. An engineer can't decide the price (Price Control is the Executive's).
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideCaseAsync(api, team.Executive, team.EngineerB, caseId, "approve", "Fine")).StatusCode);

        // The Executive rejects the price; the engineer corrects the day to the approved 1,000: the case is withdrawn, the day priced.
        await Ok(await DecideCaseAsync(api, team.Executive, team.Executive, caseId, "reject", "Use the approved daily rate"));
        var rejected = Day(await AccountAsync(api, team.EngineerA, team.Project, agreementId), "2026-01-07");
        Assert.Equal("Rejected", rejected.GetProperty("priceStatus").GetString());
        account = await Ok(await CorrectAsync(api, team.EngineerA, team.Project, agreementId, rejected, 1_000m));
        Assert.Equal(("WithinRange", "Approved", 1_000m), (Day(account, "2026-01-07").GetProperty("priceCheck").GetString(),
            Day(account, "2026-01-07").GetProperty("priceStatus").GetString(), Day(account, "2026-01-07").Money("amount")));
        Assert.Equal("Withdrawn", (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", team.Executive))).GetProperty("status").GetString());

        // A change for one day only: 1,300 approved once leaves the approved price as it was, so the next day at 1,300 is a new proposal.
        account = await Created(await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-08", 1_300m, reason: "Night shift"));
        await Ok(await DecideCaseAsync(api, team.Executive, team.Executive, Day(account, "2026-01-08").GetProperty("priceExceptionId").GetInt32(), "approve", "This night only"));
        account = await Created(await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-09", 1_300m, reason: "Night shift again"));
        Assert.Equal(("Approved", "Pending"), (Day(account, "2026-01-08").GetProperty("priceStatus").GetString(), Day(account, "2026-01-09").GetProperty("priceStatus").GetString()));

        // 7. A new approved price (1,000–1,100 from the 10th) applies from its date; the earlier days keep their rates and amounts.
        account = await Created(await UsageAsync(api, team.EngineerA, team.Project, agreementId, "2026-01-10", 1_100m, reason: "Market rate went up"));
        await Ok(await DecideCaseAsync(api, team.Executive, team.Executive, Day(account, "2026-01-10").GetProperty("priceExceptionId").GetInt32(), "approve-with-price",
            "New daily rate", new() { ["minPrice"] = 1_000m, ["maxPrice"] = 1_100m, ["effectiveFrom"] = "2026-01-10" }));
        account = await Created(await UsageAsync(api, team.EngineerB, team.Project, agreementId, "2026-01-11", 1_100m));
        Assert.Equal(("WithinRange", "Approved"), (Day(account, "2026-01-11").GetProperty("priceCheck").GetString(), Day(account, "2026-01-11").GetProperty("priceStatus").GetString()));
        var rates = (await AccountAsync(api, team.Executive, team.Project, agreementId)).GetProperty("usage").EnumerateArray()
            .Select(row => (row.GetProperty("workDate").GetString(), row.Money("rate"))).ToArray();
        Assert.Equal([("2026-01-05", 1_000m), ("2026-01-06", 900m), ("2026-01-07", 1_000m), ("2026-01-08", 1_300m), ("2026-01-09", 1_300m), ("2026-01-10", 1_100m),
            ("2026-01-11", 1_100m)], rates);
        var items = await Ok(await api.SendAsync(HttpMethod.Get, "/api/equipment-rate-items?date=2026-01-05", team.EngineerA));
        Assert.Equal(1_000m, items.EnumerateArray().Single(candidate => candidate.Id() == dailyRate).Money("maxPrice"));

        // 9 and 10. Every priced day is approved once as money; the open proposal (the 9th) still waits; the cost counts each day once.
        account = await AccountAsync(api, team.Accountant, team.Project, agreementId);
        foreach (var row in account.GetProperty("usage").EnumerateArray().Where(row => row.GetProperty("workDate").GetString() != "2026-01-09"))
        {
            await Ok(await ReviewAsync(api, team.Accountant, team.Project, agreementId, row, "approve"));
        }

        Assert.Equal("earlier_stage_pending", await CodeOf(await ReviewAsync(api, team.Accountant, team.Project, agreementId,
            Day(await AccountAsync(api, team.Accountant, team.Project, agreementId), "2026-01-09"), "approve")));
        account = await AccountAsync(api, team.Executive, team.Project, agreementId);
        Assert.Equal(6_400m, account.GetProperty("balance").Money("rental"));
        Assert.Equal(1_300m, account.GetProperty("balance").Money("pendingReview"));
        Assert.Equal(6_400m, (await EquipmentGroupAsync(api, team.Executive, team.Project)).Money("recognized"));

        // An active Executive's own day counts at once only at an approved price.
        account = await Created(await UsageAsync(api, team.Executive, team.Project, agreementId, "2026-01-12", 1_100m));
        Assert.Equal("Approved", Day(account, "2026-01-12").GetProperty("review").GetProperty("status").GetString());
        account = await Created(await UsageAsync(api, team.Executive, team.Project, agreementId, "2026-01-13", 1_500m, reason: "Emergency"));
        Assert.Equal(("Recorded", "Pending"), (Day(account, "2026-01-13").GetProperty("review").GetProperty("status").GetString(),
            Day(account, "2026-01-13").GetProperty("priceStatus").GetString()));
    }

    private sealed record Team(
        Session Executive, Session Manager, Session EngineerA, int EngineerAId, Session EngineerB, int EngineerBId, Session Outsider, Session Accountant, int Project);

    /// <summary>A project with its manager and two site engineers, an engineer of another project, and the accountant.</summary>
    private static async Task<Team> TeamAsync(ProjectsApi api)
    {
        var executive = await api.SignInExecutiveAsync();
        var (managerId, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerAId, engineerA) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (engineerBId, engineerB) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (outsiderId, outsider) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var project = await api.CreateProjectAsync(executive, $"EXC-{Guid.NewGuid().ToString("N")[..6]}", managerId, siteEngineers: [engineerAId, engineerBId]);
        await api.CreateProjectAsync(executive, $"OTH-{Guid.NewGuid().ToString("N")[..6]}", managerId, siteEngineers: [outsiderId]);
        return new Team(executive, manager, engineerA, engineerAId, engineerB, engineerBId, outsider, accountant, project.Id());
    }

    /// <summary>"Excavator daily rate", per Day, in the equipment rental category, approved from December 2025.</summary>
    private static async Task<int> DailyRateItemAsync(ProjectsApi api, Session executive, decimal min, decimal max) =>
        (await CreatedAsync(api, executive, "/api/price-items", new
        {
            nameAr = "يومية حفار", nameEn = "Excavator daily rate", categoryCode = "EquipmentRental", unit = "Day", minPrice = min, maxPrice = max, effectiveFrom = "2025-12-01",
        })).GetProperty("item").Id();

    private static object OwnerBody(string name) => new { name, contactPerson = "Mr. Hassan", phone = "01000000001", address = "Assiut", notes = (string?)null, isActive = true };

    private static object NewMachineRental(int ownerId, string name, decimal rate, int priceItemId) => new
    {
        idempotencyKey = Guid.NewGuid(), ownerId, pricingMethod = "Day", rate, priceItemId, startDate = "2026-01-01", expectedEndDate = "2026-01-31", agreedQuantity = 30m,
        newEquipment = new { nameAr = $"معدة {name}", nameEn = name, category = "Heavy", typeName = "Excavator", assetNo = $"EXC-{Guid.NewGuid().ToString("N")[..8]}" },
    };

    private static Task<HttpResponseMessage> UsageAsync(
        ProjectsApi api, Session session, int projectId, int agreementId, string workDate, decimal rate, string? reason = null, Guid? key = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/usage", session,
            new { idempotencyKey = key ?? Guid.NewGuid(), workDate, quantity = 1m, rate, priceReason = reason, notes = "Excavation, zone B" });

    private static Task<HttpResponseMessage> CorrectAsync(ProjectsApi api, Session session, int projectId, int agreementId, JsonElement day, decimal rate) =>
        api.SendAsync(HttpMethod.Put, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/usage/{day.Id()}", session,
            new
            {
                workDate = day.GetProperty("workDate").GetString(), quantity = 1m, rate, notes = "Corrected to the approved rate",
                rowVersion = day.GetProperty("review").GetProperty("rowVersion").GetString(),
            });

    private static Task<HttpResponseMessage> ReviewAsync(ProjectsApi api, Session session, int projectId, int agreementId, JsonElement record, string action) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/usage/{record.Id()}/{action}", session,
            new { note = action is "reject" or "return" ? "Not as agreed" : null, rowVersion = record.GetProperty("review").GetProperty("rowVersion").GetString() });

    private static async Task<HttpResponseMessage> DecideRegistrationAsync(ProjectsApi api, Session session, int equipmentId, string action)
    {
        var rowVersion = await api.FleetQueryAsync(db => db.Equipment.Where(row => row.Id == equipmentId).Select(row => row.RowVersion).SingleAsync());
        return await api.SendAsync(HttpMethod.Post, $"/api/equipment/{equipmentId}/registration/{action}", session,
            new { note = (string?)null, rowVersion = Convert.ToBase64String(rowVersion) });
    }

    /// <summary>A decision on a price case in the Price Control Center, with the case's current row version (read by <paramref name="reader"/>).</summary>
    private static async Task<HttpResponseMessage> DecideCaseAsync(
        ProjectsApi api, Session reader, Session session, int caseId, string action, string note, Dictionary<string, object?>? extra = null)
    {
        var current = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", reader));
        var body = new Dictionary<string, object?> { ["note"] = note, ["rowVersion"] = current.GetProperty("rowVersion").GetString() };
        foreach (var (field, value) in extra ?? [])
        {
            body[field] = value;
        }

        return await api.SendAsync(HttpMethod.Post, $"/api/price-exceptions/{caseId}/{action}", session, body);
    }

    private static JsonElement Day(JsonElement account, string workDate) =>
        account.GetProperty("usage").EnumerateArray().Single(row => row.GetProperty("workDate").GetString() == workDate);

    private static async Task<JsonElement> AccountAsync(ProjectsApi api, Session session, int projectId, int agreementId) =>
        await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/account", session));

    private static async Task<JsonElement> EquipmentGroupAsync(ProjectsApi api, Session session, int projectId) =>
        (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/overview", session)))
        .GetProperty("groups").EnumerateArray().Single(group => group.GetProperty("costGroup").GetString() == "Equipment");

    private static async Task<JsonElement> CreatedAsync(ProjectsApi api, Session session, string path, object body) =>
        await Created(await api.SendAsync(HttpMethod.Post, path, session, body));

    private static async Task<JsonElement> Created(HttpResponseMessage response)
    {
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }
}
