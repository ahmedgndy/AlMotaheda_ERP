using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Finance.Tests.Database.TreasuryCustodyTests;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// Funding requests between custody holders (S9). A holder asks another holder (an engineer, the accountant, a manager)
/// for cash; only the provider decides; approving pays it at once: the provider's custody is debited and the requester's
/// credited by the same amount, in one transaction, never twice. Asking moves and reserves nothing. It is an internal
/// move of company cash: no expense, no payment request, no treasury entry, no project cost.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CustodyFundingTests(SqlServerFixture database)
{
    /// <summary>
    /// An Executive, a manager and an accountant each holding an accountant-kind custody, and two site engineers of one
    /// project each holding that project's custody. Every custody is funded out of the treasury and received.
    /// </summary>
    private sealed record Crew(
        Session Executive, Session Manager, Session Accountant, Session Engineer1, Session Engineer2, int ProjectId,
        int ManagerAccount, int AccountantAccount, int Engineer1Account, int Engineer2Account);

    private static async Task<Crew> CrewAsync(ProjectsApi api, string code)
    {
        var executive = await api.SignInExecutiveAsync();
        var (managerId, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var (engineer1Id, engineer1) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (engineer2Id, engineer2) = await api.CreateSignedInUserAsync(executive, "engineer");
        var project = await api.CreateProjectAsync(executive, code, managerId, siteEngineers: [engineer1Id, engineer2Id]);
        await OpenTreasuryAsync(api, executive, 1_000_000m);

        // The manager's custody needs a custody permission to act on it, like any holder's.
        manager = await api.GrantAsync(executive, manager, "custody", "View", "Create");

        var accountantAccount = (await OpenAccountAsync(api, executive, accountant.UserId)).Id();
        await ReceiveAsync(api, accountant, await GiveAsync(api, executive, new { kind = "Custody", accountId = accountantAccount }, 100_000m));
        var managerAccount = (await OpenAccountAsync(api, executive, manager.UserId)).Id();
        await ReceiveAsync(api, manager, await GiveAsync(api, executive, new { kind = "Custody", accountId = managerAccount }, 50_000m));
        var engineer1Account = await ReceiveAsync(api, engineer1, await GiveAsync(api, executive,
            new { kind = "Custody", accountKind = "EngineerProject", holderUserId = engineer1Id, referenceId = project.Id() }, 20_000m));
        var engineer2Account = await ReceiveAsync(api, engineer2, await GiveAsync(api, executive,
            new { kind = "Custody", accountKind = "EngineerProject", holderUserId = engineer2Id, referenceId = project.Id() }, 20_000m));
        return new Crew(executive, manager, accountant, engineer1, engineer2, project.Id(), managerAccount, accountantAccount, engineer1Account, engineer2Account);
    }

    private static async Task<JsonElement> GiveAsync(ProjectsApi api, Session executive, object destination, decimal amount)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, new
        {
            amount, purpose = "CustodyAdvance", source = new { kind = "Treasury", treasuryAccount = "Cash" }, destination, idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static async Task<int> ReceiveAsync(ProjectsApi api, Session holder, JsonElement transfer) =>
        (await Stepped(api, holder, transfer, "receive")).GetProperty("destinationAccountId").GetInt32();

    private static object Ask(int providerAccountId, int destinationAccountId, decimal amount, Guid? key = null, string? reason = "Rebar delivery on site", int? projectId = null) => new
    {
        providerAccountId, destinationAccountId, amount, reason, notes = "Needed before the pour", idempotencyKey = (key ?? Guid.NewGuid()).ToString(), projectId,
    };

    private static async Task<JsonElement> AskedAsync(ProjectsApi api, Session requester, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-funding", requester, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    private static async Task<decimal> PostedAsync(ProjectsApi api, Crew crew, int accountId) => (await Account(api, crew.Executive, accountId)).Money("posted");

    private static async Task<decimal> AvailableAsync(ProjectsApi api, Crew crew, int accountId) => (await Account(api, crew.Executive, accountId)).Money("available");

    private static async Task<decimal> AllCustodyAsync(ProjectsApi api, Crew crew)
    {
        decimal total = 0;
        foreach (var id in new[] { crew.ManagerAccount, crew.AccountantAccount, crew.Engineer1Account, crew.Engineer2Account })
        {
            total += await PostedAsync(api, crew, id);
        }

        return total;
    }

    /// <summary>Rows that would mean a spend or a treasury move: ledger entries, payment requests, project expenses.</summary>
    private static Task<(int Ledger, int Requests, int Expenses)> SpendingRowsAsync(ProjectsApi api) =>
        api.Access.QueryAsync(async db => (
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM finance.LedgerEntry").SingleAsync(),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM finance.PaymentRequest").SingleAsync(),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM projects.ProjectExpense").SingleAsync()));

    // S13: a funding is the person's, not a project's: it is on the holder's custody statement (with no project).
    private static async Task<List<JsonElement>> FundingLinesAsync(ProjectsApi api, Crew crew, int accountId, string direction, int transferId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{accountId}", crew.Executive);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("movements").EnumerateArray()
            .Where(line => line.TryGetProperty("funding", out var link) && link.ValueKind == JsonValueKind.Object && link.GetProperty("direction").GetString() == direction && link.GetProperty("transferId").GetInt32() == transferId)
            .ToList();
    }

    private static async Task<JsonElement> ListAsync(ProjectsApi api, Session session, string box)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/custody-funding?box={box}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    [DatabaseFact]
    public async Task An_engineer_funds_another_engineer_once_with_equal_sides_and_no_spending()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var crew = await CrewAsync(api, "FND-001");
        var totalBefore = await AllCustodyAsync(api, crew);
        var spendingBefore = await SpendingRowsAsync(api);

        // Engineer 1 sees who can be asked: Engineer 2 is there, with no balance (an engineer doesn't see others' cash).
        var providers = await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-funding/providers", crew.Engineer1));
        Assert.Contains(providers.GetProperty("providers").EnumerateArray(), row => row.GetProperty("accountId").GetInt32() == crew.Engineer2Account
                                                                                    && row.GetProperty("available").ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain(providers.GetProperty("providers").EnumerateArray(), row => row.GetProperty("accountId").GetInt32() == crew.Engineer1Account);
        Assert.Equal(crew.Engineer1Account, providers.GetProperty("myAccounts").EnumerateArray().Single().GetProperty("accountId").GetInt32());

        // 1. The request: nothing moves and nothing is reserved on the provider; the same form twice is one request.
        var key = Guid.NewGuid();
        var request = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 5_000m, key, projectId: crew.ProjectId));
        Assert.Equal(("Requested", true), (request.GetProperty("status").GetString(), request.GetProperty("isFundingRequest").GetBoolean()));
        Assert.Equal(crew.Engineer2.UserId, request.GetProperty("provider").GetProperty("id").GetInt32());
        Assert.Equal(crew.Engineer1.UserId, request.GetProperty("recipient").GetProperty("id").GetInt32());
        Assert.Equal(crew.ProjectId, request.GetProperty("projectId").GetInt32());
        var again = await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 5_000m, key, projectId: crew.ProjectId));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(request.Id(), (await Json(again)).Id());
        Assert.Equal(20_000m, await AvailableAsync(api, crew, crew.Engineer2Account));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // The provider has it waiting in their box and their work inbox.
        var toMe = await ListAsync(api, crew.Engineer2, "toMe");
        Assert.Equal(request.Id(), toMe.GetProperty("items").EnumerateArray().Single().Id());
        Assert.Equal((1, 5_000m), (toMe.GetProperty("summary").GetProperty("toDecideCount").GetInt32(), toMe.GetProperty("summary").Money("toDecideAmount")));
        Assert.Equal(1, (await ListAsync(api, crew.Engineer1, "mine")).GetProperty("summary").GetProperty("waitingCount").GetInt32());

        // 16. Nobody else decides it: not the requester, not an unrelated holder, not the Executive through the old steps.
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, crew.Engineer1, request, "fund")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, crew.Accountant, request, "fund")).StatusCode); // a custody reviewer sees it, but may not pay out of someone else's custody
        Assert.Equal(HttpStatusCode.NotFound, (await Step(api, crew.Manager, request, "fund")).StatusCode); // an unrelated holder doesn't even see it
        Assert.Equal("funding_decided_by_provider", await CodeOf(await Step(api, crew.Executive, request, "approve")));
        Assert.Equal("funding_decided_by_provider", await CodeOf(await Step(api, crew.Executive, request, "reject", new { note = "no" })));
        Assert.Equal("funding_decided_by_provider", await CodeOf(await Step(api, crew.Engineer2, request, "disburse")));

        // 5–8. The provider approves and pays: one transfer, both sides posted, equal amounts.
        var funded = await Stepped(api, crew.Engineer2, request, "fund", new { note = "Sent" });
        Assert.Equal("Received", funded.GetProperty("status").GetString());
        Assert.Equal(crew.Engineer2.UserId, funded.GetProperty("decidedBy").GetProperty("id").GetInt32());
        Assert.Equal(crew.Engineer2.UserId, funded.GetProperty("disbursedBy").GetProperty("id").GetInt32());
        Assert.Equal(15_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        Assert.Equal(25_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // 13–14. Twice is refused, whether with the old row version or a fresh one; nothing moves again.
        Assert.Equal(HttpStatusCode.Conflict, (await Step(api, crew.Engineer2, request, "fund")).StatusCode);
        Assert.Equal("invalid_status", await CodeOf(await Step(api, crew.Engineer2, funded, "fund")));
        Assert.Equal("invalid_status", await CodeOf(await Step(api, crew.Engineer2, funded, "decline", new { note = "late" })));
        Assert.Equal(15_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        Assert.Equal(25_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // 9–11. Company custody in total is unchanged, and nothing was spent: no expense, no payment request, no treasury entry.
        Assert.Equal(totalBefore, await AllCustodyAsync(api, crew));
        Assert.Equal(spendingBefore, await SpendingRowsAsync(api));

        // 18. Both statements show the funding, in the owner's words, pointing at the same transfer.
        var incoming = await FundingLinesAsync(api, crew, crew.Engineer1Account, "In", request.Id());
        var outgoing = await FundingLinesAsync(api, crew, crew.Engineer2Account, "Out", request.Id());
        Assert.Equal(5_000m, Assert.Single(incoming).Money("amount"));
        Assert.Equal(-5_000m, Assert.Single(outgoing).Money("amount"));
        Assert.Equal(1, (await ListAsync(api, crew.Engineer1, "mine")).GetProperty("summary").GetProperty("receivedCount").GetInt32());
        Assert.Equal(5_000m, (await ListAsync(api, crew.Engineer2, "toMe")).GetProperty("summary").Money("providedTotal"));
    }

    [DatabaseFact]
    public async Task The_accountant_and_a_manager_can_be_asked_and_their_statement_links_the_transfer()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var crew = await CrewAsync(api, "FND-002");
        var spendingBefore = await SpendingRowsAsync(api);

        // 2. From the accountant.
        var fromAccountant = await AskedAsync(api, crew.Engineer1, Ask(crew.AccountantAccount, crew.Engineer1Account, 10_000m));
        var paid = await Stepped(api, crew.Accountant, fromAccountant, "fund");
        Assert.Equal("Received", paid.GetProperty("status").GetString());
        Assert.Equal(90_000m, await PostedAsync(api, crew, crew.AccountantAccount));
        Assert.Equal(30_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // The accountant's statement names the engineer and the transfer, from Finance's own ledger.
        var statement = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{crew.AccountantAccount}", crew.Accountant));
        var line = statement.GetProperty("movements").EnumerateArray().Single(movement => movement.GetProperty("transferId").ValueKind == JsonValueKind.Number
                                                                                           && movement.GetProperty("transferId").GetInt32() == paid.Id());
        var funding = line.GetProperty("funding");
        Assert.Equal(("Out", crew.Engineer1.UserId, paid.GetProperty("number").GetString(), crew.Engineer1Account),
            (funding.GetProperty("direction").GetString(), funding.GetProperty("counterparty").GetProperty("id").GetInt32(), funding.GetProperty("transferNumber").GetString(),
             funding.GetProperty("counterpartyAccountId").GetInt32()));
        Assert.Equal(-10_000m, line.Money("amount"));
        Assert.StartsWith("تمويل صادر إلى", line.GetProperty("reason").GetString());

        // 2. From a manager, into the other engineer's custody.
        var fromManager = await AskedAsync(api, crew.Engineer2, Ask(crew.ManagerAccount, crew.Engineer2Account, 3_000m));
        await Stepped(api, crew.Manager, fromManager, "fund");
        Assert.Equal(47_000m, await PostedAsync(api, crew, crew.ManagerAccount));
        Assert.Equal(23_000m, await PostedAsync(api, crew, crew.Engineer2Account));

        // And the other way: the accountant asks an engineer, whose project custody pays it.
        var fromEngineer = await AskedAsync(api, crew.Accountant, Ask(crew.Engineer1Account, crew.AccountantAccount, 1_000m));
        await Stepped(api, crew.Engineer1, fromEngineer, "fund");
        Assert.Equal(29_000m, await PostedAsync(api, crew, crew.Engineer1Account));
        var back = (await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{crew.AccountantAccount}", crew.Accountant)))
            .GetProperty("movements").EnumerateArray().Single(movement => movement.GetProperty("transferId").ValueKind == JsonValueKind.Number
                                                                          && movement.GetProperty("transferId").GetInt32() == fromEngineer.Id());
        Assert.Equal("In", back.GetProperty("funding").GetProperty("direction").GetString());
        Assert.Equal(spendingBefore, await SpendingRowsAsync(api));
    }

    [DatabaseFact]
    public async Task A_declined_request_moves_nothing_and_tells_why()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var crew = await CrewAsync(api, "FND-003");
        var request = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 4_000m));

        // 3. A decline needs a reason, and only the provider declines.
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(api, crew.Engineer2, request, "decline", new { note = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, crew.Engineer1, request, "decline", new { note = "mine" })).StatusCode);
        var declined = await Stepped(api, crew.Engineer2, request, "decline", new { note = "I need it for the formwork" });
        Assert.Equal(("Rejected", "I need it for the formwork"), (declined.GetProperty("status").GetString(), declined.GetProperty("decisionNote").GetString()));

        // 4. No balance changed, and a declined request can't be paid afterwards.
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer1Account));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        Assert.Equal("invalid_status", await CodeOf(await Step(api, crew.Engineer2, declined, "fund")));
        var mine = await ListAsync(api, crew.Engineer1, "mine");
        Assert.Equal("Rejected", mine.GetProperty("items").EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal(0, mine.GetProperty("summary").GetProperty("waitingCount").GetInt32());

        // The requester may still cancel a waiting one instead.
        var other = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 1_000m));
        Assert.Equal("Cancelled", (await Stepped(api, crew.Engineer1, other, "cancel", new { reason = "Found cash" })).GetProperty("status").GetString());
    }

    [DatabaseFact]
    public async Task Funding_never_goes_beyond_the_providers_cash_even_when_two_are_paid_at_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var crew = await CrewAsync(api, "FND-004");

        // 12. More than the provider holds: the request may be asked, but paying it is refused and nothing moves.
        var tooMuch = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 25_000m));
        Assert.Equal("custody_insufficient", await CodeOf(await Step(api, crew.Engineer2, tooMuch, "fund")));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // 15. Two requests of 15,000 against 20,000, paid at the same moment: one passes, the other is refused.
        var first = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 15_000m));
        var second = await AskedAsync(api, crew.Accountant, Ask(crew.Engineer2Account, crew.AccountantAccount, 15_000m));
        var results = await Task.WhenAll(Step(api, crew.Engineer2, first, "fund"), Step(api, crew.Engineer2, second, "fund"));
        var statuses = results.Select(response => response.StatusCode).ToList();
        Assert.Single(statuses, HttpStatusCode.OK);

        // A loser that only found the custody busy tries again, and is then refused for want of cash.
        foreach (var (response, transfer) in results.Zip([first, second]))
        {
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                Assert.Equal("custody_insufficient", await CodeOf(await Step(api, crew.Engineer2, transfer, "fund")));
            }
            else if (response.StatusCode != HttpStatusCode.OK)
            {
                Assert.Equal("custody_insufficient", await CodeOf(response));
            }
        }

        Assert.Equal(5_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        // Exactly 15,000 arrived on one side: 20,000 + 100,000 before.
        Assert.Equal(135_000m, await PostedAsync(api, crew, crew.Engineer1Account) + await PostedAsync(api, crew, crew.AccountantAccount));
    }

    [DatabaseFact]
    public async Task Self_requests_and_ineligible_or_disabled_accounts_are_refused()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var crew = await CrewAsync(api, "FND-005");

        // Not from yourself, not into a custody you don't hold, not with a missing reason or amount.
        Assert.Equal("funding_self", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(crew.Engineer1Account, crew.Engineer1Account, 100m))));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(crew.AccountantAccount, crew.Engineer2Account, 100m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(crew.AccountantAccount, crew.Engineer1Account, 100m, reason: null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(crew.AccountantAccount, crew.Engineer1Account, -5m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer1, Ask(999_999, crew.Engineer1Account, 100m))).StatusCode);

        // 17. A request waiting when its requester is disabled can't be paid into their custody: both balances stay.
        var waiting = await AskedAsync(api, crew.Engineer1, Ask(crew.Engineer2Account, crew.Engineer1Account, 2_000m));
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/users/{crew.Engineer1.UserId}/disable", crew.Executive, new { }), HttpStatusCode.OK);
        Assert.Equal("funding_account_ineligible", await CodeOf(await Step(api, crew.Engineer2, waiting, "fund")));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer2Account));
        Assert.Equal(20_000m, await PostedAsync(api, crew, crew.Engineer1Account));

        // A disabled holder is not offered as a provider and can't be asked.
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/users/{crew.Manager.UserId}/disable", crew.Executive, new { }), HttpStatusCode.OK);
        var providers = await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-funding/providers", crew.Engineer2));
        Assert.DoesNotContain(providers.GetProperty("providers").EnumerateArray(), row => row.GetProperty("accountId").GetInt32() == crew.ManagerAccount);
        Assert.Equal("funding_account_ineligible", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-funding", crew.Engineer2, Ask(crew.ManagerAccount, crew.Engineer2Account, 100m))));

        // 19. The earlier transfers keep their history: every treasury funding is still Received.
        var history = await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-transfers?pageSize=100", crew.Executive));
        var plain = history.GetProperty("items").EnumerateArray().Where(transfer => !transfer.GetProperty("isFundingRequest").GetBoolean()).ToList();
        Assert.Equal(4, plain.Count);
        Assert.All(plain, transfer => Assert.Equal("Received", transfer.GetProperty("status").GetString()));
    }
}
