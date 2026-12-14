using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// The Fleet module's tables, all in the <c>fleet</c> schema. No other module reads them: other modules ask
/// through contracts.
/// </summary>
internal sealed class FleetDbContext(DbContextOptions<FleetDbContext> options) : DbContext(options)
{
    public const string Schema = "fleet";

    /// <summary>The module keeps its own migration history, so each module's migrations stay independent.</summary>
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    /// <summary>The company's equipment register: one row per machine for its whole life.</summary>
    public DbSet<Equipment> Equipment => Set<Equipment>();

    public DbSet<EquipmentRental> EquipmentRentals => Set<EquipmentRental>();

    public DbSet<EquipmentAssignment> EquipmentAssignments => Set<EquipmentAssignment>();

    /// <summary>Rentals of machines on projects: the commitment, its approved extensions and charges, the return.</summary>
    public DbSet<EquipmentRentalAgreement> EquipmentRentalAgreements => Set<EquipmentRentalAgreement>();
    public DbSet<EquipmentRentalChange> EquipmentRentalChanges => Set<EquipmentRentalChange>();
    public DbSet<EquipmentRequest> EquipmentRequests => Set<EquipmentRequest>();

    // Rented equipment billed by usage (2026-12): the owners, the work, fuel, deductions and the payments to owners.
    public DbSet<EquipmentOwner> EquipmentOwners => Set<EquipmentOwner>();
    public DbSet<EquipmentUsage> EquipmentUsages => Set<EquipmentUsage>();
    public DbSet<EquipmentFuelRecord> EquipmentFuelRecords => Set<EquipmentFuelRecord>();
    public DbSet<EquipmentDeduction> EquipmentDeductions => Set<EquipmentDeduction>();
    public DbSet<EquipmentOwnerPayment> EquipmentOwnerPayments => Set<EquipmentOwnerPayment>();
    public DbSet<EquipmentOwnerPaymentAllocation> EquipmentOwnerPaymentAllocations => Set<EquipmentOwnerPaymentAllocation>();

    // The three-stage review of rented equipment (2026-12-14): the history of every review step.
    public DbSet<EquipmentReviewEntry> EquipmentReviewEntries => Set<EquipmentReviewEntry>();

    public DbSet<EquipmentCost> EquipmentCosts => Set<EquipmentCost>();
    public DbSet<EquipmentCostAdjustment> EquipmentCostAdjustments => Set<EquipmentCostAdjustment>();

    /// <summary>Every voided payment of an equipment cost: written at the void, never changed.</summary>
    public DbSet<VoidedEquipmentCostPayment> VoidedEquipmentCostPayments => Set<VoidedEquipmentCostPayment>();

    // Vehicles: the register extension, drivers over time, the operating custody, expense claims, violations, evidence.
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<VehicleDriverAssignment> VehicleDriverAssignments => Set<VehicleDriverAssignment>();
    public DbSet<VehicleCustodyEntry> VehicleCustodyEntries => Set<VehicleCustodyEntry>();
    public DbSet<VehicleExpense> VehicleExpenses => Set<VehicleExpense>();
    public DbSet<VehicleExpenseFlag> VehicleExpenseFlags => Set<VehicleExpenseFlag>();
    public DbSet<VehicleExpenseAlert> VehicleExpenseAlerts => Set<VehicleExpenseAlert>();

    /// <summary>Which photos a fuel claim must carry: one row, set by the Executive.</summary>
    public DbSet<FuelEvidenceSettings> FuelEvidenceSettings => Set<FuelEvidenceSettings>();
    public DbSet<FleetAttachment> Attachments => Set<FleetAttachment>();
    public DbSet<VehicleViolation> VehicleViolations => Set<VehicleViolation>();

    // Vehicle GPS: the driver's phone, its positions, each vehicle's latest state, and the stale alerts.
    public DbSet<VehicleTrackingDevice> VehicleTrackingDevices => Set<VehicleTrackingDevice>();
    public DbSet<VehicleGpsPoint> VehicleGpsPoints => Set<VehicleGpsPoint>();
    public DbSet<VehicleTrackingState> VehicleTrackingStates => Set<VehicleTrackingState>();
    public DbSet<VehicleTrackingAlert> VehicleTrackingAlerts => Set<VehicleTrackingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FleetDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        StorageConventions.Apply(configurationBuilder);
}
