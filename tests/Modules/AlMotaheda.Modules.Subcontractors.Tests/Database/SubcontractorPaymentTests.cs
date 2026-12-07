using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// One total payment amount, settled oldest first (FIFO) over the account's approved work: previewed by the server,
/// posted once (one payment, one cash debit, allocations that add up to it), shown the same on the payment form, the
/// project and the company account; a payment that waits (receipt, approval, bank) is pending, never paid, and holds
/// its amount so nothing is paid twice.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SubcontractorPaymentTests(SqlServerFixture database)
{
    /// <summary>The eight entries of the owner's payment screen, oldest first, one per pricing method or more: 137,480.</summary>
    private static readonly (string Description, Dictionary<string, object?> Pricing, decimal Amount)[] Entries =
    [
        ("نقل بالتروسيكل", new() { ["pricingMethod"] = "PerTrip", ["quantity"] = 12m, ["unitPrice"] = 150m }, 1_800m),
        ("خمسة أيام إيجار تروسيكل", new() { ["pricingMethod"] = "Daily", ["quantity"] = 5m, ["unitPrice"] = 300m }, 1_500m),
        ("نجارة أعمدة خرسانية", new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 45_000m }, 45_000m),
        ("أعمال نجارة", new() { ["pricingMethod"] = "Quantity", ["unit"] = "M2", ["quantity"] = 133m, ["unitPrice"] = 200m }, 26_600m),
        ("أعمال كرانيش", new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 35_000m }, 35_000m),
        ("خامات", new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 1_000m }, 1_000m),
        ("باقي حساب أعمال المقاول", new() { ["pricingMethod"] = "Hourly", ["quantity"] = 87m, ["unitPrice"] = 300m }, 26_100m),
        ("ستة عشر يوم إيجار", new() { ["pricingMethod"] = "Daily", ["quantity"] = 16m, ["unitPrice"] = 30m }, 480m),
    ];

    private sealed record Account(int ContractId, int[] MeasurementIds);

    private static async Task<Account> RecordEntriesAsync(ProjectsApi api, Session executive, int projectId, int subcontractorId)
    {
        var ids = new List<int>();
        var contractId = 0;
        foreach (var ((description, pricing, amount), index) in Entries.Select((entry, index) => (entry, index)))
        {
            var body = new Dictionary<string, object?>(pricing)
            {
                ["subcontractorId"] = subcontractorId,
                ["workDate"] = $"2026-03-{index + 1:00}",
                ["description"] = description,
                ["idempotencyKey"] = Guid.NewGuid().ToString(),
            };
            var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontractor-work", executive, body);
            await EnsureStatus(response, HttpStatusCode.Created);
            var entry = await Json(response);
            Assert.Equal(amount, entry.GetProperty("measurement").Money("amount"));
            ids.Add(entry.GetProperty("measurement").Id());
            contractId = entry.GetProperty("contractId").GetInt32();
        }

        return new Account(contractId, [.. ids]);
    }

    [DatabaseFact]
    public async Task One_total_amount_settles_the_oldest_work_first_is_posted_once_and_every_screen_shows_it_after_reload()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PAY-FIFO");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var account = await RecordEntriesAsync(api, cast.Executive, cast.ProjectId, toto);

        var before = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId);
        Assert.Equal((137_480m, 137_480m, 0m), (before.Money("outstanding"), before.GetProperty("figures").Money("payableNow"), before.GetProperty("figures").Money("pendingPayments")));

        // The preview of 50,000: 1,800 + 1,500 + 45,000 + 1,700, nothing on the rest.
        var preview = await PreviewAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 50_000m);
        Assert.True(preview.GetProperty("fits").GetBoolean());
        Assert.Equal([1_800m, 1_500m, 45_000m, 1_700m, 0m, 0m, 0m, 0m], Lines(preview, "allocated"));
        Assert.Equal([0m, 0m, 0m, 24_900m, 35_000m, 1_000m, 26_100m, 480m], Lines(preview, "remainingAfter"));
        Assert.Equal(87_480m, preview.Money("outstandingAfter"));

        // Paid in one amount (no entries chosen): the server settles it oldest first, exactly as previewed.
        await PayAsync(api, cast, account.ContractId, 50_000m);

        var after = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId);
        Assert.Equal((87_480m, 50_000m, 87_480m), (after.Money("outstanding"), after.GetProperty("figures").Money("paidTotal"), after.GetProperty("figures").Money("payableNow")));
        var left = after.GetProperty("items").EnumerateArray().ToDictionary(item => item.Id(), item => (item.Money("paid"), item.Money("remaining")));
        Assert.False(left.ContainsKey(account.MeasurementIds[0]) || left.ContainsKey(account.MeasurementIds[1]) || left.ContainsKey(account.MeasurementIds[2]));
        Assert.Equal((1_700m, 24_900m), left[account.MeasurementIds[3]]);
        Assert.Equal((0m, 35_000m), left[account.MeasurementIds[4]]);

        // One payment, four allocations that add up to it; the cash box debited once; no new cost.
        var (payments, allocations) = await api.QuerySubAsync(async db => (
            await db.SubPayments.Where(payment => payment.ContractId == account.ContractId).Select(payment => payment.Amount).ToListAsync(),
            await db.SubPaymentAllocations.Where(allocation => allocation.Payment.ContractId == account.ContractId).Select(allocation => allocation.Amount).ToListAsync()));
        Assert.Equal([50_000m], payments);
        Assert.Equal(4, allocations.Count);
        Assert.Equal(50_000m, allocations.Sum());
        Assert.Equal([("Cash", 50_000m)], await LedgerAsync(api, cast.ProjectId));
        var cost = await api.CostFiguresAsync(cast.ProjectId);
        Assert.Equal((137_480m, 50_000m), (cost.Recognized, cost.Paid));

        // The project's subcontractors and the company account (as reopened) say the same.
        var project = await ProjectListAsync(api, cast.Executive, cast.ProjectId);
        var contract = Assert.Single(project.GetProperty("items").EnumerateArray());
        Assert.Equal((50_000m, 87_480m, 0m), (contract.GetProperty("account").Money("paidTotal"), contract.GetProperty("account").Money("outstandingWork"), contract.Money("pendingPayments")));
        var statement = await StatementAsync(api, cast.Executive, toto);
        Assert.Equal((137_480m, 50_000m, 87_480m), (statement.GetProperty("totals").Money("executed"), statement.GetProperty("totals").Money("paidTotal"), statement.GetProperty("totals").Money("outstandingWork")));
        var carpentry = statement.GetProperty("ledger").EnumerateArray().Single(line => line.GetProperty("description").GetString() == "أعمال نجارة");
        Assert.Equal((1_700m, 24_900m), (carpentry.Money("paid"), carpentry.Money("remaining")));

        // A second installment within what is left is accepted and goes on from where the first stopped.
        await PayAsync(api, cast, account.ContractId, 30_000m);
        var second = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId);
        Assert.Equal((57_480m, 80_000m), (second.Money("outstanding"), second.GetProperty("figures").Money("paidTotal")));
        var cornice = second.GetProperty("items").EnumerateArray().Single(item => item.Id() == account.MeasurementIds[4]);
        Assert.Equal((5_100m, 29_900m), (cornice.Money("paid"), cornice.Money("remaining")));
        Assert.Equal([("Cash", 80_000m)], await LedgerAsync(api, cast.ProjectId));
        Assert.Equal(137_480m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
    }

    [DatabaseFact]
    public async Task A_payment_waiting_for_its_receipt_is_pending_not_paid_holds_its_amount_and_frees_it_when_cancelled()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Finance:PaymentEvidenceRequired"] = "true" });
        var cast = await api.CastAsync("SUB-PAY-PEND");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var account = await RecordEntriesAsync(api, cast.Executive, cast.ProjectId, toto);

        // Asked for, then "approve and pay" without the receipt: refused, so nothing has left the cash box.
        var asked = await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 50_000m);
        await EnsureStatus(asked, HttpStatusCode.Created);
        var answer = await Json(asked);
        Assert.Equal((0m, 50_000m, 87_480m), (answer.GetProperty("figures").Money("paidTotal"), answer.GetProperty("figures").Money("pendingPayments"), answer.GetProperty("figures").Money("payableNow")));
        var request = answer.GetProperty("financeRequest");
        var refused = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{request.Id()}/approve-and-pay", cast.Executive,
            new { paidOn = "2026-03-12", rowVersion = await RowVersionAsync(api, cast.Executive, request.Id()) });
        Assert.Equal("payment_evidence_required", await CodeOf(refused));

        // Every screen: paid 0, 50,000 pending, and what may still be paid is the rest.
        var open = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId);
        Assert.Equal((0m, 50_000m, 87_480m, 137_480m), (open.GetProperty("figures").Money("paidTotal"), open.GetProperty("figures").Money("pendingPayments"), open.GetProperty("figures").Money("payableNow"), open.Money("outstanding")));
        var contract = Assert.Single((await ProjectListAsync(api, cast.Executive, cast.ProjectId)).GetProperty("items").EnumerateArray());
        Assert.Equal((0m, 50_000m), (contract.GetProperty("account").Money("paidTotal"), contract.Money("pendingPayments")));
        var statement = await StatementAsync(api, cast.Executive, toto);
        Assert.Equal((0m, 50_000m), (statement.GetProperty("totals").Money("paidTotal"), statement.Money("pendingPayments")));

        // The preview: the pending money takes the oldest work first, the new amount the next.
        var preview = await PreviewAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 10_000m);
        Assert.Equal([1_800m, 1_500m, 45_000m, 1_700m, 0m, 0m, 0m, 0m], Lines(preview, "pending"));
        Assert.Equal([0m, 0m, 0m, 10_000m, 0m, 0m, 0m, 0m], Lines(preview, "allocated"));

        // The same amount again is more than may be paid now, and says why; within the rest is accepted.
        var twice = await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 137_480m);
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_outstanding"), (twice.StatusCode, await CodeOf(twice)));
        Assert.Contains("waiting to be paid", (await Json(twice)).GetProperty("title").GetString());
        Assert.False((await PreviewAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 87_480.01m)).GetProperty("fits").GetBoolean());

        // Cancelled: nothing paid, nothing pending, the whole balance payable again; no payment row ever written.
        var cancelled = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{request.Id()}/cancel", cast.Executive,
            new { reason = "Wrong amount", rowVersion = await RowVersionAsync(api, cast.Executive, request.Id()) });
        await EnsureStatus(cancelled, HttpStatusCode.OK);
        var freed = (await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId)).GetProperty("figures");
        Assert.Equal((0m, 0m, 137_480m), (freed.Money("paidTotal"), freed.Money("pendingPayments"), freed.Money("payableNow")));
        Assert.Equal(0, await api.QuerySubAsync(db => db.SubPayments.CountAsync(payment => payment.ContractId == account.ContractId)));
        Assert.Empty(await LedgerAsync(api, cast.ProjectId));
    }

    [DatabaseFact]
    public async Task Pending_payments_open_with_their_creator_reach_the_executive_and_are_decided_once_without_paying()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Finance:PaymentEvidenceRequired"] = "true" });
        var cast = await api.CastAsync("SUB-PAY-REVIEW");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var account = await RecordEntriesAsync(api, cast.Executive, cast.ProjectId, toto);

        // The manager asks for 20,000; the Executive's own 30,000 waits for its receipt (as on production).
        var byManager = await RequestAsync(api, cast.Manager, cast.ProjectId, account.ContractId, 20_000m);
        await EnsureStatus(byManager, HttpStatusCode.Created);
        var managers = (await Json(byManager)).GetProperty("financeRequest").Id();
        var byExecutive = await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 30_000m);
        await EnsureStatus(byExecutive, HttpStatusCode.Created);
        var executives = (await Json(byExecutive)).GetProperty("financeRequest").Id();

        // Both reach the Executive's queue: the manager's, and their own (an Executive decides their own; it must not vanish).
        var inbox = await Json(await api.SendAsync(HttpMethod.Get, "/api/inbox", cast.Executive));
        var queued = inbox.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("recordType").GetString() == "PaymentRequest")
            .Select(item => item.GetProperty("recordId").GetInt32()).ToList();
        Assert.Contains(managers, queued);
        Assert.Contains(executives, queued);

        // The pending card opens its requests: this company on this project, every status that has not paid, the same total.
        var pendingQuery = $"/api/payment-requests?pending=true&payeeType=Subcontractor&payeeId={toto}&projectId={cast.ProjectId}&sourceType=SubcontractPayment";
        var pending = await Json(await api.SendAsync(HttpMethod.Get, pendingQuery, cast.Executive));
        Assert.Equal((2, 50_000m), (pending.GetProperty("totalCount").GetInt32(), pending.Money("totalAmount")));
        var managerRow = pending.GetProperty("items").EnumerateArray().Single(row => row.Id() == managers);
        Assert.Equal(cast.ManagerId, managerRow.GetProperty("createdBy").GetProperty("id").GetInt32());
        Assert.Equal((20_000m, "Submitted"), (managerRow.Money("amount"), managerRow.GetProperty("status").GetString()));
        var onContract = await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests?pending=true&recordType=SubContract&recordId={account.ContractId}", cast.Executive));
        Assert.Equal((2, 50_000m), (onContract.GetProperty("totalCount").GetInt32(), onContract.Money("totalAmount")));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Get, "/api/payment-requests?recordType=SubContract", cast.Executive)).StatusCode);
        var number = managerRow.GetProperty("number").GetString();
        Assert.Equal(managers, Assert.Single((await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests?pending=true&search={number}", cast.Executive))).GetProperty("items").EnumerateArray()).Id());

        // Its details: what it pays and who asked.
        var detail = await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests/{managers}", cast.Executive));
        Assert.Equal(account.ContractId, Assert.Single(detail.GetProperty("lines").EnumerateArray()).GetProperty("recordId").GetInt32());
        Assert.Equal(cast.ManagerId, detail.GetProperty("events")[0].GetProperty("actor").GetProperty("id").GetInt32());

        // Approved is not paid: the accountant pays it later. Still pending, nothing paid, no ledger row.
        var approved = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{managers}/approve", cast.Executive,
            new { note = "OK", rowVersion = await RowVersionAsync(api, cast.Executive, managers) });
        await EnsureStatus(approved, HttpStatusCode.OK);
        Assert.Equal("Approved", (await Json(approved)).GetProperty("request").GetProperty("status").GetString());
        var figures = (await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId)).GetProperty("figures");
        Assert.Equal((0m, 50_000m), (figures.Money("paidTotal"), figures.Money("pendingPayments")));
        Assert.Empty(await LedgerAsync(api, cast.ProjectId));
        Assert.Equal(2, (await Json(await api.SendAsync(HttpMethod.Get, pendingQuery, cast.Executive))).GetProperty("totalCount").GetInt32());

        // Deciding twice is refused; rejecting needs a reason; a rejected request frees its amount and can't be approved.
        var twice = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{managers}/approve", cast.Executive,
            new { rowVersion = await RowVersionAsync(api, cast.Executive, managers) });
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{executives}/reject", cast.Executive,
            new { rowVersion = await RowVersionAsync(api, cast.Executive, executives) })).StatusCode);
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{executives}/reject", cast.Executive,
            new { note = "No receipt", rowVersion = await RowVersionAsync(api, cast.Executive, executives) }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{executives}/approve-and-pay", cast.Executive,
            new { paidOn = "2026-03-12", rowVersion = await RowVersionAsync(api, cast.Executive, executives) })).StatusCode);
        var left = await Json(await api.SendAsync(HttpMethod.Get, pendingQuery, cast.Executive));
        Assert.Equal((1, 20_000m), (left.GetProperty("totalCount").GetInt32(), left.Money("totalAmount")));
        Assert.Equal(20_000m, (await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId)).GetProperty("figures").Money("pendingPayments"));
        Assert.Equal(0, await api.QuerySubAsync(db => db.SubPayments.CountAsync(payment => payment.ContractId == account.ContractId)));

        // The manager hears of the approval of their request.
        var told = await WaitForNoticeAsync(api, cast.Manager, "RecordApproved");
        Assert.Contains(told, notice => notice.GetProperty("entityKey").GetString() == managers.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [DatabaseFact]
    public async Task Overpayment_bad_amounts_resends_and_concurrent_payments_never_pay_an_entry_twice()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PAY-GUARD");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var account = await RecordEntriesAsync(api, cast.Executive, cast.ProjectId, toto);

        // Zero, negative or three decimals: 400; more than is owed: 409 and the preview says it doesn't fit.
        foreach (var bad in new[] { "0", "-5", "10.005" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts/{account.ContractId}/payment-preview?amount={bad}", cast.Executive)).StatusCode);
        }

        Assert.Equal("exceeds_outstanding", await CodeOf(await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 137_480.01m)));
        Assert.Equal(HttpStatusCode.BadRequest, (await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 0m)).StatusCode);

        // The same form sent twice: one request, one payment.
        var key = Guid.NewGuid();
        var first = await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 1_800m, key);
        var again = await RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 1_800m, key);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        await api.SettleAsync(cast.Accountant, (await Json(first)).GetProperty("financeRequest"));
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubPayments.CountAsync(payment => payment.ContractId == account.ContractId)));

        // Two payments of 80,000 at once: 135,680 is left, so one goes through and the other is refused.
        var both = await Task.WhenAll(
            RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 80_000m),
            RequestAsync(api, cast.Executive, cast.ProjectId, account.ContractId, 80_000m));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], both.Select(response => response.StatusCode).Order().ToArray());

        // One entry paid in installments: 1,000 then 500 of the 1,500 rental, chosen in manual mode.
        await PayAsync(api, cast, account.ContractId, 1_000m, [Pick(account.MeasurementIds[1], 1_000m)]);
        await PayAsync(api, cast, account.ContractId, 500m, [Pick(account.MeasurementIds[1], 500m)]);
        var open = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, account.ContractId);
        Assert.DoesNotContain(open.GetProperty("items").EnumerateArray(), item => item.Id() == account.MeasurementIds[1]);

        // No entry is ever allocated more than its amount; nothing more than was paid is allocated.
        var overAllocated = await api.QuerySubAsync(db => db.ProgressMeasurements
            .Where(measurement => measurement.ContractItem.ContractId == account.ContractId)
            .CountAsync(measurement => db.SubPaymentAllocations.Where(allocation => allocation.MeasurementId == measurement.Id && allocation.Payment.VoidedAt == null).Sum(allocation => (decimal?)allocation.Amount) > measurement.Amount));
        Assert.Equal(0, overAllocated);
        var (paid, applied) = await api.QuerySubAsync(async db => (
            await db.SubPayments.Where(payment => payment.ContractId == account.ContractId && payment.VoidedAt == null).SumAsync(payment => payment.Amount),
            await db.SubPaymentAllocations.Where(allocation => allocation.Payment.ContractId == account.ContractId && allocation.Payment.VoidedAt == null).SumAsync(allocation => allocation.Amount)));
        Assert.Equal((3_300m, 3_300m), (paid, applied));
    }

    private static decimal[] Lines(JsonElement preview, string property) =>
        preview.GetProperty("lines").EnumerateArray().Select(line => line.Money(property)).ToArray();

    private static object Pick(int measurementId, decimal amount) => new { kind = "Measurement", id = measurementId, amount };

    private static Task<HttpResponseMessage> RequestAsync(ProjectsApi api, Session session, int projectId, int contractId, decimal amount, Guid? key = null, object[]? picks = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/payment-requests", session, new
        {
            funding = "Company",
            paymentDate = "2026-03-12",
            amount,
            method = "Cash",
            idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
            allocations = picks,
        });

    /// <summary>The Executive asks and pays from the cash box (approve and pay).</summary>
    private static async Task PayAsync(ProjectsApi api, SubcontractsApi.Cast cast, int contractId, decimal amount, object[]? picks = null)
    {
        var response = await RequestAsync(api, cast.Executive, cast.ProjectId, contractId, amount, picks: picks);
        await EnsureStatus(response, HttpStatusCode.Created);
        var paid = await api.SettleAsync(cast.Accountant, (await Json(response)).GetProperty("financeRequest"));
        Assert.Equal("Paid", paid.GetProperty("request").GetProperty("status").GetString());
    }

    private static async Task<string?> RowVersionAsync(ProjectsApi api, Session session, int requestId) =>
        (await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests/{requestId}", session))).GetProperty("rowVersion").GetString();

    private static async Task<JsonElement> GetAsync(ProjectsApi api, Session session, string path)
    {
        var response = await api.SendAsync(HttpMethod.Get, path, session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static Task<JsonElement> OpenWorkAsync(ProjectsApi api, Session session, int projectId, int contractId) =>
        GetAsync(api, session, $"/api/projects/{projectId}/subcontracts/{contractId}/open-work");

    private static Task<JsonElement> PreviewAsync(ProjectsApi api, Session session, int projectId, int contractId, decimal amount) =>
        GetAsync(api, session, $"/api/projects/{projectId}/subcontracts/{contractId}/payment-preview?amount={amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    private static Task<JsonElement> ProjectListAsync(ProjectsApi api, Session session, int projectId) =>
        GetAsync(api, session, $"/api/projects/{projectId}/subcontracts");

    private static Task<JsonElement> StatementAsync(ProjectsApi api, Session session, int subcontractorId) =>
        GetAsync(api, session, $"/api/subcontractors/{subcontractorId}/account?pageSize=100");

    /// <summary>The treasury movements of the project's paid requests: (account, total), by account.</summary>
    private static Task<List<(string, decimal)>> LedgerAsync(ProjectsApi api, int projectId) =>
        api.QuerySubAsync(async db => (await db.Database
                .SqlQueryRaw<LedgerTotal>(
                    "SELECT [Account], SUM(ABS([Amount])) AS [Total] FROM [finance].[LedgerEntry] WHERE [ProjectId] = {0} AND [PaymentRequestId] IS NOT NULL AND [ReversesEntryId] IS NULL GROUP BY [Account]",
                    projectId)
                .ToListAsync())
            .OrderBy(row => row.Account)
            .Select(row => (row.Account, row.Total))
            .ToList());

    private sealed record LedgerTotal(string Account, decimal Total);

    /// <summary>Notices are dispatched after the commit: wait until one of <paramref name="type"/> is stored.</summary>
    private static async Task<List<JsonElement>> WaitForNoticeAsync(ProjectsApi api, Session session, string type)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var found = (await Json(await api.SendAsync(HttpMethod.Get, "/api/notifications?pageSize=100", session))).GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == type).ToList();
            if (found.Count > 0 || timer.Elapsed > TimeSpan.FromSeconds(30))
            {
                return found;
            }

            await Task.Delay(250);
        }
    }
}
