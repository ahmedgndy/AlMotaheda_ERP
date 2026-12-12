using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.PriceControl;

/// <summary>
/// The app-wide managed lists on SQL Server: units and categories (kinds of work) are read by every signed-in user,
/// changed only by the price owner, used by the item form at once, and removing one that is in use or built in only
/// deactivates it, so old records keep their value and can still be edited.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CodeListTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_category_and_a_unit_added_by_the_price_owner_are_used_by_items_and_a_used_one_is_only_deactivated()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();

        // Seeded with the fixed lists every record already uses.
        var seeded = await ListsAsync(api, cast.Engineer);
        Assert.Equal(14, seeded.GetProperty("workCategories").GetArrayLength());
        Assert.Contains(("Concrete", "خرسانة"), Codes(seeded, "workCategories").Select(code => (code, NameAr(seeded, "workCategories", code))));
        Assert.Contains("WorkerDay", Codes(seeded, "units"));

        // Only the price owner changes them; the code is made from the English name when left out.
        var byEngineer = await api.SendAsync(HttpMethod.Post, "/api/work-categories", cast.Engineer, new { nameAr = "مستلزمات أمان", nameEn = "Safety supplies" });
        Assert.Equal(HttpStatusCode.Forbidden, byEngineer.StatusCode);
        var safety = await CreatedAsync(api, cast.Executive, "/api/work-categories", new { nameAr = "مستلزمات أمان", nameEn = "Safety supplies" });
        Assert.Equal("SafetySupplies", safety.GetProperty("code").GetString());
        var duplicate = await api.SendAsync(HttpMethod.Post, "/api/work-categories", cast.Executive, new { nameAr = "مستلزمات أمان", nameEn = "Safety kit" });
        Assert.Equal((HttpStatusCode.Conflict, "work_category_exists"), (duplicate.StatusCode, await CodeOf(duplicate)));
        var pallet = await CreatedAsync(api, cast.Executive, "/api/price-units", new { nameAr = "بالتة", nameEn = "Pallet" });
        Assert.Equal("Pallet", pallet.GetProperty("code").GetString());
        Assert.Contains("SafetySupplies", Codes(await ListsAsync(api, cast.Engineer), "workCategories"));

        // The item form takes them at once; a code in neither list is refused by field.
        var item = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectId}/items",
            new { nameAr = "مستلزمات الأمن والسلامة بالموقع", nameEn = "Safety & Security Supplies", category = "safetysupplies", unit = "Pallet" });
        Assert.Equal(("SafetySupplies", "Pallet"), (item.GetProperty("category").GetString(), item.GetProperty("unit").GetString()));
        var unknown = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/items", cast.Manager,
            new { nameAr = "بند", nameEn = "Item", category = "Scaffolding", unit = "Keg" });
        Assert.Equal(["category", "unit"], (await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(unknown)).Order());

        // Removing a used entry deactivates it: pickers drop it, the item keeps it and can still be edited.
        Assert.Equal((false, true), await RemoveAsync(api, cast.Executive, $"/api/work-categories/{safety.Id()}"));
        Assert.Equal((false, true), await RemoveAsync(api, cast.Executive, $"/api/price-units/{pallet.Id()}"));
        var active = await ListsAsync(api, cast.Engineer);
        Assert.DoesNotContain("SafetySupplies", Codes(active, "workCategories"));
        Assert.DoesNotContain("Pallet", Codes(active, "units"));
        var all = await ListsAsync(api, cast.Engineer, "?includeInactive=true");
        Assert.Contains("SafetySupplies", Codes(all, "workCategories"));
        var edited = await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/items/{item.Id()}", cast.Manager, new
        {
            nameAr = "مستلزمات الأمن والسلامة بالموقع", nameEn = "Safety & Security Supplies", category = "SafetySupplies", unit = "Pallet",
            notes = "Helmets and vests", rowVersion = item.GetProperty("rowVersion").GetString(),
        });
        await EnsureStatus(edited, HttpStatusCode.OK);

        // An unused entry is deleted; a built-in one is only deactivated, even when nothing uses it.
        var unused = await CreatedAsync(api, cast.Executive, "/api/work-categories", new { nameAr = "سقالات", nameEn = "Scaffolding" });
        Assert.Equal((true, false), await RemoveAsync(api, cast.Executive, $"/api/work-categories/{unused.Id()}"));
        Assert.DoesNotContain("Scaffolding", Codes(await ListsAsync(api, cast.Engineer, "?includeInactive=true"), "workCategories"));
        var piling = Id(seeded, "workCategories", "Piling");
        Assert.Equal((false, true), await RemoveAsync(api, cast.Executive, $"/api/work-categories/{piling}"));
        var visit = Id(seeded, "units", "Visit");
        Assert.Equal((false, true), await RemoveAsync(api, cast.Executive, $"/api/price-units/{visit}"));
        var byAccountant = await api.SendAsync(HttpMethod.Delete, $"/api/price-units/{visit}", cast.Accountant);
        Assert.Equal(HttpStatusCode.Forbidden, byAccountant.StatusCode);

        // A deactivated entry is reactivated by an edit.
        var retired = Assert.Single(all.GetProperty("workCategories").EnumerateArray(), row => row.GetProperty("code").GetString() == "SafetySupplies");
        var reactivated = await api.SendAsync(HttpMethod.Put, $"/api/work-categories/{safety.Id()}", cast.Executive,
            new { nameAr = "مستلزمات أمان", nameEn = "Safety supplies", isActive = true, rowVersion = retired.GetProperty("rowVersion").GetString() });
        await EnsureStatus(reactivated, HttpStatusCode.OK);
        Assert.Contains("SafetySupplies", Codes(await ListsAsync(api, cast.Engineer), "workCategories"));
    }

    private static async Task<JsonElement> ListsAsync(ProjectsApi api, Session session, string query = "")
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/code-lists{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static async Task<JsonElement> CreatedAsync(ProjectsApi api, Session session, string path, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, path, session, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static async Task<(bool Deleted, bool Deactivated)> RemoveAsync(ProjectsApi api, Session session, string path)
    {
        var response = await api.SendAsync(HttpMethod.Delete, path, session);
        await EnsureStatus(response, HttpStatusCode.OK);
        var body = await Json(response);
        return (body.GetProperty("deleted").GetBoolean(), body.GetProperty("deactivated").GetBoolean());
    }

    private static List<string?> Codes(JsonElement lists, string list) =>
        lists.GetProperty(list).EnumerateArray().Select(row => row.GetProperty("code").GetString()).ToList();

    private static string? NameAr(JsonElement lists, string list, string? code) =>
        lists.GetProperty(list).EnumerateArray().First(row => row.GetProperty("code").GetString() == code).GetProperty("nameAr").GetString();

    private static int Id(JsonElement lists, string list, string code) =>
        lists.GetProperty(list).EnumerateArray().First(row => row.GetProperty("code").GetString() == code).Id();
}
