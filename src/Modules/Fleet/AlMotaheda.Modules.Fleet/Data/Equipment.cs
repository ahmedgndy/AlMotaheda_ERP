namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// One machine or tool in the company's permanent register. There is one row per machine for its whole life: it
/// moves between projects through <see cref="EquipmentAssignment"/> rows and is never copied per project.
/// </summary>
/// <remarks>
/// Where the machine is today is not stored here: it is the assignment without an end date. Rental terms live in
/// <see cref="EquipmentRental"/>, over time, so a change of rate never changes a cost already recorded.
/// </remarks>
internal sealed class Equipment
{
    public int Id { get; set; }

    /// <summary>The company's asset number, upper-case and unique, for example <c>EX-104</c>.</summary>
    public string AssetNo { get; set; } = "";

    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";

    public EquipmentCategory Category { get; set; }

    /// <summary>Free text, for example "Excavator" or "Generator".</summary>
    public string TypeName { get; set; } = "";

    /// <summary>Serial or plate number.</summary>
    public string? SerialNo { get; set; }

    public EquipmentOwnership Ownership { get; set; }

    public EquipmentCondition Condition { get; set; }

    /// <summary>Only a machine <see cref="EquipmentStatus.InService"/> can be sent to a project.</summary>
    public EquipmentStatus Status { get; set; } = EquipmentStatus.InService;

    public string? Notes { get; set; }

    /// <summary>A rented machine's owner (<see cref="EquipmentOwner"/>). Empty for company machines.</summary>
    public int? OwnerId { get; set; }

    public string? Description { get; set; }

    /// <summary>The pricing method a new agreement for this machine proposes (the agreement decides).</summary>
    public Features.OwnerAccounts.PricingMethod? DefaultPricingMethod { get; set; }

    /// <summary>The rate a new agreement proposes, in <see cref="DefaultPricingMethod"/>'s unit.</summary>
    public decimal? DefaultRate { get; set; }

    /// <summary>Whether fuel is usually included in this machine's rate (a default for the agreement).</summary>
    public bool? FuelIncludedByDefault { get; set; }

    /// <summary>
    /// A controlled generic record ("water tanker — any") for machines that have no exact identity: it may be on several
    /// projects at once, each stay and agreement its own. An identified machine is on one project at a time.
    /// </summary>
    public bool IsGeneric { get; set; }

    /// <summary>
    /// Stage 1 of the rented-equipment review (owner request, 2026-12-14): a rented machine registered by anyone but an
    /// active Executive waits for an equipment approver who is not its submitter. Until Approved it is not offered to
    /// other agreements and none of its money can be approved. Company machines and older rows are Approved.
    /// </summary>
    public StageStatus RegistrationStatus { get; set; } = StageStatus.Approved;

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>The prototype's equipment categories. Stored by name.</summary>
internal enum EquipmentCategory
{
    Tools,
    Medium,
    Heavy,
    Survey,
    Safety,

    /// <summary>A road vehicle: the register row of a <see cref="Vehicle"/> (plate, odometer, driver, custody, GPS).</summary>
    Vehicle,
}

internal enum EquipmentOwnership
{
    Owned,

    /// <summary>Rented from a lessor; the terms are in <see cref="EquipmentRental"/>.</summary>
    Rented,
}

internal enum EquipmentCondition
{
    New,
    Good,
    Used,
    Damaged,
}

internal enum EquipmentStatus
{
    /// <summary>Usable: on a project or available for one.</summary>
    InService,

    UnderMaintenance,
    Lost,
    Retired,
}

/// <summary>
/// The rental terms of a rented machine from one lessor, from a start date until the next terms start. One open row
/// (no end date) per machine at most. Terms are history: new terms close the open ones, nothing is overwritten.
/// </summary>
/// <remarks>The rate here is a reference for the cost form. A cost copies its own rate, so changing terms later
/// never changes a recorded cost.</remarks>
internal sealed class EquipmentRental
{
    public int Id { get; set; }

    public int EquipmentId { get; set; }
    public Equipment Equipment { get; set; } = null!;

    /// <summary>The lessor: a supplier of the Projects module (<c>projects.Supplier</c>). Read through <c>ISupplierDirectory</c>.</summary>
    public int SupplierId { get; set; }

    public RateBasis RateBasis { get; set; }

    public decimal Rate { get; set; }

    public DateOnly StartDate { get; set; }

    /// <summary>Empty while these are the current terms.</summary>
    public DateOnly? EndDate { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; }
    public int CreatedBy { get; set; }
}

/// <summary>What a rental rate is per. Stored by name.</summary>
internal enum RateBasis
{
    Day,
    Month,
    Hour,
}
