using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Procurement.Data;
using AlMotaheda.Modules.Procurement.Features;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Procurement.Integration;

/// <summary>Procurement's answer to <see cref="ISupplierOrders"/>: order lines with their received and invoiced quantities.</summary>
internal sealed class SupplierOrders(ProcurementDbContext db) : ISupplierOrders
{
    public async Task<IReadOnlyList<SupplierInvoiceReference>> ActiveInvoicesAsync(int? supplierId, CancellationToken cancellationToken)
    {
        var invoices = db.SupplierInvoices.AsNoTracking().Where(invoice => invoice.Status != SupplierInvoiceStatus.Returned);
        if (supplierId is { } supplier)
        {
            invoices = invoices.Where(invoice => invoice.SupplierId == supplier);
        }

        var rows = await invoices
            .Select(invoice => new { invoice.Id, invoice.Number, invoice.InvoiceNo, invoice.ProjectId, invoice.SupplierId, invoice.Status, invoice.Total })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new SupplierInvoiceReference(row.Id, row.Number, row.InvoiceNo, row.ProjectId, row.SupplierId, row.Status.ToString(), row.Total)).ToList();
    }

    public async Task<IReadOnlyList<SupplierOrderLine>> LinesAsync(int? projectId, int? supplierId, CancellationToken cancellationToken)
    {
        if (projectId is null && supplierId is null)
        {
            return [];
        }

        var orders = db.PurchaseOrders.AsNoTracking().AsQueryable();
        if (projectId is { } project)
        {
            orders = orders.Where(order => order.ProjectId == project);
        }

        if (supplierId is { } supplier)
        {
            orders = orders.Where(order => order.SupplierId == supplier);
        }

        var lines = await db.PurchaseOrderLines.AsNoTracking()
            .Join(orders, line => line.OrderId, order => order.Id, (line, order) => new
            {
                line.Id,
                line.OrderId,
                order.Number,
                order.ProjectId,
                order.SupplierId,
                order.Status,
                order.ExpectedDelivery,
                order.CreatedAt,
                order.RequisitionId,
                order.FundingKind,
                order.FundingHolderUserId,
                line.PriceItemId,
                line.ProjectItemId,
                line.Description,
                line.Unit,
                line.Quantity,
                line.UnitPrice,
            })
            .OrderBy(line => line.OrderId)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);
        if (lines.Count == 0)
        {
            return [];
        }

        var ids = lines.Select(line => line.Id).ToList();
        var totals = await ChainQuantities.ReceiptTotalsAsync(db, ids, cancellationToken);
        var invoiced = await ChainQuantities.InvoicedAsync(db, ids, cancellationToken);

        return lines.Select(line =>
            {
                var invoicedQuantity = invoiced.GetValueOrDefault(line.Id);
                var received = totals.GetValueOrDefault(line.Id) ?? ReceiptTotals.None;
                var committed = line.Status == PurchaseOrderStatus.Cancelled ? 0 : ProcurementRules.Committed(line.Quantity, invoicedQuantity, line.UnitPrice);
                return new SupplierOrderLine(
                    line.OrderId, line.Number, line.ProjectId, line.SupplierId, line.Id, line.ProjectItemId, line.Description, line.Unit, line.Quantity,
                    line.UnitPrice, ProcurementRules.Amount(line.Quantity, line.UnitPrice), received.Counted, invoicedQuantity,
                    committed, line.Status.ToString(), line.ExpectedDelivery, DateOnly.FromDateTime(line.CreatedAt),
                    received.Delivered, received.Accepted, received.Pending, line.RequisitionId, line.FundingKind?.ToString(), line.FundingHolderUserId, line.PriceItemId);
            })
            .ToList();
    }

    public async Task<IReadOnlyList<SupplyRequestSummary>> SupplyRequestsAsync(int? projectId, int? supplierId, CancellationToken cancellationToken)
    {
        if (projectId is null && supplierId is null)
        {
            return [];
        }

        var query = db.Requisitions.AsNoTracking().Where(requisition => requisition.Kind == RequisitionKind.Supply);
        if (projectId is { } project)
        {
            query = query.Where(requisition => requisition.ProjectId == project);
        }

        if (supplierId is { } supplier)
        {
            query = query.Where(requisition => requisition.SupplierId == supplier);
        }

        var requisitions = await query.Include(requisition => requisition.Lines).OrderByDescending(requisition => requisition.Id).ToListAsync(cancellationToken);
        var ids = requisitions.Select(requisition => requisition.Id).ToList();
        var orders = await db.PurchaseOrders.AsNoTracking().Where(order => ids.Contains(order.RequisitionId) && order.Status != PurchaseOrderStatus.Cancelled)
            .Select(order => new { order.RequisitionId, order.Id }).ToListAsync(cancellationToken);

        return requisitions.Select(requisition => new SupplyRequestSummary(
                requisition.Id, requisition.Number, requisition.ProjectId, requisition.SupplierId!.Value, requisition.Status.ToString(),
                requisition.Lines.Sum(line => line.ProposedUnitPrice is { } price ? ProcurementRules.Amount(line.Quantity, price) : 0),
                requisition.CreatedBy, requisition.CreatedAt, orders.FirstOrDefault(order => order.RequisitionId == requisition.Id)?.Id,
                requisition.Lines.OrderBy(line => line.Id).Select(line => new SupplyRequestLineSummary(
                    line.Id, line.PriceItemId, line.ProjectItemId, line.Description, line.Unit, line.Quantity, line.ProposedUnitPrice, line.PriceCheck)).ToList()))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<int, int>> OrderLinesOfInvoiceLinesAsync(IReadOnlyCollection<int> invoiceLineIds, CancellationToken cancellationToken) =>
        invoiceLineIds.Count == 0
            ? new Dictionary<int, int>()
            : await db.SupplierInvoiceLines.AsNoTracking().Where(line => invoiceLineIds.Contains(line.Id))
                .ToDictionaryAsync(line => line.Id, line => line.OrderLineId, cancellationToken);

    public async Task<IReadOnlyDictionary<int, OrderFunding>> FundingForInvoiceLinesAsync(IReadOnlyCollection<int> invoiceLineIds, CancellationToken cancellationToken)
    {
        if (invoiceLineIds.Count == 0)
        {
            return new Dictionary<int, OrderFunding>();
        }

        var rows = await db.SupplierInvoiceLines.AsNoTracking()
            .Where(line => invoiceLineIds.Contains(line.Id))
            .Join(db.SupplierInvoices, line => line.InvoiceId, invoice => invoice.Id, (line, invoice) => new { line.Id, invoice.OrderId })
            .Join(db.PurchaseOrders.Where(order => order.FundingKind != null), line => line.OrderId, order => order.Id, (line, order) => new
            {
                line.Id,
                order.Number,
                order.ProjectId,
                OrderId = order.Id,
                order.FundingKind,
                order.FundingHolderUserId,
                order.FundingCustodyAccountId,
            })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(
            row => row.Id,
            row => new OrderFunding(row.OrderId, row.Number, row.ProjectId, row.FundingKind!.Value.ToString(), row.FundingHolderUserId, row.FundingCustodyAccountId));
    }
}
