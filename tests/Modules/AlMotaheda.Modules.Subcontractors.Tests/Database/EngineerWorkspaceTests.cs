using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// The engineer workspace's subcontract flows on SQL Server (docs/project-workspace/17-engineer-workspace.md), with
/// <c>Subcontractors:ContractReview = Required</c> as shipped: a site engineer writes a contract linked to the
/// project's work items and submits it; someone else approves it; the approved terms are frozen; changes come only
/// through an Executive-approved amendment that keeps the original; payments are asked from the company or from the
/// engineer's custody, never above what is owed, posted once.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EngineerWorkspaceTests(SqlServerFixture database)
{
    private static readonly Dictionary<string, string?> Review = new() { ["Subcontractors:ContractReview"] = "Required" };

    [DatabaseFact]
    public async Task An_engineer_works_only_on_the_projects_they_are_assigned_to()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-A");
        var (otherManagerId, _) = await api.CreateSignedInUserAsync(cast.Executive, "manager");
        var other = (await api.CreateProjectAsync(cast.Executive, "ENG-WS-A2", otherManagerId)).GetProperty("id").GetInt32();

        // Another project: not found, as if it didn't exist; their own project answers.
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{other}/subcontracts", cast.Engineer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostContractAsync(cast.Engineer, other, SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 1_000m))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts", cast.Engineer)).StatusCode);

        // The workspace (home page) lists only the projects they are a member of.
        var overview = await Json(await api.SendAsync(HttpMethod.Get, "/api/me/overview", cast.Engineer));
        Assert.Equal([cast.ProjectId], overview.GetProperty("projects").EnumerateArray().Select(project => project.GetProperty("projectId").GetInt32()).ToList());
    }

    [DatabaseFact]
    public async Task An_engineer_cannot_start_a_draft_without_its_main_work_item_since_they_could_never_submit_it()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-N");

        var refused = await api.PostContractAsync(cast.Engineer, cast.ProjectId, SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 10_000m));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("projectItemId", await refused.Content.ReadAsStringAsync());
        var listed = await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts", cast.Engineer);
        using var page = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Equal(0, page.RootElement.GetProperty("items").GetArrayLength());
    }

    [DatabaseFact]
    public async Task A_contract_is_a_draft_until_someone_else_approves_it_and_then_its_terms_are_frozen()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-B");

        var contract = await api.CreateContractAsync(cast.Engineer, cast.ProjectId,
            SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 50_000m, new() { ["projectItemId"] = cast.MainItemId }));
        var contractId = contract.ContractId();
        Assert.Equal("Draft", contract.GetProperty("contract").GetProperty("review").GetString());

        // A draft takes no work and no payment.
        var line = await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, 99m, 500m, projectItemId: cast.MainItemId);
        Assert.Equal("contract_not_approved", await CodeAsync(await api.MeasureAsync(cast.Engineer, cast.ProjectId, contractId, line.Id(), 10m)));
        Assert.Equal("contract_not_approved", await CodeAsync(await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Company", 100m)));

        // A line not linked to a work item can't go for review; its author (subcontractors Create, not Edit) links it
        // and submits, once, with no second contract.
        var loose = await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, 1m, 10m);
        var refused = await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains($"Not linked: {loose.Id()}", (await Json(refused)).GetProperty("errors").GetProperty("items")[0].GetString());
        await EnsureStatus(await api.LinkItemAsync(cast.Engineer, cast.ProjectId, contractId, loose, cast.MainItemId), HttpStatusCode.OK);

        await EnsureStatus(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId), HttpStatusCode.OK);
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubContracts.CountAsync(row => row.ProjectId == cast.ProjectId)));
        Assert.Equal("invalid_status", await CodeAsync(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId)));

        // While it waits for review nothing changes; the engineer has no Approve; the manager has no Approve either.
        Assert.Equal("invalid_status", await CodeAsync(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/items", cast.Engineer,
            new { name = "Extra", workType = "Concrete", unit = "M3", quantity = 1m, unitPrice = 1m, projectItemId = cast.MainItemId })));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Engineer, cast.ProjectId, contractId, "approve")).StatusCode);

        // Returned with a note, fixed, submitted again, approved by the Executive.
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectId, contractId, "return", "Add the contract number"), HttpStatusCode.OK);
        await EnsureStatus(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId), HttpStatusCode.OK);
        var approved = await Json(await DecideAsync(api, cast.Executive, cast.ProjectId, contractId, "approve"));
        Assert.Equal("Approved", approved.GetProperty("contract").GetProperty("review").GetString());

        // Frozen: the terms and lines refuse edits; work is now possible.
        var current = approved.GetProperty("contract");
        var edit = await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}", cast.Executive,
            new Dictionary<string, object?>(SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 90_000m, new() { ["projectItemId"] = cast.MainItemId }))
            {
                ["rowVersion"] = current.GetProperty("rowVersion").GetString(),
            });
        Assert.Equal("contract_locked", await CodeAsync(edit));
        var item = approved.GetProperty("items").EnumerateArray().Single(row => row.Id() == line.Id());
        Assert.Equal("contract_locked", await CodeAsync(await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/items/{item.Id()}",
            cast.Executive, new { name = "Line", workType = "Concrete", unit = "M3", quantity = 200m, unitPrice = 900m, rowVersion = item.GetProperty("rowVersion").GetString() })));
        await EnsureStatus(await api.MeasureAsync(cast.Engineer, cast.ProjectId, contractId, line.Id(), 10m), HttpStatusCode.Created);

        // Version 1 is the approved original.
        var versions = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/versions", cast.Executive));
        var original = versions.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(1, original.GetProperty("versionNo").GetInt32());
        Assert.Equal(50_000m, original.Money("effectiveValue"));
    }

    [DatabaseFact]
    public async Task A_colleague_with_create_only_does_not_change_or_submit_another_engineers_contract_and_lines_never_exceed_the_value()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-AUTH");
        var (colleagueId, colleague) = await api.CreateSignedInUserAsync(cast.Executive, "engineer");
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/members", cast.Executive,
            new { userId = colleagueId, responsibility = "SiteEngineer", startDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd") }), HttpStatusCode.Created);

        var contractId = (await api.CreateContractAsync(cast.Engineer, cast.ProjectId,
            SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 10_000m, new() { ["projectItemId"] = cast.MainItemId }))).ContractId();
        await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, 10m, 1_000m, projectItemId: cast.MainItemId);

        // The colleague (subcontractors Create, not Edit) neither adds to, changes nor submits the author's draft.
        var added = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/items", colleague,
            new { name = "Extra", workType = "Concrete", unit = "M3", quantity = 1m, unitPrice = 99_999m, projectItemId = cast.MainItemId });
        Assert.Equal(HttpStatusCode.Forbidden, added.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(api, colleague, cast.ProjectId, contractId)).StatusCode);
        var authorsLine = (await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, 1m, 1m));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.LinkItemAsync(colleague, cast.ProjectId, contractId, authorsLine, cast.MainItemId)).StatusCode);
        await EnsureStatus(await api.SendAsync(HttpMethod.Delete, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/items/{authorsLine.Id()}", cast.Manager),
            HttpStatusCode.NoContent);

        // The author may add lines, but not lines worth more than the contract: it can't go for review that way.
        var extra = await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, 1m, 5_000m, projectItemId: cast.MainItemId);
        Assert.Equal("contract_value_mismatch", await CodeAsync(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId)));
        await EnsureStatus(await api.SendAsync(HttpMethod.Delete, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/items/{extra.Id()}", cast.Manager),
            HttpStatusCode.NoContent);
        await EnsureStatus(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId), HttpStatusCode.OK);
    }

    [DatabaseFact]
    public async Task Nobody_approves_a_contract_they_wrote()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-C");

        // The Executive writes and submits it: someone else must approve it.
        var contractId = (await api.CreateContractAsync(cast.Executive, cast.ProjectId,
            SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", 10_000m, new() { ["projectItemId"] = cast.MainItemId }))).ContractId();
        await api.AddItemAsync(cast.Executive, cast.ProjectId, contractId, 10m, 100m, projectItemId: cast.MainItemId);
        await EnsureStatus(await SubmitAsync(api, cast.Executive, cast.ProjectId, contractId), HttpStatusCode.OK);
        Assert.Equal("own_record", await CodeAsync(await DecideAsync(api, cast.Executive, cast.ProjectId, contractId, "approve")));

        // The reviewers in scope were told once each; the author was not.
        var alerts = await api.QuerySubAsync(db => db.SubcontractAlerts.Where(alert => alert.RecordId == contractId).Select(alert => alert.RecipientUserId).ToListAsync());
        Assert.Contains(cast.ManagerId, alerts);
        Assert.Equal(alerts.Count, alerts.Distinct().Count());
    }

    [DatabaseFact]
    public async Task An_amendment_changes_a_signed_contract_only_when_an_Executive_approves_it_and_the_original_stays()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-D");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m);

        var request = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/amendments", cast.Engineer, new
        {
            valueChange = 8_000m,
            newEndDate = "2027-03-31",
            reason = "Second basement added",
            lines = new object[]
            {
                new { contractItemId = lineId, quantity = 120m, unitPrice = 400m },
                new { name = "Basement walls", workType = "Concrete", unit = "M3", projectItemId = cast.MainItemId, quantity = 20m, unitPrice = 400m },
            },
        });
        await EnsureStatus(request, HttpStatusCode.Created);
        var amendment = await Json(request);

        // One pending at a time; nothing changed yet; the requester can't decide it; the manager has no Approve.
        Assert.Equal("amendment_pending", await CodeAsync(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/amendments",
            cast.Engineer, new { valueChange = 1m, reason = "Twice" })));
        Assert.Equal(40_000m, (await api.ContractAsync(cast.Executive, cast.ProjectId, contractId)).GetProperty("contract").Money("effectiveValue"));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAmendmentAsync(api, cast.Manager, cast.ProjectId, amendment, "approve")).StatusCode);

        var decided = await Json(await DecideAmendmentAsync(api, cast.Executive, cast.ProjectId, amendment, "approve"));
        Assert.Equal("Approved", decided.GetProperty("status").GetString());

        var detail = await api.ContractAsync(cast.Executive, cast.ProjectId, contractId);
        Assert.Equal(48_000m, detail.GetProperty("contract").Money("effectiveValue"));
        Assert.Equal("2027-03-31", detail.GetProperty("contract").GetProperty("endDate").GetString());
        Assert.Equal(2, detail.GetProperty("items").GetArrayLength());

        // Version 1 still says 40k and one line of 100; version 2 is the amended contract.
        var versions = (await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}/versions", cast.Executive)))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([1, 2], versions.Select(version => version.GetProperty("versionNo").GetInt32()).ToList());
        Assert.Equal(40_000m, versions[0].Money("effectiveValue"));
        Assert.Equal(100m, versions[0].GetProperty("terms").GetProperty("lines")[0].Money("quantity"));
        Assert.Equal(48_000m, versions[1].Money("effectiveValue"));
        Assert.Equal(amendment.Id(), versions[1].GetProperty("amendmentId").GetInt32());

        // A decided amendment stays decided.
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAmendmentAsync(api, cast.Executive, cast.ProjectId, decided, "reject", "Late")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_payment_request_never_exceeds_what_is_owed_on_approved_work()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-E");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m, retentionPercent: 5m);

        // Nothing approved yet: nothing is owed (no advance through this path).
        Assert.Equal("exceeds_outstanding", await CodeAsync(await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Company", 1m)));

        // 10 m³ × 400 = 4,000 approved; 5 % retention: 3,800 owed.
        await ApprovedMeasurementAsync(api, cast, contractId, lineId, 10m);
        Assert.Equal("exceeds_outstanding", await CodeAsync(await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Company", 3_800.01m)));

        // 3,000 asked from the company: only 800 is left to ask, from the company or from custody.
        var first = await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Company", 3_000m);
        await EnsureStatus(first, HttpStatusCode.Created);
        Assert.Equal("exceeds_outstanding", await CodeAsync(await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 801m)));

        // The engineer can't decide the company request (no payments Approve); the Executive pays it.
        var financeRequest = (await Json(first)).GetProperty("financeRequest");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{financeRequest.Id()}/approve", cast.Engineer,
            new { rowVersion = await api.RequestRowVersionAsync(cast.Executive, financeRequest.Id()) })).StatusCode);
        await api.SettleAsync(cast.Accountant, financeRequest);

        var account = (await api.ContractAsync(cast.Executive, cast.ProjectId, contractId)).Account();
        Assert.Equal((4_000m, 3_000m, 800m), (account.Money("executed"), account.Money("paidTotal"), account.Money("dueNow")));
    }

    [DatabaseFact]
    public async Task Cash_paid_from_the_engineers_custody_is_held_then_posted_once_by_someone_else()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-F");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m);
        await ApprovedMeasurementAsync(api, cast, contractId, lineId, 5m);
        await FundEngineerAsync(api, cast, 10_000m); // S13: custody cash is paid only from what the custody holds

        var key = Guid.NewGuid();
        var recorded = await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 1_500m, key);
        await EnsureStatus(recorded, HttpStatusCode.Created);
        var cash = (await Json(recorded)).GetProperty("cashPayment");

        // The same form again answers with the first; the cash is out of the custody once, pending.
        var again = await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 1_500m, key);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(cash.Id(), (await Json(again)).GetProperty("cashPayment").Id());
        var held = await api.QueryAsync(db => db.CustodyEntries.Where(entry => entry.SourceType == CustodySourceTypes.SubcontractCashPayment && entry.SourceId == cash.Id()).ToListAsync());
        Assert.Equal(("Pending", 1_500m), (held.Single().Status.ToString(), held.Single().Amount));

        // The holder never confirms their own cash (a site engineer has no custody Approve at all); the accountant does, once.
        Assert.Equal("forbidden", await CodeAsync(await ReviewCashAsync(api, cast.Engineer, cast.ProjectId, cash, "confirm")));
        var confirmed = await Json(await ReviewCashAsync(api, cast.Accountant, cast.ProjectId, cash, "confirm"));
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await ReviewCashAsync(api, cast.Accountant, cast.ProjectId, confirmed, "confirm")).StatusCode);

        var posted = await api.QueryAsync(db => db.CustodyEntries.Where(entry => entry.SourceType == CustodySourceTypes.SubcontractCashPayment && entry.SourceId == cash.Id()).ToListAsync());
        Assert.Equal("Posted", posted.Single().Status.ToString());
        var payments = await api.QuerySubAsync(db => db.SubPayments.Where(payment => payment.ContractId == contractId && payment.VoidedAt == null).ToListAsync());
        Assert.Equal(1_500m, payments.Single().Amount);
        Assert.Equal(500m, (await api.ContractAsync(cast.Executive, cast.ProjectId, contractId)).Account().Money("dueNow"));

        // No Finance request stands behind cash from a custody, so voiding the payment is refused (a 409, never a 500) and nothing moves.
        var voided = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontract-payments/{payments.Single().Id}/void", cast.Executive,
            new { reason = "Wrong contract", rowVersion = Convert.ToBase64String(payments.Single().RowVersion) });
        Assert.Equal("payment_paid_from_custody", await CodeAsync(voided));
        Assert.Null((await api.QuerySubAsync(db => db.SubPayments.SingleAsync(payment => payment.Id == payments.Single().Id))).VoidedAt);
        Assert.Equal("Posted", (await api.QueryAsync(db => db.CustodyEntries.SingleAsync(entry => entry.SourceType == CustodySourceTypes.SubcontractCashPayment && entry.SourceId == cash.Id()))).Status.ToString());
    }

    [DatabaseFact]
    public async Task Cash_waiting_for_review_counts_as_paid_so_finance_never_pays_the_same_contract_value_again()
    {
        // Engineering audit 2026-12-13: a fixed-value payment through Finance left out custody cash still waiting for
        // review, so the contract could be paid past its value (the cash was already in the subcontractor's hands).
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-PC");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m);
        await ApprovedMeasurementAsync(api, cast, contractId, lineId, 100m);
        await FundEngineerAsync(api, cast, 20_000m);
        await api.PaidAsync(cast.Accountant, cast.ProjectId, contractId, 24_000m);

        // The engineer pays the remaining 16,000 in cash on site; it waits for the accountant's review.
        var cash = await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 16_000m);
        await EnsureStatus(cash, HttpStatusCode.Created);

        // Finance can't be asked for that value again: 24,000 paid + 16,000 in cash = the whole 40,000.
        var again = await api.PayAsync(cast.Accountant, cast.ProjectId, contractId, SubcontractsApi.PaymentBody(16_000m));
        Assert.Equal("exceeds_contract_value", await CodeAsync(again));
        Assert.Equal("exceeds_contract_value", await CodeAsync(await api.PayAsync(cast.Accountant, cast.ProjectId, contractId, SubcontractsApi.PaymentBody(0.01m))));

        // The cash is confirmed: the contract is paid in full, once.
        var confirmed = await ReviewCashAsync(api, cast.Accountant, cast.ProjectId, (await Json(cash)).GetProperty("cashPayment"), "confirm");
        await EnsureStatus(confirmed, HttpStatusCode.OK);
        var paid = await api.QuerySubAsync(db => db.SubPayments.Where(payment => payment.ContractId == contractId && payment.VoidedAt == null).SumAsync(payment => payment.Amount));
        Assert.Equal(40_000m, paid);
    }

    [DatabaseFact]
    public async Task Two_identical_payment_requests_at_the_same_moment_make_one()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-G");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m);
        await ApprovedMeasurementAsync(api, cast, contractId, lineId, 5m);
        await FundEngineerAsync(api, cast, 10_000m); // S13: custody cash is paid only from what the custody holds

        var key = Guid.NewGuid();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 1_000m, key)));
        Assert.All(answers, answer => Assert.True(answer.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, answer.StatusCode.ToString()));
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubCashPayments.CountAsync(payment => payment.IdempotencyKey == key)));

        // Two different requests at once that together pass what is owed (2,000): at most what is owed is held.
        var racing = await Task.WhenAll(
            RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 800m),
            RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 800m));
        var pending = await api.QuerySubAsync(db => db.SubCashPayments.Where(payment => payment.ContractId == contractId && payment.Status == CashPaymentStatus.Pending).SumAsync(payment => payment.Amount));
        Assert.True(pending <= 2_000m, $"{pending} held against 2,000 owed");
        Assert.Contains(racing, answer => answer.StatusCode == HttpStatusCode.Created);
    }

    [DatabaseFact]
    public async Task Approved_subcontract_work_counts_once_on_its_work_item_and_payments_add_no_cost()
    {
        await using var api = await ProjectsApi.StartAsync(database, Review);
        var cast = await CastAsync(api, "ENG-WS-K");
        var (contractId, lineId) = await ApprovedContractAsync(api, cast, 40_000m, 100m, 400m);
        await ApprovedMeasurementAsync(api, cast, contractId, lineId, 10m);
        await FundEngineerAsync(api, cast, 10_000m); // S13: custody cash is paid only from what the custody holds

        var before = await api.ItemTotalsAsync(cast.ProjectId);
        var recorded = await RequestPaymentAsync(api, cast.Engineer, cast.ProjectId, contractId, "Custody", 2_000m);
        await EnsureStatus(await ReviewCashAsync(api, cast.Accountant, cast.ProjectId, (await Json(recorded)).GetProperty("cashPayment"), "confirm"), HttpStatusCode.OK);
        var after = await api.ItemTotalsAsync(cast.ProjectId);

        var item = Assert.Single(after, total => total.ItemId == cast.MainItemId);
        Assert.Equal(4_000m, item.Cost);
        Assert.Equal(before.Sum(total => total.Cost), after.Sum(total => total.Cost));
        Assert.Equal(2_000m, item.Paid);
        Assert.DoesNotContain(after, total => total.ItemId == null && total.Cost > 0);
    }

    /// <summary>The engineer's custody receives cash (a funding the Executive pays), as on site before cash is paid out of it.</summary>
    private static async Task FundEngineerAsync(ProjectsApi api, EngineerCast cast, decimal amount)
    {
        var asked = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/custody/fundings", cast.Engineer,
            new { amount, method = "Cash", requestedDate = "2026-01-05", idempotencyKey = Guid.NewGuid().ToString() });
        await EnsureStatus(asked, HttpStatusCode.Created);
        await api.SettleAsync(cast.Accountant, await Json(asked));
    }

    private sealed record EngineerCast(Session Executive, Session Manager, int ManagerId, Session Engineer, int EngineerId, Session Accountant, int ProjectId, int CompanyId, int MainItemId);

    private static async Task<EngineerCast> CastAsync(ProjectsApi api, string code)
    {
        var executive = await api.SignInExecutiveAsync();
        var (managerId, manager) = await api.CreateSignedInUserAsync(executive, "manager");
        var (engineerId, engineer) = await api.CreateSignedInUserAsync(executive, "engineer");
        var (_, accountant) = await api.CreateSignedInUserAsync(executive, "accountant");
        var projectId = (await api.CreateProjectAsync(executive, code, managerId, siteEngineers: [engineerId])).GetProperty("id").GetInt32();
        var company = await api.CreateCompanyAsync(engineer, $"Nile Builders {code}");
        var item = await api.CreateProjectItemAsync(executive, projectId, "Concrete works");
        return new EngineerCast(executive, manager, managerId, engineer, engineerId, accountant, projectId, company, item.Id());
    }

    /// <summary>A contract written by the engineer, approved by the Executive, with one line on the main item.</summary>
    private static async Task<(int ContractId, int LineId)> ApprovedContractAsync(
        ProjectsApi api, EngineerCast cast, decimal value, decimal quantity, decimal unitPrice, decimal retentionPercent = 0m)
    {
        var contractId = (await api.CreateContractAsync(cast.Engineer, cast.ProjectId, SubcontractsApi.ContractBody(cast.CompanyId, "UnitRate", value,
            new() { ["projectItemId"] = cast.MainItemId, ["retentionPercent"] = retentionPercent }))).ContractId();
        var line = await api.AddItemAsync(cast.Engineer, cast.ProjectId, contractId, quantity, unitPrice, projectItemId: cast.MainItemId);
        await EnsureStatus(await SubmitAsync(api, cast.Engineer, cast.ProjectId, contractId), HttpStatusCode.OK);
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectId, contractId, "approve"), HttpStatusCode.OK);
        return (contractId, line.Id());
    }

    private static async Task ApprovedMeasurementAsync(ProjectsApi api, EngineerCast cast, int contractId, int lineId, decimal quantity)
    {
        var measured = await api.MeasuredAsync(cast.Engineer, cast.ProjectId, contractId, lineId, quantity);
        await api.ApprovedAsync(cast.Executive, cast.ProjectId, "measurements", measured);
    }

    private static async Task<HttpResponseMessage> SubmitAsync(ProjectsApi api, Session session, int projectId, int contractId)
    {
        var contract = (await api.ContractAsync(session, projectId, contractId)).GetProperty("contract");
        return await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/submit", session,
            new { rowVersion = contract.GetProperty("rowVersion").GetString() });
    }

    private static async Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, int contractId, string action, string? note = null)
    {
        var executive = await api.SignInExecutiveAsync();
        var contract = (await api.ContractAsync(executive, projectId, contractId)).GetProperty("contract");
        return await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/{action}", session,
            new { note, rowVersion = contract.GetProperty("rowVersion").GetString() });
    }

    private static Task<HttpResponseMessage> DecideAmendmentAsync(ProjectsApi api, Session session, int projectId, JsonElement amendment, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontract-amendments/{amendment.Id()}/{action}", session,
            new { note, rowVersion = amendment.GetProperty("rowVersion").GetString() });

    private static Task<HttpResponseMessage> RequestPaymentAsync(
        ProjectsApi api, Session session, int projectId, int contractId, string funding, decimal amount, Guid? key = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/payment-requests", session, new
        {
            funding,
            paymentDate = "2026-03-10",
            amount,
            method = "BankTransfer",
            reference = "PR-1",
            idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
        });

    private static Task<HttpResponseMessage> ReviewCashAsync(ProjectsApi api, Session session, int projectId, JsonElement cash, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontract-cash-payments/{cash.Id()}/{action}", session,
            new { note = note ?? (action == "reject" ? "No receipt" : null), rowVersion = cash.GetProperty("rowVersion").GetString() });

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : $"{(int)response.StatusCode}";
    }
}
