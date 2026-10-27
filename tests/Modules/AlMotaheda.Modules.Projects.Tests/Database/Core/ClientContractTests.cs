using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Projects.Tests.Database.Core;

/// <summary>
/// The client contract end to end on SQL Server: terms written by an Executive or income Edit and asked for by
/// everyone else, extensions decided by an Executive who did not ask, and client certificates seen only with income
/// See money, reviewed by someone other than their recorder, summed against the value with the overrun shown as it is.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ClientContractTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task The_manager_asks_an_executive_decides_and_the_value_is_hidden_without_income_see_money()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var contract = $"/api/projects/{cast.ProjectId}/contract";

        // Nothing recorded yet: every field empty, no row version.
        var empty = await Json(await api.SendAsync(HttpMethod.Get, contract, cast.Manager));
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("rowVersion").ValueKind);
        Assert.False(empty.GetProperty("canEdit").GetBoolean());
        Assert.True(empty.GetProperty("canRequest").GetBoolean());

        // The manager may not write the terms: a change request instead, and never with a value they can't see.
        var refused = await api.SendAsync(HttpMethod.Put, contract, cast.Manager, new { fundingSource = "Ministry of Housing" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("contract_edit_not_allowed", await CodeOf(refused));
        var valueRefused = await api.SendAsync(HttpMethod.Post, $"{contract}/change-requests", cast.Manager,
            new { awardOrderValue = 5_000_000m, reason = "Signed" });
        Assert.Equal(HttpStatusCode.BadRequest, valueRefused.StatusCode);

        var asked = await api.SendAsync(HttpMethod.Post, $"{contract}/change-requests", cast.Manager, new
        {
            fundingSource = "Ministry of Housing",
            supervisingAuthority = "Engineering Authority of the Armed Forces",
            siteHandoverDate = "2026-01-01",
            durationDays = 365,
            reason = "From the signed assignment order",
        });
        await EnsureStatus(asked, HttpStatusCode.Created);
        var request = await Json(asked);
        Assert.Equal("change_request_open", await CodeOf(await api.SendAsync(HttpMethod.Post, $"{contract}/change-requests", cast.Manager,
            new { fundingSource = "Other", reason = "Again" })));

        var approved = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/contract-change-requests/{request.Id()}/approve",
            cast.Executive, new { rowVersion = request.GetProperty("rowVersion").GetString() });
        await EnsureStatus(approved, HttpStatusCode.OK);
        var afterChange = await Json(approved);
        Assert.Equal("Ministry of Housing", afterChange.GetProperty("terms").GetProperty("fundingSource").GetString());
        Assert.Equal("2026-12-31", afterChange.GetProperty("plannedCompletionDate").GetString());

        // The Executive writes the value; the accountant (income See money) sees it, the manager doesn't.
        var saved = await api.SendAsync(HttpMethod.Put, contract, cast.Executive, new
        {
            fundingSource = "Ministry of Housing",
            supervisingAuthority = "Engineering Authority of the Armed Forces",
            awardOrderNo = "AO-2026-17",
            awardOrderDate = "2025-12-15",
            awardOrderValue = 1_000_000m,
            contractDate = "2025-12-20",
            durationDays = 365,
            siteHandoverDate = "2026-01-01",
            rowVersion = afterChange.GetProperty("rowVersion").GetString(),
        });
        await EnsureStatus(saved, HttpStatusCode.OK);
        var accountantView = await Json(await api.SendAsync(HttpMethod.Get, contract, cast.Accountant));
        Assert.Equal(1_000_000m, accountantView.GetProperty("terms").Money("awardOrderValue"));
        var managerView = await Json(await api.SendAsync(HttpMethod.Get, contract, cast.Manager));
        Assert.Equal(JsonValueKind.Null, managerView.GetProperty("terms").GetProperty("awardOrderValue").ValueKind);
        Assert.False(managerView.GetProperty("seesValue").GetBoolean());

        // A stale row version is refused, never a silent overwrite.
        var stale = await api.SendAsync(HttpMethod.Put, contract, cast.Executive, new
        {
            durationDays = 400, rowVersion = afterChange.GetProperty("rowVersion").GetString(),
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [DatabaseFact]
    public async Task An_extension_moves_the_planned_completion_only_once_another_executive_approves_it()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var contract = $"/api/projects/{cast.ProjectId}/contract";
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, contract, cast.Executive,
            new { siteHandoverDate = "2026-01-01", durationDays = 30 }), HttpStatusCode.OK);

        var asked = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/extensions", cast.Manager,
            new { days = 15, reason = "Late drawings from the supervisor", reference = "SUP-88" });
        await EnsureStatus(asked, HttpStatusCode.Created);
        var extension = await Json(asked);
        Assert.Equal("extension_open", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/extensions",
            cast.Manager, new { days = 5, reason = "Rain" })));

        // Still the original date while it waits.
        Assert.Equal("2026-01-30", (await Json(await api.SendAsync(HttpMethod.Get, contract, cast.Manager))).GetProperty("plannedCompletionDate").GetString());

        var path = $"/api/projects/{cast.ProjectId}/extensions/{extension.Id()}";
        var body = new { rowVersion = extension.GetProperty("rowVersion").GetString() };
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"{path}/approve", cast.Accountant, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, $"{path}/reject", cast.Executive, body)).StatusCode);
        var approved = await api.SendAsync(HttpMethod.Post, $"{path}/approve", cast.Executive, body);
        await EnsureStatus(approved, HttpStatusCode.OK);
        var view = await Json(approved);
        Assert.Equal(15, view.GetProperty("approvedExtensionDays").GetInt32());
        Assert.Equal("2026-02-14", view.GetProperty("plannedCompletionDate").GetString());

        // The Executive's own request waits for another Executive.
        var own = await Json(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/extensions", cast.Executive,
            new { days = 3, reason = "Holiday" }));
        var self = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/extensions/{own.Id()}/approve", cast.Executive,
            new { rowVersion = own.GetProperty("rowVersion").GetString() });
        Assert.Equal("own_record", await CodeOf(self));

        // History is kept: both extensions, newest first.
        var history = (await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/extensions", cast.Manager))).EnumerateArray().ToList();
        Assert.Equal(["Requested", "Approved"], history.Select(row => row.GetProperty("status").GetString()));
    }

    [DatabaseFact]
    public async Task Certificates_are_reviewed_by_someone_else_and_an_overrun_is_flagged_never_clamped()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/contract", cast.Executive,
            new { awardOrderValue = 1_000_000m }), HttpStatusCode.OK);
        var certificates = $"/api/projects/{cast.ProjectId}/client-certificates";

        // Managers and engineers never see certificates (income View without See money, or no income at all).
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, certificates, cast.Manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, certificates, cast.Engineer)).StatusCode);

        var key = Guid.NewGuid().ToString();
        var first = await api.SendAsync(HttpMethod.Post, certificates, cast.Accountant,
            new { periodFrom = "2026-01-01", periodTo = "2026-01-31", amount = 300_000m, clientReference = "C-1", idempotencyKey = key });
        await EnsureStatus(first, HttpStatusCode.Created);
        var one = await Json(first);
        Assert.Equal(1, one.GetProperty("number").GetInt32());

        // A resend with the same key returns the first certificate, never a second one.
        var resend = await api.SendAsync(HttpMethod.Post, certificates, cast.Accountant,
            new { periodFrom = "2026-01-01", periodTo = "2026-01-31", amount = 300_000m, idempotencyKey = key });
        await EnsureStatus(resend, HttpStatusCode.OK);
        Assert.Equal(one.Id(), (await Json(resend)).Id());

        // The recorder never decides their own certificate; the Executive does.
        var own = await api.SendAsync(HttpMethod.Post, $"{certificates}/{one.Id()}/approve", cast.Accountant,
            new { rowVersion = one.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode); // the Accountant has no income Approve by default
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"{certificates}/{one.Id()}/approve", cast.Executive,
            new { rowVersion = one.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);

        // The second goes past the value: flagged while it waits and after approval, never cut down.
        var second = await Json(await api.SendAsync(HttpMethod.Post, certificates, cast.Accountant,
            new { periodFrom = "2026-02-01", periodTo = "2026-02-28", amount = 800_000m }));
        Assert.Equal(2, second.GetProperty("number").GetInt32());
        Assert.True(second.GetProperty("exceedsContract").GetBoolean());

        // Returned with a note, corrected and sent again: the history keeps every step.
        var returned = await Json(await api.SendAsync(HttpMethod.Post, $"{certificates}/{second.Id()}/return", cast.Executive,
            new { note = "Attach the supervisor's signature", rowVersion = second.GetProperty("rowVersion").GetString() }));
        Assert.Equal("Returned", returned.GetProperty("status").GetString());
        var corrected = await Json(await api.SendAsync(HttpMethod.Put, $"{certificates}/{second.Id()}", cast.Accountant,
            new { periodFrom = "2026-02-01", periodTo = "2026-02-28", amount = 800_000m, rowVersion = returned.GetProperty("rowVersion").GetString() }));
        Assert.Equal("Submitted", corrected.GetProperty("status").GetString());
        var approved = await Json(await api.SendAsync(HttpMethod.Post, $"{certificates}/{second.Id()}/approve", cast.Executive,
            new { rowVersion = corrected.GetProperty("rowVersion").GetString() }));
        Assert.Equal(["Submitted", "Returned", "Resubmitted", "Approved"],
            approved.GetProperty("history").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()));
        Assert.Equal(1_100_000m, approved.Money("cumulativeApproved"));
        Assert.True(approved.GetProperty("exceedsContract").GetBoolean());

        var list = await Json(await api.SendAsync(HttpMethod.Get, certificates, cast.Accountant));
        var totals = list.GetProperty("totals");
        Assert.Equal(1_100_000m, totals.Money("approved"));
        Assert.Equal(-100_000m, totals.Money("remaining"));
        Assert.Equal(100_000m, totals.Money("overrun"));
        Assert.True(totals.GetProperty("overContract").GetBoolean());

        // A decided certificate is final.
        Assert.Equal("invalid_status", await CodeOf(await api.SendAsync(HttpMethod.Post, $"{certificates}/{second.Id()}/reject", cast.Executive,
            new { note = "Too late", rowVersion = approved.GetProperty("rowVersion").GetString() })));

        // Even an Executive (income Approve) never approves a certificate they recorded.
        var executiveOwn = await Json(await api.SendAsync(HttpMethod.Post, certificates, cast.Executive,
            new { periodFrom = "2026-03-01", periodTo = "2026-03-31", amount = 10_000m }));
        Assert.Equal("own_record", await CodeOf(await api.SendAsync(HttpMethod.Post, $"{certificates}/{executiveOwn.Id()}/approve", cast.Executive,
            new { rowVersion = executiveOwn.GetProperty("rowVersion").GetString() })));
    }
}
