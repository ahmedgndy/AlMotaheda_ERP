using AlMotaheda.BuildingBlocks.Domain;

namespace AlMotaheda.Modules.Projects.Data;

/// <summary>
/// The client contract of a project (one row per project, created on its first save): who funds and supervises the
/// work, the assignment order (أمر الإسناد) and its value, the contract date, the duration and the site handover.
/// The contract number stays on <see cref="Project.ContractNo"/>, so it has one home.
/// </summary>
/// <remarks>
/// Only an Executive or a holder of income Edit writes it directly; anyone else files a
/// <see cref="ContractChangeRequest"/>. Extensions of the duration are their own records
/// (<see cref="ProjectExtension"/>), never an edit of <see cref="DurationDays"/>. Every change is in the audit trail.
/// The value is the reference the client certificates are measured against (<c>docs/project-workspace/18-module-audit.md</c>).
/// </remarks>
internal sealed class ProjectContract
{
    public int ProjectId { get; set; }

    /// <summary>جهة التمويل, as typed (there is no table of funders).</summary>
    public string? FundingSource { get; set; }

    /// <summary>جهة الإشراف, as typed.</summary>
    public string? SupervisingAuthority { get; set; }

    public string? AwardOrderNo { get; set; }
    public DateOnly? AwardOrderDate { get; set; }

    /// <summary>The value of the assignment order: the contract value certificates are counted against. See money (income F) only.</summary>
    public decimal? AwardOrderValue { get; set; }

    public DateOnly? ContractDate { get; set; }

    /// <summary>The contract duration in calendar days, from the site handover. Extensions are added on top, never written here.</summary>
    public int? DurationDays { get; set; }

    /// <summary>تاريخ استلام الموقع: the day the contract duration starts.</summary>
    public DateOnly? SiteHandoverDate { get; set; }

    public DateTime UpdatedAt { get; set; }
    public int UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// An extension of the contract duration (مدة إضافية): days and the reason, requested by the project's manager or a
/// holder of income Edit, decided by an Executive who did not ask for it. Approved extensions are added to the
/// planned completion date; a rejected one stays as history. Never edited or deleted.
/// </summary>
internal sealed class ProjectExtension
{
    public int Id { get; set; }
    public int ProjectId { get; set; }

    public int Days { get; set; }
    public string Reason { get; set; } = "";

    /// <summary>The client's or the supervisor's letter granting it, if there is one.</summary>
    public string? Reference { get; set; }

    private DecisionStatus _status = DecisionStatus.Requested;

    public DecisionStatus Status { get => _status; init => _status = value; }

    public DateTime RequestedAt { get; set; }
    public int RequestedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public void Decide(DecisionStatus outcome, int deciderId, DateTime now, string? note)
    {
        _status = DecisionFlow.Flow.Move(_status, outcome);
        DecidedAt = now;
        DecidedBy = deciderId;
        DecisionNote = note;
    }
}

/// <summary>
/// A change of the contract terms asked for by someone who may not edit them: the whole proposed set of terms and the
/// reason. An Executive (never the requester) approves, which writes the terms, or rejects. One open per project.
/// </summary>
internal sealed class ContractChangeRequest
{
    public int Id { get; set; }
    public int ProjectId { get; set; }

    public string? FundingSource { get; set; }
    public string? SupervisingAuthority { get; set; }
    public string? AwardOrderNo { get; set; }
    public DateOnly? AwardOrderDate { get; set; }
    public decimal? AwardOrderValue { get; set; }
    public DateOnly? ContractDate { get; set; }
    public int? DurationDays { get; set; }
    public DateOnly? SiteHandoverDate { get; set; }

    public string Reason { get; set; } = "";

    private DecisionStatus _status = DecisionStatus.Requested;

    public DecisionStatus Status { get => _status; init => _status = value; }

    public DateTime RequestedAt { get; set; }
    public int RequestedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public void Decide(DecisionStatus outcome, int deciderId, DateTime now, string? note)
    {
        _status = DecisionFlow.Flow.Move(_status, outcome);
        DecidedAt = now;
        DecidedBy = deciderId;
        DecisionNote = note;
    }
}

/// <summary>Requested, then decided once. Stored by name.</summary>
internal enum DecisionStatus
{
    Requested,
    Approved,
    Rejected,
}

internal static class DecisionFlow
{
    public static readonly StatusFlow<DecisionStatus> Flow = new(
        (DecisionStatus.Requested, DecisionStatus.Approved),
        (DecisionStatus.Requested, DecisionStatus.Rejected));
}

/// <summary>
/// A client payment certificate (مستخلص): the value of the work the client certifies for one period, numbered per
/// project. Recorded by a holder of income Create, reviewed by a holder of income Approve who did not record it.
/// Approved certificates are summed against the contract value; going over it is flagged, never clamped or refused.
/// The evidence is archive documents linked to it (<c>ClientCertificate</c>); the review history is
/// <see cref="ClientCertificateEvent"/>.
/// </summary>
internal sealed class ClientCertificate
{
    public int Id { get; set; }
    public int ProjectId { get; set; }

    /// <summary>1, 2, 3… per project, in the order recorded. Unique per project.</summary>
    public int Number { get; set; }

    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }

    /// <summary>The gross value certified for this period (not cumulative).</summary>
    public decimal Amount { get; set; }

    /// <summary>
    /// What the client holds back from the gross (retention, advance recovery, taxes, penalties…), never above it.
    /// The net (gross minus deductions) is what the client owes for the certificate; it is never stored.
    /// </summary>
    public decimal Deductions { get; set; }

    /// <summary>The date on the signed certificate; optional (the period alone is enough).</summary>
    public DateOnly? CertificateDate { get; set; }

    /// <summary>What the certificate covers, in words.</summary>
    public string? Description { get; set; }

    /// <summary>The client's or supervisor's reference on the signed certificate.</summary>
    public string? ClientReference { get; set; }

    public string? Notes { get; set; }

    private CertificateStatus _status = CertificateStatus.Submitted;

    /// <summary>Set when created; afterwards only <see cref="Move"/> changes it.</summary>
    public CertificateStatus Status { get => _status; init => _status = value; }

    public DateTime SubmittedAt { get; set; }
    public int SubmittedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public int? DecidedBy { get; set; }

    /// <summary>Makes an idempotent retry of the create return the first certificate.</summary>
    public Guid? IdempotencyKey { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<ClientCertificateEvent> Events { get; } = [];

    /// <summary>
    /// Draft → Submitted (sent for review); Submitted → Approved | Returned | Rejected; Returned → Submitted (corrected
    /// and sent again). A draft is edited freely by income Create and counts nowhere.
    /// </summary>
    private static readonly StatusFlow<CertificateStatus> Flow = new(
        (CertificateStatus.Draft, CertificateStatus.Submitted),
        (CertificateStatus.Submitted, CertificateStatus.Approved),
        (CertificateStatus.Submitted, CertificateStatus.Returned),
        (CertificateStatus.Submitted, CertificateStatus.Rejected),
        (CertificateStatus.Returned, CertificateStatus.Submitted));

    public void Move(CertificateStatus next) => _status = Flow.Move(_status, next);
}

/// <summary>Stored by name.</summary>
internal enum CertificateStatus
{
    Submitted,
    Draft,
    Approved,
    Returned,
    Rejected,
}

/// <summary>One step in a certificate's history: who did what, when, with the amount at that moment. Insert only.</summary>
internal sealed class ClientCertificateEvent
{
    public int Id { get; set; }
    public int CertificateId { get; set; }

    public CertificateAction Action { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }

    public DateTime At { get; set; }
    public int By { get; set; }
}

/// <summary>Stored by name.</summary>
internal enum CertificateAction
{
    Submitted,
    Drafted,
    Edited,
    Resubmitted,
    Approved,
    Returned,
    Rejected,
}
