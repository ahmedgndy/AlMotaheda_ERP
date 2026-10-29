using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Expenses;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Integration;

/// <summary>
/// The Projects records named in notifications (issue 4): site expenses and supplies with their amount (told to their
/// reviewers, who see money), price exceptions, the site engineer of a location alert, daily reports and suppliers.
/// </summary>
internal sealed class ProjectNoticeDetails(ProjectsDbContext db) : INoticeDetails
{
    private static readonly HashSet<string> Types =
    [
        nameof(ProjectExpense), nameof(CostRecordedAlert), nameof(PriceAboveRangeAlert), nameof(PriceExceptionAlert),
        nameof(OutsideSiteAlert), nameof(LocationUnavailableAlert), nameof(LowBatteryAlert), nameof(DailyReport),
    ];

    public bool Describes(string entityType) => Types.Contains(entityType);

    public async Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var ids = keys.Select(key => int.TryParse(key, out var id) ? id : 0).Where(id => id > 0).ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, NoticeDetail>();
        }

        switch (entityType)
        {
            case nameof(ProjectExpense):
                return await ExpensesAsync(ids.ToDictionary(id => id, id => id), cancellationToken);

            case nameof(CostRecordedAlert) or nameof(PriceAboveRangeAlert):
                // An alert row's key is the alert's: describe the expense it points to.
                return await ExpensesAsync(
                    await db.CostAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id)).ToDictionaryAsync(alert => alert.Id, alert => alert.ExpenseId, cancellationToken),
                    cancellationToken);

            case nameof(PriceExceptionAlert):
            {
                var rows = await db.PriceExceptionAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id))
                    .Select(alert => new
                    {
                        alert.Id,
                        ItemAr = alert.Exception.PriceItem.NameAr,
                        ItemEn = alert.Exception.PriceItem.NameEn,
                        alert.Exception.Quantity,
                        alert.Exception.Unit,
                        alert.Exception.UnitPrice,
                        Project = alert.Exception.Project == null ? null : new { alert.Exception.Project.Code, alert.Exception.Project.NameAr, alert.Exception.Project.NameEn },
                    })
                    .ToListAsync(cancellationToken);
                return rows.ToDictionary(row => row.Id.ToString(), row => new NoticeDetail(
                    // No quantity and unit code: an English unit inside the Arabic sentence is reordered by the
                    // bidirectional layout ("(Piece 1)"); the amount says what matters.
                    $"شراء «{row.ItemAr}»", $"\"{row.ItemEn}\"",
                    row.Project is null ? null : $"{row.Project.Code} – {row.Project.NameAr}", row.Project is null ? null : $"{row.Project.Code} – {row.Project.NameEn}",
                    Amount: decimal.Round(row.Quantity * row.UnitPrice, 2)));
            }

            case nameof(OutsideSiteAlert) or nameof(LocationUnavailableAlert) or nameof(LowBatteryAlert):
            {
                var rows = await db.LocationAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id))
                    .Select(alert => new { alert.Id, alert.EngineerUserId, alert.Project.Code, alert.Project.NameAr, alert.Project.NameEn })
                    .ToListAsync(cancellationToken);
                return rows.ToDictionary(row => row.Id.ToString(), row => new NoticeDetail(
                    null, null, $"{row.Code} – {row.NameAr}", $"{row.Code} – {row.NameEn}", PersonUserId: row.EngineerUserId));
            }

            case nameof(DailyReport):
            {
                var rows = await db.DailyReports.AsNoTracking().Where(report => ids.Contains(report.Id))
                    .Select(report => new { report.Id, report.ReportDate, report.Project.Code, report.Project.NameAr, report.Project.NameEn })
                    .ToListAsync(cancellationToken);
                return rows.ToDictionary(row => row.Id.ToString(), row => new NoticeDetail(
                    $"التقرير اليومي ليوم {row.ReportDate:yyyy-MM-dd}", $"the daily report for {row.ReportDate:yyyy-MM-dd}",
                    $"{row.Code} – {row.NameAr}", $"{row.Code} – {row.NameEn}"));
            }

            default:
                return new Dictionary<string, NoticeDetail>();
        }
    }

    /// <summary>"توريد «حديد 12 مم»" with its amount, project and the reviewer's note; by the notification's key.</summary>
    private async Task<IReadOnlyDictionary<string, NoticeDetail>> ExpensesAsync(IReadOnlyDictionary<int, int> expenseIdByKey, CancellationToken cancellationToken)
    {
        var expenseIds = expenseIdByKey.Values.Distinct().ToList();
        var expenses = await db.ProjectExpenses.AsNoTracking().Where(expense => expenseIds.Contains(expense.Id))
            .Select(expense => new
            {
                expense.Id, expense.Kind, expense.ItemName, expense.Description, expense.Amount, expense.ReviewNote, expense.Channel, expense.Category,
                expense.Project.Code, expense.Project.NameAr, expense.Project.NameEn,
            })
            .ToDictionaryAsync(expense => expense.Id, cancellationToken);

        var details = new Dictionary<string, NoticeDetail>();
        foreach (var (key, expenseId) in expenseIdByKey)
        {
            if (!expenses.TryGetValue(expenseId, out var expense))
            {
                continue;
            }

            var supply = expense.Kind == ExpenseKind.Supply;
            var what = (supply ? expense.ItemName : expense.Description) ?? "";
            // A petty expense (مصاريف النثريات) is named as one; anything paid from custody tells its recorder what
            // happened to the amount reserved from their balance.
            var petty = PettyExpenseRules.IsPetty(expense.Kind, expense.Channel, expense.Category);
            var (subjectAr, subjectEn) = supply ? ($"توريد «{what}»", $"the supply \"{what}\"")
                : petty ? ($"مصروف نثريات «{what}»", $"the petty expense \"{what}\"")
                : ($"مصروف «{what}»", $"the expense \"{what}\"");
            details[key.ToString()] = new NoticeDetail(
                subjectAr, subjectEn,
                $"{expense.Code} – {expense.NameAr}", $"{expense.Code} – {expense.NameEn}",
                Amount: expense.Amount, Reason: expense.ReviewNote, PaidFromCustody: expense.Channel == PaymentChannel.Custody);
        }

        return details;
    }
}
