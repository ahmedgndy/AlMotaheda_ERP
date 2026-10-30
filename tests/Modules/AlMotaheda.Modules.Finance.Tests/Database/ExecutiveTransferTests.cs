using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Finance.Tests.Database.TreasuryCustodyTests;

namespace AlMotaheda.Modules.Finance.Tests.Database;

/// <summary>
/// A custody transfer the Executive makes needs no Executive's decision: it is approved and paid out as it is made, the
/// treasury posted once, the recipient left to confirm receipt. Anyone else's transfer waits for an Executive, as before.
/// The server decides who is an Executive; nothing in the request can make a transfer approved.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ExecutiveTransferTests(SqlServerFixture database)
{
    private static object ToEngineer(CoreApi.Cast cast, decimal amount, Guid key, object? extra = null) => new
    {
        amount,
        purpose = "CustodyAdvance",
        source = new { kind = "Treasury", treasuryAccount = "Cash" },
        destination = new { kind = "Custody", accountKind = "EngineerProject", holderUserId = cast.Engineer.UserId, referenceId = cast.ProjectId },
        notes = "Site cash",
        idempotencyKey = key.ToString(),
    };

    private static object ToAccount(int accountId, decimal amount, Guid key) => new
    {
        amount,
        purpose = "CustodyAdvance",
        source = new { kind = "Treasury", treasuryAccount = "Cash" },
        destination = new { kind = "Custody", accountId },
        notes = "Weekly cash",
        idempotencyKey = key.ToString(),
    };

    private static async Task<JsonElement> CreatedAsync(ProjectsApi api, Session session, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", session, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    [DatabaseFact]
    public async Task The_executives_transfer_to_an_engineer_is_paid_out_at_once_and_posted_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-EXT-001");
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);

        var key = Guid.NewGuid();
        var transfer = await CreatedAsync(api, cast.Executive, ToEngineer(cast, 50_000m, key));
        Assert.Equal("Disbursed", transfer.GetProperty("status").GetString());
        Assert.Equal(950_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // The same form sent again is the same transfer: nothing moves twice.
        var again = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Executive, ToEngineer(cast, 50_000m, key));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(transfer.Id(), (await Json(again)).Id());
        Assert.Equal(950_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // Nothing waits for an Executive; the engineer confirms the cash is in hand and it lands in their custody once.
        Assert.Equal("invalid_status", await CodeOf(await Step(api, cast.Executive, transfer, "approve")));
        var received = await Stepped(api, cast.Engineer, transfer, "receive");
        Assert.Equal("Received", received.GetProperty("status").GetString());
        var custody = await Account(api, cast.Executive, received.GetProperty("destinationAccountId").GetInt32());
        Assert.Equal(50_000m, custody.Money("posted"));
        Assert.Equal(950_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));

        // After a refresh it still reads as it is: received, never pending.
        var reread = await Json(await api.SendAsync(HttpMethod.Get, $"/api/custody-transfers/{transfer.Id()}", cast.Executive));
        Assert.Equal("Received", reread.GetProperty("status").GetString());
    }

    [DatabaseFact]
    public async Task The_executives_transfer_to_an_accountant_is_paid_out_at_once_and_theirs_still_waits()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-EXT-002");
        await OpenTreasuryAsync(api, cast.Executive, 1_000_000m);
        var account = await OpenAccountAsync(api, cast.Executive, cast.Accountant.UserId);

        var byExecutive = await CreatedAsync(api, cast.Executive, ToAccount(account.Id(), 100_000m, Guid.NewGuid()));
        Assert.Equal("Disbursed", byExecutive.GetProperty("status").GetString());
        Assert.Equal(900_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
        await Stepped(api, cast.Accountant, byExecutive, "receive");
        Assert.Equal(100_000m, (await Account(api, cast.Accountant, account.Id())).Money("posted"));

        // The accountant's own request waits for the Executive; nothing leaves the treasury until it is paid out.
        // Fields that try to say otherwise (a status, a role) are not part of the form and change nothing.
        var body = JsonSerializer.SerializeToElement(ToAccount(account.Id(), 20_000m, Guid.NewGuid())).EnumerateObject()
            .ToDictionary(property => property.Name, property => (object?)property.Value);
        body["status"] = "Approved";
        body["isExecutive"] = true;
        body["requestedBy"] = 1;
        var byAccountant = await CreatedAsync(api, cast.Accountant, body);
        Assert.Equal("Requested", byAccountant.GetProperty("status").GetString());
        Assert.Equal(900_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(api, cast.Accountant, byAccountant, "approve")).StatusCode);
        await Stepped(api, cast.Executive, byAccountant, "approve");
    }

    [DatabaseFact]
    public async Task Others_keep_the_approval_and_a_refused_transfer_moves_nothing()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-EXT-003");
        await OpenTreasuryAsync(api, cast.Executive, 10_000m);

        // An accountant allowed to approve payments is still not an Executive: their transfer waits.
        var account = await OpenAccountAsync(api, cast.Executive, cast.Accountant.UserId);
        var approver = await api.GrantAsync(cast.Executive, cast.Accountant, "payments", "View", "Create", "Approve", "SeeMoney");
        var asked = await CreatedAsync(api, approver, ToAccount(account.Id(), 1_000m, Guid.NewGuid()));
        Assert.Equal("Requested", asked.GetProperty("status").GetString());
        Assert.Equal("own_record", await CodeOf(await Step(api, approver, asked, "approve")));

        // The engineer can't take treasury cash at all.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Engineer, ToEngineer(cast, 100m, Guid.NewGuid()))).StatusCode);

        // More than the treasury holds, or a recipient that doesn't exist: refused, and nothing is recorded or moved.
        var tooMuch = await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Executive, ToEngineer(cast, 10_001m, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/custody-transfers", cast.Executive, ToAccount(999_999, 100m, Guid.NewGuid()))).StatusCode);
        Assert.Equal(10_000m, (await Treasury(api, cast.Executive, "Cash")).Money("balance"));
        var listed = await Json(await api.SendAsync(HttpMethod.Get, "/api/custody-transfers", cast.Executive));
        Assert.Single(listed.GetProperty("items").EnumerateArray()); // only the accountant's request
    }
}
