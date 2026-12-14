using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Features.Payments;
using AlMotaheda.Modules.Subcontractors.Features.Work;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Integration;

/// <summary>
/// Writes a subcontractor payment when its Finance request is paid, in Finance's transaction and under the project's
/// lock, then settles the contract's oldest approved, unpaid work with it (as a payment always did). The contract
/// value is checked again.
/// </summary>
internal sealed class SubcontractPaymentSource(
    DbContextOptions<SubcontractorsDbContext> options,
    SubcontractorsDbContext db,
    CompanyClock clock,
    SubcontractorsLog log) : IPaymentSource
{
    public string SourceType => PaymentSourceTypes.SubcontractPayment;

    public async Task<int> SettleAsync(PaymentSettlement settlement, SharedTransaction transaction, CancellationToken cancellationToken)
    {
        var projectId = settlement.ProjectId ?? throw new PaymentNotPayableException("A subcontract payment belongs to one project.");
        var line = settlement.Lines.SingleOrDefault(candidate => candidate.RecordType == PaidRecordTypes.SubContract)
                   ?? throw new PaymentNotPayableException("The request doesn't name its contract.");
        var purpose = SubcontractPayload.Read(settlement.Payload);

        await using var joined = await transaction.JoinAsync(
            options, SubcontractorsDatabase.Configure, joinedOptions => new SubcontractorsDbContext(joinedOptions), cancellationToken);

        if (!await AppLock.TryAcquireAsync(joined, AppLock.Project(projectId), cancellationToken))
        {
            throw new PaymentNotPayableException("The project is busy. Try again in a moment.");
        }

        var contract = await joined.SubContracts.AsNoTracking()
            .Where(candidate => candidate.Id == line.RecordId && candidate.ProjectId == projectId && candidate.SubcontractorId == settlement.PayeeId)
            .Select(candidate => new { candidate.Model, Value = candidate.Value + (joined.ContractVariations.Where(variation => variation.ContractId == candidate.Id && variation.Status == VariationStatus.Approved).Sum(variation => (decimal?)variation.Amount) ?? 0) })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new PaymentNotPayableException("The contract is no longer on this project for this subcontractor.");
        var picks = SubcontractPayload.Picks(settlement.Payload);

        var paid = await joined.SubPayments
            .Where(payment => payment.ContractId == line.RecordId && payment.VoidedAt == null)
            .SumAsync(payment => payment.Amount, cancellationToken);
        // An open account has no value: what it may be paid is its approved work (it never takes an advance).
        var ceiling = contract.Model == ContractModel.OpenAccount
            ? await OpenAccounts.ApprovedWorkAsync(joined, line.RecordId, cancellationToken)
            : contract.Value;
        // Custody cash already handed over and waiting for review counts as paid: Finance never pays it again.
        var pendingCash = await SubPaymentRequests.PendingCashAsync(joined, line.RecordId, null, cancellationToken);
        if (!WorkRules.FitsContractValue(ceiling, paid + pendingCash, settlement.Amount))
        {
            throw new PaymentNotPayableException(contract.Model == ContractModel.OpenAccount
                ? "The payment is more than the approved work still unpaid on this account."
                : "The payment no longer fits in the contract value.");
        }

        var now = clock.UtcNow;
        var payment = new SubPayment
        {
            ContractId = line.RecordId,
            PaymentDate = settlement.PaidOn,
            Amount = settlement.Amount,
            Method = Enum.Parse<SubPaymentMethod>(settlement.Method),
            Purpose = purpose,
            Reference = settlement.Reference,
            Notes = settlement.Notes,
            IdempotencyKey = settlement.IdempotencyKey,
            CreatedAt = now,
            CreatedBy = settlement.RequestedBy,
        };
        joined.SubPayments.Add(payment);
        await joined.SaveChangesAsync(cancellationToken);

        // The work the payer chose first, then (saved first, so the settlement sees the payment with its id and the
        // oldest-first order is exact) any rest oldest first.
        var allocations = 0;
        if (picks is not null)
        {
            allocations += await WorkAllocations.ApplyAsync(joined, payment, picks, now, cancellationToken);
            await joined.SaveChangesAsync(cancellationToken);
        }

        allocations += await ContractSettlement.ApplyAsync(joined, line.RecordId, now, cancellationToken);
        await joined.SaveChangesAsync(cancellationToken);

        log.PaymentRecorded(settlement.ConfirmedBy, projectId, line.RecordId, payment.Id, allocations);
        return payment.Id;
    }

    public async Task<IReadOnlyDictionary<int, PayeeName>> PayeeNamesAsync(IReadOnlyCollection<int> payeeIds, CancellationToken cancellationToken) =>
        await db.Subcontractors.AsNoTracking()
            .Where(company => payeeIds.Contains(company.Id))
            .ToDictionaryAsync(company => company.Id, company => new PayeeName(company.NameAr, company.NameEn), cancellationToken);
}
