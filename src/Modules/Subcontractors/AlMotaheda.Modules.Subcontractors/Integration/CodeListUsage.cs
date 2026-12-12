using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Integration;

/// <summary>Where Subcontractors stores unit and work-type codes, so a used entry is deactivated instead of deleted.</summary>
internal sealed class SubcontractorsCodeListUsage(SubcontractorsDbContext db) : ICodeListUsage
{
    public async Task<bool> UsesUnitAsync(string code, CancellationToken cancellationToken) =>
        await db.ContractItems.AnyAsync(item => item.Unit == code, cancellationToken)
        || await db.ContractAmendmentLines.AnyAsync(line => line.Unit == code, cancellationToken);

    public async Task<bool> UsesWorkTypeAsync(string code, CancellationToken cancellationToken) =>
        await db.ContractItems.AnyAsync(item => item.WorkType == code, cancellationToken)
        || await db.ManpowerSheets.AnyAsync(sheet => sheet.WorkType == code, cancellationToken)
        || await db.ContractAmendmentLines.AnyAsync(line => line.WorkType == code, cancellationToken);
}
