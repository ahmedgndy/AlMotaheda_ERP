using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Register;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Requests;

/// <summary>
/// <c>POST /api/projects/{pid}/equipment-requests</c> (equipment Create, project scope, not completed): ask for a machine
/// on the project. <c>PUT …/{id}</c>: the requester corrects a returned request and sends it again (the same request,
/// next round). <c>POST …/{id}/cancel</c>: the requester withdraws a request not yet started.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>The machine asked for must be free: a company machine in service and on no project (409
///   <c>equipment_assigned</c> / <c>equipment_unavailable</c>), a rented one not under an active agreement (409
///   <c>rental_active</c>), and not already asked for over an overlapping period (409 <c>equipment_requested</c>).
///   It is checked again when the request starts.</item>
///   <item>A new machine whose serial number is already in the register is refused (409 <c>serial_no_taken</c>).</item>
///   <item>A rental's rate goes through Price Control (<see cref="EquipmentRequestPriceControl"/>).</item>
///   <item>A resend with the same <c>idempotencyKey</c> returns the first request (200).</item>
/// </list>
/// </remarks>
internal static class SubmitEquipmentRequest
{
    internal sealed record CancelRequest(string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/projects/{projectId:int}/equipment-requests", SubmitAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("SubmitEquipmentRequest")
            .WithSummary("Ask for a machine on the project: a company machine, a new company machine, or a rental (equipment Create). 409 equipment_assigned, equipment_unavailable, equipment_requested, rental_active, serial_no_taken, price_above_range");

        api.MapPut("/projects/{projectId:int}/equipment-requests/{requestId:int}", ResubmitAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("ResubmitEquipmentRequest")
            .WithSummary("Correct a returned request and send it again (the requester). rowVersion");

        api.MapPost("/projects/{projectId:int}/equipment-requests/{requestId:int}/cancel", CancelAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("CancelEquipmentRequest")
            .WithSummary("Withdraw a request not yet started (the requester). rowVersion");
    }

    internal static async Task<Results<Created<EquipmentRequestView>, Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> SubmitAsync(
        int projectId,
        EquipmentRequestForm form,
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
        if (form.IdempotencyKey is null || form.IdempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the app for this form.");
        }

        var fields = EquipmentRequestFields.Validate(form, clock.Today, errors);
        // Paid from custody: only by someone who may hold a custody on the project (an active member).
        if (fields is { Funding: RequestFunding.Custody } && !await RentalCustodyHold.CanHoldAsync(httpContext, projectId, caller.UserId, cancellationToken))
        {
            errors.Add("funding", "You hold no custody on this project. Choose payment on the lessor's account.");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return FleetProblems.CompletedProject();
        }

        var key = form.IdempotencyKey!.Value;
        if (await RepeatAsync(db, projectId, key, caller, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        var (check, problem) = await CheckAsync(db, projectId, fields!, null, projectItems, users, suppliers, priceControl, errors, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        var request = new EquipmentRequest
        {
            ProjectId = projectId,
            Status = EquipmentRequestStatus.Submitted,
            IdempotencyKey = key,
            RequestedAt = now,
            RequestedBy = caller.UserId,
        };
        fields!.ApplyTo(request);
        EquipmentRequestPriceControl.Apply(request, check);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.EquipmentRequests.Add(request);
        NotifyReviewers(db, await ToldAsync(users, projects, request.ProjectId, cancellationToken), caller.UserId, request, resubmitted: false);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (check is { Gates: true })
            {
                await EquipmentRequestPriceControl.OpenCaseAsync(priceControl, db, request, check, await MachineLabelAsync(db, request, cancellationToken), caller.UserId, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentRequestConfiguration.IdempotencyKeyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            if (await RepeatAsync(db, projectId, key, caller, projects, projectItems, users, suppliers, priceControl, clock, cancellationToken) is { } first)
            {
                return first;
            }

            return FleetProblems.Conflict(FleetProblems.IdempotencyKeyReused, "This request form was already sent for another project.");
        }
        catch (DbUpdateException exception) when (SqlViolations.IsReferenceOrCheck(exception))
        {
            return FleetProblems.ItemRemoved();
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequested(caller.UserId, projectId, request.Kind.ToString(), request.Id);

        var view = (await EquipmentRequestViews.BuildAsync(db, [request], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken))[0];
        return TypedResults.Created($"/api/projects/{projectId}/equipment-requests/{request.Id}", view);
    }

    internal static async Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> ResubmitAsync(
        int projectId,
        int requestId,
        EquipmentRequestForm form,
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
        var rowVersion = RowVersions.Parse(form.RowVersion, errors);
        var fields = EquipmentRequestFields.Validate(form, clock.Today, errors);
        // Paid from custody: only by someone who may hold a custody on the project (an active member).
        if (fields is { Funding: RequestFunding.Custody } && !await RentalCustodyHold.CanHoldAsync(httpContext, projectId, caller.UserId, cancellationToken))
        {
            errors.Add("funding", "You hold no custody on this project. Choose payment on the lessor's account.");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return FleetProblems.CompletedProject();
        }

        var request = await EquipmentRequestViews.FindAsync(db, projectId, requestId, caller, tracking: true, cancellationToken);
        if (request is null)
        {
            return FleetProblems.RequestNotFound();
        }

        if (request.RequestedBy != caller.UserId)
        {
            return FleetProblems.NotTheRequester();
        }

        if (!request.CanMoveTo(EquipmentRequestStatus.Submitted))
        {
            return FleetProblems.RequestClosed(request.Status.ToString());
        }

        if (fields!.Kind != request.Kind)
        {
            errors.Add("kind", "A returned request keeps its kind. Withdraw it and make a new request of another kind.");
            return FleetProblems.Validation(errors);
        }

        var (check, problem) = await CheckAsync(db, projectId, fields, request.Id, projectItems, users, suppliers, priceControl, errors, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Entry(request).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        // The earlier case (if any) is withdrawn; the corrected rate is compared again and opens a new one if needed.
        await priceControl.WithdrawExceptionsAsync(PriceExceptionSources.EquipmentRequest, request.Id, caller.UserId, SharedTransaction.Of(db), cancellationToken);
        fields.ApplyTo(request);
        EquipmentRequestPriceControl.Apply(request, check);
        request.Resubmit(now);
        NotifyReviewers(db, await ToldAsync(users, projects, request.ProjectId, cancellationToken), caller.UserId, request, resubmitted: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (check is { Gates: true })
            {
                await EquipmentRequestPriceControl.OpenCaseAsync(priceControl, db, request, check, await MachineLabelAsync(db, request, cancellationToken), caller.UserId, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsReferenceOrCheck(exception))
        {
            return FleetProblems.ItemRemoved();
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequestResubmitted(caller.UserId, projectId, request.Id, request.Round);

        var view = (await EquipmentRequestViews.BuildAsync(db, [request], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken))[0];
        return TypedResults.Ok(view);
    }

    internal static async Task<Results<Ok<EquipmentRequestView>, ValidationProblem, ProblemHttpResult>> CancelAsync(
        int projectId,
        int requestId,
        CancelRequest body,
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

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        var request = await EquipmentRequestViews.FindAsync(db, projectId, requestId, caller, tracking: true, cancellationToken);
        if (request is null)
        {
            return FleetProblems.RequestNotFound();
        }

        if (request.RequestedBy != caller.UserId)
        {
            return FleetProblems.NotTheRequester();
        }

        if (!request.CanMoveTo(EquipmentRequestStatus.Cancelled))
        {
            return FleetProblems.RequestClosed(request.Status.ToString());
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Entry(request).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        await priceControl.WithdrawExceptionsAsync(PriceExceptionSources.EquipmentRequest, request.Id, caller.UserId, SharedTransaction.Of(db), cancellationToken);
        // An approved rental from custody held its total: cancelling gives it back, once.
        if (request.Status == EquipmentRequestStatus.Approved && RentalCustodyHold.Applies(request))
        {
            await RentalCustodyHold.ReleaseAsync(httpContext, db, request, cancellationToken);
        }

        request.Cancel(clock.UtcNow, note);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.EquipmentRequestCancelled(caller.UserId, projectId, request.Id);

        var view = (await EquipmentRequestViews.BuildAsync(db, [request], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken))[0];
        return TypedResults.Ok(view);
    }

    /// <summary>
    /// The checks that need the database, shared by submit and resubmit: the work item, the responsible person, the
    /// machine (free, of the right ownership, not already asked for), the lessor and Price Control. Field problems go
    /// to <paramref name="errors"/>; conflicts are returned.
    /// </summary>
    internal static async Task<(RequestPriceCheck? Check, ProblemHttpResult? Problem)> CheckAsync(
        FleetDbContext db,
        int projectId,
        EquipmentRequestFields fields,
        int? currentRequestId,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        ValidationErrors errors,
        CancellationToken cancellationToken)
    {
        if (await WorkItemChoice.CheckAsync(projectItems, projectId, fields.ProjectItemId, currentItemId: null, errors, cancellationToken) is { } itemProblem)
        {
            return (null, itemProblem);
        }

        if (fields.ResponsibleUserId is { } responsibleId)
        {
            var people = await users.FindAsync([responsibleId], cancellationToken);
            if (!people.TryGetValue(responsibleId, out var person) || !person.IsActive)
            {
                errors.Add("responsibleUserId", "The user was not found or is disabled.");
            }
        }

        if (fields.SupplierId is { } supplierId)
        {
            SupplierChoice.Check(supplierId, await suppliers.FindAsync([supplierId], cancellationToken), errors, "supplierId");
        }

        if (fields.EquipmentId is { } equipmentId)
        {
            var machine = await db.Equipment.AsNoTracking()
                .Where(equipment => equipment.Id == equipmentId)
                .Select(equipment => new
                {
                    equipment.Ownership,
                    equipment.Category,
                    equipment.Status,
                    OnProject = db.EquipmentAssignments.Any(assignment => assignment.EquipmentId == equipment.Id && assignment.EndDate == null),
                    Rented = db.EquipmentRentalAgreements.Any(agreement => agreement.EquipmentId == equipment.Id && agreement.Status == RentalAgreementStatus.Active),
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (machine is null)
            {
                errors.Add("equipmentId", "The machine was not found in the register.");
                return (null, null);
            }

            if (machine.Category == EquipmentCategory.Vehicle)
            {
                errors.Add("equipmentId", "Vehicles are given to drivers in the fleet, not requested as site equipment.");
                return (null, null);
            }

            if (fields.Kind == EquipmentRequestKind.CompanyEquipment && machine.Ownership != EquipmentOwnership.Owned)
            {
                errors.Add("equipmentId", "This machine is rented, not the company's: make a rental request for it.");
                return (null, null);
            }

            if (fields.Kind == EquipmentRequestKind.Rental && machine.Ownership != EquipmentOwnership.Rented)
            {
                errors.Add("equipmentId", "This machine belongs to the company: request it as company equipment.");
                return (null, null);
            }

            if (machine.Status != EquipmentStatus.InService)
            {
                return (null, FleetProblems.Unavailable(machine.Status.ToString()));
            }

            if (machine.OnProject)
            {
                return (null, FleetProblems.AlreadyAssigned());
            }

            if (machine.Rented)
            {
                return (null, FleetProblems.RentalAlreadyActive());
            }

            if (await OverlappingRequestAsync(db, equipmentId, fields.StartDate, fields.ExpectedEndDate, currentRequestId, cancellationToken) is { } other)
            {
                return (null, FleetProblems.MachineAlreadyRequested(other));
            }
        }
        else if (await EquipmentQueries.WithSerialNo(db, fields.SerialNo).Select(equipment => equipment.AssetNo).FirstOrDefaultAsync(cancellationToken) is { } sameMachine)
        {
            return (null, FleetProblems.SerialNoAlreadyUsed(sameMachine));
        }

        if (errors.HasErrors)
        {
            return (null, null);
        }

        return await EquipmentRequestPriceControl.CheckAsync(priceControl, fields, errors, cancellationToken);
    }

    /// <summary>
    /// The number of another request for the same machine that is waiting or approved and not started, over an
    /// overlapping period (an open end overlaps everything after its start), or <c>null</c>.
    /// </summary>
    internal static Task<string?> OverlappingRequestAsync(
        FleetDbContext db, int equipmentId, DateOnly start, DateOnly? end, int? exceptRequestId, CancellationToken cancellationToken) =>
        db.EquipmentRequests.AsNoTracking()
            .Where(other => other.EquipmentId == equipmentId && other.Id != (exceptRequestId ?? 0)
                            && (other.Status == EquipmentRequestStatus.Submitted || other.Status == EquipmentRequestStatus.Approved)
                            && (end == null || other.StartDate <= end)
                            && (other.ExpectedEndDate == null || other.ExpectedEndDate >= start))
            .Select(other => other.Number)
            .FirstOrDefaultAsync(cancellationToken);

    private static async Task<Ok<EquipmentRequestView>?> RepeatAsync(
        FleetDbContext db,
        int projectId,
        Guid key,
        FleetCaller caller,
        IProjectDirectory projects,
        IProjectItems projectItems,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        CompanyClock clock,
        CancellationToken cancellationToken)
    {
        var first = await db.EquipmentRequests.AsNoTracking()
            .SingleOrDefaultAsync(request => request.IdempotencyKey == key && request.ProjectId == projectId && request.RequestedBy == caller.UserId, cancellationToken);
        return first is null
            ? null
            : TypedResults.Ok((await EquipmentRequestViews.BuildAsync(db, [first], caller, projects, projectItems, users, suppliers, priceControl, clock.Today, cancellationToken))[0]);
    }

    /// <summary>Who decides an equipment request: the active Executives (owner, 2026-10-30).</summary>
    private static async Task<IReadOnlyList<int>> ExecutivesAsync(IUserDirectory users, CancellationToken cancellationToken) =>
        (await users.ListActiveAsync([AccessRoles.Executive], cancellationToken)).Select(user => user.Id).ToList();

    /// <summary>
    /// Who hears of a new or resent request: the Executives, who decide, and the project's managers, who are told and
    /// decide nothing (one decision closes it).
    /// </summary>
    private static async Task<IReadOnlyList<int>> ToldAsync(IUserDirectory users, IProjectDirectory projects, int projectId, CancellationToken cancellationToken) =>
        (await ExecutivesAsync(users, cancellationToken)).Concat(await projects.ManagerIdsAsync(projectId, cancellationToken)).Distinct().ToList();

    private static void NotifyReviewers(FleetDbContext db, IReadOnlyList<int> executives, int actorId, EquipmentRequest request, bool resubmitted) =>
        db.Notify(
            executives, actorId, NoticeTypes.EquipmentRequestSubmitted, request, request.ProjectId,
            resubmitted ? "أعاد {actor} إرسال طلب معدة بعد التصحيح — في انتظار القرار." : "طلب {actor} معدة للمشروع — في انتظار اعتماد المدير التنفيذي.",
            resubmitted ? "{actor} corrected and resent an equipment request — waiting for a decision." : "{actor} asked for a machine on the project — waiting for a decision.");

    /// <summary>What the request is for, for the Executive's price case.</summary>
    internal static async Task<string> MachineLabelAsync(FleetDbContext db, EquipmentRequest request, CancellationToken cancellationToken) =>
        request.EquipmentId is { } equipmentId
            ? await db.Equipment.AsNoTracking().Where(equipment => equipment.Id == equipmentId).Select(equipment => equipment.AssetNo).SingleAsync(cancellationToken)
            : request.NameEn ?? request.NameAr ?? request.TypeName ?? "machine";
}
