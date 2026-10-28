using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.HR.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Integration;

/// <summary>
/// Vehicle expense claims as notifications name them (issue 4): "طلب الوقود VX-000003 الخاص بالسائق … للمركبة ن ق ل 7310",
/// the amount for its reviewers and the reviewer's reason ("رفض المحاسب … طلب الوقود … — السبب: …").
/// </summary>
internal sealed class FleetNoticeDetails(FleetDbContext db, IEmployeeDirectory employees) : INoticeDetails
{
    public bool Describes(string entityType) => entityType is nameof(VehicleExpense) or nameof(VehicleExpenseAlert);

    public async Task<IReadOnlyDictionary<string, NoticeDetail>> DescribeAsync(string entityType, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var ids = keys.Select(key => int.TryParse(key, out var id) ? id : 0).Where(id => id > 0).ToList();
        // An alert row's key is the alert's: describe the claim it points to.
        var claimIdByKey = entityType == nameof(VehicleExpenseAlert)
            ? await db.VehicleExpenseAlerts.AsNoTracking().Where(alert => ids.Contains(alert.Id)).ToDictionaryAsync(alert => alert.Id, alert => alert.ExpenseId, cancellationToken)
            : ids.ToDictionary(id => id, id => id);

        var claimIds = claimIdByKey.Values.Distinct().ToList();
        var claims = await db.VehicleExpenses.AsNoTracking().Where(claim => claimIds.Contains(claim.Id))
            .Select(claim => new { claim.Id, claim.Number, claim.Type, claim.Amount, claim.ReviewNote, claim.DriverEmployeeId, claim.Vehicle.Plate })
            .ToDictionaryAsync(claim => claim.Id, cancellationToken);
        var drivers = await employees.FindAsync(claims.Values.Select(claim => claim.DriverEmployeeId).Distinct().ToList(), cancellationToken);

        var details = new Dictionary<string, NoticeDetail>();
        foreach (var (key, claimId) in claimIdByKey)
        {
            if (!claims.TryGetValue(claimId, out var claim))
            {
                continue;
            }

            var driver = drivers.GetValueOrDefault(claim.DriverEmployeeId);
            var (kindAr, kindEn) = claim.Type == VehicleExpenseType.Fuel ? ("طلب الوقود", "the fuel claim") : ("مطالبة مصروف المركبة", "the vehicle expense claim");
            var ofAr = driver is null ? "" : $" الخاص بالسائق {driver.NameAr}";
            var ofEn = driver is null ? "" : $" of driver {driver.NameEn}";
            details[key.ToString()] = new NoticeDetail(
                $"{kindAr} {claim.Number}{ofAr} للمركبة {claim.Plate}", $"{kindEn} {claim.Number}{ofEn} for vehicle {claim.Plate}",
                Amount: claim.Amount, Reason: claim.ReviewNote);
        }

        return details;
    }
}
