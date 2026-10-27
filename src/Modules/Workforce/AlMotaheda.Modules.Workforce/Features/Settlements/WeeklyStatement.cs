using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Workforce.Features.Settlements;

/// <summary>
/// <c>GET /api/projects/{pid}/labor/weekly-statement?weekOf=yyyy-MM-dd</c>: one company work week of a project, per
/// worker (17-engineer-workspace.md). Only approved days are pay: approved, paid (allocations of payments that are
/// not voided), held (pending settlements and open payment requests) and what is left; days on sheets not approved
/// yet are counted apart, with no money. The same figures as <c>labor/payable</c> (one calculation,
/// <see cref="SettlementPlan"/>), for the week that holds <c>weekOf</c> (<c>Workforce:WeekStartsOn</c>).
/// </summary>
/// <remarks>
/// <c>canPay</c> says whether the caller may pay a worker part or all of what is left («دفع الفلوس»: payments Create,
/// a Finance request the Executive decides); <c>canSettle</c> whether they may record the week paid in cash from their
/// own custody. The server checks both again on the write; the flags only tell the app what to show.
/// </remarks>
internal static class WeeklyStatement
{
    internal sealed record StatementLine(
        int WorkerId, string? NameAr, string? NameEn, decimal Days, decimal Approved, decimal Paid, decimal Held, decimal Remaining, int WaitingLines);

    internal sealed record Response(
        DateOnly WeekFrom,
        DateOnly WeekTo,
        string WeekStartsOn,
        IReadOnlyList<StatementLine> Items,
        decimal Approved,
        decimal Paid,
        decimal Held,
        decimal Remaining,
        int WaitingLines,
        bool CanPay,
        bool CanSettle,
        decimal? CustodyBalance);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/projects/{projectId:int}/labor/weekly-statement", HandleAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.View)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.SeeMoney), (SettlementEndpoints.CustodyModule, PermissionAction.Create))
            .WithName("GetWeeklyLaborStatement")
            .WithSummary("One company work week per worker: approved, paid, held, remaining (approved sheets only), with what the caller may do (weekOf)");

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IPaymentRequests requests,
        ICustodyLedger custody,
        IOptions<WorkforceOptions> options,
        CompanyClock clock,
        CancellationToken cancellationToken,
        string? weekOf = null)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var day = Input.Clean(weekOf) is null ? clock.Today : Input.RequiredDate(weekOf, errors, "weekOf", "The week");
        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return WorkforceProblems.ProjectNotFound();
        }

        var startsOn = options.Value.WeekStartsOn;
        var (from, to) = WorkWeek.Of(day!.Value, startsOn);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var payables = await SettlementEndpoints.PayablesAsync(db, requests, projectId, from, to, null, cancellationToken);
        var waiting = await SettlementQueries.WaitingLines(db, projectId, from, to).ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var workerIds = payables.Select(payable => payable.WorkerId).Concat(waiting.Select(row => row.WorkerId)).Distinct().ToList();
        var workers = await db.Workers.AsNoTracking().Where(worker => workerIds.Contains(worker.Id))
            .Select(worker => new { worker.Id, worker.NameAr, worker.NameEn })
            .ToDictionaryAsync(worker => worker.Id, cancellationToken);

        var items = workerIds
            .Select(workerId =>
            {
                var payable = payables.FirstOrDefault(row => row.WorkerId == workerId);
                var worker = workers.GetValueOrDefault(workerId);
                return new StatementLine(
                    workerId, worker?.NameAr, worker?.NameEn, payable?.Days ?? 0, payable?.Approved ?? 0, payable?.Paid ?? 0, payable?.Held ?? 0,
                    payable?.Outstanding ?? 0, waiting.FirstOrDefault(row => row.WorkerId == workerId)?.Count ?? 0);
            })
            .OrderByDescending(item => item.Remaining)
            .ThenBy(item => item.NameEn)
            .ToList();

        var holds = await custody.CanHoldAsync(projectId, caller.UserId, cancellationToken);
        var writable = !project.WritesBlocked;
        var canPay = writable && httpContext.User.HasPermission(WorkforcePermissions.Payments, PermissionAction.Create);
        var canSettle = writable && holds && httpContext.User.HasPermission(WorkforcePermissions.Workers, PermissionAction.Create);
        // Only with custody View (decision P5): a site engineer settles from custody without seeing its balance.
        decimal? balance = holds && httpContext.User.HasPermission(SettlementEndpoints.CustodyModule, PermissionAction.View)
            ? await custody.BalanceAsync(projectId, caller.UserId, cancellationToken)
            : null;

        return TypedResults.Ok(new Response(
            from, to, startsOn.ToString(), items, items.Sum(item => item.Approved), items.Sum(item => item.Paid), items.Sum(item => item.Held),
            items.Sum(item => item.Remaining), items.Sum(item => item.WaitingLines), canPay, canSettle, balance));
    }
}
