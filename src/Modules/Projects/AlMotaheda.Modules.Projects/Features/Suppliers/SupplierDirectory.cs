using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

internal sealed record DirectoryProjectRef(int Id, string Code, string NameAr, string NameEn);

/// <param name="Materials">What it supplies on these projects: agreement materials and ordered materials, each with its unit.</param>
/// <param name="OpenOrders">Supply orders not fully delivered on these projects.</param>
/// <param name="MyOpenRequests">The caller's own supply requests to it that wait for review or delivery.</param>
internal sealed record SupplierDirectoryItem(
    int Id,
    string NameAr,
    string NameEn,
    string Kind,
    string Status,
    string? Phone,
    bool Usable,
    IReadOnlyList<DirectoryProjectRef> Projects,
    IReadOnlyList<DirectoryMaterial> Materials,
    int OpenOrders,
    int MyOpenRequests);

internal sealed record DirectoryMaterial(string Name, string Unit, int? PriceItemId);

/// <summary>One order line on a project, as anyone on the project sees it: quantities always, money only with See money or on one's own request.</summary>
internal sealed record ProfileOrderLine(
    int OrderId,
    string OrderNumber,
    int? RequisitionId,
    int ProjectId,
    int? ProjectItemId,
    string? ProjectItemNameAr,
    string? ProjectItemNameEn,
    string? MainItemNameAr,
    string? MainItemNameEn,
    string Description,
    string Unit,
    decimal Ordered,
    decimal Delivered,
    decimal Accepted,
    decimal PendingInspection,
    decimal Remaining,
    decimal Invoiced,
    string Status,
    decimal? UnitPrice,
    decimal? OrderedValue);

internal sealed record ProfileSupplyRequest(int Id, string Number, int ProjectId, string Status, bool Mine, DateTime CreatedAt, decimal? Total, int? OrderId, IReadOnlyList<SupplyRequestLineSummary> Lines);

internal sealed record ProfileAgreement(int Id, int ProjectId, string MaterialName, string Unit, decimal? AgreedQuantity, decimal? AgreedUnitPrice, string Status);

/// <param name="CanSeeAccount">The caller may open the supplier's company account (projects See money); engineers can't.</param>
internal sealed record SupplierProjectProfile(
    int Id,
    string NameAr,
    string NameEn,
    string Kind,
    string Status,
    string? Phone,
    string? SuppliedItems,
    bool Usable,
    bool CanSeeAccount,
    IReadOnlyList<DirectoryProjectRef> Projects,
    IReadOnlyList<DirectoryMaterial> Materials,
    IReadOnlyList<ProfileAgreement> Agreements,
    IReadOnlyList<ProfileOrderLine> Orders,
    IReadOnlyList<ProfileSupplyRequest> SupplyRequests);

/// <summary>
/// The engineer's supplier directory (projects View): <c>GET /api/suppliers/my-projects</c> lists the suppliers that deal
/// with the projects the caller may open (an agreement, a supply or expense record, an order or a supply request, or
/// registered for the project); <c>GET /api/suppliers/{id}/project-profile</c> opens one of them on those projects only:
/// what it supplies and in which unit, the orders with ordered, delivered, accepted and remaining quantities, and the
/// supply requests (the caller's own marked). No company-wide balance, no other project: the company account stays
/// behind projects See money (<see cref="SupplierAccounts"/>).
/// </summary>
internal static class SupplierDirectory
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/suppliers/my-projects", ListAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListMyProjectSuppliers")
            .WithSummary("The suppliers dealing with the projects you can open (projectId, search), with materials and open orders; no balances");

        api.MapGet("/suppliers/{supplierId:int}/project-profile", ProfileAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("GetSupplierProjectProfile")
            .WithSummary("One supplier on the projects you can open: materials and units, orders with delivered and remaining quantities, supply requests (projectId)");
    }

    internal sealed record Response(IReadOnlyList<SupplierDirectoryItem> Items);

    internal static async Task<Results<Ok<Response>, ProblemHttpResult>> ListAsync(
        HttpContext httpContext, ProjectsDbContext db, IVisibleProjects visibleProjects, ISupplierOrders orders, CancellationToken cancellationToken,
        int? projectId = null, string? search = null)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var projectIds = await ScopeAsync(db, visibleProjects, httpContext, projectId, cancellationToken);
        if (projectIds is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        var (links, lines, requests) = await DealingsAsync(db, orders, projectIds, null, cancellationToken);
        var supplierIds = links.Select(link => link.SupplierId).Distinct().ToList();
        var term = Input.Clean(search);
        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(supplier => supplierIds.Contains(supplier.Id))
            .Where(supplier => term == null || supplier.NameAr.Contains(term) || supplier.NameEn.Contains(term) || (supplier.Phone != null && supplier.Phone.Contains(term)))
            .OrderBy(supplier => supplier.NameAr)
            .ToListAsync(cancellationToken);
        var projects = await ProjectRefsAsync(db, links.Select(link => link.ProjectId).Distinct().ToList(), cancellationToken);

        var items = suppliers.Select(supplier =>
        {
            var own = links.Where(link => link.SupplierId == supplier.Id).ToList();
            return new SupplierDirectoryItem(
                supplier.Id, supplier.NameAr, supplier.NameEn, supplier.Kind.ToString(), supplier.Status.ToString(), supplier.Phone,
                supplier.Status == SupplierStatus.Active,
                own.Select(link => link.ProjectId).Distinct().Where(projects.ContainsKey).Select(id => projects[id]).OrderBy(project => project.Code).ToList(),
                Materials(own),
                lines.Where(line => line.SupplierId == supplier.Id && line.Status is "Issued" or "PartiallyReceived").Select(line => line.OrderId).Distinct().Count(),
                requests.Count(request => request.SupplierId == supplier.Id && request.CreatedBy == caller.UserId && request.Status is "Submitted" or "Approved" or "Ordered"
                                          && (request.OrderId is null || lines.Any(line => line.OrderId == request.OrderId && line.Status is "Issued" or "PartiallyReceived"))));
        }).ToList();

        return TypedResults.Ok(new Response(items));
    }

    internal static async Task<Results<Ok<SupplierProjectProfile>, ProblemHttpResult>> ProfileAsync(
        int supplierId, HttpContext httpContext, ProjectsDbContext db, IVisibleProjects visibleProjects, ISupplierOrders orders, CancellationToken cancellationToken,
        int? projectId = null)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var supplier = await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == supplierId, cancellationToken);
        var projectIds = await ScopeAsync(db, visibleProjects, httpContext, projectId, cancellationToken);
        if (supplier is null || projectIds is null)
        {
            return CoreProblems.SupplierNotFound();
        }

        var (links, lines, requests) = await DealingsAsync(db, orders, projectIds, supplierId, cancellationToken);

        // A supplier with no dealing on the caller's projects is not part of their directory (the company list still shows it).
        if (links.Count == 0)
        {
            return CoreProblems.SupplierNotFound();
        }

        var seesMoney = caller.Principal.HasPermission(ProjectPermissions.Module, PermissionAction.SeeMoney);
        var mine = requests.Where(request => request.CreatedBy == caller.UserId).Select(request => request.OrderId).OfType<int>().ToHashSet();
        var projects = await ProjectRefsAsync(db, links.Select(link => link.ProjectId).Distinct().ToList(), cancellationToken);
        var itemIds = lines.Select(line => line.ProjectItemId).OfType<int>().Distinct().ToList();
        var items = await db.ProjectItems.AsNoTracking().Where(item => itemIds.Contains(item.Id))
            .Select(item => new { item.Id, item.NameAr, item.NameEn, item.ParentItemId }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var parentIds = items.Values.Select(item => item.ParentItemId).OfType<int>().Distinct().ToList();
        var parents = await db.ProjectItems.AsNoTracking().Where(item => parentIds.Contains(item.Id))
            .Select(item => new { item.Id, item.NameAr, item.NameEn }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var agreements = await db.SupplyAgreements.AsNoTracking()
            .Where(agreement => agreement.SupplierId == supplierId && projectIds.Contains(agreement.ProjectId))
            .OrderByDescending(agreement => agreement.Id)
            .Select(agreement => new ProfileAgreement(agreement.Id, agreement.ProjectId, agreement.MaterialName, agreement.Unit, agreement.AgreedQuantity,
                seesMoney ? agreement.AgreedUnitPrice : null, agreement.Status.ToString()))
            .ToListAsync(cancellationToken);

        var orderViews = lines.Select(line =>
        {
            var item = line.ProjectItemId is { } id ? items.GetValueOrDefault(id) : null;
            var parent = item?.ParentItemId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
            var money = seesMoney || mine.Contains(line.OrderId);
            return new ProfileOrderLine(
                line.OrderId, line.OrderNumber, line.RequisitionId, line.ProjectId, line.ProjectItemId, item?.NameAr, item?.NameEn, parent?.NameAr, parent?.NameEn,
                line.Description, line.Unit, line.OrderedQuantity, line.DeliveredQuantity, line.AcceptedQuantity, line.PendingInspectionQuantity,
                line.Status == "Cancelled" ? 0 : Math.Max(0, line.OrderedQuantity - line.ReceivedQuantity), line.InvoicedQuantity, line.Status,
                money ? line.UnitPrice : null, money ? line.OrderedValue : null);
        }).OrderByDescending(line => line.OrderId).ToList();

        return TypedResults.Ok(new SupplierProjectProfile(
            supplier.Id, supplier.NameAr, supplier.NameEn, supplier.Kind.ToString(), supplier.Status.ToString(), supplier.Phone, supplier.SuppliedItems,
            supplier.Status == SupplierStatus.Active, seesMoney,
            projects.Values.OrderBy(project => project.Code).ToList(),
            Materials(links),
            agreements,
            orderViews,
            requests.Select(request => new ProfileSupplyRequest(
                request.RequisitionId, request.Number, request.ProjectId, request.Status, request.CreatedBy == caller.UserId, request.CreatedAt,
                seesMoney || request.CreatedBy == caller.UserId ? request.Total : null, request.OrderId,
                request.Lines.Select(line => seesMoney || request.CreatedBy == caller.UserId ? line : line with { ProposedUnitPrice = null }).ToList())).ToList()));
    }

    /// <summary>One reason a supplier is in the directory: (supplier, project, material, unit).</summary>
    private sealed record Link(int SupplierId, int ProjectId, string? Material, string? Unit, int? PriceItemId);

    /// <summary>The projects asked about: one the caller may open, or all of them. <c>null</c> when the asked project is out of scope.</summary>
    private static async Task<List<int>?> ScopeAsync(ProjectsDbContext db, IVisibleProjects visibleProjects, HttpContext httpContext, int? projectId, CancellationToken cancellationToken)
    {
        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        if (projectId is { } asked)
        {
            return visible is null || visible.Contains(asked) ? [asked] : null;
        }

        return visible is null ? await db.Projects.AsNoTracking().Select(project => project.Id).ToListAsync(cancellationToken) : visible.ToList();
    }

    private static async Task<(List<Link> Links, List<SupplierOrderLine> Lines, List<SupplyRequestSummary> Requests)> DealingsAsync(
        ProjectsDbContext db, ISupplierOrders orders, List<int> projectIds, int? supplierId, CancellationToken cancellationToken)
    {
        var agreements = await db.SupplyAgreements.AsNoTracking()
            .Where(agreement => projectIds.Contains(agreement.ProjectId) && (supplierId == null || agreement.SupplierId == supplierId))
            .Select(agreement => new Link(agreement.SupplierId, agreement.ProjectId, agreement.MaterialName, agreement.Unit, null))
            .ToListAsync(cancellationToken);
        var records = await db.ProjectExpenses.AsNoTracking()
            .Where(expense => expense.SupplierId != null && projectIds.Contains(expense.ProjectId) && (supplierId == null || expense.SupplierId == supplierId))
            .Select(expense => new { SupplierId = expense.SupplierId!.Value, expense.ProjectId, expense.Kind, expense.ItemName, expense.Unit, expense.PriceItemId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var registered = await db.Suppliers.AsNoTracking()
            .Where(supplier => supplier.ProjectId != null && projectIds.Contains(supplier.ProjectId.Value) && (supplierId == null || supplier.Id == supplierId))
            .Select(supplier => new Link(supplier.Id, supplier.ProjectId!.Value, null, null, null))
            .ToListAsync(cancellationToken);

        var lines = new List<SupplierOrderLine>();
        var requests = new List<SupplyRequestSummary>();
        if (supplierId is { } supplier)
        {
            var scope = projectIds.ToHashSet();
            lines.AddRange((await orders.LinesAsync(null, supplier, cancellationToken)).Where(line => scope.Contains(line.ProjectId)));
            requests.AddRange((await orders.SupplyRequestsAsync(null, supplier, cancellationToken)).Where(request => scope.Contains(request.ProjectId)));
        }
        else
        {
            foreach (var project in projectIds)
            {
                lines.AddRange(await orders.LinesAsync(project, null, cancellationToken));
                requests.AddRange(await orders.SupplyRequestsAsync(project, null, cancellationToken));
            }
        }

        var links = agreements
            .Concat(records.Select(record => new Link(record.SupplierId, record.ProjectId, record.Kind == ExpenseKind.Supply ? record.ItemName : null, record.Unit, record.PriceItemId)))
            .Concat(registered)
            .Concat(lines.Select(line => new Link(line.SupplierId, line.ProjectId, line.Description, line.Unit, line.PriceItemId)))
            .Concat(requests.SelectMany(request => request.Lines.Select(line => new Link(request.SupplierId, request.ProjectId, line.Description, line.Unit, line.PriceItemId))))
            .ToList();
        return (links, lines, requests);
    }

    private static List<DirectoryMaterial> Materials(IEnumerable<Link> links) =>
        links.Where(link => link.Material is not null && link.Unit is not null)
            .GroupBy(link => (link.Material!, link.Unit!))
            .Select(group => new DirectoryMaterial(group.Key.Item1, group.Key.Item2, group.Select(link => link.PriceItemId).FirstOrDefault(id => id != null)))
            .OrderBy(material => material.Name)
            .ToList();

    private static async Task<Dictionary<int, DirectoryProjectRef>> ProjectRefsAsync(ProjectsDbContext db, List<int> ids, CancellationToken cancellationToken) =>
        await db.Projects.AsNoTracking().Where(project => ids.Contains(project.Id))
            .Select(project => new DirectoryProjectRef(project.Id, project.Code, project.NameAr, project.NameEn))
            .ToDictionaryAsync(project => project.Id, cancellationToken);
}
