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
/// G4 on SQL Server: one supplier invoice is one debt, whether it is recorded by hand on a project or in Procurement.
/// The number is compared normalized ("INV-77", "inv 77" and Arabic-Indic digits are one invoice); manual records of
/// one project share it as lines of one invoice; anything else is refused with 409 <c>invoice_exists</c>, even when
/// both saves arrive at the same moment. Duplicates recorded before the check are listed, never changed.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SupplierInvoiceDuplicateTests(SqlServerFixture database)
{
    private static string Today => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).ToString("yyyy-MM-dd");

    [DatabaseFact]
    public async Task A_supplier_invoice_number_is_one_debt_whichever_module_records_it_first()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("PRC-G4-01");
        var order = await InspectedOrderAsync(api, cast, "Cemex");
        var otherProject = (await api.CreateProjectAsync(cast.Executive, "PRC-G4-01B", cast.Manager.UserId, siteEngineers: [cast.Engineer.UserId])).Id();

        // Recorded by hand first: Procurement can't record the same invoice, however it is written.
        var manual = await api.RecordAsync(cast.Engineer, cast.ProjectId, Manual(order.SupplierId, "INV-7781"));
        var refused = await InvoiceAsync(api, cast, order, "inv 7781", 2m);
        Assert.Equal((HttpStatusCode.Conflict, "invoice_exists"), (refused.StatusCode, await CodeOf(refused)));

        // Recorded in Procurement first: a manual record of the same number is refused, whatever its spelling or digits.
        await EnsureStatus(await InvoiceAsync(api, cast, order, "INV-7782", 4m), HttpStatusCode.Created);
        foreach (var spelling in new[] { "INV/7782", "inv 7782", "INV-٧٧٨٢" })
        {
            var duplicate = await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, Manual(order.SupplierId, spelling));
            Assert.Equal((HttpStatusCode.Conflict, "invoice_exists"), (duplicate.StatusCode, await CodeOf(duplicate)));
        }

        // Nor can Procurement record it a second time written differently (its own index compares exact text only).
        var again = await InvoiceAsync(api, cast, order, "INV7782", 1m);
        Assert.Equal((HttpStatusCode.Conflict, "invoice_exists"), (again.StatusCode, await CodeOf(again)));

        // A second manual line of the same invoice on the same project is fine; the same number on another project is not.
        await api.RecordAsync(cast.Engineer, cast.ProjectId, Manual(order.SupplierId, "INV-7781", "Sand"));
        var elsewhere = await api.SendAsync(HttpMethod.Post, $"/api/projects/{otherProject}/expenses", cast.Engineer, Manual(order.SupplierId, "INV-7781"));
        Assert.Equal((HttpStatusCode.Conflict, "invoice_exists"), (elsewhere.StatusCode, await CodeOf(elsewhere)));

        // Editing a record can't move it onto an invoice Procurement already holds.
        var edited = await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/expenses/{manual.Id()}", cast.Engineer,
            EditBody(manual, new() { ["invoiceNo"] = "INV 7782" }));
        Assert.Equal((HttpStatusCode.Conflict, "invoice_exists"), (edited.StatusCode, await CodeOf(edited)));

        // A rejected manual record is no debt: its number is free for Procurement.
        var mistaken = await api.RecordAsync(cast.Engineer, cast.ProjectId, Manual(order.SupplierId, "INV-9000"));
        await EnsureStatus(await api.ReviewAsync(cast.Accountant, cast.ProjectId, mistaken, "reject", "Belongs to the purchase order"), HttpStatusCode.OK);
        await EnsureStatus(await InvoiceAsync(api, cast, order, "INV-9000", 3m), HttpStatusCode.Created);

        // Nothing refused left a trace: two manual records of INV-7781, one rejected, and the two posted invoices' lines.
        var records = await api.QueryAsync(db => db.ProjectExpenses.Where(expense => expense.SupplierId == order.SupplierId)
            .Select(expense => new { expense.InvoiceNo, expense.Status, expense.SourceType }).ToListAsync());
        Assert.Equal(2, records.Count(record => record.InvoiceNo == "INV-7781" && record.SourceType == null));
        Assert.Equal(["INV-7782", "INV-9000"], records.Where(record => record.SourceType != null).Select(record => record.InvoiceNo!).Order());
    }

    [DatabaseFact]
    public async Task The_same_invoice_sent_by_hand_and_from_procurement_at_the_same_moment_is_recorded_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("PRC-G4-02");
        var order = await InspectedOrderAsync(api, cast, "Suez Cement");

        for (var round = 0; round < 3; round++)
        {
            var number = $"RACE-{round}";
            var responses = await Task.WhenAll(
                api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectId}/expenses", cast.Engineer, Manual(order.SupplierId, number)),
                InvoiceAsync(api, cast, order, number.ToLowerInvariant(), 1m));

            // Exactly one is saved; the other is refused as a duplicate (or, if it waited too long, as busy), never both.
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            var loser = responses.Single(response => response.StatusCode != HttpStatusCode.Created);
            Assert.Contains(await CodeOf(loser), new[] { "invoice_exists", "busy" });
        }
    }

    [DatabaseFact]
    public async Task Duplicates_recorded_before_the_check_are_listed_for_resolution_and_left_untouched()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("PRC-G4-03");
        var order = await InspectedOrderAsync(api, cast, "Cemex");
        await EnsureStatus(await InvoiceAsync(api, cast, order, "OLD-55", 2m), HttpStatusCode.Created);

        // The way it could happen before G4: the same invoice also recorded by hand (written straight to the table).
        var legacyId = await api.QueryAsync(async db =>
        {
            var legacy = new ProjectExpense
            {
                ProjectId = cast.ProjectId, Kind = ExpenseKind.Supply, ExpenseDate = new DateOnly(2026, 1, 10), SupplierId = order.SupplierId,
                ItemName = "Grey cement", Unit = "Bag", Quantity = 2m, UnitPrice = 140m, Amount = 280m, Channel = PaymentChannel.Credit,
                InvoiceNo = "old 55", CreatedAt = DateTime.UtcNow, CreatedBy = cast.Engineer.UserId,
            };
            db.ProjectExpenses.Add(legacy);
            await db.SaveChangesAsync();
            return legacy.Id;
        });

        var conflicts = await Json(await api.SendAsync(HttpMethod.Get, "/api/suppliers/invoice-conflicts", cast.Executive));
        var conflict = Assert.Single(conflicts.EnumerateArray());
        Assert.Equal((order.SupplierId, "OLD55", 0), (conflict.GetProperty("supplierId").GetInt32(), conflict.GetProperty("invoiceKey").GetString(), conflict.GetProperty("hiddenUses").GetInt32()));
        Assert.Equal(["ManualRecord", "ProcurementInvoice"], conflict.GetProperty("uses").EnumerateArray().Select(use => use.GetProperty("origin").GetString()!).Order());
        Assert.Contains(conflict.GetProperty("uses").EnumerateArray(), use => use.GetProperty("origin").GetString() == "ManualRecord" && use.Id() == legacyId);

        // Read-only and money-only: the engineer can't list it, and the legacy record is exactly as it was.
        Assert.Equal(HttpStatusCode.Forbidden, (await api.SendAsync(HttpMethod.Get, "/api/suppliers/invoice-conflicts", cast.Engineer)).StatusCode);
        var kept = await api.QueryAsync(db => db.ProjectExpenses.AsNoTracking().SingleAsync(expense => expense.Id == legacyId));
        Assert.Equal(("old 55", 280m, ExpenseStatus.Recorded), (kept.InvoiceNo, kept.Amount, kept.Status));
    }

    private sealed record InspectedOrder(int OrderId, int SupplierId, int OrderLineId);

    private static Dictionary<string, object?> Manual(int supplierId, string invoiceNo, string itemName = "Grey cement") =>
        SupplyBody(supplierId, 2m, 140m, "Credit", new() { ["invoiceNo"] = invoiceNo, ["itemName"] = itemName });

    private static Task<HttpResponseMessage> InvoiceAsync(ProjectsApi api, CoreApi.Cast cast, InspectedOrder order, string invoiceNo, decimal quantity) =>
        api.SendAsync(HttpMethod.Post, $"/api/procurement/purchase-orders/{order.OrderId}/invoices", cast.Accountant,
            new { invoiceNo, invoiceDate = Today, lines = new[] { new { orderLineId = order.OrderLineId, quantity, unitPrice = 140m } } });

    /// <summary>An order for 20 bags at 140 (inside the 100–150 range), all delivered and accepted at inspection.</summary>
    private static async Task<InspectedOrder> InspectedOrderAsync(ProjectsApi api, CoreApi.Cast cast, string supplierName)
    {
        var (_, purchasing) = await api.CreateSignedInUserAsync(cast.Executive, "purchasing");
        var supplier = await api.CreateSupplierAsync(cast.Executive, supplierName);
        var catalog = (await Ok(api, cast.Manager, HttpMethod.Post, $"/api/projects/{cast.ProjectId}/catalog-items", new
        {
            nameAr = "أسمنت رمادي", nameEn = "Grey cement", category = "CementAggregates", unit = "Bag", price = 150m,
            effectiveFrom = DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-dd"),
        }, HttpStatusCode.Created)).GetProperty("item").Id();
        var price = (await Ok(api, cast.Executive, HttpMethod.Post, "/api/price-items",
            new { nameAr = "أسمنت رمادي", nameEn = "Grey cement", classification = "CementAggregates", unit = "Bag", minPrice = 100m, maxPrice = 150m }, HttpStatusCode.Created)).GetProperty("item").Id();
        var requisition = await Ok(api, cast.Engineer, HttpMethod.Post, "/api/procurement/requisitions", new
        {
            projectId = cast.ProjectId,
            lines = new[] { new { catalogItemId = catalog, quantity = 20m, priceItemId = price } },
        }, HttpStatusCode.Created);
        var prLine = requisition.GetProperty("lines")[0].Id();
        var set = await Ok(api, cast.Executive, HttpMethod.Post, $"/api/procurement/requisitions/{requisition.Id()}/quotation-request", new { quotationsWanted = 1 }, HttpStatusCode.Created);
        var setPath = $"/api/procurement/quotation-requests/{set.Id()}";
        set = await Ok(api, purchasing, HttpMethod.Post, $"{setPath}/quotations",
            new { supplierId = supplier, deliveryDays = 2, lines = new[] { new { requisitionLineId = prLine, unitPrice = 140m } } }, HttpStatusCode.Created);
        var quote = set.GetProperty("quotations")[0].Id();
        set = await Ok(api, purchasing, HttpMethod.Post, $"{setPath}/submit", new { rowVersion = set.GetProperty("rowVersion").GetString() });
        await Ok(api, cast.Executive, HttpMethod.Post, $"{setPath}/select", new { quotationId = quote, reason = "Only bidder", rowVersion = set.GetProperty("rowVersion").GetString() });
        var order = await Ok(api, purchasing, HttpMethod.Post, "/api/procurement/purchase-orders",
            new { requisitionId = requisition.Id(), lines = new[] { new { requisitionLineId = prLine, quantity = 20m } } }, HttpStatusCode.Created);
        var orderLine = order.GetProperty("lines")[0].Id();
        var receipt = await Ok(api, cast.Engineer, HttpMethod.Post, $"/api/procurement/purchase-orders/{order.Id()}/receipts",
            new { receivedOn = Today, lines = new[] { new { orderLineId = orderLine, quantity = 20m } } }, HttpStatusCode.Created);
        await ProcurementFlowTests.AcceptAllAsync(api, cast.Accountant, receipt);
        return new InspectedOrder(order.Id(), supplier, orderLine);
    }

    private static async Task<JsonElement> Ok(ProjectsApi api, Session session, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await api.SendAsync(method, path, session, body);
        await EnsureStatus(response, expected);
        return await Json(response);
    }
}
