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
/// The Executive's own custody (S12): a real custody account (on the person ledger since S13), opened at a zero balance by the
/// Executive, that receives (from the treasury, from an engineer) and sends (to an engineer, to the accountant) through
/// the one custody transfer workflow. Each transfer moves each side once with one shared number; the Executive's own
/// transfers wait for nobody; others' transfers to the Executive keep their approval; the Executive custody is never
/// overdrawn; nothing of it is an expense, a payment request or a treasury entry.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ExecutiveCustodyTests(SqlServerFixture database)
{
    private static object Transfer(object source, object destination, decimal amount, Guid? key = null) => new
    {
        amount, purpose = "CustodyAdvance", source, destination, notes = "E2E custody", reference = "REF-1", idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
    };

    private static object Custody(int accountId) => new { kind = "Custody", accountId };

    private static async Task<JsonElement> RequestedAsync(ProjectsApi api, Session session, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", session, body);
        await EnsureStatus(response, expected);
        return await Json(response);
    }

    private static async Task<JsonElement> MineAsync(ProjectsApi api, Session executive, HttpStatusCode expected)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-accounts/executive", executive, new { });
        await EnsureStatus(response, expected);
        return await Json(response);
    }

    private static async Task<JsonElement> StatementAsync(ProjectsApi api, Session session, int accountId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/custody-accounts/{accountId}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    /// <summary>Rows that would mean a spend, income or a treasury move: ledger entries, payment requests, project expenses.</summary>
    private static Task<(int Ledger, int Requests, int Expenses)> SpendingRowsAsync(ProjectsApi api) =>
        api.Access.QueryAsync(async db => (
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM finance.LedgerEntry").SingleAsync(),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM finance.PaymentRequest").SingleAsync(),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM projects.ProjectExpense").SingleAsync()));

    private static Task<int> EntriesOfAsync(ProjectsApi api, int transferId) =>
        api.Access.QueryAsync(db => db.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS [Value] FROM projects.CustodyEntry WHERE SourceType = 'CustodyTransfer' AND SourceId = {transferId}").SingleAsync());

    private static Task<int> MovementsOfAsync(ProjectsApi api, int transferId) =>
        api.Access.QueryAsync(db => db.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS [Value] FROM finance.CustodyMovement WHERE TransferId = {transferId}").SingleAsync());

    [DatabaseFact]
    public async Task The_executive_holds_a_real_custody_that_receives_and_sends_once_without_spending()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var project = await api.CreateProjectAsync(executive, "EXC-001", managerId, siteEngineers: [engineerId]);
        await OpenTreasuryAsync(api, executive, 1_000_000m);

        var accountantAccount = (await OpenAccountAsync(api, executive, accountant.UserId)).Id();
        await Stepped(api, accountant, await RequestedAsync(api, executive, Transfer(new { kind = "Treasury", treasuryAccount = "Cash" }, Custody(accountantAccount), 100_000m)), "receive");
        var toEngineer = await RequestedAsync(api, executive, Transfer(
            new { kind = "Treasury", treasuryAccount = "Cash" }, new { kind = "Custody", accountKind = "EngineerProject", holderUserId = engineerId, referenceId = project.Id() }, 20_000m));
        var engineerAccount = (await Stepped(api, engineer, toEngineer, "receive")).GetProperty("destinationAccountId").GetInt32();

        // 1. Only an active Executive has one, opened at a real zero balance; asking again returns the same account.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/custody-accounts/executive", accountant, new { })).StatusCode);
        var opened = await MineAsync(api, executive, HttpStatusCode.Created);
        var mine = opened.GetProperty("account");
        var account = mine.Id();
        Assert.Equal("Executive", mine.GetProperty("kind").GetString());
        Assert.Equal(executive.UserId, mine.GetProperty("holderUserId").GetInt32());
        Assert.Equal(0m, mine.Money("posted"));
        Assert.Equal(0m, mine.Money("available"));
        Assert.Equal(0m, opened.Money("received"));
        Assert.Equal(0m, opened.Money("sent"));
        Assert.Equal(account, (await MineAsync(api, executive, HttpStatusCode.OK)).GetProperty("account").Id());

        // Nobody else holds an Executive custody, and it is never opened on the way.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-accounts", executive, new { kind = "Executive", holderUserId = accountant.UserId })).StatusCode);

        // 10. Never overdrawn, whatever the company's balance policy (Warn here).
        Assert.Equal("custody_insufficient", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, Transfer(Custody(account), Custody(engineerAccount), 1m))));

        // 2. Cash from the treasury into the Executive's own custody: approved, paid out and received at once.
        var fromTreasury = await RequestedAsync(api, executive, Transfer(new { kind = "Treasury", treasuryAccount = "Cash" }, Custody(account), 30_000m));
        Assert.Equal("Received", fromTreasury.GetProperty("status").GetString());
        Assert.Equal(30_000m, (await Account(api, executive, account)).Money("posted"));
        var spending = await SpendingRowsAsync(api);

        // 3–5. An engineer sends cash to the Executive: they find the Executive's custody in the searchable list, the
        // Executive approves it (not their own), the engineer pays it out and the Executive confirms receipt.
        var providers = await api.SendAsync(HttpMethod.Get, $"/api/custody-funding/providers?search={mine.GetProperty("number").GetString()}", engineer);
        await EnsureStatus(providers, HttpStatusCode.OK);
        Assert.Contains((await Json(providers)).GetProperty("providers").EnumerateArray(), row => row.GetProperty("accountId").GetInt32() == account);

        var fromEngineer = await RequestedAsync(api, engineer, Transfer(Custody(engineerAccount), Custody(account), 5_000m));
        Assert.Equal("Requested", fromEngineer.GetProperty("status").GetString());
        fromEngineer = await Stepped(api, executive, fromEngineer, "approve");
        fromEngineer = await Stepped(api, engineer, fromEngineer, "disburse");
        Assert.Equal(30_000m, (await Account(api, executive, account)).Money("posted"));
        Assert.Equal(5_000m, (await Account(api, executive, account)).Money("inTransit"));
        fromEngineer = await Stepped(api, executive, fromEngineer, "receive");
        Assert.Equal("Received", fromEngineer.GetProperty("status").GetString());
        Assert.Equal(35_000m, (await Account(api, executive, account)).Money("posted"));
        Assert.Equal(15_000m, (await Account(api, executive, engineerAccount)).Money("posted"));

        // 6–7, 13. The Executive sends to the engineer: no approval to wait for, paid out at once; the engineer confirms.
        var sendKey = Guid.NewGuid();
        var toEngineer2 = await RequestedAsync(api, executive, Transfer(Custody(account), Custody(engineerAccount), 8_000m, sendKey));
        Assert.Equal("Disbursed", toEngineer2.GetProperty("status").GetString());
        Assert.Equal(27_000m, (await Account(api, executive, account)).Money("posted"));
        toEngineer2 = await Stepped(api, engineer, toEngineer2, "receive");
        Assert.Equal(23_000m, (await Account(api, executive, engineerAccount)).Money("posted"));

        // 11. The same submission again is the same transfer: nothing moves twice.
        var again = await RequestedAsync(api, executive, Transfer(Custody(account), Custody(engineerAccount), 8_000m, sendKey), HttpStatusCode.OK);
        Assert.Equal(toEngineer2.Id(), again.Id());
        Assert.Equal(27_000m, (await Account(api, executive, account)).Money("posted"));

        // 8. To another authorised recipient: the accountant's custody.
        var toAccountant = await RequestedAsync(api, executive, Transfer(Custody(account), Custody(accountantAccount), 2_000m));
        Assert.Equal("Disbursed", toAccountant.GetProperty("status").GetString());
        await Stepped(api, accountant, toAccountant, "receive");
        Assert.Equal(102_000m, (await Account(api, executive, accountantAccount)).Money("posted"));

        // 10. More than it holds is refused and nothing moves.
        Assert.Equal("custody_insufficient", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, Transfer(Custody(account), Custody(engineerAccount), 25_000.01m))));
        Assert.Equal(25_000m, (await Account(api, executive, account)).Money("posted"));

        // The statement: in 30,000 + 5,000, out 8,000 + 2,000; every transfer one movement on each side.
        var statement = await StatementAsync(api, executive, account);
        Assert.Equal(35_000m, statement.Money("received"));
        Assert.Equal(10_000m, statement.Money("sent"));
        Assert.Equal(4, statement.GetProperty("movements").GetArrayLength());
        // S13: the Executive's and the engineer's custodies are on the person ledger (projects.CustodyEntry), the
        // accountant's on Finance's; the treasury's side is its ledger entry.
        Assert.Equal(0, await MovementsOfAsync(api, fromTreasury.Id()));
        Assert.Equal(1, await EntriesOfAsync(api, fromTreasury.Id()));
        Assert.Equal(1, await MovementsOfAsync(api, toAccountant.Id()));
        Assert.Equal(1, await EntriesOfAsync(api, toAccountant.Id()));
        Assert.Equal(0, await MovementsOfAsync(api, toEngineer2.Id()));
        Assert.Equal(2, await EntriesOfAsync(api, toEngineer2.Id()));

        // 12. Moving cash between custodies is no expense, no payment request, no treasury entry.
        Assert.Equal(spending, await SpendingRowsAsync(api));
    }

    [DatabaseFact]
    public async Task Cash_goes_only_to_an_authorised_recipient()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, _) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var project = await api.CreateProjectAsync(executive, "EXC-002", managerId, siteEngineers: [engineerId]);
        await OpenTreasuryAsync(api, executive, 100_000m);
        var engineerAccount = (await Stepped(api, engineer, await RequestedAsync(api, executive, Transfer(
            new { kind = "Treasury", treasuryAccount = "Cash" }, new { kind = "Custody", accountKind = "EngineerProject", holderUserId = engineerId, referenceId = project.Id() }, 5_000m)), "receive"))
            .GetProperty("destinationAccountId").GetInt32();

        // 9. A payroll batch's custody is funded by a reviewer, never by an engineer naming it.
        var batchAccount = await api.Access.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO finance.CustodyAccount (Kind, HolderUserId, ReferenceId, NameAr, NameEn, Status, OpenedAt, OpenedBy) VALUES ('PayrollBatch', {executive.UserId}, 999, N'دفعة', 'Batch', 'Active', SYSUTCDATETIME(), {executive.UserId})");
            return await db.Database.SqlQueryRaw<int>("SELECT MAX(Id) AS [Value] FROM finance.CustodyAccount").SingleAsync();
        });
        var refused = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", engineer, Transfer(Custody(engineerAccount), Custody(batchAccount), 100m));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        // An engineer can't open an Executive custody on the way, nor draw on the Executive's.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", engineer, Transfer(
            Custody(engineerAccount), new { kind = "Custody", accountKind = "Executive", holderUserId = executive.UserId }, 100m))).StatusCode);
        var executiveAccount = (await MineAsync(api, executive, HttpStatusCode.Created)).GetProperty("account").Id();
        // (someone else's custody they can't see reads as not found)
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", engineer, Transfer(Custody(executiveAccount), Custody(engineerAccount), 100m))).StatusCode);
    }
}
