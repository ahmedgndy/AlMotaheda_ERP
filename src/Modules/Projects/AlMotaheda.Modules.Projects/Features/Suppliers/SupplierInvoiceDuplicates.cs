using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>A manual record (recorded by hand, not posted from a Procurement invoice) that carries a supplier invoice number.</summary>
internal sealed record ManualInvoiceRow(int ExpenseId, int ProjectId, int SupplierId, string InvoiceNo, decimal Amount, ExpenseStatus Status);

/// <summary>
/// G4: one supplier invoice is one obligation. A supplier's invoice number (compared through
/// <see cref="SupplierInvoiceNumbers.Normalize"/>) belongs to one Procurement invoice or to the manual records of one
/// project, never both and never two projects. Checked under the supplier's invoice lock, so two saves at the same
/// moment can't both pass. Existing duplicates are never changed here; <see cref="SupplierInvoiceConflicts"/> lists them.
/// </summary>
internal static class SupplierInvoiceDuplicates
{
    /// <summary>Manual records with a supplier and an invoice number that still count (rejected ones don't).</summary>
    public static IQueryable<ManualInvoiceRow> ManualRecords(ProjectsDbContext db, int? supplierId)
    {
        var records = db.ProjectExpenses.AsNoTracking().Where(expense =>
            expense.SupplierId != null
            && expense.InvoiceNo != null
            && expense.Status != ExpenseStatus.Rejected
            && (expense.SourceType == null || expense.SourceType != PostedRecordSources.SupplierInvoiceLine));
        if (supplierId is { } supplier)
        {
            records = records.Where(expense => expense.SupplierId == supplier);
        }

        return records.Select(expense => new ManualInvoiceRow(expense.Id, expense.ProjectId, expense.SupplierId!.Value, expense.InvoiceNo!, expense.Amount, expense.Status));
    }

    /// <summary>The manual records of the supplier that use this invoice number.</summary>
    public static async Task<List<ManualInvoiceRow>> ManualUsesAsync(ProjectsDbContext db, int supplierId, string key, CancellationToken cancellationToken)
    {
        var rows = await ManualRecords(db, supplierId).ToListAsync(cancellationToken);
        return rows.Where(row => SupplierInvoiceNumbers.Normalize(row.InvoiceNo) == key).ToList();
    }

    /// <summary>
    /// For a manual record about to be saved with <paramref name="supplierId"/> and <paramref name="invoiceNo"/>, in
    /// the caller's open transaction: takes the supplier's invoice lock, then refuses when the number is already a
    /// Procurement invoice, or is used by manual records of another project. Records of the same project with the
    /// same number are lines of one invoice and are allowed. Null when the record may be saved.
    /// </summary>
    public static async Task<ProblemHttpResult?> CheckManualAsync(
        ProjectsDbContext db, ISupplierOrders orders, int projectId, int? supplierId, string? invoiceNo, int? expenseId, CancellationToken cancellationToken)
    {
        if (supplierId is not { } supplier || SupplierInvoiceNumbers.Normalize(invoiceNo) is not { } key)
        {
            return null;
        }

        if (!await SqlAppLock.TryAcquireAsync(db, SupplierInvoiceNumbers.LockName(supplier), cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var procurement = (await orders.ActiveInvoicesAsync(supplier, cancellationToken))
            .FirstOrDefault(invoice => SupplierInvoiceNumbers.Normalize(invoice.InvoiceNo) == key);
        if (procurement is not null)
        {
            return CoreProblems.InvoiceAlreadyRecorded(
                $"Invoice {invoiceNo} of this supplier is already recorded in Procurement as {procurement.Number} (project {procurement.ProjectId}). One invoice is one debt: pay it from there.");
        }

        var elsewhere = (await ManualUsesAsync(db, supplier, key, cancellationToken))
            .FirstOrDefault(row => row.ProjectId != projectId && row.ExpenseId != expenseId);
        if (elsewhere is not null)
        {
            return CoreProblems.InvoiceAlreadyRecorded(
                $"Invoice {invoiceNo} of this supplier is already recorded on project {elsewhere.ProjectId} (record {elsewhere.ExpenseId}). One invoice belongs to one project.");
        }

        return null;
    }
}
