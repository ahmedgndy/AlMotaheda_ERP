using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Workforce.Integration;

/// <summary>Where Workforce stores work-type codes, so a used one is deactivated instead of deleted.</summary>
internal sealed class WorkforceCodeListUsage(WorkforceDbContext db) : ICodeListUsage
{
    public Task<bool> UsesUnitAsync(string code, CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task<bool> UsesWorkTypeAsync(string code, CancellationToken cancellationToken) =>
        await db.Trades.AnyAsync(trade => trade.DefaultWorkType == code, cancellationToken)
        || await db.AttendanceLines.AnyAsync(line => line.WorkType == code, cancellationToken);
}
