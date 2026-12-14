using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Fleet.Data.Configurations;

internal sealed class EquipmentOwnerConfiguration : IEntityTypeConfiguration<EquipmentOwner>
{
    public const string NameIndex = "UX_EquipmentOwner_Name";
    public const string LegacySupplierIndex = "UX_EquipmentOwner_LegacySupplierId";

    public const int NameMaxLength = 200;
    public const int ContactMaxLength = 200;
    public const int PhoneMaxLength = 40;
    public const int AddressMaxLength = 300;
    public const int NotesMaxLength = 1000;

    public void Configure(EntityTypeBuilder<EquipmentOwner> builder)
    {
        builder.ToTable(nameof(EquipmentOwner));

        builder.Property(owner => owner.Number)
            .HasMaxLength(20)
            .HasComputedColumnSql("CONCAT('EO-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true);
        builder.Property(owner => owner.Name).HasMaxLength(NameMaxLength).IsUnicode();
        builder.Property(owner => owner.ContactPerson).HasMaxLength(ContactMaxLength).IsUnicode();
        builder.Property(owner => owner.Phone).HasMaxLength(PhoneMaxLength).IsUnicode(false);
        builder.Property(owner => owner.Address).HasMaxLength(AddressMaxLength).IsUnicode();
        builder.Property(owner => owner.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(owner => owner.IsActive).HasDefaultValue(true);
        builder.Property(owner => owner.RowVersion).IsRowVersion();

        builder.HasIndex(owner => owner.Name).IsUnique().HasDatabaseName(NameIndex);
        builder.HasIndex(owner => owner.LegacySupplierId).IsUnique().HasFilter("[LegacySupplierId] IS NOT NULL").HasDatabaseName(LegacySupplierIndex);
    }
}

/// <summary>The review columns shared by usage, fuel and deductions, held by the same CHECKs on each table.</summary>
internal static class RecordReviewChecks
{
    public static string Status => $"[Status] IN ({SqlList.Of(Enum.GetNames<RecordStatus>())})";

    /// <summary>A decision exactly when the record left Recorded; a reversal exactly when it is Reversed.</summary>
    public const string Decision =
        "(([Status] = 'Recorded' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) "
        + "OR ([Status] <> 'Recorded' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)) "
        + "AND (([Status] = 'Reversed' AND [ReversedAt] IS NOT NULL AND [ReversedBy] IS NOT NULL AND [ReverseReason] IS NOT NULL) "
        + "OR ([Status] <> 'Reversed' AND [ReversedAt] IS NULL AND [ReversedBy] IS NULL AND [ReverseReason] IS NULL))";
}

internal sealed class EquipmentUsageConfiguration : IEntityTypeConfiguration<EquipmentUsage>
{
    public const string IdempotencyKeyIndex = "UX_EquipmentUsage_IdempotencyKey";

    public const int OperatorMaxLength = 200;
    public const int NotesMaxLength = 1000;
    public const int NoteMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentUsage> builder)
    {
        builder.ToTable(nameof(EquipmentUsage), table =>
        {
            table.HasCheckConstraint("CK_EquipmentUsage_Method", $"[Method] IN ({SqlList.Of(Enum.GetNames<PricingMethod>())})");
            table.HasCheckConstraint("CK_EquipmentUsage_Status", RecordReviewChecks.Status);
            table.HasCheckConstraint("CK_EquipmentUsage_Review", RecordReviewChecks.Decision);

            // Each method stores only its own measure; the amount is never negative.
            table.HasCheckConstraint(
                "CK_EquipmentUsage_Measure",
                "[Rate] > 0 AND [Amount] > 0 AND ("
                + "([Method] = 'Hour' AND [Quantity] IS NULL AND [Hours] IS NOT NULL AND [Minutes] IS NOT NULL AND [Hours] >= 0 AND [Minutes] BETWEEN 0 AND 59 "
                + "AND [Hours] * 60 + [Minutes] > 0) "
                + "OR ([Method] = 'Fixed' AND [Quantity] IS NULL AND [Hours] IS NULL AND [Minutes] IS NULL) "
                + "OR ([Method] NOT IN ('Hour', 'Fixed') AND [Quantity] IS NOT NULL AND [Quantity] > 0 AND [Hours] IS NULL AND [Minutes] IS NULL))");
            table.HasCheckConstraint("CK_EquipmentUsage_Meter", "[MeterStart] IS NULL OR [MeterEnd] IS NULL OR [MeterEnd] >= [MeterStart]");
        });

        builder.Property(usage => usage.Method).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(usage => usage.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(usage => usage.Quantity).HasPrecision(18, 3);
        builder.Property(usage => usage.MeterStart).HasPrecision(18, 2);
        builder.Property(usage => usage.MeterEnd).HasPrecision(18, 2);
        builder.Property(usage => usage.OperatorName).HasMaxLength(OperatorMaxLength).IsUnicode();
        builder.Property(usage => usage.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(usage => usage.PriceCheck).HasMaxLength(30).IsUnicode(false);
        builder.Property(usage => usage.PriceReason).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(usage => usage.DecisionNote).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(usage => usage.ReverseReason).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(usage => usage.RowVersion).IsRowVersion();

        builder.HasIndex(usage => usage.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(usage => new { usage.AgreementId, usage.WorkDate }, "IX_EquipmentUsage_Agreement_Date");
        builder.HasIndex(usage => new { usage.OwnerId, usage.Status }, "IX_EquipmentUsage_Owner_Status");
        builder.HasIndex(usage => new { usage.ProjectId, usage.Status }, "IX_EquipmentUsage_Project_Status");
        builder.HasIndex(usage => usage.EquipmentId, "IX_EquipmentUsage_EquipmentId");

        builder.HasOne(usage => usage.Agreement).WithMany().HasForeignKey(usage => usage.AgreementId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentOwner>().WithMany().HasForeignKey(usage => usage.OwnerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Equipment>().WithMany().HasForeignKey(usage => usage.EquipmentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EquipmentFuelRecordConfiguration : IEntityTypeConfiguration<EquipmentFuelRecord>
{
    public const string IdempotencyKeyIndex = "UX_EquipmentFuelRecord_IdempotencyKey";

    public const int SuppliedByMaxLength = 200;
    public const int NotesMaxLength = 1000;
    public const int NoteMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentFuelRecord> builder)
    {
        builder.ToTable(nameof(EquipmentFuelRecord), table =>
        {
            table.HasCheckConstraint("CK_EquipmentFuelRecord_PaidBy", $"[PaidBy] IN ({SqlList.Of(Enum.GetNames<FuelPaidBy>())})");
            table.HasCheckConstraint("CK_EquipmentFuelRecord_Posting", $"[Posting] IN ({SqlList.Of(Enum.GetNames<FuelPosting>())})");
            table.HasCheckConstraint("CK_EquipmentFuelRecord_Status", RecordReviewChecks.Status);
            table.HasCheckConstraint("CK_EquipmentFuelRecord_Review", RecordReviewChecks.Decision);

            // The posting follows who paid and whether the rate includes fuel (FuelRules.PostingOf); money needs a price.
            table.HasCheckConstraint(
                "CK_EquipmentFuelRecord_Money",
                "[Liters] > 0 AND ([PricePerLiter] IS NULL OR [PricePerLiter] > 0) "
                + "AND (([PricePerLiter] IS NULL AND [Amount] IS NULL) OR ([PricePerLiter] IS NOT NULL AND [Amount] IS NOT NULL "
                + "AND ABS([Amount] - ROUND([Liters] * [PricePerLiter], 2)) < 0.01)) "
                + "AND (([IncludedInRate] = 1 AND [Posting] = 'ConsumptionOnly') "
                + "OR ([IncludedInRate] = 0 AND [PaidBy] = 'Owner' AND [Posting] = 'OwnerStatement' AND [Amount] IS NOT NULL) "
                + "OR ([IncludedInRate] = 0 AND [PaidBy] = 'Company' AND [Posting] = 'CompanyCost' AND [Amount] IS NOT NULL AND [EquipmentCostId] IS NOT NULL) "
                + "OR ([IncludedInRate] = 0 AND [PaidBy] = 'Other' AND [Posting] = 'ConsumptionOnly')) "
                + "AND ([EquipmentCostId] IS NULL OR [Posting] = 'CompanyCost')");
        });

        builder.Property(fuel => fuel.PaidBy).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(fuel => fuel.Posting).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(fuel => fuel.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(fuel => fuel.Liters).HasPrecision(18, 3);
        builder.Property(fuel => fuel.PricePerLiter).HasPrecision(18, 3);
        builder.Property(fuel => fuel.SuppliedBy).HasMaxLength(SuppliedByMaxLength).IsUnicode();
        builder.Property(fuel => fuel.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(fuel => fuel.DecisionNote).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(fuel => fuel.ReverseReason).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(fuel => fuel.RowVersion).IsRowVersion();

        builder.HasIndex(fuel => fuel.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(fuel => new { fuel.AgreementId, fuel.FuelDate }, "IX_EquipmentFuelRecord_Agreement_Date");
        builder.HasIndex(fuel => new { fuel.OwnerId, fuel.Status }, "IX_EquipmentFuelRecord_Owner_Status");
        builder.HasIndex(fuel => fuel.EquipmentId, "IX_EquipmentFuelRecord_EquipmentId");
        builder.HasIndex(fuel => fuel.EquipmentCostId).IsUnique().HasFilter("[EquipmentCostId] IS NOT NULL").HasDatabaseName("UX_EquipmentFuelRecord_Cost");

        builder.HasOne(fuel => fuel.Agreement).WithMany().HasForeignKey(fuel => fuel.AgreementId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentOwner>().WithMany().HasForeignKey(fuel => fuel.OwnerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Equipment>().WithMany().HasForeignKey(fuel => fuel.EquipmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentCost>().WithMany().HasForeignKey(fuel => fuel.EquipmentCostId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EquipmentDeductionConfiguration : IEntityTypeConfiguration<EquipmentDeduction>
{
    public const string IdempotencyKeyIndex = "UX_EquipmentDeduction_IdempotencyKey";

    public const int ReasonMaxLength = 500;
    public const int NotesMaxLength = 1000;
    public const int NoteMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentDeduction> builder)
    {
        builder.ToTable(nameof(EquipmentDeduction), table =>
        {
            table.HasCheckConstraint("CK_EquipmentDeduction_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_EquipmentDeduction_Status", RecordReviewChecks.Status);
            table.HasCheckConstraint("CK_EquipmentDeduction_Review", RecordReviewChecks.Decision);
        });

        builder.Property(deduction => deduction.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(deduction => deduction.Reason).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(deduction => deduction.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(deduction => deduction.DecisionNote).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(deduction => deduction.ReverseReason).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(deduction => deduction.RowVersion).IsRowVersion();

        builder.HasIndex(deduction => deduction.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(deduction => new { deduction.AgreementId, deduction.DeductionDate }, "IX_EquipmentDeduction_Agreement_Date");
        builder.HasIndex(deduction => new { deduction.OwnerId, deduction.Status }, "IX_EquipmentDeduction_Owner_Status");

        builder.HasOne(deduction => deduction.Agreement).WithMany().HasForeignKey(deduction => deduction.AgreementId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentOwner>().WithMany().HasForeignKey(deduction => deduction.OwnerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Equipment>().WithMany().HasForeignKey(deduction => deduction.EquipmentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EquipmentOwnerPaymentConfiguration : IEntityTypeConfiguration<EquipmentOwnerPayment>
{
    /// <summary>One payment per Finance request: a request settled twice can't pay twice.</summary>
    public const string RequestIndex = "UX_EquipmentOwnerPayment_Request";

    public const int ReferenceMaxLength = 100;
    public const int VoidReasonMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentOwnerPayment> builder)
    {
        builder.ToTable(nameof(EquipmentOwnerPayment), table =>
        {
            table.HasCheckConstraint("CK_EquipmentOwnerPayment_Amount", "[Amount] > 0");
            table.HasCheckConstraint(
                "CK_EquipmentOwnerPayment_Void",
                "([VoidedAt] IS NULL AND [VoidedBy] IS NULL AND [VoidReason] IS NULL) "
                + "OR ([VoidedAt] IS NOT NULL AND [VoidedBy] IS NOT NULL AND [VoidReason] IS NOT NULL)");
        });

        builder.Property(payment => payment.Method).HasMaxLength(30).IsUnicode(false);
        builder.Property(payment => payment.Reference).HasMaxLength(ReferenceMaxLength).IsUnicode();
        builder.Property(payment => payment.VoidReason).HasMaxLength(VoidReasonMaxLength).IsUnicode();
        builder.Property(payment => payment.RowVersion).IsRowVersion();

        builder.HasIndex(payment => payment.PaymentRequestId).IsUnique().HasDatabaseName(RequestIndex);
        builder.HasIndex(payment => new { payment.OwnerId, payment.PaidOn }, "IX_EquipmentOwnerPayment_Owner_PaidOn");

        builder.HasOne<EquipmentOwner>().WithMany().HasForeignKey(payment => payment.OwnerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(payment => payment.Allocations).WithOne(allocation => allocation.Payment)
            .HasForeignKey(allocation => allocation.PaymentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EquipmentOwnerPaymentAllocationConfiguration : IEntityTypeConfiguration<EquipmentOwnerPaymentAllocation>
{
    public void Configure(EntityTypeBuilder<EquipmentOwnerPaymentAllocation> builder)
    {
        builder.ToTable(nameof(EquipmentOwnerPaymentAllocation), table => table.HasCheckConstraint("CK_EquipmentOwnerPaymentAllocation_Amount", "[Amount] > 0"));

        builder.HasIndex(allocation => new { allocation.PaymentId, allocation.AgreementId }).IsUnique().HasDatabaseName("UX_EquipmentOwnerPaymentAllocation_Payment_Agreement");
        builder.HasIndex(allocation => allocation.AgreementId, "IX_EquipmentOwnerPaymentAllocation_AgreementId");
        builder.HasOne<EquipmentRentalAgreement>().WithMany().HasForeignKey(allocation => allocation.AgreementId).OnDelete(DeleteBehavior.NoAction);
    }
}
