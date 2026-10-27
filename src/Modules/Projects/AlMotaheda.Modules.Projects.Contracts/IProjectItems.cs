namespace AlMotaheda.Modules.Projects.Contracts;

/// <summary>
/// Looks up project items ("بنود") for modules that link their records to them. Implemented by Projects.
/// </summary>
public interface IProjectItems
{
    /// <summary>
    /// The items of <paramref name="projectId"/> among <paramref name="itemIds"/>, in one query. Ids that don't
    /// exist or belong to another project are left out, so a record can never be linked across projects.
    /// </summary>
    Task<IReadOnlyDictionary<int, ProjectItemRef>> FindAsync(
        int projectId, IReadOnlyCollection<int> itemIds, CancellationToken cancellationToken);
}

/// <param name="IsActive">New records can only be linked to an active item.</param>
/// <param name="ParentItemId">
/// The main item this is a sub-item of, or <c>null</c> for a main item. A record may be linked to either: labor is
/// often recorded on the main item, a purchase on the sub-item it is for.
/// </param>
public sealed record ProjectItemRef(int Id, int ProjectId, string NameAr, string NameEn, bool IsActive, int? ParentItemId = null);

/// <summary>Looks up suppliers (a company-wide list owned by Projects) for modules that record supplier costs.</summary>
public interface ISupplierDirectory
{
    /// <summary>The suppliers with these ids, in one query. Unknown ids are left out.</summary>
    Task<IReadOnlyDictionary<int, SupplierRef>> FindAsync(IReadOnlyCollection<int> supplierIds, CancellationToken cancellationToken);
}

/// <param name="CostsInSiteEquipment">
/// A Fuel or Equipment supplier: its costs are recorded only in site equipment (Fleet), so no other module may turn
/// a purchase from it into project cost (decision F3: the same cost in two modules would be counted twice).
/// </param>
public sealed record SupplierRef(int Id, string NameAr, string NameEn, bool IsActive, bool CostsInSiteEquipment = false);
