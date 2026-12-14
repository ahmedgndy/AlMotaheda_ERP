using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Fleet.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Fleet.Common;

/// <summary>The Fleet module's error responses. Shared codes come from <see cref="ApiProblem"/>.</summary>
internal static class FleetProblems
{
    public const string ProjectCompleted = "project_completed";
    public const string OwnRecord = "own_record";
    public const string InvalidStatus = "invalid_status";
    public const string Busy = "busy";
    public const string AssetNoTaken = "asset_no_taken";
    public const string EquipmentAssigned = "equipment_assigned";
    public const string EquipmentUnavailable = "equipment_unavailable";
    public const string NeverOnProject = "never_on_project";
    public const string AlreadyPaid = "already_paid";
    public const string PaymentRequested = "payment_requested";
    public const string AdjustmentOpen = "adjustment_open";
    public const string AdjustmentBelowPaid = "adjustment_below_paid";
    public const string CostBeingPaid = "cost_being_paid";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string NotPaid = "not_paid";
    public const string ItemInactive = "item_inactive";
    public const string ItemGone = "item_removed";
    public const string PlateTaken = "plate_taken";
    public const string DriverAssigned = "driver_assigned";
    public const string NotTheDriver = "not_the_driver";
    public const string NoDriverOnDate = "no_driver_on_date";
    public const string EvidenceRequired = "evidence_required";
    public const string FileTypeNotAllowed = "file_type_not_allowed";
    public const string FileTooLargeCode = "file_too_large";
    public const string EmptyFileCode = "file_empty";
    public const string StorageUnavailable = "storage_unavailable";
    public const string BadAttachmentsCode = "attachments_invalid";
    public const string AlreadyReferred = "already_referred";
    public const string ExecutiveRequired = "executive_required";
    public const string PriceAboveRange = "price_above_range";
    public const string PriceExceptionPending = "price_exception_pending";
    public const string PriceExceptionRejected = "price_exception_rejected";
    public const string NotVehicle = "not_a_vehicle";
    public const string AlreadyPosted = "already_posted";
    public const string VehicleTrackingNoticeNotAccepted = "vehicle_tracking_notice_not_accepted";
    public const string FuelClaimOutstanding = "fuel_claim_outstanding";
    public const string RentalActive = "rental_active";
    public const string ExtensionPending = "extension_pending";
    public const string ExtensionStale = "extension_stale";
    public const string ExceedsCommitment = "exceeds_commitment";
    public const string SerialNoTaken = "serial_no_taken";
    public const string EquipmentRequested = "equipment_requested";
    public const string RequestNotOpen = "request_not_open";
    public const string RequestNotStartable = "request_not_startable";
    public const string RequestStartsLater = "request_starts_later";
    public const string EarlierStagePending = "earlier_stage_pending";
    public const string FinancialReviewerRequired = "financial_reviewer_required";
    public const string AlreadyDecided = "already_decided";
    public const string RegistrationPending = "registration_pending";
    public const string RatePending = "rate_pending";
    public const string MethodLocked = "pricing_method_locked";

    public static ValidationProblem Validation(ValidationErrors errors) => ApiProblem.Validation(errors.ToDictionary());

    /// <summary>
    /// The project doesn't exist, or the caller may not see it. Both get the same answer, so a guessed id
    /// reveals nothing.
    /// </summary>
    public static ProblemHttpResult ProjectNotFound() => ApiProblem.NotFoundResult("The project was not found.");

    public static ProblemHttpResult NotFound(string what) => ApiProblem.NotFoundResult($"The {what} was not found.");

    public static ProblemHttpResult EquipmentNotFound() => NotFound("equipment");

    public static ProblemHttpResult AssignmentNotFound() => NotFound("assignment");

    public static ProblemHttpResult AdjustmentNotFound() => NotFound("adjustment");

    public static ProblemHttpResult ExecutiveOnly() =>
        ApiProblem.ForbiddenResult("Only a currently signed-in Executive can decide a correction.");

    /// <summary>One correction of a cost waits for a decision at a time.</summary>
    public static ProblemHttpResult AdjustmentAlreadyOpen() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, AdjustmentOpen, "A correction of this cost is already waiting for a decision.");

    public static ProblemHttpResult AdjustmentBelowZero() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, AdjustmentBelowPaid, "The corrected amount can't be negative.");

    /// <summary>A credit cost is paid once for its full amount (decision F2): once requested or paid it isn't corrected.</summary>
    public static ProblemHttpResult BeingPaid() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, CostBeingPaid,
            "This cost is paid or its payment is requested, so it can't be corrected. Void the payment or cancel the request first.");

    public static ProblemHttpResult CostNotFound() => NotFound("equipment cost");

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

    public static ProblemHttpResult AssetNoAlreadyUsed() =>
        Conflict(AssetNoTaken, "Another machine already has this asset number.");

    /// <summary>The machine has an open assignment, on this project or another one.</summary>
    public static ProblemHttpResult AlreadyAssigned() =>
        Conflict(EquipmentAssigned, "This machine is already on a project. End that assignment first.");

    /// <summary>Only a machine in service can be sent to a project.</summary>
    public static ProblemHttpResult Unavailable(string status) =>
        Conflict(EquipmentUnavailable, $"This machine is {status}. Only a machine in service can be sent to a project.");

    public static ProblemHttpResult NotOnProject() =>
        Conflict(NeverOnProject, "This machine has never been on this project, so it can't have costs here.");

    public static ProblemHttpResult InactiveItem() =>
        Conflict(ItemInactive, "This work item is inactive. Equipment costs can't be newly linked to it.");

    /// <summary>The work item was deleted by someone else between our check and our save.</summary>
    public static ProblemHttpResult ItemRemoved() =>
        Conflict(ItemGone, "The work item was removed while you were saving. Reload the items and try again.");

    /// <summary>An open payment request already covers this cost; it is paid, rejected or cancelled first.</summary>
    public static ProblemHttpResult PaymentAlreadyRequested() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, PaymentRequested, "A payment request for this cost is already waiting.");

    /// <summary>The same form (same cost and row version) was sent again with different details.</summary>
    public static ProblemHttpResult KeyUsedElsewhere() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, IdempotencyKeyReused, "This payment form was already sent with different details. Reload the cost and try again.");

    public static ProblemHttpResult PaymentAlreadyRecorded() =>
        Conflict(AlreadyPaid, "This cost is already paid. Void the payment first if it was wrong.");

    public static ProblemHttpResult NoPayment() =>
        Conflict(NotPaid, "This cost has no payment to void.");

    /// <summary>Recording and fixing equipment costs needs equipment Create or equipment Edit.</summary>
    public static ProblemHttpResult RecordingNeedsCreateOrEdit() =>
        ApiProblem.ForbiddenResult("Recording an equipment cost needs equipment Create or equipment Edit.");

    public static ProblemHttpResult NotTheRecorder() =>
        ApiProblem.ForbiddenResult("Only the person who recorded this cost can change it.");

    public static ProblemHttpResult VehicleNotFound() => NotFound("vehicle");
    public static ProblemHttpResult DriverAssignmentNotFound() => NotFound("driver assignment");
    public static ProblemHttpResult ClaimNotFound() => NotFound("vehicle expense claim");
    public static ProblemHttpResult ViolationNotFound() => NotFound("vehicle violation");
    public static ProblemHttpResult AttachmentNotFound() => NotFound("attachment");

    public static ProblemHttpResult PlateAlreadyUsed() => Conflict(PlateTaken, "Another vehicle already has this plate.");

    public static ProblemHttpResult DriverAlreadyAssigned() => Conflict(DriverAssigned, "This vehicle already has a driver. End that assignment first.");

    public static ProblemHttpResult NotAVehicle() => Conflict(NotVehicle, "This equipment is not a vehicle.");

    /// <summary>A claim is made by the vehicle's driver on that day; nobody claims against another vehicle's custody.</summary>
    public static ProblemHttpResult NotTheVehiclesDriver() =>
        ApiProblem.ForbiddenResult("Only the driver assigned to this vehicle on the expense date (or a fleet manager on their behalf) can claim against its custody.");

    public static ProblemHttpResult NobodyDrove(DateOnly date) =>
        Conflict(NoDriverOnDate, $"No driver was assigned to this vehicle on {date:yyyy-MM-dd}.");

    public static ProblemHttpResult EvidenceMissing(string what) =>
        ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, EvidenceRequired, $"A claim needs {what} before it can be submitted.");

    public static ProblemHttpResult TypeNotAllowed(string allowed) =>
        ApiProblem.Create(StatusCodes.Status415UnsupportedMediaType, FileTypeNotAllowed, $"The file type is not accepted. Allowed: {allowed}.");

    public static ProblemHttpResult TooLarge(long maxBytes) =>
        ApiProblem.Create(StatusCodes.Status413PayloadTooLarge, FileTooLargeCode, $"The file is larger than the limit of {maxBytes / (1024 * 1024)} MB.");

    public static ProblemHttpResult EmptyFile() => ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, EmptyFileCode, "The file is empty.");

    public static ProblemHttpResult StorageDown() =>
        ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, StorageUnavailable, "The evidence folder can't be used right now. Try again in a moment.");

    public static ProblemHttpResult BadAttachments(string title) => ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, BadAttachmentsCode, title);

    public static ProblemHttpResult ReferredAlready() => Conflict(AlreadyReferred, "This record was already referred to HR.");

    public static ProblemHttpResult NeedsExecutive() =>
        ApiProblem.ForbiddenResult("Only a currently signed-in Executive can decide this claim (escalated, or above the policy's limit).");

    public static ProblemHttpResult AboveRangeBlocked(decimal unitPrice, decimal maxPrice) =>
        Conflict(PriceAboveRange, $"The price per litre {unitPrice:0.00} is above the highest reference price {maxPrice:0.00}. The company policy refuses it.");

    public static ProblemHttpResult PriceCasePending() =>
        Conflict(PriceExceptionPending, "The price of this claim waits for the Executive's decision in Price Control.");

    public static ProblemHttpResult PriceCaseRejected() =>
        Conflict(PriceExceptionRejected, "The Executive rejected the price of this claim. It can't be approved at this price.");

    /// <summary>
    /// The vehicle already has a fuel claim not reviewed to the end (waiting for review, or returned for correction):
    /// a new one waits until it is approved or rejected. Carries the claim's id, number and status so the phone can
    /// open it (the claim of another driver is shown by number only).
    /// </summary>
    public static ProblemHttpResult OutstandingFuelClaim(int claimId, string number, string status) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"This vehicle already has fuel claim {number} ({status}) waiting. A new fuel claim can be made once it is approved or rejected.",
            extensions: new Dictionary<string, object?> { [ApiProblem.CodeKey] = FuelClaimOutstanding, ["claimId"] = claimId, ["claimNumber"] = number, ["claimStatus"] = status });

    public static ProblemHttpResult PostedAlready() => Conflict(AlreadyPosted, "This claim was already posted to the vehicle's custody.");

    public static ProblemHttpResult RentalNotFound() => NotFound("rental agreement");

    /// <summary>The three review stages run in order (owner request, 2026-12-14): a later one waits for the earlier.</summary>
    public static ProblemHttpResult StageWaiting(ReviewStage waiting) =>
        Conflict(EarlierStagePending, waiting == ReviewStage.Registration
            ? "The machine's registration is still waiting for review (stage 1). Review it first."
            : "The rental's rate is still waiting for review (stage 2). Review it first.");

    /// <summary>Rates and usage charges are reviewed by an Accountant or an Executive (owner rule, 2026-12-14).</summary>
    public static ProblemHttpResult FinancialReviewerOnly() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, FinancialReviewerRequired, "Only an Accountant or an Executive reviews rental rates and usage charges.");

    /// <summary>The first decision is final: a second reviewer sees who decided and when, and can't decide again.</summary>
    public static ProblemHttpResult DecidedAlready(string status, string? byName, string? role, DateTime? at) =>
        Conflict(AlreadyDecided, byName is null
            ? $"This was already decided: {status}."
            : $"This was already decided: {status} by {byName}{(role is null ? "" : $" ({role})")} on {at:yyyy-MM-dd HH:mm} UTC.");

    /// <summary>A machine still in review is not offered to other agreements.</summary>
    public static ProblemHttpResult MachineInReview() =>
        Conflict(RegistrationPending, "This machine's registration is waiting for review. It can be rented once it is approved.");

    /// <summary>A rate revision waits for review: one at a time.</summary>
    public static ProblemHttpResult RateWaiting() =>
        Conflict(RatePending, "A rate change of this rental is already waiting for review. Wait for the decision, or correct it if it was sent back.");

    /// <summary>The pricing method can't change once work is recorded in it.</summary>
    public static ProblemHttpResult PricingMethodLocked() =>
        Conflict(MethodLocked, "Work is already recorded in this pricing method, so only the rate and terms can change. Return the machine and start a new agreement for another method.");

    public static ProblemHttpResult RentalChangeNotFound() => NotFound("rental change");

    /// <summary>A machine is rented under one active agreement at a time.</summary>
    public static ProblemHttpResult RentalAlreadyActive() =>
        Conflict(RentalActive, "This machine already has an active rental agreement. Record its return first.");

    /// <summary>An extension waits for a decision: decide it before another extension or the return.</summary>
    public static ProblemHttpResult ExtensionWaiting() =>
        Conflict(ExtensionPending, "An extension of this rental is waiting for a decision. Approve or reject it first.");

    /// <summary>The expected end moved after the extension was requested, so it no longer extends the current period.</summary>
    public static ProblemHttpResult ExtensionOutdated() =>
        Conflict(ExtensionStale, "The rental's expected end changed after this extension was requested. Reject it and request it again.");

    /// <summary>A rental invoice above what the agreement commits: an extension or charge must be approved first.</summary>
    public static ProblemHttpResult AboveCommitment(decimal billable) =>
        Conflict(ExceedsCommitment, $"This invoice is above what the rental agreement commits ({billable:0.00} is left). Request and approve an extension or a charge first.");

    /// <summary>A unit price above its reference range under the Block policy.</summary>
    public static ProblemHttpResult PriceBlocked(decimal unitPrice, decimal maxPrice, string unit) =>
        Conflict(PriceAboveRange, $"The price per {unit} {unitPrice:0.00} is above the highest reference price {maxPrice:0.00}. The company policy refuses it.");

    public static ProblemHttpResult CostPriceCasePending() =>
        Conflict(PriceExceptionPending, "The price of this cost waits for the Executive's decision in Price Control.");

    public static ProblemHttpResult CostPriceCaseRejected() =>
        Conflict(PriceExceptionRejected, "The Executive rejected the price of this cost. It can't be approved at this price; return it to be fixed.");

    public static ProblemHttpResult SerialNoAlreadyUsed(string assetNo) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"Machine {assetNo} already has this serial number. Choose it from the register instead of adding it again.",
            extensions: new Dictionary<string, object?> { [ApiProblem.CodeKey] = SerialNoTaken, ["assetNo"] = assetNo });

    public static ProblemHttpResult RequestNotFound() => NotFound("equipment request");

    public static ProblemHttpResult NotTheRequester() =>
        ApiProblem.ForbiddenResult("Only the person who made this request can change or withdraw it.");

    /// <summary>Another request already asks for this machine over an overlapping period (waiting, or approved and not started).</summary>
    public static ProblemHttpResult MachineAlreadyRequested(string number) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"Request {number} already asks for this machine over these dates.",
            extensions: new Dictionary<string, object?> { [ApiProblem.CodeKey] = EquipmentRequested, ["requestNumber"] = number });

    /// <summary>The request is no longer waiting for this step (decided, withdrawn or already started).</summary>
    public static ProblemHttpResult RequestClosed(string status) =>
        Conflict(RequestNotOpen, $"This request is {status}: it can't be changed or decided now.");

    public static ProblemHttpResult RequestNotApproved(string status) =>
        Conflict(RequestNotStartable, $"This request is {status}: only an approved request can start.");

    public static ProblemHttpResult StartsLater(DateOnly startDate) =>
        Conflict(RequestStartsLater, $"This request starts on {startDate:yyyy-MM-dd}: the machine can be put on the project from that day.");

    public static ProblemHttpResult RequestPriceCasePending() =>
        Conflict(PriceExceptionPending, "The rate of this request waits for the Executive's decision in Price Control.");

    public static ProblemHttpResult RequestPriceCaseRejected() =>
        Conflict(PriceExceptionRejected, "The Executive rejected the rate of this request. Return it to the requester with a new rate, or reject it.");

    /// <summary>Another change to the same records held its lock for too long; safe to retry.</summary>
    public static ProblemHttpResult TryAgainLater() =>
        ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, Busy, "Another change is still running. Try again in a moment.");

    /// <summary>Positions from a phone where the driver hasn't accepted the current tracking notice: nothing is kept.</summary>
    public static ProblemHttpResult TrackingNoticeNotAccepted() =>
        Conflict(VehicleTrackingNoticeNotAccepted, "Accept the vehicle tracking notice on this phone first. Nothing was stored.");
}
