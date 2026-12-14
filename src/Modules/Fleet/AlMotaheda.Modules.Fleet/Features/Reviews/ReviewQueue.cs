using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Reviews;

/// <summary>One thing in a review queue: a registration, an operation's price (decided in the Price Control Center), or a stage-3 record.</summary>
internal sealed record ReviewQueueItem(
    string Stage,
    int SubjectId,
    int EquipmentId,
    string AssetNo,
    string EquipmentNameAr,
    string EquipmentNameEn,
    string? OwnerName,
    int? ProjectId,
    int? AgreementId,
    string? AgreementNumber,
    string Status,
    string RegistrationStatus,
    string? PriceStatus,
    string? WaitingFor,
    string? PricingMethod,
    string? CustomUnit,
    decimal? Rate,
    decimal? Quantity,
    int? Hours,
    int? Minutes,
    decimal? Amount,
    DateOnly? Date,
    string? Description,
    FleetPerson SubmittedBy,
    DateTime SubmittedAt,
    ReviewStepView? LastDecision,
    bool CanDecide,
    bool CanApprove,
    string RowVersion,
    int? PriceExceptionId = null,
    int? PriceItemId = null);

internal sealed record ReviewQueueResponse(string Scope, IReadOnlyList<ReviewQueueItem> Items, IReadOnlyDictionary<string, int> Waiting);

/// <summary>
/// <c>GET /api/equipment-reviews?scope=review|mine&amp;stage=</c>: the review queues of the three stages. <c>review</c>
/// (equipment Approve): what waits for a decision in the caller's projects, with whether the caller may decide it (not
/// their own; stage 3 an Accountant or Executive) and which earlier stage it waits for. Stage 2 (Price) lists the
/// operations whose price waits in the Price Control Center, for information and a link to the case: it is decided there. <c>mine</c>: what the caller
/// submitted (any status), so the engineer sees the stage, reviewer, comments and final status. Money with See money or
/// to its submitter. <c>GET /api/equipment-reviews/history?stage=&amp;subjectId=</c>: one subject's review history.
/// </summary>
internal static class ReviewQueue
{
    private const int MineLimit = 200;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/equipment-reviews", ListAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListEquipmentReviews")
            .WithSummary("The rented-equipment review queues: scope=review (what waits, equipment Approve) or scope=mine (what I submitted); stage=Registration|Rate|Usage|Fuel|Deduction|Charge");

        api.MapGet("/equipment-reviews/history", HistoryAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentReviewHistory")
            .WithSummary("One subject's review history: who submitted, approved, rejected or returned it, in which role, when, with which comment");
    }

    internal static async Task<Results<Ok<IReadOnlyList<ReviewStepView>>, ValidationProblem, ProblemHttpResult>> HistoryAsync(
        HttpContext httpContext, FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects, CancellationToken cancellationToken, string? stage = null, int? subjectId = null)
    {
        if (FleetCaller.From(httpContext.User) is null)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var which = Input.RequiredName<ReviewStage>(stage, errors, "stage");
        if (subjectId is null or < 1)
        {
            errors.Add("subjectId", "subjectId is required.");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var steps = await db.EquipmentReviewEntries.AsNoTracking().Where(entry => entry.Stage == which && entry.SubjectId == subjectId).Select(entry => entry.ProjectId).ToListAsync(cancellationToken);
        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        if (visible is not null && steps.Any(project => project is { } id && !visible.Contains(id)))
        {
            return FleetProblems.NotFound("review");
        }

        return TypedResults.Ok(await ReviewViews.HistoryAsync(db, users, [(which!.Value, subjectId!.Value)], cancellationToken));
    }

    internal static async Task<Results<Ok<ReviewQueueResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext, FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects, IExecutiveCheck executives, IPriceControl priceControl,
        CancellationToken cancellationToken, string? scope = null, string? stage = null)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var mine = scope is null ? !caller.Can(PermissionAction.Approve) : scope == "mine";
        if (scope is not (null or "mine" or "review"))
        {
            errors.Add("scope", "scope is review or mine.");
        }

        var only = Input.OptionalName<ReviewStage>(stage, errors, "stage");
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (!mine && !caller.Can(PermissionAction.Approve))
        {
            return ApiProblem.ForbiddenResult("The review queue needs equipment Approve. Use scope=mine for what you submitted.");
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var financial = await ReviewRules.IsFinancialReviewerAsync(caller, httpContext.User, executives, cancellationToken);
        bool Wants(ReviewStage candidate) => only is null || only == candidate;
        bool Sees(int? projectId) => visible is null || projectId is null || visible.Contains(projectId.Value);
        var me = caller.UserId;

        // The agreements and machines the rows refer to, read once.
        var agreements = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.PricingMethod != null)
            .Select(agreement => new AgreementRow(agreement.Id, agreement.Number, agreement.ProjectId, agreement.EquipmentId, agreement.OwnerId, agreement.PricingMethod,
                agreement.CustomUnit, agreement.Rate, agreement.CreatedBy))
            .ToDictionaryAsync(agreement => agreement.Id, cancellationToken);
        var machines = await db.Equipment.AsNoTracking().Where(machine => machine.Ownership == EquipmentOwnership.Rented)
            .Select(machine => new MachineRow(machine.Id, machine.AssetNo, machine.NameAr, machine.NameEn, machine.OwnerId, machine.RegistrationStatus, machine.CreatedBy,
                machine.CreatedAt, machine.RowVersion))
            .ToDictionaryAsync(machine => machine.Id, cancellationToken);
        var owners = await db.EquipmentOwners.AsNoTracking().Select(owner => new { owner.Id, owner.Name }).ToDictionaryAsync(owner => owner.Id, owner => owner.Name, cancellationToken);

        var rows = new List<Draft>();

        if (Wants(ReviewStage.Registration))
        {
            var submitters = await LatestSubmittersAsync(db, ReviewStage.Registration, cancellationToken);
            foreach (var machine in machines.Values.Where(machine => mine
                         ? (submitters.GetValueOrDefault(machine.Id, machine.CreatedBy) == me) && (machine.RegistrationStatus != StageStatus.Approved || submitters.ContainsKey(machine.Id))
                         : machine.RegistrationStatus == StageStatus.Pending))
            {
                var agreement = agreements.Values.Where(row => row.EquipmentId == machine.Id).OrderByDescending(row => row.Id).FirstOrDefault();
                if (!Sees(agreement?.ProjectId))
                {
                    continue;
                }

                var submitter = submitters.GetValueOrDefault(machine.Id, machine.CreatedBy);
                rows.Add(new Draft(ReviewStage.Registration, machine.Id, machine, agreement, machine.RegistrationStatus.ToString(), submitter, machine.CreatedAt,
                    null, null, null, null, null, null, machine.RowVersion,
                    CanDecide: !mine && machine.RegistrationStatus == StageStatus.Pending && submitter != me, Waiting: null));
            }
        }

        // Operations with a price case (stage 2), read once for the Price and Usage queues.
        var priced = Wants(ReviewStage.Price) || Wants(ReviewStage.Usage)
            ? await db.EquipmentUsages.AsNoTracking()
                .Where(row => row.PriceExceptionId != null && (mine ? row.RecordedBy == me : row.Status == RecordStatus.Recorded))
                .OrderByDescending(row => row.Id).Take(MineLimit).ToListAsync(cancellationToken)
            : [];
        var priceStates = await UsagePrice.StatesAsync(priceControl, priced, cancellationToken);
        string? PriceStatus(EquipmentUsage row) => UsagePrice.Status(row, priceStates);

        if (Wants(ReviewStage.Price))
        {
            foreach (var row in priced)
            {
                var status = PriceStatus(row);
                if ((!mine && status is not ("Pending" or "Rejected")) || !agreements.TryGetValue(row.AgreementId, out var agreement) || !Sees(row.ProjectId)
                    || !machines.TryGetValue(row.EquipmentId, out var machine))
                {
                    continue;
                }

                rows.Add(new Draft(ReviewStage.Price, row.Id, machine, agreement, status ?? "Approved", row.RecordedBy, row.RecordedAt,
                    row.Rate, row.Quantity, row.Hours, row.Minutes, row.Amount, row.WorkDate, row.RowVersion,
                    CanDecide: false, Waiting: machine.RegistrationStatus != StageStatus.Approved ? ReviewStage.Registration : null,
                    Method: row.Method.ToString(), Unit: agreement.CustomUnit, Description: row.PriceReason, Price: status, PriceCase: row.PriceExceptionId,
                    PriceItem: row.PriceItemId));
            }
        }

        if (Wants(ReviewStage.Usage))
        {
            var usage = await db.EquipmentUsages.AsNoTracking()
                .Where(row => mine ? row.RecordedBy == me : row.Status == RecordStatus.Recorded)
                .OrderByDescending(row => row.Id).Take(MineLimit).ToListAsync(cancellationToken);
            foreach (var row in usage)
            {
                if (!agreements.TryGetValue(row.AgreementId, out var agreement) || !Sees(row.ProjectId) || !machines.TryGetValue(row.EquipmentId, out var machine))
                {
                    continue;
                }

                var withCase = row.PriceExceptionId is null ? null : priced.FirstOrDefault(candidate => candidate.Id == row.Id);
                var price = withCase is null ? (row.PriceItemId is null ? null : "Approved") : PriceStatus(withCase);
                rows.Add(new Draft(ReviewStage.Usage, row.Id, machine, agreement, row.Status.ToString(), row.RecordedBy, row.RecordedAt,
                    row.Rate, row.Quantity, row.Hours, row.Minutes, row.Amount, row.WorkDate, row.RowVersion,
                    CanDecide: !mine && financial && row.Status == RecordStatus.Recorded && row.RecordedBy != me,
                    Waiting: ReviewRules.Waiting(machine.RegistrationStatus, price is "Pending" or "Rejected"),
                    Method: row.Method.ToString(), Unit: agreement.CustomUnit, Description: row.Notes, Price: price, PriceCase: row.PriceExceptionId,
                    PriceItem: row.PriceItemId));
            }
        }

        if (Wants(ReviewStage.Fuel))
        {
            var fuel = await db.EquipmentFuelRecords.AsNoTracking()
                .Where(row => row.Posting == FuelPosting.OwnerStatement && (mine ? row.RecordedBy == me : row.Status == RecordStatus.Recorded))
                .OrderByDescending(row => row.Id).Take(MineLimit).ToListAsync(cancellationToken);
            foreach (var row in fuel)
            {
                if (!agreements.TryGetValue(row.AgreementId, out var agreement) || !Sees(row.ProjectId) || !machines.TryGetValue(row.EquipmentId, out var machine))
                {
                    continue;
                }

                rows.Add(new Draft(ReviewStage.Fuel, row.Id, machine, agreement, row.Status.ToString(), row.RecordedBy, row.RecordedAt,
                    row.PricePerLiter, row.Liters, null, null, row.Amount, row.FuelDate, row.RowVersion,
                    CanDecide: !mine && financial && row.Status == RecordStatus.Recorded && row.RecordedBy != me,
                    Waiting: ReviewRules.Waiting(machine.RegistrationStatus), Description: row.Notes));
            }
        }

        if (Wants(ReviewStage.Deduction))
        {
            var deductions = await db.EquipmentDeductions.AsNoTracking()
                .Where(row => mine ? row.RecordedBy == me : row.Status == RecordStatus.Recorded)
                .OrderByDescending(row => row.Id).Take(MineLimit).ToListAsync(cancellationToken);
            foreach (var row in deductions)
            {
                if (!agreements.TryGetValue(row.AgreementId, out var agreement) || !Sees(row.ProjectId) || !machines.TryGetValue(row.EquipmentId, out var machine))
                {
                    continue;
                }

                rows.Add(new Draft(ReviewStage.Deduction, row.Id, machine, agreement, row.Status.ToString(), row.RecordedBy, row.RecordedAt,
                    null, null, null, null, row.Amount, row.DeductionDate, row.RowVersion,
                    CanDecide: !mine && financial && row.Status == RecordStatus.Recorded && row.RecordedBy != me,
                    Waiting: ReviewRules.Waiting(machine.RegistrationStatus), Description: row.Reason));
            }
        }

        if (Wants(ReviewStage.Charge))
        {
            var charges = await db.EquipmentRentalChanges.AsNoTracking()
                .Where(change => change.Kind == RentalChangeKind.Charge
                                 && (mine ? change.RequestedBy == me : change.Status == RentalChangeStatus.Requested))
                .OrderByDescending(change => change.Id).Take(MineLimit).ToListAsync(cancellationToken);
            foreach (var change in charges)
            {
                if (!agreements.TryGetValue(change.AgreementId, out var agreement) || !Sees(agreement.ProjectId) || !machines.TryGetValue(agreement.EquipmentId, out var machine))
                {
                    continue;
                }

                rows.Add(new Draft(ReviewStage.Charge, change.Id, machine, agreement, change.Status.ToString(), change.RequestedBy, change.RequestedAt,
                    null, null, null, null, change.Amount, DateOnly.FromDateTime(change.RequestedAt), change.RowVersion,
                    CanDecide: !mine && financial && change.Status == RentalChangeStatus.Requested && change.RequestedBy != me,
                    Waiting: ReviewRules.Waiting(machine.RegistrationStatus),
                    Description: change.ChargeType is null ? change.Reason : $"{change.ChargeType}: {change.Reason}"));
            }
        }

        var history = await ReviewViews.HistoryAsync(db, users, rows.Select(row => (row.Stage, row.SubjectId)).Distinct().ToList(), cancellationToken);
        var lastDecisions = history
            .Where(step => step.Action is not (nameof(ReviewAction.Submitted) or nameof(ReviewAction.Resubmitted) or nameof(ReviewAction.Reopened)))
            .GroupBy(step => (step.Stage, step.SubjectId))
            .ToDictionary(group => group.Key, group => group.Last());
        var people = await Lookups.UsersAsync(users, rows.Select(row => (int?)row.SubmittedBy), cancellationToken);

        var items = rows
            .OrderBy(row => row.SubmittedAt)
            .Select(row =>
            {
                var shows = caller.SeesMoney || row.SubmittedBy == me;
                return new ReviewQueueItem(
                    row.Stage.ToString(), row.SubjectId, row.Machine.Id, row.Machine.AssetNo, row.Machine.NameAr, row.Machine.NameEn,
                    row.Machine.OwnerId is { } ownerId ? owners.GetValueOrDefault(ownerId) : row.Agreement is { } agreement ? owners.GetValueOrDefault(agreement.OwnerId) : null,
                    row.Agreement?.ProjectId, row.Agreement?.Id, row.Agreement?.Number, row.Status, row.Machine.RegistrationStatus.ToString(), row.Price,
                    row.Waiting?.ToString(), row.Method ?? row.Agreement?.PricingMethod?.ToString(), row.Unit ?? row.Agreement?.CustomUnit,
                    shows ? row.Rate ?? (row.Stage == ReviewStage.Registration ? null : row.Agreement?.Rate) : null, row.Quantity, row.Hours, row.Minutes,
                    shows ? row.Amount : null, row.Date, row.Description, FleetPerson.From(row.SubmittedBy, people), row.SubmittedAt,
                    lastDecisions.GetValueOrDefault((row.Stage.ToString(), row.SubjectId)),
                    row.CanDecide, row.CanDecide && row.Waiting is null, RowVersions.Format(row.RowVersion), row.PriceCase, row.PriceItem);
            })
            .ToList();
        if (mine)
        {
            items.Reverse();
        }

        var waiting = items.Where(item => item.Status is nameof(StageStatus.Pending) or nameof(RecordStatus.Recorded) or nameof(RentalChangeStatus.Requested)
                                          || (item.Stage == nameof(ReviewStage.Price) && item.Status == nameof(StageStatus.Rejected)))
            .GroupBy(item => item.Stage).ToDictionary(group => group.Key, group => group.Count());
        return TypedResults.Ok(new ReviewQueueResponse(mine ? "mine" : "review", items, waiting));
    }

    /// <summary>The last submitter of each subject of a stage (a resubmission's author may differ from the creator).</summary>
    private static async Task<Dictionary<int, int>> LatestSubmittersAsync(FleetDbContext db, ReviewStage stage, CancellationToken cancellationToken) =>
        (await db.EquipmentReviewEntries.AsNoTracking()
            .Where(entry => entry.Stage == stage
                            && (entry.Action == ReviewAction.Submitted || entry.Action == ReviewAction.Resubmitted || entry.Action == ReviewAction.Reopened))
            .Select(entry => new { entry.SubjectId, entry.Id, entry.UserId })
            .ToListAsync(cancellationToken))
        .GroupBy(entry => entry.SubjectId)
        .ToDictionary(group => group.Key, group => group.MaxBy(entry => entry.Id)!.UserId);

    private sealed record AgreementRow(
        int Id, string Number, int ProjectId, int EquipmentId, int OwnerId, PricingMethod? PricingMethod, string? CustomUnit, decimal Rate, int CreatedBy);

    private sealed record MachineRow(int Id, string AssetNo, string NameAr, string NameEn, int? OwnerId, StageStatus RegistrationStatus, int CreatedBy, DateTime CreatedAt, byte[] RowVersion);

    private sealed record Draft(
        ReviewStage Stage, int SubjectId, MachineRow Machine, AgreementRow? Agreement, string Status, int SubmittedBy, DateTime SubmittedAt, decimal? Rate,
        decimal? Quantity, int? Hours, int? Minutes, decimal? Amount, DateOnly? Date, byte[] RowVersion, bool CanDecide, ReviewStage? Waiting,
        string? Method = null, string? Unit = null, string? Description = null, string? Price = null, int? PriceCase = null, int? PriceItem = null);
}
