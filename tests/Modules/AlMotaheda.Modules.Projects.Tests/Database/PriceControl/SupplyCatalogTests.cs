using System.Net;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.CostManagement;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.PriceControl;

/// <summary>
/// <c>Projects:SupplyNeedsCatalogItem</c> as shipped: a supply names its material from the central price list, in the
/// material's registered unit, and the server computes quantity × unit price itself.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SupplyCatalogTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_supply_names_a_registered_material_in_its_unit_and_the_server_computes_4_tons_at_40000_as_160000()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:SupplyNeedsCatalogItem"] = "true" });
        var cast = await api.CastAsync();
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Ezz Steel");
        var steel = await api.CreatePriceItemAsync(cast.Executive, "Reinforcing steel", "Ton", 38_000m, 42_000m);
        var path = $"/api/projects/{cast.ProjectId}/expenses";

        // No material from the price list: refused, nothing saved.
        var loose = await api.SendAsync(HttpMethod.Post, path, cast.Engineer,
            SupplyBody(supplier, 4m, 40_000m, "Credit", new() { ["itemName"] = "Steel", ["unit"] = "Ton" }));
        Assert.Equal(HttpStatusCode.BadRequest, loose.StatusCode);
        Assert.Contains("priceItemId", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(loose));

        // The material is priced per ton: a quantity in kilograms can't be compared, so it is refused too.
        var kilos = await api.SendAsync(HttpMethod.Post, path, cast.Engineer,
            SupplyBody(supplier, 4_000m, 40m, "Credit", new() { ["itemName"] = "Steel", ["unit"] = "Kg", ["priceItemId"] = steel }));
        Assert.Equal(HttpStatusCode.BadRequest, kilos.StatusCode);
        Assert.Contains("unit", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(kilos));

        // In tons it is recorded, and the client's own total is never trusted: 4 × 40,000 = 160,000.
        var recorded = await api.RecordAsync(cast.Engineer, cast.ProjectId,
            SupplyBody(supplier, 4m, 40_000m, "Credit", new() { ["itemName"] = "Steel", ["unit"] = "Ton", ["priceItemId"] = steel, ["amount"] = 1m }));
        Assert.Equal(160_000m, recorded.Money("amount"));
        Assert.Equal("WithinRange", recorded.GetProperty("priceCheck").GetProperty("result").GetString());
    }
}
