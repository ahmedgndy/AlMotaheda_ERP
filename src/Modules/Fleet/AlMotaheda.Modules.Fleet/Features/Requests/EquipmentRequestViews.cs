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

namespace AlMotaheda.Modules.Fleet.Features.Requests;

internal sealed record RequestProjectRef(int Id, string Code, string NameAr, string NameEn);

internal sealed record RequestItemRef(int Id, string NameAr, string NameEn, bool IsActive);

internal sealed record RequestMachineRef(int Id, string AssetNo, string NameAr, string NameEn, string Ownership, string Status);

internal sealed record RequestSupplierRef(int Id, string NameAr, string NameEn);

/// <summary>What the request created once started.</summary>
internal sealed record RequestResult(int EquipmentId, int AssignmentId, int? AgreementId);

/// <summary>
/// One equipment request. Money (rate, rental amount, reference price, fuel estimate) is shown with equipment See money
/// or to the requester, who typed it. The <c>can*</c> flags say what the caller may do now; the server checks again.
/// </summary>
internal sealed record EquipmentRequestView(
    int Id,
    string Number,
    RequestProjectRef Project,
    RequestItemRef? ProjectItem,
    string Kind,
    string Status,
    int Round,
    RequestMachineRef? Equipment,
    string? NameAr,
    string? NameEn,
    string? Category,
    string? TypeName,
    string? SerialNo,
    DateOnly StartDate,
    TimeOnly? StartTime,
    DateOnly? ExpectedEndDate,
    TimeOnly? ExpectedEndTime,
    FleetPerson? Responsible,
    string? OperatorName,
    RequestSupplierRef? Supplier,
    string? ContractNo,
    string? RateBasis,
    decimal? Rate,
    decimal? AgreedQuantity,
    decimal? EstimatedAmount,
    int? PriceItemId,
    string? PriceCheck,
    decimal? ReferenceMaxPrice,
    string? PriceJustification,
    string? PriceCaseStatus,
    int? PriceExceptionId,
    decimal? EstimatedFuelCost,
    string? Notes,
    DateTime RequestedAt,
    FleetPerson RequestedBy,
    DateTime? DecidedAt,
    FleetPerson? DecidedBy,
    string? DecisionNote,
    RequestResult? Result,
    DateTime? StartedAt,
    bool CanDecide,
    bool CanResubmit,
    bool CanCancel,
    bool CanStart,
    string RowVersion,
    string Funding = nameof(RequestFunding.Credit),
    decimal? EstimatedTotal = null);

internal static class EquipmentRequestViews
{
    /// <summary>The requests the caller may see: all of a project with equipment Approve or See money, else only their own.</summary>
    public static bool SeesAll(FleetCaller caller) => caller.Can(PermissionAction.Approve) || caller.SeesMoney;

    public static async Task<IReadOnlyList<EquipmentRequestView>> BuildAsync(
        FleetDbContext db,
        IReadOnlyList<EquipmentRequest> requests,
        FleetCaller caller,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var projectNames = await projects.FindAsync(requests.Select(request => request.ProjectId).Distinct().ToList(), cancellationToken);
        var items = await projects.ItemsAsync(requests.Select(request => request.ProjectItemId).Distinct().ToList(), cancellationToken);
        var people = await Lookups.UsersAsync(
            users, requests.SelectMany(request => new[] { (int?)request.RequestedBy, request.DecidedBy, request.ResponsibleUserId }), cancellationToken);
        var lessors = await Lookups.SuppliersAsync(suppliers, requests.Select(request => request.SupplierId), cancellationToken);
        var machineIds = requests.Select(request => request.EquipmentId ?? request.ResultEquipmentId).OfType<int>().Distinct().ToList();
        var machines = machineIds.Count == 0
            ? new Dictionary<int, RequestMachineRef>()
            : await db.Equipment.AsNoTracking()
                .Where(equipment => machineIds.Contains(equipment.Id))
                .Select(equipment => new RequestMachineRef(equipment.Id, equipment.AssetNo, equipment.NameAr, equipment.NameEn, equipment.Ownership.ToString(), equipment.Status.ToString()))
                .ToDictionaryAsync(machine => machine.Id, cancellationToken);
        var gated = requests.Where(request => request.PriceExceptionId is not null).Select(request => request.Id).ToList();
        var cases = gated.Count == 0
            ? new Dictionary<int, PriceExceptionState>()
            : await priceControl.StatesAsync(PriceExceptionSources.EquipmentRequest, gated, cancellationToken);

        return requests.Select(request =>
        {
            var mine = request.RequestedBy == caller.UserId;
            var money = caller.SeesMoney || mine;
            var project = projectNames.TryGetValue(request.ProjectId, out var name)
                ? new RequestProjectRef(name.Id, name.Code, name.NameAr, name.NameEn)
                : new RequestProjectRef(request.ProjectId, $"#{request.ProjectId}", $"#{request.ProjectId}", $"#{request.ProjectId}");
            var item = items.TryGetValue(request.ProjectItemId, out var found) ? new RequestItemRef(found.Id, found.NameAr, found.NameEn, found.IsActive) : null;
            var machineId = request.EquipmentId ?? request.ResultEquipmentId;
            var lessor = request.SupplierId is { } supplierId && lessors.TryGetValue(supplierId, out var supplier)
                ? new RequestSupplierRef(supplier.Id, supplier.NameAr, supplier.NameEn)
                : null;
            var approver = caller.Can(PermissionAction.Approve) && !mine;
            return new EquipmentRequestView(
                request.Id,
                request.Number,
                project,
                item,
                request.Kind.ToString(),
                request.Status.ToString(),
                request.Round,
                machineId is { } id && machines.TryGetValue(id, out var machine) ? machine : null,
                request.NameAr,
                request.NameEn,
                request.Category?.ToString(),
                request.TypeName,
                request.SerialNo,
                request.StartDate,
                request.StartTime,
                request.ExpectedEndDate,
                request.ExpectedEndTime,
                FleetPerson.FromOptional(request.ResponsibleUserId, people),
                request.OperatorName,
                lessor,
                request.ContractNo,
                request.RateBasis?.ToString(),
                money ? request.Rate : null,
                request.AgreedQuantity,
                money ? request.EstimatedAmount : null,
                request.PriceItemId,
                request.PriceCheck,
                money ? request.ReferenceMaxPrice : null,
                request.PriceJustification,
                request.PriceExceptionId is { } && cases.TryGetValue(request.Id, out var priceCase) ? priceCase.Status : null,
                request.PriceExceptionId,
                money ? request.EstimatedFuelCost : null,
                request.Notes,
                request.RequestedAt,
                FleetPerson.From(request.RequestedBy, people),
                request.DecidedAt,
                FleetPerson.FromOptional(request.DecidedBy, people),
                request.DecisionNote,
                request.ResultAssignmentId is { } assignmentId ? new RequestResult(request.ResultEquipmentId!.Value, assignmentId, request.ResultAgreementId) : null,
                request.StartedAt,
                // Only the Executive Manager decides (the server re-checks it against the database on the decision).
                CanDecide: approver && caller.IsExecutive && !mine && request.Status == EquipmentRequestStatus.Submitted,
                CanResubmit: mine && request.Status == EquipmentRequestStatus.Returned,
                CanCancel: mine && request.Status is EquipmentRequestStatus.Submitted or EquipmentRequestStatus.Returned or EquipmentRequestStatus.Approved,
                CanStart: request.Status == EquipmentRequestStatus.Approved && request.StartDate <= today
                          && (mine || caller.Can(PermissionAction.Edit) || caller.Can(PermissionAction.Approve)),
                RowVersions.Format(request.RowVersion),
                request.Funding.ToString(),
                // Rental total + fuel estimate: what the Executive weighs. An estimate, never a cost or a payment.
                money && request.EstimatedAmount is { } rental ? rental + (request.EstimatedFuelCost ?? 0) : null);
        }).ToList();
    }

    /// <summary>One request on a project the caller can see, or <c>null</c> (also when it is someone else's and the caller sees only their own).</summary>
    public static async Task<EquipmentRequest?> FindAsync(FleetDbContext db, int projectId, int requestId, FleetCaller caller, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.EquipmentRequests : db.EquipmentRequests.AsNoTracking();
        var request = await query.SingleOrDefaultAsync(candidate => candidate.Id == requestId && candidate.ProjectId == projectId, cancellationToken);
        return request is not null && (SeesAll(caller) || request.RequestedBy == caller.UserId) ? request : null;
    }
}

/// <summary>
/// <c>GET /api/projects/{pid}/equipment-requests</c>, <c>GET …/{id}</c> (equipment View, project scope) and
/// <c>GET /api/equipment-requests</c> (the company-wide list on every project the caller can see: the approvers'
/// queue). Without equipment Approve or See money a caller sees only their own requests.
/// </summary>
internal static class ReadEquipmentRequests
{
    internal sealed record Response(IReadOnlyList<EquipmentRequestView> Items, int Page, int PageSize, int TotalCount);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/projects/{projectId:int}/equipment-requests", ListAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListEquipmentRequests")
            .WithSummary("The project's equipment requests (status filter; only your own without equipment Approve or See money)");

        api.MapGet("/projects/{projectId:int}/equipment-requests/{requestId:int}", GetAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentRequest")
            .WithSummary("One equipment request");

        api.MapGet("/equipment-requests", QueueAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListAllEquipmentRequests")
            .WithSummary("Equipment requests on every project you can see (status filter, default the ones waiting for a decision)");
    }

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> ListAsync(
        int projectId,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        CancellationToken cancellationToken,
        string? status = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        var statusFilter = Input.OptionalName<EquipmentRequestStatus>(status, errors, "status");
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        var query = db.EquipmentRequests.AsNoTracking().Where(request => request.ProjectId == projectId);
        return TypedResults.Ok(await PageAsync(db, query, statusFilter, caller, page, pageSize, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken));
    }

    internal static async Task<Results<Ok<EquipmentRequestView>, ProblemHttpResult>> GetAsync(
        int projectId,
        int requestId,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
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

        var request = await EquipmentRequestViews.FindAsync(db, projectId, requestId, caller, tracking: false, cancellationToken);
        if (request is null)
        {
            return FleetProblems.RequestNotFound();
        }

        var views = await EquipmentRequestViews.BuildAsync(db, [request], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken);
        return TypedResults.Ok(views[0]);
    }

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> QueueAsync(
        HttpContext httpContext,
        FleetDbContext db,
        IVisibleProjects visibleProjects,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        CancellationToken cancellationToken,
        string? status = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        var statusFilter = Input.OptionalName<EquipmentRequestStatus>(status, errors, "status") ?? (status is null ? EquipmentRequestStatus.Submitted : null);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var query = db.EquipmentRequests.AsNoTracking();
        if (visible is not null)
        {
            var ids = visible.ToList();
            query = query.Where(request => ids.Contains(request.ProjectId));
        }

        return TypedResults.Ok(await PageAsync(db, query, statusFilter, caller, page, pageSize, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken));
    }

    private static async Task<Response> PageAsync(
        FleetDbContext db,
        IQueryable<EquipmentRequest> query,
        EquipmentRequestStatus? status,
        FleetCaller caller,
        int page,
        int pageSize,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        CancellationToken cancellationToken)
    {
        if (!EquipmentRequestViews.SeesAll(caller))
        {
            query = query.Where(request => request.RequestedBy == caller.UserId);
        }

        if (status is { } wanted)
        {
            query = query.Where(request => request.Status == wanted);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(request => request.RequestedAt).ThenByDescending(request => request.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var items = await EquipmentRequestViews.BuildAsync(db, rows, caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken);
        return new Response(items, page, pageSize, total);
    }
}
