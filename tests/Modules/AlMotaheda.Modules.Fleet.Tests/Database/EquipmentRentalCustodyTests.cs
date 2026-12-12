using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// A rental the engineer asks for: the server computes rate × quantity (EGP 100 a day for 10 days = 1,000), only the
/// Executive Manager decides it, and a rental paid from the engineer's custody holds its total there when approved —
/// once, released if cancelled before it starts, final when the machine is returned; a rejection holds nothing.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EquipmentRentalCustodyTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
    private static string Day(int offset) => Today.AddDays(offset).ToString("yyyy-MM-dd");
    private static string Requests(int projectId) => $"/api/projects/{projectId}/equipment-requests";

    private static Dictionary<string, object?> Rental(int lessor, int projectItemId, string basis, decimal rate, decimal quantity, string funding, int startOffset = 0) => new()
    {
        ["idempotencyKey"] = Guid.NewGuid(),
        ["kind"] = "Rental",
        ["nameAr"] = "خلاطة خرسانة",
        ["nameEn"] = "Concrete mixer",
        ["category"] = "Medium",
        ["typeName"] = "Concrete mixer",
        ["serialNo"] = $"SN-MX-{Guid.NewGuid():N}"[..20],
        ["projectItemId"] = projectItemId,
        ["supplierId"] = lessor,
        ["rateBasis"] = basis,
        ["rate"] = rate,
        ["agreedQuantity"] = quantity,
        ["startDate"] = Day(startOffset),
        ["expectedEndDate"] = Day(startOffset + 10),
        ["estimatedFuelCost"] = 250m,
        ["funding"] = funding,
    };

    private static async Task<JsonElement> SubmittedAsync(ProjectsApi api, Session session, int projectId, object body)
    {
        var response = await api.SendAsync(HttpMethod.Post, Requests(projectId), session, body);
        await EnsureStatus(response, HttpStatusCode.Created);
        return await Json(response);
    }

    /// <summary>A rented machine new to the register gets its asset number from the approver.</summary>
    private static Task<HttpResponseMessage> DecideAsync(ProjectsApi api, Session session, int projectId, JsonElement request, string action, string? note = null) =>
        api.SendAsync(HttpMethod.Post, $"{Requests(projectId)}/{request.Id()}/{action}", session,
            new { note, assetNo = action == "approve" ? $"RM-{request.Id()}-{Guid.NewGuid():N}"[..12] : null, rowVersion = request.GetProperty("rowVersion").GetString() });

    private static async Task<int> ItemAsync(ProjectsApi api, Session session, int projectId)
    {
        var response = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/items", session,
            new { nameAr = "الخرسانة المسلحة", nameEn = "Reinforced concrete", category = "Concrete", unit = "M3" });
        await EnsureStatus(response, HttpStatusCode.Created);
        return (await Json(response)).Id();
    }

    /// <summary>Cash into the holder's project custody, asked by the holder and paid by the Executive (S13: a hold needs it).</summary>
    private static async Task FundAsync(ProjectsApi api, Session asker, Session confirmer, int projectId, decimal amount)
    {
        var asked = await api.SendAsync(HttpMethod.Post, $"/api/projects/{projectId}/custody/fundings", asker, new
        {
            amount,
            method = "Cash",
            requestedDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            idempotencyKey = Guid.NewGuid().ToString(),
        });
        await EnsureStatus(asked, HttpStatusCode.Created);
        await api.SettleAsync(confirmer, await Json(asked));
    }

    private static async Task<decimal> CustodyAsync(ProjectsApi api, int projectId, int holderUserId)
    {
        await using var scope = api.Access.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICustodyLedger>().BalanceAsync(projectId, holderUserId, CancellationToken.None);
    }

    [DatabaseFact]
    public async Task The_server_computes_the_rental_total_and_refuses_bad_terms()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var item = await ItemAsync(api, cast.Manager, cast.ProjectA);
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Mixer Rentals");

        var daily = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Day", 100m, 10m, "Credit"));
        Assert.Equal(("Submitted", 1_000m, 1_250m), (daily.GetProperty("status").GetString(), daily.GetProperty("estimatedAmount").GetDecimal(), daily.GetProperty("estimatedTotal").GetDecimal()));
        var hourly = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Hour", 50m, 8m, "Credit", startOffset: 20));
        Assert.Equal(400m, hourly.GetProperty("estimatedAmount").GetDecimal());

        // A total sent by the client is not the server's: it is computed again (and unknown fields change nothing).
        var forged = Rental(lessor, item, "Day", 100m, 10m, "Credit", startOffset: 40);
        forged["estimatedAmount"] = 1m;
        Assert.Equal(1_000m, (await SubmittedAsync(api, cast.Engineer, cast.ProjectA, forged)).GetProperty("estimatedAmount").GetDecimal());

        foreach (var (rate, quantity) in new[] { (0m, 10m), (-5m, 10m), (100m, 0m), (100m, -1m) })
        {
            var refused = await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer, Rental(lessor, item, "Day", rate, quantity, "Credit", startOffset: 60));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            Rental(lessor, item, "Week", 100m, 10m, "Credit", startOffset: 60))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.SendAsync(HttpMethod.Post, Requests(cast.ProjectA), cast.Engineer,
            Rental(lessor, item, "Day", 100m, 10m, "Treasury", startOffset: 60))).StatusCode);
    }

    [DatabaseFact]
    public async Task Only_the_executive_decides_and_a_custody_rental_holds_its_total_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var item = await ItemAsync(api, cast.Manager, cast.ProjectA);
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Mixer Rentals");
        await FundAsync(api, cast.Engineer, cast.Executive, cast.ProjectA, 10_000m); // S13: a custody hold needs the cash first
        var before = await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId);

        var request = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Day", 100m, 10m, "Custody"));
        Assert.Equal("Custody", request.GetProperty("funding").GetString());
        Assert.Equal(before, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId)); // asking holds nothing

        // The Executive sees it in the queue; nobody else decides it, the engineer least of all.
        var queue = await Json(await api.SendAsync(HttpMethod.Get, "/api/equipment-requests", cast.Executive));
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), row => row.Id() == request.Id());
        foreach (var other in new[] { cast.Engineer, cast.Manager, cast.Accountant })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(api, other, cast.ProjectA, request, "approve")).StatusCode);
        }

        var approved = await DecideAsync(api, cast.Executive, cast.ProjectA, request, "approve");
        await EnsureStatus(approved, HttpStatusCode.OK);
        var started = await Json(approved);
        Assert.Equal("Started", started.GetProperty("status").GetString());
        Assert.Equal(before - 1_000m, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));

        // Decided once: a second approval holds nothing more.
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(api, cast.Executive, cast.ProjectA, started, "approve")).StatusCode);
        Assert.Equal(before - 1_000m, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));
        Assert.Equal(1, await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()));

        // Returned: the hold becomes final, still once.
        var agreementId = started.GetProperty("result").GetProperty("agreementId").GetInt32();
        var agreement = await Json(await api.SendAsync(HttpMethod.Get, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}", cast.Executive));
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"/api/projects/{cast.ProjectA}/equipment-rentals/{agreementId}/return", cast.Executive,
            new { actualReturnDate = Day(0), condition = "Good", rowVersion = agreement.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        Assert.Equal(before - 1_000m, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));
    }

    [DatabaseFact]
    public async Task A_rejection_holds_nothing_and_cancelling_an_approved_rental_gives_the_hold_back_once()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await api.CastAsync();
        var item = await ItemAsync(api, cast.Manager, cast.ProjectA);
        var lessor = await api.CreateSupplierAsync(cast.Executive, "Mixer Rentals");
        await FundAsync(api, cast.Engineer, cast.Executive, cast.ProjectA, 10_000m); // S13: a custody hold needs the cash first
        var before = await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId);

        var rejected = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Day", 100m, 10m, "Custody"));
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(api, cast.Executive, cast.ProjectA, rejected, "reject")).StatusCode); // a reason is required
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectA, rejected, "reject", "Too expensive"), HttpStatusCode.OK);
        Assert.Equal(before, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));
        Assert.Equal(0, await api.FleetQueryAsync(db => db.EquipmentRentalAgreements.CountAsync()));

        // Approved for next week: held now; cancelled before it starts: given back.
        var later = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Day", 100m, 10m, "Custody", startOffset: 7));
        var approved = await Json(await DecideAsync(api, cast.Executive, cast.ProjectA, later, "approve"));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(before - 1_000m, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));
        await EnsureStatus(await api.SendAsync(HttpMethod.Post, $"{Requests(cast.ProjectA)}/{later.Id()}/cancel", cast.Engineer,
            new { note = "Not needed", rowVersion = approved.GetProperty("rowVersion").GetString() }), HttpStatusCode.OK);
        Assert.Equal(before, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));

        // A credit rental never touches the custody.
        var credit = await SubmittedAsync(api, cast.Engineer, cast.ProjectA, Rental(lessor, item, "Day", 100m, 10m, "Credit", startOffset: 30));
        await EnsureStatus(await DecideAsync(api, cast.Executive, cast.ProjectA, credit, "approve"), HttpStatusCode.OK);
        Assert.Equal(before, await CustodyAsync(api, cast.ProjectA, cast.Engineer.UserId));
    }
}
