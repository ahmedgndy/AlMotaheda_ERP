using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>
/// <c>GET /api/projects/{pid}/equipment-rentals</c>: the rental agreements of a project, active first; with
/// <c>includeReturned=true</c> the returned ones too. Rates and figures only with equipment See money.
/// </summary>
internal static class ListRentalAgreements
{
    internal sealed record Item(
        int AssignmentId, int EquipmentId, string AssetNo, string EquipmentNameAr, string EquipmentNameEn, int? ProjectItemId, RentalAgreementSummary Agreement);

    internal sealed record Response(IReadOnlyList<Item> Items, int Page, int PageSize, int TotalCount);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/projects/{projectId:int}/equipment-rentals", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListEquipmentRentals")
            .WithSummary("The rental agreements of a project (includeReturned=true adds the returned ones); money with equipment See money");

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        ISupplierDirectory suppliers,
        CompanyClock clock,
        CancellationToken cancellationToken,
        bool includeReturned = false,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        var query = RentalAgreementQueries.OfProject(db, projectId, includeReturned);
        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var machineIds = rows.Select(row => row.EquipmentId).Distinct().ToList();
        var machineStatus = await db.Equipment.AsNoTracking().Where(machine => machineIds.Contains(machine.Id))
            .ToDictionaryAsync(machine => machine.Id, machine => machine.Status, cancellationToken);
        var invoices = await RentalAgreementViews.InvoicesAsync(db, projectId, rows, cancellationToken);
        var lessors = await Lookups.SuppliersAsync(suppliers, rows.Select(row => (int?)row.SupplierId), cancellationToken);

        var items = rows.Select(row => new Item(
            row.AssignmentId, row.EquipmentId, row.AssetNo, row.EquipmentNameAr, row.EquipmentNameEn, row.ProjectItemId,
            RentalAgreementViews.Summary(row, invoices, lessors, machineStatus.GetValueOrDefault(row.EquipmentId), caller.SeesMoney, clock.Today))).ToList();

        return TypedResults.Ok(new Response(items, page, pageSize, totalCount));
    }
}

/// <summary>
/// <c>GET /api/projects/{pid}/equipment-rentals/{id}</c>: one agreement with its terms, changes, return and, with
/// equipment See money, its figures, its invoices and their payments.
/// </summary>
internal static class GetRentalAgreement
{
    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/projects/{projectId:int}/equipment-rentals/{agreementId:int}", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentRental")
            .WithSummary("A rental agreement: terms, extensions and charges, return, and with See money its commitment, recognized cost, payments and invoices");

    internal static async Task<Results<Ok<RentalAgreementDetails>, ProblemHttpResult>> HandleAsync(
        int projectId,
        int agreementId,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        CompanyClock clock,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        var details = await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreementId, caller.SeesMoney, clock, cancellationToken);
        return details is null ? FleetProblems.RentalNotFound() : TypedResults.Ok(details);
    }
}
