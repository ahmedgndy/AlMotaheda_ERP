using AlMotaheda.Modules.Workforce.Common;

namespace AlMotaheda.Modules.Workforce.Tests.Unit;

/// <summary>The company work week of the weekly statements (<c>Workforce:WeekStartsOn</c>), with no database.</summary>
public sealed class WorkWeekTests
{
    [Theory]
    // The site week: Saturday to Friday. 2026-10-26 is a Monday.
    [InlineData("2026-10-26", DayOfWeek.Saturday, "2026-10-24", "2026-10-30")]
    [InlineData("2026-10-24", DayOfWeek.Saturday, "2026-10-24", "2026-10-30")]
    [InlineData("2026-10-30", DayOfWeek.Saturday, "2026-10-24", "2026-10-30")]
    [InlineData("2026-10-31", DayOfWeek.Saturday, "2026-10-31", "2026-11-06")]
    // A company that starts its week on Sunday.
    [InlineData("2026-10-26", DayOfWeek.Sunday, "2026-10-25", "2026-10-31")]
    [InlineData("2026-10-25", DayOfWeek.Sunday, "2026-10-25", "2026-10-31")]
    public void The_week_holds_the_day_and_starts_on_the_company_day(string day, DayOfWeek startsOn, string from, string to)
    {
        var week = WorkWeek.Of(DateOnly.Parse(day), startsOn);

        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), week);
        Assert.Equal(startsOn, week.From.DayOfWeek);
    }

    [Fact]
    public void The_shipped_default_is_the_Saturday_site_week()
    {
        Assert.Equal(DayOfWeek.Saturday, new WorkforceOptions().WeekStartsOn);
    }
}
