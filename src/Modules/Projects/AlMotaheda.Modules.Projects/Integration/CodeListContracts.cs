using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Integration;

/// <summary>
/// The managed unit list (Price Control's units) and kinds of work (item categories), read at most once per request.
/// Every code is accepted, active or not, so editing an older record never fails because its entry was deactivated.
/// </summary>
internal sealed class CodeListsContract(ProjectsDbContext db) : ICodeLists
{
    public Task<CodeListSnapshot> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new CodeListSnapshot(Load));

    // Validators are synchronous; this small read runs at most once per request, only for a code that is not built in.
    private (IReadOnlyList<string> Units, IReadOnlyList<string> WorkTypes) Load() => (
        db.PriceUnits.AsNoTracking().OrderBy(unit => unit.SortOrder).ThenBy(unit => unit.Id).Select(unit => unit.Code).ToList(),
        db.WorkCategories.AsNoTracking().OrderBy(category => category.SortOrder).ThenBy(category => category.Id).Select(category => category.Code).ToList());
}

/// <summary>Where the Projects module stores unit and work-type codes.</summary>
internal sealed class ProjectsCodeListUsage(ProjectsDbContext db) : ICodeListUsage
{
    public async Task<bool> UsesUnitAsync(string code, CancellationToken cancellationToken) =>
        await db.ProjectItems.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.CatalogItems.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.BudgetLines.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.DailyReportLines.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.DailyReportMaterials.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.ProjectExpenses.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.SupplyAgreements.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.PriceItems.AnyAsync(row => row.Unit == code, cancellationToken)
        || await db.PriceExceptions.AnyAsync(row => row.Unit == code, cancellationToken);

    public async Task<bool> UsesWorkTypeAsync(string code, CancellationToken cancellationToken) =>
        await db.ProjectItems.AnyAsync(row => row.Category == code, cancellationToken)
        || await db.DailyReportLines.AnyAsync(row => row.WorkType == code, cancellationToken);
}
