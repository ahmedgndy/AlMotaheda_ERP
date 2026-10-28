using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Workforce.Integration;

/// <summary>
/// Labor sheets and weekly settlements as notifications name them (issue 4): the day or the week, the project and, for a
/// settlement waiting for its reviewers, its amount; so three settlements are three different notifications.
/// </summary>
internal sealed class WorkforceNoticeDetails(WorkforceDbContext db, IProjectDirectory projects) : INoticeDetails
{
    public bool Describes(string entityType) => entityType is nameof(SettlementAlert) or nameof(PayrollSettlement) or nameof(SheetAlert) or nameof(DailySheet);

    public async Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var ids = keys.Select(key => int.TryParse(key, out var id) ? id : 0).Where(id => id > 0).ToList();
        var rows = entityType switch
        {
            nameof(SettlementAlert) => await db.SettlementAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id))
                .Select(alert => new Row(alert.Id, alert.Settlement.ProjectId, alert.Settlement.PeriodFrom, alert.Settlement.PeriodTo, alert.Settlement.Amount, alert.Settlement.ReviewNote))
                .ToListAsync(cancellationToken),
            nameof(PayrollSettlement) => await db.PayrollSettlements.AsNoTracking().Where(settlement => ids.Contains(settlement.Id))
                .Select(settlement => new Row(settlement.Id, settlement.ProjectId, settlement.PeriodFrom, settlement.PeriodTo, settlement.Amount, settlement.ReviewNote))
                .ToListAsync(cancellationToken),
            nameof(SheetAlert) => await db.SheetAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id))
                .Select(alert => new Row(alert.Id, alert.Sheet.ProjectId, alert.Sheet.WorkDate, null, null, alert.Sheet.ReviewNote))
                .ToListAsync(cancellationToken),
            _ => await db.DailySheets.AsNoTracking().Where(sheet => ids.Contains(sheet.Id))
                .Select(sheet => new Row(sheet.Id, sheet.ProjectId, sheet.WorkDate, null, null, sheet.ReviewNote))
                .ToListAsync(cancellationToken),
        };
        var names = await projects.FindAsync(rows.Select(row => row.ProjectId).Distinct().ToList(), cancellationToken);

        return rows.ToDictionary(row => row.Key.ToString(), row =>
        {
            var project = names.GetValueOrDefault(row.ProjectId);
            var (subjectAr, subjectEn) = row.To is { } to
                ? ($"تسوية العمالة الأسبوعية من {row.From:yyyy-MM-dd} إلى {to:yyyy-MM-dd}", $"the weekly labor settlement {row.From:yyyy-MM-dd} to {to:yyyy-MM-dd}")
                : ($"كشف فريق يوم {row.From:yyyy-MM-dd}", $"the daily team sheet of {row.From:yyyy-MM-dd}");
            return new NoticeDetail(subjectAr, subjectEn,
                project is null ? null : $"{project.Code} – {project.NameAr}", project is null ? null : $"{project.Code} – {project.NameEn}",
                Amount: row.Amount, Reason: row.ReviewNote);
        });
    }

    private sealed record Row(int Key, int ProjectId, DateOnly From, DateOnly? To, decimal? Amount, string? ReviewNote);
}
