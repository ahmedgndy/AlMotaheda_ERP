using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Finance.Data;
using AlMotaheda.Modules.Finance.Features.Custody;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Finance.Integration;

/// <summary>
/// Payment requests and custody transfers as notifications name them (issue 4): the number, both ends of a transfer
/// and the amount waiting for its approvers or its payer. Never a treasury or custody balance (issue 2).
/// </summary>
internal sealed class FinanceNoticeDetails(FinanceDbContext db, IProjectDirectory projects, ISupplierDirectory suppliers) : INoticeDetails
{
    public bool Describes(string entityType) => entityType is nameof(PaymentRequest) or nameof(CustodyTransfer) or nameof(CustodyTransferAlert);

    public async Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var ids = keys.Select(key => int.TryParse(key, out var id) ? id : 0).Where(id => id > 0).ToList();
        if (entityType == nameof(PaymentRequest))
        {
            var requests = await db.PaymentRequests.AsNoTracking().Where(request => ids.Contains(request.Id))
                .Select(request => new { request.Id, request.Number, request.Amount, request.ProjectId, request.DecisionNote, request.PayeeType, request.PayeeId })
                .ToListAsync(cancellationToken);
            var names = await projects.FindAsync(requests.Select(request => request.ProjectId).OfType<int>().Distinct().ToList(), cancellationToken);
            // A supplier payment names its supplier: "طلب الصرف PR-… للمورد …".
            var supplierNames = await suppliers.FindAsync(
                requests.Where(request => request.PayeeType == PayeeTypes.Supplier).Select(request => request.PayeeId).Distinct().ToList(), cancellationToken);
            return requests.ToDictionary(request => request.Id.ToString(), request =>
            {
                var project = request.ProjectId is { } projectId ? names.GetValueOrDefault(projectId) : null;
                var supplier = request.PayeeType == PayeeTypes.Supplier ? supplierNames.GetValueOrDefault(request.PayeeId) : null;
                return new NoticeDetail(
                    supplier is null ? $"طلب الصرف {request.Number}" : $"طلب الصرف {request.Number} للمورد {supplier.NameAr}",
                    supplier is null ? $"payment request {request.Number}" : $"payment request {request.Number} to supplier {supplier.NameEn}",
                    project is null ? null : $"{project.Code} – {project.NameAr}", project is null ? null : $"{project.Code} – {project.NameEn}",
                    Amount: request.Amount, Reason: request.DecisionNote);
            });
        }

        // An alert row's key is the alert's: describe the transfer it points to.
        var transferIdByKey = entityType == nameof(CustodyTransferAlert)
            ? await db.CustodyTransferAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id)).ToDictionaryAsync(alert => alert.Id, alert => alert.TransferId, cancellationToken)
            : ids.ToDictionary(id => id, id => id);
        var transferIds = transferIdByKey.Values.Distinct().ToList();
        var transfers = await db.CustodyTransfers.AsNoTracking().Where(transfer => transferIds.Contains(transfer.Id)).ToDictionaryAsync(transfer => transfer.Id, cancellationToken);
        var accountIds = transfers.Values.SelectMany(transfer => new[] { transfer.SourceAccountId, transfer.DestinationAccountId }).OfType<int>().Distinct().ToList();
        var accounts = await db.CustodyAccounts.AsNoTracking().Where(account => accountIds.Contains(account.Id)).ToDictionaryAsync(account => account.Id, cancellationToken);

        var details = new Dictionary<string, NoticeDetail>();
        foreach (var (key, transferId) in transferIdByKey)
        {
            if (!transfers.TryGetValue(transferId, out var transfer))
            {
                continue;
            }

            var (fromAr, fromEn) = End(transfer.SourceKind, transfer.SourceTreasuryAccount, transfer.SourceAccountId, accounts);
            var (toAr, toEn) = End(transfer.DestinationKind, transfer.DestinationTreasuryAccount, transfer.DestinationAccountId, accounts);
            details[key.ToString()] = new NoticeDetail(
                $"تحويل العهدة {transfer.Number} من {fromAr} إلى {toAr}", $"custody transfer {transfer.Number} from {fromEn} to {toEn}",
                Amount: transfer.Amount, Reason: transfer.DecisionNote);
        }

        return details;
    }

    private static (string Ar, string En) End(TransferEndpointKind kind, LedgerAccount? treasury, int? accountId, IReadOnlyDictionary<int, CustodyAccount> accounts) =>
        kind == TransferEndpointKind.Treasury
            ? (treasury == LedgerAccount.Bank ? "الخزينة (البنك)" : "الخزينة (النقدية)", $"the treasury ({treasury})")
            : accountId is { } id && accounts.TryGetValue(id, out var account) ? (account.NameAr, account.NameEn) : ("عهدة", "a custody");
}
