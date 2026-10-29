using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Platform.Notifications;

namespace AlMotaheda.Modules.Platform.Tests.Unit;

/// <summary>
/// A notification says who did what to which record (issue 4): the actor's role and name, the record, its project, the
/// amount waiting for its approvers and the reviewer's reason; whatever isn't known keeps the generic text.
/// </summary>
public sealed class NotificationTextsTests
{
    private static readonly UserSummary Engineer = new(3, "محمد أيمن", "Mohamed Ayman", null, null, "e@x.test", null, AccessRoles.Engineer, true);
    private static readonly UserSummary Accountant = new(4, "سارة محمود", "Sara Mahmoud", null, null, "a@x.test", null, AccessRoles.Accountant, true);

    [Fact]
    public void The_engineer_who_left_the_site_is_named_with_the_project()
    {
        var text = NotificationTexts.Compose(NotificationTypes.OutsideSite, null, NotificationTexts.Who(null), NotificationTexts.Who(Engineer),
            new NoticeDetail(null, null, "NT-2026-01 – برج النيل", "NT-2026-01 – Nile Tower", PersonUserId: 3));

        Assert.Equal(("المهندس محمد أيمن خرج خارج نطاق موقع مشروع NT-2026-01 – برج النيل.", "Engineer Mohamed Ayman left the site area of NT-2026-01 – Nile Tower."), text);
    }

    [Fact]
    public void An_expense_waiting_for_review_names_its_sender_record_amount_and_project()
    {
        var text = NotificationTexts.Compose(NotificationTypes.CostRecorded, null, NotificationTexts.Who(Engineer), null,
            new NoticeDetail("مصروف «نقل حديد»", "the expense \"Rebar haulage\"", "NT-2026-01 – برج النيل", "NT-2026-01 – Nile Tower", Amount: 12_500m));

        Assert.Equal("أرسل المهندس محمد أيمن مصروف «نقل حديد» بقيمة 12,500 جنيه لمشروع NT-2026-01 – برج النيل — في انتظار المراجعة.", text!.Value.Ar);
        Assert.Equal("Engineer Mohamed Ayman sent the expense \"Rebar haulage\" of EGP 12,500 on NT-2026-01 – Nile Tower — waiting for review.", text.Value.En);
    }

    [Fact]
    public void A_rejected_fuel_claim_names_the_driver_the_vehicle_and_the_reason()
    {
        var text = NotificationTexts.Compose(NotificationTypes.RecordRejected, null, NotificationTexts.Who(Accountant), null,
            new NoticeDetail("طلب الوقود VX-000003 الخاص بالسائق حسن عبدالله للمركبة ن ق ل 7310", "the fuel claim VX-000003 of driver Hassan Abdallah for vehicle ن ق ل 7310",
                Amount: 900m, Reason: "الصورة غير واضحة"));

        Assert.Equal("رفض المحاسب سارة محمود طلب الوقود VX-000003 الخاص بالسائق حسن عبدالله للمركبة ن ق ل 7310 — السبب: الصورة غير واضحة.", text!.Value.Ar);
        // The decision tells the driver; the amount isn't repeated on it.
        Assert.DoesNotContain("900", text.Value.Ar);
    }

    [Fact]
    public void A_custody_expense_tells_its_engineer_the_amount_reserved_restored_or_final()
    {
        var detail = new NoticeDetail("مصروف نثريات «مياه شرب»", "the petty expense \"Drinking water\"", "NT-2026-01 – برج النيل", "NT-2026-01 – Nile Tower",
            Amount: 50m, PaidFromCustody: true);

        var approved = NotificationTexts.Compose(NotificationTypes.RecordApproved, null, NotificationTexts.Who(Accountant), null, detail);
        Assert.Equal("اعتمد المحاسب سارة محمود مصروف نثريات «مياه شرب» بقيمة 50 جنيه لمشروع NT-2026-01 – برج النيل، وأصبح خصمه من العهدة نهائيًا.", approved!.Value.Ar);
        Assert.Contains("deduction from your custody is now final", approved.Value.En);

        var rejected = NotificationTexts.Compose(NotificationTypes.RecordRejected, null, NotificationTexts.Who(Accountant), null, detail with { Reason = "بدون إيصال" });
        Assert.Equal("رفض المحاسب سارة محمود مصروف نثريات «مياه شرب» بقيمة 50 جنيه لمشروع NT-2026-01 – برج النيل — السبب: بدون إيصال — وأُعيد مبلغ 50 جنيه إلى رصيد عهدتك.", rejected!.Value.Ar);

        var returned = NotificationTexts.Compose(NotificationTypes.RecordReturned, null, NotificationTexts.Who(Accountant), null, detail with { Reason = "أرفق الإيصال" });
        Assert.Contains("ما زال محجوزًا", returned!.Value.Ar);
        Assert.DoesNotContain("أُعيد مبلغ", returned.Value.Ar);
        Assert.Contains("EGP 50 was restored to your custody balance", rejected.Value.En);

        // Waiting for review: the reviewers hear the amount, never a deduction that hasn't happened.
        var submitted = NotificationTexts.Compose(NotificationTypes.CostRecorded, null, NotificationTexts.Who(Engineer), null, detail);
        Assert.Equal("أرسل المهندس محمد أيمن مصروف نثريات «مياه شرب» بقيمة 50 جنيه لمشروع NT-2026-01 – برج النيل — في انتظار المراجعة.", submitted!.Value.Ar);

        // Not paid from a custody: the decision text is the usual one, without the amount.
        var ordinary = NotificationTexts.Compose(NotificationTypes.RecordApproved, null, NotificationTexts.Who(Accountant), null, detail with { PaidFromCustody = false });
        Assert.DoesNotContain("خصم", ordinary!.Value.Ar);
        Assert.DoesNotContain("50", ordinary.Value.Ar);
    }

    [Fact]
    public void Without_a_description_the_generic_text_stays_and_amounts_are_written_plainly()
    {
        Assert.Null(NotificationTexts.Compose(NotificationTypes.CostRecorded, null, NotificationTexts.Who(Engineer), null, null));
        Assert.Null(NotificationTexts.Compose(NoticeTypes.SupplierRegistered, null, NotificationTexts.Who(Engineer), null, new NoticeDetail("x", "x")));
        Assert.Equal(("12,500", "12,500.75"), (NotificationTexts.Money(12_500m), NotificationTexts.Money(12_500.75m)));
        Assert.Equal(("مستخدم", "A user"), NotificationTexts.Who(null));
    }
}
