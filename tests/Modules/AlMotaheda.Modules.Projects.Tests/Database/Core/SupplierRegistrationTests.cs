using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.Extensions.DependencyInjection;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.Core;

/// <summary>
/// A supplier registered by a site engineer: it waits in PendingReview, seen by everyone who sees suppliers but usable
/// nowhere, until ONE reviewer with projects Approve (the Executive, an Accountant, a Manager when allowed) approves or
/// rejects it. The registrar never decides it; the first decision is the only one.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SupplierRegistrationTests(SqlServerFixture database)
{
    private static object Registration(string nameEn, int? projectId = null, string? suppliedItems = "Rebar 12 mm, binding wire", string? status = null) => new
    {
        nameAr = $"مورد {nameEn}",
        nameEn,
        kind = "Materials",
        phone = "0100000001",
        suppliedItems,
        projectId,
        status,
    };

    private static async Task<JsonElement> RegisterAsync(ProjectsApi api, Session engineer, string nameEn, int? projectId = null)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/suppliers", engineer, Registration(nameEn, projectId));
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static Task<HttpResponseMessage> ReviewAsync(ProjectsApi api, Session reviewer, JsonElement supplier, string decision, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/suppliers/{supplier.Id()}/review", reviewer,
            new { decision, note, rowVersion = supplier.GetProperty("rowVersion").GetString() });

    private static async Task<JsonElement?> FindAsync(ProjectsApi api, Session session, string nameEn, string? status = null)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/suppliers?search={Uri.EscapeDataString(nameEn)}" + (status is null ? "" : $"&status={status}"), session);
        await EnsureStatus(response, HttpStatusCode.OK);
        foreach (var item in (await Json(response)).GetProperty("items").EnumerateArray())
        {
            if (item.GetProperty("nameEn").GetString() == nameEn)
            {
                return item;
            }
        }

        return null;
    }

    [DatabaseFact]
    public async Task An_engineer_registers_a_supplier_that_waits_for_review_and_everyone_sees_it_as_pending()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-001");

        // The form's status is not the engineer's to choose.
        var response = await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Engineer, Registration("Nile Steel", cast.ProjectId, status: "Active"));
        await EnsureStatus(response, HttpStatusCode.Created);
        var registered = await Json(response);
        Assert.Equal("PendingReview", registered.GetProperty("status").GetString());
        Assert.False(registered.GetProperty("usable").GetBoolean());

        foreach (var viewer in new[] { cast.Executive, cast.Accountant, cast.Manager, cast.Engineer })
        {
            var seen = await FindAsync(api, viewer, "Nile Steel", "PendingReview");
            Assert.NotNull(seen);
            Assert.Equal("Rebar 12 mm, binding wire", seen.Value.GetProperty("suppliedItems").GetString());
            Assert.Equal(cast.ProjectId, seen.Value.GetProperty("projectId").GetInt32());
            Assert.Equal("BDR-SUPREG-001", seen.Value.GetProperty("projectCode").GetString());
            Assert.False(string.IsNullOrEmpty(seen.Value.GetProperty("createdByNameEn").GetString()));
        }

        // An active-only picker never offers it.
        Assert.Null(await FindAsync(api, cast.Engineer, "Nile Steel", "Active"));

        // The supplier on its own (where a notification opens), and the project's registrations.
        var one = await api.SendAsync(HttpMethod.Get, $"/api/suppliers/{registered.Id()}", cast.Accountant);
        await EnsureStatus(one, HttpStatusCode.OK);
        Assert.Equal("PendingReview", (await Json(one)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, "/api/suppliers/999999", cast.Accountant)).StatusCode);
        var forProject = await Json(await api.SendAsync(HttpMethod.Get, $"/api/suppliers?projectId={cast.ProjectId}", cast.Manager));
        Assert.Equal("Nile Steel", Assert.Single(forProject.GetProperty("items").EnumerateArray()).GetProperty("nameEn").GetString());

        // What it supplies is required; a project the engineer isn't on, or a supplier already listed, is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Engineer, Registration("No Items Co", suppliedItems: null))).StatusCode);
        var (otherManager, _) = await api.CreateSignedInUserAsync(cast.Executive, "manager");
        var other = await api.CreateProjectAsync(cast.Executive, "BDR-SUPREG-001B", otherManager);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Engineer, Registration("Far Away Co", other.Id()))).StatusCode);
        var duplicate = await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Engineer, Registration("Nile Steel"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("supplier_exists", await CodeOf(duplicate));
    }

    [DatabaseFact]
    public async Task A_pending_supplier_is_used_nowhere_until_the_executive_approves_it_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-002");
        var supplier = await RegisterAsync(api, cast.Engineer, "Delta Cement", cast.ProjectId);

        var refused = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, CoreApi.SupplyBody(supplier.Id(), 2m, 100m, "Credit"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("supplierId", await refused.Content.ReadAsStringAsync());

        var approved = await ReviewAsync(api, cast.Executive, supplier, "approve");
        await EnsureStatus(approved, HttpStatusCode.OK);
        var view = await Json(approved);
        Assert.Equal("Active", view.GetProperty("status").GetString());
        Assert.True(view.GetProperty("usable").GetBoolean());
        Assert.False(string.IsNullOrEmpty(view.GetProperty("reviewedByNameEn").GetString()));

        // One approval is enough; a second decision, either way, is refused.
        var second = await ReviewAsync(api, cast.Accountant, view, "reject", "Too late");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("invalid_status", await CodeOf(second));
        // A decision made on a stale read is refused too.
        Assert.Equal(HttpStatusCode.Conflict, (await ReviewAsync(api, cast.Accountant, supplier, "approve")).StatusCode);

        // Now it is a supplier like any other.
        await api.RecordAsync(cast.Engineer, cast.ProjectId, CoreApi.SupplyBody(supplier.Id(), 2m, 100m, "Credit"));
        Assert.NotNull(await FindAsync(api, cast.Engineer, "Delta Cement", "Active"));
    }

    [DatabaseFact]
    public async Task An_accountant_and_a_manager_allowed_to_approve_can_each_decide_one()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-003");

        var first = await RegisterAsync(api, cast.Engineer, "Accountant Pick");
        await EnsureStatus(await ReviewAsync(api, cast.Accountant, first, "approve"), HttpStatusCode.OK);

        var second = await RegisterAsync(api, cast.Engineer, "Manager Pick", cast.ProjectId);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReviewAsync(api, cast.Manager, second, "approve")).StatusCode);
        var manager = await api.GrantAsync(cast.Executive, cast.Manager, "projects", "View", "Create", "Edit", "Approve", "SeeMoney");
        await EnsureStatus(await ReviewAsync(api, manager, second, "approve"), HttpStatusCode.OK);
    }

    [DatabaseFact]
    public async Task Nobody_without_approve_decides_it_and_the_registrar_never_does()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-004");
        var supplier = await RegisterAsync(api, cast.Engineer, "Self Made Co", cast.ProjectId);
        var (_, outsider) = await api.CreateSignedInUserAsync(cast.Executive, "engineer");

        Assert.Equal(HttpStatusCode.Forbidden, (await ReviewAsync(api, cast.Engineer, supplier, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReviewAsync(api, outsider, supplier, "approve")).StatusCode);

        // Even once allowed to approve, the engineer can't decide their own registration.
        var promoted = await api.GrantAsync(cast.Executive, cast.Engineer, "projects", "View", "Create", "Approve");
        var own = await ReviewAsync(api, promoted, supplier, "approve");
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Equal("own_record", await CodeOf(own));

        // An edit can't approve it either.
        var edit = await api.SendAsync(HttpMethod.Put, $"/api/suppliers/{supplier.Id()}", cast.Executive, new
        {
            nameAr = "مورد Self Made Co",
            nameEn = "Self Made Co",
            kind = "Materials",
            status = "Active",
            rowVersion = supplier.GetProperty("rowVersion").GetString(),
        });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal("PendingReview", (await FindAsync(api, cast.Executive, "Self Made Co"))!.Value.GetProperty("status").GetString());
    }

    [DatabaseFact]
    public async Task A_rejection_needs_a_reason_and_the_rejected_supplier_stays_on_record_unusable()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-005");
        var supplier = await RegisterAsync(api, cast.Engineer, "Shady Supplies", cast.ProjectId);

        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(api, cast.Accountant, supplier, "reject")).StatusCode);
        await EnsureStatus(await ReviewAsync(api, cast.Accountant, supplier, "reject", "No tax card"), HttpStatusCode.OK);

        var kept = (await FindAsync(api, cast.Executive, "Shady Supplies", "Rejected"))!.Value;
        Assert.Equal("No tax card", kept.GetProperty("reviewNote").GetString());
        Assert.False(string.IsNullOrEmpty(kept.GetProperty("reviewedAt").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await ReviewAsync(api, cast.Executive, kept, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer,
            CoreApi.SupplyBody(supplier.Id(), 1m, 50m, "Credit"))).StatusCode);
    }

    [DatabaseFact]
    public async Task Purchasing_sees_a_pending_or_rejected_supplier_as_not_usable_and_an_approved_one_as_usable()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-007");
        var pending = await RegisterAsync(api, cast.Engineer, "PO Pending");
        var rejected = await RegisterAsync(api, cast.Engineer, "PO Rejected");
        var approved = await RegisterAsync(api, cast.Engineer, "PO Approved");
        await EnsureStatus(await ReviewAsync(api, cast.Executive, rejected, "reject", "Duplicate of another supplier"), HttpStatusCode.OK);
        await EnsureStatus(await ReviewAsync(api, cast.Executive, approved, "approve"), HttpStatusCode.OK);

        // What quotations and purchase orders ask before using a supplier (they refuse one that isn't active).
        await using var scope = api.Access.App.Services.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<ISupplierDirectory>()
            .FindAsync([pending.Id(), rejected.Id(), approved.Id()], CancellationToken.None);
        Assert.False(found[pending.Id()].IsActive);
        Assert.False(found[rejected.Id()].IsActive);
        Assert.True(found[approved.Id()].IsActive);
    }

    [DatabaseFact]
    public async Task The_people_who_may_edit_suppliers_still_add_them_active()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-SUPREG-006");
        foreach (var (session, name) in new[] { (cast.Executive, "Exec Direct"), (cast.Manager, "Manager Direct") })
        {
            await api.CreateSupplierAsync(session, name);
            Assert.NotNull(await FindAsync(api, cast.Engineer, name, "Active"));
        }
    }
}
