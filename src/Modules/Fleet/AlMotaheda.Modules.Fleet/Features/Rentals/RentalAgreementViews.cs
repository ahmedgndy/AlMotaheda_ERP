using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>The work item of a stay, with its names.</summary>
internal sealed record ProjectItemView(int Id, string NameAr, string NameEn, bool IsActive, int? ParentItemId);

/// <summary>
/// An agreement in a list or on a stay: the terms, the period and, with equipment See money, the rate and the figures.
/// </summary>
/// <param name="CurrentExpectedEnd">The newest approved extension's end, or the original expected end.</param>
/// <param name="BillableQuantity">Original quantity plus approved extensions, in the unit of <paramref name="RateBasis"/>.</param>
internal sealed record RentalAgreementSummary(
    int Id,
    string Number,
    string Status,
    string State,
    int? SupplierId,
    string? SupplierNameAr,
    string? SupplierNameEn,
    string? ContractNo,
    string? RateBasis,
    decimal? Rate,
    DateOnly StartDate,
    DateOnly ExpectedEndDate,
    DateOnly CurrentExpectedEnd,
    decimal AgreedQuantity,
    decimal BillableQuantity,
    bool HasPendingExtension,
    int PendingChanges,
    DateOnly? ActualReturnDate,
    RentalAgreementFigures? Figures,
    string? StartTime = null,
    string? ExpectedEndTime = null,
    int OwnerId = 0,
    string? OwnerName = null,
    string? PricingMethod = null,
    string? CustomUnit = null,
    bool FuelIncluded = false,
    string RegistrationStatus = "Approved",
    string? WaitingFor = null);

/// <summary>A change of an agreement; amounts and rates only with equipment See money.</summary>
internal sealed record RentalChangeView(
    int Id,
    string Kind,
    string Status,
    DateOnly? PreviousExpectedEnd,
    DateOnly? NewExpectedEnd,
    decimal? Quantity,
    decimal? Rate,
    decimal? Amount,
    string Reason,
    DateTime RequestedAt,
    FleetPerson RequestedBy,
    DateTime? DecidedAt,
    FleetPerson? DecidedBy,
    string? DecisionNote,
    string RowVersion);

/// <summary>One rental invoice of the agreement and its payment, for the payment history (equipment See money).</summary>
internal sealed record RentalInvoiceView(
    int CostId,
    DateOnly CostDate,
    string Status,
    string Channel,
    string? Basis,
    decimal? Quantity,
    decimal? Rate,
    decimal Amount,
    decimal Recognized,
    decimal Paid,
    string? PaymentState,
    string? InvoiceNo,
    DateOnly? PaidOn,
    string? PaymentMethod,
    string? PaymentReference,
    int? ProjectItemId);

/// <summary>The return of the machine to the lessor.</summary>
internal sealed record RentalReturnView(DateOnly Date, TimeOnly? Time, string Condition, string? Notes, DateTime RecordedAt, FleetPerson RecordedBy);

/// <summary><c>GET /api/projects/{pid}/equipment-rentals/{id}</c>: the whole agreement and its history.</summary>
internal sealed record RentalAgreementDetails(
    int Id,
    RentalAgreementSummary Summary,
    int ProjectId,
    int EquipmentId,
    string AssetNo,
    string EquipmentNameAr,
    string EquipmentNameEn,
    string TypeName,
    string Category,
    int AssignmentId,
    DateOnly AssignmentStart,
    DateOnly? AssignmentEnd,
    ProjectItemView? ProjectItem,
    int? PriceItemId,
    string? PriceCheck,
    decimal? ReferenceMaxPrice,
    string? Notes,
    RentalReturnView? Return,
    IReadOnlyList<RentalChangeView> Changes,
    IReadOnlyList<RentalInvoiceView>? Invoices,
    DateTime CreatedAt,
    FleetPerson CreatedBy,
    string RowVersion);

/// <summary>Builds the agreement views with one lookup per kind of name and one load of the invoices.</summary>
internal static class RentalAgreementViews
{
    /// <summary>The summaries of some agreements of one project, by agreement id.</summary>
    public static async Task<IReadOnlyDictionary<int, RentalAgreementSummary>> SummariesAsync(
        FleetDbContext db,
        ISupplierDirectory suppliers,
        int projectId,
        IReadOnlyList<RentalAgreementRow> rows,
        EquipmentStatus? machineStatusFor,
        bool seesMoney,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return new Dictionary<int, RentalAgreementSummary>();
        }

        var invoices = await InvoicesAsync(db, projectId, rows, cancellationToken);
        var lessors = await Lookups.SuppliersAsync(suppliers, rows.Select(row => row.SupplierId), cancellationToken);
        return rows.ToDictionary(row => row.Id, row => Summary(row, invoices, lessors, machineStatusFor, seesMoney, today));
    }

    public static RentalAgreementSummary Summary(
        RentalAgreementRow row,
        ILookup<int, RentalInvoiceRow> invoices,
        IReadOnlyDictionary<int, SupplierRef> lessors,
        EquipmentStatus? machineStatus,
        bool seesMoney,
        DateOnly today)
    {
        var terms = row.Terms;
        SupplierRef? lessor = null;
        if (row.SupplierId is { } supplierId)
        {
            lessors.TryGetValue(supplierId, out lessor);
        }

        var figures = RentalAgreementRules.Figures(terms, invoices[row.Id].Select(invoice => invoice.Settlement));
        var state = ProjectEquipmentStates.Of(machineStatus ?? EquipmentStatus.InService, row.AssignmentEnd is null, terms, today);

        return new RentalAgreementSummary(
            row.Id,
            row.Number,
            row.Status.ToString(),
            state,
            row.SupplierId,
            lessor?.NameAr,
            lessor?.NameEn,
            row.ContractNo,
            row.RateBasis?.ToString(),
            seesMoney ? row.Rate : null,
            row.StartDate,
            row.ExpectedEndDate,
            RentalAgreementRules.CurrentExpectedEnd(terms),
            row.AgreedQuantity,
            RentalAgreementRules.BillableQuantity(terms),
            RentalAgreementRules.HasPendingExtension(terms),
            row.Changes.Count(change => change.Status == RentalChangeStatus.Requested),
            row.ActualReturnDate,
            seesMoney ? figures : null,
            row.StartTime?.ToString("HH:mm"),
            row.ExpectedEndTime?.ToString("HH:mm"),
            row.OwnerId,
            row.OwnerName,
            row.PricingMethod?.ToString(),
            row.CustomUnit,
            row.FuelIncluded,
            row.RegistrationStatus.ToString(),
            row.PricingMethod is null ? null : Reviews.ReviewRules.Waiting(row.RegistrationStatus)?.ToString());
    }

    public static async Task<ILookup<int, RentalInvoiceRow>> InvoicesAsync(
        FleetDbContext db, int projectId, IReadOnlyList<RentalAgreementRow> rows, CancellationToken cancellationToken) =>
        (await RentalAgreementQueries.Invoices(db, projectId, rows.Select(row => row.Id).ToArray()).ToListAsync(cancellationToken))
        .ToLookup(invoice => invoice.AgreementId);

    /// <summary>One agreement of a project with its history, or <c>null</c> when it isn't on the project.</summary>
    public static async Task<RentalAgreementDetails?> LoadAsync(
        FleetDbContext db,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        int projectId,
        int agreementId,
        bool seesMoney,
        CompanyClock clock,
        CancellationToken cancellationToken)
    {
        var row = await RentalAgreementQueries.One(db, projectId, agreementId).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var machineStatus = await db.Equipment.AsNoTracking().Where(machine => machine.Id == row.EquipmentId).Select(machine => machine.Status).SingleAsync(cancellationToken);
        var invoices = await InvoicesAsync(db, projectId, [row], cancellationToken);
        var lessors = await Lookups.SuppliersAsync(suppliers, [row.SupplierId], cancellationToken);
        var people = await Lookups.UsersAsync(
            users,
            row.Changes.SelectMany(change => new[] { (int?)change.RequestedBy, change.DecidedBy }).Append(row.CreatedBy).Append(row.ReturnedBy),
            cancellationToken);
        var item = row.ProjectItemId is { } itemId ? await ItemAsync(projectItems, projectId, itemId, cancellationToken) : null;

        return new RentalAgreementDetails(
            row.Id,
            Summary(row, invoices, lessors, machineStatus, seesMoney, clock.Today),
            row.ProjectId,
            row.EquipmentId,
            row.AssetNo,
            row.EquipmentNameAr,
            row.EquipmentNameEn,
            row.TypeName,
            row.Category.ToString(),
            row.AssignmentId,
            row.AssignmentStart,
            row.AssignmentEnd,
            item,
            row.PriceItemId,
            row.PriceCheck,
            seesMoney ? row.ReferenceMaxPrice : null,
            row.Notes,
            row.ActualReturnDate is { } returnDate
                ? new RentalReturnView(returnDate, row.ActualReturnTime, row.ReturnCondition!.Value.ToString(), row.ReturnNotes, row.ReturnedAt!.Value, FleetPerson.From(row.ReturnedBy!.Value, people))
                : null,
            row.Changes.Select(change => new RentalChangeView(
                change.Id,
                change.Kind.ToString(),
                change.Status.ToString(),
                change.PreviousExpectedEnd,
                change.NewExpectedEnd,
                change.Quantity,
                seesMoney ? change.Rate : null,
                seesMoney ? change.Amount : null,
                change.Reason,
                change.RequestedAt,
                FleetPerson.From(change.RequestedBy, people),
                change.DecidedAt,
                FleetPerson.FromOptional(change.DecidedBy, people),
                change.DecisionNote,
                RowVersions.Format(change.RowVersion))).ToList(),
            seesMoney ? invoices[row.Id].Select(Invoice).ToList() : null,
            row.CreatedAt,
            FleetPerson.From(row.CreatedBy, people),
            RowVersions.Format(row.RowVersion));
    }

    public static async Task<ProjectItemView?> ItemAsync(IProjectItems projectItems, int projectId, int itemId, CancellationToken cancellationToken) =>
        (await projectItems.FindAsync(projectId, [itemId], cancellationToken)).TryGetValue(itemId, out var item)
            ? new ProjectItemView(item.Id, item.NameAr, item.NameEn, item.IsActive, item.ParentItemId)
            : null;

    private static RentalInvoiceView Invoice(RentalInvoiceRow invoice)
    {
        var settlement = invoice.Settlement;
        return new RentalInvoiceView(
            invoice.CostId,
            invoice.CostDate,
            invoice.Status.ToString(),
            invoice.Channel.ToString(),
            invoice.Basis?.ToString(),
            invoice.Quantity,
            invoice.Rate,
            invoice.AdjustedAmount,
            EquipmentCostSettlement.Recognized(settlement),
            EquipmentCostSettlement.Paid(settlement),
            EquipmentCostSettlement.PaymentState(settlement),
            invoice.InvoiceNo,
            invoice.PaidOn,
            invoice.PaymentMethod?.ToString(),
            invoice.PaymentReference,
            invoice.ProjectItemId);
    }
}
