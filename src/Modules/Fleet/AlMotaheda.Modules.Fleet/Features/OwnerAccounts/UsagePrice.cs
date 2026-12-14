using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>An operation's rate compared with its Price Control item, as made when it was recorded or corrected.</summary>
internal sealed record UsagePriceCheck(int PriceItemId, PriceVerdict Verdict, string Unit, decimal Rate, decimal Quantity, string? Reason)
{
    /// <summary>
    /// The rate is not an approved price (above the item's approved range, or no approved range yet): a price-change
    /// proposal that the Price Control Center decides before the operation may count as money.
    /// </summary>
    public bool IsProposal => Verdict.Result is PriceVerdict.AboveRange or PriceVerdict.NoReference;
}

/// <summary>
/// Stage 2 of the three-stage review (owner request 2026-12-14, doc 16 §10): the daily rate of each operation is a
/// Price Control item ("Excavator daily rate", per Day). The engineer records the operation at an approved price, or
/// proposes another rate with a reason; a proposal opens a case in the Price Control Center, which the Executive decides
/// there (approve for this operation only, approve with a new price from a date, or reject). The operation keeps its own
/// rate and amount for good: a later price never rewrites it.
/// </summary>
internal static class UsagePrice
{
    public const string Source = PriceExceptionSources.EquipmentUsage;

    /// <summary>The Price Control unit an operation's rate is per: the method's unit, a lot for a fixed price.</summary>
    public static string? UnitOf(PricingMethod method, string? customUnit) =>
        method == PricingMethod.Fixed ? MeasurementUnits.Lot : OwnerLedger.UnitOf(method, customUnit);

    /// <returns>The comparison (null with the field errors added), or a 409 when the company policy blocks the price.</returns>
    public static async Task<(UsagePriceCheck? Check, ProblemHttpResult? Problem)> CheckAsync(
        IPriceControl priceControl, int? priceItemId, decimal? rate, PricingMethod method, string? customUnit, UsageQuantity measure, DateOnly? date,
        int? supplierId, string? reason, ValidationErrors errors, CancellationToken cancellationToken)
    {
        if (priceItemId is not { } itemId)
        {
            errors.Add("priceItemId", "Choose the Price Control item the rate is priced by (for example \"Excavator daily rate\", per Day).");
            return (null, null);
        }

        var items = await priceControl.FindItemsAsync([itemId], cancellationToken);
        if (!items.TryGetValue(itemId, out var item) || !item.IsActive)
        {
            errors.Add("priceItemId", "The price item was not found or is inactive.");
            return (null, null);
        }

        var quantity = UsagePricing.BillableQuantity(method, measure);
        if (rate is not { } unitPrice || date is not { } day || quantity <= 0 || UnitOf(method, customUnit) is not { } unit)
        {
            return (null, null);
        }

        var verdict = await priceControl.CheckAsync(new PriceCheckRequest(itemId, supplierId, day, unit, unitPrice, quantity), cancellationToken);
        if (verdict.Result == PriceVerdict.UnitMismatch)
        {
            errors.Add("priceItemId", $"The price item is per {item.Unit}, not per {unit}, so the rate can't be priced by it.");
            return (null, null);
        }

        if (verdict.IsAboveRange && verdict.Blocked)
        {
            return (null, FleetProblems.PriceBlocked(unitPrice, verdict.MaxPrice ?? 0, unit));
        }

        var check = new UsagePriceCheck(itemId, verdict, unit, unitPrice, quantity, reason);
        if (check.IsProposal && reason is null)
        {
            errors.Add("priceReason", verdict.IsAboveRange
                ? $"The rate {unitPrice:0.00} per {unit} is above the approved price ({verdict.MaxPrice:0.00}): say why. It goes to the Price Control Center as a price-change proposal."
                : $"\"{item.NameEn}\" has no approved price on {day:yyyy-MM-dd}: say why this rate. It goes to the Price Control Center as a price proposal.");
            return (null, null);
        }

        return (check, null);
    }

    /// <summary>Copies the comparison onto the operation, as made. A new proposal's case is opened once the operation has its id.</summary>
    public static void Apply(EquipmentUsage usage, UsagePriceCheck check)
    {
        usage.PriceItemId = check.PriceItemId;
        usage.Rate = check.Rate;
        usage.PriceCheck = check.Verdict.Result;
        usage.PriceReason = check.IsProposal ? check.Reason : null;
        usage.PriceExceptionId = null;
    }

    /// <summary>Opens the price case of a proposal, in the caller's transaction, after the operation has its id.</summary>
    public static async Task OpenCaseAsync(
        IPriceControl priceControl, FleetDbContext db, EquipmentUsage usage, UsagePriceCheck check, string machine, int? supplierId, int userId,
        CancellationToken cancellationToken)
    {
        usage.PriceExceptionId = await priceControl.OpenExceptionAsync(
            new PriceExceptionDraft(
                Source, usage.Id, usage.ProjectId, supplierId, check.PriceItemId, check.Verdict, check.Unit, check.Quantity, check.Rate, check.Reason,
                $"{machine} · {usage.WorkDate:yyyy-MM-dd}", usage.WorkDate, userId),
            SharedTransaction.Of(db),
            cancellationToken);
    }

    /// <summary>The newest price case of each operation, by operation id (operations with no case are left out).</summary>
    public static async Task<IReadOnlyDictionary<int, PriceExceptionState>> StatesAsync(
        IPriceControl? priceControl, IReadOnlyCollection<EquipmentUsage> usage, CancellationToken cancellationToken)
    {
        var ids = usage.Where(row => row.PriceExceptionId is not null).Select(row => row.Id).ToList();
        return priceControl is null || ids.Count == 0
            ? new Dictionary<int, PriceExceptionState>()
            : await priceControl.StatesAsync(Source, ids, cancellationToken);
    }

    /// <summary>Whether the operation's price is still open in the Price Control Center (its newest case pending or rejected).</summary>
    public static async Task<bool> IsOpenAsync(IPriceControl priceControl, EquipmentUsage usage, CancellationToken cancellationToken) =>
        (await StatesAsync(priceControl, [usage], cancellationToken)).TryGetValue(usage.Id, out var state) && state.IsOpen;

    /// <summary>Where the operation's price stands: Approved (an approved price, or a case approved), Pending, Rejected, or null (recorded before the price stage).</summary>
    public static string? Status(EquipmentUsage usage, IReadOnlyDictionary<int, PriceExceptionState> states) =>
        usage.PriceItemId is null ? null
        : !states.TryGetValue(usage.Id, out var state) ? "Approved"
        : state.IsApproved ? "Approved"
        : state.Status == "Withdrawn" ? (usage.PriceExceptionId == state.ExceptionId ? "Pending" : "Approved")
        : state.Status;
}
