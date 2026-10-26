using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Fleet.Tests.Unit;

/// <summary>
/// Rental agreements (16-project-equipment.md): the commitment, extensions and charges, what an invoice may bill, the
/// money kept apart, and the state of a stay. Illustrative figures: a concrete mixer for three days at EGP 2,000 a day.
/// </summary>
public sealed class RentalAgreementRulesTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly OriginalEnd = new(2026, 1, 3);

    private static RentalTermsRow Mixer(params RentalChangeRow[] changes) => Terms(RateBasis.Day, 2000m, 3m, changes);

    private static RentalTermsRow Terms(RateBasis basis, decimal rate, decimal quantity, params RentalChangeRow[] changes) =>
        new(1, basis, rate, Start, OriginalEnd, quantity, RentalAgreementRules.OriginalAmount(quantity, rate), RentalAgreementStatus.Active, changes);

    private static RentalChangeRow Extension(int id, RentalChangeStatus status, DateOnly from, DateOnly to, decimal quantity, decimal rate) =>
        new(id, 1, RentalChangeKind.Extension, status, from, to, quantity, rate, RentalAgreementRules.ExtensionAmount(quantity, rate));

    private static RentalChangeRow Charge(int id, RentalChangeStatus status, decimal amount) =>
        new(id, 1, RentalChangeKind.Charge, status, null, null, null, null, amount);

    private static EquipmentCostSettlementRow Invoice(int id, EquipmentCostStatus status, CostChannel channel, decimal amount, bool paid = false) =>
        new(id, 9, EquipmentCostType.Rental, status, channel, Start, amount, null, paid);

    [Fact]
    public void Three_days_at_2000_a_day_commit_6000()
    {
        var terms = Mixer();

        Assert.Equal(6000m, terms.OriginalAmount);
        Assert.Equal(6000m, RentalAgreementRules.Commitment(terms));
        Assert.Equal(3m, RentalAgreementRules.BillableQuantity(terms));
        Assert.Equal(OriginalEnd, RentalAgreementRules.CurrentExpectedEnd(terms));
    }

    [Fact]
    public void An_hourly_rate_is_billed_per_hour_and_never_as_a_day()
    {
        // Ten hours at EGP 150 an hour is 1,500, not ten days.
        var terms = Terms(RateBasis.Hour, 150m, 10m);

        Assert.Equal(1500m, terms.OriginalAmount);
        Assert.Null(RentalAgreementRules.InvoiceTerms(terms, CostBasis.Hour, 150m));
        Assert.Equal("basis", RentalAgreementRules.InvoiceTerms(terms, CostBasis.Day, 150m)!.Value.Field);
        Assert.Equal("rate", RentalAgreementRules.InvoiceTerms(terms, CostBasis.Hour, 1200m)!.Value.Field);
        // A lump invoice total is allowed: its amount is still held by the commitment.
        Assert.Null(RentalAgreementRules.InvoiceTerms(terms, CostBasis.Lump, null));
    }

    [Fact]
    public void An_approved_one_day_extension_adds_2000_and_moves_the_expected_end_without_touching_the_original_terms()
    {
        var fourth = new DateOnly(2026, 1, 4);
        var terms = Mixer(Extension(1, RentalChangeStatus.Approved, OriginalEnd, fourth, 1m, 2000m));

        var figures = RentalAgreementRules.Figures(terms, []);

        Assert.Equal(6000m, figures.OriginalAmount);
        Assert.Equal(2000m, figures.ApprovedExtensions);
        Assert.Equal(8000m, figures.Commitment);
        Assert.Equal(fourth, RentalAgreementRules.CurrentExpectedEnd(terms));
        Assert.Equal(4m, RentalAgreementRules.BillableQuantity(terms));
        // The original terms are what they were.
        Assert.Equal(OriginalEnd, terms.ExpectedEndDate);
        Assert.Equal(3m, terms.AgreedQuantity);
    }

    [Fact]
    public void Several_extensions_add_up_and_a_revised_rate_is_billable_only_once_approved()
    {
        var terms = Mixer(
            Extension(1, RentalChangeStatus.Approved, OriginalEnd, new DateOnly(2026, 1, 4), 1m, 2000m),
            Extension(2, RentalChangeStatus.Approved, new DateOnly(2026, 1, 4), new DateOnly(2026, 1, 6), 2m, 1800m),
            Extension(3, RentalChangeStatus.Requested, new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 7), 1m, 2500m));

        Assert.Equal(new DateOnly(2026, 1, 6), RentalAgreementRules.CurrentExpectedEnd(terms));
        Assert.Equal(6000m + 2000m + 3600m, RentalAgreementRules.Commitment(terms));
        Assert.Equal(new HashSet<decimal> { 2000m, 1800m }, RentalAgreementRules.AllowedRates(terms));
        Assert.True(RentalAgreementRules.HasPendingExtension(terms));
    }

    [Fact]
    public void Pending_and_rejected_changes_are_never_part_of_the_commitment()
    {
        var terms = Mixer(
            Extension(1, RentalChangeStatus.Rejected, OriginalEnd, new DateOnly(2026, 1, 4), 1m, 2000m),
            Extension(2, RentalChangeStatus.Requested, OriginalEnd, new DateOnly(2026, 1, 5), 2m, 2000m),
            Charge(3, RentalChangeStatus.Requested, 750m),
            Charge(4, RentalChangeStatus.Rejected, 300m));

        var figures = RentalAgreementRules.Figures(terms, []);

        Assert.Equal(6000m, figures.Commitment);
        Assert.Equal(0m, figures.ApprovedExtensions);
        Assert.Equal(0m, figures.ApprovedCharges);
        Assert.Equal(4750m, figures.PendingChanges);
        Assert.Equal(OriginalEnd, RentalAgreementRules.CurrentExpectedEnd(terms));
    }

    [Fact]
    public void Commitment_recognized_paid_and_outstanding_are_kept_apart_and_reconcile()
    {
        var terms = Mixer(Extension(1, RentalChangeStatus.Approved, OriginalEnd, new DateOnly(2026, 1, 4), 1m, 2000m), Charge(2, RentalChangeStatus.Approved, 500m));

        var figures = RentalAgreementRules.Figures(terms,
        [
            Invoice(10, EquipmentCostStatus.Approved, CostChannel.Credit, 6000m, paid: true),
            Invoice(11, EquipmentCostStatus.Approved, CostChannel.Credit, 2000m),
            Invoice(12, EquipmentCostStatus.Recorded, CostChannel.Credit, 500m),
            Invoice(13, EquipmentCostStatus.Rejected, CostChannel.Credit, 999m),
        ]);

        Assert.Equal(8500m, figures.Commitment);
        Assert.Equal(500m, figures.AwaitingReview);
        Assert.Equal(8000m, figures.Recognized);
        Assert.Equal(6000m, figures.Paid);
        Assert.Equal(2000m, figures.PayableOutstanding);
        Assert.Equal(500m, figures.RemainingCommitment);
        Assert.Equal(figures.Recognized, figures.Paid + figures.PayableOutstanding);
        Assert.Equal(figures.Commitment, figures.Recognized + figures.RemainingCommitment);
    }

    [Fact]
    public void Remaining_commitment_never_goes_below_zero()
    {
        var figures = RentalAgreementRules.Figures(Mixer(), [Invoice(10, EquipmentCostStatus.Approved, CostChannel.Custody, 6500m)]);

        Assert.Equal(0m, figures.RemainingCommitment);
        Assert.Equal(6500m, figures.Paid);
    }

    [Fact]
    public void An_invoice_bills_only_what_the_other_invoices_have_not_and_a_rejected_one_frees_its_part()
    {
        var others = new[] { (EquipmentCostStatus.Approved, 4000m), (EquipmentCostStatus.Recorded, 1000m), (EquipmentCostStatus.Rejected, 6000m), (EquipmentCostStatus.Returned, 500m) };

        Assert.Equal(500m, RentalAgreementRules.Billable(6000m, others));
    }

    [Fact]
    public void The_requester_never_decides_and_an_extension_is_approved_only_from_the_current_end()
    {
        var current = Extension(1, RentalChangeStatus.Requested, OriginalEnd, new DateOnly(2026, 1, 4), 1m, 2000m);
        var stale = Extension(2, RentalChangeStatus.Requested, new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 4), 1m, 2000m);
        var terms = Mixer(current, stale);

        Assert.Equal(RentalChangeDecision.OwnRequest, RentalAgreementRules.Decide(terms, current, requesterId: 7, callerId: 7));
        Assert.Equal(RentalChangeDecision.Allowed, RentalAgreementRules.Decide(terms, current, 7, 8));
        Assert.Equal(RentalChangeDecision.Stale, RentalAgreementRules.Decide(terms, stale, 7, 8));
        Assert.Equal(RentalChangeDecision.WrongStatus, RentalAgreementRules.Decide(terms, current with { Status = RentalChangeStatus.Approved }, 7, 8));
        Assert.Equal(RentalChangeDecision.AgreementReturned, RentalAgreementRules.Decide(terms with { Status = RentalAgreementStatus.Returned }, current, 7, 8));
        // A charge has no period: it can be decided after the return.
        Assert.Equal(RentalChangeDecision.Allowed, RentalAgreementRules.Decide(terms with { Status = RentalAgreementStatus.Returned }, Charge(3, RentalChangeStatus.Requested, 300m), 7, 8));
    }

    [Fact]
    public void The_expected_end_passing_shows_awaiting_return_and_never_returns_the_machine()
    {
        var terms = Mixer();

        Assert.Equal(ProjectEquipmentStates.RentalActive, ProjectEquipmentStates.Of(EquipmentStatus.InService, true, terms, OriginalEnd));
        Assert.Equal(ProjectEquipmentStates.AwaitingReturn, ProjectEquipmentStates.Of(EquipmentStatus.InService, true, terms, OriginalEnd.AddDays(1)));
        Assert.Equal(ProjectEquipmentStates.Returned, ProjectEquipmentStates.Of(EquipmentStatus.InService, false, terms with { Status = RentalAgreementStatus.Returned }, OriginalEnd.AddDays(9)));
    }

    [Fact]
    public void Every_state_of_a_stay()
    {
        var pending = Mixer(Extension(1, RentalChangeStatus.Requested, OriginalEnd, new DateOnly(2026, 1, 4), 1m, 2000m));

        Assert.Equal(ProjectEquipmentStates.ExtensionPending, ProjectEquipmentStates.Of(EquipmentStatus.InService, true, pending, OriginalEnd.AddDays(5)));
        Assert.Equal(ProjectEquipmentStates.Assigned, ProjectEquipmentStates.Of(EquipmentStatus.InService, true, null, OriginalEnd));
        Assert.Equal(ProjectEquipmentStates.Ended, ProjectEquipmentStates.Of(EquipmentStatus.InService, false, null, OriginalEnd));
        Assert.Equal(ProjectEquipmentStates.UnderMaintenance, ProjectEquipmentStates.Of(EquipmentStatus.UnderMaintenance, true, null, OriginalEnd));
        Assert.Equal(ProjectEquipmentStates.Archived, ProjectEquipmentStates.Of(EquipmentStatus.Retired, false, null, OriginalEnd));
        Assert.Equal(ProjectEquipmentStates.Archived, ProjectEquipmentStates.Of(EquipmentStatus.Lost, true, pending, OriginalEnd));
    }

    [Fact]
    public void Amounts_are_rounded_once_to_the_piastre()
    {
        Assert.Equal(1291.67m, RentalAgreementRules.OriginalAmount(2.5m, 516.666m));
        Assert.Equal(0.01m, RentalAgreementRules.ExtensionAmount(0.005m, 1m));
    }

    [Theory]
    [InlineData("Fuel", null, "Liter")]
    [InlineData("Rental", "Day", "Day")]
    [InlineData("Rental", "Hour", "Hour")]
    [InlineData("Maintenance", "Lump", null)]
    public void A_price_is_compared_per_its_own_unit(string type, string? basis, string? unit)
    {
        Assert.Equal(unit, EquipmentPricing.UnitOf(Enum.Parse<EquipmentCostType>(type), basis is null ? null : Enum.Parse<CostBasis>(basis)));
        Assert.Equal(MeasurementUnits.Day, EquipmentPricing.UnitOf(RateBasis.Day));
    }
}
