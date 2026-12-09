using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Finance.Data.Migrations;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Finance.Tests.Database.TreasuryCustodyTests;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// S14: company-wide employee custody. Every person has one permanent employee code and one custody of their own,
/// whatever their role or project. Only an Executive puts outside money into the treasury; anyone sends from their own
/// custody to anyone else's, found by code, posted on both sides at once (owner, 2026-12-09), never overdrawn, never
/// twice, never to a disabled person, never a project expense; the Executive sees every step in one report.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CompanyCustodyTests(SqlServerFixture database)
{
    private static Task<int> ScalarAsync(ProjectsApi api, string sql) =>
        api.Access.QueryAsync(db => db.Database.SqlQueryRaw<int>(sql).SingleAsync());

    private static async Task<JsonElement> GetAsync(ProjectsApi api, Session session, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await api.SendAsync(HttpMethod.Get, path, session);
        await EnsureStatus(response, expected);
        return await Json(response);
    }

    private static async Task<JsonElement> MyCustodyAsync(ProjectsApi api, Session session) => await GetAsync(api, session, "/api/employee-custody/me");

    private static async Task<string> CodeOfUserAsync(ProjectsApi api, Session session) => (await MyCustodyAsync(api, session)).GetProperty("employeeCode").GetString()!;

    private static decimal Available(JsonElement me) => me.GetProperty("custody").GetProperty("account").Money("available");

    private static object Send(string code, decimal amount, Guid? key = null) => new
    {
        recipientCode = code, amount, reference = "S14", notes = "Company custody", idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
    };

    private static Task<HttpResponseMessage> SendAsync(ProjectsApi api, Session sender, string code, decimal amount, Guid? key = null) =>
        api.SendAsync(HttpMethod.Post, "/api/employee-custody/transfers", sender, Send(code, amount, key));

    private static async Task<JsonElement> SentAsync(ProjectsApi api, Session sender, string code, decimal amount)
    {
        var response = await SendAsync(api, sender, code, amount);
        await EnsureStatus(response, HttpStatusCode.Created);
        var transfer = await Json(response);
        Assert.Equal("Received", transfer.GetProperty("status").GetString());
        return transfer;
    }

    private static object Deposit(decimal amount, string source) => new
    {
        amount, source, reference = "BNK-77", notes = "Capital", evidenceReference = "Bank slip 77", idempotencyKey = Guid.NewGuid().ToString(),
    };

    [DatabaseFact]
    public async Task Every_person_has_one_custody_and_a_permanent_code_and_is_found_by_code_whatever_their_project()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (managerId, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (hrId, hr) = await api.CreateSignedInUserAsync(executive, "hr");
        var (staffId, _) = await api.CreateSignedInUserAsync(executive, "staff");
        await api.CreateProjectAsync(executive, "CMP-A", managerId, siteEngineers: [engineerId]);

        // 1. The migration's step, twice: every active person holds exactly one custody of their own, the second run adds none.
        await api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(CompanyEmployeeCustody.OpenMissingPersonCustody));
        await api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(CompanyEmployeeCustody.OpenMissingPersonCustody));
        Assert.Equal(0, await ScalarAsync(api, """
            SELECT COUNT(*) AS [Value] FROM access.[User] u WHERE u.Status = 'Active'
              AND (SELECT COUNT(*) FROM finance.CustodyAccount a WHERE a.HolderUserId = u.Id AND a.Status = 'Active' AND a.Kind IN ('Executive', 'Accountant', 'Employee')) <> 1
            """));
        Assert.Equal(1, await ScalarAsync(api, $"SELECT COUNT(*) AS [Value] FROM finance.CustodyAccount WHERE HolderUserId = {staffId} AND Kind = 'Employee' AND ReferenceId IS NULL"));

        // 2. Codes are unique, permanent and follow the id; a second custody of one's own is refused by the database.
        Assert.Equal(0, await ScalarAsync(api, "SELECT COUNT(*) AS [Value] FROM (SELECT EmployeeCode FROM access.[User] GROUP BY EmployeeCode HAVING COUNT(*) > 1) d"));
        Assert.Equal(1, await ScalarAsync(api, $"SELECT COUNT(*) AS [Value] FROM access.[User] WHERE Id = {hrId} AND EmployeeCode = CONCAT('EMP-', REPLICATE('0', 3 - LEN(Id)), Id)"));
        await Assert.ThrowsAnyAsync<Exception>(() => api.Access.QueryAsync(db => db.Database.ExecuteSqlRawAsync(
            $"INSERT INTO finance.CustodyAccount (Kind, HolderUserId, NameAr, NameEn, Status, OpenedAt, OpenedBy) VALUES ('Executive', {staffId}, N'ثانية', 'Second', 'Active', SYSUTCDATETIME(), {staffId})")));
        Assert.Equal(1, await ScalarAsync(api, $"SELECT COUNT(*) AS [Value] FROM finance.CustodyAccount WHERE HolderUserId = {staffId} AND Status = 'Active'"));

        // 10. The Project Manager sees their own custody and code, like anyone; so does HR, which has no custody rights.
        var pm = await MyCustodyAsync(api, manager);
        Assert.StartsWith("EMP-", pm.GetProperty("employeeCode").GetString());
        Assert.Equal("Employee", pm.GetProperty("custody").GetProperty("account").GetProperty("kind").GetString());
        Assert.Equal(managerId, pm.GetProperty("custody").GetProperty("account").GetProperty("holderUserId").GetInt32());
        Assert.Equal(0m, Available(pm));
        var hrCode = await CodeOfUserAsync(api, hr);

        // 8, 9. Anyone finds anyone by code, written any way, whether or not they share a project (HR is on none).
        var found = await GetAsync(api, engineer, $"/api/employee-custody/people?search={hrCode}");
        var match = found.GetProperty("exactMatch");
        Assert.Equal(hrId, match.GetProperty("userId").GetInt32());
        Assert.True(match.GetProperty("canReceive").GetBoolean());
        Assert.StartsWith("CA-", match.GetProperty("accountNumber").GetString());
        var digits = hrCode["EMP-".Length..].TrimStart('0');
        Assert.Equal(hrId, (await GetAsync(api, manager, $"/api/employee-custody/people?search=emp{digits}")).GetProperty("exactMatch").GetProperty("userId").GetInt32());

        // An unknown code is a clear 404; a name search still lists people.
        var unknown = await api.SendAsync(HttpMethod.Get, "/api/employee-custody/people?search=EMP-999999", engineer);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("employee_not_found", await CodeOf(unknown));

        // The user page shows the code too.
        var user = await GetAsync(api, executive, $"/api/users/{engineerId}");
        Assert.Equal(await CodeOfUserAsync(api, engineer), user.GetProperty("employeeCode").GetString());
    }

    [DatabaseFact]
    public async Task The_executive_funds_the_treasury_and_cash_moves_down_the_chain_at_once_without_becoming_an_expense()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var (managerId, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var projectA = (await api.CreateProjectAsync(executive, "CHN-A", managerId, siteEngineers: [engineerId])).Id();
        var projectB = (await api.CreateProjectAsync(executive, "CHN-B", managerId, siteEngineers: [engineerId])).Id();
        await OpenTreasuryAsync(api, executive, 1_000m);

        // 3, 4. Outside money comes in from cash and from the bank, with its evidence and the balance before and after.
        var cash = await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", executive, Deposit(10_000_000m, "Owner capital"));
        await EnsureStatus(cash, HttpStatusCode.Created);
        var cashDeposit = await Json(cash);
        Assert.Equal(1_000m, cashDeposit.Money("balanceBefore"));
        Assert.Equal(10_001_000m, cashDeposit.Money("balanceAfter"));
        Assert.Equal("Bank slip 77", cashDeposit.GetProperty("evidenceReference").GetString());
        var bank = await api.SendAsync(HttpMethod.Post, "/api/treasury/Bank/deposits", executive, Deposit(500_000m, "Bank loan"));
        await EnsureStatus(bank, HttpStatusCode.Created);
        Assert.Equal(10_001_000m, (await Treasury(api, executive, "Cash")).Money("balance"));

        // 5. Nobody else brings money in.
        foreach (var other in new[] { accountant, manager, engineer })
        {
            var refused = await api.SendAsync(HttpMethod.Post, "/api/treasury/Cash/deposits", other, Deposit(1m, "Mine"));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        // 6. The Executive pays 1,000,000 of treasury cash out to the accountant's custody at once; the accountant
        // confirms it in hand (treasury cash keeps its receipt step), and it lands once.
        var accountantCode = await CodeOfUserAsync(api, accountant);
        var accountantAccount = (await GetAsync(api, executive, $"/api/employee-custody/people?search={accountantCode}")).GetProperty("exactMatch").GetProperty("accountId").GetInt32();
        var first = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, new
        {
            amount = 1_000_000m, purpose = "CustodyAdvance", source = new { kind = "Treasury", treasuryAccount = "Cash" },
            destination = new { kind = "Custody", accountId = accountantAccount }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(first, HttpStatusCode.Created);
        var paidOut = await Json(first);
        Assert.Equal("Disbursed", paidOut.GetProperty("status").GetString());
        Assert.Equal("Received", (await Stepped(api, accountant, paidOut, "receive")).GetProperty("status").GetString());
        Assert.Equal(9_001_000m, (await Treasury(api, executive, "Cash")).Money("balance"));
        Assert.Equal(1_000_000m, Available(await MyCustodyAsync(api, accountant)));

        // 7, 17. The accountant sends 100,000 to the Project Manager, who sends 20,000 to an engineer: each sender debited
        // once, each recipient credited once, at once.
        var toManager = await SentAsync(api, accountant, await CodeOfUserAsync(api, manager), 100_000m);
        var toEngineer = await SentAsync(api, manager, await CodeOfUserAsync(api, engineer), 20_000m);
        Assert.Equal(900_000m, Available(await MyCustodyAsync(api, accountant)));
        Assert.Equal(80_000m, Available(await MyCustodyAsync(api, manager)));
        Assert.Equal(20_000m, Available(await MyCustodyAsync(api, engineer)));
        foreach (var transfer in new[] { toManager, toEngineer })
        {
            var side = $"SELECT COUNT(*) AS [Value] FROM projects.CustodyEntry WHERE SourceType = 'CustodyTransfer' AND SourceId = {transfer.Id()}";
            var finance = $"SELECT COUNT(*) AS [Value] FROM finance.CustodyMovement WHERE TransferId = {transfer.Id()}";
            Assert.Equal(2, await ScalarAsync(api, side) + await ScalarAsync(api, finance));
        }

        // 15. Moving cash is never a project expense.
        Assert.Equal(0, await ScalarAsync(api, "SELECT COUNT(*) AS [Value] FROM projects.ProjectExpense"));

        // 13, 14, 16. The engineer spends from the one custody on two projects; each expense is its project's, deducted once.
        foreach (var (project, amount) in new[] { (projectA, 5_000m), (projectB, 3_000m) })
        {
            var spent = await api.SendAsync(HttpMethod.Post, $"/api/projects/{project}/expenses", engineer, new
            {
                kind = "Expense", expenseDate = "2026-01-10", category = "Lab", description = $"Site {project}", amount, channel = "Custody",
            });
            await EnsureStatus(spent, HttpStatusCode.Created);
        }

        Assert.Equal(12_000m, Available(await MyCustodyAsync(api, engineer)));
        Assert.Equal(5_000, await ScalarAsync(api, $"SELECT CAST(SUM(Amount) AS int) AS [Value] FROM projects.ProjectExpense WHERE ProjectId = {projectA}"));
        Assert.Equal(3_000, await ScalarAsync(api, $"SELECT CAST(SUM(Amount) AS int) AS [Value] FROM projects.ProjectExpense WHERE ProjectId = {projectB}"));
        var engineerLines = (await MyCustodyAsync(api, engineer)).GetProperty("custody").GetProperty("movements").EnumerateArray().ToList();
        Assert.Contains(engineerLines, line => line.GetProperty("project").ValueKind == JsonValueKind.Object && line.GetProperty("project").GetProperty("id").GetInt32() == projectA);
        Assert.Contains(engineerLines, line => line.GetProperty("project").ValueKind == JsonValueKind.Object && line.GetProperty("project").GetProperty("id").GetInt32() == projectB);

        // 22. The Executive traces everything: the deposit, every transfer, every custody expense; by employee code and by number.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var period = $"from={Iso(today.AddDays(-400))}&to={Iso(today.AddDays(1))}";
        var all = Rows(await Report(api, executive, $"FIN-ACTIVITY?{period}"));
        Assert.Contains(all, row => row.GetProperty("kind").GetString() == "TreasuryDeposit" && row.GetProperty("number").GetString() == cashDeposit.GetProperty("number").GetString());
        Assert.Contains(all, row => row.GetProperty("number").GetString() == toManager.GetProperty("number").GetString());
        Assert.Equal(2, all.Count(row => row.GetProperty("kind").GetString() == "CustodyExpense"));
        var managerCode = await CodeOfUserAsync(api, manager);
        var managers = Rows(await Report(api, executive, $"FIN-ACTIVITY?{period}&employee={managerCode}"));
        Assert.Equal(2, managers.Count);
        Assert.All(managers, row => Assert.Contains(managerCode, row.GetProperty("source").GetString() + row.GetProperty("destination").GetString()));
        var byNumber = Rows(await Report(api, executive, $"FIN-ACTIVITY?{period}&search={toEngineer.GetProperty("number").GetString()}"));
        var only = Assert.Single(byNumber);
        Assert.Equal(100_000m, only.Money("balanceBefore"));
        Assert.Equal(80_000m, only.Money("balanceAfter"));
        Assert.Equal(2, Rows(await Report(api, executive, $"FIN-ACTIVITY?{period}&kind=CustodyExpense&employee={await CodeOfUserAsync(api, engineer)}")).Count);
        Assert.Single(Rows(await Report(api, executive, $"FIN-ACTIVITY?{period}&kind=CustodyExpense&projectId={projectA}")));
    }

    [DatabaseFact]
    public async Task A_transfer_is_never_more_than_the_custody_never_posted_twice_and_never_sent_to_a_disabled_person()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var executive = await api.SignInExecutiveAsync();
        var (_, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (_, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (leaverId, leaver) = await api.CreateSignedInUserAsync(executive, "staff");
        await OpenTreasuryAsync(api, executive, 100_000m);
        var managerCode = await CodeOfUserAsync(api, manager);
        var engineerCode = await CodeOfUserAsync(api, engineer);
        var leaverCode = await CodeOfUserAsync(api, leaver);
        var managerAccount = (await GetAsync(api, executive, $"/api/employee-custody/people?search={managerCode}")).GetProperty("exactMatch").GetProperty("accountId").GetInt32();
        var opening = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, new
        {
            amount = 10_000m, purpose = "CustodyAdvance", source = new { kind = "Treasury", treasuryAccount = "Cash" },
            destination = new { kind = "Custody", accountId = managerAccount }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(opening, HttpStatusCode.Created);
        await Stepped(api, manager, await Json(opening), "receive");

        // 18. More than the custody holds is refused, whatever the balance policy; nothing moves.
        var over = await SendAsync(api, manager, engineerCode, 10_000.01m);
        Assert.Equal("custody_insufficient", await CodeOf(over));
        Assert.Equal(10_000m, Available(await MyCustodyAsync(api, manager)));

        // 19. The same request sent twice posts once.
        var key = Guid.NewGuid();
        var once = await SendAsync(api, manager, engineerCode, 1_000m, key);
        await EnsureStatus(once, HttpStatusCode.Created);
        var again = await SendAsync(api, manager, engineerCode, 1_000m, key);
        await EnsureStatus(again, HttpStatusCode.OK);
        Assert.Equal((await Json(once)).Id(), (await Json(again)).Id());
        Assert.Equal(9_000m, Available(await MyCustodyAsync(api, manager)));
        Assert.Equal(1_000m, Available(await MyCustodyAsync(api, engineer)));

        // 20. Sent at the same moment, the transfers can't spend more than there is: 4 × 3,000 out of 9,000.
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(api, manager, engineerCode, 3_000m)));
        var posted = results.Count(response => response.StatusCode == HttpStatusCode.Created);
        Assert.InRange(posted, 1, 3);
        var left = Available(await MyCustodyAsync(api, manager));
        Assert.Equal(9_000m - (3_000m * posted), left);
        Assert.True(left >= 0m);
        Assert.Equal(1_000m + (3_000m * posted), Available(await MyCustodyAsync(api, engineer)));

        // 21. A disabled person receives nothing new, from anyone; a code that doesn't exist is a clear error.
        var leaverUser = await GetAsync(api, executive, $"/api/users/{leaverId}");
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/users/{leaverId}/disable", executive, new { rowVersion = leaverUser.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        var toLeaver = await SendAsync(api, engineer, leaverCode, 100m);
        Assert.Equal("employee_inactive", await CodeOf(toLeaver));
        var leaverAccount = await ScalarAsync(api, $"SELECT Id AS [Value] FROM finance.CustodyAccount WHERE HolderUserId = {leaverId} AND Status = 'Active'");
        var fromTreasury = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", executive, new
        {
            amount = 100m, purpose = "CustodyAdvance", source = new { kind = "Treasury", treasuryAccount = "Cash" },
            destination = new { kind = "Custody", accountId = leaverAccount }, idempotencyKey = Guid.NewGuid().ToString(),
        });
        Assert.Equal("employee_inactive", await CodeOf(fromTreasury));
        var missing = await SendAsync(api, engineer, "EMP-999999", 100m);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("employee_not_found", await CodeOf(missing));
    }
}
