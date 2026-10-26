using AlMotaheda.Modules.Workforce.Features.Sheets;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Workforce.Common;

/// <summary>Settings of the Workforce module (section <c>Workforce</c>). Both have the prototype's defaults.</summary>
internal sealed class WorkforceOptions
{
    public const string SectionName = "Workforce";

    /// <summary>The hours of a regular day. Overtime pay per hour is the daily rate divided by this.</summary>
    public decimal RegularHours { get; set; } = 8m;

    /// <summary>How much more an overtime hour pays than a regular hour (decision W3: 1.5).</summary>
    public decimal OvertimeMultiplier { get; set; } = 1.5m;

    /// <summary>
    /// The first day of the company's work week (<c>Workforce:WeekStartsOn</c>, default Saturday: the site week runs
    /// Saturday to Friday). Weekly statements and the default settlement period follow it.
    /// </summary>
    public DayOfWeek WeekStartsOn { get; set; } = DayOfWeek.Saturday;

    public LaborPaySettings PaySettings => new(RegularHours, OvertimeMultiplier);
}

/// <summary>The company's work week, with no database access.</summary>
internal static class WorkWeek
{
    /// <summary>The first day of the week that holds <paramref name="date"/>.</summary>
    public static DateOnly Start(DateOnly date, DayOfWeek startsOn) => date.AddDays(-(((int)date.DayOfWeek - (int)startsOn + 7) % 7));

    /// <summary>The seven days of the week that holds <paramref name="date"/>.</summary>
    public static (DateOnly From, DateOnly To) Of(DateOnly date, DayOfWeek startsOn)
    {
        var start = Start(date, startsOn);
        return (start, start.AddDays(6));
    }
}

/// <summary>Stops the application at startup when a setting would make the pay arithmetic meaningless.</summary>
internal sealed class WorkforceOptionsValidator : IValidateOptions<WorkforceOptions>
{
    public ValidateOptionsResult Validate(string? name, WorkforceOptions options)
    {
        var failures = new List<string>();

        if (options.RegularHours is <= 0 or > 24)
        {
            failures.Add("Workforce:RegularHours must be above 0 and at most 24.");
        }

        if (options.OvertimeMultiplier is < 1 or > 5)
        {
            failures.Add("Workforce:OvertimeMultiplier must be between 1 and 5.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
