using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Tests.Database;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;
using static AlMotaheda.Modules.Workforce.Tests.Database.WorkforceApi;

namespace AlMotaheda.Modules.Workforce.Tests.Database;

/// <summary>
/// Labor Price Control for a new worker: the mason trade names its day rate in the central price list (500–700). A wage
/// inside it is active at once; above or below it needs a reason, waits for the Executive's decision on a price case
/// (never activated from the worker form), and the proposed wage is kept apart from the rate the worker gets.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class WorkerWageApprovalTests(SqlServerFixture database)
{
    [DatabaseFact]
    public async Task A_mason_inside_500_to_700_is_active_and_one_at_800_or_400_waits_for_the_executive_who_approves_or_refuses()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync("BDR-WAGE-001");

        // The trade is linked to a day rate of the price list; a price per bag can't be a wage.
        var bag = await PriceItemAsync(api, cast.Executive, "Cement bag", "Bag", 100m, 120m);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkTradeAsync(api, cast.Executive, Mason, bag)).StatusCode);
        var masonDay = await PriceItemAsync(api, cast.Executive, "Mason day", "Day", 500m, 700m);
        await EnsureStatus(await LinkTradeAsync(api, cast.Executive, Mason, masonDay), HttpStatusCode.OK);

        // The form warns before saving.
        Assert.Equal(("WithinRange", false), await CheckAsync(api, cast.Engineer, 600m));
        Assert.Equal(("AboveRange", true), await CheckAsync(api, cast.Engineer, 800m));
        Assert.Equal(("BelowRange", true), await CheckAsync(api, cast.Engineer, 400m));

        // Inside the range: active with the agreed rate.
        var inside = await RegisterAsync(api, cast, "بناء داخل النطاق", 600m);
        await EnsureStatus(inside, HttpStatusCode.Created);
        var active = await WorkerAsync(api, cast.Executive, (await Json(inside)).Id());
        Assert.Equal(("Active", 600m), (active.GetProperty("status").GetString(), active.GetProperty("dailyRate").GetDecimal()));

        // Outside it the reason is required, then the worker waits with no rate of their own.
        var noReason = await RegisterAsync(api, cast, "بناء بلا سبب", 800m);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Contains("rateJustification", await AlMotaheda.Api.Tests.ApiCalls.ErrorFields(noReason));
        var above = await RegisterAsync(api, cast, "بناء ماهر", 800m, "Skilled stone mason, the only one available");
        await EnsureStatus(above, HttpStatusCode.Created);
        var aboveId = (await Json(above)).Id();
        var pending = await WorkerAsync(api, cast.Executive, aboveId);
        Assert.Equal("PendingApproval", pending.GetProperty("status").GetString());
        Assert.Equal((800m, JsonValueKind.Null, JsonValueKind.Null), (pending.GetProperty("proposedDailyRate").GetDecimal(),
            pending.GetProperty("dailyRate").ValueKind, pending.GetProperty("effectiveDailyRate").ValueKind));
        var caseId = pending.GetProperty("priceExceptionId").GetInt32();
        Assert.False(await OnProjectAsync(api, cast, aboveId));

        // Nobody activates or prices the worker from the worker form; the engineer can't decide the case.
        Assert.Equal((HttpStatusCode.Conflict, "worker_wage_pending"),
            await StatusAndCodeAsync(await api.SendAsync(HttpMethod.Put, $"/api/workers/{aboveId}", cast.Executive, EditBody(pending, "Active"))));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, cast.Engineer, caseId, "approve", cast.Executive)).StatusCode);

        // The Executive approves: active, the proposed wage becomes the rate, once.
        await EnsureStatus(await DecideAsync(api, cast.Executive, caseId, "approve", cast.Executive), HttpStatusCode.OK);
        var approved = await WorkerAsync(api, cast.Executive, aboveId);
        Assert.Equal(("Active", 800m, 800m), (approved.GetProperty("status").GetString(), approved.GetProperty("dailyRate").GetDecimal(),
            approved.GetProperty("proposedDailyRate").GetDecimal()));
        Assert.True(await OnProjectAsync(api, cast, aboveId));

        // Below the range, refused: kept, never active.
        var below = await RegisterAsync(api, cast, "بناء رخيص", 400m, "Apprentice");
        await EnsureStatus(below, HttpStatusCode.Created);
        var belowWorker = await WorkerAsync(api, cast.Executive, (await Json(below)).Id());
        await EnsureStatus(await DecideAsync(api, cast.Executive, belowWorker.GetProperty("priceExceptionId").GetInt32(), "reject", cast.Executive), HttpStatusCode.OK);
        Assert.Equal("Rejected", (await WorkerAsync(api, cast.Executive, belowWorker.Id())).GetProperty("status").GetString());
    }

    private static async Task<int> PriceItemAsync(ProjectsApi api, Session executive, string nameEn, string unit, decimal min, decimal max)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/price-items", executive, new
        {
            nameAr = $"صنف {nameEn}", nameEn, classification = "Services", unit, minPrice = min, maxPrice = max, effectiveFrom = "2025-12-01",
        });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).GetProperty("item").Id();
    }

    private static async Task<HttpResponseMessage> LinkTradeAsync(ProjectsApi api, Session executive, int tradeId, int priceItemId)
    {
        var trade = (await Json(await api.SendAsync(HttpMethod.Get, "/api/trades", executive))).GetProperty("items").EnumerateArray().Single(row => row.Id() == tradeId);
        return await api.SendAsync(HttpMethod.Put, $"/api/trades/{tradeId}", executive, new
        {
            code = trade.GetProperty("code").GetString(),
            nameAr = trade.GetProperty("nameAr").GetString(),
            nameEn = trade.GetProperty("nameEn").GetString(),
            defaultDailyRate = trade.GetProperty("defaultDailyRate").GetDecimal(),
            defaultWorkType = trade.GetProperty("defaultWorkType").GetString(),
            isActive = true,
            rowVersion = trade.GetProperty("rowVersion").GetString(),
            priceItemId,
        });
    }

    private static async Task<(string, bool)> CheckAsync(ProjectsApi api, Session session, decimal rate)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/workers/wage-check?tradeId={Mason}&dailyRate={rate}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        var check = await Json(response);
        return (check.GetProperty("result").GetString()!, check.GetProperty("needsApproval").GetBoolean());
    }

    private static Task<HttpResponseMessage> RegisterAsync(ProjectsApi api, Cast cast, string nameAr, decimal rate, string? reason = null) =>
        api.SendAsync(HttpMethod.Post, "/api/workers", cast.Engineer, new
        {
            nameAr, phone = UniquePhone(), tradeId = Mason, dailyRate = rate, projectId = cast.ProjectId, rateJustification = reason,
        });

    private static async Task<JsonElement> WorkerAsync(ProjectsApi api, Session session, int workerId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/workers/{workerId}", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("worker");
    }

    private static object EditBody(JsonElement worker, string status) => new
    {
        nameAr = worker.GetProperty("nameAr").GetString(),
        nameEn = worker.GetProperty("nameEn").GetString(),
        phone = worker.GetProperty("phone").GetString(),
        tradeId = worker.GetProperty("tradeId").GetInt32(),
        status,
        rowVersion = worker.GetProperty("rowVersion").GetString(),
    };

    /// <summary><paramref name="session"/> decides the case, read first by the Executive for its row version.</summary>
    private static async Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int caseId, string action, Session reader)
    {
        var current = await Json(await api.SendAsync(HttpMethod.Get, $"/api/price-exceptions/{caseId}", reader));
        return await api.SendAsync(HttpMethod.Post, $"/api/price-exceptions/{caseId}/{action}", session,
            new { note = "Decided in the test", rowVersion = current.GetProperty("rowVersion").GetString() });
    }

    private static async Task<(HttpStatusCode, string?)> StatusAndCodeAsync(HttpResponseMessage response) =>
        (response.StatusCode, (await Json(response)).TryGetProperty("code", out var code) ? code.GetString() : null);

    /// <summary>Whether the worker is on the project's team (an open assignment).</summary>
    private static async Task<bool> OnProjectAsync(ProjectsApi api, Cast cast, int workerId)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/workers/{workerId}", cast.Executive);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("assignments").EnumerateArray()
            .Any(row => row.GetProperty("projectId").GetInt32() == cast.ProjectId && row.GetProperty("endDate").ValueKind == JsonValueKind.Null);
    }
}
