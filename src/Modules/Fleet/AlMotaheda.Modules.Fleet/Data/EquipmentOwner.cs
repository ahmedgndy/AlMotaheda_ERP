using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// A person or company that rents machines to the company ("مالك / مؤجر معدات"). A party of its own, never a supplier:
/// the supplier list is for materials and services (owner decision, 2026-12-12). Lessors that were suppliers before
/// were copied here once, keeping <see cref="LegacySupplierId"/>; the supplier rows were left untouched.
/// </summary>
internal sealed class EquipmentOwner
{
    public int Id { get; set; }

    /// <summary><c>EO-000012</c>, computed by the database from the id.</summary>
    public string Number { get; private set; } = "";

    /// <summary>Unique among owners.</summary>
    public string Name { get; set; } = "";

    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }

    /// <summary>An inactive owner keeps its machines and history but can't be chosen for a new agreement.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>The <c>projects.Supplier</c> this owner was copied from by the 2026-12 migration, if any. Never written afterwards.</summary>
    public int? LegacySupplierId { get; set; }

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>The review state of a usage, fuel or deduction record. Stored by name.</summary>
/// <remarks>
/// Recorded by an active Executive: Approved at once. Anyone else's waits (Recorded) for an equipment approver who is
/// not the recorder (owner decision, 2026-12-12). Only Approved counts. An approved record is never edited: it is
/// Reversed with a reason (audited) and a new one is recorded.
/// </remarks>
internal enum RecordStatus
{
    Recorded,
    Approved,
    Rejected,
    Reversed,

    /// <summary>Sent back to the recorder with comments (stage 3); corrected, it is Recorded again (usage only).</summary>
    CorrectionRequested,
}

/// <summary>The review columns shared by usage, fuel and deductions, so one flow approves, rejects and reverses them.</summary>
internal interface IReviewedRecord
{
    int Id { get; }
    int AgreementId { get; }
    int ProjectId { get; }
    int OwnerId { get; }
    RecordStatus Status { get; set; }
    int RecordedBy { get; }
    DateTime? DecidedAt { get; set; }
    int? DecidedBy { get; set; }
    string? DecisionNote { get; set; }
    DateTime? ReversedAt { get; set; }
    int? ReversedBy { get; set; }
    string? ReverseReason { get; set; }
    byte[] RowVersion { get; set; }
}

/// <summary>
/// One day's (or one job's) work of a rented machine under a usage-billed agreement: what was measured in the
/// agreement's pricing method, at the rate frozen when it was recorded, and the amount computed by the server.
/// </summary>
internal sealed class EquipmentUsage : IReviewedRecord
{
    public int Id { get; set; }

    public int AgreementId { get; set; }
    public EquipmentRentalAgreement Agreement { get; set; } = null!;

    /// <summary>Copied from the agreement so statements filter without joins: never different from it.</summary>
    public int ProjectId { get; set; }
    public int EquipmentId { get; set; }
    public int OwnerId { get; set; }

    public DateOnly WorkDate { get; set; }

    public string? OperatorName { get; set; }

    /// <summary>The agreement's method when recorded.</summary>
    public PricingMethod Method { get; set; }

    /// <summary>Days, half-days, trips or custom units (not for Hour or Fixed).</summary>
    public decimal? Quantity { get; set; }

    /// <summary>Hourly work only: the duration as hours and minutes (exact).</summary>
    public int? Hours { get; set; }
    public int? Minutes { get; set; }

    /// <summary>Optional hour-meter (or odometer) readings: information, never the billed quantity.</summary>
    public decimal? MeterStart { get; set; }
    public decimal? MeterEnd { get; set; }

    /// <summary>The rate applied, copied from the agreement when recorded (frozen).</summary>
    public decimal Rate { get; set; }

    /// <summary>
    /// Stage 2 (owner request 2026-12-14): the Price Control item the rate is priced by ("Excavator daily rate", per
    /// Day). Required on new operations; null on operations recorded before the price stage.
    /// </summary>
    public int? PriceItemId { get; set; }

    /// <summary>How the rate compared with the item's approved range when recorded (WithinRange, BelowRange, AboveRange, NoReference).</summary>
    public string? PriceCheck { get; set; }

    /// <summary>The newest price case opened for this operation's rate (a price-change proposal), if any.</summary>
    public int? PriceExceptionId { get; set; }

    /// <summary>Why the engineer proposes a rate outside the approved price (kept on the case too).</summary>
    public string? PriceReason { get; set; }

    /// <summary>Computed by <see cref="UsagePricing.Amount"/>.</summary>
    public decimal Amount { get; set; }

    public string? Notes { get; set; }

    public RecordStatus Status { get; set; } = RecordStatus.Recorded;

    public Guid IdempotencyKey { get; set; }

    public DateTime RecordedAt { get; set; }
    public int RecordedBy { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public DateTime? ReversedAt { get; set; }
    public int? ReversedBy { get; set; }
    public string? ReverseReason { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Fuel put into a rented machine. Litres are always consumption; money follows <see cref="FuelRules.PostingOf"/>:
/// included in the rate or paid by another party → no money; owner-billed → a charge on the owner's statement (needs
/// approval like usage); company-paid → an equipment cost (<see cref="EquipmentCostId"/>) in the cost workflow.
/// </summary>
internal sealed class EquipmentFuelRecord : IReviewedRecord
{
    public int Id { get; set; }

    public int AgreementId { get; set; }
    public EquipmentRentalAgreement Agreement { get; set; } = null!;

    public int ProjectId { get; set; }
    public int EquipmentId { get; set; }
    public int OwnerId { get; set; }

    public DateOnly FuelDate { get; set; }

    public decimal Liters { get; set; }

    /// <summary>Required when the fuel creates money; optional for consumption only.</summary>
    public decimal? PricePerLiter { get; set; }

    /// <summary>Round(litres × price), or null when no price was given.</summary>
    public decimal? Amount { get; set; }

    /// <summary>Who handed the fuel over (a station, the owner's driver…), as typed.</summary>
    public string? SuppliedBy { get; set; }

    public FuelPaidBy PaidBy { get; set; }

    public bool IncludedInRate { get; set; }

    /// <summary>Set by the server from <see cref="PaidBy"/> and <see cref="IncludedInRate"/>.</summary>
    public FuelPosting Posting { get; set; }

    /// <summary>Company-paid fuel: the equipment cost written with it (type Fuel), reviewed and paid as every cost.</summary>
    public int? EquipmentCostId { get; set; }

    public string? Notes { get; set; }

    /// <summary>Owner-billed fuel is reviewed like usage. Other postings are Approved at once (no owner money).</summary>
    public RecordStatus Status { get; set; } = RecordStatus.Recorded;

    public Guid IdempotencyKey { get; set; }

    public DateTime RecordedAt { get; set; }
    public int RecordedBy { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public DateTime? ReversedAt { get; set; }
    public int? ReversedBy { get; set; }
    public string? ReverseReason { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// An amount taken off what an owner is owed on one agreement (breakdown, poor work, fuel the company advanced…). The
/// gross stays as it was; net = gross − approved deductions. At most what is still owed on the agreement, unless an
/// active Executive authorises more (<see cref="OverAuthorized"/>).
/// </summary>
internal sealed class EquipmentDeduction : IReviewedRecord
{
    public int Id { get; set; }

    public int AgreementId { get; set; }
    public EquipmentRentalAgreement Agreement { get; set; } = null!;

    public int ProjectId { get; set; }
    public int EquipmentId { get; set; }
    public int OwnerId { get; set; }

    public DateOnly DeductionDate { get; set; }

    public decimal Amount { get; set; }

    public string Reason { get; set; } = "";

    public string? Notes { get; set; }

    /// <summary>True when an Executive deducted more than was still owed (authorised adjustment).</summary>
    public bool OverAuthorized { get; set; }

    public RecordStatus Status { get; set; } = RecordStatus.Recorded;

    public Guid IdempotencyKey { get; set; }

    public DateTime RecordedAt { get; set; }
    public int RecordedBy { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public DateTime? ReversedAt { get; set; }
    public int? ReversedBy { get; set; }
    public string? ReverseReason { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Money paid to an owner, written only when its Finance payment request is paid (<c>EquipmentOwnerPaymentSource</c>),
/// so a request never counts as paid. One payment may cover several agreements (<see cref="Allocations"/>). A wrong
/// payment is voided (the Finance ledger is reversed), never edited or deleted.
/// </summary>
internal sealed class EquipmentOwnerPayment
{
    public int Id { get; set; }

    public int OwnerId { get; set; }

    /// <summary>The Finance payment request that paid it (one payment per request).</summary>
    public int PaymentRequestId { get; set; }

    public DateOnly PaidOn { get; set; }

    public decimal Amount { get; set; }

    public string Method { get; set; } = "";

    public string? Reference { get; set; }

    public DateTime RecordedAt { get; set; }

    /// <summary>Who asked for the payment.</summary>
    public int RequestedBy { get; set; }

    /// <summary>Who confirmed the money left (the Finance step).</summary>
    public int ConfirmedBy { get; set; }

    public DateTime? VoidedAt { get; set; }
    public int? VoidedBy { get; set; }
    public string? VoidReason { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<EquipmentOwnerPaymentAllocation> Allocations { get; } = [];
}

/// <summary>The part of an owner payment that settles one agreement.</summary>
internal sealed class EquipmentOwnerPaymentAllocation
{
    public int Id { get; set; }

    public int PaymentId { get; set; }
    public EquipmentOwnerPayment Payment { get; set; } = null!;

    public int AgreementId { get; set; }
    public int ProjectId { get; set; }

    public decimal Amount { get; set; }
}

/// <summary>An additional charge line of a usage-billed agreement. Stored by name.</summary>
internal enum ChargeType
{
    Transport,
    Mobilisation,
    Demobilisation,
    Damage,
    Other,
}
