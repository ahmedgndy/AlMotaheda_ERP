using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Subcontractors.Tests.Database;

/// <summary>
/// A work entry is priced the way the job was agreed, chosen per entry: quantity × unit price, a fixed amount, hours,
/// days, trips, or a rate in a unit the user names. Every method is quantity × rate underneath, computed by the server,
/// so cost, payments and the statement work the same for all of them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class WorkPricingMethodTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task Each_pricing_method_is_totalled_by_the_server_and_kept_on_the_entry_and_the_statement()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PRICE-001");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");

        // (method, body fields, expected total). A sent "amount" is never read.
        var cases = new (string Description, Dictionary<string, object?> Fields, decimal Total)[]
        {
            ("حدادة — طن", new() { ["pricingMethod"] = "Quantity", ["unit"] = "Ton", ["quantity"] = 2.5m, ["unitPrice"] = 3_200m, ["amount"] = 1m }, 8_000m),
            ("توريد عمال هدم خرسانة", new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 15_000m }, 15_000m),
            ("إيجار لودر", new() { ["pricingMethod"] = "Hourly", ["quantity"] = 7.5m, ["unitPrice"] = 350m }, 2_625m),
            ("يومية عامل", new() { ["pricingMethod"] = "Daily", ["quantity"] = 3.5m, ["unitPrice"] = 400m }, 1_400m),
            ("تروسيكل نقل رمل", new() { ["pricingMethod"] = "PerTrip", ["quantity"] = 12m, ["unitPrice"] = 150m }, 1_800m),
            ("تركيب بردورة", new() { ["pricingMethod"] = "Custom", ["rateUnit"] = "متر طولي", ["quantity"] = 42.125m, ["unitPrice"] = 80.5m }, 3_391.06m),
        };

        int accountId = 0;
        foreach (var (description, fields, total) in cases)
        {
            var response = await EntryAsync(api, cast.Executive, cast.ProjectId, toto, description, fields);
            await EnsureStatus(response, HttpStatusCode.Created);
            var measurement = (await Json(response)).GetProperty("measurement");
            Assert.Equal(total, measurement.Money("amount"));
            Assert.Equal(fields["pricingMethod"], measurement.GetProperty("pricingMethod").GetString());
            accountId = (await Json(response)).GetProperty("contractId").GetInt32();
        }

        // How each was stored: a fixed amount is 1 Lot × the amount, hours are in Other, trips in Trip, days in Day.
        var items = (await api.ContractAsync(cast.Executive, cast.ProjectId, accountId)).GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal(("FixedAmount", "Lot", 1m, 15_000m), Shape(items["توريد عمال هدم خرسانة"]));
        Assert.Equal(("Hourly", "Other", 7.5m, 350m), Shape(items["إيجار لودر"]));
        Assert.Equal(("Daily", "Day", 3.5m, 400m), Shape(items["يومية عامل"]));
        Assert.Equal(("PerTrip", "Trip", 12m, 150m), Shape(items["تروسيكل نقل رمل"]));
        Assert.Equal("متر طولي", items["تركيب بردورة"].GetProperty("rateUnit").GetString());

        // All of it is cost once, owed in full, and each statement line says how it was priced.
        var sum = cases.Sum(entry => entry.Total);
        Assert.Equal(sum, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
        var statement = await StatementAsync(api, cast.Executive, toto);
        Assert.Equal(sum, statement.GetProperty("totals").Money("outstandingWork"));
        var hourly = statement.GetProperty("ledger").EnumerateArray().Single(line => line.GetProperty("description").GetString() == "إيجار لودر");
        Assert.Equal(("Hourly", 7.5m, 350m, 2_625m, 2_625m), (hourly.GetProperty("pricingMethod").GetString(), hourly.Money("quantity"), hourly.Money("unitPrice"), hourly.Money("workAmount"), hourly.Money("remaining")));

        // The statement filters by method.
        var trips = (await StatementAsync(api, cast.Executive, toto, "&pricingMethod=PerTrip")).GetProperty("ledger").EnumerateArray().ToList();
        Assert.Equal("تروسيكل نقل رمل", Assert.Single(trips).GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Get, $"/api/subcontractors/{toto}/account?pricingMethod=Weekly", cast.Executive)).StatusCode);

        // The description search offers last time's method as a hint.
        var hint = await api.SendAsync(HttpMethod.Get, "/api/subcontractor-work/descriptions?search=لودر", cast.Executive);
        var suggestion = Assert.Single((await Json(hint)).GetProperty("items").EnumerateArray());
        Assert.Equal(("Hourly", 350m), (suggestion.GetProperty("lastPricingMethod").GetString(), suggestion.Money("lastUnitPrice")));
    }

    [DatabaseFact]
    public async Task Missing_negative_or_mismatched_pricing_fields_are_refused_and_record_nothing()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PRICE-002");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");

        var refused = new (Dictionary<string, object?> Fields, string Field)[]
        {
            (new() { ["pricingMethod"] = "Weekly", ["quantity"] = 1m, ["unitPrice"] = 100m }, "pricingMethod"),
            (new() { ["pricingMethod"] = "FixedAmount" }, "agreedAmount"),
            (new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = -500m }, "agreedAmount"),
            (new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 0m }, "agreedAmount"),
            (new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 500m, ["quantity"] = 2m, ["unitPrice"] = 250m }, "agreedAmount"),
            (new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 500.005m }, "agreedAmount"),
            (new() { ["pricingMethod"] = "Quantity", ["quantity"] = 2m, ["unitPrice"] = 100m }, "unit"),
            (new() { ["pricingMethod"] = "Quantity", ["unit"] = "M3", ["quantity"] = 2m, ["unitPrice"] = 100m, ["agreedAmount"] = 200m }, "agreedAmount"),
            (new() { ["pricingMethod"] = "Hourly", ["quantity"] = 8m }, "unitPrice"),
            (new() { ["pricingMethod"] = "Hourly", ["unitPrice"] = 350m }, "quantity"),
            (new() { ["pricingMethod"] = "Daily", ["quantity"] = -2m, ["unitPrice"] = 400m }, "quantity"),
            (new() { ["pricingMethod"] = "Daily", ["quantity"] = 2m, ["unitPrice"] = -400m }, "unitPrice"),
            (new() { ["pricingMethod"] = "PerTrip", ["quantity"] = 2.5m, ["unitPrice"] = 150m }, "quantity"),
            (new() { ["pricingMethod"] = "Custom", ["quantity"] = 2m, ["unitPrice"] = 150m }, "rateUnit"),
        };

        foreach (var (fields, field) in refused)
        {
            var response = await EntryAsync(api, cast.Executive, cast.ProjectId, toto, "حفر", fields);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await Json(response)).GetProperty("errors").TryGetProperty(field, out _), $"{JsonSerializer.Serialize(fields)} should fail on {field}");
        }

        Assert.Equal(0, await api.QuerySubAsync(db => db.ProgressMeasurements.CountAsync()));
        Assert.Equal(0, await api.QuerySubAsync(db => db.SubContracts.CountAsync()));
    }

    [DatabaseFact]
    public async Task A_fixed_amount_paid_in_part_at_once_owes_the_rest_is_cost_once_and_debits_the_cash_box_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PRICE-003");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");
        var key = Guid.NewGuid();
        var fields = new Dictionary<string, object?> { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 15_000m };

        var first = await EntryAsync(api, cast.Executive, cast.ProjectId, toto, "توريد عامل", fields, key);
        var resent = await EntryAsync(api, cast.Executive, cast.ProjectId, toto, "توريد عامل", fields, key);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, resent.StatusCode));
        var entry = await Json(first);
        var accountId = entry.GetProperty("contractId").GetInt32();
        var measurementId = entry.GetProperty("measurement").Id();

        // دفعت كام؟ 6,000 now, from the cash box, for this entry; the same payment resent is the same payment.
        var payKey = Guid.NewGuid();
        var request = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 6_000m, measurementId, payKey);
        var again = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 6_000m, measurementId, payKey);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (request.StatusCode, again.StatusCode));
        var paid = await api.SettleAsync(cast.Accountant, (await Json(request)).GetProperty("financeRequest"));
        Assert.Equal("Paid", paid.GetProperty("request").GetProperty("status").GetString());

        var open = await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectId}/subcontracts/{accountId}/open-work", cast.Executive);
        var item = Assert.Single((await Json(open)).GetProperty("items").EnumerateArray());
        Assert.Equal(("FixedAmount", 6_000m, 9_000m), (item.GetProperty("pricingMethod").GetString(), item.Money("paid"), item.Money("remaining")));

        // More than is left on it is refused.
        var over = await RequestAsync(api, cast.Executive, cast.ProjectId, accountId, 9_000.01m, measurementId);
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        Assert.Equal(1, await api.QuerySubAsync(db => db.ProgressMeasurements.CountAsync()));
        Assert.Equal(1, await api.QuerySubAsync(db => db.SubPayments.CountAsync()));
        Assert.Equal(15_000m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
        Assert.Equal(6_000m, await api.QuerySubAsync(db => db.Database
            .SqlQueryRaw<decimal>("SELECT ISNULL(SUM(ABS([Amount])), 0) AS [Value] FROM [finance].[LedgerEntry] WHERE [ProjectId] = {0} AND [PaymentRequestId] IS NOT NULL AND [ReversesEntryId] IS NULL", cast.ProjectId)
            .SingleAsync()));
        var totals = (await StatementAsync(api, cast.Executive, toto)).GetProperty("totals");
        Assert.Equal((15_000m, 6_000m, 9_000m), (totals.Money("executed"), totals.Money("paidTotal"), totals.Money("outstandingWork")));
    }

    [DatabaseFact]
    public async Task Lines_from_before_pricing_methods_read_as_quantity_and_a_priced_entry_is_not_edited_as_a_contract_line()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("SUB-PRICE-004");
        var toto = await api.CreateCompanyAsync(cast.Executive, "Ahmed Toto");

        // An entry from an older client (no pricingMethod) is quantity-based, as before.
        var old = await EntryAsync(api, cast.Executive, cast.ProjectId, toto, "نجارة الأعمدة", new() { ["unit"] = "Job", ["quantity"] = 1m, ["unitPrice"] = 450_000m });
        await EnsureStatus(old, HttpStatusCode.Created);
        var oldEntry = await Json(old);
        Assert.Equal("Quantity", oldEntry.GetProperty("measurement").GetProperty("pricingMethod").GetString());
        var accountId = oldEntry.GetProperty("contractId").GetInt32();

        // A row written without the new columns (as every row was before the migration) defaults to Quantity.
        var legacyId = await api.QuerySubAsync(db => db.Database.SqlQueryRaw<int>(
                "INSERT INTO [sub].[ContractItem] ([ContractId], [Name], [WorkType], [Unit], [Quantity], [UnitPrice], [CreatedAt], [CreatedBy]) "
                + "OUTPUT INSERTED.[Id] AS [Value] VALUES ({0}, N'بند قديم', 'General', 'M3', 10, 120, SYSUTCDATETIME(), 1)", accountId)
            .ToListAsync());
        Assert.Equal(("Quantity", (string?)null), await api.QuerySubAsync(async db =>
        {
            var row = await db.ContractItems.AsNoTracking().SingleAsync(item => item.Id == legacyId.Single());
            return (row.PricingMethod, row.RateUnit);
        }));

        // The statement of the quantity entry is unchanged.
        var line = (await StatementAsync(api, cast.Executive, toto)).GetProperty("ledger").EnumerateArray().Single();
        Assert.Equal(("Quantity", 1m, "Job", 450_000m, 450_000m), (line.GetProperty("pricingMethod").GetString(), line.Money("quantity"), line.GetProperty("unit").GetString(), line.Money("unitPrice"), line.Money("workAmount")));

        // A fixed amount can't be turned into more lots by editing it or measuring it again.
        var fixedEntry = await Json(await EntryAsync(api, cast.Executive, cast.ProjectId, toto, "هدم", new() { ["pricingMethod"] = "FixedAmount", ["agreedAmount"] = 5_000m }));
        var fixedItemId = fixedEntry.GetProperty("contractItemId").GetInt32();
        var item = (await api.ContractAsync(cast.Executive, cast.ProjectId, accountId)).GetProperty("items").EnumerateArray().Single(row => row.Id() == fixedItemId);
        var edit = await api.SendAsync(HttpMethod.Put, $"/api/projects/{cast.ProjectId}/subcontracts/{accountId}/items/{fixedItemId}", cast.Executive, new
        {
            name = "هدم",
            workType = "General",
            unit = "Lot",
            quantity = 2m,
            unitPrice = 5_000m,
            rowVersion = item.GetProperty("rowVersion").GetString(),
        });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        var measure = await api.MeasureAsync(cast.Executive, cast.ProjectId, accountId, fixedItemId, 1m);
        Assert.Equal(HttpStatusCode.Conflict, measure.StatusCode);
        Assert.Equal(455_000m, (await api.CostFiguresAsync(cast.ProjectId)).Recognized);
    }

    private static (string?, string?, decimal, decimal) Shape(JsonElement item) =>
        (item.GetProperty("pricingMethod").GetString(), item.GetProperty("unit").GetString(), item.Money("quantity"), item.Money("unitPrice"));

    private static Task<HttpResponseMessage> EntryAsync(
        ProjectsApi api, Session session, int projectId, int subcontractorId, string description, Dictionary<string, object?> fields, Guid? key = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["subcontractorId"] = subcontractorId,
            ["workDate"] = "2026-03-10",
            ["description"] = description,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        };
        foreach (var (name, value) in fields)
        {
            body[name] = value;
        }

        return api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontractor-work", session, body);
    }

    private static Task<HttpResponseMessage> RequestAsync(ProjectsApi api, Session session, int projectId, int contractId, decimal amount, int measurementId, Guid? key = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/subcontracts/{contractId}/payment-requests", session, new
        {
            funding = "Company",
            paymentDate = "2026-03-12",
            amount,
            method = "Cash",
            reference = "R-1",
            idempotencyKey = (key ?? Guid.NewGuid()).ToString(),
            allocations = new[] { new { kind = "Measurement", id = measurementId, amount } },
        });

    private static async Task<JsonElement> StatementAsync(ProjectsApi api, Session session, int subcontractorId, string query = "")
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/subcontractors/{subcontractorId}/account?pageSize=100{query}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }
}
