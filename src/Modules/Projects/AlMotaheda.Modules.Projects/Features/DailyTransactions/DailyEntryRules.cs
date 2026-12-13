using AlMotaheda.Modules.Projects.Data;

namespace AlMotaheda.Modules.Projects.Features.DailyTransactions;

/// <summary>What may happen to a daily entry in each state, with no database access (doc 24 §2, §5).</summary>
internal static class DailyEntryRules
{
    /// <summary>The module holds it: it is never sent, edited or removed again.</summary>
    public static bool IsPosted(DailyEntryState state) => state is DailyEntryState.Posted or DailyEntryState.PendingApproval;

    /// <summary>
    /// Only while the module surely holds nothing: never sent, or refused with a reason. A <c>Failed</c> or
    /// <c>Processing</c> entry may already be recorded there, so it can only be retried with its key.
    /// </summary>
    public static bool CanEdit(DailyEntryState state) => state is DailyEntryState.Draft or DailyEntryState.Ready or DailyEntryState.NeedsCorrection;

    public static bool CanRemove(DailyEntryState state) => CanEdit(state);

    /// <summary>Sending again is safe in every unposted state but <c>Draft</c>: the key makes a resend return the first record.</summary>
    public static bool CanSend(DailyEntryState state) =>
        state is DailyEntryState.Ready or DailyEntryState.Processing or DailyEntryState.Failed or DailyEntryState.NeedsCorrection;

    /// <summary>A batch closes only when nothing in it may be half-sent.</summary>
    public static bool BlocksClosing(DailyEntryState state) => state is DailyEntryState.Processing or DailyEntryState.Failed;

    /// <summary>The state an answer of the module leads to.</summary>
    /// <param name="outcome"><c>posted</c> (2xx), <c>refused</c> (4xx with a reason), anything else = no clear answer.</param>
    public static DailyEntryState AfterAnswer(string outcome, bool pendingApproval) => outcome switch
    {
        Outcomes.Posted => pendingApproval ? DailyEntryState.PendingApproval : DailyEntryState.Posted,
        Outcomes.Refused => DailyEntryState.NeedsCorrection,
        _ => DailyEntryState.Failed,
    };

    /// <summary>The totals of a batch by kind: queued (not posted) apart from posted, and the kinds never added together.</summary>
    public static IReadOnlyList<DailyTotalView> Totals(IEnumerable<(DailyAmountKind Kind, DailyEntryState State, decimal? Amount, decimal? PostedAmount)> entries)
    {
        var rows = entries.Where(entry => entry.Kind != DailyAmountKind.None).ToList();
        return Enum.GetValues<DailyAmountKind>()
            .Where(kind => kind != DailyAmountKind.None)
            .Select(kind =>
            {
                var ofKind = rows.Where(row => row.Kind == kind).ToList();
                return new DailyTotalView(
                    kind.ToString(),
                    ofKind.Where(row => !IsPosted(row.State)).Sum(row => row.Amount ?? 0m),
                    ofKind.Where(row => IsPosted(row.State)).Sum(row => row.PostedAmount ?? row.Amount ?? 0m),
                    ofKind.Count);
            })
            .ToList();
    }

    public static class Outcomes
    {
        public const string Posted = "posted";
        public const string Refused = "refused";
        public const string Failed = "failed";
    }
}

/// <param name="Queued">Typed on entries not posted yet: a draft figure, never a balance.</param>
/// <param name="Posted">Of posted entries: the module's own amount when its answer showed one, else as typed.</param>
internal sealed record DailyTotalView(string Kind, decimal Queued, decimal Posted, int Count);
