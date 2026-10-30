using System.Globalization;

namespace AlMotaheda.Modules.Fleet.Common;

/// <summary>A time of day typed as <c>HH:mm</c> (or <c>HH:mm:ss</c>), as the rental return already takes it.</summary>
internal static class TimeInput
{
    public static TimeOnly? Optional(string? value, ValidationErrors errors, string field, string label)
    {
        if (Input.Clean(value) is not { } text)
        {
            return null;
        }

        if (TimeOnly.TryParseExact(text, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        errors.Add(field, $"{label} must be a time of day as HH:mm.");
        return null;
    }

    /// <summary>On one day, the end time must be after the start time (both given).</summary>
    public static void CheckOrder(DateOnly? startDate, TimeOnly? startTime, DateOnly? endDate, TimeOnly? endTime, ValidationErrors errors, string endField)
    {
        if (startDate is { } start && endDate is { } end && start == end && startTime is { } from && endTime is { } to && to <= from)
        {
            errors.Add(endField, "On the same day the end time must be after the start time.");
        }
    }
}
