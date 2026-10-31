using AlMotaheda.BuildingBlocks.Domain;

namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// A request for a machine on a project, made by someone who may not assign or rent machines himself (a site
/// engineer: equipment Create, never Edit or Approve), and decided by someone else with equipment Approve
/// (docs/project-workspace/16-project-equipment.md, section 8). Three kinds:
/// <list type="bullet">
///   <item><see cref="EquipmentRequestKind.CompanyEquipment"/>: a company machine already in the register;</item>
///   <item><see cref="EquipmentRequestKind.NewCompanyEquipment"/>: a company machine not yet in the register, registered
///   on approval (the approver gives its asset number), never before;</item>
///   <item><see cref="EquipmentRequestKind.Rental"/>: a machine hired from a lessor, at a rate compared with Price Control
///   when the request is made and again when it is approved.</item>
/// </list>
/// A request is never a stay, an agreement or a cost: approving it (and, for a later start, starting it) creates them
/// through the same code as the direct actions, so the register, the stays, the agreements and the costs keep one
/// owner each. A rejected, returned or cancelled request creates nothing.
/// </summary>
internal sealed class EquipmentRequest
{
    public int Id { get; set; }

    /// <summary><c>ER-000123</c>, computed by the database from the id.</summary>
    public string Number { get; private set; } = "";

    /// <summary>The project (<c>projects.Project</c>). A plain id: the Projects module owns the table.</summary>
    public int ProjectId { get; set; }

    /// <summary>The work item the machine will work for (<c>projects.ProjectItem</c> of <see cref="ProjectId"/>, composite key).</summary>
    public int ProjectItemId { get; set; }

    public EquipmentRequestKind Kind { get; set; }

    /// <summary>The machine of the register: a company machine, or a rented machine already registered. Empty for a new one.</summary>
    public int? EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }

    /// <summary>The new machine's description (a new company machine, or a rented machine not yet in the register).</summary>
    public string? NameAr { get; set; }
    public string? NameEn { get; set; }
    public EquipmentCategory? Category { get; set; }
    public string? TypeName { get; set; }
    public string? SerialNo { get; set; }

    /// <summary>When the machine is needed on site, and (when known) when it should leave.</summary>
    public DateOnly StartDate { get; set; }
    public TimeOnly? StartTime { get; set; }
    public DateOnly? ExpectedEndDate { get; set; }
    public TimeOnly? ExpectedEndTime { get; set; }

    public int? ResponsibleUserId { get; set; }
    public string? OperatorName { get; set; }

    /// <summary>Rental terms (only <see cref="EquipmentRequestKind.Rental"/>): the lessor, the basis, the quoted rate, the billable quantity.</summary>
    public int? SupplierId { get; set; }
    public string? ContractNo { get; set; }
    public RateBasis? RateBasis { get; set; }
    public decimal? Rate { get; set; }
    public decimal? AgreedQuantity { get; set; }

    /// <summary>Round(<see cref="AgreedQuantity"/> × <see cref="Rate"/>): what the rental would commit. Set by the server.</summary>
    public decimal? EstimatedAmount { get; set; }

    /// <summary>
    /// The Price Control comparison of the quoted rate, as made at the last submission (per hour, day or month, never
    /// converted): the item, the verdict, the highest reference price and the open Executive case, if one was needed.
    /// </summary>
    public int? PriceItemId { get; set; }
    public string? PriceCheck { get; set; }
    public decimal? ReferenceMaxPrice { get; set; }
    public string? PriceJustification { get; set; }
    public int? PriceExceptionId { get; set; }

    /// <summary>
    /// The fuel the requester expects the machine to use, in EGP: an estimate, never a cost. The actual fuel is the
    /// approved fuel costs of the stay (<see cref="EquipmentCost"/>), recorded when known.
    /// </summary>
    public decimal? EstimatedFuelCost { get; set; }

    /// <summary>
    /// How a rental is paid: on the lessor's account (Credit, the default: the agreement's invoices are paid through
    /// payment requests) or from the requester's project custody (Custody: the approval holds the rental total in it).
    /// </summary>
    public RequestFunding Funding { get; set; } = RequestFunding.Credit;

    public string? Notes { get; set; }

    private EquipmentRequestStatus _status = EquipmentRequestStatus.Submitted;

    /// <summary>Set when created; afterwards only the methods below change it.</summary>
    public EquipmentRequestStatus Status { get => _status; init => _status = value; }

    /// <summary>Increases on every resubmission after a return.</summary>
    public int Round { get; set; } = 1;

    public DateTime RequestedAt { get; set; }
    public int RequestedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>What the approval created: the machine (a newly registered one, or the requested one), its stay and, for a rental, the agreement.</summary>
    /// <summary>The asset number the approver gave a new machine, when the request was approved to start later.</summary>
    public string? ApprovedAssetNo { get; set; }

    public int? ResultEquipmentId { get; set; }
    public int? ResultAssignmentId { get; set; }
    public int? ResultAgreementId { get; set; }
    public DateTime? StartedAt { get; set; }
    public int? StartedBy { get; set; }

    public Guid IdempotencyKey { get; set; }

    public byte[] RowVersion { get; set; } = [];

    private static readonly StatusFlow<EquipmentRequestStatus> Flow = new(
        (EquipmentRequestStatus.Submitted, EquipmentRequestStatus.Approved),
        (EquipmentRequestStatus.Submitted, EquipmentRequestStatus.Started),
        (EquipmentRequestStatus.Submitted, EquipmentRequestStatus.Returned),
        (EquipmentRequestStatus.Submitted, EquipmentRequestStatus.Rejected),
        (EquipmentRequestStatus.Submitted, EquipmentRequestStatus.Cancelled),
        (EquipmentRequestStatus.Returned, EquipmentRequestStatus.Submitted),
        (EquipmentRequestStatus.Returned, EquipmentRequestStatus.Cancelled),
        (EquipmentRequestStatus.Approved, EquipmentRequestStatus.Started),
        (EquipmentRequestStatus.Approved, EquipmentRequestStatus.Cancelled));

    public bool CanMoveTo(EquipmentRequestStatus target) => Flow.Allows(_status, target);

    /// <summary>Waiting for a decision.</summary>
    public bool IsOpen => _status is EquipmentRequestStatus.Submitted;

    public void Decide(EquipmentRequestStatus outcome, int userId, DateTime now, string? note)
    {
        _status = Flow.Move(_status, outcome);
        DecidedAt = now;
        DecidedBy = userId;
        DecisionNote = note;
        UpdatedAt = now;
    }

    /// <summary>The approval (or a later start) created the stay and, for a rental, the agreement.</summary>
    public void MarkStarted(int userId, DateTime now, int equipmentId, int assignmentId, int? agreementId)
    {
        _status = Flow.Move(_status, EquipmentRequestStatus.Started);
        ResultEquipmentId = equipmentId;
        ResultAssignmentId = assignmentId;
        ResultAgreementId = agreementId;
        StartedAt = now;
        StartedBy = userId;
        UpdatedAt = now;
    }

    public void Resubmit(DateTime now)
    {
        _status = Flow.Move(_status, EquipmentRequestStatus.Submitted);
        Round++;
        DecidedAt = null;
        DecidedBy = null;
        DecisionNote = null;
        UpdatedAt = now;
    }

    public void Cancel(DateTime now, string? note)
    {
        _status = Flow.Move(_status, EquipmentRequestStatus.Cancelled);
        DecisionNote = note ?? DecisionNote;
        UpdatedAt = now;
    }
}

/// <summary>Stored by name.</summary>
/// <summary>Stored by name.</summary>
internal enum RequestFunding
{
    Credit,
    Custody,
}

internal enum EquipmentRequestKind
{
    CompanyEquipment,
    NewCompanyEquipment,
    Rental,
}

/// <summary>Stored by name.</summary>
internal enum EquipmentRequestStatus
{
    /// <summary>Waiting for a decision (equipment Approve, never the requester).</summary>
    Submitted,

    /// <summary>Sent back to the requester for correction; resubmitted as the same request.</summary>
    Returned,

    /// <summary>Approved for a start date still to come: nothing is on the project yet.</summary>
    Approved,

    /// <summary>Approved and done: the machine is on the project (and rented, for a rental).</summary>
    Started,

    /// <summary>Final; nothing was created.</summary>
    Rejected,

    /// <summary>Withdrawn by the requester (or an approved request whose start was dropped); nothing was created.</summary>
    Cancelled,
}
