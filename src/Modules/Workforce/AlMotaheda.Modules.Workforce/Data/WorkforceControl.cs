using AlMotaheda.BuildingBlocks.Domain;

namespace AlMotaheda.Modules.Workforce.Data;

/// <summary>
/// One agreed daily rate of a worker, from a day on: the worker's own rate (<see cref="ProjectId"/> <c>null</c>) or
/// the rate on one project. Insert-only: a new agreement is a new row, so the rate of every past day stays what was
/// agreed then, and changing a rate never rewrites a submitted, approved or paid day (03-workforce.md §3).
/// </summary>
internal sealed class WorkerRate
{
    public int Id { get; set; }

    public int WorkerId { get; set; }
    public Worker Worker { get; set; } = null!;

    /// <summary>The project the rate is for (<c>projects.Project</c>, by hand in the migration), or <c>null</c> for the worker's own rate.</summary>
    public int? ProjectId { get; set; }

    public decimal DailyRate { get; set; }

    /// <summary>The first work day the rate applies to.</summary>
    public DateOnly EffectiveFrom { get; set; }

    public string? Reason { get; set; }

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
}

/// <summary>
/// One alert to one person that a worker was added to the company list (the Executives). Saved with the worker; the
/// Platform outbox turns it into a notification after the commit, so a rolled-back registration tells nobody.
/// </summary>
internal sealed class WorkerAlert
{
    public int Id { get; set; }

    public int WorkerId { get; set; }
    public Worker Worker { get; set; } = null!;

    /// <summary>The project the worker was registered for, when there was one.</summary>
    public int? ProjectId { get; set; }

    public int RecipientUserId { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>One alert to one reviewer that a labor sheet was submitted (the project's managers and the Executives, never the recorder).</summary>
internal sealed class SheetAlert
{
    public int Id { get; set; }

    public int SheetId { get; set; }
    public DailySheet Sheet { get; set; } = null!;

    public int ProjectId { get; set; }

    public int RecipientUserId { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// A correction of an approved labor line: what the day really was (days, overtime, rate, allowances, deductions),
/// with the reason. Asked by the recorder or a workers editor, decided by a workers approver who did not ask for it.
/// </summary>
/// <remarks>
/// The line's figures before and after are kept here, so the approved values are never lost. Only an approved
/// correction changes the line (and its item amounts), in one transaction under the project lock; payments are never
/// touched, and a correction that would leave the line below what is already paid or held for payment is refused.
/// </remarks>
internal sealed class LineCorrection
{
    public int Id { get; set; }

    public int LineId { get; set; }
    public AttendanceLine Line { get; set; } = null!;

    public int ProjectId { get; set; }

    public string Reason { get; set; } = "";

    public decimal BeforeDays { get; set; }
    public decimal BeforeOvertimeHours { get; set; }
    public decimal BeforeDailyRate { get; set; }
    public decimal BeforeAllowances { get; set; }
    public decimal BeforeDeductions { get; set; }
    public decimal BeforeNet { get; set; }

    public decimal Days { get; set; }
    public decimal OvertimeHours { get; set; }
    public decimal DailyRate { get; set; }
    public decimal BaseAmount { get; set; }
    public decimal OvertimeAmount { get; set; }
    public decimal Allowances { get; set; }
    public decimal Deductions { get; set; }
    public decimal Net { get; set; }

    private CorrectionStatus _status = CorrectionStatus.Pending;

    public CorrectionStatus Status { get => _status; init => _status = value; }

    public int RequestedBy { get; set; }
    public DateTime RequestedAt { get; set; }

    public int? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }

    public byte[] RowVersion { get; set; } = [];

    private static readonly StatusFlow<CorrectionStatus> Flow = new(
        (CorrectionStatus.Pending, CorrectionStatus.Approved),
        (CorrectionStatus.Pending, CorrectionStatus.Rejected));

    public void Review(CorrectionStatus outcome, int reviewerId, DateTime now, string? note)
    {
        _status = Flow.Move(_status, outcome);
        ReviewedBy = reviewerId;
        ReviewedAt = now;
        ReviewNote = note;
    }
}

/// <summary>Stored by name.</summary>
internal enum CorrectionStatus
{
    Pending,
    Approved,
    Rejected,
}

/// <summary>One alert to one reviewer that a correction of an approved labor line is waiting.</summary>
internal sealed class CorrectionAlert
{
    public int Id { get; set; }

    public int CorrectionId { get; set; }
    public LineCorrection Correction { get; set; } = null!;

    public int ProjectId { get; set; }

    public int RecipientUserId { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// The comparable form of a phone number, for spotting the same person twice: digits only, the Egyptian country code
/// written as the national leading 0 (<c>+20 100…</c>, <c>0020 100…</c> and <c>0100…</c> are one key).
/// </summary>
internal static class PhoneKeys
{
    public const int MaxLength = 20;

    public static string? Of(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("0020", StringComparison.Ordinal))
        {
            digits = "0" + digits[4..];
        }
        else if (digits.StartsWith("20", StringComparison.Ordinal) && digits.Length == 12)
        {
            digits = "0" + digits[2..];
        }

        return digits.Length == 0 ? null : digits.Length > MaxLength ? digits[..MaxLength] : digits;
    }
}
