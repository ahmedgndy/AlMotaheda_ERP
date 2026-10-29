using System.Globalization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Platform.Common;
using AlMotaheda.Modules.Platform.Data;
using AlMotaheda.Modules.Platform.Data.Configurations;

namespace AlMotaheda.Modules.Platform.Notifications;

/// <summary>
/// Makes a notification say who did what to which record (issue 4): the actor's role and name from the user
/// directory, the record, its project, the amount and the reviewer's reason from the module that owns the record
/// (<see cref="INoticeDetails"/>). Runs in the dispatcher before the notifications are stored; whatever can't be
/// described keeps the generic text of <see cref="NotificationRules"/>.
/// </summary>
/// <remarks>
/// The texts never carry a balance, a salary or an identity number: a module describes a record only with what its
/// recipients already see (an amount only on a notice to the people who approve or pay it).
/// </remarks>
internal sealed class NotificationTexts(IEnumerable<INoticeDetails> sources, IUserDirectory users, PlatformLog log)
{
    /// <summary>The placeholder a module's own notice (<see cref="BusinessNotices"/>) puts where the actor goes.</summary>
    public const string ActorPlaceholder = "{actor}";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public async Task ApplyAsync(IReadOnlyList<(Notification Notification, int? ActorUserId)> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return;
        }

        var details = new Dictionary<(string Type, string Key), NoticeDetail>();
        IReadOnlyDictionary<int, UserSummary> people;
        try
        {
            foreach (var group in items.GroupBy(item => item.Notification.EntityType))
            {
                if (sources.FirstOrDefault(source => source.Describes(group.Key)) is not { } source)
                {
                    continue;
                }

                var found = await source.DescribeAsync(group.Key, group.Select(item => item.Notification.EntityKey).Distinct().ToList(), cancellationToken);
                foreach (var (key, detail) in found)
                {
                    details[(group.Key, key)] = detail;
                }
            }

            people = await users.FindAsync(
                items.Select(item => item.ActorUserId).OfType<int>().Concat(details.Values.Select(detail => detail.PersonUserId).OfType<int>()).Distinct().ToList(),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A text is never worth losing the notification: keep the generic ones.
            log.NoticeDetailsFailed(exception, items.Count);
            details.Clear();
            people = new Dictionary<int, UserSummary>();
        }

        foreach (var (notification, actorUserId) in items)
        {
            var actor = Who(actorUserId is { } id ? people.GetValueOrDefault(id) : null);
            details.TryGetValue((notification.EntityType, notification.EntityKey), out var detail);
            (string Ar, string En)? person = detail is null ? null
                : detail.PersonUserId is { } personId && people.TryGetValue(personId, out var user) ? Who(user)
                : detail.PersonAr is not null ? (detail.PersonAr, detail.PersonEn ?? detail.PersonAr)
                : null;

            if (Compose(notification.Type, NotificationRules.NounOf(notification.EntityType), actor, person, detail) is { } text)
            {
                (notification.TitleAr, notification.TitleEn) = (Clip(text.Ar), Clip(text.En));
            }
            else if (notification.TitleAr.Contains(ActorPlaceholder, StringComparison.Ordinal) || notification.TitleEn.Contains(ActorPlaceholder, StringComparison.Ordinal))
            {
                notification.TitleAr = Clip(notification.TitleAr.Replace(ActorPlaceholder, actor.Ar, StringComparison.Ordinal));
                notification.TitleEn = Clip(notification.TitleEn.Replace(ActorPlaceholder, actor.En, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>"المهندس محمد أيمن" / "Engineer Mohamed Ayman"; someone unknown is "مستخدم" / "A user".</summary>
    internal static (string Ar, string En) Who(UserSummary? user) => user is null
        ? ("مستخدم", "A user")
        : user.RoleCode switch
        {
            AccessRoles.Executive => ($"المدير التنفيذي {user.NameAr}", $"Executive {user.NameEn}"),
            AccessRoles.Manager => ($"مدير المشروع {user.NameAr}", $"Project manager {user.NameEn}"),
            AccessRoles.Engineer => ($"المهندس {user.NameAr}", $"Engineer {user.NameEn}"),
            AccessRoles.Accountant => ($"المحاسب {user.NameAr}", $"Accountant {user.NameEn}"),
            AccessRoles.OfficeAdmin => ($"مدير المكتب {user.NameAr}", $"Office manager {user.NameEn}"),
            AccessRoles.Hr => ($"مسؤول الموارد البشرية {user.NameAr}", $"HR officer {user.NameEn}"),
            AccessRoles.Purchasing => ($"مسؤول المشتريات {user.NameAr}", $"Purchasing officer {user.NameEn}"),
            _ => ($"الموظف {user.NameAr}", user.NameEn),
        };

    /// <summary>The detailed text of a notification, or null to keep the generic one.</summary>
    internal static (string Ar, string En)? Compose(string type, (string En, string Ar)? noun, (string Ar, string En) actor, (string Ar, string En)? person, NoticeDetail? detail)
    {
        if (detail is null)
        {
            return null;
        }

        var subjectAr = detail.SubjectAr ?? noun?.Ar ?? "";
        var subjectEn = detail.SubjectEn ?? noun?.En ?? "";
        var onAr = detail.ProjectAr is null ? "" : $" لمشروع {detail.ProjectAr}";
        var onEn = detail.ProjectEn is null ? "" : $" on {detail.ProjectEn}";
        var amountAr = detail.Amount is { } amount ? $" بقيمة {Money(amount)} جنيه" : "";
        var amountEn = detail.Amount is { } value ? $" of EGP {Money(value)}" : "";
        var whyAr = string.IsNullOrWhiteSpace(detail.Reason) ? "" : $" — السبب: {detail.Reason}";
        var whyEn = string.IsNullOrWhiteSpace(detail.Reason) ? "" : $" — reason: {detail.Reason}";
        var (restoredAr, restoredEn) = detail.Amount is { } back ? ($"مبلغ {Money(back)} جنيه", $"EGP {Money(back)}") : ("المبلغ", "the amount");
        var site = detail.ProjectAr ?? "";
        var siteEn = detail.ProjectEn ?? "";
        var (personAr, personEn) = person ?? ("مهندس الموقع", "The site engineer");

        return type switch
        {
            NotificationTypes.OutsideSite => ($"{personAr} خرج خارج نطاق موقع مشروع {site}.", $"{personEn} left the site area of {siteEn}."),
            NotificationTypes.BackInsideSite => ($"عاد {personAr} إلى نطاق موقع مشروع {site}.", $"{personEn} is back in the site area of {siteEn}."),
            NotificationTypes.LocationUnavailable => ($"موقع {personAr} غير متاح (مشروع {site}).", $"{personEn}'s location is unavailable ({siteEn})."),
            NotificationTypes.LocationAvailable => ($"عاد موقع {personAr} متاحًا (مشروع {site}).", $"{personEn}'s location is available again ({siteEn})."),
            NotificationTypes.LowBattery => ($"بطارية هاتف {personAr} منخفضة (مشروع {site}).", $"{personEn}'s phone battery is low ({siteEn})."),
            NotificationTypes.CostRecorded => ($"أرسل {actor.Ar} {subjectAr}{amountAr}{onAr} — في انتظار المراجعة.", $"{actor.En} sent {subjectEn}{amountEn}{onEn} — waiting for review."),
            NotificationTypes.PriceAboveRange => ($"سجّل {actor.Ar} {subjectAr}{amountAr}{onAr} بسعر أعلى من النطاق المرجعي — في انتظار القرار.", $"{actor.En} recorded {subjectEn}{amountEn}{onEn} above its reference price — waiting for a decision."),
            NotificationTypes.ClaimSubmitted => ($"أرسل {actor.Ar} {subjectAr}{amountAr} — في انتظار المراجعة.", $"{actor.En} sent {subjectEn}{amountEn} — waiting for review."),
            NotificationTypes.TransferRequested => ($"طلب {actor.Ar} {subjectAr}{amountAr} — في انتظار قرارك.", $"{actor.En} asked for {subjectEn}{amountEn} — waiting for your decision."),
            NotificationTypes.TransferReceivable => ($"صرف {actor.Ar} {subjectAr}{amountAr} إلى عهدتك — أكّد الاستلام.", $"{actor.En} paid out {subjectEn}{amountEn} to your custody — confirm receiving it."),
            NotificationTypes.PayrollSettled => ($"سجّل {actor.Ar} {subjectAr}{amountAr}{onAr} — في انتظار المراجعة.", $"{actor.En} recorded {subjectEn}{amountEn}{onEn} — waiting for review."),
            NotificationTypes.LaborSheetSubmitted => ($"أرسل {actor.Ar} {subjectAr}{onAr} — في انتظار مراجعتك.", $"{actor.En} sent {subjectEn}{onEn} — waiting for your review."),
            NotificationTypes.SubcontractReviewNeeded => ($"أرسل {actor.Ar} {subjectAr}{onAr} — في انتظار مراجعتك.", $"{actor.En} sent {subjectEn}{onEn} — waiting for your review."),
            // Cash paid from the recorder's own custody: reserved out of their balance when recorded. Only the server's
            // decision is told: an approval makes the deduction final, a rejection puts the amount back, a return keeps it.
            NotificationTypes.RecordApproved when detail.PaidFromCustody =>
                ($"اعتمد {actor.Ar} {subjectAr}{amountAr}{onAr}، وأصبح خصمه من العهدة نهائيًا.", $"{actor.En} approved {subjectEn}{amountEn}{onEn}; its deduction from your custody is now final."),
            NotificationTypes.RecordReturned when detail.PaidFromCustody =>
                ($"أعاد {actor.Ar} {subjectAr}{amountAr}{onAr} للتعديل{whyAr} — المبلغ ما زال محجوزًا من رصيد عهدتك.", $"{actor.En} returned {subjectEn}{amountEn}{onEn} for changes{whyEn} — the amount stays reserved from your custody balance."),
            NotificationTypes.RecordRejected when detail.PaidFromCustody =>
                ($"رفض {actor.Ar} {subjectAr}{amountAr}{onAr}{whyAr} — وأُعيد {restoredAr} إلى رصيد عهدتك.", $"{actor.En} rejected {subjectEn}{amountEn}{onEn}{whyEn} — {restoredEn} was restored to your custody balance."),
            NotificationTypes.RecordApproved => ($"اعتمد {actor.Ar} {subjectAr}{onAr}.", $"{actor.En} approved {subjectEn}{onEn}."),
            NotificationTypes.RecordReturned => ($"أعاد {actor.Ar} {subjectAr}{onAr} للتعديل{whyAr}.", $"{actor.En} returned {subjectEn}{onEn} for changes{whyEn}."),
            NotificationTypes.RecordRejected => ($"رفض {actor.Ar} {subjectAr}{onAr}{whyAr}.", $"{actor.En} rejected {subjectEn}{onEn}{whyEn}."),
            NotificationTypes.ClaimEvidenceRequested => ($"طلب {actor.Ar} مستندات إضافية لـ{subjectAr}{whyAr}.", $"{actor.En} asked for more evidence on {subjectEn}{whyEn}."),
            NotificationTypes.PaymentPaid => ($"تم صرف {subjectAr}{amountAr}.", $"{subjectEn}{amountEn} was paid."),
            NoticeTypes.PaymentRequestSubmitted => ($"أرسل {actor.Ar} {subjectAr}{amountAr}{onAr} — في انتظار اعتمادك.", $"{actor.En} sent {subjectEn}{amountEn}{onEn} — waiting for your approval."),
            NoticeTypes.PaymentRequestToPay => ($"اعتمد {actor.Ar} {subjectAr}{amountAr}{onAr} — في انتظار الصرف.", $"{actor.En} approved {subjectEn}{amountEn}{onEn} — waiting to be paid."),
            NoticeTypes.ClaimResubmitted => ($"أعاد {actor.Ar} إرسال {subjectAr}{amountAr} بالمستندات المطلوبة — في انتظار المراجعة.", $"{actor.En} sent {subjectEn}{amountEn} again with the evidence asked for — waiting for review."),
            NoticeTypes.ClaimEscalatedToExecutive => ($"صعّد {actor.Ar} {subjectAr}{amountAr} إليك للقرار{whyAr}.", $"{actor.En} escalated {subjectEn}{amountEn} to you for a decision{whyEn}."),
            // A module's own notice: its title already names the record; only the actor is filled in.
            _ => null,
        };
    }

    /// <summary>12,500 or 12,500.75: whole pounds without decimals.</summary>
    internal static string Money(decimal amount) => amount == decimal.Truncate(amount) ? amount.ToString("#,0", Invariant) : amount.ToString("#,0.00", Invariant);

    private static string Clip(string title) =>
        title.Length <= NotificationConfiguration.TitleMaxLength ? title : title[..(NotificationConfiguration.TitleMaxLength - 1)] + "…";
}
