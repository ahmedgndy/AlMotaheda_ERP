using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database.Core;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Projects.Tests.Database.Core.CoreApi;

namespace AlMotaheda.Modules.Procurement.Tests.Database;

/// <summary>
/// The owner's supplier procurement scenario on SQL Server: an engineer asks for 50 tons of steel from Price Control
/// on the right main and sub-item, an Accountant approves it naming the engineer's project custody as the funding
/// source, 20 then 30 tons are delivered and inspected, the accepted 20 tons are invoiced (800,000), the engineer asks to
/// pay 500,000 from their custody, the Executive pays it once; a second request is rejected and its hold released.
/// Every figure is read back from the supplier account, the supply request and the custody, and reconciled.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SupplyWorkflowTests(SqlServerFixture database)
{
    private static string Today => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).ToString("yyyy-MM-dd");

    [DatabaseFact]
    public async Task Steel_is_requested_approved_with_a_funding_source_delivered_in_two_batches_invoiced_and_paid_once_from_the_engineer_s_custody()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUP-FLOW-01");
        var (_, otherEngineer) = await api.CreateSignedInUserAsync(cast.Executive, "engineer");
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Steel Supplier");
        var concrete = await ItemAsync(api, cast.Manager, cast.ProjectId, "الخرسانة المسلحة", "Reinforced concrete");
        var steel = await ItemAsync(api, cast.Manager, cast.ProjectId, "حديد التسليح", "Reinforcing steel", concrete);
        var rebar = (await Ok(api, cast.Executive, HttpMethod.Post, "/api/price-items",
            new { nameAr = "حديد تسليح", nameEn = "Reinforcing steel", classification = "Steel", unit = "Ton", minPrice = 38_000m, maxPrice = 42_000m, referencePrice = 40_000m },
            HttpStatusCode.Created)).GetProperty("item").Id();

        object Line(decimal quantity, decimal price, int? main = null, int? child = null) =>
            new { priceItemId = rebar, mainItemId = main ?? concrete, projectItemId = child ?? steel, quantity, proposedUnitPrice = price };
        object Body(Guid key, params object[] lines) => new { projectId = cast.ProjectId, supplierId = supplier, idempotencyKey = key.ToString(), lines };

        // Scenario 5 first: the server refuses a sub-item of another main item, a project the engineer isn't on, an unknown supplier.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, "/api/procurement/supply-requests", cast.Engineer, Body(Guid.NewGuid(), Line(50, 40_000, main: steel)))).StatusCode);
        var otherProject = (await api.CreateProjectAsync(cast.Executive, "SUP-OTHER-01", (await api.CreateSignedInUserAsync(cast.Executive, "manager")).Id)).Id();
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Post, "/api/procurement/supply-requests", cast.Engineer,
            new { projectId = otherProject, supplierId = supplier, idempotencyKey = Guid.NewGuid().ToString(), lines = new[] { Line(1, 40_000) } })).StatusCode);
        Assert.Equal("supplier_inactive", await CodeOf(await api.SendAsync(HttpMethod.Post, "/api/procurement/supply-requests", cast.Engineer,
            new { projectId = cast.ProjectId, supplierId = 999_999, idempotencyKey = Guid.NewGuid().ToString(), lines = new[] { Line(1, 40_000) } })));

        // Scenario 1: 50 tons at 40,000: the unit comes from the price item, the total from the server (2,000,000), the reference is kept.
        var key = Guid.NewGuid();
        var request = await Ok(api, cast.Engineer, HttpMethod.Post, "/api/procurement/supply-requests", Body(key, Line(50, 40_000)), HttpStatusCode.Created);
        var line = request.GetProperty("lines")[0];
        Assert.Equal(("Submitted", "PendingReview", 2_000_000m), (request.GetProperty("status").GetString(), request.GetProperty("stage").GetString(), request.Money("total")));
        Assert.Equal(("Ton", 40_000m, 40_000m, "WithinRange"), (line.GetProperty("unit").GetString(), line.Money("proposedUnitPrice"), line.Money("referencePrice"), line.GetProperty("priceCheck").GetString()));
        Assert.Equal((concrete, steel), (line.GetProperty("mainItem").Id(), line.GetProperty("projectItem").Id()));
        // The same form sent again is the same request.
        var repeat = await api.SendAsync(HttpMethod.Post, "/api/procurement/supply-requests", cast.Engineer, Body(key, Line(50, 40_000)));
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(request.Id(), (await Json(repeat)).Id());

        // The reviewers hear of it (and the project manager), with the quantity, price and project.
        Assert.Contains("50", await WaitForAsync(api, cast.Accountant, "SupplyRequestSubmitted"));
        await WaitForAsync(api, cast.Executive, "SupplyRequestSubmitted");
        await WaitForAsync(api, cast.Manager, "SupplyRequestSubmitted");

        // Scenario 5: an engineer can't review; the funding source is checked on the server.
        var approvePath = $"/api/procurement/supply-requests/{request.Id()}/approve";
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, approvePath, cast.Engineer,
            new { funding = new { kind = "Treasury" }, rowVersion = request.GetProperty("rowVersion").GetString() })).StatusCode);
        var notOnProject = await api.SendAsync(HttpMethod.Post, approvePath, cast.Accountant,
            new { funding = new { kind = "ProjectCustody", holderUserId = otherEngineer.UserId }, rowVersion = request.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, notOnProject.StatusCode);
        var noSuchAccount = await api.SendAsync(HttpMethod.Post, approvePath, cast.Accountant,
            new { funding = new { kind = "FinanceCustody", holderUserId = cast.Accountant.UserId, custodyAccountId = 999_999 }, rowVersion = request.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, noSuchAccount.StatusCode);

        // The Accountant approves with the engineer's project custody: the order is issued at the approved quantity and price.
        var approved = await Ok(api, cast.Accountant, HttpMethod.Post, approvePath,
            new { funding = new { kind = "ProjectCustody", holderUserId = cast.Engineer.UserId }, note = "OK", rowVersion = request.GetProperty("rowVersion").GetString() });
        var order = approved.GetProperty("order");
        Assert.Equal(("Ordered", "Ordered", "Issued"), (approved.GetProperty("status").GetString(), approved.GetProperty("stage").GetString(), order.GetProperty("status").GetString()));
        Assert.Equal(("ProjectCustody", cast.Engineer.UserId), (order.GetProperty("funding").GetProperty("kind").GetString(), order.GetProperty("funding").GetProperty("holder").GetProperty("userId").GetInt32()));
        Assert.Equal(2_000_000m, order.Money("orderedValue"));
        Assert.Equal(0m, order.Money("invoicedAmount")); // approved is not owed
        // Approving twice is refused.
        Assert.Equal("invalid_status", await CodeOf(await api.SendAsync(HttpMethod.Post, approvePath, cast.Executive,
            new { funding = new { kind = "Treasury" }, rowVersion = approved.GetProperty("rowVersion").GetString() })));
        Assert.Contains("PO-", await WaitForAsync(api, cast.Engineer, "SupplyRequestApproved"));

        // Scenario 2: 20 tons arrive; nothing is accepted before inspection; 31 more than is due is refused.
        var receipts = $"/api/procurement/purchase-orders/{order.Id()}/receipts";
        var orderLine = approved.GetProperty("lines")[0].GetProperty("orderLineId").GetInt32();
        var receiptKey = Guid.NewGuid().ToString();
        var first = await Ok(api, cast.Engineer, HttpMethod.Post, receipts,
            new { receivedOn = Today, deliveryNoteNo = "DN-1", idempotencyKey = receiptKey, lines = new[] { new { orderLineId = orderLine, quantity = 20m } } }, HttpStatusCode.Created);
        Assert.Equal("PendingInspection", first.GetProperty("status").GetString());
        var resent = await api.SendAsync(HttpMethod.Post, receipts, cast.Engineer,
            new { receivedOn = Today, deliveryNoteNo = "DN-1", idempotencyKey = receiptKey, lines = new[] { new { orderLineId = orderLine, quantity = 20m } } });
        Assert.Equal((HttpStatusCode.OK, first.Id()), (resent.StatusCode, (await Json(resent)).Id()));
        Assert.Equal("receipt_exists", await CodeOf(await api.SendAsync(HttpMethod.Post, receipts, cast.Engineer,
            new { receivedOn = Today, deliveryNoteNo = "DN-1", lines = new[] { new { orderLineId = orderLine, quantity = 1m } } })));
        Assert.Equal("exceeds_ordered", await CodeOf(await api.SendAsync(HttpMethod.Post, receipts, cast.Engineer,
            new { receivedOn = Today, lines = new[] { new { orderLineId = orderLine, quantity = 31m } } })));
        await WaitForAsync(api, cast.Manager, "DeliveryRecorded");

        var progress = (await SupplyAsync(api, cast.Engineer, request.Id())).GetProperty("lines")[0];
        Assert.Equal((50m, 20m, 0m, 20m, 30m), (progress.Money("ordered"), progress.Money("delivered"), progress.Money("accepted"), progress.Money("pendingInspection"), progress.Money("remaining")));
        Assert.Equal("exceeds_received", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/procurement/purchase-orders/{order.Id()}/invoices", cast.Accountant,
            new { invoiceNo = "ST-1", invoiceDate = Today, lines = new[] { new { orderLineId = orderLine, quantity = 20m, unitPrice = 40_000m } } })));

        // The project manager inspects and accepts all 20 tons (the engineer can't inspect).
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Post, $"/api/procurement/goods-receipts/{first.Id()}/inspect", cast.Engineer,
            new { lines = new[] { new { orderLineId = orderLine, acceptedQuantity = 20m } }, rowVersion = first.GetProperty("rowVersion").GetString() })).StatusCode);
        var inspected = await Ok(api, cast.Manager, HttpMethod.Post, $"/api/procurement/goods-receipts/{first.Id()}/inspect",
            new { lines = new[] { new { orderLineId = orderLine, acceptedQuantity = 20m } }, rowVersion = first.GetProperty("rowVersion").GetString() });
        Assert.Equal("Accepted", inspected.GetProperty("status").GetString());
        Assert.Equal("invalid_status", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/procurement/goods-receipts/{first.Id()}/inspect", cast.Accountant,
            new { lines = new[] { new { orderLineId = orderLine, acceptedQuantity = 20m } }, rowVersion = inspected.GetProperty("rowVersion").GetString() })));
        Assert.Contains("المتبقي 30", await WaitForAsync(api, cast.Engineer, "DeliveryPartiallyAccepted"));

        var partial = await SupplyAsync(api, cast.Engineer, request.Id());
        progress = partial.GetProperty("lines")[0];
        Assert.Equal(("PartiallyDelivered", "PartiallyReceived"), (partial.GetProperty("stage").GetString(), partial.GetProperty("order").GetProperty("status").GetString()));
        Assert.Equal((50m, 20m, 20m, 30m, 800_000m, 1_200_000m),
            (progress.Money("ordered"), progress.Money("delivered"), progress.Money("accepted"), progress.Money("remaining"), progress.Money("acceptedValue"), progress.Money("remainingValue")));

        // Scenario 8/10: the accepted 20 tons are invoiced (800,000): the obligation, recorded once as the project's supply cost on the steel sub-item.
        var invoice = await Ok(api, cast.Accountant, HttpMethod.Post, $"/api/procurement/purchase-orders/{order.Id()}/invoices",
            new { invoiceNo = "ST-1", invoiceDate = Today, lines = new[] { new { orderLineId = orderLine, quantity = 20m, unitPrice = 40_000m } } }, HttpStatusCode.Created);
        Assert.Equal("Posted", invoice.GetProperty("status").GetString());
        var record = invoice.GetProperty("lines")[0].GetProperty("postedRecordId").GetInt32();

        // Scenario 3: the Accountant can't pay an order the engineer's custody funds; the engineer asks for 500,000 in cash from it.
        Assert.Equal("funding_source_mismatch", await CodeOf(await api.PayAsync(cast.Accountant, cast.ProjectId, new
        {
            supplierId = supplier, paymentDate = Today, amount = 500_000m, method = "BankTransfer", idempotencyKey = Guid.NewGuid().ToString(),
            allocations = new[] { new { expenseId = record, amount = 500_000m } },
        })));
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PayAsync(cast.Engineer, cast.ProjectId, new
        {
            supplierId = supplier, paymentDate = Today, amount = 500_000m, method = "BankTransfer", idempotencyKey = Guid.NewGuid().ToString(),
            allocations = new[] { new { expenseId = record, amount = 500_000m } },
        })).StatusCode);
        // G4: the order's approved source decides; naming another one (here the treasury) is refused, even by its holder.
        Assert.Equal("funding_source_mismatch", await CodeOf(await api.PayAsync(cast.Engineer, cast.ProjectId, new
        {
            supplierId = supplier, paymentDate = Today, amount = 500_000m, method = "Cash", source = "Treasury", idempotencyKey = Guid.NewGuid().ToString(),
            allocations = new[] { new { expenseId = record, amount = 500_000m } },
        })));
        var payKey = Guid.NewGuid().ToString();
        object PayBody(string idempotencyKey, decimal amount) => new
        {
            supplierId = supplier, paymentDate = Today, amount, method = "Cash", reference = "RCPT-500", idempotencyKey,
            allocations = new[] { new { expenseId = record, amount } },
        };
        var payment = await api.PayAsync(cast.Engineer, cast.ProjectId, PayBody(payKey, 500_000m));
        await EnsureStatus(payment, HttpStatusCode.Created);
        var paymentRequest = await Json(payment);
        Assert.True(paymentRequest.GetProperty("fromProjectCustody").GetBoolean());
        // The same request again is the same request, and asking for more than is unpaid and not held is refused.
        Assert.Equal(HttpStatusCode.OK, (await api.PayAsync(cast.Engineer, cast.ProjectId, PayBody(payKey, 500_000m))).StatusCode);
        Assert.Equal("over_allocation", await CodeOf(await api.PayAsync(cast.Engineer, cast.ProjectId, PayBody(Guid.NewGuid().ToString(), 300_001m))));

        // The custody holds it now (pending), once.
        var held = await CustodyEntriesAsync(api, paymentRequest.Id());
        Assert.Equal([(500_000m, "Pending")], held);

        // The Executive approves and it is paid once: the supplier's paid and outstanding move, the hold becomes final.
        await api.SettleAsync(cast.Engineer, paymentRequest);
        Assert.Equal([(500_000m, "Posted")], await CustodyEntriesAsync(api, paymentRequest.Id()));
        Assert.Empty(await LedgerAccountsAsync(api, paymentRequest.Id())); // the treasury paid the custody when it was funded: not charged again
        var settled = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{paymentRequest.Id()}/confirm-payment", cast.Executive,
            new { paidOn = Today, reference = "AGAIN", rowVersion = await api.RequestRowVersionAsync(cast.Executive, paymentRequest.Id()) });
        Assert.Equal(HttpStatusCode.Conflict, settled.StatusCode);

        // Scenario 4: another request for 100,000 is rejected: nothing is paid and its hold is released exactly once.
        var second = await api.PayAsync(cast.Engineer, cast.ProjectId, PayBody(Guid.NewGuid().ToString(), 100_000m));
        await EnsureStatus(second, HttpStatusCode.Created);
        var secondRequest = await Json(second);
        Assert.Equal([(100_000m, "Pending")], await CustodyEntriesAsync(api, secondRequest.Id()));
        var rejected = await api.SendAsync(HttpMethod.Post, $"/api/payment-requests/{secondRequest.Id()}/reject", cast.Executive,
            new { note = "Wait for the invoice copy", rowVersion = await api.RequestRowVersionAsync(cast.Executive, secondRequest.Id()) });
        await EnsureStatus(rejected, HttpStatusCode.OK);
        Assert.Equal([(100_000m, "Released")], await CustodyEntriesAsync(api, secondRequest.Id()));
        Assert.Empty(await LedgerAccountsAsync(api, secondRequest.Id()));

        // The rest arrives (30 tons), inspected by the Accountant: fully delivered, nothing remaining.
        var last = await Ok(api, cast.Engineer, HttpMethod.Post, receipts,
            new { receivedOn = Today, deliveryNoteNo = "DN-2", lines = new[] { new { orderLineId = orderLine, quantity = 30m } } }, HttpStatusCode.Created);
        await Ok(api, cast.Accountant, HttpMethod.Post, $"/api/procurement/goods-receipts/{last.Id()}/inspect",
            new { lines = new[] { new { orderLineId = orderLine, acceptedQuantity = 30m } }, rowVersion = last.GetProperty("rowVersion").GetString() });
        await WaitForAsync(api, cast.Engineer, "DeliveryAccepted");
        var full = await SupplyAsync(api, cast.Engineer, request.Id());
        progress = full.GetProperty("lines")[0];
        Assert.Equal((50m, 50m, 0m), (progress.Money("delivered"), progress.Money("accepted"), progress.Money("remaining")));
        Assert.Equal(("PartiallyPaid", "Received"), (full.GetProperty("stage").GetString(), full.GetProperty("order").GetProperty("status").GetString()));
        Assert.Equal(2, full.GetProperty("order").GetProperty("receipts").GetArrayLength());

        // Scenario 6: one record (800,000), one paid payment (500,000), 300,000 owed; ordered, accepted, invoiced and paid kept apart.
        var account = await Ok(api, cast.Accountant, HttpMethod.Get, $"/api/suppliers/{supplier}/account");
        var totals = account.GetProperty("totals");
        Assert.Equal((800_000m, 500_000m, 300_000m), (totals.Money("creditRecognized"), totals.Money("paid"), totals.Money("outstanding")));
        var supply = account.GetProperty("supplyTotals");
        Assert.Equal((2_000_000m, 2_000_000m, 0m, 800_000m, 500_000m),
            (supply.Money("orderedValue"), supply.Money("acceptedValue"), supply.Money("undeliveredValue"), supply.Money("invoicedAmount"), supply.Money("paid")));
        var orderRow = account.GetProperty("supplyOrders")[0];
        Assert.Equal(("PartiallyInvoiced", "PartiallyPaid", "Current", "ProjectCustody"),
            (orderRow.GetProperty("invoiceStatus").GetString(), orderRow.GetProperty("paymentStatus").GetString(), orderRow.GetProperty("dealing").GetString(), orderRow.GetProperty("fundingKind").GetString()));
        Assert.Equal(("حديد التسليح", "الخرسانة المسلحة"), (orderRow.GetProperty("projectItemNameAr").GetString(), orderRow.GetProperty("mainItemNameAr").GetString()));
        var expenses = await api.QueryAsync(db => db.ProjectExpenses.AsNoTracking().Where(expense => expense.SupplierId == supplier).ToListAsync());
        Assert.Equal([(800_000m, steel, ExpenseStatus.Approved)], expenses.Select(expense => (expense.Amount, expense.ProjectItemId!.Value, expense.Status)));
        var payments = await api.QueryAsync(db => db.SupplierPayments.AsNoTracking().Where(paid => paid.SupplierId == supplier).ToListAsync());
        Assert.Equal([500_000m], payments.Select(paid => paid.Amount));

        // Phase 1/2: the engineer sees the supplier on their project, with quantities, but not the company account.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, $"/api/suppliers/{supplier}/account", cast.Engineer)).StatusCode);
        var directory = await Ok(api, cast.Engineer, HttpMethod.Get, "/api/suppliers/my-projects");
        Assert.Contains(directory.GetProperty("items").EnumerateArray(), item => item.Id() == supplier);
        var profile = await Ok(api, cast.Engineer, HttpMethod.Get, $"/api/suppliers/{supplier}/project-profile");
        Assert.False(profile.GetProperty("canSeeAccount").GetBoolean());
        Assert.Equal((50m, 50m), (profile.GetProperty("orders")[0].Money("accepted"), profile.GetProperty("orders")[0].Money("ordered")));
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Get, $"/api/suppliers/{supplier}/project-profile", otherEngineer)).StatusCode);
    }

    [DatabaseFact]
    public async Task A_rejected_supply_request_stays_traceable_and_orders_nothing_and_a_price_above_its_range_waits_for_the_executive()
    {
        await using var api = await ProjectsApi.StartAsync(database, new Dictionary<string, string?> { ["Projects:PriceCheckPolicy"] = "ExecutiveApproval" });
        var cast = await api.CastAsync("SUP-REJECT-01");
        var supplier = await api.CreateSupplierAsync(cast.Executive, "Cement Supplier");
        var main = await ItemAsync(api, cast.Manager, cast.ProjectId, "الخرسانة", "Concrete");
        var child = await ItemAsync(api, cast.Manager, cast.ProjectId, "أسمنت", "Cement", main);
        var cement = (await Ok(api, cast.Executive, HttpMethod.Post, "/api/price-items",
            new { nameAr = "أسمنت", nameEn = "Cement", classification = "CementAggregates", unit = "Bag", minPrice = 100m, maxPrice = 150m }, HttpStatusCode.Created)).GetProperty("item").Id();
        object Body(decimal price) => new
        {
            projectId = cast.ProjectId, supplierId = supplier, idempotencyKey = Guid.NewGuid().ToString(),
            lines = new[] { new { priceItemId = cement, mainItemId = main, projectItemId = child, quantity = 100m, proposedUnitPrice = price } },
        };

        // Scenario 4: the Accountant asks (procurement Create), the Executive rejects with a reason: kept, nothing ordered.
        var request = await Ok(api, cast.Accountant, HttpMethod.Post, "/api/procurement/supply-requests", Body(140m), HttpStatusCode.Created);
        Assert.Equal("own_record", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/procurement/supply-requests/{request.Id()}/approve", cast.Accountant,
            new { funding = new { kind = "Treasury" }, rowVersion = request.GetProperty("rowVersion").GetString() })));
        var rejected = await Ok(api, cast.Executive, HttpMethod.Post, $"/api/procurement/supply-requests/{request.Id()}/reject",
            new { reason = "Too early", rowVersion = request.GetProperty("rowVersion").GetString() });
        Assert.Equal(("Rejected", "Rejected"), (rejected.GetProperty("status").GetString(), rejected.GetProperty("stage").GetString()));
        Assert.Equal(JsonValueKind.Null, rejected.GetProperty("order").ValueKind);
        Assert.Equal("Too early", rejected.GetProperty("history").EnumerateArray().Last().GetProperty("note").GetString());
        Assert.Equal("invalid_status", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/procurement/supply-requests/{request.Id()}/approve", cast.Executive,
            new { funding = new { kind = "Treasury" }, rowVersion = rejected.GetProperty("rowVersion").GetString() })));
        Assert.Contains("Too early", await WaitForAsync(api, cast.Accountant, "SupplyRequestRejected"));
        var listed = await Ok(api, cast.Accountant, HttpMethod.Get, "/api/procurement/supply-requests?scope=mine");
        Assert.Equal("Rejected", listed.GetProperty("items")[0].GetProperty("status").GetString());

        // Phase 4: 170 a bag is above the range: the creator is warned, a price case opens, and nobody approves before the Executive decides.
        var dear = await Ok(api, cast.Engineer, HttpMethod.Post, "/api/procurement/supply-requests", Body(170m), HttpStatusCode.Created);
        var line = dear.GetProperty("lines")[0];
        Assert.Equal(("AboveRange", "Pending"), (line.GetProperty("priceCheck").GetString(), line.GetProperty("priceExceptionStatus").GetString()));
        Assert.Contains("170", await WaitForAsync(api, cast.Executive, "SupplyRequestSubmitted", "170"));
        Assert.Equal("price_exception_pending", await CodeOf(await api.SendAsync(HttpMethod.Post, $"/api/procurement/supply-requests/{dear.Id()}/approve", cast.Accountant,
            new { funding = new { kind = "Treasury" }, rowVersion = dear.GetProperty("rowVersion").GetString() })));
        Assert.Empty(await api.QueryAsync(db => db.ProjectExpenses.AsNoTracking().Where(expense => expense.SupplierId == supplier).ToListAsync()));
    }

    private static async Task<int> ItemAsync(ProjectsApi api, Session session, int projectId, string nameAr, string nameEn, int? parentItemId = null) =>
        (await Ok(api, session, HttpMethod.Post, $"/api/projects/{projectId}/items",
            new { nameAr, nameEn, category = "Concrete", unit = "Ton", parentItemId }, HttpStatusCode.Created)).Id();

    private static Task<JsonElement> SupplyAsync(ProjectsApi api, Session session, int id) =>
        Ok(api, session, HttpMethod.Get, $"/api/procurement/supply-requests/{id}");

    private static async Task<List<(decimal Amount, string Status)>> CustodyEntriesAsync(ProjectsApi api, int requestId) =>
        (await api.QueryAsync(db => db.CustodyEntries.AsNoTracking()
            .Where(entry => entry.SourceType == "SupplierPaymentRequest" && entry.SourceId == requestId).ToListAsync()))
        .Select(entry => (entry.Amount, entry.Status.ToString())).ToList();

    private static Task<List<string>> LedgerAccountsAsync(ProjectsApi api, int requestId) =>
        api.QueryAsync(db => db.Database.SqlQueryRaw<string>(
            "SELECT CAST([Account] AS nvarchar(20)) AS [Value] FROM [finance].[LedgerEntry] WHERE [PaymentRequestId] = {0} AND [ReversesEntryId] IS NULL", requestId).ToListAsync());

    private static async Task<JsonElement> Ok(ProjectsApi api, Session session, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await api.SendAsync(method, path, session, body);
        await EnsureStatus(response, expected);
        return await Json(response);
    }

    private static async Task<string> WaitForAsync(ProjectsApi api, Session session, string type, string? containing = null)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var response = await api.SendAsync(HttpMethod.Get, "/api/notifications?pageSize=50", session);
            await EnsureStatus(response, HttpStatusCode.OK);
            var title = (await Json(response)).GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == type).Select(item => item.GetProperty("titleAr").GetString())
                .FirstOrDefault(title => containing is null || title!.Contains(containing));
            if (title is not null)
            {
                return title;
            }

            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30), $"No {type} notification within 30 s.");
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }
}
