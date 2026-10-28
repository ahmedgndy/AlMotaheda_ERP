using System.Net;
using System.Text.Json;
using AlMotaheda.Modules.Access.Tests.Database;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Tests.Database;
using Microsoft.EntityFrameworkCore;
using static AlMotaheda.Modules.Access.Tests.Database.AccessApi;

namespace AlMotaheda.Modules.Fleet.Tests.Database;

/// <summary>
/// Issue 7: the Executive chooses which of the three fuel photos a claim must carry. The server applies exactly that
/// choice (also to a phone that skips its own checklist), only an active Executive changes it, and each claim keeps the
/// requirements it was sent under.
/// </summary>
public sealed partial class VehicleCustodyTests
{
    [DatabaseFact]
    public async Task The_Executive_chooses_the_required_fuel_photos_and_the_server_enforces_and_keeps_that_choice_per_claim()
    {
        await using var api = await ProjectsApi.StartAsync(database);
        var cast = await VehicleCastAsync(api);
        await Transferred(api, cast, VehicleFunding(cast.AccountantAccount, cast.VehicleId, 5_000m));
        await FuelItemAsync(api, cast, "سولار", "Diesel", 12m, 16m);
        try
        {
            // The default is the rule fuel claims always had: all three photos, on the settings and on the driver's card.
            var settings = await EvidenceSettings(api, cast.Driver);
            Assert.Equal((true, true, true), Required(settings));
            Assert.Equal((true, true, true), Required((await FuelState(api, cast.Driver, cast.VehicleId)).GetProperty("evidence"), card: true));
            var before = await Submitted(api, cast.Driver, await FuelBody(api, cast.Driver, cast.VehicleId, 500m, Read(500m, liters: 40m)));
            Assert.Equal((true, true, true), Required(before.GetProperty("requiredEvidence"), card: true));

            // Nobody else changes it: not the Accountant (who reviews the claims), not the driver; a stale or partial form neither.
            foreach (var other in new[] { cast.Accountant, cast.Manager, cast.Driver })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await PutEvidence(api, other, settings, receipt: false, pump: false, vehicle: false)).StatusCode);
            }

            Assert.Equal((true, true, true), Required(await EvidenceSettings(api, cast.Executive)));
            var partial = await api.SendAsync(HttpMethod.Put, "/api/settings/fuel-evidence", cast.Executive, new { receiptRequired = true, rowVersion = settings.GetProperty("rowVersion").GetString() });
            Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);

            // Receipt only: the driver's card says so at once, and a claim with the receipt alone (the total typed) is accepted.
            var first = settings;
            settings = await Evidence(api, cast, settings, receipt: true, pump: false, vehicle: false);
            Assert.Equal(HttpStatusCode.Conflict, (await PutEvidence(api, cast.Executive, first, true, true, true)).StatusCode);
            Assert.Equal((true, false, false), Required((await FuelState(api, cast.Driver, cast.VehicleId)).GetProperty("evidence"), card: true));
            await Reviewed(api, cast.Accountant, before, "reject", note: "Test: next claim");
            var receiptOnly = await Submitted(api, cast.Driver, await Photos(api, cast, 300m, Typed(), receipt: true));
            Assert.Equal((1, "ManualCorrection"), (receiptOnly.GetProperty("attachments").GetArrayLength(), receiptOnly.GetProperty("amountSource").GetString()));
            Assert.Equal((true, false, false), Required(receiptOnly.GetProperty("requiredEvidence"), card: true));
            await Reviewed(api, cast.Accountant, receiptOnly, "reject", note: "Test: next claim");

            // Missing the required receipt: refused, whatever the phone thinks. A total "read" without the pump photo is refused too.
            Assert.Contains("invoiceAttachmentId", await ErrorsOf(await Post(api, cast, await Photos(api, cast, 300m, Typed(), pump: true, vehicle: true))));
            Assert.Contains("reading.source", await ErrorsOf(await Post(api, cast, await Photos(api, cast, 300m, Read(300m), receipt: true))));

            // Pump display only: missing it is refused; another kind of photo in its place, or an id that was never uploaded, too.
            settings = await Evidence(api, cast, settings, receipt: false, pump: true, vehicle: false);
            Assert.Contains("pumpDisplayAttachmentId", await ErrorsOf(await Post(api, cast, await Photos(api, cast, 300m, Typed(), receipt: true, vehicle: true))));
            var mislabelled = await Photos(api, cast, 300m, Read(300m));
            mislabelled["pumpDisplayAttachmentId"] = await UploadAsync(api, cast.Driver, "Receipt");
            Assert.Equal("evidence_required", await CodeOf(await Post(api, cast, mislabelled)));

            // A failed upload (an id the server never stored) is refused; the retry with the photo uploaded is the same claim, once.
            var retry = await Photos(api, cast, 300m, Read(300m));
            retry["pumpDisplayAttachmentId"] = 999_999;
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(api, cast, retry)).StatusCode);
            retry["pumpDisplayAttachmentId"] = await UploadAsync(api, cast.Driver, "PumpDisplay");
            var pumpOnly = await Submitted(api, cast.Driver, retry);
            Assert.Equal((HttpStatusCode.OK, pumpOnly.Id()), ((await Post(api, cast, retry)).StatusCode, pumpOnly.Id()));
            Assert.Equal((false, true, false), Required(pumpOnly.GetProperty("requiredEvidence"), card: true));
            await Reviewed(api, cast.Accountant, pumpOnly, "reject", note: "Test: next claim");

            // Vehicle beside the pump only.
            settings = await Evidence(api, cast, settings, receipt: false, pump: false, vehicle: true);
            Assert.Contains("vehicleAtPumpAttachmentId", await ErrorsOf(await Post(api, cast, await Photos(api, cast, 250m, Typed(), receipt: true))));
            var vehicleOnly = await Submitted(api, cast.Driver, await Photos(api, cast, 250m, Typed(), vehicle: true));
            await Reviewed(api, cast.Accountant, vehicleOnly, "reject", note: "Test: next claim");

            // None required: the server doesn't put any back; a claim with no photo and a typed total goes to review.
            settings = await Evidence(api, cast, settings, receipt: false, pump: false, vehicle: false);
            var none = await Submitted(api, cast.Driver, await Photos(api, cast, 200m, Typed()));
            Assert.Equal((0, "Submitted"), (none.GetProperty("attachments").GetArrayLength(), none.GetProperty("status").GetString()));

            // All three again: the claims already sent keep what they were sent under; nothing earlier became incomplete.
            await Evidence(api, cast, settings, receipt: true, pump: true, vehicle: true);
            Assert.Equal((false, false, false), Required(await ClaimEvidence(api, cast, none), card: true));
            Assert.Equal((true, true, true), Required(await ClaimEvidence(api, cast, before), card: true));
            var stored = await api.FleetQueryAsync(db => db.VehicleExpenses.Where(row => row.Id == receiptOnly.Id()).Select(row => new { row.ReceiptRequired, row.PumpDisplayRequired, row.VehicleAtPumpRequired }).SingleAsync());
            Assert.Equal((true, false, false), (stored.ReceiptRequired, stored.PumpDisplayRequired, stored.VehicleAtPumpRequired));

            // Every change is in the audit trail, with who made it.
            var updatedBy = await api.FleetQueryAsync(db => db.FuelEvidenceSettings.Select(row => row.UpdatedBy).SingleAsync());
            Assert.Equal(cast.Executive.UserId, updatedBy);
        }
        finally
        {
            // The class shares one database: the next test starts from the default again.
            await api.FleetQueryAsync(async db =>
            {
                var row = await db.FuelEvidenceSettings.SingleAsync();
                (row.ReceiptRequired, row.PumpDisplayRequired, row.VehicleAtPumpRequired) = (true, true, true);
                return await db.SaveChangesAsync();
            });
        }
    }

    private static object Typed() => new { source = "ManualCorrection", engine = "mlkit-latin" };

    /// <summary>A camera fuel claim with only the photos named.</summary>
    private static async Task<Dictionary<string, object?>> Photos(ProjectsApi api, VehicleCast cast, decimal amount, object reading, bool receipt = false, bool pump = false, bool vehicle = false)
    {
        var body = await FuelBody(api, cast.Driver, cast.VehicleId, amount, reading);
        if (!receipt) body.Remove("invoiceAttachmentId");
        if (!pump) body.Remove("pumpDisplayAttachmentId");
        if (!vehicle) body.Remove("vehicleAtPumpAttachmentId");
        return body;
    }

    private static Task<HttpResponseMessage> Post(ProjectsApi api, VehicleCast cast, object body) => api.SendAsync(HttpMethod.Post, "/api/vehicle-expenses", cast.Driver, body);

    private static async Task<List<string>> ErrorsOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await Json(response)).GetProperty("errors").EnumerateObject().Select(error => error.Name).ToList();
    }

    private static async Task<JsonElement> EvidenceSettings(ProjectsApi api, Session session)
    {
        var response = await api.SendAsync(HttpMethod.Get, "/api/settings/fuel-evidence", session);
        await EnsureStatus(response, HttpStatusCode.OK);
        return await Json(response);
    }

    private static Task<HttpResponseMessage> PutEvidence(ProjectsApi api, Session session, JsonElement current, bool receipt, bool pump, bool vehicle) =>
        api.SendAsync(HttpMethod.Put, "/api/settings/fuel-evidence", session,
            new { receiptRequired = receipt, pumpDisplayRequired = pump, vehicleAtPumpRequired = vehicle, rowVersion = current.GetProperty("rowVersion").GetString() });

    private static async Task<JsonElement> Evidence(ProjectsApi api, VehicleCast cast, JsonElement current, bool receipt, bool pump, bool vehicle)
    {
        var response = await PutEvidence(api, cast.Executive, current, receipt, pump, vehicle);
        await EnsureStatus(response, HttpStatusCode.OK);
        var saved = await Json(response);
        Assert.Equal((receipt, pump, vehicle), Required(saved));
        Assert.Equal((receipt, pump, vehicle), Required(await EvidenceSettings(api, cast.Driver)));
        return saved;
    }

    private static async Task<JsonElement> ClaimEvidence(ProjectsApi api, VehicleCast cast, JsonElement claim)
    {
        var response = await api.SendAsync(HttpMethod.Get, $"/api/vehicle-expenses/{claim.Id()}", cast.Accountant);
        await EnsureStatus(response, HttpStatusCode.OK);
        return (await Json(response)).GetProperty("requiredEvidence");
    }

    private static (bool, bool, bool) Required(JsonElement json, bool card = false) => card
        ? (json.GetProperty("receipt").GetBoolean(), json.GetProperty("pumpDisplay").GetBoolean(), json.GetProperty("vehicleAtPump").GetBoolean())
        : (json.GetProperty("receiptRequired").GetBoolean(), json.GetProperty("pumpDisplayRequired").GetBoolean(), json.GetProperty("vehicleAtPumpRequired").GetBoolean());
}
