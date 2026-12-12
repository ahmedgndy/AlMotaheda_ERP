using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Fleet.Data.Configurations;

internal sealed class EquipmentRentalAgreementConfiguration : IEntityTypeConfiguration<EquipmentRentalAgreement>
{
    /// <summary>A machine is rented under one active agreement at a time.</summary>
    public const string ActiveAgreementIndex = "UX_EquipmentRentalAgreement_Active";

    /// <summary>A resent form returns the first agreement.</summary>
    public const string IdempotencyKeyIndex = "UX_EquipmentRentalAgreement_IdempotencyKey";

    /// <summary>Written by hand in the migration: the project is a <c>projects.Project</c>.</summary>
    public const string ProjectForeignKey = "FK_EquipmentRentalAgreement_Project_ProjectId";

    /// <summary>Written by hand in the migration: the lessor is a <c>projects.Supplier</c>.</summary>
    public const string SupplierForeignKey = "FK_EquipmentRentalAgreement_Supplier_SupplierId";

    public const int ContractNoMaxLength = 50;
    public const int CustomUnitMaxLength = 50;
    public const int NotesMaxLength = 1000;

    public void Configure(EntityTypeBuilder<EquipmentRentalAgreement> builder)
    {
        builder.ToTable(nameof(EquipmentRentalAgreement), table =>
        {
            // An invoice-billed agreement (before 2026-12) has a basis and a supplier; a usage-billed one a pricing method and no supplier.
            table.HasCheckConstraint(
                "CK_EquipmentRentalAgreement_RateBasis",
                $"([PricingMethod] IS NULL AND [RateBasis] IN ({SqlList.Of(Enum.GetNames<RateBasis>())}) AND [SupplierId] IS NOT NULL) "
                + $"OR ([PricingMethod] IN ({SqlList.Of(Enum.GetNames<PricingMethod>())}) AND [RateBasis] IS NULL AND [SupplierId] IS NULL)");
            table.HasCheckConstraint("CK_EquipmentRentalAgreement_CustomUnit", "[CustomUnit] IS NULL OR [PricingMethod] = 'Custom'");
            table.HasCheckConstraint("CK_EquipmentRentalAgreement_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<RentalAgreementStatus>())})");
            table.HasCheckConstraint(
                "CK_EquipmentRentalAgreement_ReturnCondition",
                $"[ReturnCondition] IS NULL OR [ReturnCondition] IN ({SqlList.Of(Enum.GetNames<ReturnCondition>())})");
            table.HasCheckConstraint("CK_EquipmentRentalAgreement_Dates", "[ExpectedEndDate] >= [StartDate]");

            // The original amount is the agreed quantity at the agreed rate, rounded to the piastre.
            table.HasCheckConstraint(
                "CK_EquipmentRentalAgreement_Amount",
                "[Rate] > 0 AND [AgreedQuantity] > 0 AND [OriginalAmount] > 0 AND ABS([OriginalAmount] - ROUND([AgreedQuantity] * [Rate], 2)) < 0.01");

            // A return is recorded whole, exactly when the agreement is Returned. Nullable columns are tested first.
            table.HasCheckConstraint(
                "CK_EquipmentRentalAgreement_Return",
                "([Status] = 'Active' AND [ActualReturnDate] IS NULL AND [ActualReturnTime] IS NULL AND [ReturnCondition] IS NULL "
                + "AND [ReturnedAt] IS NULL AND [ReturnedBy] IS NULL) "
                + "OR ([Status] = 'Returned' AND [ActualReturnDate] IS NOT NULL AND [ReturnCondition] IS NOT NULL "
                + "AND [ReturnedAt] IS NOT NULL AND [ReturnedBy] IS NOT NULL AND [ActualReturnDate] >= [StartDate])");
        });

        builder.Property(agreement => agreement.Number)
            .HasMaxLength(20)
            .HasComputedColumnSql("CONCAT('RA-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true);
        builder.HasIndex(agreement => agreement.Number).IsUnique().HasDatabaseName("UX_EquipmentRentalAgreement_Number");

        builder.Property(agreement => agreement.RateBasis).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(agreement => agreement.PricingMethod).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(agreement => agreement.CustomUnit).HasMaxLength(CustomUnitMaxLength).IsUnicode();
        builder.Property(agreement => agreement.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(agreement => agreement.ReturnCondition).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(agreement => agreement.AgreedQuantity).HasPrecision(18, 3);
        builder.Property(agreement => agreement.ContractNo).HasMaxLength(ContractNoMaxLength).IsUnicode();
        builder.Property(agreement => agreement.PriceCheck).HasMaxLength(30).IsUnicode(false);
        builder.Property(agreement => agreement.ReturnNotes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(agreement => agreement.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(agreement => agreement.RowVersion).IsRowVersion();

        builder.HasIndex(agreement => agreement.EquipmentId)
            .IsUnique()
            .HasFilter("[Status] = 'Active' AND [ParallelAllowed] = 0")
            .HasDatabaseName(ActiveAgreementIndex);
        builder.HasIndex(agreement => agreement.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(agreement => new { agreement.ProjectId, agreement.Status }, "IX_EquipmentRentalAgreement_Project_Status");
        builder.HasIndex(agreement => agreement.AssignmentId, "IX_EquipmentRentalAgreement_AssignmentId");
        builder.HasIndex(agreement => agreement.SupplierId, "IX_EquipmentRentalAgreement_SupplierId");
        builder.HasIndex(agreement => agreement.OwnerId, "IX_EquipmentRentalAgreement_OwnerId");
        builder.HasOne<EquipmentOwner>().WithMany().HasForeignKey(agreement => agreement.OwnerId).OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(agreement => agreement.Equipment).WithMany().HasForeignKey(agreement => agreement.EquipmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(agreement => agreement.Assignment).WithMany().HasForeignKey(agreement => agreement.AssignmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(agreement => agreement.Changes).WithOne(change => change.Agreement).HasForeignKey(change => change.AgreementId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EquipmentRentalChangeConfiguration : IEntityTypeConfiguration<EquipmentRentalChange>
{
    /// <summary>One extension waits for a decision at a time, so two can't both start from the same expected end.</summary>
    public const string OpenExtensionIndex = "UX_EquipmentRentalChange_OpenExtension";

    public const string IdempotencyKeyIndex = "UX_EquipmentRentalChange_IdempotencyKey";

    public const int ReasonMaxLength = 500;
    public const int DecisionNoteMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentRentalChange> builder)
    {
        builder.ToTable(nameof(EquipmentRentalChange), table =>
        {
            table.HasCheckConstraint("CK_EquipmentRentalChange_Kind", $"[Kind] IN ({SqlList.Of(Enum.GetNames<RentalChangeKind>())})");
            table.HasCheckConstraint("CK_EquipmentRentalChange_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<RentalChangeStatus>())})");
            table.HasCheckConstraint("CK_EquipmentRentalChange_Amount", "[Amount] > 0");
            table.HasCheckConstraint(
                "CK_EquipmentRentalChange_ChargeType",
                $"[ChargeType] IS NULL OR ([Kind] = 'Charge' AND [ChargeType] IN ({SqlList.Of(Enum.GetNames<ChargeType>())}))");

            // An extension moves the end forward and bills quantity × rate; a charge is a typed amount and nothing else.
            table.HasCheckConstraint(
                "CK_EquipmentRentalChange_KindColumns",
                "([Kind] = 'Extension' AND [PreviousExpectedEnd] IS NOT NULL AND [NewExpectedEnd] IS NOT NULL AND [Quantity] IS NOT NULL "
                + "AND [Rate] IS NOT NULL AND [NewExpectedEnd] > [PreviousExpectedEnd] AND [Quantity] > 0 AND [Rate] > 0 "
                + "AND ABS([Amount] - ROUND([Quantity] * [Rate], 2)) < 0.01) "
                + "OR ([Kind] = 'Charge' AND [PreviousExpectedEnd] IS NULL AND [NewExpectedEnd] IS NULL AND [Quantity] IS NULL AND [Rate] IS NULL)");

            // A decision is recorded exactly when the change has left Requested.
            table.HasCheckConstraint(
                "CK_EquipmentRentalChange_Decision",
                "([Status] = 'Requested' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) "
                + "OR ([Status] <> 'Requested' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)");
        });

        builder.Property(change => change.Kind).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(change => change.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(change => change.ChargeType).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(change => change.Quantity).HasPrecision(18, 3);
        builder.Property(change => change.Reason).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(change => change.DecisionNote).HasMaxLength(DecisionNoteMaxLength).IsUnicode();
        builder.Property(change => change.RowVersion).IsRowVersion();

        builder.HasIndex(change => change.AgreementId)
            .IsUnique()
            .HasFilter("[Kind] = 'Extension' AND [Status] = 'Requested'")
            .HasDatabaseName(OpenExtensionIndex);
        builder.HasIndex(change => change.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(change => new { change.AgreementId, change.Id }, "IX_EquipmentRentalChange_Agreement");
    }
}
