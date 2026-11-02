using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Procurement.Common;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Procurement.Data;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Procurement.Features.SupplyRequests;

internal sealed record SupplyItemRef(int Id, string NameAr, string NameEn);

/// <param name="Stage">
/// One label for where the request stands: PendingReview, Rejected, Cancelled, Ordered, PartiallyDelivered,
/// FullyDelivered, Invoiced, PartiallyPaid or FullyPaid (<see cref="SupplyStages"/>).
/// </param>
/// <param name="Total">Σ quantity × proposed unit price (the server's arithmetic); <c>null</c> without See money on someone else's request.</param>
internal sealed record SupplyRequestView(
    int Id,
    string Number,
    string Status,
    string Stage,
    int ProjectId,
    string ProjectCode,
    string ProjectNameAr,
    string ProjectNameEn,
    OrderingSupplier Supplier,
    DateOnly? NeededBy,
    string? Notes,
    DateTime CreatedAt,
    ProcurementPersonRef? CreatedBy,
    DateTime? ApprovedAt,
    decimal? Total,
    IReadOnlyList<SupplyLineView> Lines,
    SupplyOrderView? Order,
    IReadOnlyList<RequisitionEventView> History,
    SupplyRequestActions Can,
    string RowVersion);

/// <param name="Remaining">Ordered − accepted − waiting for inspection: what the supplier still has to deliver (a rejected quantity is due again).</param>
internal sealed record SupplyLineView(
    int Id,
    int? OrderLineId,
    int? PriceItemId,
    SupplyItemRef? MainItem,
    SupplyItemRef? ProjectItem,
    string Description,
    string Unit,
    decimal Quantity,
    decimal? ProposedUnitPrice,
    decimal? Amount,
    decimal? ReferencePrice,
    decimal? ReferenceMinPrice,
    decimal? ReferenceMaxPrice,
    string? PriceCheck,
    decimal? PriceVariancePercent,
    int? PriceExceptionId,
    string? PriceExceptionStatus,
    decimal Ordered,
    decimal Delivered,
    decimal Accepted,
    decimal PendingInspection,
    decimal Rejected,
    decimal Remaining,
    decimal Invoiced,
    decimal? AcceptedValue,
    decimal? RemainingValue);

/// <param name="InvoicedAmount">Posted invoices (the supplier's recognized obligation on this order).</param>
/// <param name="Paid">Posted payments on those invoices.</param>
internal sealed record SupplyOrderView(
    int Id,
    string Number,
    string Status,
    DateOnly? ExpectedDelivery,
    decimal? OrderedValue,
    decimal? AcceptedValue,
    decimal? InvoicedAmount,
    decimal? Paid,
    decimal? Outstanding,
    SupplyFundingView? Funding,
    IReadOnlyList<SupplyFundingView> FundingHistory,
    IReadOnlyList<SupplyReceiptView> Receipts,
    IReadOnlyList<SupplyInvoiceView> Invoices,
    IReadOnlyList<int> SupplyRecordIds,
    string RowVersion,
    IReadOnlyList<SupplyRecordView>? SupplyRecords = null);

/// <summary>A supply record an invoice of the order became (the obligation), with what is paid on it.</summary>
internal sealed record SupplyRecordView(int RecordId, decimal Amount, decimal Paid);

internal sealed record SupplyFundingView(string Kind, ProcurementPersonRef? Holder, int? CustodyAccountId, string? Reason, DateTime At, ProcurementPersonRef? SetBy);

internal sealed record SupplyReceiptView(
    int Id, string Number, DateOnly ReceivedOn, string Status, string? DeliveryNoteNo, decimal Delivered, decimal? Accepted,
    ProcurementPersonRef? RecordedBy, ProcurementPersonRef? InspectedBy, DateTime? InspectedAt, string? InspectionNote, string RowVersion);

internal sealed record SupplyInvoiceView(int Id, string Number, string InvoiceNo, DateOnly InvoiceDate, string Status, decimal? Total, decimal? Paid);

/// <summary>What the caller may do now (the server checks again on every call).</summary>
internal sealed record SupplyRequestActions(bool Review, bool RecordDelivery, bool Inspect, bool ChangeFunding, bool RequestPayment);

/// <summary>Where a supply request stands, from its figures, with no database access.</summary>
internal static class SupplyStages
{
    public const string PendingReview = "PendingReview";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public const string Ordered = "Ordered";
    public const string PartiallyDelivered = "PartiallyDelivered";
    public const string FullyDelivered = "FullyDelivered";
    public const string Invoiced = "Invoiced";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string FullyPaid = "FullyPaid";

    /// <summary>
    /// Payment first (fully paid only when everything ordered was invoiced and the invoices are paid), then invoicing,
    /// then delivery. A delivery waiting for inspection already makes the order partially delivered, never fully.
    /// </summary>
    public static string Stage(string requisitionStatus, string? orderStatus, decimal ordered, decimal counted, decimal accepted, decimal invoicedQuantity, decimal invoicedAmount, decimal paid)
    {
        switch (requisitionStatus)
        {
            case nameof(RequisitionStatus.Rejected):
                return Rejected;
            case nameof(RequisitionStatus.Cancelled):
                return Cancelled;
            case nameof(RequisitionStatus.Submitted):
            case nameof(RequisitionStatus.ManagerApproved):
                return PendingReview;
        }

        if (orderStatus is null or nameof(PurchaseOrderStatus.Cancelled))
        {
            return orderStatus is null ? Ordered : Cancelled;
        }

        if (paid > 0)
        {
            return invoicedQuantity >= ordered && paid >= invoicedAmount ? FullyPaid : PartiallyPaid;
        }

        if (ordered > 0 && invoicedQuantity >= ordered)
        {
            return Invoiced;
        }

        if (ordered > 0 && accepted >= ordered)
        {
            return FullyDelivered;
        }

        return counted > 0 || accepted > 0 ? PartiallyDelivered : Ordered;
    }
}

/// <summary>Builds supply request views in batches (a page of the list or one request): every figure is summed in SQL or by the pure rules.</summary>
internal sealed class SupplyRequestViews(
    ProcurementDbContext db, IUserDirectory users, ISupplierDirectory suppliers, IProjectDirectory projects, IInvoicePosting posting, IPriceControl priceControl)
{
    public async Task<SupplyRequestView?> DetailAsync(int id, ProcurementCaller caller, CancellationToken cancellationToken) =>
        (await ManyAsync([id], caller, withHistory: true, cancellationToken)).SingleOrDefault();

    public async Task<IReadOnlyList<SupplyRequestView>> ManyAsync(IReadOnlyList<int> ids, ProcurementCaller caller, bool withHistory, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var requisitions = await db.Requisitions.AsNoTracking()
            .Include(candidate => candidate.Lines)
            .Include(candidate => candidate.Events)
            .AsSplitQuery()
            .Where(candidate => ids.Contains(candidate.Id))
            .ToListAsync(cancellationToken);
        var orders = await db.PurchaseOrders.AsNoTracking()
            .Include(order => order.Lines)
            .Include(order => order.FundingChanges)
            .AsSplitQuery()
            .Where(order => ids.Contains(order.RequisitionId))
            .ToListAsync(cancellationToken);
        var orderIds = orders.Select(order => order.Id).ToList();
        var orderLineIds = orders.SelectMany(order => order.Lines).Select(line => line.Id).ToList();
        var totals = await ChainQuantities.ReceiptTotalsAsync(db, orderLineIds, cancellationToken);
        var invoicedQuantities = await ChainQuantities.InvoicedAsync(db, orderLineIds, cancellationToken);
        var receipts = await db.GoodsReceipts.AsNoTracking().Include(receipt => receipt.Lines)
            .Where(receipt => orderIds.Contains(receipt.OrderId)).OrderBy(receipt => receipt.Id).ToListAsync(cancellationToken);
        var invoices = await db.SupplierInvoices.AsNoTracking().Include(invoice => invoice.Lines)
            .Where(invoice => orderIds.Contains(invoice.OrderId)).OrderBy(invoice => invoice.Id).ToListAsync(cancellationToken);
        var posted = await posting.StatesAsync(invoices.Where(invoice => invoice.Status == SupplierInvoiceStatus.Posted).SelectMany(invoice => invoice.Lines).Select(line => line.Id).ToList(), cancellationToken);
        var cased = requisitions.SelectMany(requisition => requisition.Lines).Where(line => line.PriceExceptionId != null).Select(line => line.Id).ToList();
        var cases = cased.Count == 0 ? new Dictionary<int, PriceExceptionState>() : await priceControl.StatesAsync(PriceExceptionSources.SupplyRequestLine, cased, cancellationToken);

        var projectNames = await projects.FindAsync(requisitions.Select(requisition => requisition.ProjectId).Distinct().ToList(), cancellationToken);
        var itemIds = requisitions.SelectMany(requisition => requisition.Lines).Where(line => line.ProjectItemId != null).Select(line => line.ProjectItemId!.Value).Distinct().ToList();
        var items = await projects.ItemsAsync(itemIds, cancellationToken);
        var parents = await projects.ItemsAsync(items.Values.Where(item => item.ParentItemId != null).Select(item => item.ParentItemId!.Value).Distinct().ToList(), cancellationToken);
        var supplierNames = await suppliers.FindAsync(requisitions.Where(requisition => requisition.SupplierId != null).Select(requisition => requisition.SupplierId!.Value).Distinct().ToList(), cancellationToken);
        var people = await users.FindAsync(
            requisitions.Select(requisition => requisition.CreatedBy)
                .Concat(requisitions.SelectMany(requisition => requisition.Events).Where(entry => entry.ActorUserId != null).Select(entry => entry.ActorUserId!.Value))
                .Concat(orders.SelectMany(order => order.FundingChanges).SelectMany(change => new[] { change.ChangedBy, change.HolderUserId ?? 0 }))
                .Concat(receipts.SelectMany(receipt => new[] { receipt.CreatedBy, receipt.InspectedBy ?? 0 }))
                .Where(user => user > 0).Distinct().ToList(),
            cancellationToken);

        var views = new List<SupplyRequestView>();
        foreach (var requisition in requisitions.OrderByDescending(candidate => candidate.Id))
        {
            var order = orders.Where(candidate => candidate.RequisitionId == requisition.Id).OrderByDescending(candidate => candidate.Status != PurchaseOrderStatus.Cancelled).ThenByDescending(candidate => candidate.Id).FirstOrDefault();
            var money = caller.SeesMoney || requisition.CreatedBy == caller.UserId;
            var orderReceipts = order is null ? [] : receipts.Where(receipt => receipt.OrderId == order.Id).ToList();
            var orderInvoices = order is null ? [] : invoices.Where(invoice => invoice.OrderId == order.Id).ToList();
            var postedLines = orderInvoices.SelectMany(invoice => invoice.Lines).Where(line => posted.ContainsKey(line.Id)).Select(line => posted[line.Id]).ToList();

            var lines = requisition.Lines.OrderBy(line => line.Id).Select(line =>
            {
                var orderLine = order?.Lines.SingleOrDefault(candidate => candidate.RequisitionLineId == line.Id);
                var total = orderLine is null ? ReceiptTotals.None : totals.GetValueOrDefault(orderLine.Id) ?? ReceiptTotals.None;
                var ordered = orderLine?.Quantity ?? 0;
                var price = orderLine?.UnitPrice ?? line.ProposedUnitPrice;
                var remaining = orderLine is null ? 0 : ProcurementRules.StillDue(ordered, total.Counted);
                var item = line.ProjectItemId is { } itemId ? items.GetValueOrDefault(itemId) : null;
                var parent = item?.ParentItemId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
                return new SupplyLineView(
                    line.Id, orderLine?.Id, line.PriceItemId,
                    parent is null ? null : new SupplyItemRef(parent.Id, parent.NameAr, parent.NameEn),
                    item is null ? null : new SupplyItemRef(item.Id, item.NameAr, item.NameEn),
                    line.Description, line.Unit, line.Quantity,
                    money ? line.ProposedUnitPrice : null,
                    money && line.ProposedUnitPrice is { } proposed ? ProcurementRules.Amount(line.Quantity, proposed) : null,
                    money ? line.ReferencePrice : null, money ? line.ReferenceMinPrice : null, money ? line.ReferenceMaxPrice : null,
                    line.PriceCheck, money ? line.PriceVariancePercent : null, line.PriceExceptionId, cases.GetValueOrDefault(line.Id)?.Status,
                    ordered, total.Delivered, total.Accepted, total.Pending, total.Rejected, remaining,
                    orderLine is null ? 0 : invoicedQuantities.GetValueOrDefault(orderLine.Id),
                    money && price is { } accepted ? ProcurementRules.Amount(total.Accepted, accepted) : null,
                    money && price is { } left ? ProcurementRules.Amount(remaining, left) : null);
            }).ToList();

            var orderedQuantity = lines.Sum(line => line.Ordered);
            var invoicedAmount = postedLines.Sum(state => state.Amount);
            var paid = postedLines.Sum(state => state.Paid);
            var stage = SupplyStages.Stage(
                requisition.Status.ToString(), order?.Status.ToString(), orderedQuantity, lines.Sum(line => line.Accepted + line.PendingInspection),
                lines.Sum(line => line.Accepted), lines.Sum(line => line.Invoiced), invoicedAmount, paid);

            SupplyOrderView? orderView = null;
            if (order is not null)
            {
                var history = order.FundingChanges.OrderBy(change => change.Id).Select(change => new SupplyFundingView(
                    change.Kind.ToString(), ProcurementPersonRef.From(change.HolderUserId, people), change.CustodyAccountId, change.Reason, change.ChangedAt,
                    ProcurementPersonRef.From(change.ChangedBy, people))).ToList();
                orderView = new SupplyOrderView(
                    order.Id, order.Number, order.Status.ToString(), order.ExpectedDelivery,
                    money ? order.Lines.Sum(line => ProcurementRules.Amount(line.Quantity, line.UnitPrice)) : null,
                    money ? lines.Sum(line => line.AcceptedValue ?? 0) : null,
                    money ? invoicedAmount : null, money ? paid : null, money ? invoicedAmount - paid : null,
                    history.LastOrDefault(), history,
                    orderReceipts.Select(receipt => new SupplyReceiptView(
                        receipt.Id, receipt.Number, receipt.ReceivedOn, receipt.Status.ToString(), receipt.DeliveryNoteNo, receipt.Lines.Sum(line => line.Quantity),
                        receipt.Status == ReceiptStatus.PendingInspection ? null : receipt.Lines.Sum(line => line.AcceptedQuantity ?? 0),
                        ProcurementPersonRef.From(receipt.CreatedBy, people), ProcurementPersonRef.From(receipt.InspectedBy, people), receipt.InspectedAt,
                        receipt.InspectionNote, RowVersions.Format(receipt.RowVersion))).ToList(),
                    orderInvoices.Select(invoice => new SupplyInvoiceView(
                        invoice.Id, invoice.Number, invoice.InvoiceNo, invoice.InvoiceDate, invoice.Status.ToString(), money ? invoice.Total : null,
                        money ? invoice.Lines.Where(line => posted.ContainsKey(line.Id)).Sum(line => posted[line.Id].Paid) : null)).ToList(),
                    postedLines.Select(state => state.RecordId).ToList(),
                    RowVersions.Format(order.RowVersion),
                    money ? postedLines.Select(state => new SupplyRecordView(state.RecordId, state.Amount, state.Paid)).ToList() : null);
            }

            var project = projectNames.GetValueOrDefault(requisition.ProjectId);
            var reviewer = caller.IsExecutive || caller.IsAccountant;
            var open = order is not null && order.IsOpen;
            views.Add(new SupplyRequestView(
                requisition.Id, requisition.Number, requisition.Status.ToString(), stage, requisition.ProjectId,
                project?.Code ?? $"#{requisition.ProjectId}", project?.NameAr ?? "", project?.NameEn ?? "",
                ProcurementViews.Supplier(requisition.SupplierId ?? 0, supplierNames), requisition.NeededBy, requisition.Notes,
                requisition.CreatedAt, ProcurementPersonRef.From(requisition.CreatedBy, people), requisition.ApprovedAt,
                money ? lines.Sum(line => line.Amount ?? 0) : null,
                lines,
                orderView,
                withHistory
                    ? requisition.Events.OrderBy(entry => entry.Id).Select(entry => new RequisitionEventView(
                        entry.Action, entry.Status.ToString(), ProcurementPersonRef.From(entry.ActorUserId, people), entry.ActorLabel, entry.PolicyName, entry.At, entry.Note)).ToList()
                    : [],
                new SupplyRequestActions(
                    Review: reviewer && requisition.Status == RequisitionStatus.Submitted && requisition.CreatedBy != caller.UserId,
                    RecordDelivery: open && caller.Can(ProcurementPermissions.Site, BuildingBlocks.Authorization.PermissionAction.Create),
                    Inspect: orderReceipts.Any(receipt => receipt.Status == ReceiptStatus.PendingInspection && receipt.CreatedBy != caller.UserId)
                             && caller.Can(ProcurementPermissions.Module, BuildingBlocks.Authorization.PermissionAction.Approve),
                    ChangeFunding: caller.IsExecutive && order is not null && order.Status != PurchaseOrderStatus.Cancelled && paid == 0,
                    RequestPayment: postedLines.Any(state => state.Amount > state.Paid)
                                    && (order?.FundingHolderUserId is null || order.FundingHolderUserId == caller.UserId || caller.IsExecutive)),
                RowVersions.Format(requisition.RowVersion)));
        }

        return views;
    }
}
