using AlMotaheda.Modules.Finance.Data;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Finance.Integration;

/// <summary>Which payment requests are on a project, so the Archive links a proof of payment only to its own project's request.</summary>
internal sealed class FinanceRecordOwnership(FinanceDbContext db) : IProjectRecordOwnership
{
    public IReadOnlyCollection<string> Kinds { get; } = [ProjectRecordKinds.PaymentRequest];

    public async Task<IReadOnlySet<int>> FindOnProjectAsync(int projectId, string kind, IReadOnlyCollection<int> ids, CancellationToken cancellationToken) =>
        kind != ProjectRecordKinds.PaymentRequest || ids.Count == 0
            ? new HashSet<int>()
            : (await db.PaymentRequests.AsNoTracking()
                .Where(request => request.ProjectId == projectId && ids.Contains(request.Id))
                .Select(request => request.Id)
                .ToListAsync(cancellationToken)).ToHashSet();
}
