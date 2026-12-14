using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Reviews;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>
/// <c>POST /api/projects/{pid}/equipment-rentals/{id}/extensions</c>: ask to extend an active rental to a new expected
/// end, for more billable hours, days or months at the agreement rate (or a revised one). Nothing changes until someone
/// else approves it; the original terms are never edited.
/// </summary>
/// <remarks>409 <c>extension_pending</c> while another extension waits; 409 <c>invalid_status</c> after the return.</remarks>
internal static class RequestRentalExtension
{
    internal sealed record Request(Guid? IdempotencyKey, string? NewExpectedEndDate, decimal? AdditionalQuantity, decimal? Rate, string? Reason);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals/{agreementId:int}/extensions", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Edit)
            .WithName("RequestEquipmentRentalExtension")
            .WithSummary("Ask to extend a rental: new expected end, additional billable quantity, optional revised rate, reason (waits for approval). 409 extension_pending");

    internal static async Task<Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId, int agreementId, Request request, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users,
        ISupplierDirectory suppliers, IProjectItems projectItems, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var newEnd = Input.RequiredDate(request.NewExpectedEndDate, errors, "newExpectedEndDate", "The new expected end");
        var quantity = NumberInput.RequiredQuantity(request.AdditionalQuantity, errors, "additionalQuantity", "The additional billable quantity");
        var rate = NumberInput.OptionalMoney(request.Rate, errors, "rate", "The rate");

        return await RentalChangeRequest.HandleAsync(
            RentalChangeKind.Extension, projectId, agreementId, request.IdempotencyKey, request.Reason, errors, httpContext, db, access, users, suppliers,
            projectItems, clock, log,
            (terms, change) =>
            {
                if (terms.Status != RentalAgreementStatus.Active)
                {
                    return FleetProblems.WrongStatus("The machine was returned. A returned rental can't be extended; add a charge instead.");
                }

                if (RentalAgreementRules.HasPendingExtension(terms))
                {
                    return FleetProblems.ExtensionWaiting();
                }

                var current = RentalAgreementRules.CurrentExpectedEnd(terms);
                if (newEnd <= current)
                {
                    errors.Add("newExpectedEndDate", $"The new expected end must be after the current one, {current:yyyy-MM-dd}.");
                    return FleetProblems.Validation(errors);
                }

                var agreedRate = rate ?? terms.Rate;
                var amount = RentalAgreementRules.ExtensionAmount(quantity!.Value, agreedRate);
                if (amount <= 0 || amount > NumberInput.MaxMoney)
                {
                    errors.Add("additionalQuantity", $"The additional amount must be between 0.01 and {NumberInput.MaxMoney:0.00}.");
                    return FleetProblems.Validation(errors);
                }

                change.PreviousExpectedEnd = current;
                change.NewExpectedEnd = newEnd;
                change.Quantity = quantity;
                change.Rate = agreedRate;
                change.Amount = amount;
                return null;
            },
            cancellationToken);
    }
}

/// <summary>
/// <c>POST /api/projects/{pid}/equipment-rentals/{id}/charges</c>: ask to add an extra charge to a rental (transport,
/// damage at the return, ...). Counts in the commitment only once someone else approves it. Allowed after the return.
/// </summary>
internal static class RequestRentalCharge
{
    internal sealed record Request(Guid? IdempotencyKey, decimal? Amount, string? Reason, string? ChargeType = null);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals/{agreementId:int}/charges", HandleAsync)
            .WithName("RequestEquipmentRentalCharge")
            .WithSummary("Ask to add an extra charge to a rental (amount and reason; waits for its stage-3 review). Equipment Create or Edit on a usage-billed rental; Edit on an older one");

    internal static async Task<Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId, int agreementId, Request request, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users,
        ISupplierDirectory suppliers, IProjectItems projectItems, CompanyClock clock, FleetLog log, IExecutiveCheck executives, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller || !caller.CanRecordCosts)
        {
            return ApiProblem.ForbiddenResult("Adding a charge needs equipment Create or Edit.");
        }

        var errors = new ValidationErrors();
        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var chargeType = Input.OptionalName<ChargeType>(request.ChargeType, errors, "chargeType");

        // Owner decision 2026-12-12: an active Executive's charge on a usage-billed agreement counts at once. Asked only
        // once the form is valid and the agreement found, so an empty form never reaches the database.
        return await RentalChangeRequest.HandleAsync(
            RentalChangeKind.Charge, projectId, agreementId, request.IdempotencyKey, request.Reason, errors, httpContext, db, access, users, suppliers,
            projectItems, clock, log,
            (terms, change) =>
            {
                // An older (invoice-billed) rental's charges stay with equipment Edit.
                if (terms.RateBasis is not null && !caller.Can(PermissionAction.Edit))
                {
                    return ApiProblem.ForbiddenResult("Adding a charge to this rental needs equipment Edit.");
                }

                change.Amount = amount!.Value;
                change.ChargeType = chargeType;
                return null;
            },
            cancellationToken,
            // Counts at once only when the machine's registration (stage 1) is approved (the review keeps its order).
            async token => await StagesApprovedAsync(db, agreementId, token) && await FleetExecutive.IsActiveAsync(httpContext.User, executives, token));
    }

    internal static async Task<bool> StagesApprovedAsync(FleetDbContext db, int agreementId, CancellationToken cancellationToken)
    {
        var registration = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.Id == agreementId)
            .Select(agreement => (StageStatus?)db.Equipment.Where(machine => machine.Id == agreement.EquipmentId).Select(machine => machine.RegistrationStatus).First())
            .SingleOrDefaultAsync(cancellationToken);
        return registration == StageStatus.Approved;
    }
}

/// <summary>The one request flow behind extensions and charges: validation, scope, the project lock, the key.</summary>
internal static class RentalChangeRequest
{
    public static async Task<Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        RentalChangeKind kind,
        int projectId,
        int agreementId,
        Guid? idempotencyKey,
        string? reasonText,
        ValidationErrors errors,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        CompanyClock clock,
        FleetLog log,
        Func<RentalTermsRow, EquipmentRentalChange, ProblemOrValidation?> fill,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<bool>>? executiveNow = null)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var reason = Input.RequiredText(reasonText, EquipmentRentalChangeConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        if (idempotencyKey is null || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the app for this form.");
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

        var key = idempotencyKey!.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var terms = await RentalAgreementQueries.TermsAsync(db, projectId, agreementId, cancellationToken);
        if (terms is null)
        {
            return FleetProblems.RentalNotFound();
        }

        // A resend of the same form answers with the agreement as it is now.
        if (await db.EquipmentRentalChanges.AsNoTracking().AnyAsync(change => change.IdempotencyKey == key, cancellationToken))
        {
            var sameAgreement = await db.EquipmentRentalChanges.AsNoTracking().AnyAsync(change => change.IdempotencyKey == key && change.AgreementId == agreementId, cancellationToken);
            return sameAgreement
                ? TypedResults.Ok((await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreementId, caller.SeesMoney, clock, cancellationToken))!)
                : FleetProblems.Conflict(FleetProblems.IdempotencyKeyReused, "This form was already used for another rental.");
        }

        // A charge on a usage-billed agreement (no rate basis) by an active Executive is approved at once.
        var approveNow = kind == RentalChangeKind.Charge && terms.RateBasis is null && executiveNow is not null && await executiveNow(cancellationToken);
        var now = clock.UtcNow;
        var change = new EquipmentRentalChange
        {
            AgreementId = agreementId,
            Kind = kind,
            Reason = reason!,
            Status = approveNow ? RentalChangeStatus.Approved : RentalChangeStatus.Requested,
            IdempotencyKey = key,
            RequestedAt = now,
            RequestedBy = caller.UserId,
            DecidedAt = approveNow ? now : null,
            DecidedBy = approveNow ? caller.UserId : null,
            DecisionNote = approveNow ? OwnerAccountRules.ExecutiveAtOnceNote : null,
        };
        if (fill(terms, change) is { } refused)
        {
            return refused.Result;
        }

        db.EquipmentRentalChanges.Add(change);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentRentalChangeConfiguration.OpenExtensionIndex))
        {
            return FleetProblems.ExtensionWaiting();
        }

        await transaction.CommitAsync(cancellationToken);
        log.RentalChangeRequested(caller.UserId, projectId, agreementId, change.Id, kind.ToString());

        var details = await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreementId, caller.SeesMoney, clock, cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}", details!);
    }
}

/// <summary>Either a 409/404 problem or field errors, as a change request's own rules answer.</summary>
internal sealed class ProblemOrValidation
{
    private ProblemOrValidation(Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult> result) => Result = result;

    public Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult> Result { get; }

    public static implicit operator ProblemOrValidation(ProblemHttpResult problem) => new(problem);

    public static implicit operator ProblemOrValidation(ValidationProblem problem) => new(problem);
}

/// <summary>The body of approve and reject. The note is required to reject.</summary>
internal sealed record RentalChangeDecisionRequest(string? Note, string? RowVersion);

/// <summary><c>POST …/equipment-rentals/{id}/changes/{changeId}/approve</c>: the change joins the commitment.</summary>
internal static class ApproveRentalChange
{
    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals/{agreementId:int}/changes/{changeId:int}/approve", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("ApproveEquipmentRentalChange")
            .WithSummary("Approve an extension or charge of a rental (not your own): it joins the commitment; an extension moves the expected end. 409 own_record, extension_stale");

    internal static Task<Results<Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId, int agreementId, int changeId, RentalChangeDecisionRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access,
        IUserDirectory users, ISupplierDirectory suppliers, IProjectItems projectItems, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
        RentalChangeDecisionFlow.HandleAsync(RentalChangeStatus.Approved, projectId, agreementId, changeId, request, httpContext, db, access, users, suppliers, projectItems, clock, log, cancellationToken);
}

/// <summary><c>POST …/equipment-rentals/{id}/changes/{changeId}/reject</c>: final; never part of the commitment.</summary>
internal static class RejectRentalChange
{
    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals/{agreementId:int}/changes/{changeId:int}/reject", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("RejectEquipmentRentalChange")
            .WithSummary("Reject an extension or charge of a rental (not your own; a note is required)");

    internal static Task<Results<Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId, int agreementId, int changeId, RentalChangeDecisionRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access,
        IUserDirectory users, ISupplierDirectory suppliers, IProjectItems projectItems, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
        RentalChangeDecisionFlow.HandleAsync(RentalChangeStatus.Rejected, projectId, agreementId, changeId, request, httpContext, db, access, users, suppliers, projectItems, clock, log, cancellationToken);
}

/// <summary>
/// The decision flow: equipment Approve, never the requester, once, under the project lock (so a rental invoice
/// can't be checked against the commitment while it changes). An extension is approved only while it still starts
/// from the agreement's current expected end.
/// </summary>
internal static class RentalChangeDecisionFlow
{
    public static async Task<Results<Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        RentalChangeStatus outcome,
        int projectId,
        int agreementId,
        int changeId,
        RentalChangeDecisionRequest request,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == RentalChangeStatus.Approved
            ? Input.OptionalText(request.Note, EquipmentRentalChangeConfiguration.DecisionNoteMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, EquipmentRentalChangeConfiguration.DecisionNoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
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

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var terms = await RentalAgreementQueries.TermsAsync(db, projectId, agreementId, cancellationToken);
        var change = terms is null
            ? null
            : await db.EquipmentRentalChanges.SingleOrDefaultAsync(candidate => candidate.Id == changeId && candidate.AgreementId == agreementId, cancellationToken);
        if (terms is null || change is null)
        {
            return terms is null ? FleetProblems.RentalNotFound() : FleetProblems.RentalChangeNotFound();
        }

        // A charge is money (stage 3, owner request 2026-12-14): an Accountant or an Executive decides it, after the
        // machine's registration (stage 1). A charge is an amount, not a rate, so it has no price stage of its own.
        if (change.Kind == RentalChangeKind.Charge && terms.RateBasis is null)
        {
            if (!await ReviewRules.IsFinancialReviewerAsync(caller, httpContext.User, httpContext.RequestServices.GetRequiredService<IExecutiveCheck>(), cancellationToken))
            {
                log.ActionRefused(caller.UserId, $"Decide{outcome}RentalChange", "not an Accountant or active Executive");
                return FleetProblems.FinancialReviewerOnly();
            }

            if (change.Status != RentalChangeStatus.Requested)
            {
                return await ReviewRules.AlreadyDecidedAsync(db, users, ReviewStage.Charge, changeId, change.Status.ToString(), cancellationToken);
            }

            if (outcome == RentalChangeStatus.Approved && !await RequestRentalCharge.StagesApprovedAsync(db, agreementId, cancellationToken))
            {
                return FleetProblems.StageWaiting(ReviewStage.Registration);
            }
        }

        var rule = terms.Changes.Single(candidate => candidate.Id == changeId);
        switch (RentalAgreementRules.Decide(terms, rule, change.RequestedBy, caller.UserId))
        {
            case RentalChangeDecision.OwnRequest:
                log.ActionRefused(caller.UserId, $"Decide{outcome}RentalChange", "deciding own request");
                return FleetProblems.ReviewerIsRecorder();
            case RentalChangeDecision.WrongStatus:
                return FleetProblems.WrongStatus($"This change was already decided: {change.Status}.");
            case RentalChangeDecision.AgreementReturned when outcome == RentalChangeStatus.Approved:
                return FleetProblems.WrongStatus("The machine was returned, so the extension can't be approved. Reject it.");
            case RentalChangeDecision.Stale when outcome == RentalChangeStatus.Approved:
                return FleetProblems.ExtensionOutdated();
        }

        change.Decide(outcome, caller.UserId, clock.UtcNow, note);
        db.Entry(change).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        if (change.Kind == RentalChangeKind.Charge && terms.RateBasis is null)
        {
            var equipmentId = await db.EquipmentRentalAgreements.Where(agreement => agreement.Id == agreementId).Select(agreement => agreement.EquipmentId).SingleAsync(cancellationToken);
            ReviewHistory.Add(db, ReviewStage.Charge, change.Id, equipmentId, agreementId, projectId,
                outcome == RentalChangeStatus.Approved ? ReviewAction.Approved : ReviewAction.Rejected, caller, clock.UtcNow, note, log);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.RentalChangeDecided(caller.UserId, projectId, agreementId, change.Id, outcome.ToString());

        var details = await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreementId, caller.SeesMoney, clock, cancellationToken);
        return TypedResults.Ok(details!);
    }
}
