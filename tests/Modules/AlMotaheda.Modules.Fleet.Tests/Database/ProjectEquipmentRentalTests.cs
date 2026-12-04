using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// Project equipment on SQL Server (16-project-equipment.md): a machine rented for a project on a real work item, its
/// commitment, an extension, invoices, payment and return; an owned machine moving between projects; Price Control on
/// equipment costs. Illustrative figures: a concrete mixer for three days at EGP 2,000 a day.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ProjectEquipmentRentalTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_mixer_rented_for_three_days_on_reinforced_concrete_is_extended_a_day_invoiced_paid_and_returned_and_every_figure_reconciles()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var excavation = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Excavation");
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Nile Mixers Rental");
        var mixer = await api.RegisterAsync(cast.Executive, RentedMachine("MX-701", lessor));

        // N: renting needs equipment Edit; registering a new machine on the way needs Create too.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Engineer, RentalBody(mixer.Id(), lessor, concrete))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Manager, NewMachineRentalBody(lessor))).StatusCode);

        // A, C, D: rented on the project's real work item; three days at 2,000 a day commit 6,000.
        var created = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", RentalBody(mixer.Id(), lessor, concrete));
        var agreementId = created.Id();
        // The manager has no equipment See money: the rate and the figures are not sent to them.
        Assert.Equal(JsonValueKind.Null, created.GetProperty("summary").GetProperty("rate").ValueKind);
        var rental = await RentalAsync(api, cast.Accountant, cast.ProjectA, agreementId);
        var summary = rental.GetProperty("summary");
        Assert.Equal(("Day", 2_000m, "2026-01-01", "2026-01-03", 3m), (summary.GetProperty("rateBasis").GetString(), summary.Money("rate"),
            summary.GetProperty("startDate").GetString(), summary.GetProperty("expectedEndDate").GetString(), summary.Money("agreedQuantity")));
        Assert.Equal((lessor, "RC-2026-118"), (summary.GetProperty("supplierId").GetInt32(), summary.GetProperty("contractNo").GetString()));
        Assert.Equal(6_000m, summary.GetProperty("figures").Money("commitment"));
        Assert.Equal(concrete, rental.GetProperty("projectItem").Id());
        // The expected end has passed (the period is in January), yet nothing returns the machine by itself.
        Assert.Equal(("Active", "AwaitingReturn"), (summary.GetProperty("status").GetString(), summary.GetProperty("state").GetString()));

        // A work item of another project is refused by the server.
        var foreignItem = await CreateItemAsync(api, cast.OtherManager, cast.ProjectB, "Foreign concrete");
        var stay = (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single();
        Assert.Equal(HttpStatusCode.BadRequest, (await SetItemAsync(api, cast.Manager, cast.ProjectA, stay, foreignItem)).StatusCode);

        // The project's equipment list: the item, the state and the rental; money only with See money.
        Assert.Equal(("Reinforced concrete", "AwaitingReturn"), (stay.GetProperty("projectItem").GetProperty("nameEn").GetString(), stay.GetProperty("state").GetString()));
        Assert.Equal(2_000m, (await api.ProjectEquipmentAsync(cast.Executive, cast.ProjectA)).Single().GetProperty("rental").Money("rate"));
        var seenByEngineer = (await api.ProjectEquipmentAsync(cast.Engineer, cast.ProjectA)).Single().GetProperty("rental");
        Assert.Equal(JsonValueKind.Null, seenByEngineer.GetProperty("rate").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByEngineer.GetProperty("figures").ValueKind);

        // The first invoice: three days at the agreed rate, on credit, approved by the accountant: 6,000 recognized.
        var firstInvoice = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, InvoiceBody(mixer.Id(), lessor, agreementId, concrete, days: 3, "INV-1"));
        Assert.Equal(agreementId, firstInvoice.GetProperty("rentalAgreementId").GetInt32());
        firstInvoice = await api.ReviewedAsync(cast.Accountant, cast.ProjectA, firstInvoice, "approve");

        // Nothing beyond the commitment is billed without an approved extension.
        var tooMuch = await api.RecordCostAsync(cast.Manager, cast.ProjectA, InvoiceBody(mixer.Id(), lessor, agreementId, concrete, days: 1, "INV-2"));
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_commitment"), (tooMuch.StatusCode, await CodeOf(tooMuch)));
        // A rental cost of the machine must bill its agreement, and an hourly invoice can't bill a daily agreement.
        var loose = Body(InvoiceBody(mixer.Id(), lessor, agreementId, concrete, days: 1, "INV-X"), ("rentalAgreementId", null));
        Assert.Equal(["rentalAgreementId"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.RecordCostAsync(cast.Manager, cast.ProjectA, loose)));
        var hourly = Body(InvoiceBody(mixer.Id(), lessor, agreementId, concrete, days: 8, "INV-H"), ("basis", "Hour"));
        Assert.Equal(["basis"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.RecordCostAsync(cast.Manager, cast.ProjectA, hourly)));

        // E, F: a one-day extension is pending: not in the commitment; the requester can't approve it; one at a time.
        var extensionKey = Guid.NewGuid();
        await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/extensions",
            new { idempotencyKey = extensionKey, newExpectedEndDate = "2026-01-04", additionalQuantity = 1, reason = "The slab pour needed a fourth day" });
        rental = await RentalAsync(api, cast.Accountant, cast.ProjectA, agreementId);
        Assert.Equal((6_000m, 2_000m), (rental.GetProperty("summary").GetProperty("figures").Money("commitment"), rental.GetProperty("summary").GetProperty("figures").Money("pendingChanges")));
        Assert.Equal("ExtensionPending", rental.GetProperty("summary").GetProperty("state").GetString());
        var resent = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/extensions", cast.Manager,
            new { idempotencyKey = extensionKey, newExpectedEndDate = "2026-01-04", additionalQuantity = 1, reason = "The slab pour needed a fourth day" });
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        var second = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/extensions", cast.Manager,
            new { idempotencyKey = Guid.NewGuid(), newExpectedEndDate = "2026-01-05", additionalQuantity = 2, reason = "More" });
        Assert.Equal("extension_pending", await CodeOf(second));
        var extension = rental.GetProperty("changes").EnumerateArray().Single();
        var own = await DecideAsync(api, cast.Manager, cast.ProjectA, agreementId, extension, "approve");
        Assert.Equal((HttpStatusCode.Conflict, "own_record"), (own.StatusCode, await CodeOf(own)));

        rental = await Ok(await DecideAsync(api, cast.Accountant, cast.ProjectA, agreementId, extension, "approve"));
        summary = rental.GetProperty("summary");
        Assert.Equal((8_000m, 2_000m, 0m), (summary.GetProperty("figures").Money("commitment"), summary.GetProperty("figures").Money("approvedExtensions"), summary.GetProperty("figures").Money("pendingChanges")));
        Assert.Equal(("2026-01-04", "2026-01-03", 4m, 3m), (summary.GetProperty("currentExpectedEnd").GetString(), summary.GetProperty("expectedEndDate").GetString(),
            summary.Money("billableQuantity"), summary.Money("agreedQuantity")));
        var history = rental.GetProperty("changes").EnumerateArray().Single();
        Assert.Equal(("2026-01-03", "2026-01-04", "Approved"), (history.GetProperty("previousExpectedEnd").GetString(), history.GetProperty("newExpectedEnd").GetString(), history.GetProperty("status").GetString()));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentRentalChanges.CountAsync()));

        // A rejected charge never joins the commitment.
        rental = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/charges",
            new { idempotencyKey = Guid.NewGuid(), amount = 750m, reason = "Weekend standby" });
        var charge = rental.GetProperty("changes").EnumerateArray().Single(change => change.GetProperty("kind").GetString() == "Charge");
        rental = await Ok(await DecideAsync(api, cast.Accountant, cast.ProjectA, agreementId, charge, "reject", "Not in the contract"));
        Assert.Equal(8_000m, rental.GetProperty("summary").GetProperty("figures").Money("commitment"));

        // The fourth day is invoiced and approved: 8,000 recognized, all on reinforced concrete.
        var fourthDay = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, InvoiceBody(mixer.Id(), lessor, agreementId, concrete, days: 1, "INV-2"));
        fourthDay = await api.ReviewedAsync(cast.Accountant, cast.ProjectA, fourthDay, "approve");

        // G: the first invoice is paid through Finance.
        await api.PaidCostAsync(cast.Accountant, cast.ProjectA, firstInvoice);
        var figures = (await RentalAsync(api, cast.Accountant, cast.ProjectA, agreementId)).GetProperty("summary").GetProperty("figures");
        Assert.Equal((8_000m, 8_000m, 6_000m, 2_000m, 0m), (figures.Money("commitment"), figures.Money("recognized"), figures.Money("paid"),
            figures.Money("payableOutstanding"), figures.Money("remainingCommitment")));

        // J: one invoice, one cost: the items view, the Equipment group and the agreement read the same rows.
        var concreteRow = await ItemRowAsync(api, cast.Executive, cast.ProjectA, concrete);
        Assert.Equal(8_000m, concreteRow.Money("equipmentCost"));
        var group = await EquipmentGroupAsync(api, cast.Executive, cast.ProjectA);
        Assert.Equal(8_000m, group.Money("recognized"));
        Assert.Equal(6_000m, group.Money("paid"));
        Assert.Equal(0m, group.Money("committed"));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentCosts.CountAsync(cost => cost.InvoiceNo == "INV-1")));

        // K: moving an approved invoice to another item moves it; nothing is copied and the project total holds.
        var moved = await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectA}/equipment-costs/{fourthDay.Id()}/item", cast.Accountant,
            new { projectItemId = excavation, rowVersion = fourthDay.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal((6_000m, 2_000m), ((await ItemRowAsync(api, cast.Executive, cast.ProjectA, concrete)).Money("equipmentCost"), (await ItemRowAsync(api, cast.Executive, cast.ProjectA, excavation)).Money("equipmentCost")));
        Assert.Equal(8_000m, (await EquipmentGroupAsync(api, cast.Executive, cast.ProjectA)).Money("recognized"));
        Assert.Equal(2, await api.FleetQueryAsync(db => db.EquipmentCosts.CountAsync(cost => cost.RentalAgreementId == agreementId)));
        // Changing the stay's item changes the default only: the costs keep theirs.
        stay = (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single();
        Assert.Equal(HttpStatusCode.OK, (await SetItemAsync(api, cast.Manager, cast.ProjectA, stay, excavation)).StatusCode);
        Assert.Equal(6_000m, (await ItemRowAsync(api, cast.Executive, cast.ProjectA, concrete)).Money("equipmentCost"));

        // M: a pending extension blocks the return; then the return keeps the whole history and ends the stay.
        rental = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/extensions",
            new { idempotencyKey = Guid.NewGuid(), newExpectedEndDate = "2026-01-06", additionalQuantity = 2, reason = "Maybe two more days" });
        var blocked = await ReturnAsync(api, cast.Manager, cast.ProjectA, rental, "Good", null);
        Assert.Equal("extension_pending", await CodeOf(blocked));
        var pending = rental.GetProperty("changes").EnumerateArray().Single(change => change.GetProperty("status").GetString() == "Requested");
        rental = await Ok(await DecideAsync(api, cast.Accountant, cast.ProjectA, agreementId, pending, "reject", "Not needed after all"));
        Assert.Equal(["notes"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await ReturnAsync(api, cast.Manager, cast.ProjectA, rental, "Damaged", null)));
        await Ok(await ReturnAsync(api, cast.Manager, cast.ProjectA, rental, "Good", "Collected by the lessor's truck"));
        rental = await RentalAsync(api, cast.Accountant, cast.ProjectA, agreementId);
        Assert.Equal(("Returned", "Returned", "2026-01-04", "17:30:00"), (rental.GetProperty("summary").GetProperty("status").GetString(), rental.GetProperty("summary").GetProperty("state").GetString(),
            rental.GetProperty("return").GetProperty("date").GetString(), rental.GetProperty("return").GetProperty("time").GetString()));
        Assert.Equal(3, rental.GetProperty("changes").GetArrayLength());
        Assert.Equal(2, rental.GetProperty("invoices").GetArrayLength());
        Assert.Equal("2026-01-04", rental.GetProperty("assignmentEnd").GetString());
        Assert.Empty(await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA));

        // After the return: no extension, but a damage charge is still possible; the expected end never moved by itself.
        var late = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/extensions", cast.Manager,
            new { idempotencyKey = Guid.NewGuid(), newExpectedEndDate = "2026-01-09", additionalQuantity = 1, reason = "Too late" });
        Assert.Equal("invalid_status", await CodeOf(late));
        await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/charges", new { idempotencyKey = Guid.NewGuid(), amount = 400m, reason = "Scratched drum" });
        Assert.Equal(8_000m, (await EquipmentGroupAsync(api, cast.Executive, cast.ProjectA)).Money("recognized"));
    }

    [DatabaseFact]
    public async Task An_owned_machine_is_one_register_row_that_moves_between_projects_and_keeps_its_costs_and_history()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var concrete = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var excavator = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-501"));

        // B: assigned to project A for its concrete item, without copying the register row.
        var stay = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment",
            new { equipmentId = excavator.Id(), startDate = "2026-01-05", projectItemId = concrete, operatorName = "Hany Wagdy" });
        Assert.Equal(("Assigned", concrete), (stay.GetProperty("state").GetString(), stay.GetProperty("projectItem").Id()));

        // An owned machine is assigned, never rented.
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Any Lessor");
        Assert.Equal("invalid_status", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Manager, RentalBody(excavator.Id(), lessor, concrete))));

        // H: fuel and maintenance on the right machine, project and item; separate from any rental.
        var fuel = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, Body(FleetApi.FuelBody(excavator.Id(), 120m, 15m, "2026-01-10"), ("projectItemId", concrete)));
        Assert.Equal((excavator.Id(), cast.ProjectA, concrete, 1_800m), (fuel.GetProperty("equipmentId").GetInt32(), fuel.GetProperty("projectId").GetInt32(), fuel.GetProperty("projectItemId").GetInt32(), fuel.Money("amount")));
        await api.ReviewedAsync(cast.Accountant, cast.ProjectA, fuel, "approve");
        var oil = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, Body(FleetApi.LumpBody(excavator.Id(), "Maintenance", 650m), ("projectItemId", concrete)));
        await api.ReviewedAsync(cast.Accountant, cast.ProjectA, oil, "approve");
        Assert.Equal(2_450m, (await ItemRowAsync(api, cast.Executive, cast.ProjectA, concrete)).Money("equipmentCost"));

        // L: it can't be on two projects at once; once its stay ends it moves to project B.
        Assert.Equal("equipment_assigned", await CodeOf(await api.AssignAsync(cast.OtherManager, cast.ProjectB, excavator.Id(), "2026-02-01")));
        await api.EndAsync(cast.Manager, cast.ProjectA, stay, "2026-01-31");
        await api.AssignedAsync(cast.OtherManager, cast.ProjectB, excavator.Id(), "2026-02-01");

        Assert.Equal(1, await api.FleetQueryAsync(db => db.Equipment.CountAsync(machine => machine.AssetNo == "EX-501")));
        Assert.Equal(2, await api.FleetQueryAsync(db => db.EquipmentAssignments.CountAsync(assignment => assignment.EquipmentId == excavator.Id())));
        Assert.Equal(2_450m, (await ItemRowAsync(api, cast.Executive, cast.ProjectA, concrete)).Money("equipmentCost"));
        Assert.Equal(0m, (await EquipmentGroupAsync(api, cast.Executive, cast.ProjectB)).Money("recognized"));
        var details = await api.GetEquipmentAsync(cast.Executive, excavator.Id());
        Assert.Equal(2, details.GetProperty("history").GetArrayLength());
    }

    [DatabaseFact]
    public async Task An_equipment_fuel_price_above_its_range_waits_for_the_executive_in_price_control()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:PriceCheckPolicy"] = "ExecutiveApproval" });
        var cast = await api.CastAsync();
        var diesel = await CreatePriceItemAsync(api, cast.Executive, "Diesel", "Liter", 12m, 16m);
        var excavator = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-601"));
        await api.AssignedAsync(cast.Manager, cast.ProjectA, excavator.Id(), "2026-01-05");

        // I: above the range it needs a reason, then opens a case; nobody approves the cost while the case waits.
        var noReason = Body(FleetApi.FuelBody(excavator.Id(), 40m, 20m), ("priceItemId", diesel));
        Assert.Equal(["priceJustification"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await api.RecordCostAsync(cast.Manager, cast.ProjectA, noReason)));
        var above = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, Body(noReason, ("priceJustification", "Remote site, delivered by tanker")));
        Assert.Equal("AboveRange", above.GetProperty("priceCheck").GetString());
        var caseId = above.GetProperty("priceExceptionId").GetInt32();
        foreach (var reviewer in new[] { cast.Accountant, cast.Executive })
        {
            var early = await api.ReviewAsync(reviewer, cast.ProjectA, above, "approve");
            Assert.Equal((HttpStatusCode.Conflict, "price_exception_pending"), (early.StatusCode, await CodeOf(early)));
        }

        // The engineer side never decides the case; the Executive does, in Price Control. Then the accountant approves.
        Assert.NotEqual(HttpStatusCode.OK, (await DecideCaseAsync(api, cast.Executive, cast.Manager, caseId, "Mine")).StatusCode);
        await EnsureStatus(await DecideCaseAsync(api, cast.Executive, cast.Executive, caseId, "Accepted once for the remote site"), HttpStatusCode.OK);
        await api.ReviewedAsync(cast.Accountant, cast.ProjectA, await CostAsync(api, cast.Accountant, cast.ProjectA, above.Id()), "approve");

        // Within the range: no case, approved as usual.
        var within = await api.RecordedCostAsync(cast.Manager, cast.ProjectA, Body(FleetApi.FuelBody(excavator.Id(), 40m, 15m), ("priceItemId", diesel)));
        Assert.Equal(("WithinRange", JsonValueKind.Null), (within.GetProperty("priceCheck").GetString(), within.GetProperty("priceExceptionId").ValueKind));
        await api.ReviewedAsync(cast.Accountant, cast.ProjectA, within, "approve");
    }

    [DatabaseFact]
    public async Task Under_the_block_policy_an_equipment_price_above_its_range_is_refused()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:PriceCheckPolicy"] = "Block" });
        var cast = await api.CastAsync();
        var diesel = await CreatePriceItemAsync(api, cast.Executive, "Diesel", "Liter", 12m, 16m);
        var excavator = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("EX-602"));
        await api.AssignedAsync(cast.Manager, cast.ProjectA, excavator.Id(), "2026-01-05");

        var response = await api.RecordCostAsync(cast.Manager, cast.ProjectA,
            Body(FleetApi.FuelBody(excavator.Id(), 40m, 20m), ("priceItemId", diesel), ("priceJustification", "Urgent")));

        Assert.Equal((HttpStatusCode.Conflict, "price_above_range"), (response.StatusCode, await CodeOf(response)));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentCosts.CountAsync()));
    }

    [DatabaseFact]
    public async Task A_resent_rental_form_creates_one_agreement_and_a_rented_machine_leaves_only_by_its_return()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Delta Rental");

        // A new machine registered with its rental by someone with equipment Create.
        var body = NewMachineRentalBody(lessor);
        var first = await CreatedAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/equipment-rentals", body);
        var again = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Executive, body);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.Id(), (await Json(again)).Id());
        Assert.Equal((1, 1), (await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()), await api.FleetQueryAsync(db => db.Equipment.CountAsync(machine => machine.AssetNo == "MX-900"))));
        Assert.Equal("Rented", await api.FleetQueryAsync(db => db.Equipment.Where(machine => machine.AssetNo == "MX-900").Select(machine => machine.Ownership.ToString()).SingleAsync()));

        // A second agreement for the same machine while the first is active is refused, here or on another project.
        var other = Body(RentalBody(first.GetProperty("equipmentId").GetInt32(), lessor, null), ("idempotencyKey", Guid.NewGuid()));
        Assert.Equal("rental_active", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Executive, other)));

        // The stay of a rented machine ends with its return, never by hand.
        var stay = (await api.ProjectEquipmentAsync(cast.Manager, cast.ProjectA)).Single();
        var ended = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment/{stay.Id()}/end", cast.Manager,
            new { endDate = "2026-01-05", rowVersion = stay.GetProperty("rowVersion").GetString() });
        Assert.Equal("rental_active", await CodeOf(ended));

        // The engineer of the project sees the agreement but not its money, and can't extend it.
        var read = await RentalAsync(api, cast.Engineer, cast.ProjectA, first.Id());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("invoices").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("summary").GetProperty("figures").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{first.Id()}/extensions", cast.Engineer,
            new { idempotencyKey = Guid.NewGuid(), newExpectedEndDate = "2026-01-09", additionalQuantity = 1, reason = "x" })).StatusCode);
        // Another project's manager sees nothing of it.
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectA}/equipment-rentals/{first.Id()}", cast.OtherManager)).StatusCode);
    }

    private static object RentedMachine(string assetNo, int lessor) =>
        FleetApi.EquipmentBody(assetNo, "Rented", new { supplierId = lessor, rateBasis = "Day", rate = 2_000m, startDate = "2025-12-01" });

    private static Dictionary<string, object?> RentalBody(int equipmentId, int lessor, int? projectItemId) => new()
    {
        ["idempotencyKey"] = Guid.NewGuid(),
        ["equipmentId"] = equipmentId,
        ["supplierId"] = lessor,
        ["contractNo"] = "RC-2026-118",
        ["rateBasis"] = "Day",
        ["rate"] = 2_000m,
        ["startDate"] = "2026-01-01",
        ["expectedEndDate"] = "2026-01-03",
        ["agreedQuantity"] = 3m,
        ["projectItemId"] = projectItemId,
        ["operatorName"] = "Lessor's operator",
    };

    private static Dictionary<string, object?> NewMachineRentalBody(int lessor)
    {
        var body = RentalBody(0, lessor, null);
        body.Remove("equipmentId");
        body["newEquipment"] = new { assetNo = "MX-900", nameAr = "خلاطة خرسانة", nameEn = "Concrete mixer", category = "Medium", typeName = "Concrete mixer", condition = "Good" };
        return body;
    }

    private static Dictionary<string, object?> InvoiceBody(int equipmentId, int lessor, int agreementId, int projectItemId, decimal days, string invoiceNo) => new()
    {
        ["equipmentId"] = equipmentId,
        ["costDate"] = "2026-01-05",
        ["type"] = "Rental",
        ["basis"] = "Day",
        ["quantity"] = days,
        ["rate"] = 2_000m,
        ["description"] = $"Mixer rental, {days} day(s)",
        ["supplierId"] = lessor,
        ["channel"] = "Credit",
        ["invoiceNo"] = invoiceNo,
        ["projectItemId"] = projectItemId,
        ["rentalAgreementId"] = agreementId,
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

    private static async Task<int> CreatePriceItemAsync(ProjectsApi api, Session session, string nameEn, string unit, decimal min, decimal max) =>
        (await CreatedAsync(api, session, "/api/price-items", new
        {
            nameAr = $"صنف {nameEn}", nameEn, classification = "Fuel", unit, minPrice = min, maxPrice = max, effectiveFrom = "2025-12-01",
        })).GetProperty("item").Id();

    /// <summary>Decision A on a price case (approve once), with the case's current row version.</summary>
    private static async Task<HttpResponseMessage> DecideCaseAsync(ProjectsApi api, Session reader, Session session, int caseId, string note)
    {
        var current = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", reader));
        return await api.SendAsync(HttpMethod.Post, $"/api/price-exceptions/{caseId}/approve", session, new { note, rowVersion = current.GetProperty("rowVersion").GetString() });
    }

    private static async Task<int> CreateItemAsync(ProjectsApi api, Session session, int projectId, string nameEn)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/items", session,
            new { nameAr = $"بند {nameEn}", nameEn, category = "Concrete", unit = "M3" });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).Id();
    }

    [DatabaseFact]
    public async Task A_rental_a_manager_creates_directly_tells_the_executives_for_visibility_and_needs_no_approval()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var item = await CreateItemAsync(api, cast.Manager, cast.ProjectA, "Reinforced concrete");
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Nile Mixers Rental");
        var mixer = await api.RegisterAsync(cast.Executive, RentedMachine("MX-920", lessor));

        // G11: the manager creates the rental directly — 201, no Executive approval step in the way.
        await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", RentalBody(mixer.Id(), lessor, item));

        // The Executive is told, for visibility only; the manager who made it and an unrelated manager are not.
        await WaitForNoticeAsync(api, cast.Executive, NoticeTypes.EquipmentRentalCreated);
        Assert.Empty(await NoticesAsync(api, cast.Manager, NoticeTypes.EquipmentRentalCreated));
        Assert.Empty(await NoticesAsync(api, cast.OtherManager, NoticeTypes.EquipmentRentalCreated));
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

    private static Task<HttpResponseMessage> SetItemAsync(ProjectsApi api, Session session, int projectId, JsonElement stay, int? itemId) =>
        api.SendAsync(HttpMethod.Put, $"/api/projects/{projectId}/equipment/{stay.Id()}/item", session,
            new { projectItemId = itemId, rowVersion = stay.GetProperty("rowVersion").GetString() });

    private static Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, int agreementId, JsonElement change, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/changes/{change.Id()}/{action}", session,
            new { note, rowVersion = change.GetProperty("rowVersion").GetString() });

    private static Task<HttpResponseMessage> ReturnAsync(ProjectsApi api, Session session, int projectId, JsonElement rental, string condition, string? notes) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{rental.Id()}/return", session,
            new { actualReturnDate = "2026-01-04", actualReturnTime = "17:30", condition, notes, rowVersion = rental.GetProperty("rowVersion").GetString() });

    private static async Task<JsonElement> RentalAsync(ProjectsApi api, Session session, int projectId, int agreementId) =>
        await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/equipment-rentals/{agreementId}", session));

    private static async Task<JsonElement> CostAsync(ProjectsApi api, Session session, int projectId, int costId) =>
        await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/equipment-costs/{costId}", session));

    private static async Task<JsonElement> ItemRowAsync(ProjectsApi api, Session session, int projectId, int itemId) =>
        (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/items?includeInactive=true", session)))
        .GetProperty("items").EnumerateArray().Single(row => row.Id() == itemId);

    private static async Task<JsonElement> EquipmentGroupAsync(ProjectsApi api, Session session, int projectId) =>
        (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/overview", session)))
        .GetProperty("groups").EnumerateArray().Single(group => group.GetProperty("costGroup").GetString() == "Equipment");
}
