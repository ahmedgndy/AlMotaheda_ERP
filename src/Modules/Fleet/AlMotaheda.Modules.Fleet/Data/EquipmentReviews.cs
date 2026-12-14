namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// Where a rented machine's registration (stage 1) stands. Stored by name. Machines that existed before the
/// three-stage review are Approved (owner requests, 2026-12-14).
/// </summary>
internal enum StageStatus
{
    /// <summary>Reviewed and accepted, or made by an active Executive (counts at once, owner decision 2026-12-12).</summary>
    Approved,

    /// <summary>Submitted and waiting for its reviewer.</summary>
    Pending,

    /// <summary>Refused with a reason. The submitter may correct it and submit again.</summary>
    Rejected,

    /// <summary>Sent back to the submitter with comments; nothing is lost and it is submitted again when fixed.</summary>
    CorrectionRequested,
}

/// <summary>The three review stages, in order, and the records that share the third (financial) stage.</summary>
internal enum ReviewStage
{
    /// <summary>Stage 1: the machine and its owner (equipment Approve, never the submitter).</summary>
    Registration,

    /// <summary>
    /// Stage 2: the price of one operation (its rate against the Price Control item). Decided in the Price Control
    /// Center, which keeps its own history; named here for "an earlier stage is pending" and the review queue.
    /// </summary>
    Price,

    /// <summary>Stage 3: one usage record (financial).</summary>
    Usage,

    /// <summary>Stage 3: an owner-billed fuel record (financial).</summary>
    Fuel,

    /// <summary>Stage 3: a deduction from what the owner is owed (financial).</summary>
    Deduction,

    /// <summary>Stage 3: an extra charge added after the agreement (transport, mobilisation…) (financial).</summary>
    Charge,
}

/// <summary>What happened in one step of a review. Stored by name.</summary>
internal enum ReviewAction
{
    Submitted,
    Resubmitted,
    Approved,

    /// <summary>Made by an active Executive: approved with its submission (owner decision 2026-12-12).</summary>
    ApprovedAtOnce,
    Rejected,
    CorrectionRequested,

    /// <summary>A material change to approved information sent it back to review.</summary>
    Reopened,

    /// <summary>An approved record was reversed with a reason (it stops counting).</summary>
    Reversed,
}

/// <summary>
/// One step of a review: who did what, in which role, when, with which comment. Append-only: the history of every
/// submission and decision of the three stages, read by the review screens and the approval history.
/// </summary>
internal sealed class EquipmentReviewEntry
{
    public long Id { get; set; }

    public ReviewStage Stage { get; set; }

    /// <summary>The machine (registration) or the record (usage, fuel, deduction, charge).</summary>
    public int SubjectId { get; set; }

    public int EquipmentId { get; set; }

    /// <summary>The agreement, for every stage but a registration made from the registry.</summary>
    public int? AgreementId { get; set; }

    public int? ProjectId { get; set; }

    public ReviewAction Action { get; set; }

    public int UserId { get; set; }

    /// <summary>The actor's role code when acting (token role), for the audit's "approved by (role)".</summary>
    public string Role { get; set; } = "";

    public DateTime At { get; set; }

    public string? Comment { get; set; }
}
