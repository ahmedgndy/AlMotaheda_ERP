using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Suppliers;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Integration;

/// <summary>
/// Procurement's side of the G4 check: joins Procurement's transaction, takes the supplier's invoice lock there (held
/// until Procurement commits) and returns the manual records that already use the number.
/// </summary>
internal sealed class SupplierInvoiceRegister(DbContextOptions<ProjectsDbContext> options) : ISupplierInvoiceRegister
{
    public async Task<SupplierInvoiceCheck> CheckProcurementInvoiceAsync(int supplierId, string invoiceNo, SharedTransaction transaction, CancellationToken cancellationToken)
    {
        if (SupplierInvoiceNumbers.Normalize(invoiceNo) is not { } key)
        {
            return new SupplierInvoiceCheck(false, []);
        }

        await using var joined = await transaction.JoinAsync(options, ProjectsDatabase.Configure, joinedOptions => new ProjectsDbContext(joinedOptions), cancellationToken);
        if (!await SqlAppLock.TryAcquireAsync(joined, SupplierInvoiceNumbers.LockName(supplierId), cancellationToken))
        {
            return SupplierInvoiceCheck.LockTimeout;
        }

        var uses = await SupplierInvoiceDuplicates.ManualUsesAsync(joined, supplierId, key, cancellationToken);
        return new SupplierInvoiceCheck(false, uses
            .Select(row => new ManualInvoiceUse(row.ExpenseId, row.ProjectId, row.InvoiceNo, row.Amount, row.Status.ToString()))
            .ToList());
    }
}
