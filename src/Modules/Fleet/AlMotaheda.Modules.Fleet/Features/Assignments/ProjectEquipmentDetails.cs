using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Assignments;

/// <summary>
/// Fills what the project's equipment list shows next to each stay: the work item with its names, the derived state
/// (<see cref="ProjectEquipmentStates"/>) and the stay's newest rental agreement. One query per kind, never per row.
/// </summary>
internal static class ProjectEquipmentDetails
{
    public static async Task<IReadOnlyList<EquipmentAssignmentView>> FillAsync(
        FleetDbContext db,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        int projectId,
        IReadOnlyList<EquipmentAssignmentView> views,
        bool seesMoney,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        if (views.Count == 0)
        {
            return views;
        }

        var agreements = await RentalAgreementQueries.NewestOfStays(db, projectId, views.Select(view => view.Id).ToArray()).ToListAsync(cancellationToken);
        var summaries = await RentalAgreementViews.SummariesAsync(db, suppliers, projectId, agreements, null, seesMoney, today, cancellationToken);
        var byStay = agreements.ToDictionary(agreement => agreement.AssignmentId);

        var itemIds = views.Where(view => view.ProjectItemId is not null).Select(view => view.ProjectItemId!.Value).Distinct().ToList();
        var items = itemIds.Count == 0 ? new Dictionary<int, ProjectItemRef>() : await projectItems.FindAsync(projectId, itemIds, cancellationToken);

        return views.Select(view =>
        {
            var machine = Enum.Parse<EquipmentStatus>(view.EquipmentStatus);
            byStay.TryGetValue(view.Id, out var agreement);
            var summary = agreement is null ? null : summaries[agreement.Id];
            ProjectItemView? item = view.ProjectItemId is { } itemId && items.TryGetValue(itemId, out var found)
                ? new ProjectItemView(found.Id, found.NameAr, found.NameEn, found.IsActive, found.ParentItemId)
                : null;

            return view with
            {
                ProjectItem = item,
                State = ProjectEquipmentStates.Of(machine, view.IsCurrent, agreement?.Terms, today),
                Rental = summary is null ? null : summary with { State = ProjectEquipmentStates.Of(machine, view.IsCurrent, agreement!.Terms, today) },
            };
        }).ToList();
    }
}
