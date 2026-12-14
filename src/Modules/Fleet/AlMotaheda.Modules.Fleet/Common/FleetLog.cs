using Microsoft.Extensions.Logging;

namespace AlMotaheda.Modules.Fleet.Common;

/// <summary>
/// Audit events of the equipment register, assignments and equipment costs (event ids 5001 to 5999). Until the
/// platform AuditLog table exists, these entries are the record of who changed what.
/// </summary>
/// <remarks>Ids and code names only: never names, notes, references or amounts.</remarks>
internal sealed partial class FleetLog(ILogger<FleetLog> logger)
{
    private readonly ILogger<FleetLog> _logger = logger;

    [LoggerMessage(EventId = 5001, Level = LogLevel.Information, Message = "User {ActorId} registered equipment {EquipmentId} ({Ownership})")]
    public partial void EquipmentCreated(int actorId, int equipmentId, string ownership);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Information, Message = "User {ActorId} updated equipment {EquipmentId}: changed {ChangedFields}; status {OldStatus} -> {NewStatus}")]
    public partial void EquipmentUpdated(int actorId, int equipmentId, string changedFields, string oldStatus, string newStatus);

    [LoggerMessage(EventId = 5011, Level = LogLevel.Information, Message = "User {ActorId} set rental terms {RentalId} on equipment {EquipmentId} from supplier {SupplierId}; closed terms {ClosedRentalId}")]
    public partial void RentalTermsSet(int actorId, int equipmentId, int rentalId, int supplierId, int? closedRentalId);

    [LoggerMessage(EventId = 5012, Level = LogLevel.Information, Message = "User {ActorId} closed rental terms {RentalId} on equipment {EquipmentId}")]
    public partial void RentalTermsClosed(int actorId, int equipmentId, int rentalId);

    [LoggerMessage(EventId = 5021, Level = LogLevel.Information, Message = "User {ActorId} assigned equipment {EquipmentId} to project {ProjectId} (assignment {AssignmentId})")]
    public partial void EquipmentAssigned(int actorId, int projectId, int equipmentId, int assignmentId);

    [LoggerMessage(EventId = 5022, Level = LogLevel.Information, Message = "User {ActorId} ended assignment {AssignmentId} of equipment {EquipmentId} on project {ProjectId}")]
    public partial void AssignmentEnded(int actorId, int projectId, int equipmentId, int assignmentId);

    [LoggerMessage(EventId = 5023, Level = LogLevel.Information, Message = "User {ActorId} set work item {ProjectItemId} on assignment {AssignmentId} on project {ProjectId}; was {OldItemId}")]
    public partial void AssignmentItemSet(int actorId, int projectId, int assignmentId, int? projectItemId, int? oldItemId);

    [LoggerMessage(EventId = 5031, Level = LogLevel.Information, Message = "User {ActorId} recorded equipment cost {CostId} ({Type}, {Channel}) for equipment {EquipmentId} on project {ProjectId}")]
    public partial void CostRecorded(int actorId, int projectId, int costId, int equipmentId, string type, string channel);

    [LoggerMessage(EventId = 5032, Level = LogLevel.Information, Message = "User {ActorId} resubmitted equipment cost {CostId} on project {ProjectId}; was {OldStatus}")]
    public partial void CostResubmitted(int actorId, int projectId, int costId, string oldStatus);

    [LoggerMessage(EventId = 5033, Level = LogLevel.Information, Message = "User {ActorId} reviewed equipment cost {CostId} on project {ProjectId}: {NewStatus}")]
    public partial void CostReviewed(int actorId, int projectId, int costId, string newStatus);

    [LoggerMessage(EventId = 5034, Level = LogLevel.Information, Message = "User {ActorId} moved approved equipment cost {CostId} on project {ProjectId} from work item {OldItemId} to {ProjectItemId}")]
    public partial void CostItemMoved(int actorId, int projectId, int costId, int? oldItemId, int? projectItemId);

    [LoggerMessage(EventId = 5035, Level = LogLevel.Information, Message = "Price case of equipment cost {CostId}: {Status} by user {ActorId}")]
    public partial void CostPriceCaseDecided(int actorId, int costId, string status);

    [LoggerMessage(EventId = 5041, Level = LogLevel.Information, Message = "User {ActorId} recorded the payment of equipment cost {CostId} on project {ProjectId} ({Method})")]
    public partial void CostPaid(int actorId, int projectId, int costId, string method);

    [LoggerMessage(EventId = 5042, Level = LogLevel.Information, Message = "User {ActorId} voided the payment of equipment cost {CostId} on project {ProjectId}")]
    public partial void CostPaymentVoided(int actorId, int projectId, int costId);

    [LoggerMessage(EventId = 5043, Level = LogLevel.Information, Message = "User {ActorId} requested payment {RequestId} of equipment cost {CostId} on project {ProjectId}")]
    public partial void CostPaymentRequested(int actorId, int projectId, int costId, int requestId);

    [LoggerMessage(EventId = 5044, Level = LogLevel.Information, Message = "User {ActorId} asked to correct equipment cost {CostId} on project {ProjectId} (adjustment {AdjustmentId})")]
    public partial void CostAdjustmentRequested(int actorId, int projectId, int costId, int adjustmentId);

    [LoggerMessage(EventId = 5045, Level = LogLevel.Information, Message = "User {ActorId} decided adjustment {AdjustmentId} of equipment cost {CostId} on project {ProjectId}: {Outcome}")]
    public partial void CostAdjustmentDecided(int actorId, int projectId, int costId, int adjustmentId, string outcome);

    [LoggerMessage(EventId = 5051, Level = LogLevel.Information, Message = "User {ActorId} rented equipment {EquipmentId} for project {ProjectId} (agreement {AgreementId}, owner {OwnerId})")]
    public partial void RentalAgreementCreated(int actorId, int projectId, int equipmentId, int agreementId, int ownerId);

    [LoggerMessage(EventId = 5052, Level = LogLevel.Information, Message = "User {ActorId} requested {Kind} {ChangeId} of rental agreement {AgreementId} on project {ProjectId}")]
    public partial void RentalChangeRequested(int actorId, int projectId, int agreementId, int changeId, string kind);

    [LoggerMessage(EventId = 5053, Level = LogLevel.Information, Message = "User {ActorId} decided rental change {ChangeId} of agreement {AgreementId} on project {ProjectId}: {Outcome}")]
    public partial void RentalChangeDecided(int actorId, int projectId, int agreementId, int changeId, string outcome);

    [LoggerMessage(EventId = 5054, Level = LogLevel.Information, Message = "User {ActorId} recorded the return of rental agreement {AgreementId} on project {ProjectId} ({Condition}); ended assignment {AssignmentId}")]
    public partial void RentalReturned(int actorId, int projectId, int agreementId, string condition, int? assignmentId);

    [LoggerMessage(EventId = 5091, Level = LogLevel.Warning, Message = "User {ActorId} was refused {Action}: {Reason}")]
    public partial void ActionRefused(int? actorId, string action, string reason);

    [LoggerMessage(EventId = 5101, Level = LogLevel.Information, Message = "User {ActorId} registered vehicle {VehicleId}")]
    public partial void VehicleCreated(int actorId, int vehicleId);

    [LoggerMessage(EventId = 5102, Level = LogLevel.Information, Message = "User {ActorId} updated vehicle {VehicleId}")]
    public partial void VehicleUpdated(int actorId, int vehicleId);

    [LoggerMessage(EventId = 5111, Level = LogLevel.Information, Message = "User {ActorId} assigned driver {DriverEmployeeId} to vehicle {VehicleId} (assignment {AssignmentId})")]
    public partial void DriverAssigned(int actorId, int vehicleId, int driverEmployeeId, int assignmentId);

    [LoggerMessage(EventId = 5112, Level = LogLevel.Information, Message = "User {ActorId} ended driver assignment {AssignmentId} of vehicle {VehicleId}")]
    public partial void DriverAssignmentEnded(int actorId, int vehicleId, int assignmentId);

    [LoggerMessage(EventId = 5121, Level = LogLevel.Information, Message = "User {ActorId} wrote vehicle custody entry {EntryId} ({Kind}) on vehicle {VehicleId} from {SourceType} {SourceId}")]
    public partial void VehicleCustodyWritten(int actorId, int vehicleId, int entryId, string kind, string sourceType, int sourceId);

    [LoggerMessage(EventId = 5131, Level = LogLevel.Information, Message = "User {ActorId} submitted vehicle expense {ExpenseId} ({Type}) on vehicle {VehicleId}, {FlagCount} flags, {AlertCount} alerts")]
    public partial void ClaimSubmitted(int actorId, int vehicleId, int expenseId, string type, int flagCount, int alertCount);

    [LoggerMessage(EventId = 5132, Level = LogLevel.Information, Message = "User {ActorId} reviewed vehicle expense {ExpenseId}: {Outcome}")]
    public partial void ClaimReviewed(int actorId, int expenseId, string outcome);

    [LoggerMessage(EventId = 5133, Level = LogLevel.Information, Message = "User {ActorId} referred vehicle expense {ExpenseId} to HR (referral {ReferralId})")]
    public partial void ClaimReferred(int actorId, int expenseId, int referralId);

    [LoggerMessage(EventId = 5141, Level = LogLevel.Information, Message = "User {ActorId} uploaded fleet attachment {AttachmentId} ({Purpose})")]
    public partial void AttachmentUploaded(int actorId, int attachmentId, string purpose);

    [LoggerMessage(EventId = 5142, Level = LogLevel.Warning, Message = "User {ActorId} upload refused: {Reason}")]
    public partial void UploadRefused(int actorId, string reason);

    [LoggerMessage(EventId = 5143, Level = LogLevel.Error, Message = "The fleet evidence store failed")]
    public partial void StorageFailed(Exception exception);

    [LoggerMessage(EventId = 5151, Level = LogLevel.Information, Message = "User {ActorId} recorded violation {ViolationId} on vehicle {VehicleId} (driver {DriverEmployeeId})")]
    public partial void ViolationRecorded(int actorId, int vehicleId, int violationId, int? driverEmployeeId);

    [LoggerMessage(EventId = 5152, Level = LogLevel.Information, Message = "User {ActorId} reviewed violation {ViolationId}: {Outcome}")]
    public partial void ViolationReviewed(int actorId, int violationId, string outcome);

    [LoggerMessage(EventId = 5153, Level = LogLevel.Information, Message = "User {ActorId} referred violation {ViolationId} to HR (referral {ReferralId})")]
    public partial void ViolationReferred(int actorId, int violationId, int referralId);

    // Vehicle GPS (ids and counts only: never a position).
    [LoggerMessage(EventId = 5201, Level = LogLevel.Information, Message = "User {UserId} accepted the vehicle tracking notice version {PolicyVersion} on device row {DeviceRowId}")]
    public partial void TrackingPolicyAccepted(int userId, int policyVersion, int deviceRowId);

    [LoggerMessage(EventId = 5202, Level = LogLevel.Information, Message = "User {UserId} uploaded vehicle positions: {Accepted} stored, {Duplicates} already stored, {Rejected} refused, {Heartbeats} heartbeats")]
    public partial void TrackingBatch(int userId, int accepted, int duplicates, int rejected, int heartbeats);

    [LoggerMessage(EventId = 5203, Level = LogLevel.Warning, Message = "Vehicle {VehicleId} stopped reporting positions; {Recipients} people told")]
    public partial void VehicleSilent(int vehicleId, int recipients);

    [LoggerMessage(EventId = 5204, Level = LogLevel.Information, Message = "Vehicle {VehicleId} reports positions again")]
    public partial void VehicleReporting(int vehicleId);

    [LoggerMessage(EventId = 5205, Level = LogLevel.Error, Message = "The vehicle tracking monitor round failed; it runs again on the next round")]
    public partial void TrackingMonitorFailed(Exception exception);

    [LoggerMessage(EventId = 5206, Level = LogLevel.Information, Message = "User {ActorId} turned vehicle tracking {State} for vehicle {VehicleId}")]
    public partial void VehicleTrackingSwitched(int actorId, int vehicleId, string state);

    [LoggerMessage(EventId = 5207, Level = LogLevel.Information, Message = "Deleted {Count} vehicle positions older than {Days} days")]
    public partial void OldPositionsDeleted(int count, int days);
    [LoggerMessage(EventId = 5061, Level = LogLevel.Information, Message = "User {ActorId} requested equipment ({Kind}) for project {ProjectId}: request {RequestId}")]
    public partial void EquipmentRequested(int actorId, int projectId, string kind, int requestId);

    [LoggerMessage(EventId = 5062, Level = LogLevel.Information, Message = "User {ActorId} {Decision} equipment request {RequestId} on project {ProjectId}")]
    public partial void EquipmentRequestDecided(int actorId, int projectId, int requestId, string decision);

    [LoggerMessage(EventId = 5063, Level = LogLevel.Information, Message = "User {ActorId} started equipment request {RequestId} on project {ProjectId}: machine {EquipmentId}, stay {AssignmentId}, agreement {AgreementId}")]
    public partial void EquipmentRequestStarted(int actorId, int projectId, int requestId, int equipmentId, int assignmentId, int? agreementId);

    [LoggerMessage(EventId = 5064, Level = LogLevel.Information, Message = "User {ActorId} resubmitted equipment request {RequestId} on project {ProjectId} (round {Round})")]
    public partial void EquipmentRequestResubmitted(int actorId, int projectId, int requestId, int round);

    [LoggerMessage(EventId = 5065, Level = LogLevel.Information, Message = "User {ActorId} withdrew equipment request {RequestId} on project {ProjectId}")]
    public partial void EquipmentRequestCancelled(int actorId, int projectId, int requestId);

    [LoggerMessage(EventId = 5066, Level = LogLevel.Information, Message = "The Executive decided the price case of equipment request {RequestId}: {Status}")]
    public partial void EquipmentRequestPriceDecided(int requestId, string status);

    [LoggerMessage(EventId = 5301, Level = LogLevel.Information, Message = "User {ActorId} {Action} equipment owner {OwnerId}")]
    public partial void OwnerSaved(int actorId, int ownerId, string action);

    [LoggerMessage(EventId = 5302, Level = LogLevel.Information, Message = "User {ActorId} recorded {Kind} {RecordId} on rental agreement {AgreementId} of project {ProjectId}: {Status}")]
    public partial void OwnerRecordSaved(int actorId, int projectId, int agreementId, string kind, int recordId, string status);

    [LoggerMessage(EventId = 5303, Level = LogLevel.Information, Message = "User {ActorId} set {Kind} {RecordId} on rental agreement {AgreementId} of project {ProjectId} to {Status}")]
    public partial void OwnerRecordReviewed(int actorId, int projectId, int agreementId, string kind, int recordId, string status);

    [LoggerMessage(EventId = 5304, Level = LogLevel.Information, Message = "User {ActorId} requested owner payment request {RequestId} of {Amount} to equipment owner {OwnerId} ({Funding})")]
    public partial void OwnerPaymentRequested(int actorId, int ownerId, int requestId, decimal amount, string funding);

    [LoggerMessage(EventId = 5305, Level = LogLevel.Information, Message = "Owner payment {PaymentId} written for request {RequestId} to equipment owner {OwnerId}: {Amount}")]
    public partial void OwnerPaymentWritten(int paymentId, int requestId, int ownerId, decimal amount);

    [LoggerMessage(EventId = 5306, Level = LogLevel.Information, Message = "Owner payment {PaymentId} of request {RequestId} voided")]
    public partial void OwnerPaymentVoided(int paymentId, int requestId);

    [LoggerMessage(EventId = 5312, Level = LogLevel.Information, Message = "Price case of equipment operation {UsageId}: {Status} by user {ActorId}")]
    public partial void UsagePriceCaseDecided(int actorId, int usageId, string status);

    [LoggerMessage(EventId = 5311, Level = LogLevel.Information, Message = "User {ActorId} ({Role}) {Action} {Stage} {SubjectId} of equipment {EquipmentId} (agreement {AgreementId})")]
    public partial void ReviewStep(int actorId, string role, string action, string stage, int subjectId, int equipmentId, int? agreementId);
}
