using System.Security.Claims;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Security;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Reviews;

/// <summary>
/// The three-stage review of rented equipment (owner requests, 2026-12-14; doc 16 §10). Stage 1 the machine's
/// registration, stage 2 the price of each operation (in the Price Control Center), stage 3 each operation, fuel,
/// deduction or charge as money.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>Submitting needs equipment Create (or Edit); the submitter never reviews their own submission.</item>
///   <item>Stage 1 is reviewed with equipment Approve. Stage 2 is the Price Control case of an operation whose rate is
///   not an approved price, decided by the Executive in the Price Control Center. Stage 3 is financial: equipment
///   Approve and either the Accountant role or an active Executive. The first decision is final; a second reviewer sees
///   who decided and when.</item>
///   <item>The stages run in order: a later stage can't be approved while an earlier one is not Approved.</item>
///   <item>An active Executive's own submission is approved with it (owner decision 2026-12-12), stage order still applies.</item>
/// </list>
/// </remarks>
internal static class ReviewRules
{
    /// <summary>The earliest stage of an agreement that is not approved yet (the machine's registration), or null.</summary>
    public static ReviewStage? Waiting(StageStatus registration) => registration != StageStatus.Approved ? ReviewStage.Registration : null;

    /// <summary>
    /// The earliest stage an operation waits for: the registration, then its price (a price case pending or rejected in
    /// the Price Control Center), or null when it may be approved as money.
    /// </summary>
    public static ReviewStage? Waiting(StageStatus registration, bool priceOpen) =>
        registration != StageStatus.Approved ? ReviewStage.Registration : priceOpen ? ReviewStage.Price : null;

    /// <summary>Whether the role may decide the financial stage (3).</summary>
    public static bool IsFinancialRole(string role) => role is AccessRoles.Accountant or AccessRoles.Executive;

    /// <summary>
    /// A financial reviewer now: equipment Approve, and the Accountant role or an Executive who is active in the
    /// database (not only in the up-to-15-minute-old token).
    /// </summary>
    public static async Task<bool> IsFinancialReviewerAsync(FleetCaller caller, ClaimsPrincipal principal, IExecutiveCheck executives, CancellationToken cancellationToken) =>
        caller.Can(PermissionAction.Approve)
        && (caller.Role == AccessRoles.Accountant
            || (caller.IsExecutive && await FleetExecutive.IsActiveAsync(principal, executives, cancellationToken)));

    /// <summary>Who submitted the subject last (its first submission, a resubmission or a reopening).</summary>
    public static async Task<int?> SubmitterAsync(FleetDbContext db, ReviewStage stage, int subjectId, CancellationToken cancellationToken) =>
        await db.EquipmentReviewEntries.AsNoTracking()
            .Where(entry => entry.Stage == stage && entry.SubjectId == subjectId
                            && (entry.Action == ReviewAction.Submitted || entry.Action == ReviewAction.Resubmitted || entry.Action == ReviewAction.Reopened))
            .OrderByDescending(entry => entry.Id)
            .Select(entry => (int?)entry.UserId)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>The last decision on the subject (for "already approved by … on …").</summary>
    public static async Task<EquipmentReviewEntry?> LastDecisionAsync(FleetDbContext db, ReviewStage stage, int subjectId, CancellationToken cancellationToken) =>
        await db.EquipmentReviewEntries.AsNoTracking()
            .Where(entry => entry.Stage == stage && entry.SubjectId == subjectId
                            && entry.Action != ReviewAction.Submitted && entry.Action != ReviewAction.Resubmitted && entry.Action != ReviewAction.Reopened)
            .OrderByDescending(entry => entry.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>"Already decided" with who decided and when, read from the history.</summary>
    public static async Task<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult> AlreadyDecidedAsync(
        FleetDbContext db, IUserDirectory users, ReviewStage stage, int subjectId, string status, CancellationToken cancellationToken)
    {
        var last = await LastDecisionAsync(db, stage, subjectId, cancellationToken);
        if (last is null)
        {
            return FleetProblems.DecidedAlready(status, null, null, null);
        }

        var people = await Lookups.UsersAsync(users, [last.UserId], cancellationToken);
        var person = FleetPerson.From(last.UserId, people);
        return FleetProblems.DecidedAlready(status, person.NameEn.Length > 0 ? person.NameEn : person.NameAr, last.Role, last.At);
    }
}

/// <summary>The review history: one row per submission or decision, never changed.</summary>
internal static class ReviewHistory
{
    public static EquipmentReviewEntry Add(
        FleetDbContext db, ReviewStage stage, int subjectId, int equipmentId, int? agreementId, int? projectId, ReviewAction action, FleetCaller caller,
        DateTime at, string? comment, FleetLog? log = null)
    {
        var entry = new EquipmentReviewEntry
        {
            Stage = stage,
            SubjectId = subjectId,
            EquipmentId = equipmentId,
            AgreementId = agreementId,
            ProjectId = projectId,
            Action = action,
            UserId = caller.UserId,
            Role = caller.Role,
            At = at,
            Comment = comment is { Length: > EquipmentReviewEntryConfiguration.CommentMaxLength } ? comment[..EquipmentReviewEntryConfiguration.CommentMaxLength] : comment,
        };
        db.EquipmentReviewEntries.Add(entry);
        log?.ReviewStep(caller.UserId, caller.Role, action.ToString(), stage.ToString(), subjectId, equipmentId, agreementId);
        return entry;
    }
}

/// <summary>One step of a review as the screens show it.</summary>
internal sealed record ReviewStepView(string Stage, int SubjectId, string Action, FleetPerson By, string Role, DateTime At, string? Comment);

/// <summary>Where one stage of one subject stands, with its history.</summary>
internal sealed record StageView(string Stage, int SubjectId, string Status, FleetPerson? SubmittedBy, ReviewStepView? LastDecision, IReadOnlyList<ReviewStepView> History);

internal static class ReviewViews
{
    public static async Task<IReadOnlyList<ReviewStepView>> HistoryAsync(
        FleetDbContext db, IUserDirectory users, IReadOnlyCollection<(ReviewStage Stage, int SubjectId)> subjects, CancellationToken cancellationToken)
    {
        if (subjects.Count == 0)
        {
            return [];
        }

        var stages = subjects.Select(subject => subject.Stage).Distinct().ToList();
        var ids = subjects.Select(subject => subject.SubjectId).Distinct().ToList();
        var rows = (await db.EquipmentReviewEntries.AsNoTracking()
                .Where(entry => stages.Contains(entry.Stage) && ids.Contains(entry.SubjectId))
                .OrderBy(entry => entry.Id)
                .ToListAsync(cancellationToken))
            .Where(entry => subjects.Contains((entry.Stage, entry.SubjectId)))
            .ToList();
        var people = await Lookups.UsersAsync(users, rows.Select(row => (int?)row.UserId), cancellationToken);
        return rows.Select(row => Step(row, people)).ToList();
    }

    public static ReviewStepView Step(EquipmentReviewEntry row, IReadOnlyDictionary<int, UserSummary> people) =>
        new(row.Stage.ToString(), row.SubjectId, row.Action.ToString(), FleetPerson.From(row.UserId, people), row.Role, row.At, row.Comment);

    public static StageView Stage(ReviewStage stage, int subjectId, string status, IReadOnlyList<ReviewStepView> history)
    {
        var mine = history.Where(step => step.Stage == stage.ToString() && step.SubjectId == subjectId).ToList();
        var submitted = mine.LastOrDefault(step => step.Action is nameof(ReviewAction.Submitted) or nameof(ReviewAction.Resubmitted) or nameof(ReviewAction.Reopened));
        var decided = mine.LastOrDefault(step => step.Action is not (nameof(ReviewAction.Submitted) or nameof(ReviewAction.Resubmitted) or nameof(ReviewAction.Reopened)));
        return new StageView(stage.ToString(), subjectId, status, submitted?.By, decided, mine);
    }
}
