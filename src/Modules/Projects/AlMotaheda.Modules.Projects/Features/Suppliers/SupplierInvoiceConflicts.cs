using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>One use of a supplier invoice number: a manual record or a Procurement invoice.</summary>
internal sealed record InvoiceUseView(string Origin, int Id, string? Number, int ProjectId, string InvoiceNo, decimal Amount, string Status);

/// <summary>A supplier invoice number used by more than one obligation (G4). <paramref name="HiddenUses"/> are on projects the caller can't see.</summary>
internal sealed record InvoiceConflictView(int SupplierId, string SupplierNameAr, string SupplierNameEn, string InvoiceKey, IReadOnlyList<InvoiceUseView> Uses, int HiddenUses);

/// <summary>
/// G4: the duplicates recorded before the check existed, for controlled resolution (reject or void the manual record,
/// or return the Procurement invoice, through their own screens). Read-only: nothing is merged, deleted or rewritten.
/// A conflict is one number used by a Procurement invoice and manual records, by two Procurement invoices written
/// differently, or by manual records of two projects.
/// </summary>
internal static class SupplierInvoiceConflicts
{
    public const string Manual = "ManualRecord";
    public const string Procurement = "ProcurementInvoice";

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/suppliers/invoice-conflicts", HandleAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.SeeMoney)
            .WithName("ListSupplierInvoiceConflicts")
            .WithSummary("Supplier invoice numbers recorded more than once (manual records and Procurement invoices), on the projects you can see");

    internal static async Task<Results<Ok<IReadOnlyList<InvoiceConflictView>>, ProblemHttpResult>> HandleAsync(
        HttpContext httpContext, ProjectsDbContext db, IVisibleProjects visibleProjects, ISupplierOrders orders, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is null)
        {
            return ApiProblem.ForbiddenResult();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var manual = await SupplierInvoiceDuplicates.ManualRecords(db, null).ToListAsync(cancellationToken);
        var invoices = await orders.ActiveInvoicesAsync(null, cancellationToken);

        var uses = manual
            .Select(row => (row.SupplierId, Key: SupplierInvoiceNumbers.Normalize(row.InvoiceNo),
                Use: new InvoiceUseView(Manual, row.ExpenseId, null, row.ProjectId, row.InvoiceNo, row.Amount, row.Status.ToString())))
            .Concat(invoices.Select(invoice => (invoice.SupplierId, Key: SupplierInvoiceNumbers.Normalize(invoice.InvoiceNo),
                Use: new InvoiceUseView(Procurement, invoice.InvoiceId, invoice.Number, invoice.ProjectId, invoice.InvoiceNo, invoice.Total, invoice.Status))))
            .Where(entry => entry.Key is not null)
            .GroupBy(entry => (entry.SupplierId, entry.Key!))
            .Where(group => IsConflict(group.Select(entry => entry.Use).ToList()))
            .ToList();

        var supplierIds = uses.Select(group => group.Key.SupplierId).Distinct().ToList();
        var suppliers = await db.Suppliers.AsNoTracking().Where(supplier => supplierIds.Contains(supplier.Id))
            .ToDictionaryAsync(supplier => supplier.Id, supplier => (supplier.NameAr, supplier.NameEn), cancellationToken);

        IReadOnlyList<InvoiceConflictView> views = uses
            .Select(group =>
            {
                var all = group.Select(entry => entry.Use).ToList();
                var shown = all.Where(use => visible is null || visible.Contains(use.ProjectId)).OrderBy(use => use.ProjectId).ThenBy(use => use.Origin).ThenBy(use => use.Id).ToList();
                var (nameAr, nameEn) = suppliers.GetValueOrDefault(group.Key.SupplierId, ("", ""));
                return new InvoiceConflictView(group.Key.SupplierId, nameAr, nameEn, group.Key.Item2, shown, all.Count - shown.Count);
            })
            .Where(view => view.Uses.Count > 0)
            .OrderBy(view => view.SupplierId).ThenBy(view => view.InvoiceKey)
            .ToList();
        return TypedResults.Ok(views);
    }

    /// <summary>Manual records of one project alone are lines of one invoice; anything else sharing the number is a duplicate.</summary>
    internal static bool IsConflict(IReadOnlyList<InvoiceUseView> uses)
    {
        var procurement = uses.Count(use => use.Origin == Procurement);
        var manualProjects = uses.Where(use => use.Origin == Manual).Select(use => use.ProjectId).Distinct().Count();
        return procurement > 1 || (procurement == 1 && manualProjects > 0) || manualProjects > 1;
    }
}
