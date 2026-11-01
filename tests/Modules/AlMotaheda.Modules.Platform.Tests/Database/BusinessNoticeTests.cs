using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Platform.Tests.Database;

/// <summary>
/// Events whose recipients the record doesn't name, which modules announce themselves (BusinessNotices): stored through
/// the outbox after the commit for the people who must act, never for the actor or anyone else, and never for an
/// operation that was refused (issue 3).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class BusinessNoticeTests(SqlServerFixture database)
{
    private static readonly string Yesterday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")))
        .AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [DatabaseFact]
    public async Task A_new_supplier_or_subcontractor_is_announced_to_the_executives_and_accountants_only_and_a_refused_one_to_nobody()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-001");

        var supplier = await api.CreateSupplierAsync(cast.Manager, "Delta Steel");
        var company = await api.SendAsync(HttpMethod.Post, "/api/subcontractors", cast.Manager, new { nameAr = "شركة النور", nameEn = "Al-Nour Contracting", specialty = "Civil" });
        await EnsureStatus(company, HttpStatusCode.Created);
        var companyId = (await Json(company)).Id();

        foreach (var reviewer in new[] { cast.Executive, cast.Accountant })
        {
            var told = await WaitForAsync(api, reviewer, "SubcontractorRegistered");
            var forSupplier = Assert.Single(await WaitForAsync(api, reviewer, "SupplierRegistered"));
            Assert.Equal(("Supplier", supplier.ToString()), (forSupplier.GetProperty("entityType").GetString(), forSupplier.GetProperty("entityKey").GetString()));
            Assert.Contains("Delta Steel", forSupplier.GetProperty("titleEn").GetString());
            Assert.Equal(("Subcontractor", companyId.ToString()), (Assert.Single(told).GetProperty("entityType").GetString(), told[0].GetProperty("entityKey").GetString()));
        }

        // Not the manager who added them, not the engineer.
        Assert.Empty(await ListAsync(api, cast.Manager, "SupplierRegistered"));
        Assert.Empty(await ListAsync(api, cast.Engineer, "SupplierRegistered"));
        Assert.Empty(await ListAsync(api, cast.Engineer, "SubcontractorRegistered"));

        // A refused duplicate announces nothing.
        Assert.Equal(HttpStatusCode.Conflict, (await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Manager, new { nameAr = "مورد آخر", nameEn = "Delta Steel", kind = "Materials" })).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Single(await ListAsync(api, cast.Executive, "SupplierRegistered"));
    }

    [DatabaseFact]
    public async Task An_engineers_supplier_registration_is_announced_to_its_reviewers_and_the_decision_to_the_engineer()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-SUP");

        async Task<JsonElement> RegisterAsync(string nameEn)
        {
            var response = await api.SendAsync(HttpMethod.Post, "/api/suppliers", cast.Engineer,
                new { nameAr = $"مورد {nameEn}", nameEn, kind = "Materials", suppliedItems = "حديد تسليح 12 مم", projectId = cast.ProjectId });
            await EnsureStatus(response, HttpStatusCode.Created);
            return await Json(response);
        }

        var approved = await RegisterAsync("Nile Rebar");
        var rejected = await RegisterAsync("Cheap Rebar");

        // The Executives, the Accountants and the project's manager hear of each registration, with who, what and where.
        foreach (var reviewer in new[] { cast.Executive, cast.Accountant, cast.Manager })
        {
            var told = await WaitForAsync(api, reviewer, "SupplierSubmitted", atLeast: 2);
            Assert.Equal(2, told.Count);
            var titleAr = told.Select(item => item.GetProperty("titleAr").GetString()!).Single(title => title.Contains("مورد Nile Rebar"));
            Assert.Contains("حديد تسليح 12 مم", titleAr);
            Assert.Contains("BDR-NOTE-SUP", titleAr);
            Assert.Contains("بانتظار المراجعة", titleAr);
            Assert.DoesNotContain("{actor}", titleAr);
            // The actor already reads "role name": the text must not add the role again ("Engineer Engineer …").
            var titleEn = told.Select(item => item.GetProperty("titleEn").GetString()!).Single(title => title.Contains("Nile Rebar"));
            Assert.DoesNotContain("Engineer Engineer", titleEn);
            Assert.DoesNotContain("المهندس المهندس", titleAr);
        }

        Assert.Empty(await ListAsync(api, cast.Engineer, "SupplierSubmitted"));

        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/suppliers/{approved.Id()}/review", cast.Executive,
            new { decision = "approve", rowVersion = approved.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/suppliers/{rejected.Id()}/review", cast.Accountant,
            new { decision = "reject", note = "لا توجد بطاقة ضريبية", rowVersion = rejected.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);

        var yes = Assert.Single(await WaitForAsync(api, cast.Engineer, "SupplierApproved"));
        Assert.Equal(("Supplier", approved.Id().ToString()), (yes.GetProperty("entityType").GetString(), yes.GetProperty("entityKey").GetString()));
        Assert.Contains("مورد Nile Rebar", yes.GetProperty("titleAr").GetString());
        Assert.Contains("حديد تسليح 12 مم", yes.GetProperty("titleAr").GetString());
        var no = Assert.Single(await WaitForAsync(api, cast.Engineer, "SupplierRejected"));
        Assert.Contains("لا توجد بطاقة ضريبية", no.GetProperty("titleAr").GetString());
        Assert.Contains("مورد Cheap Rebar", no.GetProperty("titleAr").GetString());

        // Reviewers are not told of their own decisions.
        Assert.Empty(await ListAsync(api, cast.Executive, "SupplierApproved"));
        Assert.Empty(await ListAsync(api, cast.Accountant, "SupplierRejected"));
    }

    [DatabaseFact]
    public async Task A_supplier_payment_request_says_who_asks_how_much_for_which_supplier_and_the_rejection_its_reason()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-PAY");
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Nile Steel");
        var invoice = await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, SupplyBody(supplier, 10m, 10_000m, "Credit"));

        var requested = await api.PayAsync(cast.Accountant, cast.ProjectId, PaymentBody(supplier, 100_000m, [(invoice.Id(), 100_000m)]));
        await EnsureStatus(requested, HttpStatusCode.Created);
        var requestId = (await Json(requested)).Id();

        var asked = Assert.Single(await WaitForAsync(api, cast.Executive, "PaymentRequestSubmitted"));
        var askedAr = asked.GetProperty("titleAr").GetString()!;
        // "أرسل المحاسب … طلب الصرف PAY-… للمورد … بقيمة 100,000 جنيه على مشروع … — في انتظار اعتمادك."
        Assert.StartsWith("أرسل المحاسب", askedAr);
        Assert.Contains("للمورد مورد Nile Steel", askedAr);
        Assert.Contains("100,000 جنيه", askedAr);
        Assert.Contains("BDR-NOTE-PAY", askedAr);
        Assert.Contains("في انتظار اعتمادك", askedAr);
        Assert.DoesNotContain("{actor}", askedAr);

        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{requestId}/reject", cast.Executive,
            new { note = "لا يوجد إذن استلام", rowVersion = await api.RequestRowVersionAsync(cast.Executive, requestId) }), HttpStatusCode.OK);
        var rejected = Assert.Single(await WaitForAsync(api, cast.Accountant, "RecordRejected"));
        Assert.Contains("للمورد مورد Nile Steel", rejected.GetProperty("titleAr").GetString());
        Assert.Contains("لا يوجد إذن استلام", rejected.GetProperty("titleAr").GetString());

        // The Executive's own payment asks no other Executive.
        await EnsureStatus(await api.PayAsync(cast.Executive, cast.ProjectId, PaymentBody(supplier, 1_000m, [(invoice.Id(), 1_000m)])), HttpStatusCode.Created);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Single(await ListAsync(api, cast.Executive, "PaymentRequestSubmitted"));
    }

    [DatabaseFact]
    public async Task A_payment_request_goes_to_the_executive_to_approve_then_to_the_accountants_to_pay()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-002");
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Cemex");
        var expense = await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, SupplyBody(supplier, 2m, 1_000m, "Credit"));

        var requested = await api.PayAsync(cast.Accountant, cast.ProjectId, PaymentBody(supplier, 2_000m, [(expense.Id(), 2_000m)]));
        await EnsureStatus(requested, HttpStatusCode.Created);
        var requestId = (await Json(requested)).Id();

        var toApprove = Assert.Single(await WaitForAsync(api, cast.Executive, "PaymentRequestSubmitted"));
        Assert.Equal(("PaymentRequest", requestId.ToString(), cast.ProjectId), (toApprove.GetProperty("entityType").GetString(), toApprove.GetProperty("entityKey").GetString(), toApprove.GetProperty("projectId").GetInt32()));
        Assert.Empty(await ListAsync(api, cast.Accountant, "PaymentRequestSubmitted"));
        Assert.Empty(await ListAsync(api, cast.Manager, "PaymentRequestSubmitted"));

        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{requestId}/approve", cast.Executive,
            new { rowVersion = await api.RequestRowVersionAsync(cast.Executive, requestId) }), HttpStatusCode.OK);

        var toPay = Assert.Single(await WaitForAsync(api, cast.Accountant, "PaymentRequestToPay"));
        Assert.Equal(requestId.ToString(), toPay.GetProperty("entityKey").GetString());
        Assert.Empty(await ListAsync(api, cast.Executive, "PaymentRequestToPay"));
        Assert.Empty(await ListAsync(api, cast.Engineer, "PaymentRequestToPay"));
    }

    [DatabaseFact]
    public async Task A_daily_report_goes_to_the_project_manager_and_a_new_member_hears_of_their_project()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-003");

        var report = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/daily-reports", cast.Engineer, new
        {
            reportDate = Yesterday,
            workersPresent = 10,
            weather = "Sunny",
            lines = new[] { new { workType = "Concrete", description = "Ground floor slab", unit = "M3", quantity = 12m, performedBy = "Internal", workersCount = 6 } },
        });
        await EnsureStatus(report, HttpStatusCode.Created);
        var reportId = (await Json(report)).Id();

        var toReview = Assert.Single(await WaitForAsync(api, cast.Manager, "DailyReportSubmitted"));
        Assert.Equal(("DailyReport", reportId.ToString(), cast.ProjectId), (toReview.GetProperty("entityType").GetString(), toReview.GetProperty("entityKey").GetString(), toReview.GetProperty("projectId").GetInt32()));
        Assert.Empty(await ListAsync(api, cast.Engineer, "DailyReportSubmitted"));
        Assert.Empty(await ListAsync(api, cast.Accountant, "DailyReportSubmitted"));

        var (newcomerId, newcomer) = await api.CreateSignedInUserAsync(cast.Executive, "engineer");
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/members", cast.Executive,
            new { userId = newcomerId, responsibility = "SiteEngineer" }), HttpStatusCode.Created);
        var added = Assert.Single(await WaitForAsync(api, newcomer, "ProjectMemberAdded"));
        Assert.Equal(cast.ProjectId, added.GetProperty("projectId").GetInt32());
        Assert.Contains("BDR-NOTE-003", added.GetProperty("titleEn").GetString());
        Assert.Empty(await ListAsync(api, cast.Engineer, "ProjectMemberAdded"));
    }

    [DatabaseFact]
    public async Task One_event_is_one_detailed_notification_per_person_a_retry_adds_none_and_another_event_its_own()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-NOTE-004");
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Delta Steel");
        var key = Guid.NewGuid().ToString();
        var body = SupplyBody(supplier, 4m, 950m, "Credit", new() { ["idempotencyKey"] = key, ["itemName"] = "Rebar 12mm" });

        // Recorded once, then sent again with the same key (a retry after a timeout): one record, one notification.
        var first = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, body);
        await EnsureStatus(first, HttpStatusCode.Created);
        var again = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, body);
        await EnsureStatus(again, HttpStatusCode.OK);
        var told = Assert.Single(await WaitForAsync(api, cast.Manager, "CostRecorded"));
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Single(await ListAsync(api, cast.Manager, "CostRecorded"));

        // It says who sent what, for how much, on which project.
        var titleAr = told.GetProperty("titleAr").GetString()!;
        Assert.StartsWith("أرسل المهندس ", titleAr);
        Assert.Contains("توريد «Rebar 12mm»", titleAr);
        Assert.Contains("بقيمة 3,800 جنيه", titleAr);
        Assert.Contains("لمشروع BDR-NOTE-004", titleAr);
        Assert.Contains("في انتظار المراجعة", titleAr);

        // A second, different expense is a second notification.
        await api.RecordAsync(cast.Engineer, cast.ProjectId, SupplyBody(supplier, 1m, 950m, "Credit", new() { ["itemName"] = "Rebar 16mm" }));
        var both = await WaitForAsync(api, cast.Manager, "CostRecorded", atLeast: 2);
        Assert.Equal(2, both.Count);

        // Read state is the reader's own: the manager reading one leaves one unread for them.
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/notifications/{told.GetProperty("id").GetInt64()}/read", cast.Manager), HttpStatusCode.NoContent);
        var unread = await Json(await api.SendAsync(HttpMethod.Get, "/api/notifications?unreadOnly=true&pageSize=100", cast.Manager));
        Assert.Single(unread.GetProperty("items").EnumerateArray(), item => item.GetProperty("type").GetString() == "CostRecorded");
    }

    private static async Task<List<JsonElement>> ListAsync(ProjectsApi api, Session session, string type)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/notifications?pageSize=100", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items").EnumerateArray().Where(item => item.GetProperty("type").GetString() == type).ToList();
    }

    /// <summary>The dispatcher runs in the background after the commit: wait until one of <paramref name="type"/> is stored.</summary>
    private static async Task<List<JsonElement>> WaitForAsync(ProjectsApi api, Session session, string type, int atLeast = 1)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var found = await ListAsync(api, session, type);
            if (found.Count >= atLeast || timer.Elapsed > TimeSpan.FromSeconds(30))
            {
                return found;
            }

            await Task.Delay(250);
        }
    }
}
