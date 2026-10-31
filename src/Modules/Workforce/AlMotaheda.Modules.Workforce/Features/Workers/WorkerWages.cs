using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Workforce.Features.Workers;

/// <summary>
/// Labor Price Control for a new worker's wage: the trade names its day rate in the central price list, and the agreed
/// wage is compared with that item's range on the day (never with a list kept here). Inside the range the worker is
/// active at once; above or below it the worker waits for the Executive's decision on a price case, and the proposed
/// wage is kept apart from the rate the worker gets.
/// </summary>
internal static class WorkerWages
{
    /// <summary>A linked price item is an active item priced per <c>Day</c>.</summary>
    public static async Task CheckTradeLinkAsync(IPriceControl prices, int priceItemId, ValidationErrors errors, CancellationToken cancellationToken)
    {
        var items = await prices.FindItemsAsync([priceItemId], cancellationToken);
        if (!items.TryGetValue(priceItemId, out var item))
        {
            errors.Add("priceItemId", "The price list item was not found.");
        }
        else if (!string.Equals(item.Unit, MeasurementUnits.Day, StringComparison.Ordinal))
        {
            errors.Add("priceItemId", $"A trade's wage is a day rate: choose a price list item priced per {MeasurementUnits.Day}, not per {item.Unit}.");
        }
    }

    /// <summary>The comparison of <paramref name="dailyRate"/> with the trade's range, or <c>null</c> when the trade has no price item.</summary>
    public static async Task<PriceVerdict?> CheckAsync(IPriceControl prices, int? priceItemId, decimal dailyRate, DateOnly day, CancellationToken cancellationToken) =>
        priceItemId is { } id
            ? await prices.CheckAsync(new PriceCheckRequest(id, null, day, MeasurementUnits.Day, dailyRate, 1m), cancellationToken)
            : null;

    /// <summary>Above or below the range: the wage needs the Executive's approval.</summary>
    public static bool NeedsApproval(PriceVerdict? verdict) =>
        verdict is { Result: PriceVerdict.AboveRange or PriceVerdict.BelowRange };

    /// <summary>What the registration form shows before saving.</summary>
    internal sealed record WageCheckView(string Result, decimal? MinPrice, decimal? MaxPrice, bool NeedsApproval);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/workers/wage-check", HandleAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.Create), (WorkforcePermissions.Workers, PermissionAction.Edit))
            .WithName("CheckWorkerWage")
            .WithSummary("How a proposed daily wage compares with the trade's labor price range (tradeId, dailyRate)");

    internal static async Task<Results<Ok<WageCheckView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int? tradeId,
        decimal? dailyRate,
        WorkforceDbContext db,
        IPriceControl prices,
        CompanyClock clock,
        CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        if (tradeId is null or < 1)
        {
            errors.Add("tradeId", "tradeId is required.");
        }

        if (dailyRate is null or <= 0)
        {
            errors.Add("dailyRate", "dailyRate must be greater than zero.");
        }

        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        var trade = await db.Trades.AsNoTracking().Where(candidate => candidate.Id == tradeId).Select(candidate => new { candidate.PriceItemId }).SingleOrDefaultAsync(cancellationToken);
        if (trade is null)
        {
            errors.Add("tradeId", "The trade was not found.");
            return WorkforceProblems.Validation(errors);
        }

        var verdict = await CheckAsync(prices, trade.PriceItemId, dailyRate!.Value, clock.Today, cancellationToken);
        return TypedResults.Ok(verdict is null
            ? new WageCheckView(PriceVerdict.NoReference, null, null, false)
            : new WageCheckView(verdict.Result, verdict.MinPrice, verdict.MaxPrice, NeedsApproval(verdict)));
    }
}
