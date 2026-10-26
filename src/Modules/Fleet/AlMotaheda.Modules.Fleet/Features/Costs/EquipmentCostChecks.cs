using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Costs;

/// <summary>
/// The checks of a rental invoice against its agreement (16-project-equipment.md, section 3). Run inside the
/// transaction, under the project's lock, so two invoices can't both fit the same remaining commitment.
/// </summary>
internal static class RentalInvoiceCheck
{
    /// <summary>
    /// Checks the agreement a rental cost names: on this project, for this machine and lessor, at the agreement's basis
    /// and an allowed rate, within the commitment. A rental cost of a machine rented under an agreement on that date must
    /// name it. Field problems go to <paramref name="errors"/>; the commitment conflict is returned (409).
    /// </summary>
    /// <param name="currentCostId">The cost being fixed (its own amount is not counted twice), or <c>null</c>.</param>
    /// <returns>The fields to save (the agreement's price item is copied when the cost names none), or a 409.</returns>
    public static async Task<(EquipmentCostFields Fields, ProblemHttpResult? Problem)> CheckAsync(
        FleetDbContext db, int projectId, EquipmentCostFields fields, int? currentCostId, ValidationErrors errors, CancellationToken cancellationToken)
    {
        if (fields.Type != EquipmentCostType.Rental)
        {
            return (fields, null);
        }

        if (fields.RentalAgreementId is not { } agreementId)
        {
            var covering = await RentalAgreementQueries.Covering(db, projectId, fields.EquipmentId, fields.CostDate)
                .Select(agreement => agreement.Number)
                .FirstOrDefaultAsync(cancellationToken);
            if (covering is not null)
            {
                errors.Add("rentalAgreementId", $"This machine is rented under {covering} on that date. Record its rental against the agreement.");
            }

            return (fields, null);
        }

        var agreement = await RentalAgreementQueries.One(db, projectId, agreementId).SingleOrDefaultAsync(cancellationToken);
        if (agreement is null)
        {
            errors.Add("rentalAgreementId", "The rental agreement was not found on this project.");
            return (fields, null);
        }

        if (agreement.EquipmentId != fields.EquipmentId)
        {
            errors.Add("rentalAgreementId", "The rental agreement is for another machine.");
        }

        if (fields.SupplierId != agreement.SupplierId)
        {
            errors.Add("supplierId", "A rental invoice is owed to the lessor of its agreement.");
        }

        var terms = agreement.Terms;
        if (RentalAgreementRules.InvoiceTerms(terms, fields.Basis, fields.Rate) is { } problem)
        {
            errors.Add(problem.Field, problem.Message);
        }

        if (errors.HasErrors)
        {
            return (fields, null);
        }

        var others = await db.EquipmentCosts.AsNoTracking()
            .Where(cost => cost.RentalAgreementId == agreementId && cost.Id != (currentCostId ?? 0))
            .Select(cost => new
            {
                cost.Status,
                Amount = cost.Amount + (cost.Adjustments.Where(adjustment => adjustment.Status == AdjustmentStatus.Approved)
                    .Sum(adjustment => (decimal?)adjustment.Amount) ?? 0),
            })
            .ToListAsync(cancellationToken);
        var billable = RentalAgreementRules.Billable(RentalAgreementRules.Commitment(terms), others.Select(other => (other.Status, other.Amount)));
        if (fields.Amount > billable)
        {
            return (fields, FleetProblems.AboveCommitment(Math.Max(0, billable)));
        }

        var withPriceItem = fields.PriceItemId is null && agreement.PriceItemId is { } agreed && fields.Basis is not (null or CostBasis.Lump)
            ? fields with { PriceItemId = agreed }
            : fields;
        return (withPriceItem, null);
    }
}

/// <summary>A price comparison made for a cost, and whether it must wait for the Executive.</summary>
internal sealed record CostPriceCheck(PriceVerdict Verdict, string Unit, decimal UnitPrice, decimal Quantity, bool Gates);

/// <summary>
/// Price Control on equipment costs (doc 10 and doc 16 section 3): the same policy as every other module. Per unit, at
/// the cost date, the supplier's own range first. Above the range: refused under <c>Block</c>; otherwise it needs a
/// justification, and under <c>ExecutiveApproval</c> a case is opened and the cost waits for the Executive's decision.
/// </summary>
internal static class EquipmentCostPriceControl
{
    /// <returns>The comparison (<c>null</c> when the cost names no price item), or a 409 under the Block policy.</returns>
    public static async Task<(CostPriceCheck? Check, ProblemHttpResult? Problem)> CheckAsync(
        IPriceControl priceControl, EquipmentCostFields fields, ValidationErrors errors, CancellationToken cancellationToken)
    {
        if (fields.PriceItemId is not { } priceItemId)
        {
            return (null, null);
        }

        var items = await priceControl.FindItemsAsync([priceItemId], cancellationToken);
        if (!items.TryGetValue(priceItemId, out var item) || !item.IsActive)
        {
            errors.Add("priceItemId", "The price item was not found or is inactive.");
            return (null, null);
        }

        if (EquipmentPricing.Priced(fields) is not { } priced)
        {
            errors.Add("priceItemId", "A lump sum has no unit price, so it can't be compared with a reference price.");
            return (null, null);
        }

        var verdict = await priceControl.CheckAsync(
            new PriceCheckRequest(priceItemId, fields.SupplierId, fields.CostDate, priced.Unit, priced.UnitPrice, priced.Quantity), cancellationToken);
        if (verdict.Result == PriceVerdict.UnitMismatch)
        {
            errors.Add("priceItemId", $"The price item is per {item.Unit}, not per {priced.Unit}, so the price can't be compared.");
            return (null, null);
        }

        if (verdict.IsAboveRange)
        {
            if (verdict.Blocked)
            {
                return (null, FleetProblems.PriceBlocked(priced.UnitPrice, verdict.MaxPrice ?? 0, priced.Unit));
            }

            if (fields.PriceJustification is null)
            {
                errors.Add("priceJustification", $"The price per {priced.Unit} is {verdict.VariancePerUnit:0.00} above the highest reference price {verdict.MaxPrice:0.00}: say why.");
                return (null, null);
            }
        }

        return (new CostPriceCheck(verdict, priced.Unit, priced.UnitPrice, priced.Quantity, verdict.IsAboveRange && verdict.Gates), null);
    }

    /// <summary>Copies the comparison onto the cost, as made.</summary>
    public static void Apply(EquipmentCost cost, CostPriceCheck? check)
    {
        cost.PriceCheck = check?.Verdict.Result;
        cost.ReferenceMaxPrice = check?.Verdict.MaxPrice;
        cost.PriceExceptionId = null;
    }

    /// <summary>Opens the case for a gated cost, in the caller's transaction, after the cost has its id.</summary>
    public static async Task OpenCaseAsync(
        IPriceControl priceControl, FleetDbContext db, EquipmentCost cost, CostPriceCheck check, string machine, int userId, CancellationToken cancellationToken)
    {
        cost.PriceExceptionId = await priceControl.OpenExceptionAsync(
            new PriceExceptionDraft(
                PriceExceptionSources.EquipmentCost, cost.Id, cost.ProjectId, cost.SupplierId, cost.PriceItemId!.Value, check.Verdict, check.Unit, check.Quantity,
                check.UnitPrice, cost.PriceJustification, $"{cost.Type} {machine}{(cost.InvoiceNo is null ? "" : $" · {cost.InvoiceNo}")}", cost.CostDate, userId),
            SharedTransaction.Of(db),
            cancellationToken);
    }
}
