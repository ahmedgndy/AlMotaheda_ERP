using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>One change of an agreement with who asked and who decided, as loaded with it.</summary>
internal sealed record RentalChangeEntry(
    int Id,
    int AgreementId,
    RentalChangeKind Kind,
    RentalChangeStatus Status,
    DateOnly? PreviousExpectedEnd,
    DateOnly? NewExpectedEnd,
    decimal? Quantity,
    decimal? Rate,
    decimal Amount,
    string Reason,
    DateTime RequestedAt,
    int RequestedBy,
    DateTime? DecidedAt,
    int? DecidedBy,
    string? DecisionNote,
    byte[] RowVersion)
{
    public RentalChangeRow Rule => new(Id, AgreementId, Kind, Status, PreviousExpectedEnd, NewExpectedEnd, Quantity, Rate, Amount);
}

/// <summary>One agreement with its machine, its stay's work item and its changes, as the queries project it.</summary>
internal sealed class RentalAgreementRow
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public int EquipmentId { get; init; }
    public string AssetNo { get; init; } = "";
    public string EquipmentNameAr { get; init; } = "";
    public string EquipmentNameEn { get; init; } = "";
    public string TypeName { get; init; } = "";
    public EquipmentCategory Category { get; init; }
    public int ProjectId { get; init; }
    public int AssignmentId { get; init; }
    public DateOnly AssignmentStart { get; init; }
    public DateOnly? AssignmentEnd { get; init; }
    public int? ProjectItemId { get; init; }
    public int? SupplierId { get; init; }
    public int OwnerId { get; init; }
    public string OwnerName { get; init; } = "";
    public string? ContractNo { get; init; }
    public RateBasis? RateBasis { get; init; }
    public OwnerAccounts.PricingMethod? PricingMethod { get; init; }
    public string? CustomUnit { get; init; }
    public bool FuelIncluded { get; init; }

    /// <summary>Stage 1 of the three-stage review: the machine's registration.</summary>
    public StageStatus RegistrationStatus { get; init; }
    public decimal Rate { get; init; }
    public DateOnly StartDate { get; init; }
    public DateOnly ExpectedEndDate { get; init; }
    public TimeOnly? StartTime { get; init; }
    public TimeOnly? ExpectedEndTime { get; init; }
    public decimal AgreedQuantity { get; init; }
    public decimal OriginalAmount { get; init; }
    public int? PriceItemId { get; init; }
    public string? PriceCheck { get; init; }
    public decimal? ReferenceMaxPrice { get; init; }
    public RentalAgreementStatus Status { get; init; }
    public DateOnly? ActualReturnDate { get; init; }
    public TimeOnly? ActualReturnTime { get; init; }
    public ReturnCondition? ReturnCondition { get; init; }
    public string? ReturnNotes { get; init; }
    public DateTime? ReturnedAt { get; init; }
    public int? ReturnedBy { get; init; }
    public string? Notes { get; init; }
    public DateTime CreatedAt { get; init; }
    public int CreatedBy { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public List<RentalChangeEntry> Changes { get; init; } = [];

    public RentalTermsRow Terms => new(
        Id, RateBasis, Rate, StartDate, ExpectedEndDate, AgreedQuantity, OriginalAmount, Status, Changes.Select(change => change.Rule).ToList());
}

/// <summary>A rental invoice (a rental cost naming its agreement), flat, with what the payment history needs.</summary>
/// <param name="AdjustedAmount">The recorded amount plus its approved corrections, as every figure uses it.</param>
internal sealed record RentalInvoiceRow(
    int AgreementId,
    int CostId,
    int EquipmentId,
    int? ProjectItemId,
    DateOnly CostDate,
    EquipmentCostStatus Status,
    CostChannel Channel,
    CostBasis? Basis,
    decimal? Quantity,
    decimal? Rate,
    decimal AdjustedAmount,
    string? InvoiceNo,
    DateOnly? PaidOn,
    PaymentMethod? PaymentMethod,
    string? PaymentReference)
{
    public EquipmentCostSettlementRow Settlement =>
        new(CostId, EquipmentId, EquipmentCostType.Rental, Status, Channel, CostDate, AdjustedAmount, null, PaidOn is not null, ProjectItemId);
}

/// <summary>The agreement queries, as <see cref="IQueryable{T}"/> so tests can prove they translate to SQL.</summary>
internal static class RentalAgreementQueries
{
    /// <summary>The agreements of a project, active first then the newest; with <paramref name="includeReturned"/> false only the active ones.</summary>
    public static IQueryable<RentalAgreementRow> OfProject(FleetDbContext db, int projectId, bool includeReturned)
    {
        var query = db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.ProjectId == projectId);
        if (!includeReturned)
        {
            query = query.Where(agreement => agreement.Status == RentalAgreementStatus.Active);
        }

        return Project(db, query
            .OrderBy(agreement => agreement.Status == RentalAgreementStatus.Active ? 0 : 1)
            .ThenByDescending(agreement => agreement.StartDate)
            .ThenByDescending(agreement => agreement.Id));
    }

    /// <summary>One agreement of a project, or none when the id belongs to another project.</summary>
    public static IQueryable<RentalAgreementRow> One(FleetDbContext db, int projectId, int agreementId) =>
        Project(db, db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.ProjectId == projectId && agreement.Id == agreementId));

    /// <summary>The newest agreement of each of these stays (a stay normally has one).</summary>
    public static IQueryable<RentalAgreementRow> NewestOfStays(FleetDbContext db, int projectId, int[] assignmentIds) =>
        Project(db, db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.ProjectId == projectId && assignmentIds.Contains(agreement.AssignmentId)
                                && !db.EquipmentRentalAgreements.Any(newer => newer.AssignmentId == agreement.AssignmentId && newer.Id > agreement.Id)));

    /// <summary>The active agreements of a project, for its Equipment group's commitment.</summary>
    public static IQueryable<RentalAgreementRow> Active(FleetDbContext db, int projectId) =>
        Project(db, db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.ProjectId == projectId && agreement.Status == RentalAgreementStatus.Active));

    /// <summary>Every rental invoice of these agreements, oldest first. Always one project.</summary>
    public static IQueryable<RentalInvoiceRow> Invoices(FleetDbContext db, int projectId, int[] agreementIds) =>
        db.EquipmentCosts.AsNoTracking()
            .Where(cost => cost.ProjectId == projectId && cost.RentalAgreementId != null && agreementIds.Contains(cost.RentalAgreementId.Value))
            .OrderBy(cost => cost.CostDate)
            .ThenBy(cost => cost.Id)
            .Select(cost => new RentalInvoiceRow(
                cost.RentalAgreementId!.Value,
                cost.Id,
                cost.EquipmentId,
                cost.ProjectItemId,
                cost.CostDate,
                cost.Status,
                cost.Channel,
                cost.Basis,
                cost.Quantity,
                cost.Rate,
                cost.Amount + (cost.Adjustments.Where(adjustment => adjustment.Status == AdjustmentStatus.Approved)
                    .Sum(adjustment => (decimal?)adjustment.Amount) ?? 0),
                cost.InvoiceNo,
                cost.PaidOn,
                cost.PaymentMethod,
                cost.PaymentReference));

    /// <summary>The agreements of a machine on a project that cover a date (from their start to their return, or open).</summary>
    public static IQueryable<EquipmentRentalAgreement> Covering(FleetDbContext db, int projectId, int equipmentId, DateOnly date) =>
        db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.ProjectId == projectId && agreement.EquipmentId == equipmentId && agreement.StartDate <= date
                                && (agreement.ActualReturnDate == null || agreement.ActualReturnDate >= date));

    private static IQueryable<RentalAgreementRow> Project(FleetDbContext db, IQueryable<EquipmentRentalAgreement> query) =>
        query.Select(agreement => new RentalAgreementRow
        {
            Id = agreement.Id,
            Number = agreement.Number,
            EquipmentId = agreement.EquipmentId,
            AssetNo = agreement.Equipment.AssetNo,
            EquipmentNameAr = agreement.Equipment.NameAr,
            EquipmentNameEn = agreement.Equipment.NameEn,
            TypeName = agreement.Equipment.TypeName,
            Category = agreement.Equipment.Category,
            ProjectId = agreement.ProjectId,
            AssignmentId = agreement.AssignmentId,
            AssignmentStart = agreement.Assignment.StartDate,
            AssignmentEnd = agreement.Assignment.EndDate,
            ProjectItemId = agreement.Assignment.ProjectItemId,
            SupplierId = agreement.SupplierId,
            OwnerId = agreement.OwnerId,
            OwnerName = db.EquipmentOwners.Where(owner => owner.Id == agreement.OwnerId).Select(owner => owner.Name).FirstOrDefault() ?? "",
            ContractNo = agreement.ContractNo,
            RateBasis = agreement.RateBasis,
            PricingMethod = agreement.PricingMethod,
            CustomUnit = agreement.CustomUnit,
            FuelIncluded = agreement.FuelIncluded,
            RegistrationStatus = agreement.Equipment.RegistrationStatus,
            Rate = agreement.Rate,
            StartDate = agreement.StartDate,
            ExpectedEndDate = agreement.ExpectedEndDate,
            StartTime = agreement.StartTime,
            ExpectedEndTime = agreement.ExpectedEndTime,
            AgreedQuantity = agreement.AgreedQuantity,
            OriginalAmount = agreement.OriginalAmount,
            PriceItemId = agreement.PriceItemId,
            PriceCheck = agreement.PriceCheck,
            ReferenceMaxPrice = agreement.ReferenceMaxPrice,
            Status = agreement.Status,
            ActualReturnDate = agreement.ActualReturnDate,
            ActualReturnTime = agreement.ActualReturnTime,
            ReturnCondition = agreement.ReturnCondition,
            ReturnNotes = agreement.ReturnNotes,
            ReturnedAt = agreement.ReturnedAt,
            ReturnedBy = agreement.ReturnedBy,
            Notes = agreement.Notes,
            CreatedAt = agreement.CreatedAt,
            CreatedBy = agreement.CreatedBy,
            RowVersion = agreement.RowVersion,
            Changes = agreement.Changes
                .OrderBy(change => change.Id)
                .Select(change => new RentalChangeEntry(
                    change.Id, change.AgreementId, change.Kind, change.Status, change.PreviousExpectedEnd, change.NewExpectedEnd, change.Quantity,
                    change.Rate, change.Amount, change.Reason, change.RequestedAt, change.RequestedBy, change.DecidedAt, change.DecidedBy,
                    change.DecisionNote, change.RowVersion))
                .ToList(),
        });

    /// <summary>The terms of one agreement read for a write (under the lock), with its changes.</summary>
    public static async Task<RentalTermsRow?> TermsAsync(FleetDbContext db, int projectId, int agreementId, CancellationToken cancellationToken) =>
        (await One(db, projectId, agreementId).SingleOrDefaultAsync(cancellationToken))?.Terms;
}
