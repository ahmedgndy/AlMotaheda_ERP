using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>
/// <c>GET /api/suppliers</c>: one page of the company's suppliers, for the suppliers list and the supplier pickers
/// on the supply and payment forms. Suppliers are company-wide (overview 3.6), so there is no project scope here.
/// </summary>
internal static class ListSuppliers
{
    internal sealed record Response(IReadOnlyList<SupplierView> Items, int Page, int PageSize, int TotalCount);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/suppliers/{supplierId:int}", GetAsync)
            .RequireAnyPermission((ProjectPermissions.Module, PermissionAction.View), (ProjectPermissions.ProcurementModule, PermissionAction.View))
            .WithName("GetSupplier")
            .WithSummary("One supplier with its registration and review (who registered it, what it supplies, the decision)");

        api.MapGet("/suppliers", HandleAsync)
            .RequireAnyPermission((ProjectPermissions.Module, PermissionAction.View), (ProjectPermissions.ProcurementModule, PermissionAction.View))
            .WithName("ListSuppliers")
            .WithSummary("List the company's suppliers (search: names or phone; status: Active, Inactive, PendingReview or Rejected; kind; projectId: registered for that project)");
    }

    /// <summary>Like the list, one supplier is company-wide: everyone who sees suppliers sees it, whatever its status.</summary>
    internal static async Task<Results<Ok<SupplierView>, ProblemHttpResult>> GetAsync(
        int supplierId, ProjectsDbContext db, Access.Contracts.IUserDirectory users, CancellationToken cancellationToken)
    {
        var supplier = await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == supplierId, cancellationToken);
        return supplier is null
            ? CoreProblems.SupplierNotFound()
            : TypedResults.Ok((await SupplierView.ListAsync(db, users, [supplier], cancellationToken))[0]);
    }

    internal static async Task<Results<Ok<Response>, ValidationProblem>> HandleAsync(
        ProjectsDbContext db,
        Access.Contracts.IUserDirectory users,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? kind = null,
        int? projectId = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);

        SupplierStatus? statusFilter = null;
        if (Input.Clean(status) is { } statusText)
        {
            if (Input.TryParseName<SupplierStatus>(statusText, out var parsed))
            {
                statusFilter = parsed;
            }
            else
            {
                errors.Add("status", "status must be Active, Inactive, PendingReview or Rejected.");
            }
        }

        SupplierKind? kindFilter = null;
        if (Input.Clean(kind) is { } kindText)
        {
            if (Input.TryParseName<SupplierKind>(kindText, out var parsed))
            {
                kindFilter = parsed;
            }
            else
            {
                errors.Add("kind", $"kind must be one of: {string.Join(", ", Enum.GetNames<SupplierKind>())}.");
            }
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var query = SupplierQueries.Search(db, Input.Clean(search), statusFilter, kindFilter);
        if (projectId is { } registeredFor)
        {
            query = query.Where(supplier => supplier.ProjectId == registeredFor);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var suppliers = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);

        return TypedResults.Ok(new Response(await SupplierView.ListAsync(db, users, suppliers, cancellationToken), page, pageSize, totalCount));
    }
}
