using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Integration;

/// <summary>
/// Subcontract alerts as notifications name them (issue 4): "عقد مقاول الباطن SC-12 مع شركة النور" and its project.
/// No contract value: the review notice goes to people who open the contract for it.
/// </summary>
internal sealed class SubcontractorNoticeDetails(SubcontractorsDbContext db, IProjectDirectory projects) : INoticeDetails
{
    public bool Describes(string entityType) => entityType is nameof(SubcontractAlert);

    public async Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var ids = keys.Select(key => int.TryParse(key, out var id) ? id : 0).Where(id => id > 0).ToList();
        var rows = await db.SubcontractAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id))
            .Join(db.SubContracts, alert => alert.ContractId, contract => contract.Id,
                (alert, contract) => new { alert.Id, contract.ProjectId, contract.ContractNo, contract.Subcontractor.NameAr, contract.Subcontractor.NameEn })
            .ToListAsync(cancellationToken);
        var names = await projects.FindAsync(rows.Select(row => row.ProjectId).Distinct().ToList(), cancellationToken);

        return rows.ToDictionary(row => row.Id.ToString(), row =>
        {
            var project = names.GetValueOrDefault(row.ProjectId);
            var number = row.ContractNo is null ? "" : $" {row.ContractNo}";
            return new NoticeDetail($"عقد مقاول الباطن{number} مع {row.NameAr}", $"the subcontract{number} with {row.NameEn}",
                project is null ? null : $"{project.Code} – {project.NameAr}", project is null ? null : $"{project.Code} – {project.NameEn}");
        });
    }
}
