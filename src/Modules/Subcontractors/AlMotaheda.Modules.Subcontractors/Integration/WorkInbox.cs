using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Integration;

/// <summary>
/// Subcontractors' part of the work inbox: measured work, manpower sheets and contract value changes recorded for
/// review (subcontractors Approve, never the recorder). Work has no "returned" state; rejected work is final. Amounts only with
/// subcontractors See money. The parent id is the subcontract, whose page lists the work.
/// </summary>
internal sealed class SubcontractorsInboxSource(SubcontractorsDbContext db) : IWorkInboxSource
{
    public async Task<IReadOnlyList<WorkInboxItem>> ListAsync(WorkInboxQuery query, CancellationToken cancellationToken)
    {
        var ids = query.ProjectIds.ToList();
        var me = query.UserId;
        var seesMoney = query.Caller.HasPermission(SubPermissions.Module, PermissionAction.SeeMoney);

        // Cash paid from a custody waits for a custody reviewer, who may not review subcontract work.
        var cash = query.Caller.HasPermission(SubPermissions.Custody, PermissionAction.Approve)
            ? await db.SubCashPayments.AsNoTracking()
                .Where(payment => ids.Contains(payment.ProjectId) && payment.Status == CashPaymentStatus.Pending && payment.RecordedBy != me && payment.HolderUserId != me)
                .OrderBy(payment => payment.RecordedAt)
                .Take(query.Limit)
                .Select(payment => new
                {
                    payment.Id, payment.ProjectId, payment.ContractId, payment.PaidOn, payment.RecordedAt, payment.RecordedBy, payment.Amount,
                    payment.Contract.Subcontractor.NameAr, payment.Contract.Subcontractor.NameEn,
                })
                .ToListAsync(cancellationToken)
            : [];
        var cashItems = cash.Select(payment => new WorkInboxItem(
            WorkInboxReasons.Review, WorkInboxRecordTypes.SubCashPayment, payment.ProjectId, payment.Id, payment.ContractId, payment.PaidOn, payment.RecordedAt,
            Name(payment.NameAr, payment.NameEn), payment.Amount, payment.RecordedBy, null)).ToList();

        if (!query.Caller.HasPermission(SubPermissions.Module, PermissionAction.Approve))
        {
            return cashItems;
        }

        // Contracts sent for review by someone else, and (for an Executive) amendments asked by someone else.
        var contracts = await db.SubContracts.AsNoTracking()
            .Where(contract => ids.Contains(contract.ProjectId) && contract.Review == ContractReview.Submitted && contract.CreatedBy != me && contract.SubmittedBy != me)
            .OrderBy(contract => contract.SubmittedAt)
            .Take(query.Limit)
            .Select(contract => new { contract.Id, contract.ProjectId, contract.SubmittedAt, contract.SubmittedBy, contract.Value, contract.Subcontractor.NameAr, contract.Subcontractor.NameEn })
            .ToListAsync(cancellationToken);
        var amendments = query.Caller.GetRoleCode() == Modules.Access.Contracts.AccessRoles.Executive
            ? await db.ContractAmendments.AsNoTracking()
                .Where(amendment => ids.Contains(amendment.ProjectId) && amendment.Status == AmendmentStatus.Pending && amendment.RequestedBy != me)
                .OrderBy(amendment => amendment.RequestedAt)
                .Take(query.Limit)
                .Select(amendment => new
                {
                    amendment.Id, amendment.ProjectId, amendment.ContractId, amendment.RequestedAt, amendment.RequestedBy, amendment.ValueChange, amendment.Reason,
                    amendment.Contract.Subcontractor.NameAr, amendment.Contract.Subcontractor.NameEn,
                })
                .ToListAsync(cancellationToken)
            : [];

        var measurements = await db.ProgressMeasurements.AsNoTracking()
            .Where(work => ids.Contains(work.ContractItem.Contract.ProjectId) && work.Status == WorkStatus.Recorded && work.CreatedBy != me)
            .OrderBy(work => work.CreatedAt)
            .Take(query.Limit)
            .Select(work => new
            {
                work.Id, work.ContractItem.Contract.ProjectId, work.ContractItem.ContractId, work.MeasuredOn, work.CreatedAt, work.CreatedBy, work.Amount,
                Line = work.ContractItem.Name, work.ContractItem.Contract.Subcontractor.NameAr, work.ContractItem.Contract.Subcontractor.NameEn,
            })
            .ToListAsync(cancellationToken);

        var manpower = await db.ManpowerSheets.AsNoTracking()
            .Where(sheet => ids.Contains(sheet.Contract.ProjectId) && sheet.Status == WorkStatus.Recorded && sheet.CreatedBy != me)
            .OrderBy(sheet => sheet.CreatedAt)
            .Take(query.Limit)
            .Select(sheet => new
            {
                sheet.Id, sheet.Contract.ProjectId, sheet.ContractId, sheet.ToDate, sheet.CreatedAt, sheet.CreatedBy, sheet.Amount, sheet.Workers,
                sheet.Contract.Subcontractor.NameAr, sheet.Contract.Subcontractor.NameEn,
            })
            .ToListAsync(cancellationToken);

        // Value changes asked by someone else (a decision is never made by whoever asked).
        var variations = await db.ContractVariations.AsNoTracking()
            .Where(variation => ids.Contains(variation.ProjectId) && variation.Status == VariationStatus.Pending && variation.RequestedBy != me)
            .OrderBy(variation => variation.RequestedAt)
            .Take(query.Limit)
            .Select(variation => new
            {
                variation.Id, variation.ProjectId, variation.ContractId, variation.RequestedAt, variation.RequestedBy, variation.Amount, variation.Reason,
                variation.Contract.Subcontractor.NameAr, variation.Contract.Subcontractor.NameEn,
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. cashItems,
            .. contracts.Select(contract => new WorkInboxItem(
                WorkInboxReasons.Review, WorkInboxRecordTypes.SubContract, contract.ProjectId, contract.Id, contract.Id,
                DateOnly.FromDateTime(contract.SubmittedAt ?? default), contract.SubmittedAt ?? default, Name(contract.NameAr, contract.NameEn),
                seesMoney ? contract.Value : null, contract.SubmittedBy, null)),
            .. amendments.Select(amendment => new WorkInboxItem(
                WorkInboxReasons.Review, WorkInboxRecordTypes.ContractAmendment, amendment.ProjectId, amendment.Id, amendment.ContractId,
                DateOnly.FromDateTime(amendment.RequestedAt), amendment.RequestedAt, $"{Name(amendment.NameAr, amendment.NameEn)} · {amendment.Reason}",
                seesMoney ? amendment.ValueChange : null, amendment.RequestedBy, null)),
            .. variations.Select(variation => new WorkInboxItem(
                WorkInboxReasons.Review, WorkInboxRecordTypes.ContractVariation, variation.ProjectId, variation.Id, variation.ContractId,
                DateOnly.FromDateTime(variation.RequestedAt), variation.RequestedAt, $"{Name(variation.NameAr, variation.NameEn)} · {variation.Reason}",
                seesMoney ? variation.Amount : null, variation.RequestedBy, null)),
            .. measurements.Select(work => new WorkInboxItem(
                WorkInboxReasons.Review, WorkInboxRecordTypes.Measurement, work.ProjectId, work.Id, work.ContractId, work.MeasuredOn, work.CreatedAt,
                $"{Name(work.NameAr, work.NameEn)} · {work.Line}", seesMoney ? work.Amount : null, work.CreatedBy, null)),
            .. manpower.Select(sheet => new WorkInboxItem(
                WorkInboxReasons.Review, WorkInboxRecordTypes.Manpower, sheet.ProjectId, sheet.Id, sheet.ContractId, sheet.ToDate, sheet.CreatedAt,
                $"{Name(sheet.NameAr, sheet.NameEn)} · {sheet.Workers}", seesMoney ? sheet.Amount : null, sheet.CreatedBy, null)),
        ];
    }

    private static string Name(string ar, string en) => string.IsNullOrWhiteSpace(en) ? ar : $"{ar} / {en}";
}
