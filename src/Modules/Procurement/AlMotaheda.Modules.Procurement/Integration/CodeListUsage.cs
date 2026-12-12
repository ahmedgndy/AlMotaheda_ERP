using AlMotaheda.Modules.Procurement.Data;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Procurement.Integration;

/// <summary>Where Procurement stores unit codes, so a used unit is deactivated instead of deleted.</summary>
internal sealed class ProcurementCodeListUsage(ProcurementDbContext db) : ICodeListUsage
{
    public async Task<bool> UsesUnitAsync(string code, CancellationToken cancellationToken) =>
        await db.RequisitionLines.AnyAsync(line => line.Unit == code, cancellationToken)
        || await db.PurchaseOrderLines.AnyAsync(line => line.Unit == code, cancellationToken);

    public Task<bool> UsesWorkTypeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(false);
}
