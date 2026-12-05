using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// "تسجيل مصروف ← مقاول باطن": work done by a subcontractor recorded line by line (description, unit, quantity × unit
/// price) on an open account, payable at once when the Executive records it; payments name the entries they pay, are
/// never more than is owed, debit their source once and never add cost (owner decisions, 2026-12-05).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OpenAccountWorkTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task Work_recorded_by_the_executive_opens_an_account_counts_at_once_and_owes_the_total_with_nothing_paid()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-001");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");

        var first = await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "16 يومية إيجار زرجينة", "Day", 16m, 450m, "2026-03-10");
        await EnsureStatus(first, HttpStatusCode.Created);
        var entry1 = await Json(first);
        Assert.True(entry1.GetProperty("openedAccount").GetBoolean());
        Assert.Equal(7_200m, entry1.GetProperty("measurement").Money("amount"));
        Assert.Equal("Approved", entry1.GetProperty("measurement").GetProperty("status").GetString());

        // A sent total is never read: the server multiplies.
        var second = await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", "Job", 1m, 450_000m, "2026-03-11", extra: new() { ["amount"] = 1m });
        await EnsureStatus(second, HttpStatusCode.Created);
        var entry2 = await Json(second);
        Assert.False(entry2.GetProperty("openedAccount").GetBoolean());
        var accountId = entry1.GetProperty("contractId").GetInt32();
        Assert.Equal(accountId, entry2.GetProperty("contractId").GetInt32());

        var open = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, accountId);
        Assert.Equal("OpenAccount", open.GetProperty("model").GetString());
        Assert.Equal(457_200m, open.Money("outstanding"));
        Assert.Equal(2, open.GetProperty("items").GetArrayLength());

        // Cost of the project, once; nothing paid; no commitment from an open account.
        var cost = await api.CostFiguresAsync(cast.ProjectId);
        Assert.Equal(457_200m, cost.Recognized);
        Assert.Equal(0m, cost.Committed);

        var statement = await StatementAsync(api, cast.Executive, toto);
        Assert.Equal(457_200m, statement.GetProperty("totals").Money("outstandingWork"));
        Assert.Equal(0m, statement.GetProperty("totals").Money("paidTotal"));
        var line = statement.GetProperty("ledger").EnumerateArray().Single(row => row.GetProperty("description").GetString() == "16 يومية إيجار زرجينة");
        Assert.Equal((16m, "Day", 450m, 7_200m, 0m, 7_200m), (line.Money("quantity"), line.GetProperty("unit").GetString(), line.Money("unitPrice"), line.Money("workAmount"), line.Money("paid"), line.Money("remaining")));
        Assert.Equal("SUB-OPEN-001", line.GetProperty("projectCode").GetString());

        // The filters pick lines.
        Assert.Single((await StatementAsync(api, cast.Executive, toto, "&search=نجارة")).GetProperty("ledger").EnumerateArray());
        Assert.Single((await StatementAsync(api, cast.Executive, toto, "&from=2026-03-11&type=Work")).GetProperty("ledger").EnumerateArray());
    }

    [DatabaseFact]
    public async Task Someone_elses_entry_waits_for_review_and_is_cost_only_once_approved()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-002");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");

        var recorded = await Json(await RecordAsync(api, cast.Manager, cast.ProjectId, toto, "حفر يدوي", "M3", 10m, 120m, "2026-03-10"));
        var measurement = recorded.GetProperty("measurement");
        Assert.Equal("Recorded", measurement.GetProperty("status").GetString());
        Assert.Equal(0m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);

        // Not payable yet.
        var accountId = recorded.GetProperty("contractId").GetInt32();
        var early = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 100m, "Company", "Cash");
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_outstanding"), (early.StatusCode, await CodeOf(early)));
        var statement = await StatementAsync(api, cast.Executive, toto);
        Assert.Equal("WorkPending", Assert.Single(statement.GetProperty("ledger").EnumerateArray()).GetProperty("type").GetString());

        // The manager can't approve their own entry; the Executive can.
        Assert.Contains((await api.ReviewAsync(cast.Manager, cast.ProjectId, "measurements", measurement, "approve")).StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.Forbidden });
        await api.ApprovedAsync(cast.Executive, cast.ProjectId, "measurements", measurement);
        Assert.Equal(1_200m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
    }

    [DatabaseFact]
    public async Task Paying_part_of_an_entry_at_once_pays_that_entry_debits_the_cash_box_once_and_adds_no_cost()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-003");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var entry = await Json(await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "16 يومية إيجار زرجينة", "Day", 16m, 450m, "2026-03-10"));
        var accountId = entry.GetProperty("contractId").GetInt32();
        var measurementId = entry.GetProperty("measurement").Id();

        // دفعت كام؟ 2,000 of the 7,200, from the company's cash box, for this entry.
        var request = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 2_000m, "Company", "Cash", [Pick(measurementId, 2_000m)]);
        await EnsureStatus(request, HttpStatusCode.Created);
        var financeRequest = (await Json(request)).GetProperty("financeRequest");
        var paid = await api.SettleAsync(cast.Accountant, financeRequest);
        Assert.Equal("Paid", paid.GetProperty("request").GetProperty("status").GetString());

        var open = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, accountId);
        var item = Assert.Single(open.GetProperty("items").EnumerateArray());
        Assert.Equal((2_000m, 5_200m), (item.Money("paid"), item.Money("remaining")));
        Assert.Equal(5_200m, open.Money("outstanding"));

        Assert.Equal([("Cash", 2_000m)], await LedgerAsync(api, cast.ProjectId));
        Assert.Equal(7_200m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
    }

    [DatabaseFact]
    public async Task Installments_from_different_sources_pay_chosen_entries_until_the_balance_is_what_is_left()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-004");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var small = await Json(await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "16 يومية إيجار زرجينة", "Day", 16m, 450m, "2026-03-10"));
        var big = await Json(await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", "Job", 1m, 450_000m, "2026-03-11"));
        var accountId = small.GetProperty("contractId").GetInt32();
        var (smallId, bigId) = (small.GetProperty("measurement").Id(), big.GetProperty("measurement").Id());

        // Payment 1: 100,000 over both entries, in cash. Payment 2: 50,000 on the big one, by cheque (the bank).
        await PayAsync(api, cast, accountId, 100_000m, "Cash", [Pick(smallId, 7_200m), Pick(bigId, 92_800m)]);
        await PayAsync(api, cast, accountId, 50_000m, "Cheque", [Pick(bigId, 50_000m)]);

        var open = await OpenWorkAsync(api, cast.Executive, cast.ProjectId, accountId);
        Assert.Equal(307_200m, open.Money("outstanding"));
        var left = Assert.Single(open.GetProperty("items").EnumerateArray());
        Assert.Equal((bigId, 142_800m, 307_200m), (left.Id(), left.Money("paid"), left.Money("remaining")));

        var totals = (await StatementAsync(api, cast.Executive, toto)).GetProperty("totals");
        Assert.Equal((457_200m, 150_000m, 307_200m), (totals.Money("executed"), totals.Money("paidTotal"), totals.Money("outstandingWork")));
        Assert.Equal([("Bank", 50_000m), ("Cash", 100_000m)], await LedgerAsync(api, cast.ProjectId));
        Assert.Equal(457_200m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
    }

    [DatabaseFact]
    public async Task More_than_is_owed_or_than_an_entry_has_left_is_refused_and_picks_must_add_up()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-005");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var entry = await Json(await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", "Job", 1m, 10_000m, "2026-03-10"));
        var accountId = entry.GetProperty("contractId").GetInt32();
        var id = entry.GetProperty("measurement").Id();

        var over = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 10_000.01m, "Company", "Cash");
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_outstanding"), (over.StatusCode, await CodeOf(over)));
        var overAccountant = await api.PayAsync(cast.Accountant, cast.ProjectId, accountId, SubcontractsApi.PaymentBody(10_000.01m));
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_outstanding"), (overAccountant.StatusCode, await CodeOf(overAccountant)));

        var notAddingUp = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 500m, "Company", "Cash", [Pick(id, 400m)]);
        Assert.Equal(HttpStatusCode.BadRequest, notAddingUp.StatusCode);

        await PayAsync(api, cast, accountId, 9_000m, "Cash", [Pick(id, 9_000m)]);
        var tooMuchOnEntry = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 1_000.01m, "Company", "Cash", [Pick(id, 1_000.01m)]);
        Assert.Equal(HttpStatusCode.Conflict, tooMuchOnEntry.StatusCode);

        // Two requests can't take the same 1,000: the second is over what is owed while the first is open.
        await EnsureStatus(await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 1_000m, "Company", "Cash", [Pick(id, 1_000m)]), HttpStatusCode.Created);
        var twice = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 1_000m, "Company", "Cash", [Pick(id, 1_000m)]);
        Assert.Equal((HttpStatusCode.Conflict, "exceeds_outstanding"), (twice.StatusCode, await CodeOf(twice)));
    }

    [DatabaseFact]
    public async Task A_resent_entry_or_payment_records_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-OPEN-006");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var key = Guid.NewGuid();

        var first = await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", "Job", 1m, 10_000m, "2026-03-10", key);
        var again = await RecordAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", "Job", 1m, 10_000m, "2026-03-10", key);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal((await Json(first)).GetProperty("measurement").Id(), (await Json(again)).GetProperty("measurement").Id());
        Assert.Equal(1, await api.QuerySubAsync(db => db.ProgressMeasurements.CountAsync()));
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubContracts.CountAsync()));

        var accountId = (await Json(first)).GetProperty("contractId").GetInt32();
        var payKey = Guid.NewGuid();
        var pay1 = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 1_000m, "Company", "Cash", key: payKey);
        var pay2 = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 1_000m, "Company", "Cash", key: payKey);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (pay1.StatusCode, pay2.StatusCode));
        var paid = await api.SettleAsync(cast.Accountant, (await Json(pay1)).GetProperty("financeRequest"));
        Assert.Equal("Paid", paid.GetProperty("request").GetProperty("status").GetString());
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubPayments.CountAsync()));
        Assert.Equal([("Cash", 1_000m)], await LedgerAsync(api, cast.ProjectId));
    }

    [DatabaseFact]
    public async Task Without_the_right_permission_nobody_records_work_or_pays_and_voided_history_stays()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var projectId = (await api.CreateProjectAsync(executive, "SUB-OPEN-007", managerId, siteEngineers: [engineerId])).GetProperty("id").GetInt32();
        var toto = await api.CreateCompanyAsync(executive, "Ahmed Toto");
        var entry = await Json(await RecordAsync(api, executive, projectId, toto, "نجارة الأعمدة", "Job", 1m, 10_000m, "2026-03-10"));
        var accountId = entry.GetProperty("contractId").GetInt32();

        // The engineer's work waits for review. Staff (no subcontractors or payments rights) record and pay nothing.
        Assert.Equal("Recorded", (await Json(await RecordAsync(api, engineer, projectId, toto, "حفر", "M3", 1m, 100m, "2026-03-10"))).GetProperty("measurement").GetProperty("status").GetString());
        var (_, staff) = await api.CreateSignedInUserAsync(executive, "staff");
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(api, staff, projectId, toto, "حفر", "M3", 1m, 100m, "2026-03-10")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PayAsync(staff, projectId, accountId, SubcontractsApi.PaymentBody(100m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(api, staff, projectId, accountId, 100m, "Company", "Cash")).StatusCode);

        // A paid installment voided by the Executive stays on the statement, with its void.
        var request = await Json(await RequestAsync(api, executive, projectId, accountId, 4_000m, "Company", "Cash", [Pick(entry.GetProperty("measurement").Id(), 4_000m)]));
        var paid = await api.SettleAsync(accountant, request.GetProperty("financeRequest"));
        var payment = (await api.ContractAsync(executive, projectId, accountId)).GetProperty("payments").EnumerateArray()
            .Single(row => row.Id() == paid.GetProperty("sourcePaymentId").GetInt32());
        await EnsureStatus(await api.VoidAsync(executive, projectId, payment), HttpStatusCode.OK);

        var ledger = (await StatementAsync(api, executive, toto)).GetProperty("ledger").EnumerateArray().Select(row => row.GetProperty("type").GetString()).ToList();
        Assert.Contains("Payment", ledger);
        Assert.Contains("PaymentVoided", ledger);
        Assert.Equal(10_000m, (await OpenWorkAsync(api, executive, projectId, accountId)).Money("outstanding"));
    }

    private static object Pick(int measurementId, decimal amount) => new { kind = "Measurement", id = measurementId, amount };

    private static Task<HttpResponseMessage> RecordAsync(
        ProjectsApi api, Session session, int projectId, int subcontractorId, string description, string unit, decimal quantity, decimal unitPrice,
        string workDate, Guid? key = null, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["subcontractorId"] = subcontractorId,
            ["workDate"] = workDate,
            ["description"] = description,
            ["unit"] = unit,
            ["quantity"] = quantity,
            ["unitPrice"] = unitPrice,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        };
        foreach (var (name, value) in extra ?? [])
        {
            body[name] = value;
        }

        return api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontractor-work", session, body);
    }

    private static Task<HttpResponseMessage> RequestAsync(
        ProjectsApi api, Session session, int projectId, int contractId, decimal amount, string funding, string method, object[]? picks = null, Guid? key = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/payment-requests", session, new
        {
            funding,
            paymentDate = "2026-03-12",
            amount,
            method,
            reference = "R-1",
            idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
            allocations = picks,
        });

    /// <summary>A company payment the Executive asks for and pays out (cheques are confirmed by the accountant).</summary>
    private static async Task PayAsync(ProjectsApi api, SubcontractsApi.Cast cast, int contractId, decimal amount, string method, object[] picks)
    {
        var response = await RequestAsync(api, cast.Executive, cast.ProjectId, contractId, amount, "Company", method, picks);
        await EnsureStatus(response, HttpStatusCode.Created);
        var paid = await api.SettleAsync(cast.Accountant, (await Json(response)).GetProperty("financeRequest"));
        Assert.Equal("Paid", paid.GetProperty("request").GetProperty("status").GetString());
    }

    private static async Task<JsonElement> OpenWorkAsync(ProjectsApi api, Session session, int projectId, int contractId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/projects/{projectId}/subcontracts/{contractId}/open-work", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static async Task<JsonElement> StatementAsync(ProjectsApi api, Session session, int subcontractorId, string query = "")
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/subcontractors/{subcontractorId}/account?pageSize=100{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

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
}
