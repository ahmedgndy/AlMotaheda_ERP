using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Integration;

/// <summary>
/// Subcontractors' section of a person's home page and engineer workspace (17-engineer-workspace.md): the contracts
/// they wrote that are not signed yet (draft, submitted, returned), their amendments waiting for an Executive, and the
/// cash they paid subcontractors from their custody, by status. Only their own records, on their projects.
/// </summary>
internal sealed class SubcontractorsPersonalOverview(SubcontractorsDbContext db) : IPersonalOverviewSource
{
    public string Section => "Subcontracts";

    public async Task<PersonalOverviewSection?> LoadAsync(PersonalOverviewQuery query, CancellationToken cancellationToken)
    {
        var me = query.UserId;
        var projects = query.ProjectIds.ToList();
        if (projects.Count == 0)
        {
            return null;
        }

        var contracts = await db.SubContracts.AsNoTracking()
            .Where(contract => contract.CreatedBy == me && projects.Contains(contract.ProjectId)
                && (contract.Review == ContractReview.Draft || contract.Review == ContractReview.Submitted || contract.Review == ContractReview.Returned))
            .OrderByDescending(contract => contract.Id)
            .Take(50)
            .Select(contract => new { contract.Id, contract.ProjectId, contract.Review, contract.CreatedAt, contract.SubmittedAt, contract.ReviewNote, contract.Subcontractor.NameAr, contract.Subcontractor.NameEn })
            .ToListAsync(cancellationToken);
        var amendments = await db.ContractAmendments.AsNoTracking()
            .Where(amendment => amendment.RequestedBy == me && projects.Contains(amendment.ProjectId) && amendment.Status == AmendmentStatus.Pending)
            .OrderByDescending(amendment => amendment.Id)
            .Take(50)
            .Select(amendment => new { amendment.Id, amendment.ProjectId, amendment.ContractId, amendment.RequestedAt })
            .ToListAsync(cancellationToken);
        var cash = await db.SubCashPayments.AsNoTracking()
            .Where(payment => (payment.HolderUserId == me || payment.RecordedBy == me) && projects.Contains(payment.ProjectId))
            .OrderByDescending(payment => payment.Id)
            .Take(50)
            .Select(payment => new { payment.Id, payment.ProjectId, payment.ContractId, payment.Amount, payment.PaidOn, payment.Status, payment.RecordedAt, payment.ReviewNote })
            .ToListAsync(cancellationToken);
        if (contracts.Count == 0 && amendments.Count == 0 && cash.Count == 0)
        {
            return null;
        }

        var items = contracts.Select(contract => new PersonalOverviewItem(
                "SubContract", contract.Id, contract.ProjectId, contract.Review.ToString(), DateOnly.FromDateTime(contract.CreatedAt), contract.SubmittedAt ?? contract.CreatedAt,
                $"عقد {contract.NameAr}", $"Contract with {contract.NameEn}", null,
                contract.Review == ContractReview.Returned ? contract.ReviewNote : null, $"/api/projects/{contract.ProjectId}/subcontracts/{contract.Id}"))
            .Concat(amendments.Select(amendment => new PersonalOverviewItem(
                "ContractAmendment", amendment.Id, amendment.ProjectId, nameof(AmendmentStatus.Pending), DateOnly.FromDateTime(amendment.RequestedAt), amendment.RequestedAt,
                "ملحق عقد بانتظار قرار الإدارة", "Contract amendment waiting for an Executive", null, null,
                $"/api/projects/{amendment.ProjectId}/subcontracts/{amendment.ContractId}/amendments")))
            .Concat(cash.Select(payment => new PersonalOverviewItem(
                "SubCashPayment", payment.Id, payment.ProjectId, payment.Status.ToString(), payment.PaidOn, payment.RecordedAt,
                "دفعة نقدية لمقاول باطن من العهدة", "Cash paid to a subcontractor from custody", payment.Amount,
                payment.Status == CashPaymentStatus.Rejected ? payment.ReviewNote : null, $"/api/projects/{payment.ProjectId}/subcontract-cash-payments")))
            .OrderByDescending(item => item.Since).Take(query.Limit).ToList();

        var pendingCash = cash.Where(payment => payment.Status == CashPaymentStatus.Pending).ToList();
        var figures = new Dictionary<string, decimal>
        {
            ["contractsDraft"] = contracts.Count(contract => contract.Review == ContractReview.Draft),
            ["contractsSubmitted"] = contracts.Count(contract => contract.Review == ContractReview.Submitted),
            ["contractsReturned"] = contracts.Count(contract => contract.Review == ContractReview.Returned),
            ["amendmentsPending"] = amendments.Count,
            ["cashPaymentsPending"] = pendingCash.Count,
            ["cashPaymentsPendingAmount"] = pendingCash.Sum(payment => payment.Amount),
        };
        return new PersonalOverviewSection(Section, figures, items);
    }
}
