using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Assignments;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.Register;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlMotaheda.Modules.Fleet.Features.Requests;

/// <summary>
/// The manager's decision on an equipment request (equipment Approve, never the requester):
/// <c>POST …/equipment-requests/{id}/approve</c>, <c>/return</c> (back to the requester to correct) and <c>/reject</c>
/// (final; nothing is created). <c>POST …/{id}/start</c> starts an approved request whose day has come.
/// </summary>
/// <remarks>
/// <para>Approving runs the direct actions the module already has, in the request's transaction, so the request and
/// what it makes are saved together or not at all: a company machine is sent to the project
/// (<see cref="AssignEquipment"/>); a new company machine is registered under the asset number the approver gives, then
/// sent; a rental opens its agreement (<see cref="CreateRentalAgreement"/>), registering the rented machine first when
/// it is new. Every check those actions make (machine free, item active, lessor active, start not in the future) is made
/// again here. A request starting later is approved and waits; it is started on its day.</para>
/// <para>A rental whose rate went to the Executive can't be approved while the case is pending or rejected (409
/// <c>price_exception_pending</c> / <c>price_exception_rejected</c>); under the Block policy it is refused outright. The approved
/// rate is the requested one: approval never changes it.</para>
/// </remarks>
internal static class DecideEquipmentRequest
{
    internal sealed record ApproveRequest(string? AssetNo, string? Note, string? RowVersion);

    internal sealed record DecisionRequest(string? Note, string? RowVersion);

    internal sealed record StartRequest(string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/projects/{projectId:int}/equipment-requests/{requestId:int}/approve", ApproveAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("ApproveEquipmentRequest")
            .WithSummary("Approve an equipment request (not the requester); a request starting today or earlier starts now. assetNo is required for a new machine. 409 own_record, price_exception_pending, price_exception_rejected, price_above_range, equipment_assigned, rental_active, asset_no_taken, serial_no_taken");

        api.MapPost("/projects/{projectId:int}/equipment-requests/{requestId:int}/return", ReturnAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("ReturnEquipmentRequest")
            .WithSummary("Send an equipment request back to the requester to correct (note required)");

        api.MapPost("/projects/{projectId:int}/equipment-requests/{requestId:int}/reject", RejectAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("RejectEquipmentRequest")
            .WithSummary("Reject an equipment request (note required); nothing is created");

        api.MapPost("/projects/{projectId:int}/equipment-requests/{requestId:int}/start", StartAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("StartEquipmentRequest")
            .WithSummary("Start an approved request on or after its start date (the requester or an approver). 409 request_starts_later");
    }

    internal static async Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int projectId,
        int requestId,
        ApproveRequest body,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        var note = Input.OptionalText(body.Note, EquipmentRequestConfiguration.NoteMaxLength, errors, "note", "The note");
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var (request, problem) = await LoadAsync(db, access, httpContext, caller, projectId, requestId, writes: true, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        // After the project lookup: a project the caller can't see answers 404 before anything is decided.
        if (!await ExecutiveDecidesAsync(httpContext, caller, cancellationToken))
        {
            return OnlyTheExecutive();
        }

        if (request!.RequestedBy == caller.UserId)
        {
            return FleetProblems.ReviewerIsRecorder();
        }

        if (!request.IsOpen)
        {
            return FleetProblems.RequestClosed(request.Status.ToString());
        }

        var newMachine = request.EquipmentId is null;
        if (newMachine && Input.Clean(body.AssetNo) is null)
        {
            errors.Add("assetNo", "Give the new machine its asset number in the register.");
            return FleetProblems.Validation(errors);
        }

        if (await PriceGateAsync(priceControl, request, cancellationToken) is { } priceProblem)
        {
            return priceProblem;
        }

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Entry(request).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        request.Decide(EquipmentRequestStatus.Approved, caller.UserId, now, note);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        // A rental paid from the requester's custody: its total is held there now, with the approval, once.
        if (RentalCustodyHold.Applies(request))
        {
            try
            {
                await RentalCustodyHold.HoldAsync(httpContext, db, request, clock.Today, caller.UserId, cancellationToken);
            }
            catch (CustodyRefusedException refused)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return ApiProblem.Create(StatusCodes.Status409Conflict, refused.Code, refused.Message);
            }
        }

        if (request.StartDate <= clock.Today)
        {
            if (await ExecuteAsync(request, body.AssetNo, httpContext, db, access, users, suppliers, projectItems, priceControl, clock, log, caller, cancellationToken) is { } failed)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return failed;
            }
        }
        else if (newMachine)
        {
            // Kept for the start: the approver's asset number is part of the decision.
            request.ApprovedAssetNo = Input.Clean(body.AssetNo)!.ToUpperInvariant();
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequestDecided(caller.UserId, projectId, request.Id, nameof(EquipmentRequestStatus.Approved));
        if (request.Status == EquipmentRequestStatus.Started)
        {
            log.EquipmentRequestStarted(caller.UserId, projectId, request.Id, request.ResultEquipmentId!.Value, request.ResultAssignmentId!.Value, request.ResultAgreementId);
        }

        return await ViewAsync(db, request, caller, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken);
    }

    internal static Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> ReturnAsync(
        int projectId, int requestId, DecisionRequest body, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IProjectDirectory projects,
        IProjectItems projectItems, IUserDirectory users, ISupplierDirectory suppliers, IPriceControl priceControl, CompanyClock clock, FleetLog log,
        CancellationToken cancellationToken) =>
        CloseAsync(EquipmentRequestStatus.Returned, projectId, requestId, body, httpContext, db, access, projects, projectItems, users, suppliers, priceControl, clock, log, cancellationToken);

    internal static Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int projectId, int requestId, DecisionRequest body, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IProjectDirectory projects,
        IProjectItems projectItems, IUserDirectory users, ISupplierDirectory suppliers, IPriceControl priceControl, CompanyClock clock, FleetLog log,
        CancellationToken cancellationToken) =>
        CloseAsync(EquipmentRequestStatus.Rejected, projectId, requestId, body, httpContext, db, access, projects, projectItems, users, suppliers, priceControl, clock, log, cancellationToken);

    internal static async Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> StartAsync(
        int projectId,
        int requestId,
        StartRequest body,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var (request, problem) = await LoadAsync(db, access, httpContext, caller, projectId, requestId, writes: true, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (request!.RequestedBy != caller.UserId && !caller.Can(PermissionAction.Approve) && !caller.Can(PermissionAction.Edit))
        {
            return FleetProblems.RequestNotFound();
        }

        if (request.Status != EquipmentRequestStatus.Approved)
        {
            return FleetProblems.RequestNotApproved(request.Status.ToString());
        }

        if (request.StartDate > clock.Today)
        {
            return FleetProblems.StartsLater(request.StartDate);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Entry(request).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        if (await ExecuteAsync(request, request.ApprovedAssetNo, httpContext, db, access, users, suppliers, projectItems, priceControl, clock, log, caller, cancellationToken) is { } failed)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return failed;
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequestStarted(caller.UserId, projectId, request.Id, request.ResultEquipmentId!.Value, request.ResultAssignmentId!.Value, request.ResultAgreementId);
        return await ViewAsync(db, request, caller, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken);
    }

    private static async Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> CloseAsync(
        EquipmentRequestStatus outcome,
        int projectId,
        int requestId,
        DecisionRequest body,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        var note = Input.RequiredText(body.Note, EquipmentRequestConfiguration.NoteMaxLength, errors, "note", "The reason");
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var (request, problem) = await LoadAsync(db, access, httpContext, caller, projectId, requestId, writes: false, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        // After the project lookup: a project the caller can't see answers 404 before anything is decided.
        if (!await ExecutiveDecidesAsync(httpContext, caller, cancellationToken))
        {
            return OnlyTheExecutive();
        }

        if (request!.RequestedBy == caller.UserId)
        {
            return FleetProblems.ReviewerIsRecorder();
        }

        if (!request.IsOpen)
        {
            return FleetProblems.RequestClosed(request.Status.ToString());
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Entry(request).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        if (outcome == EquipmentRequestStatus.Rejected)
        {
            // A rejected request is closed for good: its price case (if any) has nothing left to decide.
            await priceControl.WithdrawExceptionsAsync(PriceExceptionSources.EquipmentRequest, request.Id, caller.UserId, SharedTransaction.Of(db), cancellationToken);
        }

        request.Decide(outcome, caller.UserId, clock.UtcNow, note);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequestDecided(caller.UserId, projectId, request.Id, outcome.ToString());
        return await ViewAsync(db, request, caller, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken);
    }

    /// <summary>
    /// Creates what the approved request asks for, in the open transaction, and marks it started. Returns the problem
    /// of the first action that refused; the caller then rolls everything back.
    /// </summary>
    private static async Task<ProblemHttpResult?> ExecuteAsync(
        EquipmentRequest request,
        string? assetNo,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        FleetCaller caller,
        CancellationToken cancellationToken)
    {
        var start = request.StartDate.ToString("yyyy-MM-dd");
        int equipmentId, assignmentId;
        int? agreementId = null;

        if (request.Kind == EquipmentRequestKind.Rental)
        {
            var rent = new CreateRentalAgreement.Request(
                request.IdempotencyKey,
                request.EquipmentId,
                request.EquipmentId is null
                    ? new CreateRentalAgreement.NewEquipmentRequest(assetNo, request.NameAr, request.NameEn, request.Category?.ToString(), request.TypeName, request.SerialNo, nameof(EquipmentCondition.Good))
                    : null,
                request.SupplierId,
                request.ContractNo,
                request.RateBasis?.ToString(),
                request.Rate,
                start,
                request.ExpectedEndDate?.ToString("yyyy-MM-dd"),
                request.AgreedQuantity,
                request.ProjectItemId,
                request.PriceItemId,
                request.ResponsibleUserId,
                request.OperatorName,
                Notes(request),
                request.StartTime?.ToString("HH:mm"),
                request.ExpectedEndTime?.ToString("HH:mm"),
                request.EstimatedFuelCost);
            if (request.EquipmentId is null
                && await EquipmentQueries.WithSerialNo(db, request.SerialNo).Select(equipment => equipment.AssetNo).FirstOrDefaultAsync(cancellationToken) is { } same)
            {
                return FleetProblems.SerialNoAlreadyUsed(same);
            }

            var rented = await CreateRentalAgreement.RentAsync(
                request.ProjectId, rent, httpContext, db, access, users, suppliers, projectItems, priceControl, clock, log, registrationApproved: true, cancellationToken);
            switch (rented.Result)
            {
                case Created<RentalAgreementDetails> created:
                    (equipmentId, assignmentId, agreementId) = (created.Value!.EquipmentId, created.Value.AssignmentId, created.Value.Id);
                    break;
                case Ok<RentalAgreementDetails>:
                    return FleetProblems.Conflict(FleetProblems.IdempotencyKeyReused, "This rental was already created.");
                case ValidationProblem invalid:
                    return TypedResults.Problem(invalid.ProblemDetails);
                default:
                    return (ProblemHttpResult)rented.Result;
            }
        }
        else
        {
            if (request.Kind == EquipmentRequestKind.NewCompanyEquipment)
            {
                var registered = await RegisterAsync(request, assetNo, db, caller, clock, log, cancellationToken);
                if (registered.Problem is not null)
                {
                    return registered.Problem;
                }

                equipmentId = registered.EquipmentId;
            }
            else
            {
                equipmentId = request.EquipmentId!.Value;
            }

            var assign = new AssignEquipment.Request(
                equipmentId, request.ResponsibleUserId, request.OperatorName, start, Notes(request), request.ProjectItemId, request.EstimatedFuelCost);
            var assigned = await AssignEquipment.HandleAsync(request.ProjectId, assign, httpContext, db, access, users, suppliers, projectItems, clock, log, cancellationToken);
            switch (assigned.Result)
            {
                case Created<EquipmentAssignmentView> created:
                    assignmentId = created.Value!.Id;
                    break;
                case ValidationProblem invalid:
                    return TypedResults.Problem(invalid.ProblemDetails);
                default:
                    return (ProblemHttpResult)assigned.Result;
            }
        }

        request.MarkStarted(caller.UserId, clock.UtcNow, equipmentId, assignmentId, agreementId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        return null;
    }

    /// <summary>The approver's decision registers the new company machine: owned, in good condition, in service.</summary>
    private static async Task<(int EquipmentId, ProblemHttpResult? Problem)> RegisterAsync(
        EquipmentRequest request, string? assetNo, FleetDbContext db, FleetCaller caller, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var fields = EquipmentFields.Validate(
            new CreateEquipment.Request(
                assetNo, request.NameAr, request.NameEn, request.Category?.ToString(), request.TypeName, request.SerialNo,
                nameof(EquipmentOwnership.Owned), nameof(EquipmentCondition.Good), nameof(EquipmentStatus.InService), null, null),
            errors);
        if (errors.HasErrors)
        {
            return (0, TypedResults.Problem(FleetProblems.Validation(errors).ProblemDetails));
        }

        if (await db.Equipment.AnyAsync(equipment => equipment.AssetNo == fields!.AssetNo, cancellationToken))
        {
            return (0, FleetProblems.AssetNoAlreadyUsed());
        }

        if (await EquipmentQueries.WithSerialNo(db, fields!.SerialNo).Select(equipment => equipment.AssetNo).FirstOrDefaultAsync(cancellationToken) is { } same)
        {
            return (0, FleetProblems.SerialNoAlreadyUsed(same));
        }

        var equipment = new Equipment { CreatedAt = clock.UtcNow, CreatedBy = caller.UserId };
        fields.ApplyTo(equipment);
        db.Equipment.Add(equipment);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentConfiguration.AssetNoIndex))
        {
            return (0, FleetProblems.AssetNoAlreadyUsed());
        }

        log.EquipmentCreated(caller.UserId, equipment.Id, equipment.Ownership.ToString());
        return (equipment.Id, null);
    }

    /// <summary>
    /// A rental's rate as the approver sees it: refused under the Block policy, waiting while its case is pending or
    /// rejected. A rental without a reference passes (the approver sees "no reference" on the request).
    /// </summary>
    /// <summary>
    /// Every equipment request is decided by the Executive Manager (owner, 2026-10-30): equipment Approve is not enough.
    /// The token's role is checked against the database (an active Executive on a live session), never the request.
    /// </summary>
    private static async Task<bool> ExecutiveDecidesAsync(HttpContext httpContext, FleetCaller caller, CancellationToken cancellationToken) =>
        caller.IsExecutive
        && httpContext.User.GetSessionId() is { } session
        && await httpContext.RequestServices.GetRequiredService<IExecutiveCheck>().IsActiveExecutiveAsync(caller.UserId, session, cancellationToken);

    private static ProblemHttpResult OnlyTheExecutive() =>
        ApiProblem.ForbiddenResult("Only the Executive Manager approves, returns or rejects an equipment request.");

    private static async Task<ProblemHttpResult?> PriceGateAsync(IPriceControl priceControl, EquipmentRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind != EquipmentRequestKind.Rental || request.PriceItemId is not { } priceItemId)
        {
            return null;
        }

        var unit = EquipmentPricing.UnitOf(request.RateBasis!.Value);
        var verdict = await priceControl.CheckAsync(
            new PriceCheckRequest(priceItemId, request.SupplierId, request.StartDate, unit, request.Rate!.Value, request.AgreedQuantity!.Value), cancellationToken);
        if (verdict.IsAboveRange && verdict.Blocked)
        {
            return FleetProblems.PriceBlocked(request.Rate.Value, verdict.MaxPrice ?? 0, unit);
        }

        var states = await priceControl.StatesAsync(PriceExceptionSources.EquipmentRequest, [request.Id], cancellationToken);
        if (states.TryGetValue(request.Id, out var state))
        {
            if (state.Status == "Pending")
            {
                return FleetProblems.RequestPriceCasePending();
            }

            if (state.Status == "Rejected")
            {
                return FleetProblems.RequestPriceCaseRejected();
            }
        }
        else if (verdict.IsAboveRange && verdict.Gates)
        {
            // Above range since it was sent (the range changed) and no case was opened: the requester must resend it.
            return FleetProblems.RequestPriceCasePending();
        }

        return null;
    }

    private static async Task<(EquipmentRequest? Request, ProblemHttpResult? Problem)> LoadAsync(
        FleetDbContext db, IProjectAccess access, HttpContext httpContext, FleetCaller caller, int projectId, int requestId, bool writes, CancellationToken cancellationToken)
    {
        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return (null, FleetProblems.ProjectNotFound());
        }

        if (writes && project.WritesBlocked)
        {
            return (null, FleetProblems.CompletedProject());
        }

        var request = await EquipmentRequestViews.FindAsync(db, projectId, requestId, caller, tracking: true, cancellationToken);
        return request is null ? (null, FleetProblems.RequestNotFound()) : (request, null);
    }

    private static string? Notes(EquipmentRequest request) => request.Notes ?? $"Equipment request {request.Number}";

    private static async Task<Ok<EquipmentRequestView>> ViewAsync(
        FleetDbContext db, EquipmentRequest request, FleetCaller caller, IProjectDirectory projects, IProjectItems projectItems, IUserDirectory users,
        ISupplierDirectory suppliers, IPriceControl priceControl, CompanyClock clock, CancellationToken cancellationToken) =>
        TypedResults.Ok((await EquipmentRequestViews.BuildAsync(db, [request], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken))[0]);
}
