namespace AlMotaheda.BuildingBlocks.Data;

/// <summary>
/// What a notification is about, told by the module that owns the record, so its text can say who did what to which
/// record (issue 4): "أرسل المهندس محمد أيمن مصروف «حديد 12 مم» بقيمة 12,500 جنيه لمشروع NT-2026-01 — في انتظار المراجعة".
/// </summary>
/// <param name="SubjectAr">The record as people name it, for example <c>مطالبة وقود VX-000003 للمركبة ن ق ل 7310</c>.</param>
/// <param name="ProjectAr">The project's code and name, when the record belongs to one.</param>
/// <param name="Amount">Only where the notice may carry money: an amount waiting for its approvers. Never a balance or a
/// salary.</param>
/// <param name="PersonUserId">The person the event is about when it isn't the actor (the engineer outside the site).</param>
/// <param name="PersonAr">That person's name when they have no user account (a driver who is an HR employee).</param>
/// <param name="Reason">The reviewer's note on a return or a rejection, as written.</param>
/// <param name="PaidFromCustody">The record is cash its recorder paid from their own custody: its amount was reserved out
/// of their balance when it was recorded. Its decision notices to that recorder carry the amount: an approval makes the
/// deduction final, a rejection restores it to the balance, a return keeps it reserved.</param>
public sealed record NoticeDetail(
    string? SubjectAr,
    string? SubjectEn,
    string? ProjectAr = null,
    string? ProjectEn = null,
    decimal? Amount = null,
    int? PersonUserId = null,
    string? PersonAr = null,
    string? PersonEn = null,
    string? Reason = null,
    bool PaidFromCustody = false);

/// <summary>
/// A module's descriptions of its records for notification texts. The Platform module asks after the commit, in one
/// call per record type, and falls back to the generic text when a record isn't described.
/// </summary>
public interface INoticeDetails
{
    /// <summary>True for the entity types (record or alert-row class names) this module describes.</summary>
    bool Describes(string entityType);

    /// <summary>The records of <paramref name="entityType"/> with these keys, by key; unknown keys are left out.</summary>
    Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);
}
