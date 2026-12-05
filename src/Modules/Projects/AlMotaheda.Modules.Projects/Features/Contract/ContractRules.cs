using AlMotaheda.Modules.Projects.Data;

namespace AlMotaheda.Modules.Projects.Features.Contract;

/// <summary>The contract dates, with no database access.</summary>
internal static class ContractSchedule
{
    /// <summary>
    /// The planned completion: the site handover day counts as day 1 of the duration, and approved extensions are
    /// added on top. Unknown (<c>null</c>) until both the handover date and the duration are recorded.
    /// </summary>
    public static DateOnly? PlannedCompletion(DateOnly? siteHandover, int? durationDays, int approvedExtensionDays) =>
        siteHandover is { } start && durationDays is { } days
            ? start.AddDays(days + approvedExtensionDays - 1)
            : null;
}

/// <summary>One certificate as the figures read it: <paramref name="Amount"/> is the gross.</summary>
internal sealed record CertificateRow(int Id, int Number, CertificateStatus Status, decimal Amount, decimal Deductions = 0m)
{
    /// <summary>What the client owes for it: the gross minus what the client holds back.</summary>
    public decimal Net => Amount - Deductions;
}

/// <summary>A certificate's place in the running total.</summary>
/// <param name="CumulativeApproved">The approved total up to and including this certificate (approved ones only; others carry the total before them).</param>
/// <param name="ExceedsContract">Approved and the running total is above the contract value, or waiting and approving it would take the total above.</param>
internal sealed record CertificatePosition(int Id, decimal CumulativeApproved, bool ExceedsContract);

/// <summary>The project's certified figures against the contract value.</summary>
/// <param name="Remaining">Contract value minus approved; negative when certified past the value (never clamped). Null with no value.</param>
/// <param name="Overrun">How far approved is above the contract value; zero when within it or with no value.</param>
/// <param name="Approved">The approved gross: the work certified, measured against the contract value.</param>
/// <param name="ApprovedNet">The approved gross minus its deductions: what the client owes for the approved certificates. It is not cash received.</param>
internal sealed record CertificateTotals(
    decimal? ContractValue,
    decimal Approved,
    decimal Pending,
    decimal? Remaining,
    decimal Overrun,
    bool OverContract,
    int ApprovedCount,
    int PendingCount,
    IReadOnlyList<CertificatePosition> Positions,
    decimal ApprovedDeductions = 0m,
    decimal ApprovedNet = 0m,
    decimal PendingNet = 0m,
    int DraftCount = 0);

/// <summary>
/// The certified total of a project, with no database access: approved certificates add up in number order; waiting
/// ones are shown apart and never counted as certified; drafts, returned and rejected ones count nowhere. The
/// contract comparison uses the gross; the net (after deductions) is what the client owes. Going past the
/// contract value is reported as it is (a negative remaining and an overrun), never cut to zero.
/// </summary>
internal static class CertificateFigures
{
    public static CertificateTotals Compute(decimal? contractValue, IEnumerable<CertificateRow> certificates)
    {
        var rows = certificates.OrderBy(row => row.Number).ToList();

        // A waiting certificate is measured against everything approved so far: approving it would add to that total.
        var totalApproved = rows.Where(row => row.Status == CertificateStatus.Approved).Sum(row => row.Amount);

        var approved = 0m;
        var pending = 0m;
        var approvedDeductions = 0m;
        var pendingNet = 0m;
        var approvedCount = 0;
        var pendingCount = 0;
        var draftCount = 0;
        var positions = new List<CertificatePosition>(rows.Count);

        foreach (var row in rows)
        {
            switch (row.Status)
            {
                case CertificateStatus.Approved:
                    approved += row.Amount;
                    approvedDeductions += row.Deductions;
                    approvedCount++;
                    positions.Add(new CertificatePosition(row.Id, approved, approved > contractValue));
                    break;
                case CertificateStatus.Submitted:
                    pending += row.Amount;
                    pendingNet += row.Net;
                    pendingCount++;
                    positions.Add(new CertificatePosition(row.Id, approved, totalApproved + row.Amount > contractValue));
                    break;
                default:
                    draftCount += row.Status == CertificateStatus.Draft ? 1 : 0;
                    positions.Add(new CertificatePosition(row.Id, approved, false));
                    break;
            }
        }

        var remaining = contractValue - approved;
        var overrun = contractValue is { } value && approved > value ? approved - value : 0m;

        return new CertificateTotals(
            contractValue, approved, pending, remaining, overrun, overrun > 0, approvedCount, pendingCount, positions,
            approvedDeductions, approved - approvedDeductions, pendingNet, draftCount);
    }
}
