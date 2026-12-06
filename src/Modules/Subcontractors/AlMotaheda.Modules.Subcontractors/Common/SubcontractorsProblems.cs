using AlMotaheda.BuildingBlocks.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Subcontractors.Common;

/// <summary>The Subcontractors module's error responses. Shared codes come from <see cref="ApiProblem"/>.</summary>
internal static class SubcontractorsProblems
{
    public const string ProjectCompleted = "project_completed";
    public const string OwnRecord = "own_record";
    public const string InvalidStatus = "invalid_status";
    public const string Busy = "busy";

    public const string SubcontractorExists = "subcontractor_exists";
    public const string SubcontractorInactive = "subcontractor_inactive";
    public const string AlreadyContracted = "already_contracted";
    public const string WorkNotPayable = "work_not_payable";
    public const string ContractNoTaken = "contract_no_taken";
    public const string ContractCompleted = "contract_completed";
    public const string WrongContractModel = "wrong_contract_model";
    public const string ExceedsContractQuantity = "exceeds_contract_quantity";
    public const string ExceedsContractCeiling = "exceeds_contract_ceiling";
    public const string ExceedsContractValue = "exceeds_contract_value";
    public const string ItemHasMeasurements = "item_has_measurements";
    public const string ItemInactive = "item_inactive";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string PaymentAlreadyVoided = "payment_already_voided";
    public const string PaidFromCustody = "payment_paid_from_custody";
    public const string ItemGone = "item_removed";
    public const string ItemOutsideContractScope = "item_outside_contract_scope";
    public const string ContractItemNotMain = "contract_item_not_main";
    public const string VariationPending = "variation_pending";
    public const string VariationBelowExecuted = "variation_below_executed";
    public const string ContractValueMismatch = "contract_value_mismatch";
    public const string ContractLockedCode = "contract_locked";
    public const string ContractNotApprovedCode = "contract_not_approved";
    public const string AmendmentPendingCode = "amendment_pending";
    public const string AmendmentBelowMeasuredCode = "amendment_below_measured";
    public const string ExceedsOutstanding = "exceeds_outstanding";
    public const string ExecutiveOnlyCode = "executive_only";

    public static ValidationProblem Validation(ValidationErrors errors) => ApiProblem.Validation(errors.ToDictionary());

    /// <summary>
    /// The project doesn't exist, or the caller may not see it. Both get the same answer, so a guessed id
    /// reveals nothing.
    /// </summary>
    /// <summary>The contract is for one main work item; this item is outside it.</summary>
    public static ProblemHttpResult OutsideContractScope() =>
        Conflict(ItemOutsideContractScope, "This contract is for another main work item. Link its work to that item or one of its sub-items.");

    /// <summary>A contract is made for a main work item, not a sub-item.</summary>
    public static ProblemHttpResult NotAMainItem() =>
        Conflict(ContractItemNotMain, "Choose a main work item for the contract. Its lines can then go to the item's sub-items.");

    public static ProblemHttpResult VariationAlreadyPending() =>
        Conflict(VariationPending, "A change of this contract is already waiting for a decision.");

    /// <summary>A unit-rate or lump-sum contract's lines can't be worth more than its value when it is submitted or approved.</summary>
    public static ProblemHttpResult ValueMismatch(decimal value, decimal lines) =>
        Conflict(ContractValueMismatch, $"The contract's lines add up to {lines:0.00}, more than its value of {value:0.00}. Correct the lines or the value first.");

    /// <summary>The contract value would fall below the work already approved or the money already paid.</summary>
    public static ProblemHttpResult BelowExecuted(decimal floor) =>
        Conflict(VariationBelowExecuted, $"The contract value can't go below {floor:0.00}: that much work is approved or paid already.");

    public static ProblemHttpResult VariationNotFound() => NotFound("contract variation");

    public static ProblemHttpResult ProjectNotFound() => ApiProblem.NotFoundResult("The project was not found.");

    public static ProblemHttpResult NotFound(string what) => ApiProblem.NotFoundResult($"The {what} was not found.");

    public static ProblemHttpResult SubcontractorNotFound() => NotFound("subcontractor");

    /// <summary>
    /// The contract doesn't exist or belongs to another project. Both get the same answer, so an id of another
    /// project's record reveals nothing.
    /// </summary>
    public static ProblemHttpResult ContractNotFound() => NotFound("contract");

    public static ProblemHttpResult ContractItemNotFound() => NotFound("contract item");

    public static ProblemHttpResult MeasurementNotFound() => NotFound("measurement");

    public static ProblemHttpResult ManpowerSheetNotFound() => NotFound("manpower sheet");

    public static ProblemHttpResult PaymentNotFound() => NotFound("payment");

    public static ProblemHttpResult CompletedProject() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectCompleted, "A completed project can only be changed by an Executive.");

    /// <summary>The caller recorded this record, so someone else must review it.</summary>
    public static ProblemHttpResult ReviewerIsRecorder() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, OwnRecord, "You can't review a record you recorded. Another reviewer must do it.");

    /// <summary>The record is not in a status that allows this action.</summary>
    public static ProblemHttpResult WrongStatus(string title) =>
        ApiProblem.Create(StatusCodes.Status409Conflict, InvalidStatus, title);

    public static ProblemHttpResult Conflict(string code, string title) =>
        ApiProblem.Create(StatusCodes.Status409Conflict, code, title);

    /// <summary>Another change to the same records held its lock for too long; safe to retry.</summary>
    public static ProblemHttpResult TryAgainLater() =>
        ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, Busy, "Another change is still running. Try again in a moment.");

    public static ProblemHttpResult NameTaken() =>
        Conflict(SubcontractorExists, "A subcontractor with this Arabic or English name already exists.");

    public static ProblemHttpResult InactiveSubcontractor() =>
        Conflict(SubcontractorInactive, "This subcontractor is inactive. Reactivate it before giving it a new contract.");

    public static ProblemHttpResult CompanyAlreadyOnProject() =>
        Conflict(AlreadyContracted, "This subcontractor already has a contract on this project for this work item.");

    public static ProblemHttpResult ContractNoAlreadyUsed() =>
        Conflict(ContractNoTaken, "This contract number is already used by another contract.");

    public static ProblemHttpResult CompletedContract() =>
        Conflict(ContractCompleted, "This contract is completed. Its work and items can't change any more.");

    public static ProblemHttpResult ModelDoesNotFit(string title) => Conflict(WrongContractModel, title);

    public static ProblemHttpResult OverQuantity(decimal remaining) =>
        Conflict(ExceedsContractQuantity, $"This is more than the quantity left on the contract item ({remaining:0.###}).");

    public static ProblemHttpResult OverCeiling(decimal remaining) =>
        Conflict(ExceedsContractCeiling, $"This is more than what is left under the contract ceiling ({remaining:0.00}).");

    public static ProblemHttpResult OverValue(decimal remaining) =>
        Conflict(ExceedsContractValue, $"This payment is more than what is left to pay on the contract value ({remaining:0.00}).");

    public static ProblemHttpResult ItemStillHasMeasurements() =>
        Conflict(ItemHasMeasurements, "Work was measured on this contract item, so it can't be deleted.");

    public static ProblemHttpResult InactiveItem() =>
        Conflict(ItemInactive, "This project item is inactive. Work can't be linked to it.");

    /// <summary>The project item was deleted by someone else between our check and our save.</summary>
    public static ProblemHttpResult ItemRemoved() =>
        Conflict(ItemGone, "The project item was removed while you were saving. Reload the items and try again.");

    public static ProblemHttpResult KeyUsedElsewhere() =>
        Conflict(IdempotencyKeyReused, "This idempotency key was already used for a different payment. Make a new key for a new payment.");

    /// <summary>An approved contract's terms and lines are frozen: they change only through an amendment.</summary>
    public static ProblemHttpResult ContractLocked() =>
        Conflict(ContractLockedCode, "This contract is approved. Its terms and lines change only through an amendment approved by an Executive.");

    /// <summary>Work, payments and changes need a contract that was approved first.</summary>
    public static ProblemHttpResult ContractNotApproved() =>
        Conflict(ContractNotApprovedCode, "This contract is not approved yet. Submit it for review first.");

    public static ProblemHttpResult AmendmentAlreadyPending() =>
        Conflict(AmendmentPendingCode, "An amendment of this contract is already waiting for a decision.");

    public static ProblemHttpResult AmendmentBelowMeasured(int contractItemId) =>
        Conflict(AmendmentBelowMeasuredCode, $"Line {contractItemId} can't go below the quantity already measured on it.");

    public static ProblemHttpResult AmendmentNotFound() => NotFound("contract amendment");

    public static ProblemHttpResult CashPaymentNotFound() => NotFound("cash payment");

    /// <summary>A payment request is never more than what is owed on approved work now.</summary>
    public static ProblemHttpResult OverOutstanding(decimal outstanding, decimal pending = 0) =>
        Conflict(ExceedsOutstanding, pending > 0
            ? $"This is more than what may be paid now ({outstanding:0.00}): {pending:0.00} is already in payments waiting to be paid (approval, receipt or bank)."
            : $"This is more than what is owed on approved work now ({outstanding:0.00}).");

    /// <summary>Only an active Executive (checked in the database) decides this.</summary>
    public static ProblemHttpResult ExecutiveOnly() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, ExecutiveOnlyCode, "Only an Executive can decide a change of an approved contract.");

    public static ProblemHttpResult AlreadyVoided() =>
        Conflict(PaymentAlreadyVoided, "This payment is already voided.");

    /// <summary>Paid in cash out of a custody (no Finance request behind it): voiding it here would leave the custody's movement standing.</summary>
    public static ProblemHttpResult PaidInCashFromCustody() =>
        Conflict(PaidFromCustody, "This payment was paid in cash from a custody: it can't be voided here.");
}
