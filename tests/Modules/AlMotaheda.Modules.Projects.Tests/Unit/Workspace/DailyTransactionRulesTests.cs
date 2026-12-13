using System.Text.Json;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.DailyTransactions;

namespace AlMotaheda.Modules.Projects.Tests.Unit.Workspace;

/// <summary>The daily transactions hub's states, kinds and totals (doc 24), with no database.</summary>
public sealed class DailyTransactionRulesTests
{
    [Theory]
    [InlineData(DailyEntryState.Draft, true, true, false)]
    [InlineData(DailyEntryState.Ready, true, true, true)]
    [InlineData(DailyEntryState.NeedsCorrection, true, true, true)]
    [InlineData(DailyEntryState.Processing, false, false, true)]
    [InlineData(DailyEntryState.Failed, false, false, true)]
    [InlineData(DailyEntryState.Posted, false, false, false)]
    [InlineData(DailyEntryState.PendingApproval, false, false, false)]
    internal void Only_an_entry_its_module_surely_holds_nothing_of_is_edited_or_removed_and_a_posted_one_is_never_sent(
        DailyEntryState state, bool edit, bool remove, bool send)
    {
        Assert.Equal((edit, remove, send), (DailyEntryRules.CanEdit(state), DailyEntryRules.CanRemove(state), DailyEntryRules.CanSend(state)));
    }

    [Theory]
    [InlineData("posted", false, DailyEntryState.Posted)]
    [InlineData("posted", true, DailyEntryState.PendingApproval)]
    [InlineData("refused", false, DailyEntryState.NeedsCorrection)]
    [InlineData("failed", false, DailyEntryState.Failed)]
    [InlineData("timeout", false, DailyEntryState.Failed)]
    internal void An_answer_without_a_clear_outcome_is_a_failure_to_retry_never_a_refusal_to_edit(string outcome, bool pending, DailyEntryState expected)
    {
        Assert.Equal(expected, DailyEntryRules.AfterAnswer(outcome, pending));
    }

    [Fact]
    internal void Totals_keep_obligations_payments_expenses_and_transfers_apart_and_queued_apart_from_posted()
    {
        var totals = DailyEntryRules.Totals(
        [
            (DailyAmountKind.Obligation, DailyEntryState.Posted, 7_200m, 7_200m),
            (DailyAmountKind.Obligation, DailyEntryState.Ready, 500m, null),
            (DailyAmountKind.Payment, DailyEntryState.PendingApproval, 3_000m, null),
            (DailyAmountKind.Expense, DailyEntryState.Draft, 150.50m, null),
            (DailyAmountKind.Transfer, DailyEntryState.Ready, 1_000m, null),
            (DailyAmountKind.None, DailyEntryState.Ready, 99m, null),
        ]).ToDictionary(total => total.Kind);

        Assert.Equal(["Obligation", "Payment", "Expense", "Transfer"], totals.Keys);
        Assert.Equal((500m, 7_200m, 2), (totals["Obligation"].Queued, totals["Obligation"].Posted, totals["Obligation"].Count));
        Assert.Equal((0m, 3_000m), (totals["Payment"].Queued, totals["Payment"].Posted));
        Assert.Equal((150.50m, 0m), (totals["Expense"].Queued, totals["Expense"].Posted));
        Assert.Equal((1_000m, 0m), (totals["Transfer"].Queued, totals["Transfer"].Posted));
    }

    [Theory]
    [InlineData("""{"channel":"Credit"}""", DailyAmountKind.Obligation)]
    [InlineData("""{"channel":"Custody"}""", DailyAmountKind.Expense)]
    internal void A_purchase_on_credit_is_owed_and_one_from_custody_is_an_expense(string body, DailyAmountKind expected)
    {
        Assert.Equal(expected, DailyCapabilities.ChannelKind(JsonDocument.Parse(body).RootElement));
    }

    [Theory]
    [InlineData("""{"paidBy":"Company","includedInRate":false}""", DailyAmountKind.Expense)]
    [InlineData("""{"paidBy":"Owner","includedInRate":false}""", DailyAmountKind.Obligation)]
    [InlineData("""{"paidBy":"Other","includedInRate":false}""", DailyAmountKind.None)]
    [InlineData("""{"paidBy":"Owner","includedInRate":true}""", DailyAmountKind.None)]
    internal void Fuel_follows_who_paid_and_included_fuel_is_consumption_only(string body, DailyAmountKind expected)
    {
        Assert.Equal(expected, DailyCapabilities.FuelKind(JsonDocument.Parse(body).RootElement));
    }

    [Fact]
    internal void Routes_are_filled_from_the_entry_and_name_every_id_but_the_project()
    {
        var payment = DailyCapabilities.Find("subcontractors.payment")!;

        Assert.Equal(["contractId"], payment.RouteValues);
        Assert.Equal(
            "/api/projects/4/subcontracts/9/payment-requests",
            DailyRoutes.Fill(payment.Route, new Dictionary<string, int> { ["projectId"] = 4, ["contractId"] = 9 }));
        Assert.Null(DailyCapabilities.Find("procurement.invoice"));
    }
}
