using AlMotaheda.BuildingBlocks.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Procurement.Common;

/// <summary>The Procurement module's error responses. Shared codes come from <see cref="ApiProblem"/>.</summary>
internal static class ProcurementProblems
{
    public const string InvalidStatus = "invalid_status";
    public const string OwnRecord = "own_record";
    public const string ProjectCompleted = "project_completed";
    public const string NotProjectManager = "not_project_manager";
    public const string AccountantStep = "accountant_step";
    public const string ExecutiveOnly = "executive_only";
    public const string QuotationsPending = "quotations_pending";
    public const string QuotationsExist = "quotations_exist";
    public const string NotCheapest = "reason_required";
    public const string ExceedsRequisition = "exceeds_requisition";
    public const string BelowReceived = "below_received";
    public const string PriceAlreadyInvoiced = "price_already_invoiced";
    public const string ExceedsOrdered = "exceeds_ordered";
    public const string ExceedsReceived = "exceeds_received";
    public const string InvoiceExists = "invoice_exists";
    public const string SupplierInactive = "supplier_inactive";
    public const string NotPostable = "not_postable";
    public const string UseEquipmentCosts = "use_equipment_costs";
    public const string NotOnProject = "not_project_member";
    public const string HasReceipts = "has_receipts";
    public const string Busy = "busy";
    public const string PriceAboveRange = "price_above_range";
    public const string PriceExceptionPending = "price_exception_pending";
    public const string PriceExceptionRejected = "price_exception_rejected";
    public const string ReceiptExists = "receipt_exists";
    public const string NotInspector = "not_inspector";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string SupplyReviewer = "supply_reviewer_required";
    public const string FundingLocked = "funding_locked";
    public const string UnitNotSupplied = "unit_not_supplied";

    public static ValidationProblem Validation(ValidationErrors errors) => ApiProblem.Validation(errors.ToDictionary());

    public static ValidationProblem Validation(string field, string message)
    {
        var errors = new ValidationErrors();
        errors.Add(field, message);
        return Validation(errors);
    }

    public static ProblemHttpResult NotFound(string what) => ApiProblem.NotFoundResult($"The {what} was not found.");

    public static ProblemHttpResult ProjectNotFound() => NotFound("project");

    public static ProblemHttpResult WrongStatus(string title) => Conflict(InvalidStatus, title);

    public static ProblemHttpResult CompletedProject() =>
        Conflict(ProjectCompleted, "A completed project can only be changed by an Executive.");

    public static ProblemHttpResult SameApproverTwice() =>
        Conflict(OwnRecord, "You approved this requisition as the project manager, so another Accountant gives the final approval.");

    public static ProblemHttpResult OwnQuotationSet() =>
        Conflict(OwnRecord, "You submitted these quotations, so another Executive chooses the supplier.");

    public static ProblemHttpResult QuotationExpired(DateOnly validUntil) =>
        Conflict("quotation_expired", $"This quotation was valid until {validUntil:yyyy-MM-dd}. Ask the supplier to confirm it again.");

    public static ProblemHttpResult OwnInvoice() =>
        Conflict(OwnRecord, "You recorded this invoice, so someone else must accept the supplier's price.");

    public static ProblemHttpResult OwnRequisition() =>
        Conflict(OwnRecord, "You made this requisition, so someone else must approve it.");

    public static ProblemHttpResult ManagerFirst() =>
        Conflict(NotProjectManager, "The first approval is the project manager's.");

    public static ProblemHttpResult AccountantSecond() =>
        Conflict(AccountantStep, "The second approval is an Accountant's.");

    public static ProblemHttpResult Executive() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, ExecutiveOnly, "Only an active Executive can do this.");

    public static ProblemHttpResult WaitingForQuotations() =>
        Conflict(QuotationsPending, "The Executive asked for quotations on this requisition. Order from the selected quotation once it is chosen.");

    public static ProblemHttpResult AlreadyOrdered() =>
        Conflict(QuotationsExist, "Quotations can only be asked for before the requisition has a purchase order, once per requisition.");

    public static ProblemHttpResult ReasonForNotCheapest() =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, NotCheapest, "This quotation isn't the cheapest: give a reason.");

    public static ProblemHttpResult MoreThanRequested(string line) =>
        Conflict(ExceedsRequisition, $"Line {line}: more than the requisition still needs.");

    public static ProblemHttpResult LessThanReceived(string line) =>
        Conflict(BelowReceived, $"Line {line}: can't order less than was already received.");

    public static ProblemHttpResult PriceRaiseNeedsExecutive(string line) =>
        ApiProblem.ForbiddenResult($"Line {line}: raising the price agreed with the supplier needs the Executive.");

    public static ProblemHttpResult PriceLocked(string line) =>
        Conflict(PriceAlreadyInvoiced, $"Line {line}: its price can't change once it is invoiced.");

    public static ProblemHttpResult MoreThanOrdered(string line) =>
        Conflict(ExceedsOrdered, $"Line {line}: more than is still due on the order.");

    public static ProblemHttpResult MoreThanReceived(string line) =>
        Conflict(ExceedsReceived, $"Line {line}: more than was accepted on site and not invoiced yet.");

    public static ProblemHttpResult DuplicateInvoice(string? title = null) =>
        Conflict(InvoiceExists, title ?? "This supplier invoice number is already recorded.");

    public static ProblemHttpResult InactiveSupplier() =>
        Conflict(SupplierInactive, "The supplier is inactive or unknown.");

    public static ProblemHttpResult CannotPost(string reason) => Conflict(NotPostable, reason);

    /// <summary>Fuel and equipment are bought through site equipment (Fleet), never as a purchase (decision F3).</summary>
    public static ProblemHttpResult EquipmentSupplier() =>
        Conflict(UseEquipmentCosts, "Fuel and equipment suppliers are recorded in site equipment, so the cost is counted once. Record it there.");

    /// <summary>The company policy refuses a price above its Price Control range outright.</summary>
    public static ProblemHttpResult PriceBlocked(string line, decimal unitPrice, decimal maxPrice) =>
        Conflict(PriceAboveRange, $"Line {line}: the unit price {unitPrice:0.00} is above the highest reference price {maxPrice:0.00}. The company policy doesn't allow it.");

    public static ProblemHttpResult PriceExceptionIsPending(int exceptionId) =>
        Conflict(PriceExceptionPending, $"Price exception #{exceptionId} on this invoice waits for the Executive's decision in Price Control.");

    public static ProblemHttpResult PriceExceptionWasRejected(int exceptionId) =>
        Conflict(PriceExceptionRejected, $"The Executive rejected the price (price exception #{exceptionId}): return the invoice to the supplier or take a credit note.");

    public static ProblemHttpResult NotAMember() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, NotOnProject, "Goods are received by a member of the project's team.");

    public static ProblemHttpResult Received() =>
        Conflict(HasReceipts, "Goods were received on this order: revise the remaining quantities instead of cancelling.");

    public static ProblemHttpResult TryAgainLater() =>
        ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, Busy, "The project's purchasing is being changed by someone else. Try again in a moment.");

    public static ProblemHttpResult DuplicateReceipt(string deliveryNote) =>
        Conflict(ReceiptExists, $"Delivery note {deliveryNote} is already recorded on this order.");

    public static ProblemHttpResult NotAnInspector() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, NotInspector, "A delivery is inspected by the project's manager, an Accountant or an Executive.");

    public static ProblemHttpResult OwnReceipt() =>
        Conflict(OwnRecord, "You recorded this delivery, so someone else inspects it.");

    public static ProblemHttpResult KeyUsedElsewhere() =>
        Conflict(IdempotencyKeyReused, "This idempotencyKey was already used for a different document.");

    public static ProblemHttpResult OwnSupplyRequest() =>
        Conflict(OwnRecord, "You made this supply request, so someone else reviews it.");

    public static ProblemHttpResult NotASupplyReviewer() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, SupplyReviewer, "A supply request is decided by an Accountant or an Executive, who also chooses who pays it.");

    public static ProblemHttpResult FundingIsLocked() =>
        Conflict(FundingLocked, "Money is already paid or asked for on this order from the current source: its funding can't change now.");

    private static ProblemHttpResult Conflict(string code, string title) => ApiProblem.Create(StatusCodes.Status409Conflict, code, title);
}
