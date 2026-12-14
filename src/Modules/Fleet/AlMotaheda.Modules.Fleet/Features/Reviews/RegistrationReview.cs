using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Reviews;

/// <summary>The body of every review decision: the comment (required to reject or return) and the version read.</summary>
internal sealed record ReviewDecisionRequest(string? Note, string? RowVersion);

/// <summary>A machine's registration after a decision.</summary>
internal sealed record RegistrationReviewView(int EquipmentId, string AssetNo, string NameAr, string NameEn, string Status, StageView Registration, string RowVersion);

/// <summary>
/// Stage 1: <c>POST /api/equipment/{id}/registration/approve|reject|return</c>. Equipment Approve, never the submitter,
/// once: the machine must be Pending. Approving makes it a normal machine of the registry; reject or return (a comment
/// is required) sends it back to its submitter, who corrects it in the registry form and so submits it again.
/// </summary>
internal static class RegistrationReview
{
    public static void Map(IEndpointRouteBuilder api)
    {
        foreach (var (verb, outcome) in new[] { ("approve", StageStatus.Approved), ("reject", StageStatus.Rejected), ("return", StageStatus.CorrectionRequested) })
        {
            api.MapPost($"/equipment/{{equipmentId:int}}/registration/{verb}", (int equipmentId, ReviewDecisionRequest request, HttpContext httpContext, FleetDbContext db,
                    IUserDirectory users, IVisibleProjects visibleProjects, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
                    DecideAsync(outcome, equipmentId, request, httpContext, db, users, visibleProjects, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"{char.ToUpperInvariant(verb[0])}{verb[1..]}EquipmentRegistration")
                .WithSummary($"Stage 1: {verb} a rented machine's registration (equipment Approve, not its submitter; a comment is required to reject or return). 409 own_record, already_decided");
        }
    }

    internal static async Task<Results<Ok<RegistrationReviewView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        StageStatus outcome, int equipmentId, ReviewDecisionRequest request, HttpContext httpContext, FleetDbContext db, IUserDirectory users,
        IVisibleProjects visibleProjects, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == StageStatus.Approved
            ? Input.OptionalText(request.Note, EquipmentReviewEntryConfiguration.CommentMaxLength, errors, "note", "The comment")
            : Input.RequiredText(request.Note, EquipmentReviewEntryConfiguration.CommentMaxLength, errors, "note", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (!await VisibleAsync(db, visibleProjects, httpContext, equipmentId, cancellationToken))
        {
            return FleetProblems.EquipmentNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Equipment(equipmentId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var machine = await db.Equipment.SingleOrDefaultAsync(candidate => candidate.Id == equipmentId && candidate.Ownership == EquipmentOwnership.Rented, cancellationToken);
        if (machine is null)
        {
            return FleetProblems.EquipmentNotFound();
        }

        if (machine.RegistrationStatus != StageStatus.Pending)
        {
            return await ReviewRules.AlreadyDecidedAsync(db, users, ReviewStage.Registration, equipmentId, machine.RegistrationStatus.ToString(), cancellationToken);
        }

        var submitter = await ReviewRules.SubmitterAsync(db, ReviewStage.Registration, equipmentId, cancellationToken) ?? machine.CreatedBy;
        if (submitter == caller.UserId)
        {
            log.ActionRefused(caller.UserId, "DecideEquipmentRegistration", "deciding own submission");
            return FleetProblems.ReviewerIsRecorder();
        }

        var now = clock.UtcNow;
        machine.RegistrationStatus = outcome;
        machine.UpdatedAt = now;
        machine.UpdatedBy = caller.UserId;
        db.Entry(machine).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var agreements = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.EquipmentId == equipmentId)
            .Select(agreement => new
            {
                agreement.Id,
                agreement.ProjectId,
                Waiting = db.EquipmentUsages.Any(usage => usage.AgreementId == agreement.Id && usage.Status == RecordStatus.Recorded),
            })
            .ToListAsync(cancellationToken);
        var first = agreements.FirstOrDefault();
        ReviewHistory.Add(db, ReviewStage.Registration, equipmentId, equipmentId, first?.Id, first?.ProjectId,
            outcome switch { StageStatus.Approved => ReviewAction.Approved, StageStatus.Rejected => ReviewAction.Rejected, _ => ReviewAction.CorrectionRequested },
            caller, now, note, log);

        var name = machine.NameAr;
        db.Notify([submitter], caller.UserId, NoticeTypes.EquipmentReviewDecided, machine, first?.ProjectId,
            outcome switch
            {
                StageStatus.Approved => $"اعتُمد تسجيل المعدة «{name}».",
                StageStatus.Rejected => $"رُفض تسجيل المعدة «{name}»: {note}",
                _ => $"أُعيد تسجيل المعدة «{name}» للتصحيح: {note}",
            },
            outcome switch
            {
                StageStatus.Approved => $"The registration of «{machine.NameEn}» was approved.",
                StageStatus.Rejected => $"The registration of «{machine.NameEn}» was rejected: {note}",
                _ => $"The registration of «{machine.NameEn}» was returned for correction: {note}",
            });

        // The machine's operations already recorded can be reviewed as money now: tell the financial reviewers.
        if (outcome == StageStatus.Approved && agreements.Any(agreement => agreement.Waiting))
        {
            var reviewers = (await users.ListActiveAsync([AccessRoles.Accountant, AccessRoles.Executive], cancellationToken)).Select(user => user.Id);
            db.Notify(reviewers, caller.UserId, NoticeTypes.EquipmentReviewWaiting, machine, first?.ProjectId,
                $"تشغيل المعدة «{name}» في انتظار المراجعة المالية.", $"The operations of «{machine.NameEn}» wait for their financial review.");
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
        return TypedResults.Ok(await ViewAsync(db, users, equipmentId, cancellationToken));
    }

    /// <summary>The machine's registration and its review history.</summary>
    internal static async Task<RegistrationReviewView> ViewAsync(FleetDbContext db, IUserDirectory users, int equipmentId, CancellationToken cancellationToken)
    {
        var machine = await db.Equipment.AsNoTracking().SingleAsync(candidate => candidate.Id == equipmentId, cancellationToken);
        var history = await ReviewViews.HistoryAsync(db, users, [(ReviewStage.Registration, equipmentId)], cancellationToken);
        return new RegistrationReviewView(machine.Id, machine.AssetNo, machine.NameAr, machine.NameEn, machine.RegistrationStatus.ToString(),
            ReviewViews.Stage(ReviewStage.Registration, equipmentId, machine.RegistrationStatus.ToString(), history), RowVersions.Format(machine.RowVersion));
    }

    /// <summary>
    /// A machine is visible to the caller when it is on no agreement yet (the registry) or on an agreement of a project
    /// the caller sees.
    /// </summary>
    internal static async Task<bool> VisibleAsync(FleetDbContext db, IVisibleProjects visibleProjects, HttpContext httpContext, int equipmentId, CancellationToken cancellationToken)
    {
        var projects = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.EquipmentId == equipmentId)
            .Select(agreement => agreement.ProjectId).Distinct().ToListAsync(cancellationToken);
        if (projects.Count == 0)
        {
            return true;
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        return visible is null || projects.Any(visible.Contains);
    }
}
