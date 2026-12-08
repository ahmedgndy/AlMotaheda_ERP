using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// The company treasury and the custody hierarchy on SQL Server: the Executive sets the opening balance once; the
/// Accountant asks for cash, the Executive approves, the cash leaves the treasury and lands in the Accountant's
/// custody; the ledger and the reports show it as an internal transfer, never a payment; cash counts never move a
/// balance, adjustments do, period closes keep every entry and refuse anything dated inside them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TreasuryCustodyTests(SqlServerFixture database)
{
    // The company date (Africa/Cairo), as the server dates records; the UTC date differs between 00:00 and 03:00.
    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")));

    [DatabaseFact]
    public async Task The_opening_balance_is_set_once_and_a_funding_moves_cash_from_the_treasury_to_the_accountants_custody()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();

        // A: nothing is set yet; the Executive sets the Cash opening balance; nobody sets it twice, nobody but an Executive.
        var before = await Treasury(api, cast.Executive, "Cash");
        Assert.Equal((false, 0m, 0m), (before.GetProperty("openingSet").GetBoolean(), before.Money("openingBalance"), before.Money("balance")));
        var refused = await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", cast.Accountant, Opening(1_000_000m, before));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var opened = await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", cast.Executive, Opening(1_000_000m, before));
        await EnsureStatus(opened, HttpStatusCode.OK);
        var cash = await Json(opened);
        Assert.Equal((true, 1_000_000m, 1_000_000m, 1_000_000m), (cash.GetProperty("openingSet").GetBoolean(), cash.Money("openingBalance"), cash.Money("balance"), cash.Money("available")));
        Assert.Equal("opening_balance_set", await CodeOf(await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", cast.Executive, Opening(5m, cash))));

        // B: the Accountant's custody account, opened once.
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        Assert.Equal(("Accountant", "Active", "Finance", 0m), (account.GetProperty("kind").GetString(), account.GetProperty("status").GetString(), account.GetProperty("ledgerOwner").GetString(), account.Money("posted")));
        Assert.StartsWith("CA-", account.GetProperty("number").GetString());
        Assert.Equal("custody_account_exists", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-accounts", cast.Accountant, AccountBody(cast.Accountant.UserId))));

        // The Accountant asks for 60,000 out of the treasury; the same form twice is one request.
        var key = Guid.NewGuid();
        var requested = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 60_000m, key));
        await EnsureStatus(requested, HttpStatusCode.Created);
        var transfer = await Json(requested);
        Assert.Equal(("Requested", "CustodyAdvance", "Treasury", "Cash", "Custody"), (transfer.GetProperty("status").GetString(), transfer.GetProperty("purpose").GetString(),
            transfer.GetProperty("sourceKind").GetString(), transfer.GetProperty("sourceTreasuryAccount").GetString(), transfer.GetProperty("destinationKind").GetString()));
        var again = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 60_000m, key));
        Assert.Equal((HttpStatusCode.OK, transfer.Id()), (again.StatusCode, (await Json(again)).Id()));

        // Requested: the treasury shows it reserved; the balance is untouched.
        var reserved = await Treasury(api, cast.Executive, "Cash");
        Assert.Equal((1_000_000m, 60_000m, 940_000m), (reserved.Money("balance"), reserved.Money("reserved"), reserved.Money("available")));

        // The Accountant can't approve (no payments Approve); the Executive does.
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Accountant, transfer, "approve", new { note = "Please" })).StatusCode);
        transfer = await Stepped(api, cast.Executive, transfer, "approve", new { note = "Weekly cash" });
        Assert.Equal("Approved", transfer.GetProperty("status").GetString());
        Assert.Equal(0m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));

        // Disbursed: the cash left the treasury (ledger), and is in transit to the account.
        transfer = await Stepped(api, cast.Accountant, transfer, "disburse", new { reference = "CASH-0042" });
        Assert.Equal(("Disbursed", "CASH-0042"), (transfer.GetProperty("status").GetString(), transfer.GetProperty("disbursementReference").GetString()));
        var disbursed = await Treasury(api, cast.Executive, "Cash");
        Assert.Equal((940_000m, 0m, 940_000m, 60_000m), (disbursed.Money("balance"), disbursed.Money("reserved"), disbursed.Money("available"), disbursed.Money("internalTransfersOut")));
        var inTransit = await Account(api, cast.Accountant, account.Id());
        Assert.Equal((0m, 60_000m), (inTransit.Money("posted"), inTransit.Money("inTransit")));

        // Received: the account holds it; the balances only moved on disbursement and receipt.
        transfer = await Stepped(api, cast.Accountant, transfer, "receive", new { note = "Counted" });
        Assert.Equal("Received", transfer.GetProperty("status").GetString());
        Assert.Equal(["Request", "Approve", "Disburse", "Receive"], transfer.GetProperty("events").EnumerateArray().Select(step => step.GetProperty("action").GetString()));
        var funded = await Account(api, cast.Accountant, account.Id());
        Assert.Equal((60_000m, 0m, 0m, 60_000m), (funded.Money("posted"), funded.Money("pending"), funded.Money("inTransit"), funded.Money("available")));
        var statement = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{account.Id()}", cast.Accountant));
        var movement = Assert.Single(statement.GetProperty("movements").EnumerateArray());
        Assert.Equal(("TransferIn", "Posted", 60_000m, transfer.Id()), (movement.GetProperty("kind").GetString(), movement.GetProperty("status").GetString(), movement.Money("amount"), movement.GetProperty("transferId").GetInt32()));

        // C: the ledger has one entry, an internal transfer with no payment request behind it...
        var ledger = await Json(await api.SendAsync(HttpMethod.Get, "/api/ledger", cast.Accountant));
        var entry = Assert.Single(ledger.GetProperty("items").EnumerateArray());
        Assert.Equal((-60_000m, "Cash", "CustodyAdvance", "CustodyAccount", account.Id(), true), (entry.Money("amount"), entry.GetProperty("account").GetString(),
            entry.GetProperty("purpose").GetString(), entry.GetProperty("counterpartyType").GetString(), entry.GetProperty("counterpartyId").GetInt32(), entry.GetProperty("isInternalTransfer").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("paymentRequestId").ValueKind);
        Assert.Equal(transfer.Id(), entry.GetProperty("custodyTransferId").GetInt32());

        // ...and the reports keep it apart from payments.
        var cashReport = await Report(api, cast.Accountant, $"FIN-CASH?from={Iso(Today.AddDays(-7))}&to={Iso(Today.AddDays(1))}");
        Assert.Equal((0m, 60_000m, 0m, -60_000m), (Total(cashReport, "moneyOut"), Total(cashReport, "internalOut"), Total(cashReport, "paidFromCustody"), Total(cashReport, "net")));
        var treasuryReport = await Report(api, cast.Executive, "FIN-TREASURY");
        var row = Rows(treasuryReport).Single(cells => cells.GetProperty("account").GetString() == "Cash");
        Assert.Equal((1_000_000m, 60_000m, 940_000m), (row.Money("openingBalance"), row.Money("internalOut"), row.Money("balance")));
        var custodians = await Report(api, cast.Accountant, "FIN-CUSTODY");
        Assert.Equal(60_000m, Rows(custodians).Single(cells => cells.GetProperty("number").GetString() == account.GetProperty("number").GetString()).Money("posted"));
        var ledgerReport = await Report(api, cast.Accountant, $"FIN-LEDGER?from={Iso(Today.AddDays(-7))}&to={Iso(Today.AddDays(1))}");
        Assert.Equal("Internal transfer", Assert.Single(Rows(ledgerReport)).GetProperty("kind").GetString());

        // The Executive's supervision view: who initiated the transfer, who decided it, the evidence, without asking anyone.
        var activity = await Report(api, cast.Executive, $"FIN-ACTIVITY?from={Iso(Today.AddDays(-7))}&to={Iso(Today)}");
        var step = Assert.Single(Rows(activity));
        Assert.Equal(("CustodyTransfer", transfer.GetProperty("number").GetString(), "Received", 60_000m, "Treasury (Cash)", account.GetProperty("number").GetString(), "CASH-0042"),
            (step.GetProperty("kind").GetString(), step.GetProperty("number").GetString(), step.GetProperty("status").GetString(), step.Money("amount"),
             step.GetProperty("source").GetString(), step.GetProperty("destination").GetString(), step.GetProperty("evidence").GetString()));
        Assert.Equal((JsonValueKind.String, JsonValueKind.String), (step.GetProperty("initiatedBy").ValueKind, step.GetProperty("decidedBy").ValueKind));
        Assert.Empty(Rows(await Report(api, cast.Executive, $"FIN-ACTIVITY?from={Iso(Today.AddDays(-7))}&to={Iso(Today)}&actorUserId={cast.Engineer.UserId}")));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, $"/api/reports/FIN-ACTIVITY?from={Iso(Today.AddDays(-7))}&to={Iso(Today)}", cast.Manager)).StatusCode);
    }

    [DatabaseFact]
    public async Task The_treasury_never_goes_below_zero_even_under_the_warn_policy()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);

        // Warn lets a custody go negative; a bank account or cash box can't, so asking for more than it holds is refused
        // at once (and again at approval), and nothing is reserved.
        Assert.Equal("treasury_insufficient", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 2_000_000m, Guid.NewGuid()))));
        Assert.Equal(0m, (await Treasury(api, cast.Executive, "Cash")).Money("reserved"));

        // Within what it holds, it goes through.
        var fits = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 400_000m, Guid.NewGuid())));
        Assert.Equal("Approved", (await Stepped(api, cast.Executive, fits, "approve")).GetProperty("status").GetString());
    }

    [DatabaseFact]
    public async Task Requests_racing_for_the_same_cash_box_never_hold_more_than_it_has()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 100_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);

        // Six requests for 30,000 at the same moment: the cash box takes them one at a time, so three fit and three are refused.
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 30_000m, Guid.NewGuid()))));

        Assert.Equal(3, answers.Count(answer => answer.StatusCode == HttpStatusCode.Created));
        Assert.All(answers.Where(answer => answer.StatusCode != HttpStatusCode.Created), answer => Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode));
        var cash = await Treasury(api, cast.Executive, "Cash");
        Assert.Equal((90_000m, 10_000m), (cash.Money("reserved"), cash.Money("available")));
    }

    [DatabaseFact]
    public async Task A_transfer_comes_out_of_a_custody_the_requester_answers_for_never_someone_elses()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var mine = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        await FundedAsync(api, cast, mine.Id(), 100_000m);

        // The Accountant hands 10,000 of their own custody to the engineer's project custody: the legitimate transfer.
        var handed = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, new
        {
            amount = 10_000m, source = new { kind = "Custody", accountId = mine.Id() }, destination = EngineerProject(cast.Engineer.UserId, cast.ProjectId), idempotencyKey = Guid.NewGuid().ToString(),
        }));
        handed = await Stepped(api, cast.Executive, handed, "approve");
        handed = await Stepped(api, cast.Accountant, handed, "disburse");
        handed = await Stepped(api, cast.Engineer, handed, "receive");
        var engineers = handed.GetProperty("destinationAccountId").GetInt32();
        var transfersBefore = (await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-transfers", cast.Executive))).GetProperty("totalCount").GetInt32();

        // A custody reviewer still can't spend someone else's custody, even by naming its id in the request.
        var fromEngineer = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, new
        {
            amount = 1_000m, source = new { kind = "Custody", accountId = engineers }, destination = new { kind = "Custody", accountId = mine.Id() }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        Assert.Equal(HttpStatusCode.Forbidden, fromEngineer.StatusCode);

        // Nor hand the treasury's cash to someone else: only an Executive does; the Accountant asks for it into their own.
        var treasuryToEngineer = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, new
        {
            amount = 1_000m, source = new { kind = "Treasury", treasuryAccount = "Cash" }, destination = new { kind = "Custody", accountId = engineers }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        Assert.Equal(HttpStatusCode.Forbidden, treasuryToEngineer.StatusCode);

        // Neither refusal created a transfer or moved a balance; the transfer that went through moved each side once.
        Assert.Equal(transfersBefore, (await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-transfers", cast.Executive))).GetProperty("totalCount").GetInt32());
        Assert.Equal((90_000m, 10_000m), ((await Account(api, cast.Executive, mine.Id())).Money("posted"), (await Account(api, cast.Executive, engineers)).Money("posted")));
        Assert.Equal((900_000m, 0m), ((await Treasury(api, cast.Executive, "Cash")).Money("balance"), (await Treasury(api, cast.Executive, "Cash")).Money("reserved")));
    }

    [DatabaseFact]
    public async Task The_accountant_sees_their_own_custody_and_the_transfers_into_it_never_what_the_executive_holds()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var deposit = await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", cast.Executive, new { amount = 250_000m, source = "Owner capital", idempotencyKey = Guid.NewGuid() });
        await EnsureStatus(deposit, HttpStatusCode.Created);
        var mine = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        var funding = await FundedAsync(api, cast, mine.Id(), 60_000m);

        // The Executive sees the treasury: opening 1,000,000 + deposit 250,000 - funding 60,000.
        Assert.Equal(1_190_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // The Accountant: their own custody and the transfer into it, with its amount...
        Assert.Equal(60_000m, (await Account(api, cast.Accountant, mine.Id())).Money("posted"));
        var seen = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-transfers/{funding.Id()}", cast.Accountant));
        Assert.Equal((60_000m, false), (seen.Money("amount"), seen.GetProperty("overdrawn").GetBoolean()));

        // ...never the treasury's figures: not the balances, not the deposits, not the treasury report.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/treasury", cast.Accountant)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/treasury/deposits", cast.Accountant)).StatusCode);
        Assert.Empty(Rows(await Report(api, cast.Accountant, "FIN-TREASURY")));
        Assert.NotEmpty(Rows(await Report(api, cast.Executive, "FIN-TREASURY")));

        // The ledger and its reports show the Accountant the movements, without the Executive's deposits (with them the
        // movements would add up to what the Executive holds); the Executive sees both.
        var theirs = await Json(await api.SendAsync(HttpMethod.Get, "/api/ledger", cast.Accountant));
        Assert.DoesNotContain(theirs.GetProperty("items").EnumerateArray(), entry => entry.GetProperty("purpose").GetString() == "TreasuryDeposit");
        Assert.Equal((1, -60_000m), (theirs.GetProperty("totalCount").GetInt32(), theirs.GetProperty("totals").Money("net")));
        var executives = await Json(await api.SendAsync(HttpMethod.Get, "/api/ledger", cast.Executive));
        Assert.Equal((2, 190_000m), (executives.GetProperty("totalCount").GetInt32(), executives.GetProperty("totals").Money("net")));
        var period = $"from={Iso(Today.AddDays(-7))}&to={Iso(Today.AddDays(1))}";
        Assert.DoesNotContain(Rows(await Report(api, cast.Accountant, $"FIN-LEDGER?{period}")), cells => cells.GetProperty("kind").GetString() == "Deposit");
        Assert.Equal(0m, Total(await Report(api, cast.Accountant, $"FIN-CASH?{period}"), "moneyIn"));
        Assert.Equal(250_000m, Total(await Report(api, cast.Executive, $"FIN-CASH?{period}"), "moneyIn"));

        // Asking for more than the treasury holds is refused without saying what it holds.
        var tooMuch = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(mine.Id(), 5_000_000m, Guid.NewGuid()));
        var problem = await tooMuch.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        Assert.Contains("treasury_insufficient", problem);
        Assert.DoesNotContain("1190000", problem.Replace(",", "").Replace(".00", ""));
        Assert.DoesNotContain("1,190,000", problem);
    }

    [DatabaseFact]
    public async Task Nobody_reads_funds_approves_adjusts_or_reverses_without_the_right_and_nobody_decides_their_own()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);

        // R: the engineer (custody View + Create, decision P5b: their own custody only) opens no accounts and reads
        // nobody else's: the Accountant's account is not found for them.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/custody-accounts", cast.Engineer, AccountBody(cast.Engineer.UserId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{account.Id()}", cast.Engineer)).StatusCode);
        var listed = await api.SendAsync(HttpMethod.Get, "/api/custody-accounts", cast.Engineer);
        await EnsureStatus(listed, HttpStatusCode.OK);
        Assert.DoesNotContain((await Json(listed)).GetProperty("items").EnumerateArray(), row => row.Id() == account.Id());
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/treasury", cast.Engineer)).StatusCode);

        // Cash out of the treasury needs finance Create: the engineer can't ask for it, even into their own project custody.
        var engineerAsks = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Engineer, new
        {
            amount = 100m,
            source = new { kind = "Treasury", treasuryAccount = "Cash" },
            destination = new { kind = "Custody", accountKind = "EngineerProject", holderUserId = cast.Engineer.UserId, referenceId = cast.ProjectId },
            idempotencyKey = Guid.NewGuid().ToString(),
        });
        Assert.Equal(HttpStatusCode.Forbidden, engineerAsks.StatusCode);

        // Only an Executive decides a transfer, and the requester never decides their own (the Executive's own transfer
        // needs no decision at all: ExecutiveTransferTests).
        var own = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 100m, Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Accountant, own, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Engineer, own, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Manager, own, "approve")).StatusCode);
        await Stepped(api, cast.Accountant, own, "cancel", new { reason = "Asked twice" });

        // A funding the Accountant asked for: someone who is neither a party nor a reviewer doesn't even see it (404), so can't
        // hand out or receive its cash; the Executive (a reviewer, finance Edit) could, the Accountant does.
        var transfer = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 60_000m, Guid.NewGuid())));
        transfer = await Stepped(api, cast.Executive, transfer, "approve");
        Assert.Equal(HttpStatusCode.NotFound, (await Step(api, cast.Manager, transfer, "disburse")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/custody-transfers/{transfer.Id()}", cast.Engineer)).StatusCode);
        transfer = await Stepped(api, cast.Accountant, transfer, "disburse");
        Assert.Equal(HttpStatusCode.NotFound, (await Step(api, cast.Engineer, transfer, "receive")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Step(api, cast.Manager, transfer, "receive")).StatusCode);
        transfer = await Stepped(api, cast.Accountant, transfer, "receive");

        // Adjustments and reversals are a reviewer's; the holder never adjusts their own account.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Engineer, Adjustment(-10m, Today))).StatusCode);
        Assert.Equal("own_record", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Accountant, Adjustment(-10m, Today))));
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Engineer, transfer, "reverse", new { reason = "No" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Manager, transfer, "reverse", new { reason = "No" })).StatusCode);
        // Four eyes on the correction: the Accountant paid this cash out and received it, so someone else reverses it.
        Assert.Equal("own_record", await CodeOf(await Step(api, cast.Accountant, transfer, "reverse", new { reason = "Counted twice" })));

        // A reversal by a reviewer puts the cash back: opposite movements, the ledger nets to zero.
        var reversed = await Stepped(api, cast.Executive, transfer, "reverse", new { reason = "Counted twice" });
        Assert.Equal(("Reversed", "Counted twice"), (reversed.GetProperty("status").GetString(), reversed.GetProperty("closeReason").GetString()));
        Assert.Equal(0m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));
        var ledger = await Json(await api.SendAsync(HttpMethod.Get, "/api/ledger", cast.Accountant));
        Assert.Equal((2, 0m), (ledger.GetProperty("totalCount").GetInt32(), ledger.GetProperty("totals").Money("net")));
        Assert.Equal(1_000_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
    }

    [DatabaseFact]
    public async Task Cash_stays_in_the_one_custody_of_its_holder_across_projects_and_is_handed_to_someone_else_and_reversed()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var otherProjectId = (await api.CreateProjectAsync(cast.Executive, "BDR-MALL-012", cast.Manager.UserId, siteEngineers: [cast.Engineer.UserId])).Id();

        // The engineer holds 5,000, handed on from the Accountant's custody.
        var accountants = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        await FundedAsync(api, cast, accountants.Id(), 5_000m);
        var funding = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, new
        {
            amount = 5_000m, source = new { kind = "Custody", accountId = accountants.Id() }, destination = EngineerProject(cast.Engineer.UserId, cast.ProjectId), idempotencyKey = Guid.NewGuid().ToString(),
        }));
        funding = await Stepped(api, cast.Executive, funding, "approve");
        funding = await Stepped(api, cast.Accountant, funding, "disburse");
        funding = await Stepped(api, cast.Engineer, funding, "receive");
        var first = funding.GetProperty("destinationAccountId").GetInt32();

        // S13: the custody is the engineer's, not the project's. "Moving" cash to their other project is the same account:
        // refused, nothing moves, and the same balance is spent on either project.
        var same = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Engineer, new
        {
            amount = 2_000m, source = new { kind = "Custody", accountId = first }, destination = EngineerProject(cast.Engineer.UserId, otherProjectId), idempotencyKey = Guid.NewGuid().ToString(),
        });
        Assert.Equal("same_account", await CodeOf(same));
        Assert.Equal(5_000m, (await Account(api, cast.Executive, first)).Money("posted"));

        // 2,000 of it goes to the manager's own custody: handed out (a return in the engineer's), then received (a funding in
        // the manager's). Both rows name the same transfer, each in its own custody, so the receipt is not a duplicate.
        var transfer = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Engineer, new
        {
            amount = 2_000m, source = new { kind = "Custody", accountId = first }, destination = new { kind = "Custody", accountKind = "Employee", holderUserId = cast.Manager.UserId }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(transfer, HttpStatusCode.Created);
        var moved = await Stepped(api, cast.Executive, await Json(transfer), "approve");
        moved = await Stepped(api, cast.Engineer, moved, "disburse");
        moved = await Stepped(api, cast.Manager, moved, "receive");
        Assert.Equal("Received", moved.GetProperty("status").GetString());
        var second = moved.GetProperty("destinationAccountId").GetInt32();
        Assert.NotEqual(first, second);
        Assert.Equal((3_000m, 2_000m), ((await Account(api, cast.Executive, first)).Money("posted"), (await Account(api, cast.Executive, second)).Money("posted")));

        // Received twice is refused as a step out of order, never a server error.
        Assert.Equal(HttpStatusCode.Conflict, (await Step(api, cast.Manager, moved, "receive")).StatusCode);

        // The reversal writes the opposite of both rows, again one per custody.
        var reversed = await Stepped(api, cast.Executive, moved, "reverse", new { reason = "Wrong person" });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal((5_000m, 0m), ((await Account(api, cast.Executive, first)).Money("posted"), (await Account(api, cast.Executive, second)).Money("posted")));
    }

    private static object EngineerProject(int holderUserId, int projectId) => new { kind = "Custody", accountKind = "EngineerProject", holderUserId, referenceId = projectId };

    [DatabaseFact]
    public async Task A_cash_count_never_moves_the_balance_an_adjustment_does_and_a_closed_period_keeps_every_entry_and_takes_no_more()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var account = await OpenAccountAsync(api, cast.Accountant, cast.Accountant.UserId);
        await FundedAsync(api, cast, account.Id(), 60_000m, on: Today.AddDays(-3));

        // S: the Accountant counts 59,900: the difference is recorded; the balance stays at 60,000.
        var countKey = Guid.NewGuid();
        var counted = await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/cash-counts", cast.Accountant,
            new { countDate = Iso(Today.AddDays(-2)), countedAmount = 59_900m, notes = "Safe counted with the Executive", idempotencyKey = countKey });
        await EnsureStatus(counted, HttpStatusCode.Created);
        var count = await Json(counted);
        Assert.Equal((60_000m, 59_900m, -100m), (count.Money("bookBalance"), count.Money("countedAmount"), count.Money("difference")));
        Assert.Equal(60_000m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/cash-counts", cast.Accountant,
            new { countedAmount = 59_900m, idempotencyKey = countKey })).StatusCode);
        // Someone who can't see the account can't count it either (404, nothing leaks); the manager, who may count, isn't its holder (403).
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/cash-counts", cast.Engineer,
            new { countedAmount = 1m, idempotencyKey = Guid.NewGuid() })).StatusCode);

        // The one way the difference reaches the balance: a reviewer's adjustment with a reason and evidence, naming the count.
        var noEvidence = await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Executive,
            new { amount = -100m, entryDate = Iso(Today.AddDays(-2)), reason = "Shortage at count", cashCountId = count.Id(), idempotencyKey = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, noEvidence.StatusCode);
        Assert.Contains("evidenceReference", (await Json(noEvidence)).GetProperty("errors").EnumerateObject().Select(field => field.Name));
        var adjustKey = Guid.NewGuid();
        var adjusted = await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Executive,
            Adjustment(-100m, Today.AddDays(-2), cashCountId: count.Id(), key: adjustKey));
        await EnsureStatus(adjusted, HttpStatusCode.Created);
        Assert.Equal(59_900m, (await Json(adjusted)).Money("balanceAfter"));
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Executive,
            Adjustment(-100m, Today.AddDays(-2), cashCountId: count.Id(), key: adjustKey))).StatusCode);
        Assert.Equal(59_900m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));

        // T: the period up to yesterday is closed: a snapshot, every movement still there.
        var closed = await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/period-closes", cast.Executive, new { periodEnd = Iso(Today.AddDays(-1)), notes = "Week closed" });
        await EnsureStatus(closed, HttpStatusCode.Created);
        var close = await Json(closed);
        Assert.Equal((59_900m, 0m), (close.Money("closingBalance"), close.Money("pendingAtClose")));
        Assert.Equal("period_closed", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/period-closes", cast.Executive, new { periodEnd = Iso(Today.AddDays(-2)) })));
        var after = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{account.Id()}", cast.Accountant));
        Assert.Equal(2, after.GetProperty("movements").GetArrayLength());
        Assert.Equal(Iso(Today.AddDays(-1)), after.GetProperty("account").GetProperty("lastPeriodEnd").GetString());

        // Nothing is dated inside the closed period any more; today still is open.
        Assert.Equal("period_closed", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Executive, Adjustment(5m, Today.AddDays(-1)))));
        var late = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(account.Id(), 1_000m, Guid.NewGuid())));
        late = await Stepped(api, cast.Executive, late, "approve");
        late = await Stepped(api, cast.Accountant, late, "disburse");
        Assert.Equal("period_closed", await CodeOf(await Step(api, cast.Accountant, late, "receive", new { on = Iso(Today.AddDays(-1)) })));
        await Stepped(api, cast.Accountant, late, "receive", new { on = Iso(Today) });
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/custody-accounts/{account.Id()}/adjustments", cast.Executive, Adjustment(5m, Today)), HttpStatusCode.Created);
        var final = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{account.Id()}", cast.Accountant));
        Assert.Equal((4, 60_905m), (final.GetProperty("movements").GetArrayLength(), final.GetProperty("account").Money("posted")));

        var recon = await Report(api, cast.Accountant, $"FIN-CUSTODY-RECON?from={Iso(Today.AddDays(-7))}&to={Iso(Today)}");
        Assert.Equal(-100m, Rows(recon).Single(cells => cells.GetProperty("detail").GetString() == "Cash count" && cells.GetProperty("number").GetString() == account.GetProperty("number").GetString()).Money("difference"));
    }

    [DatabaseFact]
    public async Task An_executive_puts_money_into_bank_or_cash_and_it_is_money_in_never_a_payment()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var before = await Treasury(api, cast.Executive, "Cash");
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", cast.Executive, Opening(10_000m, before)), HttpStatusCode.OK);

        // 50,000 owner capital into Cash; the same form twice is one deposit; the accountant can't deposit.
        var key = Guid.NewGuid();
        object Deposit(decimal amount, Guid id, string? date = null) => new { amount, depositDate = date, source = "Owner capital", reference = "RCPT-77", idempotencyKey = id };
        var created = await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", cast.Executive, Deposit(50_000m, key));
        await EnsureStatus(created, HttpStatusCode.Created);
        var deposit = await Json(created);
        Assert.StartsWith("TD-", deposit.GetProperty("number").GetString());
        Assert.Equal(("Cash", 50_000m, "Owner capital"), (deposit.GetProperty("account").GetString(), deposit.Money("amount"), deposit.GetProperty("source").GetString()));
        var again = await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", cast.Executive, Deposit(50_000m, key));
        Assert.Equal((HttpStatusCode.OK, deposit.Id()), (again.StatusCode, (await Json(again)).Id()));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", cast.Accountant, Deposit(1m, Guid.NewGuid()))).StatusCode);

        // A date before the account's opening date would not count: refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", cast.Executive, Deposit(5m, Guid.NewGuid(), "2025-12-31"))).StatusCode);

        // The balance and money in show it; Bank is untouched; the list has it.
        var cash = await Treasury(api, cast.Executive, "Cash");
        Assert.Equal((60_000m, 50_000m, 0m), (cash.Money("balance"), cash.Money("moneyIn"), cash.Money("moneyOut")));
        Assert.Equal(0m, (await Treasury(api, cast.Executive, "Bank")).Money("balance"));
        var list = await Json(await api.SendAsync(HttpMethod.Get, "/api/treasury/deposits?account=Cash", cast.Executive));
        Assert.Equal(deposit.Id(), Assert.Single(list.GetProperty("items").EnumerateArray()).Id());

        // The reports: money in, never a payment.
        var movement = Rows(await Report(api, cast.Executive, $"FIN-CASH?from={Iso(Today.AddDays(-1))}&to={Iso(Today)}")).Single();
        Assert.Equal((50_000m, 0m), (movement.Money("moneyIn"), movement.Money("moneyOut")));
        var line = Rows(await Report(api, cast.Executive, $"FIN-LEDGER?from={Iso(Today.AddDays(-1))}&to={Iso(Today)}")).Single();
        Assert.Equal(("Deposit", $"{deposit.GetProperty("number").GetString()} Owner capital"), (line.GetProperty("kind").GetString(), line.GetProperty("counterparty").GetString()));
    }

    private static object Opening(decimal amount, JsonElement treasury) =>
        new { openingBalance = amount, openingDate = "2026-01-01", notes = "Opening per the auditors", rowVersion = treasury.GetProperty("rowVersion").GetString() };

    private static object AccountBody(int holderUserId) => new { kind = "Accountant", holderUserId, nameAr = "عهدة المحاسب", nameEn = "Accountant's custody" };

    private static object TreasuryFunding(int accountId, decimal amount, Guid key) => new
    {
        amount,
        purpose = "CustodyAdvance",
        source = new { kind = "Treasury", treasuryAccount = "Cash" },
        destination = new { kind = "Custody", accountId },
        notes = "Weekly cash",
        idempotencyKey = key.ToString(),
    };

    private static object Adjustment(decimal amount, DateOnly entryDate, int? cashCountId = null, Guid? key = null) => new
    {
        amount, entryDate = Iso(entryDate), reason = "Shortage at count", evidenceReference = "COUNT-SHEET-7", cashCountId, idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
    };

    internal static async Task OpenTreasuryAsync(ProjectsApi api, Session executive, decimal amount)
    {
        var cash = await Treasury(api, executive, "Cash");
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, "/api/treasury/Cash/opening-balance", executive, Opening(amount, cash)), HttpStatusCode.OK);
    }

    internal static async Task<JsonElement> OpenAccountAsync(ProjectsApi api, Session reviewer, int holderUserId)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-accounts", reviewer, AccountBody(holderUserId));
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    /// <summary>A funding out of the treasury into <paramref name="accountId"/>, received by the Accountant on <paramref name="on"/>.</summary>
    internal static async Task<JsonElement> FundedAsync(ProjectsApi api, CoreApi.Cast cast, int accountId, decimal amount, DateOnly? on = null)
    {
        var transfer = await Json(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Accountant, TreasuryFunding(accountId, amount, Guid.NewGuid())));
        transfer = await Stepped(api, cast.Executive, transfer, "approve");
        transfer = await Stepped(api, cast.Accountant, transfer, "disburse", new { on = on is { } day ? Iso(day) : null });
        return await Stepped(api, cast.Accountant, transfer, "receive", new { on = on is { } received ? Iso(received) : null });
    }

    internal static async Task<JsonElement> Treasury(ProjectsApi api, Session session, string account)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/treasury", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("accounts").EnumerateArray().Single(row => row.GetProperty("account").GetString() == account);
    }

    internal static async Task<JsonElement> Account(ProjectsApi api, Session session, int accountId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{accountId}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("account");
    }

    internal static Task<HttpResponseMessage> Step(ProjectsApi api, Session session, JsonElement transfer, string step, object? extra = null)
    {
        var body = JsonSerializer.SerializeToElement(extra ?? new { }).EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value);
        body["rowVersion"] = transfer.GetProperty("rowVersion").GetString();
        return api.SendAsync(HttpMethod.Post, $"/api/custody-transfers/{transfer.Id()}/{step}", session, body);
    }

    internal static async Task<JsonElement> Stepped(ProjectsApi api, Session session, JsonElement transfer, string step, object? extra = null)
    {
        var response = await Step(api, session, transfer, step, extra);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    internal static async Task<JsonElement> Report(ProjectsApi api, Session session, string codeAndQuery)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/reports/{codeAndQuery}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    internal static List<JsonElement> Rows(JsonElement report) => report.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("cells")).ToList();

    internal static decimal Total(JsonElement report, string column) => report.GetProperty("totals").GetProperty(column).GetDecimal();

    internal static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
