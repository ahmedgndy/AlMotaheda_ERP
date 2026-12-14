using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.BuildingBlocks.Data;

/// <summary>
/// Notifications a module asks for itself, for an event whose recipients the record doesn't name (a new supplier for
/// the Executives and Accountants, a submitted payment request for its approvers). They are queued on the module's
/// context and written by <see cref="AuditTrailInterceptor"/> as one <see cref="PlatformTables.NoticesRequestedMessage"/>
/// outbox message in the transaction of the next save, so a refused or rolled-back operation never announces
/// anything; the Platform module stores and delivers them after the commit, like the rule-made ones.
/// </summary>
/// <remarks>
/// Use it for an event the rule table (Platform <c>NotificationRules</c>) can't express. The actor is never told about
/// their own action; a recipient listed twice is told once.
/// </remarks>
public static class BusinessNotices
{
    private static readonly ConditionalWeakTable<DbContext, List<QueuedNotice>> Queued = new();

    /// <summary>
    /// Tells <paramref name="recipients"/> about <paramref name="record"/> once the next save of <paramref name="db"/>
    /// commits. <paramref name="record"/> is the entity the notice opens (its type name and key, read after the save, so
    /// a new record's generated key is known).
    /// </summary>
    public static void Notify(
        this DbContext db, IEnumerable<int> recipients, int? actorUserId, string type, object record, int? projectId, string titleAr, string titleEn)
    {
        var people = recipients.Where(recipient => recipient != actorUserId).Distinct().ToList();
        if (people.Count > 0)
        {
            Queued.GetOrCreateValue(db).Add(new QueuedNotice(people, type, record, projectId, titleAr, titleEn));
        }
    }

    /// <summary>The notices queued on <paramref name="db"/>, removed from the queue.</summary>
    internal static List<QueuedNotice> Take(DbContext db)
    {
        if (!Queued.TryGetValue(db, out var queued) || queued.Count == 0)
        {
            return [];
        }

        Queued.Remove(db);
        return queued;
    }

    internal sealed record QueuedNotice(IReadOnlyList<int> Recipients, string Type, object Record, int? ProjectId, string TitleAr, string TitleEn);
}

/// <summary>The payload of the <see cref="PlatformTables.NoticesRequestedMessage"/> outbox message.</summary>
public sealed record NoticesRequestedPayload(IReadOnlyList<NoticeRequest> Notices);

/// <summary>One notification to one person, as a module asked for it (<see cref="BusinessNotices.Notify"/>).</summary>
/// <param name="EntityType">The entity type name the notice opens, for example <c>Supplier</c>.</param>
/// <param name="EntityKey">Its primary key.</param>
public sealed record NoticeRequest(int RecipientUserId, string Type, string EntityType, string EntityKey, int? ProjectId, string TitleAr, string TitleEn);

/// <summary>The types of the notices modules ask for (<see cref="BusinessNotices"/>); the app picks icons and screens by them.</summary>
public static class NoticeTypes
{
    public const string SupplierRegistered = "SupplierRegistered";
    /// <summary>An engineer registered a supplier for review: told to the people who may decide it.</summary>
    public const string SupplierSubmitted = "SupplierSubmitted";
    /// <summary>A registered supplier was approved or rejected: told to the person who registered it.</summary>
    public const string SupplierApproved = "SupplierApproved";
    public const string SupplierRejected = "SupplierRejected";
    public const string SubcontractorRegistered = "SubcontractorRegistered";
    public const string PaymentRequestSubmitted = "PaymentRequestSubmitted";
    public const string PaymentRequestToPay = "PaymentRequestToPay";
    public const string SalarySheetSubmitted = "SalarySheetSubmitted";
    public const string DailyReportSubmitted = "DailyReportSubmitted";
    public const string RequisitionSubmitted = "RequisitionSubmitted";
    public const string RequisitionToReview = "RequisitionToReview";
    public const string ClaimResubmitted = "ClaimResubmitted";
    public const string ClaimEscalatedToExecutive = "ClaimEscalatedToExecutive";
    public const string PriceProposalSubmitted = "PriceProposalSubmitted";
    public const string ProjectMemberAdded = "ProjectMemberAdded";
    public const string EquipmentCostRecorded = "EquipmentCostRecorded";
    public const string EquipmentRequestSubmitted = "EquipmentRequestSubmitted";
    /// <summary>A rental agreement a manager created directly (needs no Executive approval): the Executives are told, for visibility only (G11).</summary>
    public const string EquipmentRentalCreated = "EquipmentRentalCreated";

    /// <summary>A rented machine, rate or usage waits for its review (stage 1, 2 or 3), or its review was decided.</summary>
    public const string EquipmentReviewWaiting = "EquipmentReviewWaiting";
    public const string EquipmentReviewDecided = "EquipmentReviewDecided";
    public const string MeasurementRecorded = "MeasurementRecorded";
    public const string ManpowerRecorded = "ManpowerRecorded";
    public const string HrReferralReceived = "HrReferralReceived";
    public const string ExpenseResubmitted = "ExpenseResubmitted";
    public const string BudgetToApprove = "BudgetToApprove";
    public const string ExpenseAdjustmentRequested = "ExpenseAdjustmentRequested";
    public const string HrRequestAnswered = "HrRequestAnswered";
    /// <summary>A supply request (supplier, material, quantity, price) waits for its single review.</summary>
    public const string SupplyRequestSubmitted = "SupplyRequestSubmitted";
    /// <summary>A supply request was approved (with its funding source; the order is issued) or rejected.</summary>
    public const string SupplyRequestApproved = "SupplyRequestApproved";
    public const string SupplyRequestRejected = "SupplyRequestRejected";
    /// <summary>A custody holder was named, or no longer named, as the one who pays an approved supply order.</summary>
    public const string FundingSourceAssigned = "FundingSourceAssigned";
    /// <summary>A delivery was recorded on site and waits for inspection.</summary>
    public const string DeliveryRecorded = "DeliveryRecorded";
    /// <summary>A delivery was inspected: accepted in part, accepted completing the order, or rejected.</summary>
    public const string DeliveryPartiallyAccepted = "DeliveryPartiallyAccepted";
    public const string DeliveryAccepted = "DeliveryAccepted";
    public const string DeliveryRejected = "DeliveryRejected";
}
