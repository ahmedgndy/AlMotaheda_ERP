using AlMotaheda.BuildingBlocks.Domain;

namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// The rental of a rented machine for one stay on one project: the lessor, the contract, the billing basis, the rate,
/// the period and the agreed billable quantity (docs/project-workspace/16-project-equipment.md). It is a commitment,
/// never a cost: the cost is the approved rental invoices (<see cref="EquipmentCost"/> with
/// <see cref="EquipmentCost.RentalAgreementId"/>), paid through Finance.
/// </summary>
/// <remarks>
/// <para>The original terms are never edited. Extensions and extra charges are <see cref="EquipmentRentalChange"/> rows
/// that count once someone else approves them; the current expected end is the newest approved extension's end.</para>
/// <para>The billable quantity is typed in the unit of <see cref="RateBasis"/> (hours, days or months): it is never
/// derived from the calendar, and a rate is never converted from one basis to another.</para>
/// </remarks>
internal sealed class EquipmentRentalAgreement
{
    public int Id { get; set; }

    /// <summary><c>RA-000123</c>, computed by the database from the id.</summary>
    public string Number { get; private set; } = "";

    public int EquipmentId { get; set; }
    public Equipment Equipment { get; set; } = null!;

    /// <summary>The project (<c>projects.Project</c>). A plain id: the Projects module owns the table.</summary>
    public int ProjectId { get; set; }

    /// <summary>The machine's stay on the project this rental pays for.</summary>
    public int AssignmentId { get; set; }
    public EquipmentAssignment Assignment { get; set; } = null!;

    /// <summary>
    /// The lessor as a supplier of the Projects module (<c>projects.Supplier</c>): agreements made before 2026-12 only.
    /// New agreements name an <see cref="OwnerId"/> and no supplier.
    /// </summary>
    public int? SupplierId { get; set; }

    /// <summary>The equipment owner (lessor). Every agreement has one; older agreements were given theirs by migration.</summary>
    public int OwnerId { get; set; }

    /// <summary>
    /// How a usage-billed agreement (2026-12) is priced; <c>null</c> on an invoice-billed agreement made before, which keeps
    /// <see cref="RateBasis"/> and is billed by rental invoices (equipment costs). Usage-billed agreements owe what their
    /// approved usage, charges and owner-billed fuel add up to, less approved deductions, paid by owner payments.
    /// </summary>
    public Features.OwnerAccounts.PricingMethod? PricingMethod { get; set; }

    /// <summary>The unit of a <c>Custom</c> pricing method (cubic metre, shift…).</summary>
    public string? CustomUnit { get; set; }

    /// <summary>Who provides the fuel: whether it is included in the rate (no fuel payable).</summary>
    public bool FuelIncluded { get; set; }

    /// <summary>A generic register record's agreement: it may run beside other agreements of the same record.</summary>
    public bool ParallelAllowed { get; set; }

    public bool IsUsageBilled => PricingMethod is not null;

    /// <summary>The lessor's contract or quotation number, when there is one.</summary>
    public string? ContractNo { get; set; }

    /// <summary>Invoice-billed agreements only (<c>null</c> when <see cref="PricingMethod"/> is set).</summary>
    public RateBasis? RateBasis { get; set; }

    /// <summary>The agreed rate per unit of the pricing method (or the fixed amount).</summary>
    public decimal Rate { get; set; }

    public DateOnly StartDate { get; set; }

    /// <summary>The agreed start and end times of day, when the rental is by the hour (or the times were agreed).</summary>
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? ExpectedEndTime { get; set; }

    /// <summary>The originally agreed end. Approved extensions move the current expected end, never this column.</summary>
    public DateOnly ExpectedEndDate { get; set; }

    /// <summary>The agreed billable hours, days or months of the original terms.</summary>
    public decimal AgreedQuantity { get; set; }

    /// <summary>Round(<see cref="AgreedQuantity"/> × <see cref="Rate"/>), set by the server and held by a CHECK.</summary>
    public decimal OriginalAmount { get; set; }

    /// <summary>The Price Control item the rate was compared with (information; the binding check is on each rental cost).</summary>
    public int? PriceItemId { get; set; }
    public string? PriceCheck { get; set; }
    public decimal? ReferenceMaxPrice { get; set; }

    private RentalAgreementStatus _status = RentalAgreementStatus.Active;

    /// <summary>Set when created; afterwards only <see cref="Return"/> changes it.</summary>
    public RentalAgreementStatus Status { get => _status; init => _status = value; }

    /// <summary>When the machine actually went back to the lessor. Kept apart from the expected end.</summary>
    public DateOnly? ActualReturnDate { get; set; }
    public TimeOnly? ActualReturnTime { get; set; }
    public ReturnCondition? ReturnCondition { get; set; }
    public string? ReturnNotes { get; set; }
    public DateTime? ReturnedAt { get; set; }
    public int? ReturnedBy { get; set; }

    public string? Notes { get; set; }

    /// <summary>Made by the app for the form: a resend returns the first agreement.</summary>
    public Guid IdempotencyKey { get; set; }

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<EquipmentRentalChange> Changes { get; } = [];

    private static readonly StatusFlow<RentalAgreementStatus> Flow = new((RentalAgreementStatus.Active, RentalAgreementStatus.Returned));

    public void Return(DateOnly date, TimeOnly? time, ReturnCondition condition, string? notes, int userId, DateTime now)
    {
        _status = Flow.Move(_status, RentalAgreementStatus.Returned);
        ActualReturnDate = date;
        ActualReturnTime = time;
        ReturnCondition = condition;
        ReturnNotes = notes;
        ReturnedAt = now;
        ReturnedBy = userId;
        UpdatedAt = now;
        UpdatedBy = userId;
    }
}

/// <summary>Stored by name.</summary>
internal enum RentalAgreementStatus
{
    /// <summary>The machine is with the project, or the lessor still has to take it back.</summary>
    Active,

    /// <summary>The actual return is recorded. Charges (damage) may still be added; extensions may not.</summary>
    Returned,
}

/// <summary>The state of a machine when it went back to the lessor. Stored by name.</summary>
internal enum ReturnCondition
{
    Good,
    Damaged,
}

/// <summary>
/// A change of a rental agreement: an extension of its period (more billable hours, days or months, at the agreement
/// rate or a revised one) or an extra charge (transport, damage). Requested, then decided once by someone else with
/// equipment Approve. Only an approved change is part of the commitment; a pending or rejected one never is.
/// </summary>
internal sealed class EquipmentRentalChange
{
    public int Id { get; set; }

    public int AgreementId { get; set; }
    public EquipmentRentalAgreement Agreement { get; set; } = null!;

    public RentalChangeKind Kind { get; set; }

    /// <summary>Extension only: the current expected end when it was requested. Approval checks it is still current.</summary>
    public DateOnly? PreviousExpectedEnd { get; set; }

    /// <summary>Extension only.</summary>
    public DateOnly? NewExpectedEnd { get; set; }

    /// <summary>Extension only: the additional billable hours, days or months (the agreement's basis).</summary>
    public decimal? Quantity { get; set; }

    /// <summary>Extension only: the rate of the additional period, copied (the agreement's, or a revised one).</summary>
    public decimal? Rate { get; set; }

    /// <summary>Extension: round(<see cref="Quantity"/> × <see cref="Rate"/>), held by a CHECK. Charge: the typed amount.</summary>
    public decimal Amount { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>A charge's kind (transport, mobilisation…), on charges of usage-billed agreements.</summary>
    public ChargeType? ChargeType { get; set; }

    private RentalChangeStatus _status = RentalChangeStatus.Requested;

    public RentalChangeStatus Status { get => _status; init => _status = value; }

    public Guid IdempotencyKey { get; set; }

    public DateTime RequestedAt { get; set; }
    public int RequestedBy { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public byte[] RowVersion { get; set; } = [];

    private static readonly StatusFlow<RentalChangeStatus> Flow = new(
        (RentalChangeStatus.Requested, RentalChangeStatus.Approved),
        (RentalChangeStatus.Requested, RentalChangeStatus.Rejected));

    public void Decide(RentalChangeStatus outcome, int deciderId, DateTime now, string? note)
    {
        _status = Flow.Move(_status, outcome);
        DecidedAt = now;
        DecidedBy = deciderId;
        DecisionNote = note;
    }
}

/// <summary>Stored by name.</summary>
internal enum RentalChangeKind
{
    Extension,
    Charge,
}

/// <summary>Stored by name.</summary>
internal enum RentalChangeStatus
{
    Requested,
    Approved,
    Rejected,
}
