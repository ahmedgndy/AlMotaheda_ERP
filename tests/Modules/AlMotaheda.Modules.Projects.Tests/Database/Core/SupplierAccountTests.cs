using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.CostManagement;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.Core;

/// <summary>
/// A supplier's account end to end: 10 tons of rebar at EGP 40,000 recorded on the "حديد التسليح" sub-item of the
/// "الخرسانة المسلحة" main item, its prices from the central price control, and its payments asked by the accountant,
/// the project manager and the engineer (each approved by the Executive) or made by the Executive directly. Only a
/// posted payment lowers what is owed; a pending request shows apart; each project's dealing is classified on its own.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SupplierAccountTests(SqlServerFixture database)
{
    private static async Task<JsonElement> AccountAsync(ProjectsApi api, Session session, int supplierId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/suppliers/{supplierId}/account", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static JsonElement ProjectRow(JsonElement account, int projectId) =>
        account.GetProperty("projects").EnumerateArray().Single(row => row.GetProperty("projectId").GetInt32() == projectId);

    private static async Task<JsonElement> RequestAsync(ProjectsApi api, Session session, int projectId, int supplierId, decimal amount, int expenseId)
    {
        var response = await api.PayAsync(session, projectId, CoreApi.PaymentBody(supplierId, amount, [(expenseId, amount)]));
        await EnsureStatus(response, HttpStatusCode.Created);
        var request = await Json(response);
        Assert.Equal("Submitted", request.GetProperty("status").GetString());
        return request;
    }

    private static async Task<int> ItemAsync(ProjectsApi api, Session session, int projectId, string nameAr, string nameEn, int? parentItemId = null)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/items", session,
            new { nameAr, nameEn, category = "Concrete", unit = "Ton", parentItemId });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).Id();
    }

    [DatabaseFact]
    public async Task Ten_tons_at_40000_are_400000_on_the_steel_sub_item_and_only_posted_payments_lower_what_is_owed()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPACC-001");
        var steel = await api.CreateSupplierAsync(cast.Executive, "Steel Co");
        var concrete = await ItemAsync(api, cast.Executive, cast.ProjectId, "الخرسانة المسلحة", "Reinforced concrete");
        var rebar = await ItemAsync(api, cast.Executive, cast.ProjectId, "حديد التسليح", "Reinforcing steel", concrete);

        // A second project with its own supplier: untouched by everything below.
        var other = await api.CastAsync("BDR-SUPACC-001B");
        var cement = await api.CreateSupplierAsync(other.Executive, "Cement Co");
        await api.RecordApprovedAsync(other.Engineer, other.Accountant, other.ProjectId, CoreApi.SupplyBody(cement, 5m, 100m, "Credit"));

        var supply = await api.RecordAsync(cast.Engineer, cast.ProjectId, CoreApi.SupplyBody(steel, 10m, 40_000m, "Credit",
            new() { ["itemName"] = "Reinforcing steel 12 mm", ["unit"] = "Ton", ["projectItemId"] = rebar }));
        Assert.Equal(400_000m, supply.Money("amount"));

        // Recorded, not approved: waiting for review, neither cost nor debt.
        var waiting = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal(0m, waiting.GetProperty("totals").Money("recognized"));
        Assert.Equal(400_000m, waiting.GetProperty("totals").Money("pendingReview"));

        await EnsureStatus(await api.ReviewAsync(cast.Accountant, cast.ProjectId, supply, "approve"), HttpStatusCode.OK);
        var account = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal(400_000m, account.GetProperty("totals").Money("recognized"));
        Assert.Equal(400_000m, account.GetProperty("totals").Money("outstanding"));
        Assert.Equal("Current", ProjectRow(account, cast.ProjectId).GetProperty("dealing").GetString());
        Assert.Single(account.GetProperty("projects").EnumerateArray()); // not the other project
        var item = account.GetProperty("workItems").EnumerateArray().Single(row => row.GetProperty("id").GetInt32() == rebar);
        Assert.Equal(("حديد التسليح", concrete, "الخرسانة المسلحة"), (item.GetProperty("nameAr").GetString(), item.GetProperty("parentItemId").GetInt32(), item.GetProperty("parentNameAr").GetString()));
        var line = account.GetProperty("ledger").EnumerateArray().Single(entry => entry.GetProperty("sourceId").GetInt32() == supply.Id());
        Assert.Equal((rebar, 10m, "Ton", 400_000m), (line.GetProperty("projectItemId").GetInt32(), line.Money("quantity"), line.GetProperty("unit").GetString(), line.Money("debit")));

        // The engineer who recorded it sees what is still owed on it, to ask for its payment.
        var mine = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/expenses?supplierId={steel}", cast.Engineer));
        Assert.Equal(400_000m, mine.GetProperty("items").EnumerateArray().Single().Money("outstanding"));

        // Accountant asks 100,000: pending apart, nothing paid yet; only an Executive decides it.
        var byAccountant = await RequestAsync(api, cast.Accountant, cast.ProjectId, steel, 100_000m, supply.Id());
        account = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal((100_000m, 400_000m, 0m), (account.Money("pendingPayments"), account.GetProperty("totals").Money("outstanding"), account.GetProperty("totals").Money("paid")));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{byAccountant.Id()}/approve", cast.Accountant,
            new { rowVersion = await api.RequestRowVersionAsync(cast.Accountant, byAccountant.Id()) })).StatusCode);
        await api.SettleAsync(cast.Accountant, byAccountant);
        // Paid once: deciding it again is refused and posts nothing.
        Assert.Equal(HttpStatusCode.Conflict, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{byAccountant.Id()}/approve-and-pay", cast.Executive,
            new { rowVersion = await api.RequestRowVersionAsync(cast.Executive, byAccountant.Id()) })).StatusCode);
        account = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal((0m, 300_000m, 100_000m), (account.Money("pendingPayments"), account.GetProperty("totals").Money("outstanding"), account.GetProperty("totals").Money("paid")));

        // The project manager asks 50,000; the Executive rejects it: nothing changes but the pending amount goes.
        var byManager = await RequestAsync(api, cast.Manager, cast.ProjectId, steel, 50_000m, supply.Id());
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{byManager.Id()}/approve", cast.Manager,
            new { rowVersion = await api.RequestRowVersionAsync(cast.Executive, byManager.Id()) })).StatusCode);
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{byManager.Id()}/reject", cast.Executive,
            new { note = "Wait for the delivery note", rowVersion = await api.RequestRowVersionAsync(cast.Executive, byManager.Id()) }), HttpStatusCode.OK);
        account = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal((0m, 300_000m), (account.Money("pendingPayments"), account.GetProperty("totals").Money("outstanding")));

        // The engineer asks 50,000 for the record they recorded; the Executive approves and pays it.
        var byEngineer = await RequestAsync(api, cast.Engineer, cast.ProjectId, steel, 50_000m, supply.Id());
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{byEngineer.Id()}/approve", cast.Engineer, new { rowVersion = "AAAAAAAAAAA=" })).StatusCode);
        await api.SettleAsync(cast.Accountant, byEngineer);

        // Asking more than is owed is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await api.PayAsync(cast.Accountant, cast.ProjectId, CoreApi.PaymentBody(steel, 250_001m, [(supply.Id(), 250_001m)]))).StatusCode);

        // The Executive pays the rest directly: their own request, decided by themselves, no second Executive.
        var byExecutive = await RequestAsync(api, cast.Executive, cast.ProjectId, steel, 250_000m, supply.Id());
        await api.SettleAsync(cast.Accountant, byExecutive);

        account = await AccountAsync(api, cast.Executive, steel);
        Assert.Equal((400_000m, 400_000m, 0m, 0m), (account.GetProperty("totals").Money("recognized"), account.GetProperty("totals").Money("paid"),
            account.GetProperty("totals").Money("outstanding"), account.Money("pendingPayments")));
        Assert.Equal("Settled", ProjectRow(account, cast.ProjectId).GetProperty("dealing").GetString());
        // Three payments, each once, on the ledger.
        Assert.Equal(3, account.GetProperty("ledger").EnumerateArray().Count(entry => entry.Money("credit") > 0));

        // The same figures on the project's own supplier screen, and the other project's supplier untouched.
        var onProject = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/suppliers", cast.Executive));
        var row = onProject.GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("supplierId").GetInt32() == steel);
        Assert.Equal((400_000m, 400_000m, 0m), (row.GetProperty("figures").Money("recognized"), row.GetProperty("figures").Money("paid"), row.GetProperty("figures").Money("outstanding")));
        var untouched = await AccountAsync(api, other.Executive, cement);
        Assert.Equal((500m, 500m), (untouched.GetProperty("totals").Money("recognized"), untouched.GetProperty("totals").Money("outstanding")));
    }

    [DatabaseFact]
    public async Task The_supplier_prices_come_from_the_price_control_in_their_unit_and_keep_their_history()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPACC-002");
        var steel = await api.CreateSupplierAsync(cast.Executive, "Rebar Traders");
        var rebar = await api.CreatePriceItemAsync(cast.Executive, "Rebar 12 mm", "Ton", 38_000m, 42_000m);
        var wire = await api.CreatePriceItemAsync(cast.Executive, "Binding wire", "Kg", 60m, 80m);

        async Task OfferAsync(int priceItemId, decimal price, string from)
        {
            var requested = await api.SendAsync(HttpMethod.Post, $"/api/price-items/{priceItemId}/ranges", cast.Manager,
                new { supplierId = steel, minPrice = price, maxPrice = price, effectiveFrom = from, reason = "Supplier price list" });
            await EnsureStatus(requested, HttpStatusCode.Created);
            await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/price-ranges/{(await Json(requested)).Id()}/approve", cast.Executive, new { }), HttpStatusCode.OK);
        }

        await OfferAsync(rebar, 40_000m, "2026-01-01");
        await OfferAsync(wire, 70m, "2026-01-01");
        var supply = await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, CoreApi.SupplyBody(steel, 10m, 40_000m, "Credit",
            new() { ["itemName"] = "Rebar 12 mm", ["unit"] = "Ton" }));
        // A new price later: the old one stays in the history, and the supply keeps the price it was bought at.
        await OfferAsync(rebar, 41_500m, "2026-03-01");

        var account = await AccountAsync(api, cast.Executive, steel);
        var prices = account.GetProperty("prices").EnumerateArray().ToList();
        Assert.Equal(3, prices.Count);
        Assert.Equal(["Ton", "Ton"], prices.Where(price => price.GetProperty("priceItemId").GetInt32() == rebar).Select(price => price.GetProperty("unit").GetString()));
        Assert.Equal([41_500m, 40_000m], prices.Where(price => price.GetProperty("priceItemId").GetInt32() == rebar).Select(price => price.Money("minPrice")));
        Assert.Equal("Kg", prices.Single(price => price.GetProperty("priceItemId").GetInt32() == wire).GetProperty("unit").GetString());
        Assert.Equal(400_000m, account.GetProperty("totals").Money("recognized"));
        var stored = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/expenses/{supply.Id()}", cast.Executive));
        Assert.Equal((40_000m, 400_000m), (stored.Money("unitPrice"), stored.Money("amount")));
    }
}
