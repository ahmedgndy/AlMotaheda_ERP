using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Integration;

/// <summary>
/// Writes an equipment owner's payment when its Finance request is paid, in Finance's transaction and under the owner's
/// lock. Each line is checked again: a usage-billed agreement of this owner with at least that much still owed (work
/// may have been reversed or deducted since the request). A project custody hold becomes final here, once.
/// </summary>
internal sealed class EquipmentOwnerPaymentSource(
    DbContextOptions<FleetDbContext> options,
    ICustodyLedger custody,
    CompanyClock clock,
    FleetLog log) : IPaymentSource
{
    public string SourceType => OwnerPaymentCodes.SourceType;

    public async Task<int> SettleAsync(PaymentSettlement settlement, SharedTransaction transaction, CancellationToken cancellationToken)
    {
        var lines = settlement.Lines.Where(line => line.RecordType == OwnerPaymentCodes.RecordType).ToList();
        if (lines.Count == 0 || lines.Sum(line => line.Amount) != settlement.Amount)
        {
            throw new PaymentNotPayableException("The request doesn't name the rentals it pays.");
        }

        await using var joined = await transaction.JoinAsync(options, FleetDatabase.Configure, joinedOptions => new FleetDbContext(joinedOptions), cancellationToken);
        if (!await AppLock.TryAcquireAsync(joined, AppLock.Owner(settlement.PayeeId), cancellationToken))
        {
            throw new PaymentNotPayableException("The owner's account is busy. Try again in a moment.");
        }

        foreach (var group in lines.GroupBy(line => line.RecordId))
        {
            var agreement = await joined.EquipmentRentalAgreements.AsNoTracking()
                .Where(candidate => candidate.Id == group.Key).Select(candidate => new { candidate.OwnerId, candidate.PricingMethod })
                .SingleOrDefaultAsync(cancellationToken);
            var balance = await OwnerLedger.AgreementBalanceAsync(joined, group.Key, cancellationToken);
            if (agreement is null || agreement.OwnerId != settlement.PayeeId || agreement.PricingMethod is null || group.Sum(line => line.Amount) > balance.Remaining)
            {
                throw new PaymentNotPayableException($"Rental agreement {group.Key} no longer owes this much to the owner.");
            }
        }

        var payment = new EquipmentOwnerPayment
        {
            OwnerId = settlement.PayeeId,
            PaymentRequestId = settlement.RequestId,
            PaidOn = settlement.PaidOn,
            Amount = settlement.Amount,
            Method = settlement.Method,
            Reference = settlement.Reference ?? settlement.RequestNumber,
            RecordedAt = clock.UtcNow,
            RequestedBy = settlement.RequestedBy,
            ConfirmedBy = settlement.ConfirmedBy,
        };
        foreach (var line in lines)
        {
            payment.Allocations.Add(new EquipmentOwnerPaymentAllocation { AgreementId = line.RecordId, ProjectId = line.ProjectId, Amount = line.Amount });
        }

        joined.EquipmentOwnerPayments.Add(payment);
        await joined.SaveChangesAsync(cancellationToken);

        // Paid from the requester's project custody: its hold becomes final now, once (nothing happens for other payments).
        await custody.PostAsync(CustodySourceTypes.EquipmentOwnerPaymentRequest, settlement.RequestId, transaction, cancellationToken);
        log.OwnerPaymentWritten(payment.Id, settlement.RequestId, settlement.PayeeId, settlement.Amount);
        return payment.Id;
    }

    /// <summary>Rejected or cancelled before it was paid: a project custody hold goes back to the custody, once.</summary>
    public Task OnClosedAsync(int requestId, SharedTransaction transaction, CancellationToken cancellationToken) =>
        custody.ReleaseAsync(CustodySourceTypes.EquipmentOwnerPaymentRequest, requestId, transaction, cancellationToken);

    public async Task<IReadOnlyDictionary<int, PayeeName>> PayeeNamesAsync(IReadOnlyCollection<int> payeeIds, CancellationToken cancellationToken)
    {
        await using var db = new FleetDbContext(options);
        return await db.EquipmentOwners.AsNoTracking().Where(owner => payeeIds.Contains(owner.Id))
            .ToDictionaryAsync(owner => owner.Id, owner => new PayeeName(owner.Name, owner.Name), cancellationToken);
    }
}
