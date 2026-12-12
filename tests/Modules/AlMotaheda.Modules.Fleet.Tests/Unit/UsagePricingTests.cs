using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

namespace AlMotaheda.Modules.Fleet.Tests.Unit;

/// <summary>
/// Rented-equipment pricing and the owner's balance, with the owner's own examples (tractor trips, loader hours,
/// excavator days plus transport, water tanker trips). The rates are data on the agreement, never constants here.
/// </summary>
public sealed class UsagePricingTests
{
    [Fact]
    public void Tractor_13_trips_at_250_is_3250()
    {
        Assert.Equal(3250m, UsagePricing.Amount(PricingMethod.Trip, 250m, UsageQuantity.Of(13)));
    }

    [Fact]
    public void Loader_3_hours_20_minutes_at_1000_an_hour_is_exact_to_the_minute()
    {
        var usage = UsageQuantity.Duration(3, 20);

        Assert.Equal(3333.33m, UsagePricing.Amount(PricingMethod.Hour, 1000m, usage));
        Assert.Empty(UsagePricing.Validate(PricingMethod.Hour, usage));
        // Never 3.33 h × 1,000 = 3,330.
        Assert.NotEqual(3330m, UsagePricing.Amount(PricingMethod.Hour, 1000m, usage));
    }

    [Theory]
    [InlineData(0, 45, 600, 450)]
    [InlineData(8, 0, 750, 6000)]
    [InlineData(1, 1, 60, 61)]
    public void Hourly_work_is_priced_from_total_minutes(int hours, int minutes, decimal rate, decimal expected)
    {
        Assert.Equal(expected, UsagePricing.Amount(PricingMethod.Hour, rate, UsageQuantity.Duration(hours, minutes)));
    }

    [Fact]
    public void Excavator_one_day_at_3500_plus_2000_transport_nets_5500()
    {
        var rental = UsagePricing.Amount(PricingMethod.Day, 3500m, UsageQuantity.Of(1));
        var balance = new OwnerBalance(rental, Charges: 2000m, OwnerFuel: 0, Deductions: 0, Paid: 0);

        Assert.Equal(3500m, rental);
        Assert.Equal(5500m, balance.Gross);
        Assert.Equal(5500m, balance.Remaining);
    }

    [Fact]
    public void Water_tanker_at_300_a_trip()
    {
        Assert.Equal(1200m, UsagePricing.Amount(PricingMethod.Trip, 300m, UsageQuantity.Of(4)));
    }

    [Fact]
    public void Half_days_use_their_own_agreed_rate()
    {
        Assert.Equal(5400m, UsagePricing.Amount(PricingMethod.HalfDay, 1800m, UsageQuantity.Of(3)));
        Assert.Contains("quantity", UsagePricing.Validate(PricingMethod.HalfDay, UsageQuantity.Of(1.5m)).Keys);
    }

    [Fact]
    public void A_fixed_agreement_is_its_amount_and_takes_no_quantity()
    {
        Assert.Equal(15000m, UsagePricing.Amount(PricingMethod.Fixed, 15000m, new UsageQuantity(null, null, null)));
        Assert.Empty(UsagePricing.Validate(PricingMethod.Fixed, new UsageQuantity(null, null, null)));
        Assert.Contains("quantity", UsagePricing.Validate(PricingMethod.Fixed, UsageQuantity.Of(2)).Keys);
    }

    [Fact]
    public void Custom_units_may_be_fractional()
    {
        Assert.Equal(1912.5m, UsagePricing.Amount(PricingMethod.Custom, 85m, UsageQuantity.Of(22.5m)));
        Assert.Empty(UsagePricing.Validate(PricingMethod.Custom, UsageQuantity.Of(22.5m)));
    }

    [Fact]
    public void Each_method_accepts_only_its_own_fields()
    {
        Assert.Contains("quantity", UsagePricing.Validate(PricingMethod.Hour, UsageQuantity.Of(3)).Keys);
        Assert.Contains("minutes", UsagePricing.Validate(PricingMethod.Hour, UsageQuantity.Duration(2, 75)).Keys);
        Assert.Contains("minutes", UsagePricing.Validate(PricingMethod.Hour, UsageQuantity.Duration(0, 0)).Keys);
        Assert.Contains("hours", UsagePricing.Validate(PricingMethod.Trip, new UsageQuantity(3, 1, 0)).Keys);
        Assert.Contains("quantity", UsagePricing.Validate(PricingMethod.Trip, UsageQuantity.Of(2.5m)).Keys);
        Assert.Contains("quantity", UsagePricing.Validate(PricingMethod.Day, UsageQuantity.Of(0)).Keys);
    }

    [Fact]
    public void Month_stays_readable_but_is_not_offered_for_new_agreements()
    {
        Assert.DoesNotContain(PricingMethod.Month, UsagePricing.ForNewAgreements);
        Assert.Equal(30000m, UsagePricing.Amount(PricingMethod.Month, 30000m, UsageQuantity.Of(1)));
    }

    [Fact]
    public void Deductions_keep_the_gross_and_payments_settle_the_net()
    {
        // 13 trips at 250 + 600 owner-billed fuel, 350 deducted, 2,000 paid.
        var balance = new OwnerBalance(Rental: 3250m, Charges: 0, OwnerFuel: 600m, Deductions: 350m, Paid: 2000m);

        Assert.Equal(3850m, balance.Gross);
        Assert.Equal(3500m, balance.Net);
        Assert.Equal(1500m, balance.Remaining);
        Assert.Equal(1500m, balance.DeductibleNow);
        Assert.Equal(1000m, balance.PayableNow(heldByOpenRequests: 500m));
        Assert.Equal(0m, balance.PayableNow(heldByOpenRequests: 2000m));
    }

    [Fact]
    public void Balances_add_across_agreements_and_machines()
    {
        var tractor = new OwnerBalance(3250m, 0, 0, 0, 1000m);
        var loader = new OwnerBalance(3333.33m, 500m, 0, 100m, 0);

        var owner = tractor + loader;

        Assert.Equal(7083.33m, owner.Gross);
        Assert.Equal(5983.33m, owner.Remaining);
    }

    [Theory]
    [InlineData("Owner", true, "ConsumptionOnly")]
    [InlineData("Company", true, "ConsumptionOnly")]
    [InlineData("Owner", false, "OwnerStatement")]
    [InlineData("Company", false, "CompanyCost")]
    [InlineData("Other", false, "ConsumptionOnly")]
    public void Fuel_creates_money_in_one_place_at_most(string paidBy, bool included, string expected)
    {
        Assert.Equal(Enum.Parse<FuelPosting>(expected), FuelRules.PostingOf(Enum.Parse<FuelPaidBy>(paidBy), included));
    }
}
