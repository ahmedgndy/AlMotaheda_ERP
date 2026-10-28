using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Claims;

/// <summary>Which photos a fuel claim must carry: the current setting, or the one a claim was sent under.</summary>
internal sealed record FuelEvidenceRequirements(bool Receipt, bool PumpDisplay, bool VehicleAtPump)
{
    /// <summary>The rule before the setting existed, and the seeded default.</summary>
    public static readonly FuelEvidenceRequirements All = new(true, true, true);

    public static FuelEvidenceRequirements From(FuelEvidenceSettings settings) => new(settings.ReceiptRequired, settings.PumpDisplayRequired, settings.VehicleAtPumpRequired);

    /// <summary>What a fuel claim was sent under; a claim from before the setting carried all three.</summary>
    public static FuelEvidenceRequirements Of(VehicleExpense claim) =>
        new(claim.ReceiptRequired ?? true, claim.PumpDisplayRequired ?? true, claim.VehicleAtPumpRequired ?? true);

    public static async Task<FuelEvidenceRequirements> CurrentAsync(FleetDbContext db, CancellationToken cancellationToken) =>
        await db.FuelEvidenceSettings.AsNoTracking().Select(settings => new FuelEvidenceRequirements(settings.ReceiptRequired, settings.PumpDisplayRequired, settings.VehicleAtPumpRequired))
            .SingleOrDefaultAsync(cancellationToken) ?? All;
}

internal sealed record FuelEvidenceSettingsView(bool ReceiptRequired, bool PumpDisplayRequired, bool VehicleAtPumpRequired, DateTime? UpdatedAt, int? UpdatedBy, string RowVersion)
{
    public static FuelEvidenceSettingsView From(FuelEvidenceSettings settings) => new(
        settings.ReceiptRequired, settings.PumpDisplayRequired, settings.VehicleAtPumpRequired, settings.UpdatedAt, settings.UpdatedBy, RowVersions.Format(settings.RowVersion));
}

/// <summary>
/// <c>GET</c>/<c>PUT /api/settings/fuel-evidence</c> (issue 7): which of the receipt, the pump display and the vehicle
/// beside the pump a driver must photograph before sending a fuel claim. Anyone who makes or sees fuel claims reads it
/// (the driver's checklist); only an active Executive changes it, and the change is in the audit trail. Any
/// combination is allowed, none required included: the server applies exactly what is set.
/// </summary>
internal static class FuelEvidenceEndpoints
{
    internal sealed record Request(bool? ReceiptRequired, bool? PumpDisplayRequired, bool? VehicleAtPumpRequired, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/settings/fuel-evidence", GetAsync)
            .RequireAnyPermission((FleetPermissions.Fuel, PermissionAction.View), (FleetPermissions.Fuel, PermissionAction.Create))
            .WithName("GetFuelEvidenceSettings")
            .WithSummary("Which photos a fuel claim must carry: receipt, pump display, vehicle beside the pump");

        api.MapPut("/settings/fuel-evidence", UpdateAsync)
            .RequireRole(AccessRoles.Executive)
            .WithName("UpdateFuelEvidenceSettings")
            .WithSummary("Choose which photos a fuel claim must carry (Executive, audited). Claims already sent keep the requirements they were sent under");
    }

    internal static async Task<Ok<FuelEvidenceSettingsView>> GetAsync(FleetDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(FuelEvidenceSettingsView.From(await db.FuelEvidenceSettings.AsNoTracking().SingleAsync(cancellationToken)));

    internal static async Task<Results<Ok<FuelEvidenceSettingsView>, ValidationProblem, ProblemHttpResult>> UpdateAsync(
        Request request, HttpContext httpContext, FleetDbContext db, IExecutiveCheck executives, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.ReceiptRequired is null)
        {
            errors.Add("receiptRequired", "receiptRequired is required (true or false).");
        }

        if (request.PumpDisplayRequired is null)
        {
            errors.Add("pumpDisplayRequired", "pumpDisplayRequired is required (true or false).");
        }

        if (request.VehicleAtPumpRequired is null)
        {
            errors.Add("vehicleAtPumpRequired", "vehicleAtPumpRequired is required (true or false).");
        }

        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        // The token's role can be 15 minutes old: the Executive is checked as of now.
        if (!caller.IsExecutive || httpContext.User.GetSessionId() is not { } session || !await executives.IsActiveExecutiveAsync(caller.UserId, session, cancellationToken))
        {
            log.ActionRefused(caller.UserId, "UpdateFuelEvidenceSettings", "not an active Executive");
            return ApiProblem.ForbiddenResult("Only an active Executive can choose which photos a fuel claim must carry.");
        }

        var settings = await db.FuelEvidenceSettings.SingleAsync(cancellationToken);
        settings.ReceiptRequired = request.ReceiptRequired!.Value;
        settings.PumpDisplayRequired = request.PumpDisplayRequired!.Value;
        settings.VehicleAtPumpRequired = request.VehicleAtPumpRequired!.Value;
        settings.UpdatedAt = clock.UtcNow;
        settings.UpdatedBy = caller.UserId;
        db.Entry(settings).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        return TypedResults.Ok(FuelEvidenceSettingsView.From(settings));
    }
}
