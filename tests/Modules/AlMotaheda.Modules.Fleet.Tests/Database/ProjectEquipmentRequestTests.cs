using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// Equipment requests on SQL Server (16-project-equipment.md §8): the site engineer asks for a company machine, a new
/// company machine or a rental on a work item; the Executive Manager approves, returns or rejects; only an approval creates the
/// stay (and the agreement), so a pending or rejected request never shows as equipment on site nor as cost. Dates are
/// relative to today because a request may not start more than 30 days back.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ProjectEquipmentRequestTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));

    private static string Day(int offset) => Today.AddDays(offset).ToString("yyyy-MM-dd");

    [DatabaseFact]
    public async Task An_engineer_asks_for_a_company_machine_and_only_the_managers_approval_puts_it_on_site_with_its_fuel_estimate()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var excavator = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-801"));

        // The engineer could never send the machine directly; now they ask for it.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.AssignAsync(cast.Engineer, cast.ProjectA, excavator.Id(), Day(-1))).StatusCode);
        var body = CompanyBody(excavator.Id(), concrete, Day(-1));
        var request = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), body);
        Assert.Equal(("Submitted", "CompanyEquipment"), (request.GetProperty("status").GetString(), request.GetProperty("kind").GetString()));
        Assert.StartsWith("ER-", request.GetProperty("number").GetString());

        // A resent form returns the same request.
        var again = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer, body);
        Assert.Equal((HttpStatusCode.OK, request.Id()), (again.StatusCode, (await Json(again)).Id()));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentRequests.CountAsync()));

        // Pending: nothing on site, nothing assigned, and the machine can't be asked for twice over the same days.
        Assert.Empty(await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentAssignments.CountAsync()));
        var twice = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer, CompanyBody(excavator.Id(), concrete, Day(0)));
        Assert.Equal((HttpStatusCode.Conflict, "equipment_requested"), (twice.StatusCode, await CodeOf(twice)));

        // The project's manager is told (the Executive decides); another project's manager is not.
        await WaitForNoticeAsync(api, cast.Manager, "EquipmentRequestSubmitted");
        await WaitForNoticeAsync(api, cast.Executive, "EquipmentRequestSubmitted");
        Assert.Empty(await NoticesAsync(api, cast.OtherManager, "EquipmentRequestSubmitted"));

        // The manager sees it in the queue; another project's manager does not; the engineer can't decide.
        var queue = await Ok(await api.SendAsync(HttpMethod.Get, "/api/equipment-requests", cast.Manager));
        Assert.Equal(request.Id(), queue.GetProperty("items").EnumerateArray().Single().Id());
        Assert.Empty((await Ok(await api.SendAsync(HttpMethod.Get, "/api/equipment-requests", cast.OtherManager))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"{Requests(cast.ProjectA)}/{request.Id()}", cast.OtherManager)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Engineer, cast.ProjectA, request, "approve")).StatusCode);
        // The manager may see the queue but only the Executive Manager decides (owner, 2026-10-30).
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Manager, cast.ProjectA, request, "approve")).StatusCode);
        // A manipulated id under another project finds nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(api, cast.Executive, cast.ProjectB, request, "approve")).StatusCode);

        // Approved: started at once (its day has come), on the requested work item, with the fuel estimate.
        var approved = await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, request, "approve", "Go ahead"));
        Assert.Equal("Started", approved.GetProperty("status").GetString());
        var stay = (await api.ProjectEquipmentAsync(cast.Accountant, cast.ProjectA)).Single();
        Assert.Equal((excavator.Id(), concrete, Day(-1)), (stay.GetProperty("equipmentId").GetInt32(), stay.GetProperty("projectItem").Id(), stay.GetProperty("startDate").GetString()));
        Assert.Equal(approved.GetProperty("result").GetProperty("assignmentId").GetInt32(), stay.Id());

        // Fuel: an estimate, and "not recorded" (null, never 0) until a fuel cost exists; pending fuel is not actual.
        var fuel = stay.GetProperty("fuel");
        Assert.Equal((1_500m, JsonValueKind.Null, JsonValueKind.Null), (fuel.Money("estimated"), fuel.GetProperty("approved").ValueKind, fuel.GetProperty("pending").ValueKind));
        var cost = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, FleetApi.FuelBody(excavator.Id(), 50m, 15m, Day(0)));
        fuel = (await api.ProjectEquipmentAsync(cast.Accountant, cast.ProjectA)).Single().GetProperty("fuel");
        Assert.Equal((JsonValueKind.Null, 750m), (fuel.GetProperty("approved").ValueKind, fuel.Money("pending")));
        await api.ReviewedAsync(cast.Accountant, cast.ProjectA, cost, "approve");
        fuel = (await api.ProjectEquipmentAsync(cast.Accountant, cast.ProjectA)).Single().GetProperty("fuel");
        Assert.Equal((750m, JsonValueKind.Null, 1), (fuel.Money("approved"), fuel.GetProperty("pending").ValueKind, fuel.GetProperty("approvedCount").GetInt32()));
        // Without equipment See money the figures are not sent.
        Assert.Equal(JsonValueKind.Null, (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single().GetProperty("fuel").GetProperty("estimated").ValueKind);

        // A started request is closed for good.
        var late = await DecideAsync(api, cast.Executive, cast.ProjectA, approved, "reject", "Too late");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [DatabaseFact]
    public async Task A_rejected_request_creates_nothing_and_a_returned_one_is_corrected_and_resent()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var excavator = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-802"));

        var first = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), CompanyBody(excavator.Id(), concrete, Day(-2)));
        Assert.Equal(["note"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await DecideAsync(api, cast.Executive, cast.ProjectA, first, "reject")));
        var rejected = await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, first, "reject", "Use the small one"));
        Assert.Equal(("Rejected", "Use the small one"), (rejected.GetProperty("status").GetString(), rejected.GetProperty("decisionNote").GetString()));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentAssignments.CountAsync()));
        Assert.Empty(await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA));

        // A new request; returned for correction; only its requester corrects it; then approved.
        var second = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), CompanyBody(excavator.Id(), concrete, Day(-2)));
        var returned = await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, second, "return", "Name the operator"));
        Assert.Equal("Returned", returned.GetProperty("status").GetString());
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentAssignments.CountAsync()));
        var corrected = Body(CompanyBody(excavator.Id(), concrete, Day(-2)), ("operatorName", "Hany Wagdy"), ("rowVersion", returned.GetProperty("rowVersion").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Put, $"{Requests(cast.ProjectA)}/{second.Id()}", cast.Manager, corrected)).StatusCode);
        var resent = await Ok(await api.SendAsync(HttpMethod.Put, $"{Requests(cast.ProjectA)}/{second.Id()}", cast.Engineer, corrected));
        Assert.Equal(("Submitted", 2, "Hany Wagdy"), (resent.GetProperty("status").GetString(), resent.GetProperty("round").GetInt32(), resent.GetProperty("operatorName").GetString()));
        // A stale row version is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(api, cast.Executive, cast.ProjectA, returned, "approve")).StatusCode);
        await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, resent, "approve"));
        Assert.Equal("Hany Wagdy", (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single().GetProperty("operatorName").GetString());

        // A request can be withdrawn by its requester only while not started.
        var other = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-803"));
        var third = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), CompanyBody(other.Id(), concrete, Day(-1)));
        var cancelled = await Ok(await api.SendAsync(HttpMethod.Post, $"{Requests(cast.ProjectA)}/{third.Id()}/cancel", cast.Engineer,
            new { note = "Not needed", rowVersion = third.GetProperty("rowVersion").GetString() }));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentAssignments.CountAsync()));
    }

    [DatabaseFact]
    public async Task A_request_for_a_later_day_is_approved_and_waits_and_a_new_company_machine_is_registered_once_with_the_approvers_asset_number()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");

        var body = NewCompanyBody(concrete, Day(5));
        var request = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), body);
        // The new machine needs its asset number from the approver.
        Assert.Equal(["assetNo"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await DecideAsync(api, cast.Executive, cast.ProjectA, request, "approve")));
        var approved = await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, request, "approve", assetNo: "cm-950"));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(0, await api.FleetQueryAsync(db => db.Equipment.CountAsync()));

        // Not before its day.
        var early = await api.SendAsync(HttpMethod.Post, $"{Requests(cast.ProjectA)}/{request.Id()}/start", cast.Engineer, new { rowVersion = approved.GetProperty("rowVersion").GetString() });
        Assert.Equal((HttpStatusCode.Conflict, "request_starts_later"), (early.StatusCode, await CodeOf(early)));

        // Started on its day (moved back here, as the test can't wait five days): one register row, owned, on site.
        await api.FleetQueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE fleet.EquipmentRequest SET StartDate = {Day(0)}, ExpectedEndDate = NULL WHERE Id = {request.Id()}"));
        var current = await Ok(await api.SendAsync(HttpMethod.Get, $"{Requests(cast.ProjectA)}/{request.Id()}", cast.Engineer));
        var started = await Ok(await api.SendAsync(HttpMethod.Post, $"{Requests(cast.ProjectA)}/{request.Id()}/start", cast.Engineer, new { rowVersion = current.GetProperty("rowVersion").GetString() }));
        Assert.Equal("Started", started.GetProperty("status").GetString());
        var machine = await api.FleetQueryAsync(db => db.Equipment.SingleAsync());
        Assert.Equal(("CM-950", EquipmentOwnership.Owned, "sn-new-950"), (machine.AssetNo, machine.Ownership, machine.SerialNo)); // as typed, like the register
        Assert.Equal(machine.Id, (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single().GetProperty("equipmentId").GetInt32());

        // The same machine (same serial number) can't be asked for as new again.
        var duplicate = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer, NewCompanyBody(concrete, Day(0)));
        Assert.Equal((HttpStatusCode.Conflict, "serial_no_taken"), (duplicate.StatusCode, await CodeOf(duplicate)));
        // Nor registered directly without both Create and Approve.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/equipment", cast.Engineer, FleetApi.EquipmentBody("EX-999"))).StatusCode);
    }

    [DatabaseFact]
    public async Task An_hourly_rental_is_compared_per_hour_waits_for_the_executive_above_its_range_and_opens_one_agreement()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:PriceCheckPolicy"] = "ExecutiveApproval" });
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Nile Cranes Rental");
        var perHour = await CreatePriceItemAsync(api, cast.Executive, "Crane hire per hour", "Hour", 400m, 600m);
        var perDay = await CreatePriceItemAsync(api, cast.Executive, "Crane hire per day", "Day", 3_000m, 4_000m);

        // An hourly rate is never compared with a daily price.
        var mismatch = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer, RentalBody(lessor, concrete, perDay, 500m));
        Assert.Equal(["priceItemId"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(mismatch));
        // The billing unit, the rate and the quantity are required; hourly needs times on the same day in order.
        Assert.Equal(["rate"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            Body(RentalBody(lessor, concrete, perHour, 500m), ("rate", null)))));
        Assert.Equal(["expectedEndTime"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            Body(RentalBody(lessor, concrete, perHour, 500m), ("expectedEndDate", Day(0)), ("startTime", "16:00"), ("expectedEndTime", "08:00")))));

        // Above the range: a reason, then the Executive's case; the manager can't approve while it waits.
        Assert.Equal(["priceJustification"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            RentalBody(lessor, concrete, perHour, 700m))));
        var above = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA),
            Body(RentalBody(lessor, concrete, perHour, 700m), ("priceJustification", "Only crane free this week")));
        Assert.Equal(("AboveRange", 600m, 5_600m), (above.GetProperty("priceCheck").GetString(), above.Money("referenceMaxPrice"), above.Money("estimatedAmount")));
        var waiting = await DecideAsync(api, cast.Executive, cast.ProjectA, above, "approve", assetNo: "CR-301");
        Assert.Equal((HttpStatusCode.Conflict, "price_exception_pending"), (waiting.StatusCode, await CodeOf(waiting)));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()));

        await EnsureStatus(await DecideCaseAsync(api, cast.Executive, above.GetProperty("priceExceptionId").GetInt32(), "Accepted for this week"), HttpStatusCode.OK);
        var current = await Ok(await api.SendAsync(HttpMethod.Get, $"{Requests(cast.ProjectA)}/{above.Id()}", cast.Manager));
        var approved = await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, current, "approve", assetNo: "CR-301"));
        Assert.Equal("Started", approved.GetProperty("status").GetString());

        // One rented machine, one agreement per hour at the requested rate (approval never changes it), with times.
        var agreementId = approved.GetProperty("result").GetProperty("agreementId").GetInt32();
        var rental = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}", cast.Accountant));
        var summary = rental.GetProperty("summary");
        Assert.Equal(("Hour", 700m, 8m, "07:00", "15:00"), (summary.GetProperty("rateBasis").GetString(), summary.Money("rate"), summary.Money("agreedQuantity"),
            summary.GetProperty("startTime").GetString(), summary.GetProperty("expectedEndTime").GetString()));
        Assert.Equal(5_600m, summary.GetProperty("figures").Money("commitment"));
        var machine = await api.FleetQueryAsync(db => db.Equipment.SingleAsync());
        Assert.Equal(("CR-301", EquipmentOwnership.Rented), (machine.AssetNo, machine.Ownership));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()));
    }

    [DatabaseFact]
    public async Task Under_the_block_policy_a_rental_above_its_range_is_refused_and_a_rate_without_reference_is_marked_so()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:PriceCheckPolicy"] = "Block" });
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Delta Rental");
        var perHour = await CreatePriceItemAsync(api, cast.Executive, "Crane hire per hour", "Hour", 400m, 600m);

        var blocked = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            Body(RentalBody(lessor, concrete, perHour, 700m), ("priceJustification", "Urgent")));
        Assert.Equal((HttpStatusCode.Conflict, "price_above_range"), (blocked.StatusCode, await CodeOf(blocked)));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentRequests.CountAsync()));

        // No price item: accepted, but never silently "within range": the approver sees "no reference".
        var noReference = await CreatedAsync(api, cast.Engineer, Requests(cast.ProjectA), RentalBody(lessor, concrete, null, 700m));
        Assert.Equal("NoReference", noReference.GetProperty("priceCheck").GetString());

        // Pending and rejected requests are never cost: the project's equipment group and the item stay at zero.
        await Ok(await DecideAsync(api, cast.Executive, cast.ProjectA, noReference, "reject", "Too expensive"));
        var group = (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectA}/overview", cast.Executive)))
            .GetProperty("groups").EnumerateArray().Single(row => row.GetProperty("costGroup").GetString() == "Equipment");
        Assert.Equal((0m, 0m), (group.Money("recognized"), group.Money("committed")));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()));
    }

    private static string Requests(int projectId) => $"/api/projects/{projectId}/equipment-requests";

    private static Dictionary<string, object?> CompanyBody(int equipmentId, int projectItemId, string startDate) => new()
    {
        ["idempotencyKey"] = Guid.NewGuid(),
        ["kind"] = "CompanyEquipment",
        ["equipmentId"] = equipmentId,
        ["projectItemId"] = projectItemId,
        ["startDate"] = startDate,
        ["expectedEndDate"] = Day(10),
        ["estimatedFuelCost"] = 1_500m,
        ["notes"] = "For the raft foundation",
    };

    private static Dictionary<string, object?> NewCompanyBody(int projectItemId, string startDate) => new()
    {
        ["idempotencyKey"] = Guid.NewGuid(),
        ["kind"] = "NewCompanyEquipment",
        ["nameAr"] = "خلاطة خرسانة",
        ["nameEn"] = "Concrete mixer",
        ["category"] = "Medium",
        ["typeName"] = "Concrete mixer",
        ["serialNo"] = "sn-new-950",
        ["projectItemId"] = projectItemId,
        ["startDate"] = startDate,
        ["expectedEndDate"] = Day(30),
    };

    private static Dictionary<string, object?> RentalBody(int lessor, int projectItemId, int? priceItemId, decimal rate) => new()
    {
        ["idempotencyKey"] = Guid.NewGuid(),
        ["kind"] = "Rental",
        ["nameAr"] = "ونش برجي",
        ["nameEn"] = "Mobile crane",
        ["category"] = "Heavy",
        ["typeName"] = "Crane",
        ["serialNo"] = $"SN-CR-{Guid.NewGuid():N}"[..20],
        ["projectItemId"] = projectItemId,
        ["supplierId"] = lessor,
        ["contractNo"] = "RC-CR-77",
        ["rateBasis"] = "Hour",
        ["rate"] = rate,
        ["agreedQuantity"] = 8m,
        ["priceItemId"] = priceItemId,
        ["startDate"] = Day(0),
        ["startTime"] = "07:00",
        ["expectedEndDate"] = Day(0),
        ["expectedEndTime"] = "15:00",
    };

    private static Dictionary<string, object?> Body(object body, params (string Key, object? Value)[] changes)
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(body))!;
        foreach (var (key, value) in changes)
        {
            fields[key] = value;
        }

        return fields;
    }

    private static Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, JsonElement request, string action, string? note = null, string? assetNo = null) =>
        api.SendAsync(HttpMethod.Post, $"{Requests(projectId)}/{request.Id()}/{action}", session,
            new { note, assetNo, rowVersion = request.GetProperty("rowVersion").GetString() });

    private static async Task<int> CreatePriceItemAsync(ProjectsApi api, Session session, string nameEn, string unit, decimal min, decimal max) =>
        (await CreatedAsync(api, session, "/api/price-items", new
        {
            nameAr = $"صنف {nameEn}", nameEn, classification = "EquipmentRental", unit, minPrice = min, maxPrice = max, effectiveFrom = Day(-60),
        })).GetProperty("item").Id();

    private static async Task<HttpResponseMessage> DecideCaseAsync(ProjectsApi api, Session session, int caseId, string note)
    {
        var current = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", session));
        return await api.SendAsync(HttpMethod.Post, $"/api/price-exceptions/{caseId}/approve", session, new { note, rowVersion = current.GetProperty("rowVersion").GetString() });
    }

    private static async Task<int> CreateItemAsync(ProjectsApi api, Session session, int projectId, string nameEn)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/items", session,
            new { nameAr = $"بند {nameEn}", nameEn, category = "Concrete", unit = "M3" });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).Id();
    }

    private static async Task<JsonElement> CreatedAsync(ProjectsApi api, Session session, string path, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, path, session, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static async Task<List<JsonElement>> NoticesAsync(ProjectsApi api, Session session, string type)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/notifications?pageSize=50", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items").EnumerateArray().Where(item => item.GetProperty("type").GetString() == type).ToList();
    }

    private static async Task WaitForNoticeAsync(ProjectsApi api, Session session, string type)
    {
        var timer = Stopwatch.StartNew();
        while ((await NoticesAsync(api, session, type)).Count == 0)
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30), $"No {type} notification within 30 s.");
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }
}
