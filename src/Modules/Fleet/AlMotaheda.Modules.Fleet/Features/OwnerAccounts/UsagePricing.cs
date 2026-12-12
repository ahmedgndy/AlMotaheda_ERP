using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>
/// How a rented machine's work is priced on one agreement. The method and its rate are chosen per agreement and copied
/// onto every usage entry when it is recorded, so a later rate change never touches what was already recorded.
/// Stored by name.
/// </summary>
internal enum PricingMethod
{
    /// <summary>Whole days × the rate per day.</summary>
    Day,

    /// <summary>Half-days × the rate per half-day (its own agreed rate, never half the day rate by assumption).</summary>
    HalfDay,

    /// <summary>Hours and minutes × the rate per hour, exact to the minute: 3 h 20 min at 1,000 = 3,333.33.</summary>
    Hour,

    /// <summary>Trips or loads × the rate per trip.</summary>
    Trip,

    /// <summary>One agreed amount for the job, recognised once.</summary>
    Fixed,

    /// <summary>A unit the parties name (cubic metre, shift…) × its rate.</summary>
    Custom,

    /// <summary>Kept for agreements made before 2026-12 (billed per month). Not offered for new agreements.</summary>
    Month,
}

/// <summary>What one usage entry measured, in the agreement's method. Only the fields of that method are allowed.</summary>
internal sealed record UsageQuantity(decimal? Quantity, int? Hours, int? Minutes)
{
    public static UsageQuantity Of(decimal quantity) => new(quantity, null, null);

    public static UsageQuantity Duration(int hours, int minutes) => new(null, hours, minutes);
}

/// <summary>The server's arithmetic for rented-equipment usage. Pure, so the API, statements and tests agree.</summary>
internal static class UsagePricing
{
    /// <summary>Methods a new agreement may choose. <see cref="PricingMethod.Month"/> stays readable on old records only.</summary>
    public static readonly IReadOnlyList<PricingMethod> ForNewAgreements =
        [PricingMethod.Day, PricingMethod.HalfDay, PricingMethod.Hour, PricingMethod.Trip, PricingMethod.Fixed, PricingMethod.Custom];

    /// <summary>The billable quantity in the method's unit: hours with minutes become decimal hours (exact, unrounded).</summary>
    public static decimal BillableQuantity(PricingMethod method, UsageQuantity usage) => method switch
    {
        PricingMethod.Hour => (usage.Hours ?? 0) + (usage.Minutes ?? 0) / 60m,
        PricingMethod.Fixed => 1m,
        _ => usage.Quantity ?? 0m,
    };

    /// <summary>
    /// The amount of one usage entry at the rate frozen on it, rounded once to the piastre. Hours are priced from the
    /// total minutes (rate × minutes ÷ 60), so 3 h 20 min at 1,000 an hour is 3,333.33, never 3.33 h × 1,000.
    /// </summary>
    public static decimal Amount(PricingMethod method, decimal rate, UsageQuantity usage) => method switch
    {
        PricingMethod.Hour => Money.Round(rate * ((usage.Hours ?? 0) * 60 + (usage.Minutes ?? 0)) / 60m),
        PricingMethod.Fixed => Money.Round(rate),
        _ => Money.Round((usage.Quantity ?? 0m) * rate),
    };

    /// <summary>Field errors for a usage entry under <paramref name="method"/>; empty when it is valid.</summary>
    public static Dictionary<string, string[]> Validate(PricingMethod method, UsageQuantity usage)
    {
        var errors = new Dictionary<string, string[]>();
        switch (method)
        {
            case PricingMethod.Hour:
                if (usage.Quantity is not null)
                {
                    errors["quantity"] = ["Hourly work is entered as hours and minutes."];
                }

                if (usage.Hours is null or < 0 or > 24 * 31)
                {
                    errors["hours"] = ["Enter the hours (0 or more)."];
                }

                if (usage.Minutes is null or < 0 or > 59)
                {
                    errors["minutes"] = ["Minutes are 0 to 59."];
                }

                if (usage.Hours is >= 0 && usage.Minutes is >= 0 && usage.Hours * 60 + usage.Minutes == 0)
                {
                    errors["minutes"] = ["The duration must be more than zero."];
                }

                break;

            case PricingMethod.Fixed:
                if (usage.Quantity is not null || usage.Hours is not null || usage.Minutes is not null)
                {
                    errors["quantity"] = ["A fixed agreement has no quantity: its agreed amount is recognised once."];
                }

                break;

            default:
                if (usage.Hours is not null || usage.Minutes is not null)
                {
                    errors["hours"] = ["Hours and minutes are only for hourly work."];
                }

                if (usage.Quantity is not > 0)
                {
                    errors["quantity"] = ["Enter a quantity greater than zero."];
                }
                else if (method is PricingMethod.Day or PricingMethod.HalfDay or PricingMethod.Trip && usage.Quantity % 1 != 0)
                {
                    errors["quantity"] = [method == PricingMethod.Trip ? "Trips are whole numbers." : "Enter whole days or half-days."];
                }

                break;
        }

        return errors;
    }
}
