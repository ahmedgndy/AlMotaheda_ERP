using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// One subcontractor company engaged per main work item of several projects, on SQL Server: the engagements, the
/// value changes (variations) and the company's account across projects, which must be the sum of its engagements.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EngagementTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_company_owed_100k_and_60k_on_one_project_and_40k_on_another_is_owed_200k_then_180k_after_a_20k_payment()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-ENG-001");
        var delta = await api.CreateCompanyAsync(cast.Executive, "Delta Concrete");
        var concrete = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Concrete works");
        var masonry = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Masonry works");

        // One engagement per main work item: Concrete works and Masonry works on the same project.
        var onConcrete = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 300_000m, new() { ["projectItemId"] = concrete.Id() }))).ContractId();
        var onMasonry = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 100_000m, new() { ["projectItemId"] = masonry.Id() }))).ContractId();
        var twice = await api.PostContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 10_000m, new() { ["projectItemId"] = concrete.Id() }));
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);

        // A second project, with its own manager.
        var (otherManagerId, otherManager) = await api.CreateSignedInUserAsync(cast.Executive, "manager");
        var second = (await api.CreateProjectAsync(cast.Executive, "BDR-ENG-002", otherManagerId)).GetProperty("id").GetInt32();
        var secondConcrete = await api.CreateProjectItemAsync(cast.Executive, second, "Concrete works");
        var onSecond = (await api.CreateContractAsync(otherManager, second,
            SubcontractsApi.ContractBody(delta, "UnitRate", 80_000m, new() { ["projectItemId"] = secondConcrete.Id() }))).ContractId();

        // Approved work: 100k and 60k on the first project, 40k on the second.
        await ApprovedWorkAsync(api, cast.Manager, cast.Executive, cast.ProjectId, onConcrete, 100_000m);
        await ApprovedWorkAsync(api, cast.Manager, cast.Executive, cast.ProjectId, onMasonry, 60_000m);
        await ApprovedWorkAsync(api, otherManager, cast.Executive, second, onSecond, 40_000m);

        var before = await AccountAsync(api, cast.Accountant, delta);
        Assert.Equal(200_000m, before.GetProperty("totals").Money("outstandingWork"));

        // 20k paid on the first project's Concrete works engagement, through Finance.
        await api.PaidAsync(cast.Accountant, cast.ProjectId, onConcrete, 20_000m);

        var account = await AccountAsync(api, cast.Accountant, delta);
        var totals = account.GetProperty("totals");
        Assert.Equal((200_000m, 20_000m, 180_000m), (totals.Money("executed"), totals.Money("paidTotal"), totals.Money("outstandingWork")));
        var perProject = account.GetProperty("projects").EnumerateArray()
            .ToDictionary(project => project.GetProperty("projectId").GetInt32(), project => project.GetProperty("totals").Money("outstandingWork"));
        Assert.Equal(140_000m, perProject[cast.ProjectId]);
        Assert.Equal(40_000m, perProject[second]);

        // Remaining to execute is a different figure from what is owed: 300k − 100k on Concrete works.
        var concreteEngagement = account.GetProperty("engagements").EnumerateArray().Single(row => row.GetProperty("contractId").GetInt32() == onConcrete);
        Assert.Equal(concrete.Id(), concreteEngagement.GetProperty("projectItemId").GetInt32());
        Assert.Equal((200_000m, 80_000m), (concreteEngagement.GetProperty("account").Money("remainingToExecute"),
            concreteEngagement.GetProperty("account").Money("outstandingWork")));

        // The ledger runs oldest first; its last balance (newest line first on screen) is what is owed.
        var ledger = account.GetProperty("ledger").EnumerateArray().ToList();
        Assert.Equal(180_000m, ledger[0].Money("balance"));
        Assert.Equal("Payment", ledger[0].GetProperty("type").GetString());

        // The first project's manager sees only the first project's part; the project's own figures agree.
        var managerView = await AccountAsync(api, cast.Manager, delta);
        Assert.Equal(140_000m, managerView.GetProperty("totals").Money("outstandingWork"));
        Assert.Single(managerView.GetProperty("projects").EnumerateArray());
        var projectTotal = (await api.ContractAsync(cast.Manager, cast.ProjectId, onConcrete)).Account().Money("outstandingWork")
                           + (await api.ContractAsync(cast.Manager, cast.ProjectId, onMasonry)).Account().Money("outstandingWork");
        Assert.Equal(140_000m, projectTotal);
    }

    [DatabaseFact]
    public async Task A_finished_engagement_stays_current_until_paid_and_a_waiting_payment_shows_apart_from_paid()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-ENG-DEAL");
        var delta = await api.CreateCompanyAsync(cast.Executive, "Delta Finishing");
        var finishing = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Finishing works");
        var contractId = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 100_000m, new() { ["projectItemId"] = finishing.Id() }))).ContractId();
        await ApprovedWorkAsync(api, cast.Manager, cast.Executive, cast.ProjectId, contractId, 100_000m);

        // The work is finished, but nothing is paid: still a current dealing.
        var rowVersion = (await api.ContractAsync(cast.Manager, cast.ProjectId, contractId)).GetProperty("contract").GetProperty("rowVersion").GetString();
        await EnsureStatus(await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/subcontracts/{contractId}", cast.Manager,
            SubcontractsApi.ContractBody(delta, "UnitRate", 100_000m, new() { ["rowVersion"] = rowVersion, ["status"] = "Completed", ["projectItemId"] = finishing.Id() })),
            HttpStatusCode.OK);
        var engagement = await EngagementAsync(api, cast.Accountant, delta, contractId);
        Assert.Equal(("Completed", "Current"), (engagement.GetProperty("status").GetString(), engagement.GetProperty("dealing").GetString()));

        // A 40k request waits for the Executive: pending, not paid.
        var requested = await api.PayAsync(cast.Accountant, cast.ProjectId, contractId, SubcontractsApi.PaymentBody(40_000m));
        await EnsureStatus(requested, HttpStatusCode.Created);
        engagement = await EngagementAsync(api, cast.Accountant, delta, contractId);
        Assert.Equal((40_000m, 0m, 100_000m), (engagement.Money("pendingPayments"), engagement.GetProperty("account").Money("paidTotal"),
            engagement.GetProperty("account").Money("outstandingWork")));

        // Paid: no longer pending, counted once in paid; 60k still owed, so still current.
        await api.SettleAsync(cast.Accountant, await Json(requested));
        engagement = await EngagementAsync(api, cast.Accountant, delta, contractId);
        Assert.Equal((0m, 40_000m, 60_000m, "Current"), (engagement.Money("pendingPayments"), engagement.GetProperty("account").Money("paidTotal"),
            engagement.GetProperty("account").Money("outstandingWork"), engagement.GetProperty("dealing").GetString()));

        // The rest paid: the engagement becomes history; its records stay.
        await api.PaidAsync(cast.Accountant, cast.ProjectId, contractId, 60_000m);
        var account = await AccountAsync(api, cast.Accountant, delta);
        engagement = account.GetProperty("engagements").EnumerateArray().Single(row => row.GetProperty("contractId").GetInt32() == contractId);
        Assert.Equal((0m, "Historical"), (engagement.GetProperty("account").Money("outstandingWork"), engagement.GetProperty("dealing").GetString()));
        Assert.Equal(2, account.GetProperty("ledger").EnumerateArray().Count(line => line.GetProperty("type").GetString() == "Payment"));
    }

    [DatabaseFact]
    public async Task A_subcontractor_payment_is_paid_only_with_its_proof_attached_even_by_the_executive()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Finance:PaymentEvidenceRequired"] = "true" });
        var cast = await api.CastAsync("BDR-ENG-PROOF");
        var delta = await api.CreateCompanyAsync(cast.Executive, "Delta Proof");
        var item = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Finishing works");
        var contractId = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 100_000m, new() { ["projectItemId"] = item.Id() }))).ContractId();
        await ApprovedWorkAsync(api, cast.Manager, cast.Executive, cast.ProjectId, contractId, 100_000m);

        var requested = await api.PayAsync(cast.Accountant, cast.ProjectId, contractId, SubcontractsApi.PaymentBody(40_000m));
        await EnsureStatus(requested, HttpStatusCode.Created);
        var requestId = (await Json(requested)).Id();

        // Without a receipt, transfer screenshot or cheque photo nothing is paid, whoever pays (the Executive here).
        var refused = await PayOutAsync(api, cast, requestId);
        Assert.Equal((HttpStatusCode.Conflict, "payment_evidence_required"), (refused.StatusCode, await AlMotaheda.Api.Tests.ApiCalls.CodeOf(refused)));
        Assert.Equal(0m, (await EngagementAsync(api, cast.Accountant, delta, contractId)).GetProperty("account").Money("paidTotal"));

        // The accountant attaches the cheque photo to the request; the payment goes through once.
        await AttachProofAsync(api, cast.Accountant, cast.ProjectId, requestId);
        await EnsureStatus(await PayOutAsync(api, cast, requestId), HttpStatusCode.OK);
        var engagement = await EngagementAsync(api, cast.Accountant, delta, contractId);
        Assert.Equal((40_000m, 0m), (engagement.GetProperty("account").Money("paidTotal"), engagement.Money("pendingPayments")));
    }

    /// <summary>The Executive approves and pays; a request that went to the bank is then confirmed by the accountant.</summary>
    private static async Task<HttpResponseMessage> PayOutAsync(ProjectsApi api, SubcontractsApi.Cast cast, int requestId)
    {
        var current = await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests/{requestId}", cast.Executive));
        if (current.GetProperty("request").GetProperty("status").GetString() == "Submitted")
        {
            var decided = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{requestId}/approve-and-pay", cast.Executive,
                new { paidOn = "2026-03-10", rowVersion = current.GetProperty("rowVersion").GetString() });
            if (decided.StatusCode != HttpStatusCode.OK || (await Json(decided)).GetProperty("request").GetProperty("status").GetString() == "Paid")
            {
                return decided;
            }

            current = await Json(await api.SendAsync(HttpMethod.Get, $"/api/payment-requests/{requestId}", cast.Executive));
        }

        return await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{requestId}/confirm-payment", cast.Accountant,
            new { paidOn = "2026-03-10", reference = "CHQ-1", rowVersion = current.GetProperty("rowVersion").GetString() });
    }

    private static async Task AttachProofAsync(ProjectsApi api, Session session, int projectId, int requestId)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent("Cheque photo"), "title");
        content.Add(new StringContent("Receipt"), "category");
        content.Add(new StringContent("PaymentRequest"), "entityType");
        content.Add(new StringContent(requestId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "entityId");
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, .. new byte[64], .. Guid.NewGuid().ToByteArray(), 0xFF, 0xD9]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", "cheque.jpg");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{projectId}/documents") { Content = content };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.AccessToken);
        await EnsureStatus(await api.Access.App.Client.SendAsync(request), HttpStatusCode.Created);
    }

    private static async Task<JsonElement> EngagementAsync(ProjectsApi api, Session session, int subcontractorId, int contractId) =>
        (await AccountAsync(api, session, subcontractorId)).GetProperty("engagements").EnumerateArray()
            .Single(row => row.GetProperty("contractId").GetInt32() == contractId);

    [DatabaseFact]
    public async Task An_engagement_is_for_a_main_work_item_of_its_project_and_its_lines_stay_inside_that_item()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-ENG-003");
        var delta = await api.CreateCompanyAsync(cast.Executive, "Delta Concrete");
        var concrete = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Concrete works");
        var masonry = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Masonry works");
        var footings = await PostSubItemAsync(api, cast.Executive, cast.ProjectId, concrete.Id(), "Footings");
        var other = (await api.CreateProjectAsync(cast.Executive, "BDR-ENG-004", cast.ManagerId)).GetProperty("id").GetInt32();
        var foreign = await api.CreateProjectItemAsync(cast.Executive, other, "Foreign");

        var onSubItem = await api.PostContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 10_000m, new() { ["projectItemId"] = footings }));
        Assert.Equal("contract_item_not_main", await CodeOf(onSubItem));
        var crossProject = await api.PostContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 10_000m, new() { ["projectItemId"] = foreign.Id() }));
        Assert.Equal(HttpStatusCode.BadRequest, crossProject.StatusCode);

        var contract = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 300_000m, new() { ["projectItemId"] = concrete.Id() }))).ContractId();

        // A line may go to the engagement's item or one of its sub-items, never to another main item.
        await api.AddItemAsync(cast.Manager, cast.ProjectId, contract, 1m, 1_000m, projectItemId: footings);
        var outside = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/subcontracts/{contract}/items", cast.Manager, new
        {
            name = "Blockwork", workType = "Concrete", unit = "M3", quantity = 1m, unitPrice = 1_000m, projectItemId = masonry.Id(),
        });
        Assert.Equal("item_outside_contract_scope", await CodeOf(outside));
    }

    [DatabaseFact]
    public async Task A_variation_changes_the_value_only_once_approved_by_someone_else_and_never_below_the_work_done()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-ENG-005");
        var delta = await api.CreateCompanyAsync(cast.Executive, "Delta Concrete");
        var concrete = await api.CreateProjectItemAsync(cast.Executive, cast.ProjectId, "Concrete works");
        var contract = (await api.CreateContractAsync(cast.Manager, cast.ProjectId,
            SubcontractsApi.ContractBody(delta, "UnitRate", 300_000m, new() { ["projectItemId"] = concrete.Id() }))).ContractId();
        await ApprovedWorkAsync(api, cast.Manager, cast.Executive, cast.ProjectId, contract, 100_000m);

        var requested = await RequestVariationAsync(api, cast.Manager, cast.ProjectId, contract, 50_000m);
        await EnsureStatus(requested, HttpStatusCode.Created);
        var variation = await Json(requested);
        Assert.Equal("variation_pending", await CodeOf(await RequestVariationAsync(api, cast.Manager, cast.ProjectId, contract, 1_000m)));

        // It waits in the Executive's work inbox, under its contract.
        var inbox = await Json(await api.SendAsync(HttpMethod.Get, "/api/inbox", cast.Executive));
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), item => item.GetProperty("recordType").GetString() == "ContractVariation"
            && item.GetProperty("recordId").GetInt32() == variation.Id() && item.GetProperty("parentId").GetInt32() == contract);

        // Still 300k until decided; the manager can't approve (no subcontractors Approve).
        Assert.Equal(300_000m, (await api.ContractAsync(cast.Manager, cast.ProjectId, contract)).Account().Money("value"));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Manager, cast.ProjectId, variation.Id(), "approve")).StatusCode);
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectId, variation.Id(), "approve"), HttpStatusCode.OK);

        var account = (await api.ContractAsync(cast.Manager, cast.ProjectId, contract)).Account();
        Assert.Equal((350_000m, 250_000m), (account.Money("value"), account.Money("remainingToExecute")));

        // Down to less than the 100k already executed is refused when decided.
        var cut = await Json(await RequestVariationAsync(api, cast.Manager, cast.ProjectId, contract, -300_000m));
        var refused = await DecideAsync(api, cast.Executive, cast.ProjectId, cut.Id(), "approve");
        Assert.Equal("variation_below_executed", await CodeOf(refused));
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectId, cut.Id(), "reject", "Below the work done"), HttpStatusCode.OK);
        Assert.Equal(350_000m, (await api.ContractAsync(cast.Manager, cast.ProjectId, contract)).Account().Money("value"));
    }

    /// <summary>A contract line worth <paramref name="amount"/>, measured in full and approved by <paramref name="reviewer"/>.</summary>
    private static async Task ApprovedWorkAsync(ProjectsApi api, Session recorder, Session reviewer, int projectId, int contractId, decimal amount)
    {
        var line = await api.AddItemAsync(recorder, projectId, contractId, quantity: 10m, unitPrice: amount / 10m);
        var measured = await api.MeasuredAsync(recorder, projectId, contractId, line.Id(), 10m);
        await api.ApprovedAsync(reviewer, projectId, "measurements", measured);
    }

    private static async Task<JsonElement> AccountAsync(ProjectsApi api, Session session, int subcontractorId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/subcontractors/{subcontractorId}/account?pageSize=100", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static Task<HttpResponseMessage> RequestVariationAsync(ProjectsApi api, Session session, int projectId, int contractId, decimal amount) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/variations", session,
            new { amount, reason = "Extra slab approved by the client", reference = "VO-01" });

    private static Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, int variationId, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontract-variations/{variationId}/{action}", session, new { note });

    private static async Task<int> PostSubItemAsync(ProjectsApi api, Session session, int projectId, int parentItemId, string nameEn)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/items", session, new
        {
            nameAr = $"بند {nameEn}", nameEn, category = "Concrete", unit = "M3", parentItemId,
        });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetInt32();
    }
}
