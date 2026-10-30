namespace AlMotaheda.Modules.Projects.Data;

/// <summary>
/// A company the business buys from or rents from: materials, equipment rental, services. One row per supplier,
/// used by every project. A subcontractor is not a supplier: subcontract companies and their contracts live in
/// the Subcontractors module.
/// </summary>
internal sealed class Supplier
{
    public int Id { get; set; }

    public required string NameAr { get; set; }

    /// <summary>Unique, so the same supplier isn't entered twice under one name.</summary>
    public required string NameEn { get; set; }

    public SupplierKind Kind { get; set; } = SupplierKind.Materials;

    public string? Phone { get; set; }
    public string? TaxNumber { get; set; }
    public string? Notes { get; set; }

    /// <summary>What the supplier provides (materials, project items), as the person who registered it wrote it.</summary>
    public string? SuppliedItems { get; set; }

    /// <summary>The project the supplier was registered for, when there is one. The supplier still serves every project.</summary>
    public int? ProjectId { get; set; }
    public Project? Project { get; set; }

    /// <summary>An inactive supplier keeps its history but can't be chosen for new records.</summary>
    public SupplierStatus Status { get; set; } = SupplierStatus.Active;

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }

    /// <summary>The one review of a supplier registered by someone who may not add suppliers directly.</summary>
    public int? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }

    /// <summary>The reviewer's note; required on a rejection.</summary>
    public string? ReviewNote { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>What the supplier mainly provides. Stored by name.</summary>
internal enum SupplierKind
{
    Materials,
    Equipment,
    Services,
    Fuel,
    Other,
}

/// <summary>
/// Only <see cref="Active"/> may be chosen for new records. A supplier registered by an engineer waits in
/// <see cref="PendingReview"/> until one reviewer approves it (Active) or rejects it (Rejected, kept with its reason).
/// </summary>
internal enum SupplierStatus
{
    Active,
    Inactive,
    PendingReview,
    Rejected,
}
