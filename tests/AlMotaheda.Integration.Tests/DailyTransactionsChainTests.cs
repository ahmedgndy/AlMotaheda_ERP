using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using AlMotaheda.Modules.Workforce.Tests.Database;

namespace AlMotaheda.Integration.Tests;

/// <summary>
/// The daily transactions hub (doc 24) end to end on SQL Server: entries are queued with no effect on any module, then
/// each is posted by the app exactly as the module's own screen posts it (same endpoint, same caller), with the entry's
/// key. These tests play the app's part: send → module → result.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DailyTransactionsChainTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_mixed_day_changes_nothing_until_submitted_then_each_entry_is_recorded_once_in_its_module()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await FleetApi.CastAsync(api);
        var today = WorkforceApi.Today(api).Iso();
        var hub = new Hub(api, cast.Executive);
        var (_, agreement) = await RentalAsync(api, cast, "Excavator", "Day", 3_500m);
        var subcontractor = await CreatedIdAsync(api, cast.Executive, "/api/subcontractors", SubcontractorBody("Nile Plaster"));

        var batch = await hub.StartAsync(cast.ProjectA);
        var work = await hub.QueueAsync(batch, "subcontractors.work", cast.ProjectA, null,
            new { subcontractorId = subcontractor, workDate = today, description = "Plastering, 16 days", pricingMethod = "Daily", quantity = 16m, unitPrice = 450m },
            amount: 7_200m);
        var usage = await hub.QueueAsync(batch, "equipment.usage", cast.ProjectA, new { agreementId = agreement },
            new { workDate = "2026-01-15", quantity = 2m }, quantity: 2m);
        var wrongUsage = await hub.QueueAsync(batch, "equipment.usage", cast.ProjectA, new { agreementId = agreement },
            new { workDate = "2026-01-16", quantity = 1.5m }, quantity: 1.5m);
        var expense = await hub.QueueAsync(batch, "expenses.site", cast.ProjectA, null,
            new { kind = "Expense", expenseDate = today, channel = "Credit", supplierId = await CoreApi.CreateSupplierAsync(api, cast.Executive, "Site Shop"),
                  invoiceNo = "INV-77", category = "Consumables", amount = 150m, description = "Nails and binding wire" },
            amount: 150m);
        var draft = await hub.QueueAsync(batch, "expenses.site", cast.ProjectA, null, new { kind = "Expense" }, complete: false);

        // Queued: nothing reached any module, and the totals keep the kinds apart.
        var queued = await hub.BatchAsync(batch);
        Assert.Equal((1, 4), (queued.GetProperty("counts").GetProperty("draft").GetInt32(), queued.GetProperty("counts").GetProperty("ready").GetInt32()));
        Assert.Equal(7_200m + 150m, Total(queued, "Obligation", "queued")); // a purchase on credit is owed, never an expense
        Assert.Equal(0m, Total(queued, "Expense", "queued"));
        Assert.Equal(0, (await OkAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/expenses")).GetProperty("totalCount").GetInt32());
        Assert.Empty((await AccountAsync(api, cast.Executive, cast.ProjectA, agreement)).GetProperty("usage").EnumerateArray());
        Assert.Equal("entry_incomplete", await AccessApi.CodeOf(await hub.SendRawAsync(batch, draft)));

        // Submitted one by one: the Executive's work and usage count at once (owner decisions), the expense waits for review.
        var postedWork = await hub.SubmitAsync(batch, work);
        Assert.Equal(("Posted", "SubcontractMeasurement"), (postedWork.GetProperty("state").GetString(), postedWork.GetProperty("postedRecordType").GetString()));
        Assert.Equal(7_200m, postedWork.GetProperty("postedAmount").GetDecimal());
        Assert.Equal("Posted", (await hub.SubmitAsync(batch, usage)).GetProperty("state").GetString());

        // A lost answer: the module recorded the expense, the hub never heard. Sending again returns the same record.
        var firstSend = await hub.SendAsync(batch, expense);
        var firstAnswer = await AccessApi.Json(await hub.ToModuleAsync(firstSend, HttpStatusCode.Created));
        var secondSend = await hub.SendAsync(batch, expense);
        Assert.Equal(firstSend.GetProperty("idempotencyKey").GetString(), secondSend.GetProperty("idempotencyKey").GetString());
        Assert.Equal(2, secondSend.GetProperty("attempt").GetInt32());
        var secondAnswer = await AccessApi.Json(await hub.ToModuleAsync(secondSend, HttpStatusCode.OK));
        Assert.Equal(firstAnswer.GetProperty("id").GetInt32(), secondAnswer.GetProperty("id").GetInt32());
        var postedExpense = await hub.ReportAsync(batch, expense, "posted", "Expense", secondAnswer.GetProperty("id").GetInt32(), "Recorded", pending: true);
        Assert.Equal("PendingApproval", postedExpense.GetProperty("state").GetString());
        Assert.Equal(1, (await OkAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/expenses")).GetProperty("totalCount").GetInt32());

        // A refusal keeps the others posted; it is corrected and only it is sent again.
        var refused = await hub.SubmitAsync(batch, wrongUsage);
        Assert.Equal("NeedsCorrection", refused.GetProperty("state").GetString());
        Assert.True(refused.GetProperty("errorFields").TryGetProperty("quantity", out _));
        var fixedUsage = await hub.UpdateAsync(batch, refused, new { workDate = "2026-01-16", quantity = 1m });
        Assert.Equal("Ready", fixedUsage.GetProperty("state").GetString());
        Assert.Equal("Posted", (await hub.SubmitAsync(batch, wrongUsage)).GetProperty("state").GetString());

        // Posted entries are never sent, edited or removed again.
        Assert.Equal("entry_posted", await AccessApi.CodeOf(await hub.SendRawAsync(batch, work)));
        Assert.Equal("entry_posted", await AccessApi.CodeOf(await api.SendAsync(HttpMethod.Delete, $"/api/daily-transactions/batches/{batch}/entries/{work}", cast.Executive)));
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Delete, $"/api/daily-transactions/batches/{batch}/entries/{draft}", cast.Executive)).StatusCode);

        // Each record is in its module exactly once: two usage days on the agreement (2 + 1), one work line, one expense.
        var account = await AccountAsync(api, cast.Executive, cast.ProjectA, agreement);
        Assert.Equal([2m, 1m], account.GetProperty("usage").EnumerateArray().Select(row => row.GetProperty("quantity").GetDecimal()).Order().Reverse());
        var contracts = await OkAsync(api, cast.Executive, $"/api/projects/{cast.ProjectA}/subcontracts");
        Assert.Single(contracts.GetProperty("items").EnumerateArray());

        var done = await hub.BatchAsync(batch);
        Assert.Equal((3, 1, 0), (done.GetProperty("counts").GetProperty("posted").GetInt32(), done.GetProperty("counts").GetProperty("pendingApproval").GetInt32(),
            done.GetProperty("counts").GetProperty("failed").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Post, $"/api/daily-transactions/batches/{batch}/close", cast.Executive, new { })).StatusCode);
    }

    [DatabaseFact]
    public async Task Work_then_a_separate_partial_payment_and_usage_then_an_owner_payment_are_each_their_own_record()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await FleetApi.CastAsync(api);
        var today = WorkforceApi.Today(api).Iso();
        var executive = new Hub(api, cast.Executive);

        // A subcontractor made inline, then used twice: the work (an obligation, no payment) and later a partial payment.
        var subcontractor = await CreatedIdAsync(api, cast.Executive, "/api/subcontractors", SubcontractorBody("Delta Tiles"));
        var batch = await executive.StartAsync(cast.ProjectA);
        var work = await executive.QueueAsync(batch, "subcontractors.work", cast.ProjectA, null,
            new { subcontractorId = subcontractor, workDate = today, description = "Tiling, 40 m2", pricingMethod = "FixedAmount", agreedAmount = 6_000m }, amount: 6_000m);
        var posted = await executive.SubmitAsync(batch, work);
        var contractId = posted.GetProperty("postedContractId").GetInt32();

        var payment = await executive.QueueAsync(batch, "subcontractors.payment", cast.ProjectA, new { contractId },
            new { funding = "Company", paymentDate = today, amount = 2_500m, method = "BankTransfer", reference = "TR-1" }, amount: 2_500m);
        var paid = await executive.SubmitAsync(batch, payment);
        Assert.Equal("PaymentRequest", paid.GetProperty("postedRecordType").GetString());
        var request = (await OkAsync(api, cast.Executive, $"/api/payment-requests/{paid.GetProperty("postedRecordId").GetInt32()}")).GetProperty("request");
        Assert.Equal((2_500m, "SubcontractPayment"), (request.GetProperty("amount").GetDecimal(), request.GetProperty("sourceType").GetString()));

        var totals = await executive.BatchAsync(batch);
        Assert.Equal(6_000m, Total(totals, "Obligation", "posted"));
        Assert.Equal(2_500m, Total(totals, "Payment", "posted"));

        // Equipment: the manager records usage (it waits for review); an approver approves it; the accountant asks to pay the owner part of it.
        var (owner, agreement) = await RentalAsync(api, cast, "Loader", "Day", 1_000m);
        var manager = new Hub(api, cast.Manager);
        var day = await manager.StartAsync(cast.ProjectA);
        var usage = await manager.QueueAsync(day, "equipment.usage", cast.ProjectA, new { agreementId = agreement }, new { workDate = "2026-01-15", quantity = 3m }, quantity: 3m);
        Assert.Equal("PendingApproval", (await manager.SubmitAsync(day, usage)).GetProperty("state").GetString());
        var record = (await AccountAsync(api, cast.Accountant, cast.ProjectA, agreement)).GetProperty("usage").EnumerateArray().Single();
        await EnsureAsync(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreement}/usage/{record.GetProperty("id").GetInt32()}/approve",
            cast.Accountant, new { rowVersion = record.GetProperty("review").GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);

        var accountant = new Hub(api, cast.Accountant);
        var payDay = await accountant.StartAsync(cast.ProjectA);
        var ownerPayment = await accountant.QueueAsync(payDay, "equipment.owner-payment", cast.ProjectA, new { ownerId = owner },
            new { amount = 1_200m, method = "BankTransfer", paymentDate = today, funding = "Treasury", reference = "OWN-1" }, amount: 1_200m);
        var ownerPaid = await accountant.SubmitAsync(payDay, ownerPayment);
        Assert.Equal("PaymentRequest", ownerPaid.GetProperty("postedRecordType").GetString());
        var ownerRequest = (await OkAsync(api, cast.Accountant, $"/api/payment-requests/{ownerPaid.GetProperty("postedRecordId").GetInt32()}")).GetProperty("request");
        Assert.Equal(1_200m, ownerRequest.GetProperty("amount").GetDecimal());

        // The usage stays one approved record of 3,000 owed; the payment never added a second usage or cost.
        var account = await AccountAsync(api, cast.Accountant, cast.ProjectA, agreement);
        Assert.Equal(3_000m, account.GetProperty("usage").EnumerateArray().Single().GetProperty("amount").GetDecimal());
    }

    [DatabaseFact]
    public async Task Permissions_scope_parity_new_workers_and_unsettled_entries()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await FleetApi.CastAsync(api);
        var today = WorkforceApi.Today(api).Iso();

        // Only what the caller may do: whatever the engineer's role lacks is not offered, and adding it is refused.
        var engineer = new Hub(api, cast.Engineer);
        var offered = (await OkAsync(api, cast.Engineer, "/api/daily-transactions/capabilities")).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("key").GetString()).ToList();
        Assert.Contains("workforce.attendance", offered);
        var accountantOffered = (await OkAsync(api, cast.Accountant, "/api/daily-transactions/capabilities")).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("key").GetString()).ToList();
        Assert.DoesNotContain("equipment.usage", accountantOffered);
        var batch = await engineer.StartAsync(cast.ProjectA);
        var accountant = new Hub(api, cast.Accountant);
        var accountantBatch = await accountant.StartAsync(cast.ProjectA);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.AddAsync(accountantBatch, "equipment.usage", cast.ProjectA, new { agreementId = 1 }, new { quantity = 1m }, complete: false)).StatusCode);

        // A batch is private, and a project out of scope is not found.
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/daily-transactions/batches/{batch}", cast.OtherManager)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await engineer.AddAsync(batch, "expenses.site", cast.ProjectB, null, new { kind = "Expense" }, complete: false)).StatusCode);

        // A worker made inline is then on the day's labor sheet; the sheet is recorded once even when sent twice.
        var worker = await WorkforceApi.HireAsync(api, cast.Executive, cast.ProjectA, WorkforceApi.Plumber, "Saad Inline", dailyRate: 400m);
        var sheet = await engineer.QueueAsync(batch, "workforce.attendance", cast.ProjectA, null,
            new { workDate = today, shift = "Day", submit = true, lines = new[] { WorkforceApi.Line(worker, 1m) } }, quantity: 1m);
        var send = await engineer.SendAsync(batch, sheet);
        // The names kept for the queue stay on the entry and never reach the module.
        Assert.False(send.GetProperty("body").TryGetProperty("labels", out _));
        Assert.Equal("workforce.attendance name", (await OkAsync(api, cast.Engineer, $"/api/daily-transactions/batches/{batch}")).GetProperty("entries")
            .EnumerateArray().Single(entry => entry.GetProperty("id").GetInt32() == sheet).GetProperty("labels").GetProperty("entity").GetString());
        var first = await AccessApi.Json(await engineer.ToModuleAsync(send, HttpStatusCode.Created));
        var again = await AccessApi.Json(await engineer.ToModuleAsync(await engineer.SendAsync(batch, sheet), HttpStatusCode.OK));
        Assert.Equal(first.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        var postedSheet = await engineer.ReportAsync(batch, sheet, "posted", "LaborSheet", again.GetProperty("id").GetInt32(), again.GetProperty("status").GetString(), pending: true);
        Assert.Equal("PendingApproval", postedSheet.GetProperty("state").GetString());

        // Parity: the same work line through the hub and through the module's own endpoint gives the same record.
        var subcontractor = await CreatedIdAsync(api, cast.Engineer, "/api/subcontractors", SubcontractorBody("Parity Works"));
        var line = new { subcontractorId = subcontractor, workDate = today, description = "Block work, 3 trips", pricingMethod = "PerTrip", quantity = 3m, unitPrice = 700m };
        var viaHub = await engineer.SubmitAsync(batch, await engineer.QueueAsync(batch, "subcontractors.work", cast.ProjectA, null, line, amount: 2_100m));
        var direct = await AccessApi.Json(await EnsureAsync(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/subcontractor-work", cast.Engineer,
            new { line.subcontractorId, line.workDate, line.description, line.pricingMethod, line.quantity, line.unitPrice, idempotencyKey = Guid.NewGuid() }), HttpStatusCode.Created));
        var measurement = direct.GetProperty("measurement");
        Assert.Equal(viaHub.GetProperty("postedContractId").GetInt32(), direct.GetProperty("contractId").GetInt32());
        Assert.Equal((measurement.GetProperty("status").GetString(), measurement.GetProperty("unit").GetString(), measurement.GetProperty("quantity").GetDecimal()),
            (viaHub.GetProperty("moduleStatus").GetString(), "Trip", 3m));

        // An entry sent without a clear answer can only be retried: not edited, not removed, and the day can't close over it.
        var unsure = await engineer.QueueAsync(batch, "expenses.site", cast.ProjectA, null,
            new { kind = "Expense", expenseDate = today, channel = "Custody", category = "Meals", amount = 90m, description = "Lunch for the concrete crew" }, amount: 90m);
        await engineer.SendAsync(batch, unsure);
        await engineer.ReportAsync(batch, unsure, "failed", null, null, null, pending: false, httpStatus: 503);
        Assert.Equal("batch_unsettled", await AccessApi.CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/daily-transactions/batches/{batch}/close", cast.Engineer, new { })));
        Assert.Equal("entry_locked", await AccessApi.CodeOf(await api.SendAsync(HttpMethod.Delete, $"/api/daily-transactions/batches/{batch}/entries/{unsure}", cast.Engineer)));
        var retried = await engineer.SubmitAsync(batch, unsure);
        Assert.NotEqual("Failed", retried.GetProperty("state").GetString());
        Assert.Contains(retried.GetProperty("state").GetString(), new[] { "Posted", "PendingApproval", "NeedsCorrection" });
    }

    private static decimal Total(JsonElement batch, string kind, string column) =>
        batch.GetProperty("totals").EnumerateArray().Single(total => total.GetProperty("kind").GetString() == kind).GetProperty(column).GetDecimal();

    private static object SubcontractorBody(string nameEn) =>
        new { nameAr = $"مقاول {nameEn}", nameEn, specialty = "Civil", phone = "01000000002" };

    /// <summary>
    /// An owner, a machine of theirs and a usage-billed rental on project A (January 2026), made by the Executive and the
    /// manager, its rate priced by an equipment-rental Price Control item (stage 2, owner request 2026-12-14).
    /// </summary>
    private static async Task<(int Owner, int Agreement)> RentalAsync(ProjectsApi api, FleetApi.Cast cast, string name, string method, decimal rate)
    {
        var owner = await CreatedIdAsync(api, cast.Executive, "/api/equipment-owners",
            new { name = $"{name} Rentals", contactPerson = "Mr. Hassan", phone = "01000000001", address = "Assiut", notes = (string?)null, isActive = true });
        var machine = (await CreatedAsync(api, cast.Executive, "/api/rented-equipment", new
        {
            nameAr = $"معدة {name}", nameEn = name, category = "Heavy", typeName = name, ownerId = owner, defaultPricingMethod = method, defaultRate = rate, isGeneric = false,
        })).GetProperty("machine").GetProperty("id").GetInt32();
        var priceItem = (await CreatedAsync(api, cast.Executive, "/api/price-items", new
        {
            nameAr = $"يومية {name}", nameEn = $"{name} rate", categoryCode = "EquipmentRental", unit = method, minPrice = rate / 2, maxPrice = rate * 2, effectiveFrom = "2025-12-01",
        })).GetProperty("item").GetProperty("id").GetInt32();
        var agreement = await CreatedIdAsync(api, cast.Manager, $"/api/projects/{cast.ProjectA}/equipment-rentals", new
        {
            idempotencyKey = Guid.NewGuid(), equipmentId = machine, ownerId = owner, pricingMethod = method, rate, priceItemId = priceItem, startDate = "2026-01-01",
            expectedEndDate = "2026-01-31", agreedQuantity = 20m, fuelIncluded = false,
        });
        return (owner, agreement);
    }

    private static async Task<JsonElement> AccountAsync(ProjectsApi api, Session session, int projectId, int agreementId) =>
        await OkAsync(api, session, $"/api/projects/{projectId}/equipment-rentals/{agreementId}/account");

    private static async Task<JsonElement> OkAsync(ProjectsApi api, Session session, string path) =>
        await AccessApi.Json(await EnsureAsync(await api.SendAsync(HttpMethod.Get, path, session), HttpStatusCode.OK));

    private static async Task<JsonElement> CreatedAsync(ProjectsApi api, Session session, string path, object body) =>
        await AccessApi.Json(await EnsureAsync(await api.SendAsync(HttpMethod.Post, path, session, body), HttpStatusCode.Created));

    private static async Task<int> CreatedIdAsync(ProjectsApi api, Session session, string path, object body) =>
        (await CreatedAsync(api, session, path, body)).GetProperty("id").GetInt32();

    private static async Task<HttpResponseMessage> EnsureAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        await AccessApi.EnsureStatus(response, expected);
        return response;
    }

    /// <summary>What the app does: queue, then send → the module's own endpoint → report the answer.</summary>
    private sealed class Hub(ProjectsApi api, Session session)
    {
        private const string Root = "/api/daily-transactions/batches";

        public async Task<int> StartAsync(int projectId) =>
            (await CreatedAsync(api, session, Root, new { projectId })).GetProperty("id").GetInt32();

        public async Task<JsonElement> BatchAsync(int batchId) => await OkAsync(api, session, $"{Root}/{batchId}");

        public Task<HttpResponseMessage> AddAsync(int batchId, string capability, int projectId, object? route, object body, bool complete = true,
            decimal? amount = null, decimal? quantity = null) =>
            api.SendAsync(HttpMethod.Post, $"{Root}/{batchId}/entries", session, new
            {
                capability, projectId, entryDate = "2026-01-15", route, body, complete, entityLabel = capability, description = capability, amount, quantity,
                labels = new Dictionary<string, string> { ["entity"] = $"{capability} name" },
            });

        public async Task<int> QueueAsync(int batchId, string capability, int projectId, object? route, object body, bool complete = true,
            decimal? amount = null, decimal? quantity = null) =>
            (await AccessApi.Json(await EnsureAsync(await AddAsync(batchId, capability, projectId, route, body, complete, amount, quantity), HttpStatusCode.Created)))
            .GetProperty("id").GetInt32();

        public async Task<JsonElement> UpdateAsync(int batchId, JsonElement entry, object body) =>
            await AccessApi.Json(await EnsureAsync(await api.SendAsync(HttpMethod.Put, $"{Root}/{batchId}/entries/{entry.GetProperty("id").GetInt32()}", session, new
            {
                projectId = entry.GetProperty("projectId").GetInt32(), entryDate = entry.GetProperty("entryDate").GetString(), route = entry.GetProperty("route"), body,
                complete = true, rowVersion = entry.GetProperty("rowVersion").GetString(),
            }), HttpStatusCode.OK));

        public Task<HttpResponseMessage> SendRawAsync(int batchId, int entryId) =>
            api.SendAsync(HttpMethod.Post, $"{Root}/{batchId}/entries/{entryId}/send", session, new { });

        public async Task<JsonElement> SendAsync(int batchId, int entryId) =>
            await AccessApi.Json(await EnsureAsync(await SendRawAsync(batchId, entryId), HttpStatusCode.OK));

        public async Task<HttpResponseMessage> ToModuleAsync(JsonElement send, HttpStatusCode expected) =>
            await EnsureAsync(await api.SendAsync(HttpMethod.Post, send.GetProperty("path").GetString()!, session, send.GetProperty("body")), expected);

        public async Task<JsonElement> ReportAsync(int batchId, int entryId, string outcome, string? recordType, int? recordId, string? status, bool pending,
            int? httpStatus = null, string? errorCode = null, JsonElement? errorFields = null, decimal? postedAmount = null) =>
            await AccessApi.Json(await EnsureAsync(await api.SendAsync(HttpMethod.Post, $"{Root}/{batchId}/entries/{entryId}/result", session, new
            {
                outcome, httpStatus, recordType, recordId, moduleStatus = status, pendingApproval = pending, postedAmount, errorCode, errorFields,
            }), HttpStatusCode.OK));

        /// <summary>
        /// Send, post to the module, report. Reads the record from each module's answer the way the app's adapters do;
        /// <c>postedContractId</c> is added to the answer for the tests (the app reads it from the posted record).
        /// </summary>
        public async Task<JsonElement> SubmitAsync(int batchId, int entryId)
        {
            var send = await SendAsync(batchId, entryId);
            var response = await api.SendAsync(HttpMethod.Post, send.GetProperty("path").GetString()!, session, send.GetProperty("body"));
            var capability = send.GetProperty("capability").GetString();
            var status = (int)response.StatusCode;
            var json = await AccessApi.Json(response);
            if (status >= 500)
            {
                return await ReportAsync(batchId, entryId, "failed", null, null, null, false, status);
            }

            if (status >= 400)
            {
                JsonElement? fields = json.TryGetProperty("errors", out var errors) ? errors : null;
                return await ReportAsync(batchId, entryId, "refused", null, null, null, false, status,
                    json.TryGetProperty("code", out var code) ? code.GetString() : null, fields);
            }

            var (type, id, moduleStatus, amount, contract) = capability switch
            {
                "subcontractors.work" => ("SubcontractMeasurement", json.GetProperty("measurement").GetProperty("id").GetInt32(),
                    json.GetProperty("measurement").GetProperty("status").GetString(), Decimal(json.GetProperty("measurement"), "amount"), json.GetProperty("contractId").GetInt32()),
                "equipment.usage" or "equipment.fuel" => ("EquipmentRental", json.GetProperty("agreementId").GetInt32(), LastUsageStatus(json), (decimal?)null, (int?)null),
                "expenses.site" or "suppliers.purchase" => ("Expense", json.GetProperty("id").GetInt32(), json.GetProperty("status").GetString(), Decimal(json, "amount"), null),
                "workforce.attendance" => ("LaborSheet", json.GetProperty("id").GetInt32(), json.GetProperty("status").GetString(), null, null),
                "subcontractors.payment" => ("PaymentRequest", json.GetProperty("financeRequest").GetProperty("id").GetInt32(),
                    json.GetProperty("financeRequest").GetProperty("status").GetString(), Decimal(json.GetProperty("financeRequest"), "amount"), null),
                "equipment.owner-payment" => ("PaymentRequest", json.GetProperty("request").GetProperty("id").GetInt32(),
                    json.GetProperty("request").GetProperty("status").GetString(), Decimal(json.GetProperty("request"), "amount"), null),
                _ => ("PaymentRequest", json.GetProperty("id").GetInt32(), json.GetProperty("status").GetString(), Decimal(json, "amount"), null),
            };
            var pending = moduleStatus is "Recorded" or "Submitted" or "Pending" or "Draft";
            var reported = await ReportAsync(batchId, entryId, "posted", type, id, moduleStatus, pending, status, postedAmount: amount);
            return contract is { } contractId ? With(reported, "postedContractId", contractId) : reported;
        }

        private static decimal? Decimal(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

        private static string? LastUsageStatus(JsonElement account) =>
            account.GetProperty("usage").EnumerateArray().OrderByDescending(row => row.GetProperty("id").GetInt32())
                .Select(row => row.GetProperty("review").GetProperty("status").GetString()).FirstOrDefault();

        private static JsonElement With(JsonElement element, string name, int value)
        {
            var copy = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(element.GetRawText())!;
            copy[name] = JsonSerializer.SerializeToElement(value);
            return JsonSerializer.SerializeToElement(copy);
        }
    }
}
