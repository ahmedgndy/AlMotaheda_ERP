using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Contract;

namespace AlMotaheda.Modules.Projects.Tests.Unit.Core;

/// <summary>
/// The client contract figures without a database: the planned completion date, and the certified total against the
/// contract value, where an overrun is reported as it is and never cut to zero.
/// </summary>
public sealed class ContractRulesTests
{
    [Fact]
    public void The_handover_day_is_day_one_and_approved_extensions_are_added_on_top()
    {
        var handover = new DateOnly(2026, 1, 1);

        Assert.Equal(new DateOnly(2026, 1, 30), ContractSchedule.PlannedCompletion(handover, 30, 0));
        Assert.Equal(new DateOnly(2026, 2, 14), ContractSchedule.PlannedCompletion(handover, 30, 15));
        Assert.Null(ContractSchedule.PlannedCompletion(null, 30, 15));
        Assert.Null(ContractSchedule.PlannedCompletion(handover, null, 15));
    }

    [Fact]
    public void Approved_certificates_add_up_in_number_order_and_waiting_ones_are_kept_apart()
    {
        var totals = CertificateFigures.Compute(1_000_000m,
        [
            new CertificateRow(Id: 11, Number: 1, CertificateStatus.Approved, 300_000m),
            new CertificateRow(Id: 12, Number: 2, CertificateStatus.Rejected, 900_000m),
            new CertificateRow(Id: 13, Number: 3, CertificateStatus.Approved, 250_000m),
            new CertificateRow(Id: 14, Number: 4, CertificateStatus.Submitted, 100_000m),
            new CertificateRow(Id: 15, Number: 5, CertificateStatus.Returned, 50_000m),
        ]);

        Assert.Equal(550_000m, totals.Approved);
        Assert.Equal(100_000m, totals.Pending);
        Assert.Equal(450_000m, totals.Remaining);
        Assert.Equal(0m, totals.Overrun);
        Assert.False(totals.OverContract);
        Assert.Equal(2, totals.ApprovedCount);
        Assert.Equal(1, totals.PendingCount);

        var cumulative = totals.Positions.ToDictionary(position => position.Id, position => position.CumulativeApproved);
        Assert.Equal(300_000m, cumulative[11]);
        Assert.Equal(300_000m, cumulative[12]);
        Assert.Equal(550_000m, cumulative[13]);
        Assert.All(totals.Positions, position => Assert.False(position.ExceedsContract));
    }

    [Fact]
    public void Certifying_past_the_contract_value_shows_a_negative_remaining_and_the_overrun_never_clamped()
    {
        var totals = CertificateFigures.Compute(500_000m,
        [
            new CertificateRow(Id: 1, Number: 1, CertificateStatus.Approved, 400_000m),
            new CertificateRow(Id: 2, Number: 2, CertificateStatus.Approved, 160_000m),
        ]);

        Assert.Equal(560_000m, totals.Approved);
        Assert.Equal(-60_000m, totals.Remaining);
        Assert.Equal(60_000m, totals.Overrun);
        Assert.True(totals.OverContract);
        Assert.False(totals.Positions.Single(position => position.Id == 1).ExceedsContract);
        Assert.True(totals.Positions.Single(position => position.Id == 2).ExceedsContract);
    }

    [Fact]
    public void A_waiting_certificate_is_flagged_when_approving_it_would_go_past_the_value()
    {
        // The waiting one has the lower number; the later approved one still counts against it.
        var totals = CertificateFigures.Compute(500_000m,
        [
            new CertificateRow(Id: 1, Number: 1, CertificateStatus.Submitted, 200_000m),
            new CertificateRow(Id: 2, Number: 2, CertificateStatus.Approved, 400_000m),
        ]);

        Assert.True(totals.Positions.Single(position => position.Id == 1).ExceedsContract);
        Assert.False(totals.OverContract);
        Assert.Equal(100_000m, totals.Remaining);
    }

    [Fact]
    public void Without_a_contract_value_nothing_is_flagged_and_remaining_is_unknown()
    {
        var totals = CertificateFigures.Compute(null, [new CertificateRow(Id: 1, Number: 1, CertificateStatus.Approved, 1m)]);

        Assert.Null(totals.Remaining);
        Assert.Equal(0m, totals.Overrun);
        Assert.False(totals.OverContract);
        Assert.False(Assert.Single(totals.Positions).ExceedsContract);
    }

    [Fact]
    public void The_net_is_the_gross_minus_deductions_and_drafts_count_nowhere()
    {
        var totals = CertificateFigures.Compute(1_000_000m,
        [
            new CertificateRow(Id: 1, Number: 1, CertificateStatus.Approved, 300_000m, Deductions: 30_000m),
            new CertificateRow(Id: 2, Number: 2, CertificateStatus.Approved, 200_000m),
            new CertificateRow(Id: 3, Number: 3, CertificateStatus.Submitted, 100_000m, Deductions: 5_000m),
            new CertificateRow(Id: 4, Number: 4, CertificateStatus.Draft, 900_000m, Deductions: 1_000m),
        ]);

        // The contract is measured with the gross; what the client owes is the net.
        Assert.Equal(500_000m, totals.Approved);
        Assert.Equal(30_000m, totals.ApprovedDeductions);
        Assert.Equal(470_000m, totals.ApprovedNet);
        Assert.Equal(100_000m, totals.Pending);
        Assert.Equal(95_000m, totals.PendingNet);
        Assert.Equal(500_000m, totals.Remaining);
        Assert.Equal(1, totals.DraftCount);
        Assert.Equal(2, totals.ApprovedCount);
        Assert.Equal(1, totals.PendingCount);
        Assert.False(totals.Positions.Single(position => position.Id == 4).ExceedsContract);
    }
}
