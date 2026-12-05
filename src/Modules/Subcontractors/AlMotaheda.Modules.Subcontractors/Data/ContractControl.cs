using AlMotaheda.BuildingBlocks.Domain;

namespace AlMotaheda.Modules.Subcontractors.Data;

/// <summary>
/// Where a contract stands in its own review (docs/project-workspace/17-engineer-workspace.md). Stored by name.
/// </summary>
internal enum ContractReview
{
    /// <summary>Made before contracts were reviewed (or with <c>Subcontractors:ContractReview</c> = Off).</summary>
    NotRequired,

    /// <summary>Being written: its terms and lines can still change. No work, no payment.</summary>
    Draft,

    /// <summary>Waiting for someone else with subcontractors Approve. Nothing changes until the decision.</summary>
    Submitted,

    /// <summary>Sent back with a note: the author fixes it and submits again.</summary>
    Returned,

    /// <summary>Signed off: the terms and lines are frozen; changes only through an Executive-approved amendment.</summary>
    Approved,
}

/// <summary>The contract review rules, with no database access.</summary>
internal static class ContractReviews
{
    private static readonly StatusFlow<ContractReview> Flow = new(
        (ContractReview.Draft, ContractReview.Submitted),
        (ContractReview.Returned, ContractReview.Submitted),
        (ContractReview.Submitted, ContractReview.Approved),
        (ContractReview.Submitted, ContractReview.Returned));

    public static ContractReview Move(ContractReview from, ContractReview to) => Flow.Move(from, to);

    /// <summary>
    /// Terms and lines are frozen: an approved contract, and, while review is required, a contract made before review
    /// existed (it is treated as signed).
    /// </summary>
    public static bool IsLocked(ContractReview review, bool reviewRequired) =>
        review == ContractReview.Approved || (reviewRequired && review == ContractReview.NotRequired);

    /// <summary>Work, payments, variations and amendments need a signed contract.</summary>
    public static bool IsSigned(ContractReview review) => review is ContractReview.Approved or ContractReview.NotRequired;

    /// <summary>The author may still edit it.</summary>
    public static bool IsEditable(ContractReview review, bool reviewRequired) => !IsLocked(review, reviewRequired) && review != ContractReview.Submitted;
}

/// <summary>
/// A change request on a signed contract ("ملحق عقد"): a value change, a new end date or scope, changed or new lines.
/// It changes nothing until an active Executive other than its requester approves it; then it is applied in one
/// transaction and a new <see cref="ContractVersion"/> keeps the result. A decided amendment never changes.
/// </summary>
internal sealed class ContractAmendment
{
    public int Id { get; set; }

    public int ContractId { get; set; }
    public SubContract Contract { get; set; } = null!;

    /// <summary>The contract's project, copied for the audit trail and the alerts.</summary>
    public int ProjectId { get; set; }

    /// <summary>Signed value added (positive) or removed (negative); <c>null</c> = the value stays.</summary>
    public decimal? ValueChange { get; set; }

    public DateOnly? NewEndDate { get; set; }
    public string? NewScope { get; set; }

    public required string Reason { get; set; }
    public string? Reference { get; set; }

    private AmendmentStatus _status = AmendmentStatus.Pending;

    public AmendmentStatus Status { get => _status; init => _status = value; }

    public DateTime RequestedAt { get; set; }
    public int RequestedBy { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>The approved variation the value change became (the one rule for the contract's value).</summary>
    public int? VariationId { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<ContractAmendmentLine> Lines { get; } = [];

    private static readonly StatusFlow<AmendmentStatus> Flow = new(
        (AmendmentStatus.Pending, AmendmentStatus.Approved),
        (AmendmentStatus.Pending, AmendmentStatus.Rejected));

    public void Decide(AmendmentStatus outcome, int deciderId, DateTime now, string? note)
    {
        _status = Flow.Move(_status, outcome);
        DecidedAt = now;
        DecidedBy = deciderId;
        DecisionNote = note;
    }
}

internal enum AmendmentStatus
{
    Pending,
    Approved,
    Rejected,
}

/// <summary>One line an amendment changes (<see cref="ContractItemId"/> set) or adds (<c>null</c>).</summary>
internal sealed class ContractAmendmentLine
{
    public int Id { get; set; }

    public int AmendmentId { get; set; }
    public ContractAmendment Amendment { get; set; } = null!;

    public int? ContractItemId { get; set; }

    /// <summary>For a new line: its name, work type, unit and project item. Ignored for a changed line.</summary>
    public string? Name { get; set; }
    public string? WorkType { get; set; }
    public string? Unit { get; set; }
    public int? ProjectItemId { get; set; }

    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }

    /// <summary>The contract item the line became, set when the amendment is approved.</summary>
    public int? ResultItemId { get; set; }
}

/// <summary>
/// The terms and lines of a contract at one moment, kept whole (JSON) and never changed: version 1 is the contract
/// as it was approved, every approved amendment adds the next one. The original stays readable after any change.
/// </summary>
internal sealed class ContractVersion
{
    public int Id { get; set; }

    public int ContractId { get; set; }
    public int ProjectId { get; set; }

    public int VersionNo { get; set; }

    /// <summary>The amendment that made this version; <c>null</c> for the approved original.</summary>
    public int? AmendmentId { get; set; }

    /// <summary>Signed value + approved variations when the version was made.</summary>
    public decimal EffectiveValue { get; set; }

    public required string Snapshot { get; set; }

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
}

/// <summary>
/// Cash a site engineer already paid a subcontractor out of their project custody, waiting for a custody reviewer
/// (custody Approve, neither the recorder nor the holder). The custody outflow is held at once; a confirmation writes
/// the <see cref="SubPayment"/> and posts the outflow, once; a rejection releases it.
/// </summary>
internal sealed class SubCashPayment
{
    public int Id { get; set; }

    public int ContractId { get; set; }
    public SubContract Contract { get; set; } = null!;

    public int ProjectId { get; set; }

    /// <summary>Whose custody the cash came from (an active member of the project).</summary>
    public int HolderUserId { get; set; }

    public decimal Amount { get; set; }
    public DateOnly PaidOn { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }

    public Guid IdempotencyKey { get; set; }

    /// <summary>The work this cash pays, as chosen by the payer (JSON, <c>WorkAllocations</c>); <c>null</c>: oldest first.</summary>
    public string? Allocations { get; set; }

    private CashPaymentStatus _status = CashPaymentStatus.Pending;

    public CashPaymentStatus Status { get => _status; init => _status = value; }

    public DateTime RecordedAt { get; set; }
    public int RecordedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }
    public int? ReviewedBy { get; set; }
    public string? ReviewNote { get; set; }

    /// <summary>The payment written when it was confirmed.</summary>
    public int? PaymentId { get; set; }

    public byte[] RowVersion { get; set; } = [];

    private static readonly StatusFlow<CashPaymentStatus> Flow = new(
        (CashPaymentStatus.Pending, CashPaymentStatus.Confirmed),
        (CashPaymentStatus.Pending, CashPaymentStatus.Rejected));

    public void Review(CashPaymentStatus outcome, int reviewerId, DateTime now, string? note)
    {
        _status = Flow.Move(_status, outcome);
        ReviewedAt = now;
        ReviewedBy = reviewerId;
        ReviewNote = note;
    }
}

internal enum CashPaymentStatus
{
    Pending,
    Confirmed,
    Rejected,
}

/// <summary>
/// One person told that something of a project's subcontracts waits for them (Platform's notification rules read
/// these rows). One row per record, stage and recipient, so a retry never tells anyone twice.
/// </summary>
internal sealed class SubcontractAlert
{
    public int Id { get; set; }

    public int ProjectId { get; set; }
    public int ContractId { get; set; }

    /// <summary>The contract, amendment or cash payment the alert is about.</summary>
    public int RecordId { get; set; }

    public int RecipientUserId { get; set; }

    /// <summary>One of <see cref="SubcontractAlertStages"/>.</summary>
    public string Stage { get; set; } = "";

    /// <summary>1 for the first submission; a contract submitted again after a return tells its reviewers again.</summary>
    public int Round { get; set; } = 1;

    public DateTime CreatedAt { get; set; }
}

internal static class SubcontractAlertStages
{
    public const string ContractSubmitted = "ContractSubmitted";
    public const string AmendmentRequested = "AmendmentRequested";
    public const string CashPaymentRecorded = "CashPaymentRecorded";

    /// <summary>The author hears the review of their contract (its status column is the work status, not the review).</summary>
    public const string ContractApproved = "ContractApproved";
    public const string ContractReturned = "ContractReturned";

    public static IReadOnlyList<string> All { get; } = [ContractSubmitted, AmendmentRequested, CashPaymentRecorded, ContractApproved, ContractReturned];
}
