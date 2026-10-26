using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Features.Sheets;

namespace AlMotaheda.Modules.Workforce.Tests.Unit;

/// <summary>The pure rules of the daily team (03-workforce.md §8): phone keys, the rate of a day, a day's own rate.</summary>
public sealed class WorkforceControlRulesTests
{
    [Theory]
    [InlineData("+20 100 123 4567", "01001234567")]
    [InlineData("0020-100-123-4567", "01001234567")]
    [InlineData("(010) 0123-4567", "01001234567")]
    [InlineData("201001234567", "01001234567")]
    [InlineData("01001234567", "01001234567")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    [InlineData("---", null)]
    public void A_phone_in_any_usual_egyptian_form_gives_one_key(string? phone, string? key) =>
        Assert.Equal(key, PhoneKeys.Of(phone));

    [Fact]
    public void A_day_takes_the_rate_that_started_latest_on_or_before_it_and_a_later_row_the_same_day_wins()
    {
        AgreedRate[] history =
        [
            new(1, 7, null, 500m, new DateOnly(2000, 1, 1)),
            new(2, 7, null, 600m, new DateOnly(2026, 10, 20)),
            new(3, 7, null, 650m, new DateOnly(2026, 10, 20)),
            new(4, 7, 3, 900m, new DateOnly(2026, 10, 22)),
        ];

        Assert.Equal(500m, AgreedRates.AsOf(history, null, new DateOnly(2026, 10, 19)));
        Assert.Equal(650m, AgreedRates.AsOf(history, null, new DateOnly(2026, 10, 20)));
        Assert.Null(AgreedRates.AsOf(history, 3, new DateOnly(2026, 10, 21)));
        Assert.Equal(900m, AgreedRates.AsOf(history, 3, new DateOnly(2026, 10, 25)));
    }

    [Fact]
    public void A_rate_agreed_for_the_day_wins_over_the_project_the_worker_and_the_trade()
    {
        var inputs = new RateInputs(LineTradeId: 3, WorkerTradeId: 3, LineTradeDefaultRate: 350m, AssignmentRate: 450m, WorkerRate: 500m, Override: 800m);

        Assert.Equal(800m, LaborPay.RateOf(inputs));
        Assert.Equal(450m, LaborPay.RateOf(inputs with { Override = null }));
        Assert.Equal(800m, LaborPay.RateOf(inputs with { LineTradeId = 13 }));
    }

    [Fact]
    public void Ahmeds_three_days_at_their_own_rates_add_up_to_1900()
    {
        var settings = LaborPaySettings.Default;
        var days = new[] { 500m, 600m, 800m }.Select(rate => LaborPay.Compute(rate, 1m, 0m, [], settings).NetAmount);

        Assert.Equal(1_900m, days.Sum());
    }
}
