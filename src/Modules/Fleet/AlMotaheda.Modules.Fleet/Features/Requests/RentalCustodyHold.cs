using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AlMotaheda.Modules.Fleet.Features.Requests;

/// <summary>
/// A rental paid from the requester's project custody (<see cref="RequestFunding.Custody"/>), through the one custody
/// ledger (<see cref="ICustodyLedger"/>, source <see cref="CustodySourceTypes.EquipmentRental"/>, the request's id):
/// its total is held (Pending: the available balance drops, shown as reserved) when the Executive approves, released if
/// the request is cancelled before it starts, final (Posted) when the machine is returned. A rejected request held
/// nothing. The ledger keys on the request, so the same rental never takes money twice.
/// </summary>
internal static class RentalCustodyHold
{
    public static bool Applies(EquipmentRequest request) =>
        request.Kind == EquipmentRequestKind.Rental && request.Funding == RequestFunding.Custody && request.EstimatedAmount is > 0;

    private static ICustodyLedger Ledger(HttpContext httpContext) => httpContext.RequestServices.GetRequiredService<ICustodyLedger>();

    public static Task<bool> CanHoldAsync(HttpContext httpContext, int projectId, int userId, CancellationToken cancellationToken) =>
        Ledger(httpContext).CanHoldAsync(projectId, userId, cancellationToken);

    /// <summary>Held in the caller's transaction; a custody refusal (policy Block, busy) is thrown as <see cref="CustodyRefusedException"/>.</summary>
    public static Task HoldAsync(HttpContext httpContext, FleetDbContext db, EquipmentRequest request, DateOnly on, int actorUserId, CancellationToken cancellationToken) =>
        Ledger(httpContext).HoldAsync(
            new CustodyOutflow(request.ProjectId, request.RequestedBy, request.EstimatedAmount!.Value, on, CustodySourceTypes.EquipmentRental, request.Id,
                "Cash", request.Number, actorUserId),
            SharedTransaction.Of(db),
            cancellationToken);

    public static Task ReleaseAsync(HttpContext httpContext, FleetDbContext db, EquipmentRequest request, CancellationToken cancellationToken) =>
        Ledger(httpContext).ReleaseAsync(CustodySourceTypes.EquipmentRental, request.Id, SharedTransaction.Of(db), cancellationToken);

    public static Task PostAsync(HttpContext httpContext, FleetDbContext db, EquipmentRequest request, CancellationToken cancellationToken) =>
        Ledger(httpContext).PostAsync(CustodySourceTypes.EquipmentRental, request.Id, SharedTransaction.Of(db), cancellationToken);
}
