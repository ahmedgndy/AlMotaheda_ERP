using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Features.Payments;

namespace AlMotaheda.Modules.Subcontractors.Tests.Unit;

/// <summary>The engineer workspace's contract review and payment request rules, with no database (17-engineer-workspace.md).</summary>
public sealed class EngineerWorkspaceRulesTests
{
    [Fact]
    public void A_contract_goes_draft_submitted_then_approved_or_returned_and_never_skips_the_review()
    {
        Assert.Equal(ContractReview.Submitted, ContractReviews.Move(ContractReview.Draft, ContractReview.Submitted));
        Assert.Equal(ContractReview.Submitted, ContractReviews.Move(ContractReview.Returned, ContractReview.Submitted));
        Assert.Equal(ContractReview.Approved, ContractReviews.Move(ContractReview.Submitted, ContractReview.Approved));
        Assert.Equal(ContractReview.Returned, ContractReviews.Move(ContractReview.Submitted, ContractReview.Returned));

        Assert.Throws<InvalidOperationException>(() => ContractReviews.Move(ContractReview.Draft, ContractReview.Approved));
        Assert.Throws<InvalidOperationException>(() => ContractReviews.Move(ContractReview.Approved, ContractReview.Submitted));
        Assert.Throws<InvalidOperationException>(() => ContractReviews.Move(ContractReview.Approved, ContractReview.Returned));
        Assert.Throws<InvalidOperationException>(() => ContractReviews.Move(ContractReview.NotRequired, ContractReview.Approved));
    }

    [Theory]
    [InlineData("Draft", true, false, true, false)]
    [InlineData("Returned", true, false, true, false)]
    [InlineData("Submitted", true, false, false, false)]
    [InlineData("Approved", true, true, false, true)]
    [InlineData("NotRequired", true, true, false, true)]
    [InlineData("NotRequired", false, false, true, true)]
    [InlineData("Approved", false, true, false, true)]
    public void Only_an_unsigned_draft_changes_and_only_a_signed_contract_takes_work(
        string state, bool reviewRequired, bool locked, bool editable, bool signed)
    {
        var review = Enum.Parse<ContractReview>(state);
        Assert.Equal(locked, ContractReviews.IsLocked(review, reviewRequired));
        Assert.Equal(editable, ContractReviews.IsEditable(review, reviewRequired));
        Assert.Equal(signed, ContractReviews.IsSigned(review));
    }

    [Theory]
    // Approved 4,000 − 5 % retention = 3,800 owed; nothing asked yet.
    [InlineData(3_800, 0, 0, 3_800)]
    // 3,000 waiting in a Finance request: 800 left to ask.
    [InlineData(3_800, 3_000, 0, 800)]
    // 3,000 asked and 800 cash waiting for review: nothing left.
    [InlineData(3_800, 3_000, 800, 0)]
    // More reserved than owed (work rejected since): never negative.
    [InlineData(1_000, 3_000, 0, 0)]
    public void A_request_may_ask_only_for_what_is_owed_minus_what_is_already_asked(decimal dueNow, decimal reserved, decimal pendingCash, decimal requestable)
    {
        Assert.Equal(requestable, SubPaymentRequestRules.Requestable(dueNow, reserved, pendingCash));
        Assert.True(SubPaymentRequestRules.Fits(requestable, requestable));
        Assert.False(SubPaymentRequestRules.Fits(requestable, requestable + 0.01m));
    }
}
