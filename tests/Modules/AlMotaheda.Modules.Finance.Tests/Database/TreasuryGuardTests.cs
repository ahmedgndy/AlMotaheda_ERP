using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Finance.Tests.Database.TreasuryCustodyTests;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// Money can't leave the treasury by a side door (engineering audit 2026-12-13): a payment or a transfer dated before
/// the account's opening date is refused (the balance starts at that date, so it would never show), and reversing a
/// transfer received into the treasury, or into a custody kept by Finance under policy Block, is money out of that
/// account: refused when the account no longer holds it.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TreasuryGuardTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")));

    [DatabaseFact]
    public async Task A_payment_or_a_transfer_dated_before_the_treasury_opening_is_refused_and_nothing_moves()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var cash = await Treasury(api, cast.Executive, "Cash");
        var opening = Today.AddDays(-10);
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", cast.Executive,
            new { openingBalance = 100_000m, openingDate = Iso(opening), notes = "Audit opening", rowVersion = cash.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);

        // A supplier invoice paid in cash: dated before the opening it is refused, the request stays Approved-able.
        var cemex = await api.CreateSupplierAsync(cast.Executive, "Cemex");
        var invoice = await api.RecordApprovedAsync(cast.Engineer, cast.Accountant, cast.ProjectId, SupplyBody(cemex, 10m, 100m, "Credit"));
        var body = JsonSerializer.SerializeToElement(PaymentBody(cemex, 1_000m, [(invoice.Id(), 1_000m)])).EnumerateObject()
            .ToDictionary(property => property.Name, property => (object?)property.Value);
        body["method"] = "Cash";
        var created = await api.PayAsync(cast.Accountant, cast.ProjectId, body);
        await EnsureStatus(created, HttpStatusCode.Created);
        var requestId = (await Json(created)).Id();

        var early = await RequestStepAsync(api, cast.Executive, requestId, "approve-and-pay", new { paidOn = Iso(Today.AddDays(-20)) });
        Assert.Equal("before_opening_date", await CodeOf(early));
        Assert.Equal(100_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        var paid = await RequestStepAsync(api, cast.Executive, requestId, "approve-and-pay", new { paidOn = Iso(opening) });
        await EnsureStatus(paid, HttpStatusCode.OK);
        Assert.Equal(99_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // A transfer out of the treasury: the disbursement can't be dated before the opening either.
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        var transfer = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, Funding(account.Id(), 20_000m)));
        transfer = await Stepped(api, cast.Executive, transfer, "approve");
        Assert.Equal("before_opening_date", await CodeOf(await Step(api, cast.Accountant, transfer, "disburse", new { on = Iso(Today.AddDays(-11)) })));
        Assert.Equal(99_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
        transfer = await Stepped(api, cast.Accountant, transfer, "disburse", new { on = Iso(Today) });
        Assert.Equal(79_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
    }

    [DatabaseFact]
    public async Task Reversing_a_return_into_the_treasury_is_refused_once_the_cash_box_has_spent_it()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 100_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        await FundedAsync(api, cast, account.Id(), 60_000m);

        // The Accountant hands the 60,000 back to the cash box (Cash 100,000 again).
        var back = await ReturnedAsync(api, cast, account.Id(), 60_000m);
        Assert.Equal(100_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // The cash box pays 90,000 out again; it holds 10,000.
        await FundedAsync(api, cast, account.Id(), 90_000m);
        Assert.Equal(10_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // Reversing the return would take 60,000 out of a cash box holding 10,000: refused, nothing moves.
        Assert.Equal("treasury_insufficient", await CodeOf(await Step(api, cast.Executive, back, "reverse", new { reason = "Counted twice" })));
        Assert.Equal(10_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
        Assert.Equal(90_000m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));
    }

    [DatabaseFact]
    public async Task Under_policy_block_reversing_a_transfer_the_accountant_already_handed_on_is_refused()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:CustodyBalanceCheck"] = "Block" });
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 100_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        var funding = await FundedAsync(api, cast, account.Id(), 50_000m);

        // The Accountant gives 40,000 back to the cash box: the custody holds 10,000.
        await ReturnedAsync(api, cast, account.Id(), 40_000m);
        Assert.Equal(10_000m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));

        // Reversing the 50,000 funding would leave the custody at -40,000: refused under Block, nothing moves.
        Assert.Equal("custody_insufficient", await CodeOf(await Step(api, cast.Executive, funding, "reverse", new { reason = "Wrong amount" })));
        Assert.Equal(10_000m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));
        Assert.Equal(90_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
    }

    private static object Funding(int accountId, decimal amount) => new
    {
        amount, purpose = "CustodyAdvance", source = new { kind = "Treasury", treasuryAccount = "Cash" }, destination = new { kind = "Custody", accountId },
        notes = "Weekly cash", idempotencyKey = Guid.NewGuid().ToString(),
    };

    /// <summary>The Accountant's custody gives <paramref name="amount"/> back to the cash box: requested, approved, paid out and received.</summary>
    private static async Task<JsonElement> ReturnedAsync(ProjectsApi api, CoreApi.Cast cast, int accountId, decimal amount)
    {
        var requested = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, new
        {
            amount, purpose = "CustodyReturn", source = new { kind = "Custody", accountId }, destination = new { kind = "Treasury", treasuryAccount = "Cash" },
            notes = "Unused cash", idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(requested, HttpStatusCode.Created);
        var transfer = await Json(requested);
        if (transfer.GetProperty("status").GetString() == "Requested")
        {
            transfer = await Stepped(api, cast.Executive, transfer, "approve");
        }

        transfer = await Stepped(api, cast.Accountant, transfer, "disburse");
        return await Stepped(api, cast.Accountant, transfer, "receive");
    }

    private static async Task<HttpResponseMessage> RequestStepAsync(ProjectsApi api, Session session, int requestId, string step, object extra)
    {
        var executive = await api.SignInExecutiveAsync();
        var body = JsonSerializer.SerializeToElement(extra).EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value);
        body["rowVersion"] = await api.RequestRowVersionAsync(executive, requestId);
        return await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{requestId}/{step}", session, body);
    }
}
