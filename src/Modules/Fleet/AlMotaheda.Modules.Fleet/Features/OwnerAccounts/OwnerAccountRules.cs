using AlMotaheda.Modules.Fleet.Data;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>What a review step may do with a usage, fuel or deduction record. Pure, so the rules are tested alone.</summary>
internal enum ReviewDecision
{
    Allowed,

    /// <summary>The reviewer recorded it (409 <c>own_record</c>).</summary>
    OwnRecord,

    /// <summary>The record is not in a status this step accepts (409 <c>invalid_status</c>).</summary>
    WrongStatus,
}

internal static class OwnerAccountRules
{
    /// <summary>The decision note of a record an active Executive recorded: approved at once (owner decision, 2026-12-12).</summary>
    public const string ExecutiveAtOnceNote = "Approved at once: recorded by the Executive.";

    /// <summary>Approve or reject: a Recorded record, by someone other than the recorder.</summary>
    public static ReviewDecision Decide(RecordStatus status, int recordedBy, int reviewerId) =>
        status != RecordStatus.Recorded ? ReviewDecision.WrongStatus
        : recordedBy == reviewerId ? ReviewDecision.OwnRecord
        : ReviewDecision.Allowed;

    /// <summary>Reverse: only an Approved record (with a reason). The reverser may be the recorder: it is audited.</summary>
    public static ReviewDecision Reverse(RecordStatus status) => status == RecordStatus.Approved ? ReviewDecision.Allowed : ReviewDecision.WrongStatus;

    /// <summary>
    /// Whether a deduction of <paramref name="amount"/> fits what is still owed on the agreement (approved and pending
    /// deductions both take from it). More needs an active Executive, and is then marked as an authorised adjustment.
    /// </summary>
    public static bool DeductionFits(OwnerBalance agreement, decimal pendingDeductions, decimal amount) =>
        amount <= Math.Max(0, agreement.Remaining - pendingDeductions);

    /// <summary>
    /// Whether taking <paramref name="amountOff"/> off the agreement (reversing approved work, charges or fuel) leaves the
    /// owner paid no more than the net. Otherwise the reversal would turn money paid into an overpayment.
    /// </summary>
    public static bool ReversalKeepsPaymentsCovered(OwnerBalance agreement, decimal amountOff) => agreement.Remaining - amountOff >= 0;
}
