using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// Rented equipment billed by usage on SQL Server (owner decisions of 2026-12-12): owners apart from suppliers, the
/// rented-equipment registry, the six pricing methods with the owner's own examples, review by someone other than the
/// recorder (the Executive's entries count at once), fuel without double counting, deductions, owner payments through
/// Finance, statements and the project's equipment cost.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EquipmentOwnerAccountTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task The_owners_examples_are_priced_reviewed_fuelled_deducted_and_reach_the_statement_and_the_project_cost()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();

        // 1. Owners are a list of their own: not suppliers, names unique; adding one needs equipment Create.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/equipment-owners", cast.Manager, OwnerBody("Delta Machinery"))).StatusCode);
        var owner = (await CreatedAsync(api, cast.Executive, "/api/equipment-owners", OwnerBody("Delta Machinery"))).Id();
        Assert.Equal("owner_name_taken", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/equipment-owners", cast.Executive, OwnerBody("Delta Machinery"))));
        var suppliers = await Ok(await api.SendAsync(HttpMethod.Get, "/api/suppliers?pageSize=100", cast.Executive));
        Assert.DoesNotContain(suppliers.GetProperty("items").EnumerateArray(), supplier => supplier.GetProperty("nameEn").GetString() == "Delta Machinery");

        // 2. The registry: an internal code is made when none is given; a generic machine may work on several projects.
        var tractor = await MachineAsync(api, cast.Executive, owner, "Tractor", "Day", 250m);
        Assert.StartsWith("RNT-", tractor.GetProperty("assetNo").GetString());
        var loader = await MachineAsync(api, cast.Executive, owner, "Loader", "Hour", 1_000m);
        var excavator = await MachineAsync(api, cast.Executive, owner, "Excavator", "Day", 3_500m);
        var tanker = await MachineAsync(api, cast.Executive, owner, "Water tanker", "Trip", 300m, generic: true);

        // 3. Agreements name the owner and a pricing method; month is for old agreements only.
        var month = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals", cast.Manager, Rental(tractor.Id(), owner, "Month", 9_000m, 1));
        Assert.Contains("pricingMethod", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(month));
        var tractorRent = (await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", Rental(tractor.Id(), owner, "Day", 250m, 13))).Id();
        var loaderRent = (await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals",
            Rental(loader.Id(), owner, "Hour", 1_000m, 10, fuelIncluded: true))).Id();
        var excavatorRent = (await CreatedAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/equipment-rentals",
            Rental(excavator.Id(), owner, "Day", 3_500m, 5, charges: [new { type = "Transport", amount = 2_000m, description = "Low-bed to site" }]))).Id();
        var tankerRentA = (await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", Rental(tanker.Id(), owner, "Trip", 300m, 20))).Id();

        // 4. An identified machine has one active rental at a time; a generic one may be rented on another project too.
        Assert.Equal("rental_active", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectB}/equipment-rentals", cast.OtherManager,
            Rental(tractor.Id(), owner, "Day", 250m, 5))));
        var tankerRentB = (await CreatedAsync(api, cast.OtherManager, $"/api/projects/{cast.ProjectB}/equipment-rentals", Rental(tanker.Id(), owner, "Trip", 300m, 10))).Id();

        // 5. Usage is measured in the agreement's method: whole days, minutes 0–59, never a future date.
        Assert.Contains("quantity", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await UsageAsync(api, cast.Manager, cast.ProjectA, tractorRent, new { quantity = 1.5m })));
        Assert.Contains("minutes", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await UsageAsync(api, cast.Manager, cast.ProjectA, loaderRent, new { hours = 3, minutes = 60 })));
        Assert.Contains("workDate", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(await UsageAsync(api, cast.Manager, cast.ProjectA, tractorRent, new { quantity = 1 }, "2099-01-01")));

        // 6. Tractor: 13 days × 250 = 3,250, recorded by the manager, waiting; a manager is no financial reviewer; the accountant approves it.
        var key = Guid.NewGuid();
        var account = await Created(await UsageAsync(api, cast.Manager, cast.ProjectA, tractorRent, new { quantity = 13 }, key: key));
        var entry = account.GetProperty("usage").EnumerateArray().Single();
        Assert.Equal(("Recorded", 3_250m), (entry.GetProperty("review").GetProperty("status").GetString(), entry.Money("amount")));
        Assert.Equal(HttpStatusCode.OK, (await UsageAsync(api, cast.Manager, cast.ProjectA, tractorRent, new { quantity = 13 }, key: key)).StatusCode);
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentUsages.CountAsync(usage => usage.AgreementId == tractorRent)));
        Assert.Equal("financial_reviewer_required", await CodeOf(await ReviewAsync(api, cast.Manager, cast.ProjectA, tractorRent, "usage", entry, "approve")));
        account = await Ok(await ReviewAsync(api, cast.Accountant, cast.ProjectA, tractorRent, "usage", entry, "approve"));
        Assert.Equal(3_250m, account.GetProperty("balance").Money("rental"));

        // 7. Loader: 3 h 20 min × 1,000 an hour = 3,333.33, recorded by the Executive: counted at once.
        account = await Created(await UsageAsync(api, cast.Executive, cast.ProjectA, loaderRent, new { hours = 3, minutes = 20 }));
        entry = account.GetProperty("usage").EnumerateArray().Single();
        Assert.Equal(("Approved", 3_333.33m), (entry.GetProperty("review").GetProperty("status").GetString(), entry.Money("amount")));

        // 8. Excavator: 1 day × 3,500 plus the 2,000 transport the Executive agreed = 5,500.
        account = await Created(await UsageAsync(api, cast.Executive, cast.ProjectA, excavatorRent, new { quantity = 1 }));
        Assert.Equal((3_500m, 2_000m, 5_500m), (account.GetProperty("balance").Money("rental"), account.GetProperty("balance").Money("charges"), account.GetProperty("balance").Money("gross")));

        // 9. Water tanker: 4 trips × 300 = 1,200 on project A, approved by the accountant.
        account = await Created(await UsageAsync(api, cast.Manager, cast.ProjectA, tankerRentA, new { quantity = 4 }));
        await Ok(await ReviewAsync(api, cast.Accountant, cast.ProjectA, tankerRentA, "usage", account.GetProperty("usage").EnumerateArray().Single(), "approve"));

        // 10. Fuel: owner-billed fuel joins the owner's account after review; company-paid fuel becomes an equipment
        // cost (reviewed there), never owner money; fuel included in the rate is litres only.
        account = await Created(await FuelAsync(api, cast.Manager, cast.ProjectA, excavatorRent, new { liters = 100m, pricePerLiter = 15m, paidBy = "Owner" }));
        var ownerFuel = account.GetProperty("fuel").EnumerateArray().Single();
        Assert.Equal(("OwnerStatement", "Recorded", 1_500m), (ownerFuel.GetProperty("posting").GetString(), ownerFuel.GetProperty("review").GetProperty("status").GetString(), ownerFuel.Money("amount")));
        await Ok(await ReviewAsync(api, cast.Accountant, cast.ProjectA, excavatorRent, "fuel", ownerFuel, "approve"));
        account = await Created(await FuelAsync(api, cast.Manager, cast.ProjectA, excavatorRent, new { liters = 50m, pricePerLiter = 15m, paidBy = "Company", channel = "Custody" }));
        var companyFuel = account.GetProperty("fuel").EnumerateArray().Single(fuel => fuel.GetProperty("posting").GetString() == "CompanyCost");
        var costId = companyFuel.GetProperty("equipmentCostId").GetInt32();
        Assert.Equal(("Fuel", 750m), await api.FleetQueryAsync(async db => await db.EquipmentCosts.Where(cost => cost.Id == costId)
            .Select(cost => ValueTuple.Create(cost.Type.ToString(), cost.Amount)).SingleAsync()));
        account = await Created(await FuelAsync(api, cast.Manager, cast.ProjectA, loaderRent, new { liters = 40m, paidBy = "Owner" }));
        Assert.Equal(("ConsumptionOnly", "Approved", JsonValueKind.Null), (account.GetProperty("fuel")[0].GetProperty("posting").GetString(),
            account.GetProperty("fuel")[0].GetProperty("review").GetProperty("status").GetString(), account.GetProperty("fuel")[0].GetProperty("amount").ValueKind));
        Assert.Equal(1_500m, (await AccountAsync(api, cast.Accountant, cast.ProjectA, excavatorRent)).GetProperty("balance").Money("ownerFuel"));

        // 11. Deductions: never above what is still owed, except by the Executive; reviewed like any record.
        Assert.Equal("deduction_exceeds_owed", await CodeOf(await DeductionAsync(api, cast.Manager, cast.ProjectA, tractorRent, 4_000m)));
        account = await Created(await DeductionAsync(api, cast.Manager, cast.ProjectA, tractorRent, 250m));
        account = await Ok(await ReviewAsync(api, cast.Accountant, cast.ProjectA, tractorRent, "deductions", account.GetProperty("deductions").EnumerateArray().Single(), "approve"));
        Assert.Equal((3_250m, 250m, 3_000m, 3_000m), (account.GetProperty("balance").Money("gross"), account.GetProperty("balance").Money("deductions"),
            account.GetProperty("balance").Money("net"), account.GetProperty("balance").Money("remaining")));
        await Created(await UsageAsync(api, cast.Executive, cast.ProjectB, tankerRentB, new { quantity = 2 }));
        account = await Created(await DeductionAsync(api, cast.Executive, cast.ProjectB, tankerRentB, 800m));
        Assert.True(account.GetProperty("deductions")[0].GetProperty("overAuthorized").GetBoolean());

        // 12. An approved record changes only by an audited reversal; a reversed one no longer counts.
        account = await AccountAsync(api, cast.Accountant, cast.ProjectA, tankerRentA);
        var tankerUsage = account.GetProperty("usage")[0];
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(api, cast.Accountant, cast.ProjectA, tankerRentA, "usage", tankerUsage, "reverse")).StatusCode);
        account = await Ok(await ReviewAsync(api, cast.Accountant, cast.ProjectA, tankerRentA, "usage", tankerUsage, "reverse", "Counted twice by the site"));
        Assert.Equal(("Reversed", 0m), (account.GetProperty("usage")[0].GetProperty("review").GetProperty("status").GetString(), account.GetProperty("balance").Money("rental")));
        await Created(await UsageAsync(api, cast.Executive, cast.ProjectA, tankerRentA, new { quantity = 4 }));

        // 13. The owner's statement: every project, every machine; filtered by machine and kind; money with See money only.
        var statement = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}/statement", cast.Executive));
        var totals = statement.GetProperty("totals");
        Assert.Equal((11_883.33m, 2_000m, 1_500m, 1_050m, 14_333.33m, 0m, 14_333.33m), (totals.Money("rental"), totals.Money("charges"), totals.Money("ownerFuel"),
            totals.Money("deductions"), totals.Money("net"), totals.Money("paid"), totals.Money("remaining")));
        var onlyTanker = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}/statement?equipmentId={tanker.Id()}&kind=Usage", cast.Executive));
        Assert.All(onlyTanker.GetProperty("lines").EnumerateArray(), line => Assert.Equal((tanker.Id(), "Usage"), (line.GetProperty("equipmentId").GetInt32(), line.GetProperty("kind").GetString())));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}/statement", cast.Manager)).StatusCode);
        var managerView = await Ok(await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}", cast.Manager));
        Assert.Equal(JsonValueKind.Null, managerView.GetProperty("totals").ValueKind);

        // 14. The project's equipment cost: approved work, charges and owner fuel less deductions; the rest of each
        // agreement is committed; company fuel waits for its own review.
        var group = await EquipmentGroupAsync(api, cast.Executive, cast.ProjectA);
        Assert.Equal((14_533.33m, 0m, 25_466.67m), (group.Money("recognized"), group.Money("paid"), group.Money("committed")));
    }

    [DatabaseFact]
    public async Task An_owner_is_paid_through_finance_never_beyond_what_is_owed_and_a_voided_payment_is_owed_again()
    {
        // As on production, where suppliers' and subcontractors' payments need their proof: an owner's payment is paid without one.
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Finance:PaymentEvidenceRequired"] = "true" });
        var cast = await api.CastAsync();
        var owner = (await CreatedAsync(api, cast.Executive, "/api/equipment-owners", OwnerBody("Upper Egypt Cranes"))).Id();
        var crane = await MachineAsync(api, cast.Executive, owner, "Crane", "Day", 1_000m);
        var rent = (await CreatedAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/equipment-rentals", Rental(crane.Id(), owner, "Day", 1_000m, 10))).Id();
        await Created(await UsageAsync(api, cast.Executive, cast.ProjectA, rent, new { quantity = 10 }));

        // Never more than is owed; a request holds its amount until it is paid or closed; a resend is the same request.
        Assert.Equal("exceeds_owed", await CodeOf(await PayAsync(api, cast.Accountant, owner, 12_000m, Guid.NewGuid())));
        var key = Guid.NewGuid();
        var first = await Created(await PayAsync(api, cast.Accountant, owner, 4_000m, key));
        var again = await Ok(await PayAsync(api, cast.Accountant, owner, 4_000m, key));
        Assert.Equal(first.GetProperty("request").Id(), again.GetProperty("request").Id());
        Assert.Equal(6_000m, (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}/payable", cast.Accountant))).Money("payableNow"));
        Assert.Equal("exceeds_owed", await CodeOf(await PayAsync(api, cast.Accountant, owner, 7_000m, Guid.NewGuid())));

        // Paid through Finance: the owner payment is written once, the rental is partly paid.
        await api.SettleAsync(cast.Accountant, first.GetProperty("request"));
        var account = await AccountAsync(api, cast.Accountant, cast.ProjectA, rent);
        Assert.Equal((4_000m, 6_000m, "Partial"), (account.GetProperty("balance").Money("paid"), account.GetProperty("balance").Money("remaining"),
            account.GetProperty("balance").GetProperty("paymentState").GetString()));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentOwnerPayments.CountAsync(payment => payment.OwnerId == owner)));

        // Work already paid for can't be reversed out from under the payment.
        var usage = account.GetProperty("usage")[0];
        Assert.Equal("would_overpay", await CodeOf(await ReviewAsync(api, cast.Executive, cast.ProjectA, rent, "usage", usage, "reverse", "Wrong machine")));

        // Voided through Finance's reversal: owed again; then paid in full.
        var payment = (await Ok(await api.SendAsync(HttpMethod.Get, $"/api/equipment-owners/{owner}/payments", cast.Accountant))).GetProperty("items")[0];
        Assert.Equal(HttpStatusCode.Forbidden, (await VoidAsync(api, cast.Accountant, owner, payment)).StatusCode);
        await Ok(await VoidAsync(api, cast.Executive, owner, payment));
        Assert.Equal(10_000m, (await AccountAsync(api, cast.Accountant, cast.ProjectA, rent)).GetProperty("balance").Money("remaining"));
        var full = await Created(await PayAsync(api, cast.Accountant, owner, 10_000m, Guid.NewGuid()));
        await api.SettleAsync(cast.Accountant, full.GetProperty("request"));
        account = await AccountAsync(api, cast.Accountant, cast.ProjectA, rent);
        Assert.Equal((10_000m, 0m, "Paid"), (account.GetProperty("balance").Money("paid"), account.GetProperty("balance").Money("remaining"),
            account.GetProperty("balance").GetProperty("paymentState").GetString()));
        var group = await EquipmentGroupAsync(api, cast.Executive, cast.ProjectA);
        Assert.Equal((10_000m, 10_000m), (group.Money("recognized"), group.Money("paid")));
    }

    [DatabaseFact]
    public async Task A_rental_from_an_older_app_names_a_supplier_and_is_mapped_to_one_owner_once_and_stays_invoice_billed()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Old Lessor");
        var machine = await api.RegisterAsync(cast.Executive, FleetApi.EquipmentBody("OLD-1", "Rented",
            new { supplierId = lessor, rateBasis = "Day", rate = 500m, startDate = "2026-01-01" }));
        var created = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", new
        {
            idempotencyKey = Guid.NewGuid(), equipmentId = machine.Id(), supplierId = lessor, rateBasis = "Day", rate = 500m,
            startDate = "2026-01-01", expectedEndDate = "2026-01-10", agreedQuantity = 10m,
        });

        var agreement = await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.AsNoTracking().SingleAsync(row => row.Id == created.Id()));
        var owners = await api.FleetQueryAsync(db => db.EquipmentOwners.AsNoTracking().Where(row => row.LegacySupplierId == lessor).ToListAsync());
        Assert.Equal((agreement.OwnerId, (int?)lessor, (int?)lessor), (owners.Single().Id, agreement.SupplierId, owners.Single().LegacySupplierId));
        Assert.Null(agreement.PricingMethod);
        Assert.Equal(owners.Single().Id, await api.FleetQueryAsync(db => db.Equipment.Where(row => row.Id == machine.Id()).Select(row => row.OwnerId).SingleAsync()));

        // Invoice-billed: usage entries are refused on it.
        Assert.Equal(HttpStatusCode.Conflict, (await UsageAsync(api, cast.Manager, cast.ProjectA, created.Id(), new { quantity = 1 })).StatusCode);
    }

    private static object OwnerBody(string name) => new { name, contactPerson = "Mr. Hassan", phone = "01000000001", address = "Assiut", notes = (string?)null, isActive = true };

    private static async Task<JsonElement> MachineAsync(ProjectsApi api, Session session, int ownerId, string name, string method, decimal rate, bool generic = false) =>
        (await CreatedAsync(api, session, "/api/rented-equipment", new
        {
            nameAr = $"معدة {name}", nameEn = name, category = "Heavy", typeName = name, ownerId, defaultPricingMethod = method, defaultRate = rate, isGeneric = generic,
        })).GetProperty("machine");

    private static object Rental(int equipmentId, int ownerId, string method, decimal rate, decimal quantity, bool fuelIncluded = false, object[]? charges = null) => new
    {
        idempotencyKey = Guid.NewGuid(), equipmentId, ownerId, pricingMethod = method, rate, startDate = "2026-01-01", expectedEndDate = "2026-01-31",
        agreedQuantity = quantity, fuelIncluded, charges,
    };

    /// <summary>Records work at the agreement's rate, priced by a wide Price Control item of its unit (stage 2 is not what these tests are about).</summary>
    private static async Task<HttpResponseMessage> UsageAsync(ProjectsApi api, Session session, int projectId, int agreementId, object measure, string workDate = "2026-01-15", Guid? key = null)
    {
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(measure))!;
        body["idempotencyKey"] = key ?? Guid.NewGuid();
        body["workDate"] = workDate;
        body["priceItemId"] = await FleetApi.RentalRateItemAsync(api, agreementId);
        return await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/usage", session, body);
    }

    private static Task<HttpResponseMessage> FuelAsync(ProjectsApi api, Session session, int projectId, int agreementId, object fields)
    {
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(fields))!;
        body["idempotencyKey"] = Guid.NewGuid();
        body["fuelDate"] = "2026-01-16";
        return api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/fuel", session, body);
    }

    private static Task<HttpResponseMessage> DeductionAsync(ProjectsApi api, Session session, int projectId, int agreementId, decimal amount) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/deductions", session,
            new { idempotencyKey = Guid.NewGuid(), deductionDate = "2026-01-20", amount, reason = "Idle half-day" });

    private static Task<HttpResponseMessage> ReviewAsync(
        ProjectsApi api, Session session, int projectId, int agreementId, string kind, JsonElement record, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/{kind}/{record.Id()}/{action}", session,
            new { note, rowVersion = record.GetProperty("review").GetProperty("rowVersion").GetString() });

    private static Task<HttpResponseMessage> PayAsync(ProjectsApi api, Session session, int ownerId, decimal amount, Guid key) =>
        api.SendAsync(HttpMethod.Post, $"/api/equipment-owners/{ownerId}/payment-requests", session,
            new { idempotencyKey = key, amount, method = "BankTransfer", paymentDate = "2026-01-25", funding = "Treasury", reference = "OWN-PAY" });

    private static Task<HttpResponseMessage> VoidAsync(ProjectsApi api, Session session, int ownerId, JsonElement payment) =>
        api.SendAsync(HttpMethod.Post, $"/api/equipment-owners/{ownerId}/payments/{payment.Id()}/void", session,
            new { reason = "Paid to the wrong account", rowVersion = payment.GetProperty("rowVersion").GetString() });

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
