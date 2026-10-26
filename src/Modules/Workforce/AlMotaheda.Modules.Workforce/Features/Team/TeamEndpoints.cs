using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Features.Ledger;
using AlMotaheda.Modules.Workforce.Features.Settlements;
using AlMotaheda.Modules.Workforce.Features.Sheets;
using AlMotaheda.Modules.Workforce.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Workforce.Features.Team;

/// <summary>One day of a worker on an item. Approved days carry their share of the pay; the others are a preview.</summary>
/// <param name="Amount">The approved part of the day's pay on this item; <c>null</c> before approval or without money.</param>
/// <param name="PreviewAmount">Before approval: the part of the day's pay on this item with the day's agreed rates.</param>
internal sealed record ItemLaborDayView(
    int LineId, int SheetId, DateOnly WorkDate, string Shift, string Status, decimal Portion, decimal Days, decimal? Amount, decimal? PreviewAmount,
    decimal? Paid, decimal? Outstanding);

internal sealed record ItemLaborWorkerView(
    int WorkerId, string NameAr, string NameEn, string? TradeNameAr, string? TradeNameEn, decimal Days, decimal? Approved, decimal? Paid,
    decimal? Outstanding, decimal? Pending, int PendingDays, IReadOnlyList<ItemLaborDayView> Lines);

/// <summary>The "العمال" section of a project item: who worked on it, their approved cost, what is paid and what is owed.</summary>
/// <param name="Approved">Recognized labor cost of the item: exactly the item's labor in the cost breakdown.</param>
/// <param name="Pending">Days not approved yet (a preview), never in <paramref name="Approved"/>.</param>
internal sealed record ItemLaborView(
    int ItemId, string? ItemNameAr, string? ItemNameEn, decimal Days, decimal? Approved, decimal? Paid, decimal? Outstanding, decimal? Pending,
    int PendingDays, IReadOnlyList<ItemLaborWorkerView> Workers);

/// <summary>One day of a worker's statement on a project.</summary>
internal sealed record StatementDayView(
    int LineId, int SheetId, DateOnly WorkDate, string Shift, string Status, decimal Days, decimal OvertimeHours, decimal DailyRate,
    bool RateOverridden, decimal Allowances, decimal Deductions, decimal Net, bool IsPreview, decimal Paid, decimal Held, decimal Outstanding,
    int Corrections, IReadOnlyList<StatementItemView> Items, decimal UnlinkedPortion);

internal sealed record StatementItemView(int ItemId, string? NameAr, string? NameEn, decimal Portion, decimal? Amount);

/// <summary>A worker's statement on a project for a period: every day with its items, what is approved, paid, held and owed.</summary>
internal sealed record WorkerStatementView(
    int WorkerId, string NameAr, string NameEn, int ProjectId, DateOnly From, DateOnly To, decimal Approved, decimal Allowances, decimal Deductions,
    decimal Paid, decimal Held, decimal Outstanding, decimal Pending, int PendingDays, IReadOnlyList<StatementDayView> Days);

/// <summary>A worker from the caller's last sheet, offered as a starting point for today's team (never the day's figures).</summary>
internal sealed record PreviousTeamMember(
    int WorkerId, string NameAr, string NameEn, int TradeId, string? TradeNameAr, string? TradeNameEn, string WorkType,
    IReadOnlyList<LaborPortionInput> Allocations, bool Available);

internal sealed record PreviousTeamView(int? SheetId, DateOnly? WorkDate, string? Shift, IReadOnlyList<PreviousTeamMember> Workers);

/// <summary>
/// The daily-team read side (03-workforce.md §8): a project item's workers, a worker's statement, and yesterday's team.
/// All figures come from the same rows as the cost breakdown and the weekly payable, so they reconcile.
/// </summary>
internal static class TeamEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/projects/{projectId:int}/items/{itemId:int}/labor", ItemLaborAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.View)
            .WithName("GetItemLabor")
            .WithSummary("The workers of a project item: days, approved cost, paid, owed, and days waiting for approval (money with workers See money)");

        api.MapGet("/projects/{projectId:int}/labor/workers/{workerId:int}/statement", StatementAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.SeeMoney), (SettlementEndpoints.CustodyModule, PermissionAction.Create))
            .WithName("GetWorkerStatement")
            .WithSummary("A worker's days on a project for a period (default: this pay week) with items, approved, paid, held and owed");

        api.MapGet("/projects/{projectId:int}/labor/previous-team", PreviousTeamAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.Create)
            .WithName("GetPreviousTeam")
            .WithSummary("The workers of the caller's last sheet before a day (who, trade, items), to start today's team from; no rates, dates or adjustments");
    }

    internal static async Task<Results<Ok<ItemLaborView>, ProblemHttpResult>> ItemLaborAsync(
        int projectId,
        int itemId,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IProjectItems projectItems,
        LaborLedgerSource source,
        IOptions<WorkforceOptions> options,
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

        var item = (await projectItems.FindAsync(projectId, [itemId], cancellationToken)).GetValueOrDefault(itemId);
        if (item is null)
        {
            return WorkforceProblems.NotFound("project item");
        }

        var money = caller.SeesMoney;
        var ledger = await source.LoadAsync(projectId, null, null, withDeductionReasons: false, cancellationToken);
        var approved = ledger.LinesOf(itemId);

        // Days on the item not approved yet: their portion, with a preview of their pay on this item.
        var waiting = await db.LaborAllocations.AsNoTracking()
            .Where(allocation => allocation.ProjectItemId == itemId && allocation.Line.Sheet.ProjectId == projectId && !allocation.Line.IsVoid
                                 && allocation.Line.Sheet.Status != SheetStatus.Approved && allocation.Line.Sheet.Status != SheetStatus.Rejected)
            .Select(allocation => new
            {
                allocation.LineId, allocation.Line.SheetId, allocation.Line.WorkDate, allocation.Line.Shift, allocation.Line.Sheet.Status,
                allocation.Portion, allocation.Line.Days, allocation.Line.WorkerId, WorkerNameAr = allocation.Line.Worker.NameAr,
                WorkerNameEn = allocation.Line.Worker.NameEn, TradeNameAr = allocation.Line.Trade.NameAr, TradeNameEn = allocation.Line.Trade.NameEn,
            })
            .ToListAsync(cancellationToken);
        var waitingIds = waiting.Select(row => row.LineId).ToHashSet();
        var previews = waitingIds.Count == 0
            ? new Dictionary<int, decimal>()
            : (await LaborQueries.PendingLines(db, projectId, null, null, notApprovedYet: true, lineIds: waitingIds).ToListAsync(cancellationToken))
                .ToDictionary(line => line.LineId, line => LaborPending.Sum([line], options.Value.PaySettings).Amount);

        var workers = approved.Select(line => line.WorkerId).Concat(waiting.Select(row => row.WorkerId)).Distinct()
            .Select(workerId =>
            {
                var own = approved.Where(line => line.WorkerId == workerId).ToList();
                var ownWaiting = waiting.Where(row => row.WorkerId == workerId).ToList();
                var lines = own
                    .Select(line => new ItemLaborDayView(
                        line.LineId, line.SheetId, line.WorkDate, line.Shift, nameof(SheetStatus.Approved), line.Portion, line.Days,
                        money ? line.Amount : null, null, money ? line.Paid : null, money ? line.Outstanding : null))
                    .Concat(ownWaiting.Select(row => new ItemLaborDayView(
                        row.LineId, row.SheetId, row.WorkDate, row.Shift.ToString(), row.Status.ToString(), row.Portion, row.Days, null,
                        money ? Money.Round(previews.GetValueOrDefault(row.LineId) * row.Portion) : null, null, null)))
                    .OrderByDescending(line => line.WorkDate).ThenBy(line => line.LineId)
                    .ToList();
                var first = own.FirstOrDefault();
                var firstWaiting = ownWaiting.FirstOrDefault();
                return new ItemLaborWorkerView(
                    workerId,
                    first?.WorkerNameAr ?? firstWaiting?.WorkerNameAr ?? "",
                    first?.WorkerNameEn ?? firstWaiting?.WorkerNameEn ?? "",
                    first?.TradeNameAr ?? firstWaiting?.TradeNameAr,
                    first?.TradeNameEn ?? firstWaiting?.TradeNameEn,
                    own.Sum(line => line.Days * line.Portion),
                    money ? own.Sum(line => line.Amount) : null,
                    money ? own.Sum(line => line.Paid) : null,
                    money ? own.Sum(line => line.Outstanding) : null,
                    money ? lines.Sum(line => line.PreviewAmount ?? 0) : null,
                    ownWaiting.Count,
                    lines);
            })
            .OrderByDescending(worker => worker.Approved ?? 0).ThenBy(worker => worker.NameEn)
            .ToList();

        return TypedResults.Ok(new ItemLaborView(
            itemId, item.NameAr, item.NameEn, workers.Sum(worker => worker.Days),
            money ? approved.Sum(line => line.Amount) : null,
            money ? approved.Sum(line => line.Paid) : null,
            money ? approved.Sum(line => line.Outstanding) : null,
            money ? workers.Sum(worker => worker.Pending ?? 0) : null,
            waiting.Count,
            workers));
    }

    internal static async Task<Results<Ok<WorkerStatementView>, ValidationProblem, ProblemHttpResult>> StatementAsync(
        int projectId,
        int workerId,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IProjectItems projectItems,
        IPaymentRequests requests,
        IOptions<WorkforceOptions> options,
        CompanyClock clock,
        CancellationToken cancellationToken,
        string? from = null,
        string? to = null)
    {
        var errors = new ValidationErrors();
        var today = clock.Today;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)options.Value.WeekStartsOn + 7) % 7));
        var periodFrom = Input.OptionalDate(from, errors, "from", "The first day") ?? weekStart;
        var periodTo = Input.OptionalDate(to, errors, "to", "The last day") ?? today;
        if (periodTo < periodFrom)
        {
            errors.Add("to", "The last day can't be before the first.");
        }
        else if (periodTo.DayNumber - periodFrom.DayNumber > 62)
        {
            errors.Add("to", "A period is at most 62 days.");
        }

        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        var worker = await db.Workers.AsNoTracking().Where(candidate => candidate.Id == workerId)
            .Select(candidate => new { candidate.NameAr, candidate.NameEn }).SingleOrDefaultAsync(cancellationToken);
        if (worker is null)
        {
            return WorkforceProblems.WorkerNotFound();
        }

        var lines = await db.AttendanceLines.AsNoTracking()
            .Where(line => line.WorkerId == workerId && line.Sheet.ProjectId == projectId && !line.IsVoid && line.Sheet.Status != SheetStatus.Rejected
                           && line.WorkDate >= periodFrom && line.WorkDate <= periodTo)
            .OrderBy(line => line.WorkDate).ThenBy(line => line.Id)
            .Select(line => new
            {
                line.Id, line.SheetId, line.WorkDate, line.Shift, line.Sheet.Status, line.Days, line.OvertimeHours, line.AppliedDailyRate,
                line.AllowancesAmount, line.DeductionsAmount, line.NetAmount, Overridden = line.RateOverride != null,
                Corrections = db.LineCorrections.Count(correction => correction.LineId == line.Id && correction.Status == CorrectionStatus.Approved),
                Allocations = line.Allocations.OrderBy(allocation => allocation.ProjectItemId)
                    .Select(allocation => new { allocation.ProjectItemId, allocation.Portion, allocation.Amount }).ToList(),
            })
            .ToListAsync(cancellationToken);

        // Paid and held per approved day, with the payments' own rule (oldest first) and the settlements' holds.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var payable = (await SettlementEndpoints.PayablesAsync(db, requests, projectId, periodFrom, periodTo, null, cancellationToken))
            .FirstOrDefault(row => row.WorkerId == workerId);
        var paidOnly = payable is null ? [] : await SettlementQueries.PaidParts(db, payable.Lines.Select(line => line.LineId).ToList()).ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var paidByLine = payable is null
            ? new Dictionary<int, decimal>()
            : Payments.PaymentFifo.Settle(
                    payable.Lines.Select(line => new Payments.PayableLine(line.LineId, line.ProjectId, line.WorkDate, line.Days, line.Net)).ToList(),
                    paidOnly)
                .ToDictionary(line => line.LineId, line => line.Paid);
        var takenByLine = payable?.Lines.ToDictionary(line => line.LineId, line => line.Paid) ?? new Dictionary<int, decimal>();

        var waitingIds = lines.Where(line => line.Status != SheetStatus.Approved).Select(line => line.Id).ToHashSet();
        var previews = waitingIds.Count == 0
            ? new Dictionary<int, PendingLineRow>()
            : (await LaborQueries.PendingLines(db, projectId, periodFrom, periodTo, notApprovedYet: true, lineIds: waitingIds).ToListAsync(cancellationToken))
                .ToDictionary(line => line.LineId);
        var items = await projectItems.FindAsync(projectId, lines.SelectMany(line => line.Allocations.Select(allocation => allocation.ProjectItemId)).Distinct().ToList(), cancellationToken);

        var days = lines.Select(line =>
        {
            var approved = line.Status == SheetStatus.Approved && line.NetAmount is not null;
            LinePay pay;
            if (approved)
            {
                pay = new LinePay(line.AppliedDailyRate!.Value, 0, 0, line.AllowancesAmount!.Value, line.DeductionsAmount!.Value, line.NetAmount!.Value);
            }
            else if (previews.TryGetValue(line.Id, out var row))
            {
                pay = LaborPay.Compute(
                    new RateInputs(row.LineTradeId, row.WorkerTradeId, row.LineTradeDefaultRate, row.AssignmentRate, row.WorkerRate, row.RateOverride),
                    row.Days, row.OvertimeHours,
                    [new PayAdjustment(AdjustmentKind.Allowance, row.Allowances), new PayAdjustment(AdjustmentKind.Deduction, row.Deductions)],
                    options.Value.PaySettings);
            }
            else
            {
                pay = new LinePay(0, 0, 0, 0, 0, 0);
            }

            var paid = approved ? paidByLine.GetValueOrDefault(line.Id) : 0m;
            var taken = approved ? takenByLine.GetValueOrDefault(line.Id) : 0m;
            return new StatementDayView(
                line.Id, line.SheetId, line.WorkDate, line.Shift.ToString(), line.Status.ToString(), line.Days, line.OvertimeHours, pay.DailyRate,
                line.Overridden, pay.AllowancesAmount, pay.DeductionsAmount, Math.Max(0m, pay.NetAmount), !approved, paid,
                approved ? taken - paid : 0m, approved ? pay.NetAmount - taken : 0m, line.Corrections,
                line.Allocations.Select(allocation => new StatementItemView(
                    allocation.ProjectItemId, items.GetValueOrDefault(allocation.ProjectItemId)?.NameAr, items.GetValueOrDefault(allocation.ProjectItemId)?.NameEn,
                    allocation.Portion, approved ? allocation.Amount : null)).ToList(),
                LaborAllocator.UnallocatedPortion(line.Allocations.Select(allocation => allocation.Portion).ToList()));
        }).ToList();

        var approvedDays = days.Where(day => !day.IsPreview).ToList();
        var waitingDays = days.Where(day => day.IsPreview).ToList();
        return TypedResults.Ok(new WorkerStatementView(
            workerId, worker.NameAr, worker.NameEn, projectId, periodFrom, periodTo,
            approvedDays.Sum(day => day.Net), approvedDays.Sum(day => day.Allowances), approvedDays.Sum(day => day.Deductions),
            approvedDays.Sum(day => day.Paid), approvedDays.Sum(day => day.Held), approvedDays.Sum(day => day.Outstanding),
            waitingDays.Sum(day => day.Net), waitingDays.Count, days));
    }

    internal static async Task<Results<Ok<PreviousTeamView>, ValidationProblem, ProblemHttpResult>> PreviousTeamAsync(
        int projectId,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        CompanyClock clock,
        CancellationToken cancellationToken,
        string? date = null,
        string? shift = null)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var before = Input.OptionalDate(date, errors, "date", "The day") ?? clock.Today;
        Shift? wantedShift = null;
        if (Input.Clean(shift) is { } shiftText)
        {
            if (Input.TryParseName<Shift>(shiftText, out var parsed))
            {
                wantedShift = parsed;
            }
            else
            {
                errors.Add("shift", $"shift must be one of: {string.Join(", ", Enum.GetNames<Shift>())}.");
            }
        }

        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        var sheet = await db.DailySheets.AsNoTracking()
            .Where(candidate => candidate.ProjectId == projectId && candidate.RecordedBy == caller.UserId && candidate.WorkDate < before
                                && candidate.Status != SheetStatus.Rejected && (wantedShift == null || candidate.Shift == wantedShift))
            .OrderByDescending(candidate => candidate.WorkDate).ThenByDescending(candidate => candidate.Id)
            .Select(candidate => new { candidate.Id, candidate.WorkDate, candidate.Shift })
            .FirstOrDefaultAsync(cancellationToken);
        if (sheet is null)
        {
            return TypedResults.Ok(new PreviousTeamView(null, null, null, []));
        }

        var members = await db.AttendanceLines.AsNoTracking()
            .Where(line => line.SheetId == sheet.Id && !line.IsVoid)
            .OrderBy(line => line.Worker.NameEn).ThenBy(line => line.Id)
            .Select(line => new
            {
                line.WorkerId, line.Worker.NameAr, line.Worker.NameEn, line.TradeId, TradeNameAr = line.Trade.NameAr, TradeNameEn = line.Trade.NameEn,
                line.WorkType, line.Worker.Status,
                Allocations = line.Allocations.OrderBy(allocation => allocation.ProjectItemId)
                    .Select(allocation => new LaborPortionInput(allocation.ProjectItemId, allocation.Portion)).ToList(),
                Assigned = db.WorkerAssignments.Any(assignment => assignment.WorkerId == line.WorkerId && assignment.ProjectId == projectId
                                                                  && assignment.StartDate <= before && (assignment.EndDate == null || assignment.EndDate >= before)),
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new PreviousTeamView(
            sheet.Id, sheet.WorkDate, sheet.Shift.ToString(),
            members.Select(member => new PreviousTeamMember(
                member.WorkerId, member.NameAr, member.NameEn, member.TradeId, member.TradeNameAr, member.TradeNameEn, member.WorkType, member.Allocations,
                member.Status == WorkerStatus.Active && member.Assigned)).ToList()));
    }
}
