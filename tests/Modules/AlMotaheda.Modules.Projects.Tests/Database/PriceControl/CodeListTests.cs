using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using Microsoft.EntityFrameworkCore;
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

    [DatabaseFact]
    public async Task A_category_typed_in_a_form_is_found_or_added_once_and_shared_with_everyone()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var (buyerId, buyer) = await api.CreateSignedInUserAsync(cast.Executive, "purchasing");
        buyer = await api.GrantAsync(cast.Executive, buyer, "catalog", "View", "Create");
        const string path = "/api/work-categories/find-or-create";

        // "Arabic / English" adds one category with both names; the creator is recorded on the row.
        var (status, created, category) = await FindOrCreateAsync(api, buyer, "معدات ثقيله / Heavy Equipment");
        Assert.Equal((HttpStatusCode.Created, true), (status, created));
        Assert.Equal(("HeavyEquipment", "معدات ثقيله", "Heavy Equipment", true),
            (category.GetProperty("code").GetString(), category.GetProperty("nameAr").GetString(), category.GetProperty("nameEn").GetString(),
                category.GetProperty("isActive").GetBoolean()));
        var audit = await api.QueryAsync(db => db.WorkCategories.AsNoTracking().SingleAsync(row => row.Code == "HeavyEquipment"));
        Assert.Equal(buyerId, audit.UpdatedBy);

        // The same name again (spaces, case, either language) selects it instead of adding a second one; so does a built-in.
        foreach (var typed in new[] { "  heavy   EQUIPMENT ", "معدات  ثقيله", "Heavy Equipment / معدات ثقيله" })
        {
            var again = await FindOrCreateAsync(api, buyer, typed);
            Assert.Equal((HttpStatusCode.OK, false, category.Id()), (again.Status, again.Created, again.Category.Id()));
        }

        var concrete = await FindOrCreateAsync(api, cast.Executive, "concrete");
        Assert.Equal((HttpStatusCode.OK, false, "Concrete"), (concrete.Status, concrete.Created, concrete.Category.GetProperty("code").GetString()));

        // An Arabic-only name gets a generated code and the same Arabic text as its English name.
        var scaffolding = await FindOrCreateAsync(api, buyer, "سقالات");
        Assert.Equal((HttpStatusCode.Created, "سقالات"), (scaffolding.Status, scaffolding.Category.GetProperty("nameEn").GetString()));
        Assert.StartsWith("Category", scaffolding.Category.GetProperty("code").GetString());

        // Four people adding the same new name at once get the one row.
        var racers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FindOrCreateAsync(api, cast.Executive, "Lifting gear")));
        Assert.Single(racers.Select(racer => racer.Category.Id()).Distinct());
        Assert.Single(racers, racer => racer.Created);
        Assert.Equal(1, await api.QueryAsync(db => db.WorkCategories.CountAsync(row => row.NameEn == "Lifting gear")));
        var racedArabic = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => FindOrCreateAsync(api, cast.Executive, "رافعات شوكية")));
        Assert.Single(racedArabic.Select(racer => racer.Category.Id()).Distinct());

        // Without catalog Create a user only searches; a blank name is refused by field.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, path, cast.Engineer, new { name = "Formwork props" })).StatusCode);
        var blank = await api.SendAsync(HttpMethod.Post, path, buyer, new { name = "   " });
        Assert.Equal(["name"], await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(blank));

        // Everyone signed in sees it at once and an item can use it; the item keeps it after it is deactivated, and
        // typing it again reactivates it rather than adding a copy.
        Assert.Contains("HeavyEquipment", Codes(await ListsAsync(api, cast.Engineer), "workCategories"));
        var item = await CreatedAsync(api, cast.Manager, $"/api/projects/{cast.ProjectId}/items",
            new { nameAr = "معدات ثقيله", nameEn = "Heavy Equipment", category = "HeavyEquipment", unit = "Day" });
        Assert.Equal("HeavyEquipment", item.GetProperty("category").GetString());
        Assert.Equal((false, true), await RemoveAsync(api, cast.Executive, $"/api/work-categories/{category.Id()}"));
        var back = await FindOrCreateAsync(api, buyer, "heavy equipment");
        Assert.Equal((HttpStatusCode.OK, false, category.Id(), true), (back.Status, back.Created, back.Category.Id(), back.Category.GetProperty("isActive").GetBoolean()));
        Assert.Equal(1, await api.QueryAsync(db => db.WorkCategories.CountAsync(row => row.NameEn == "Heavy Equipment")));

        // The Price Control form refuses a second category with the same name, spaces and case ignored.
        var copy = await api.SendAsync(HttpMethod.Post, "/api/work-categories", cast.Executive, new { nameAr = "معدات  ثقيله", nameEn = "HEAVY equipment", code = "HeavyKit" });
        Assert.Equal((HttpStatusCode.Conflict, "work_category_exists"), (copy.StatusCode, await CodeOf(copy)));
    }

    private static async Task<(HttpStatusCode Status, bool Created, JsonElement Category)> FindOrCreateAsync(ProjectsApi api, Session session, string name)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/work-categories/find-or-create", session, new { name });
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var body = await Json(response);
        return (response.StatusCode, body.GetProperty("created").GetBoolean(), body.GetProperty("category"));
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
