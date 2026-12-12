using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>
/// Usage-billed rentals as equipment cost of their project (owner decision 5): per agreement, approved work, charges
/// and owner-billed fuel less deductions are recognised; owner payments settle them (never above the net); records
/// waiting for review are pending. They are given as settlement rows, so the project figures, the work-item totals and
/// the equipment lists add them through the same rule as equipment costs. Company-paid fuel is already an equipment
/// cost and fuel included in the rate costs nothing: neither is counted here.
/// </summary>
internal static class RentalUsageCosts
{
    private static readonly string[] Kinds = [StatementKinds.Usage, StatementKinds.Charge, StatementKinds.OwnerFuel, StatementKinds.Deduction, StatementKinds.Payment];

    public static async Task<List<EquipmentCostSettlementRow>> RowsAsync(
        FleetDbContext db, int projectId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var lines = (await OwnerLedger.LinesAsync(db, new LedgerFilter(ProjectId: projectId, From: from, To: to), cancellationToken))
            .Where(line => Kinds.Contains(line.Kind))
            .ToList();
        if (lines.Count == 0)
        {
            return [];
        }

        var ids = lines.Select(line => line.AgreementId).Distinct().ToList();
        var items = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => ids.Contains(agreement.Id))
            .Select(agreement => new { agreement.Id, agreement.Assignment.ProjectItemId })
            .ToDictionaryAsync(agreement => agreement.Id, agreement => agreement.ProjectItemId, cancellationToken);

        var rows = new List<EquipmentCostSettlementRow>();
        foreach (var group in lines.GroupBy(line => line.AgreementId))
        {
            var first = group.First();
            var item = items.GetValueOrDefault(group.Key);
            var balance = OwnerLedger.Balance(group);
            var net = Math.Max(0, balance.Net);
            var paid = Math.Min(balance.Paid, net);
            var date = group.Max(line => line.Date);

            // Synthetic rows carry the agreement's id, negated, so they never collide with an equipment cost's id.
            if (paid > 0)
            {
                rows.Add(new EquipmentCostSettlementRow(-group.Key, first.EquipmentId, EquipmentCostType.Rental, EquipmentCostStatus.Approved, CostChannel.Credit,
                    date, paid, null, PaymentRecorded: true, item));
            }

            if (net - paid > 0)
            {
                rows.Add(new EquipmentCostSettlementRow(-group.Key, first.EquipmentId, EquipmentCostType.Rental, EquipmentCostStatus.Approved, CostChannel.Credit,
                    date, net - paid, null, PaymentRecorded: false, item));
            }

            var pending = OwnerLedger.PendingReview(group);
            if (pending > 0)
            {
                rows.Add(new EquipmentCostSettlementRow(-group.Key, first.EquipmentId, EquipmentCostType.Rental, EquipmentCostStatus.Recorded, CostChannel.Credit,
                    date, pending, null, PaymentRecorded: false, item));
            }
        }

        return rows;
    }

    /// <summary>What an active usage-billed agreement still commits: the agreed amount less the work approved on it so far.</summary>
    public static async Task<decimal> CommittedAsync(FleetDbContext db, int projectId, CancellationToken cancellationToken)
    {
        var active = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.ProjectId == projectId && agreement.Status == RentalAgreementStatus.Active && agreement.PricingMethod != null)
            .Select(agreement => new { agreement.Id, agreement.OriginalAmount })
            .ToListAsync(cancellationToken);
        if (active.Count == 0)
        {
            return 0;
        }

        var lines = await OwnerLedger.LinesAsync(db, new LedgerFilter(ProjectId: projectId), cancellationToken);
        var rental = lines.GroupBy(line => line.AgreementId).ToDictionary(group => group.Key, group => OwnerLedger.Balance(group).Rental);
        return active.Sum(agreement => Math.Max(0, agreement.OriginalAmount - rental.GetValueOrDefault(agreement.Id)));
    }
}
