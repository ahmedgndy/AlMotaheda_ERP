namespace AlMotaheda.Modules.Workforce.Features.Sheets;

/// <summary>One row of a worker's rate history, as the arithmetic needs it.</summary>
internal sealed record AgreedRate(int Id, int WorkerId, int? ProjectId, decimal DailyRate, DateOnly EffectiveFrom);

/// <summary>Which agreed rate applies to a day, with no database access (the history is insert-only).</summary>
internal static class AgreedRates
{
    /// <summary>
    /// The rate of one scope (a project, or the worker's own rate when <paramref name="projectId"/> is <c>null</c>) on
    /// <paramref name="day"/>: the row that starts latest on or before the day; on the same day, the one added last.
    /// <c>null</c> when no row of that scope has started yet.
    /// </summary>
    public static decimal? AsOf(IEnumerable<AgreedRate> history, int? projectId, DateOnly day) =>
        history
            .Where(rate => rate.ProjectId == projectId && rate.EffectiveFrom <= day)
            .OrderByDescending(rate => rate.EffectiveFrom)
            .ThenByDescending(rate => rate.Id)
            .Select(rate => (decimal?)rate.DailyRate)
            .FirstOrDefault();
}
