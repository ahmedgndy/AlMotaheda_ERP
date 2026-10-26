using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Data.Configurations;
using AlMotaheda.Modules.Workforce.Features.Sheets;
using AlMotaheda.Modules.Workforce.Features.Workers;
using AlMotaheda.Modules.Workforce.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Workforce.Features.Corrections;

/// <summary>A correction as the API returns it. Money is <c>null</c> without workers See money (the requester always sees theirs).</summary>
internal sealed record CorrectionView(
    int Id,
    int ProjectId,
    int LineId,
    int SheetId,
    int WorkerId,
    string WorkerNameAr,
    string WorkerNameEn,
    DateOnly WorkDate,
    string Status,
    string Reason,
    decimal BeforeDays,
    decimal BeforeOvertimeHours,
    decimal? BeforeDailyRate,
    decimal? BeforeAllowances,
    decimal? BeforeDeductions,
    decimal? BeforeNet,
    decimal Days,
    decimal OvertimeHours,
    decimal? DailyRate,
    decimal? Allowances,
    decimal? Deductions,
    decimal? Net,
    decimal? Difference,
    int RequestedBy,
    string? RequestedByNameAr,
    string? RequestedByNameEn,
    DateTime RequestedAt,
    int? ReviewedBy,
    DateTime? ReviewedAt,
    string? ReviewNote,
    string RowVersion);

/// <summary>
/// Corrections of approved labor lines (03-workforce.md §8): a wrong day, rate, allowance or deduction found after
/// approval. The recorder of the sheet or a workers editor asks; a workers approver who did not ask decides. Approving
/// rewrites the line's figures and its item amounts in one transaction under the project and worker locks, keeping the
/// figures before and after on the correction; payments are never touched, and the corrected day can't fall below what
/// is already paid or held for a payment (that difference needs a payment correction first).
/// </summary>
internal static class CorrectionEndpoints
{
    internal sealed record CorrectionRequest(decimal? Days, decimal? OvertimeHours, decimal? DailyRate, decimal? Allowances, decimal? Deductions, string? Reason);

    internal sealed record DecisionRequest(string? Note, string? RowVersion);

    internal sealed record ListResponse(IReadOnlyList<CorrectionView> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/projects/{projectId:int}/labor/corrections", ListAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.View)
            .WithName("ListLaborCorrections")
            .WithSummary("Corrections of approved labor lines on a project (status: Pending by default, or all)");

        api.MapPost("/projects/{projectId:int}/labor/lines/{lineId:int}/corrections", RequestAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.Create), (WorkforcePermissions.Workers, PermissionAction.Edit))
            .WithName("RequestLaborCorrection")
            .WithSummary("Ask to correct an approved line (the sheet's recorder, or a workers editor); a workers approver decides");

        api.MapPost("/projects/{projectId:int}/labor/corrections/{correctionId:int}/approve", ApproveAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.Approve)
            .WithName("ApproveLaborCorrection")
            .WithSummary("Approve a correction (not its requester): the line and its item amounts change, payments never");

        api.MapPost("/projects/{projectId:int}/labor/corrections/{correctionId:int}/reject", RejectAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.Approve)
            .WithName("RejectLaborCorrection")
            .WithSummary("Reject a correction with a note (not its requester); the line stays as approved");
    }

    internal static async Task<Results<Ok<ListResponse>, ProblemHttpResult>> ListAsync(
        int projectId, string? status, HttpContext httpContext, WorkforceDbContext db, IProjectAccess access, IUserDirectory users,
        CancellationToken cancellationToken)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        var query = db.LineCorrections.AsNoTracking().Where(correction => correction.ProjectId == projectId);
        if (!string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            var wanted = Input.TryParseName<CorrectionStatus>(status ?? nameof(CorrectionStatus.Pending), out var parsed) ? parsed : CorrectionStatus.Pending;
            query = query.Where(correction => correction.Status == wanted);
        }

        var rows = await Rows(query.OrderByDescending(correction => correction.RequestedAt).Take(200)).ToListAsync(cancellationToken);
        return TypedResults.Ok(new ListResponse(await ViewsAsync(rows, users, caller, cancellationToken)));
    }

    internal static async Task<Results<Created<CorrectionView>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        int projectId,
        int lineId,
        CorrectionRequest request,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IProjectDirectory directory,
        IUserDirectory users,
        IOptions<WorkforceOptions> options,
        CompanyClock clock,
        WorkforceLog log,
        CancellationToken cancellationToken)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(request.Reason, LineCorrectionConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        var days = request.Days;
        if (days is not (1m or 0.5m))
        {
            errors.Add("days", "days must be 1 (a full day) or 0.5 (half a day).");
        }

        var overtime = request.OvertimeHours ?? 0m;
        if (overtime < 0 || overtime > SheetForm.MaxOvertimeHours || decimal.Round(overtime, 1) != overtime)
        {
            errors.Add("overtimeHours", $"overtimeHours must be between 0 and {SheetForm.MaxOvertimeHours:0}, with at most one decimal.");
        }

        if (request.DailyRate is not { } rate || rate <= 0 || rate > SheetForm.MaxDailyRate || decimal.Round(rate, 2) != rate)
        {
            errors.Add("dailyRate", $"dailyRate is required: above 0 and at most {SheetForm.MaxDailyRate:0}, with at most two decimals.");
        }

        var allowances = NumberInput.OptionalMoney(request.Allowances is 0 ? null : request.Allowances, errors, "allowances", "The allowances") ?? 0m;
        var deductions = NumberInput.OptionalMoney(request.Deductions is 0 ? null : request.Deductions, errors, "deductions", "The deductions") ?? 0m;
        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return WorkforceProblems.CompletedProject();
        }

        var line = await SheetQueries.LineOfProject(db, projectId, lineId).AsNoTracking()
            .Select(candidate => new
            {
                candidate.Id, candidate.IsVoid, candidate.Sheet.Status, candidate.Sheet.RecordedBy, candidate.Days, candidate.OvertimeHours,
                candidate.AppliedDailyRate, candidate.AllowancesAmount, candidate.DeductionsAmount, candidate.NetAmount,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (line is null)
        {
            return WorkforceProblems.LineNotFound();
        }

        // The recorder corrects their own record; anyone else needs workers Edit.
        if (line.RecordedBy != caller.UserId && !caller.Can(PermissionAction.Edit))
        {
            return WorkforceProblems.NotTheRecorder();
        }

        if (line.IsVoid || line.Status != SheetStatus.Approved || line.NetAmount is null)
        {
            return WorkforceProblems.OnlyApprovedLines();
        }

        var pay = LaborPay.Compute(
            request.DailyRate!.Value, days!.Value, overtime,
            [new PayAdjustment(AdjustmentKind.Allowance, allowances), new PayAdjustment(AdjustmentKind.Deduction, deductions)],
            options.Value.PaySettings);
        if (pay.IsNegative)
        {
            return WorkforceProblems.NetBelowZero(0);
        }

        if (days == line.Days && overtime == line.OvertimeHours && pay.DailyRate == line.AppliedDailyRate
            && allowances == line.AllowancesAmount && deductions == line.DeductionsAmount)
        {
            return WorkforceProblems.NothingCorrected();
        }

        var now = clock.UtcNow;
        var correction = new LineCorrection
        {
            LineId = lineId,
            ProjectId = projectId,
            Reason = reason!,
            BeforeDays = line.Days,
            BeforeOvertimeHours = line.OvertimeHours,
            BeforeDailyRate = line.AppliedDailyRate!.Value,
            BeforeAllowances = line.AllowancesAmount!.Value,
            BeforeDeductions = line.DeductionsAmount!.Value,
            BeforeNet = line.NetAmount.Value,
            Days = days.Value,
            OvertimeHours = overtime,
            DailyRate = pay.DailyRate,
            BaseAmount = pay.BaseAmount,
            OvertimeAmount = pay.OvertimeAmount,
            Allowances = pay.AllowancesAmount,
            Deductions = pay.DeductionsAmount,
            Net = pay.NetAmount,
            RequestedBy = caller.UserId,
            RequestedAt = now,
        };
        db.LineCorrections.Add(correction);

        var recipients = await WorkforceRecipients.ReviewersAsync(directory, users, projectId, caller.UserId, cancellationToken);
        db.CorrectionAlerts.AddRange(recipients.Select(recipient => new CorrectionAlert
        {
            Correction = correction,
            ProjectId = projectId,
            RecipientUserId = recipient,
            CreatedAt = now,
        }));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, LineCorrectionConfiguration.PendingIndex))
        {
            return WorkforceProblems.CorrectionAlreadyPending();
        }

        log.CorrectionRequested(caller.UserId, projectId, lineId, correction.Id, recipients.Count);
        var view = await OneAsync(db, users, caller, projectId, correction.Id, cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/labor/corrections/{correction.Id}", view!);
    }

    internal static Task<Results<Ok<CorrectionView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int projectId, int correctionId, DecisionRequest request, HttpContext httpContext, WorkforceDbContext db, IProjectAccess access,
        IPaymentRequests requests, IUserDirectory users, CompanyClock clock, WorkforceLog log, CancellationToken cancellationToken) =>
        DecideAsync(CorrectionStatus.Approved, projectId, correctionId, request, httpContext, db, access, requests, users, clock, log, cancellationToken);

    internal static Task<Results<Ok<CorrectionView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int projectId, int correctionId, DecisionRequest request, HttpContext httpContext, WorkforceDbContext db, IProjectAccess access,
        IPaymentRequests requests, IUserDirectory users, CompanyClock clock, WorkforceLog log, CancellationToken cancellationToken) =>
        DecideAsync(CorrectionStatus.Rejected, projectId, correctionId, request, httpContext, db, access, requests, users, clock, log, cancellationToken);

    private static async Task<Results<Ok<CorrectionView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        CorrectionStatus outcome,
        int projectId,
        int correctionId,
        DecisionRequest request,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IPaymentRequests requests,
        IUserDirectory users,
        CompanyClock clock,
        WorkforceLog log,
        CancellationToken cancellationToken)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == CorrectionStatus.Approved
            ? Input.OptionalText(request.Note, LineCorrectionConfiguration.ReasonMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, LineCorrectionConfiguration.ReasonMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return WorkforceProblems.CompletedProject();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return WorkforceProblems.TryAgainLater();
        }

        var correction = await db.LineCorrections
            .SingleOrDefaultAsync(candidate => candidate.Id == correctionId && candidate.ProjectId == projectId, cancellationToken);
        if (correction is null)
        {
            return WorkforceProblems.CorrectionNotFound();
        }

        if (correction.RequestedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Correction{outcome}", "deciding own correction");
            return WorkforceProblems.ReviewerIsRecorder();
        }

        if (correction.Status != CorrectionStatus.Pending)
        {
            return WorkforceProblems.WrongStatus($"Only a pending correction can be decided. This one is {correction.Status}.");
        }

        var line = await db.AttendanceLines
            .Include(candidate => candidate.Allocations)
            .SingleAsync(candidate => candidate.Id == correction.LineId, cancellationToken);

        if (outcome == CorrectionStatus.Approved)
        {
            // Payments of this worker wait while the day changes, so nothing can be paid on the old figure meanwhile.
            if (!await AppLock.TryAcquireAsync(db, AppLock.Worker(line.WorkerId), cancellationToken))
            {
                return WorkforceProblems.TryAgainLater();
            }

            if (line.IsVoid || line.NetAmount is null)
            {
                return WorkforceProblems.OnlyApprovedLines();
            }

            var paid = await db.WorkerPaymentAllocations
                .Where(allocation => allocation.LineId == line.Id && allocation.Payment.VoidedAt == null)
                .SumAsync(allocation => allocation.Amount, cancellationToken);
            var held = await db.PayrollSettlementAllocations
                .Where(allocation => allocation.LineId == line.Id && allocation.SettlementLine.Settlement.Status == SettlementStatus.Pending)
                .SumAsync(allocation => allocation.Amount, cancellationToken);
            var reserved = await requests.ReservedAsync(PaidRecordTypes.AttendanceLine, [line.Id], SharedTransaction.Of(db), cancellationToken);
            var taken = paid + held + reserved.GetValueOrDefault(line.Id);
            if (correction.Net < taken)
            {
                return WorkforceProblems.CorrectedBelowPaid(taken);
            }

            line.Days = correction.Days;
            line.OvertimeHours = correction.OvertimeHours;
            line.AppliedDailyRate = correction.DailyRate;
            line.BaseAmount = correction.BaseAmount;
            line.OvertimeAmount = correction.OvertimeAmount;
            line.AllowancesAmount = correction.Allowances;
            line.DeductionsAmount = correction.Deductions;
            line.NetAmount = correction.Net;
            SheetApproval.ApplyAmounts(line);
        }

        correction.Review(outcome, caller.UserId, clock.UtcNow, note);
        db.Entry(correction).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.CorrectionDecided(caller.UserId, projectId, correction.LineId, correction.Id, outcome.ToString());

        var view = await OneAsync(db, users, caller, projectId, correction.Id, cancellationToken);
        return TypedResults.Ok(view!);
    }

    internal sealed record CorrectionRow(LineCorrection Correction, int SheetId, int WorkerId, string WorkerNameAr, string WorkerNameEn, DateOnly WorkDate);

    public static IQueryable<CorrectionRow> Rows(IQueryable<LineCorrection> query) =>
        query.Select(correction => new CorrectionRow(
            correction, correction.Line.SheetId, correction.Line.WorkerId, correction.Line.Worker.NameAr, correction.Line.Worker.NameEn, correction.Line.WorkDate));

    private static async Task<CorrectionView?> OneAsync(
        WorkforceDbContext db, IUserDirectory users, WorkforceCaller caller, int projectId, int correctionId, CancellationToken cancellationToken)
    {
        var rows = await Rows(db.LineCorrections.AsNoTracking().Where(correction => correction.Id == correctionId && correction.ProjectId == projectId))
            .ToListAsync(cancellationToken);
        return (await ViewsAsync(rows, users, caller, cancellationToken)).SingleOrDefault();
    }

    private static async Task<IReadOnlyList<CorrectionView>> ViewsAsync(
        IReadOnlyList<CorrectionRow> rows, IUserDirectory users, WorkforceCaller caller, CancellationToken cancellationToken)
    {
        var people = await users.FindAsync(rows.Select(row => row.Correction.RequestedBy).Distinct().ToList(), cancellationToken);
        return rows.Select(row =>
        {
            var c = row.Correction;
            var money = caller.SeesMoney || c.RequestedBy == caller.UserId;
            var requester = people.GetValueOrDefault(c.RequestedBy);
            return new CorrectionView(
                c.Id, c.ProjectId, c.LineId, row.SheetId, row.WorkerId, row.WorkerNameAr, row.WorkerNameEn, row.WorkDate, c.Status.ToString(), c.Reason,
                c.BeforeDays, c.BeforeOvertimeHours,
                money ? c.BeforeDailyRate : null, money ? c.BeforeAllowances : null, money ? c.BeforeDeductions : null, money ? c.BeforeNet : null,
                c.Days, c.OvertimeHours,
                money ? c.DailyRate : null, money ? c.Allowances : null, money ? c.Deductions : null, money ? c.Net : null,
                money ? c.Net - c.BeforeNet : null,
                c.RequestedBy, requester?.NameAr, requester?.NameEn, c.RequestedAt, c.ReviewedBy, c.ReviewedAt, c.ReviewNote,
                RowVersions.Format(c.RowVersion));
        }).ToList();
    }
}
