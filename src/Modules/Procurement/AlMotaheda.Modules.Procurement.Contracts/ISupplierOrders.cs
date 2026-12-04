namespace AlMotaheda.Modules.Procurement.Contracts;

/// <summary>
/// The purchase order lines of a project or a supplier, with how far each has gone: ordered, received, invoiced.
/// Asked by Projects for the supplier screens; implemented by Procurement. Ordered is a commitment, received is a
/// physical quantity, invoiced is a liability: the three are returned apart and never added together.
/// </summary>
public interface ISupplierOrders
{
    /// <summary>The order lines of <paramref name="projectId"/> and/or <paramref name="supplierId"/> (at least one is given).</summary>
    Task<IReadOnlyList<SupplierOrderLine>> LinesAsync(int? projectId, int? supplierId, CancellationToken cancellationToken);

    /// <summary>
    /// The supply requests (requisitions of kind Supply) of <paramref name="projectId"/> and/or <paramref name="supplierId"/>
    /// (at least one is given), newest first, with their lines' quantities and proposed prices.
    /// </summary>
    Task<IReadOnlyList<SupplyRequestSummary>> SupplyRequestsAsync(int? projectId, int? supplierId, CancellationToken cancellationToken);

    /// <summary>
    /// For posted invoice lines (the <c>SourceId</c> of a supply record posted from an invoice), the purchase order each
    /// came from and who is meant to pay it. Lines of orders with no funding source (purchase orders) are left out.
    /// </summary>
    Task<IReadOnlyDictionary<int, OrderFunding>> FundingForInvoiceLinesAsync(IReadOnlyCollection<int> invoiceLineIds, CancellationToken cancellationToken);

    /// <summary>The order line each invoice line was invoiced against (invoice line id → order line id); unknown ids are left out.</summary>
    Task<IReadOnlyDictionary<int, int>> OrderLinesOfInvoiceLinesAsync(IReadOnlyCollection<int> invoiceLineIds, CancellationToken cancellationToken);

    /// <summary>
    /// Supplier invoices that still count (every status but Returned), of one supplier or of all when
    /// <paramref name="supplierId"/> is null. Read committed: the caller holds the supplier's invoice lock when it decides.
    /// </summary>
    Task<IReadOnlyList<SupplierInvoiceReference>> ActiveInvoicesAsync(int? supplierId, CancellationToken cancellationToken);
}

/// <param name="Kind">ProjectCustody, FinanceCustody or Treasury.</param>
/// <param name="HolderUserId">The custody's holder (the one person who may pay from it); <c>null</c> for the treasury.</param>
public sealed record OrderFunding(int OrderId, string OrderNumber, int ProjectId, string Kind, int? HolderUserId, int? CustodyAccountId)
{
    public const string ProjectCustody = "ProjectCustody";
    public const string FinanceCustody = "FinanceCustody";
    public const string Treasury = "Treasury";
}

/// <param name="Status">Submitted, Approved, Ordered, Rejected or Cancelled.</param>
/// <param name="Total">Σ quantity × proposed unit price, as the server computed it.</param>
public sealed record SupplyRequestSummary(
    int RequisitionId,
    string Number,
    int ProjectId,
    int SupplierId,
    string Status,
    decimal Total,
    int CreatedBy,
    DateTime CreatedAt,
    int? OrderId,
    IReadOnlyList<SupplyRequestLineSummary> Lines);

public sealed record SupplyRequestLineSummary(int LineId, int? PriceItemId, int? ProjectItemId, string Description, string Unit, decimal Quantity, decimal? ProposedUnitPrice, string? PriceCheck);

/// <param name="Committed">Ordered but not invoiced yet, at the order price: (ordered − invoiced) × unit price, never below zero; 0 for a cancelled order.</param>
/// <param name="Status">The order's status: Issued, PartiallyReceived, Received or Cancelled.</param>
/// <param name="OrderedOn">The day the order was issued.</param>
/// <param name="ReceivedQuantity">Accepted plus waiting for inspection (rejected quantities don't count: they are delivered again).</param>
/// <param name="DeliveredQuantity">Everything that arrived on site, rejected included.</param>
/// <param name="AcceptedQuantity">Accepted at inspection: the only quantity that can be invoiced (owed).</param>
public sealed record SupplierOrderLine(
    int OrderId,
    string OrderNumber,
    int ProjectId,
    int SupplierId,
    int OrderLineId,
    int? ProjectItemId,
    string Description,
    string Unit,
    decimal OrderedQuantity,
    decimal UnitPrice,
    decimal OrderedValue,
    decimal ReceivedQuantity,
    decimal InvoicedQuantity,
    decimal Committed,
    string Status,
    DateOnly? ExpectedDelivery,
    DateOnly OrderedOn,
    decimal DeliveredQuantity = 0,
    decimal AcceptedQuantity = 0,
    decimal PendingInspectionQuantity = 0,
    int? RequisitionId = null,
    string? FundingKind = null,
    int? FundingHolderUserId = null,
    int? PriceItemId = null);

/// <summary>A supplier invoice recorded in Procurement, as other modules compare it (G4 duplicate check).</summary>
public sealed record SupplierInvoiceReference(int InvoiceId, string Number, string InvoiceNo, int ProjectId, int SupplierId, string Status, decimal Total);
