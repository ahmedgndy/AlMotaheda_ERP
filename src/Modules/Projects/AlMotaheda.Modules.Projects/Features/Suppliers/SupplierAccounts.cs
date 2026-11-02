using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>What one supplier supplied for one work item of a project.</summary>
internal sealed record SupplierWorkItemView(
    int? ProjectItemId, string? ProjectItemNameAr, string? ProjectItemNameEn, int? ParentItemId, SupplierFigures Figures);

/// <summary>One material a supplier delivered to a project, in one unit.</summary>
/// <param name="Quantity">Approved quantity.</param>
/// <param name="PendingQuantity">Recorded, waiting for review.</param>
internal sealed record SupplierMaterialView(string? MaterialName, string? Unit, decimal Quantity, decimal PendingQuantity, decimal Recognized);

/// <summary>One supplier on one project: its figures, its agreements, its purchase orders, per work item and per material.</summary>
internal sealed record ProjectSupplierView(
    int SupplierId,
    string? NameAr,
    string? NameEn,
    string? Kind,
    string? Status,
    SupplierFigures Figures,
    IReadOnlyList<SupplyAgreementView> Agreements,
    IReadOnlyList<SupplierOrderLine> Orders,
    IReadOnlyList<SupplierWorkItemView> WorkItems,
    IReadOnlyList<SupplierMaterialView> Materials);

/// <summary>A supplier's figures on one project, for its company account.</summary>
/// <param name="PendingPayments">Held by payment requests not paid yet (waiting for the Executive, or for the bank):
/// shown apart, never taken off <see cref="SupplierFigures.Outstanding"/> until the payment is posted.</param>
/// <param name="Dealing"><see cref="SupplierDealings"/>: each project is classified on its own.</param>
internal sealed record SupplierProjectTotals(
    int ProjectId, string? ProjectCode, string? ProjectNameAr, string? ProjectNameEn, SupplierFigures Figures, decimal PendingPayments = 0, string Dealing = SupplierDealings.Current);

/// <summary>
/// Whether a supplier's dealing with one project is still open. Current while anything is unfinished there: an active
/// supply agreement, ordered goods not invoiced, records waiting for review, money owed or a payment on its way.
/// Settled once all of it is closed or paid; the records stay, and another project keeps its own status.
/// </summary>
internal static class SupplierDealings
{
    public const string Current = "Current";
    public const string Settled = "Settled";

    public static string Of(SupplierFigures figures, decimal pendingPayments, bool activeAgreement) =>
        activeAgreement || figures.Outstanding > 0 || figures.Committed > 0 || figures.PendingCount > 0 || pendingPayments > 0 ? Current : Settled;
}

/// <summary>
/// One price the supplier offers for a price-list item, from the central price control (supplier-specific ranges):
/// in the item's unit, with its validity and review status. Every range is kept, so the history shows; what a supply
/// actually cost is the price on its own record, never this.
/// </summary>
internal sealed record SupplierPriceView(
    int RangeId,
    int PriceItemId,
    string ItemNameAr,
    string ItemNameEn,
    string Unit,
    decimal MinPrice,
    decimal MaxPrice,
    decimal? ReferencePrice,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status);

/// <summary>A project work item the supplier deals on, with its main (parent) item when it is a sub-item.</summary>
internal sealed record SupplierItemRef(int Id, int ProjectId, string NameAr, string NameEn, int? ParentItemId, string? ParentNameAr, string? ParentNameEn);

/// <summary>One line of a supplier's ledger across projects.</summary>
/// <param name="Debit">What the company became owed (an approved record, a voided payment taken back).</param>
/// <param name="Credit">What it paid (a payment, or the cash paid on site for a custody purchase).</param>
/// <param name="Balance">Running: approved credit − payments: what is owed now.</param>
/// <param name="Commitment">An order line's value: ordered, not owed yet. Never in the balance.</param>
internal sealed record SupplierLedgerEntry(
    DateOnly Date,
    string Type,
    int ProjectId,
    string? ProjectCode,
    string? ProjectNameAr,
    string? ProjectNameEn,
    int? ProjectItemId,
    string? ProjectItemNameAr,
    string? ProjectItemNameEn,
    string? Description,
    decimal? Quantity,
    string? Unit,
    decimal? Commitment,
    decimal Debit,
    decimal Credit,
    decimal Balance,
    string SourceType,
    int SourceId,
    int? RecordedBy);

/// <summary>
/// One order line of the supplier: what was ordered (a commitment), delivered and accepted on site, what is still to
/// come, what its invoices made owed and what was paid. Ordered, accepted, invoiced and paid are separate figures and are
/// never added together; <see cref="Dealing"/> is Current until the line is fully accepted, invoiced and paid.
/// </summary>
/// <param name="InvoiceStatus">NotInvoiced, PartiallyInvoiced or Invoiced (by quantity).</param>
/// <param name="PaymentStatus">NotDue (nothing invoiced), Unpaid, PartiallyPaid or Paid (of what is invoiced).</param>
internal sealed record SupplierSupplyOrderView(
    int OrderId,
    string OrderNumber,
    int OrderLineId,
    int? RequisitionId,
    int ProjectId,
    string? ProjectCode,
    int? ProjectItemId,
    string? ProjectItemNameAr,
    string? ProjectItemNameEn,
    string? MainItemNameAr,
    string? MainItemNameEn,
    string Material,
    string Unit,
    decimal Ordered,
    decimal Delivered,
    decimal Accepted,
    decimal PendingInspection,
    decimal Remaining,
    decimal UnitPrice,
    decimal OrderValue,
    decimal AcceptedValue,
    decimal RemainingValue,
    decimal InvoicedQuantity,
    decimal InvoicedAmount,
    decimal Paid,
    decimal PendingPayment,
    string InvoiceStatus,
    string PaymentStatus,
    string Status,
    string? FundingKind,
    string Dealing)
{
    public static SupplierSupplyOrderView Of(
        SupplierOrderLine line, string? projectCode, string? itemAr, string? itemEn, string? mainAr, string? mainEn, decimal invoicedAmount, decimal paid, decimal pending)
    {
        var cancelled = line.Status == "Cancelled";
        var remaining = cancelled ? 0 : Math.Max(0, line.OrderedQuantity - line.ReceivedQuantity);
        var invoiceStatus = line.InvoicedQuantity <= 0 ? "NotInvoiced" : line.InvoicedQuantity >= line.OrderedQuantity ? "Invoiced" : "PartiallyInvoiced";
        var paymentStatus = invoicedAmount <= 0 ? "NotDue" : paid <= 0 ? "Unpaid" : paid >= invoicedAmount ? "Paid" : "PartiallyPaid";
        var settled = cancelled
            ? invoicedAmount - paid <= 0
            : line.AcceptedQuantity >= line.OrderedQuantity && invoiceStatus == "Invoiced" && paymentStatus == "Paid";
        return new SupplierSupplyOrderView(
            line.OrderId, line.OrderNumber, line.OrderLineId, line.RequisitionId, line.ProjectId, projectCode, line.ProjectItemId, itemAr, itemEn, mainAr, mainEn,
            line.Description, line.Unit, line.OrderedQuantity, line.DeliveredQuantity, line.AcceptedQuantity, line.PendingInspectionQuantity, remaining,
            line.UnitPrice, cancelled ? 0 : line.OrderedValue, Money(line.AcceptedQuantity * line.UnitPrice), Money(remaining * line.UnitPrice),
            line.InvoicedQuantity, invoicedAmount, paid, pending, invoiceStatus, paymentStatus, line.Status, line.FundingKind,
            settled ? SupplierDealings.Settled : SupplierDealings.Current);
    }

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <param name="OrderedValue">Approved supply orders not cancelled: a commitment, never owed by itself.</param>
/// <param name="AcceptedValue">Accepted on site at the order price: delivered and accepted, owed once invoiced.</param>
/// <param name="UndeliveredValue">What the open orders still have to deliver, at the order price.</param>
/// <param name="InvoicedAmount">Posted invoices of these orders (part of the recognized obligations).</param>
/// <param name="PendingSupplyRequests">Supply requests waiting for review: neither ordered nor owed.</param>
internal sealed record SupplierSupplyTotals(
    decimal OrderedValue,
    decimal AcceptedValue,
    decimal UndeliveredValue,
    decimal InvoicedAmount,
    decimal Paid,
    int PendingSupplyRequests,
    decimal PendingSupplyRequestsValue,
    int CurrentOrders,
    int SettledOrders)
{
    public static SupplierSupplyTotals Of(IReadOnlyCollection<SupplierSupplyOrderView> lines, IReadOnlyCollection<SupplyRequestSummary> requests)
    {
        var pending = requests.Where(request => request.Status == "Submitted").ToList();
        var byOrder = lines.GroupBy(line => line.OrderId).ToList();
        return new SupplierSupplyTotals(
            lines.Sum(line => line.OrderValue),
            lines.Sum(line => line.AcceptedValue),
            lines.Sum(line => line.RemainingValue),
            lines.Sum(line => line.InvoicedAmount),
            lines.Sum(line => line.Paid),
            pending.Count,
            pending.Sum(request => request.Total),
            byOrder.Count(group => group.Any(line => line.Dealing == SupplierDealings.Current)),
            byOrder.Count(group => group.All(line => line.Dealing == SupplierDealings.Settled)));
    }
}

/// <summary>
/// The supplier screens with money: a project's suppliers (the workspace's "شركات التوريد" section) and one supplier's
/// company account across the projects the caller may see. projects See money. Every figure comes from
/// <see cref="SupplierFigures"/>, so the project page, the company page and the work-item breakdown can't disagree.
/// </summary>
internal static class SupplierAccounts
{
    public static void Map(IEndpointRouteBuilder api, IEndpointRouteBuilder projects)
    {
        projects.MapGet("/{projectId:int}/suppliers", ProjectSuppliersAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.SeeMoney)
            .WithName("ListProjectSuppliers")
            .WithSummary("The suppliers of a project: agreements, purchase orders, delivered, invoiced, paid, outstanding and pending, per work item and material");

        api.MapGet("/suppliers/{supplierId:int}/account", AccountAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.SeeMoney)
            .WithName("GetSupplierAccount")
            .WithSummary("A supplier's account across every project you can see: totals per project and the chronological ledger (projectId, page, pageSize)");
    }

    internal sealed record ProjectResponse(IReadOnlyList<ProjectSupplierView> Items, SupplierFigures Totals);

    internal static async Task<Results<Ok<ProjectResponse>, ProblemHttpResult>> ProjectSuppliersAsync(
        int projectId,
        HttpContext httpContext,
        ProjectsDbContext db,
        IProjectAccess access,
        ISupplierOrders orders,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is null)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        var records = await SupplierLedger.Records(db, projectId, null).ToListAsync(cancellationToken);
        var agreements = await db.SupplyAgreements.AsNoTracking().Where(agreement => agreement.ProjectId == projectId).ToListAsync(cancellationToken);
        var lines = await orders.LinesAsync(projectId, null, cancellationToken);
        var agreementViews = await SupplyAgreements.ViewsAsync(db, projectId, agreements, seesMoney: true, cancellationToken);

        var supplierIds = records.Select(record => record.SupplierId)
            .Concat(agreements.Select(agreement => agreement.SupplierId))
            .Concat(lines.Select(line => line.SupplierId))
            .Distinct()
            .ToList();
        var suppliers = await db.Suppliers.AsNoTracking().Where(supplier => supplierIds.Contains(supplier.Id)).ToDictionaryAsync(supplier => supplier.Id, cancellationToken);
        var itemIds = records.Select(record => record.ProjectItemId).Concat(lines.Select(line => line.ProjectItemId)).OfType<int>().Distinct().ToList();
        var items = await db.ProjectItems.AsNoTracking().Where(item => item.ProjectId == projectId && itemIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        var views = supplierIds
            .Select(supplierId =>
            {
                var own = records.Where(record => record.SupplierId == supplierId).ToList();
                var ownLines = lines.Where(line => line.SupplierId == supplierId).ToList();
                var supplier = suppliers.GetValueOrDefault(supplierId);
                var workItems = own.Select(record => record.ProjectItemId).Concat(ownLines.Select(line => line.ProjectItemId)).Distinct()
                    .Select(itemId =>
                    {
                        var item = itemId is { } id ? items.GetValueOrDefault(id) : null;
                        return new SupplierWorkItemView(
                            itemId, item?.NameAr, item?.NameEn, item?.ParentItemId,
                            SupplierFigures.Of(own.Where(record => record.ProjectItemId == itemId).ToList(), ownLines.Where(line => line.ProjectItemId == itemId).ToList()));
                    })
                    .OrderBy(view => view.ProjectItemId is null)
                    .ThenBy(view => view.ProjectItemNameEn)
                    .ToList();
                var materials = own.Where(record => record.Kind == ExpenseKind.Supply)
                    .GroupBy(record => (record.ItemName, record.Unit))
                    .Select(group => new SupplierMaterialView(
                        group.Key.ItemName, group.Key.Unit,
                        group.Where(record => record.Status == ExpenseStatus.Approved).Sum(record => record.Quantity ?? 0),
                        group.Where(record => record.IsPending).Sum(record => record.Quantity ?? 0),
                        group.Where(record => record.Status == ExpenseStatus.Approved).Sum(record => record.Amount)))
                    .OrderBy(view => view.MaterialName)
                    .ToList();
                return new ProjectSupplierView(
                    supplierId, supplier?.NameAr, supplier?.NameEn, supplier?.Kind.ToString(), supplier?.Status.ToString(), SupplierFigures.Of(own, ownLines),
                    agreementViews.Where(view => view.SupplierId == supplierId).ToList(), ownLines, workItems, materials);
            })
            .OrderByDescending(view => view.Figures.Outstanding)
            .ThenBy(view => view.NameEn)
            .ToList();

        return TypedResults.Ok(new ProjectResponse(views, SupplierFigures.Of(records, lines)));
    }

    internal sealed record AccountResponse(
        int SupplierId,
        string NameAr,
        string NameEn,
        string Kind,
        string Status,
        SupplierFigures Totals,
        IReadOnlyList<SupplierProjectTotals> Projects,
        IReadOnlyList<SupplierLedgerEntry> Ledger,
        int Page,
        int PageSize,
        int TotalCount,
        decimal PendingPayments = 0,
        IReadOnlyList<SupplyAgreementView>? Agreements = null,
        IReadOnlyList<SupplierPriceView>? Prices = null,
        IReadOnlyList<SupplierItemRef>? WorkItems = null,
        SupplierSupplyTotals? SupplyTotals = null,
        IReadOnlyList<SupplierSupplyOrderView>? SupplyOrders = null,
        IReadOnlyList<SupplyRequestSummary>? SupplyRequests = null);

    /// <summary>
    /// One supplier across the projects the caller may see (an Executive or an Accountant sees all). A project the
    /// caller can't see is left out of every figure. Ledger newest first; the running balance runs oldest first.
    /// </summary>
    internal static async Task<Results<Ok<AccountResponse>, ValidationProblem, ProblemHttpResult>> AccountAsync(
        int supplierId,
        HttpContext httpContext,
        ProjectsDbContext db,
        IVisibleProjects visibleProjects,
        ISupplierOrders orders,
        IPaymentRequests requests,
        CancellationToken cancellationToken,
        int? projectId = null,
        int page = 1,
        int pageSize = 50)
    {
        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var supplier = await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == supplierId, cancellationToken);
        if (supplier is null)
        {
            return CoreProblems.SupplierNotFound();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        bool Shown(int id) => (visible is null || visible.Contains(id)) && (projectId is null || id == projectId);

        var records = (await SupplierLedger.Records(db, null, supplierId).ToListAsync(cancellationToken)).Where(record => Shown(record.ProjectId)).ToList();
        var payments = (await SupplierLedger.Payments(db, null, supplierId).ToListAsync(cancellationToken)).Where(payment => Shown(payment.ProjectId)).ToList();
        var lines = (await orders.LinesAsync(null, supplierId, cancellationToken)).Where(line => Shown(line.ProjectId)).ToList();

        var agreements = (await db.SupplyAgreements.AsNoTracking().Where(agreement => agreement.SupplierId == supplierId).ToListAsync(cancellationToken))
            .Where(agreement => Shown(agreement.ProjectId)).ToList();

        // What open payment requests hold on this supplier's records: on its way, not paid yet. Finance reads it in a
        // transaction shared with this module (a read only: nothing is written or locked here).
        IReadOnlyDictionary<int, decimal> held;
        await using (await db.Database.BeginTransactionAsync(cancellationToken))
        {
            held = await requests.ReservedAsync(PaidRecordTypes.ProjectExpense, records.Select(record => record.ExpenseId).ToList(), SharedTransaction.Of(db), cancellationToken);
        }

        decimal Held(IEnumerable<SupplierRecordRow> rows) => rows.Sum(record => held.GetValueOrDefault(record.ExpenseId));

        var projectIds = records.Select(record => record.ProjectId).Concat(payments.Select(payment => payment.ProjectId))
            .Concat(lines.Select(line => line.ProjectId)).Concat(agreements.Select(agreement => agreement.ProjectId)).Distinct().ToList();
        var projects = await db.Projects.AsNoTracking().Where(project => projectIds.Contains(project.Id))
            .Select(project => new { project.Id, project.Code, project.NameAr, project.NameEn })
            .ToDictionaryAsync(project => project.Id, cancellationToken);
        var itemIds = records.Select(record => record.ProjectItemId).Concat(lines.Select(line => line.ProjectItemId))
            .Concat(agreements.Select(agreement => (int?)agreement.ProjectItemId)).OfType<int>().Distinct().ToList();
        var items = await db.ProjectItems.AsNoTracking().Where(item => itemIds.Contains(item.Id))
            .Select(item => new { item.Id, item.ProjectId, item.NameAr, item.NameEn, item.ParentItemId })
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var parentIds = items.Values.Select(item => item.ParentItemId).OfType<int>().Distinct().ToList();
        var parents = await db.ProjectItems.AsNoTracking().Where(item => parentIds.Contains(item.Id))
            .Select(item => new { item.Id, item.NameAr, item.NameEn })
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        var perProject = projectIds
            .Select(id =>
            {
                var project = projects.GetValueOrDefault(id);
                var own = records.Where(record => record.ProjectId == id).ToList();
                var figures = SupplierFigures.Of(own, lines.Where(line => line.ProjectId == id).ToList());
                var pending = Held(own);
                var activeAgreement = agreements.Any(agreement => agreement.ProjectId == id && agreement.Status == SupplyAgreementStatus.Active);
                return new SupplierProjectTotals(id, project?.Code, project?.NameAr, project?.NameEn, figures, pending, SupplierDealings.Of(figures, pending, activeAgreement));
            })
            .OrderBy(totals => totals.Dealing == SupplierDealings.Settled)
            .ThenBy(totals => totals.ProjectCode)
            .ToList();

        var agreementViews = new List<SupplyAgreementView>();
        foreach (var group in agreements.GroupBy(agreement => agreement.ProjectId))
        {
            agreementViews.AddRange(await SupplyAgreements.ViewsAsync(db, group.Key, group.ToList(), seesMoney: true, cancellationToken));
        }

        var prices = await db.PriceRanges.AsNoTracking().Where(range => range.SupplierId == supplierId)
            .OrderBy(range => range.PriceItem.NameEn).ThenByDescending(range => range.EffectiveFrom).ThenByDescending(range => range.Id)
            .Select(range => new SupplierPriceView(
                range.Id, range.PriceItemId, range.PriceItem.NameAr, range.PriceItem.NameEn, range.PriceItem.Unit, range.MinPrice, range.MaxPrice,
                range.ReferencePrice, range.EffectiveFrom, range.EffectiveTo, range.Status.ToString()))
            .ToListAsync(cancellationToken);

        var workItems = items.Values
            .Select(item =>
            {
                var parent = item.ParentItemId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
                return new SupplierItemRef(item.Id, item.ProjectId, item.NameAr, item.NameEn, item.ParentItemId, parent?.NameAr, parent?.NameEn);
            })
            .OrderBy(item => item.ProjectId).ThenBy(item => item.ParentNameEn ?? item.NameEn).ThenBy(item => item.NameEn)
            .ToList();

        var ledger = SupplierLedger.Run(SupplierLedger.Facts(records, payments, lines))
            .Select(line =>
            {
                var project = projects.GetValueOrDefault(line.Fact.ProjectId);
                var item = line.Fact.ProjectItemId is { } itemId ? items.GetValueOrDefault(itemId) : null;
                return new SupplierLedgerEntry(
                    line.Fact.Date, line.Fact.Type, line.Fact.ProjectId, project?.Code, project?.NameAr, project?.NameEn, line.Fact.ProjectItemId,
                    item?.NameAr, item?.NameEn, line.Fact.Description, line.Fact.Quantity, line.Fact.Unit, line.Fact.Commitment, line.Fact.Debit,
                    line.Fact.Credit, line.Balance, line.Fact.SourceType, line.Fact.SourceId, line.Fact.RecordedBy);
            })
            .Reverse()
            .ToList();

        // The supply history per order line: ordered, delivered, accepted and remaining from Procurement's receipts;
        // invoiced and paid from the supply records its invoices became (the same records the totals above count).
        var supplyRequests = (await orders.SupplyRequestsAsync(null, supplierId, cancellationToken)).Where(request => Shown(request.ProjectId)).ToList();
        var posted = await db.ProjectExpenses.AsNoTracking()
            .Where(expense => expense.SupplierId == supplierId && expense.SourceType == PostedRecordSources.SupplierInvoiceLine && expense.SourceId != null)
            .Select(expense => new { expense.Id, SourceId = expense.SourceId!.Value })
            .ToListAsync(cancellationToken);
        var orderLineOf = await orders.OrderLinesOfInvoiceLinesAsync(posted.Select(row => row.SourceId).ToList(), cancellationToken);
        var recordById = records.ToDictionary(record => record.ExpenseId);
        var postedByOrderLine = posted
            .Where(row => orderLineOf.ContainsKey(row.SourceId) && recordById.ContainsKey(row.Id))
            .GroupBy(row => orderLineOf[row.SourceId])
            .ToDictionary(group => group.Key, group => group.Select(row => recordById[row.Id]).ToList());
        var supplyOrders = lines.Select(line =>
            {
                var project = projects.GetValueOrDefault(line.ProjectId);
                var item = line.ProjectItemId is { } itemId ? items.GetValueOrDefault(itemId) : null;
                var parent = item?.ParentItemId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
                var invoicedRecords = postedByOrderLine.GetValueOrDefault(line.OrderLineId) ?? [];
                return SupplierSupplyOrderView.Of(line, project?.Code, item?.NameAr, item?.NameEn, parent?.NameAr, parent?.NameEn,
                    invoicedRecords.Sum(record => record.Amount), invoicedRecords.Sum(record => Expenses.ExpenseSettlement.Paid(record.Settlement)), Held(invoicedRecords));
            })
            .OrderBy(order => order.Dealing == SupplierDealings.Settled).ThenByDescending(order => order.OrderId).ThenBy(order => order.OrderLineId)
            .ToList();

        return TypedResults.Ok(new AccountResponse(
            supplier.Id, supplier.NameAr, supplier.NameEn, supplier.Kind.ToString(), supplier.Status.ToString(), SupplierFigures.Of(records, lines), perProject,
            ledger.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, ledger.Count,
            Held(records), agreementViews, prices, workItems,
            SupplierSupplyTotals.Of(supplyOrders, supplyRequests), supplyOrders, supplyRequests));
    }
}
