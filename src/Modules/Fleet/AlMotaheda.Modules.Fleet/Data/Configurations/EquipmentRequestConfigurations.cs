using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Fleet.Data.Configurations;

internal sealed class EquipmentRequestConfiguration : IEntityTypeConfiguration<EquipmentRequest>
{
    /// <summary>A resent form returns the first request.</summary>
    public const string IdempotencyKeyIndex = "UX_EquipmentRequest_IdempotencyKey";

    /// <summary>Written by hand in the migration: the project is a <c>projects.Project</c>.</summary>
    public const string ProjectForeignKey = "FK_EquipmentRequest_Project_ProjectId";

    /// <summary>Written by hand in the migration: the work item of the same project (composite).</summary>
    public const string ProjectItemForeignKey = "FK_EquipmentRequest_ProjectItem_ProjectId_ProjectItemId";

    /// <summary>Written by hand in the migration: the lessor is a <c>projects.Supplier</c>.</summary>
    public const string SupplierForeignKey = "FK_EquipmentRequest_Supplier_SupplierId";

    public const int NotesMaxLength = 1000;
    public const int NoteMaxLength = 1000;

    public void Configure(EntityTypeBuilder<EquipmentRequest> builder)
    {
        builder.ToTable(nameof(EquipmentRequest), table =>
        {
            table.HasCheckConstraint("CK_EquipmentRequest_Kind", $"[Kind] IN ({SqlList.Of(Enum.GetNames<EquipmentRequestKind>())})");
            table.HasCheckConstraint("CK_EquipmentRequest_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<EquipmentRequestStatus>())})");
            table.HasCheckConstraint(
                "CK_EquipmentRequest_Category",
                $"[Category] IS NULL OR [Category] IN ({SqlList.Of(Enum.GetNames<EquipmentCategory>())})");
            table.HasCheckConstraint(
                "CK_EquipmentRequest_RateBasis",
                $"[RateBasis] IS NULL OR [RateBasis] IN ({SqlList.Of(Enum.GetNames<RateBasis>())})");
            table.HasCheckConstraint("CK_EquipmentRequest_Dates", "[ExpectedEndDate] IS NULL OR [ExpectedEndDate] >= [StartDate]");
            table.HasCheckConstraint("CK_EquipmentRequest_FuelEstimate", "[EstimatedFuelCost] IS NULL OR [EstimatedFuelCost] >= 0");

            // Each kind carries exactly what it needs. Nullable columns are tested with IS NULL / IS NOT NULL first.
            table.HasCheckConstraint(
                "CK_EquipmentRequest_KindColumns",
                "([Kind] = 'CompanyEquipment' AND [EquipmentId] IS NOT NULL AND [NameAr] IS NULL AND [SupplierId] IS NULL AND [RateBasis] IS NULL "
                + "AND [Rate] IS NULL AND [AgreedQuantity] IS NULL AND [EstimatedAmount] IS NULL) "
                + "OR ([Kind] = 'NewCompanyEquipment' AND [EquipmentId] IS NULL AND [NameAr] IS NOT NULL AND [NameEn] IS NOT NULL "
                + "AND [Category] IS NOT NULL AND [TypeName] IS NOT NULL AND [SupplierId] IS NULL AND [RateBasis] IS NULL AND [Rate] IS NULL) "
                + "OR ([Kind] = 'Rental' AND ([EquipmentId] IS NOT NULL OR ([NameAr] IS NOT NULL AND [NameEn] IS NOT NULL "
                + "AND [Category] IS NOT NULL AND [TypeName] IS NOT NULL)) AND [SupplierId] IS NOT NULL AND [RateBasis] IS NOT NULL "
                + "AND [Rate] IS NOT NULL AND [Rate] > 0 AND [AgreedQuantity] IS NOT NULL AND [AgreedQuantity] > 0 "
                + "AND [ExpectedEndDate] IS NOT NULL AND [EstimatedAmount] IS NOT NULL "
                + "AND ABS([EstimatedAmount] - ROUND([AgreedQuantity] * [Rate], 2)) < 0.01)");

            // A started request names what it created; nothing else does.
            table.HasCheckConstraint(
                "CK_EquipmentRequest_Result",
                "([Status] = 'Started' AND [ResultEquipmentId] IS NOT NULL AND [ResultAssignmentId] IS NOT NULL AND [StartedAt] IS NOT NULL) "
                + "OR ([Status] <> 'Started' AND [ResultAssignmentId] IS NULL AND [ResultAgreementId] IS NULL AND [StartedAt] IS NULL)");
        });

        builder.Property(request => request.Number)
            .HasMaxLength(20)
            .HasComputedColumnSql("CONCAT('ER-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true);
        builder.HasIndex(request => request.Number).IsUnique().HasDatabaseName("UX_EquipmentRequest_Number");

        builder.Property(request => request.Kind).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(request => request.Category).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(request => request.RateBasis).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(request => request.NameAr).HasMaxLength(EquipmentConfiguration.NameMaxLength).IsUnicode();
        builder.Property(request => request.NameEn).HasMaxLength(EquipmentConfiguration.NameMaxLength).IsUnicode();
        builder.Property(request => request.TypeName).HasMaxLength(EquipmentConfiguration.TypeNameMaxLength).IsUnicode();
        builder.Property(request => request.SerialNo).HasMaxLength(EquipmentConfiguration.SerialNoMaxLength).IsUnicode(false);
        builder.Property(request => request.ApprovedAssetNo).HasMaxLength(EquipmentConfiguration.AssetNoMaxLength).IsUnicode(false);
        builder.Property(request => request.OperatorName).HasMaxLength(EquipmentAssignmentConfiguration.OperatorNameMaxLength).IsUnicode();
        builder.Property(request => request.ContractNo).HasMaxLength(EquipmentRentalAgreementConfiguration.ContractNoMaxLength).IsUnicode();
        builder.Property(request => request.Rate).HasPrecision(18, 2);
        builder.Property(request => request.AgreedQuantity).HasPrecision(18, 3);
        builder.Property(request => request.EstimatedAmount).HasPrecision(18, 2);
        builder.Property(request => request.ReferenceMaxPrice).HasPrecision(18, 2);
        builder.Property(request => request.EstimatedFuelCost).HasPrecision(18, 2);
        builder.Property(request => request.Funding).HasConversion<string>().HasMaxLength(20).IsUnicode(false).HasDefaultValue(RequestFunding.Credit).HasSentinel(RequestFunding.Credit);
        builder.Property(request => request.PriceCheck).HasMaxLength(30).IsUnicode(false);
        builder.Property(request => request.PriceJustification).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(request => request.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(request => request.DecisionNote).HasMaxLength(NoteMaxLength).IsUnicode();
        builder.Property(request => request.RowVersion).IsRowVersion();

        builder.HasIndex(request => request.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(request => new { request.ProjectId, request.Status }, "IX_EquipmentRequest_Project_Status");
        builder.HasIndex(request => new { request.Status, request.RequestedAt }, "IX_EquipmentRequest_Status_RequestedAt");
        builder.HasIndex(request => new { request.ProjectId, request.ProjectItemId }, "IX_EquipmentRequest_ProjectItem");
        builder.HasIndex(request => request.EquipmentId, "IX_EquipmentRequest_EquipmentId");
        builder.HasIndex(request => request.SupplierId, "IX_EquipmentRequest_SupplierId");

        builder.HasOne(request => request.Equipment).WithMany().HasForeignKey(request => request.EquipmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Equipment>().WithMany().HasForeignKey(request => request.ResultEquipmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentAssignment>().WithMany().HasForeignKey(request => request.ResultAssignmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<EquipmentRentalAgreement>().WithMany().HasForeignKey(request => request.ResultAgreementId).OnDelete(DeleteBehavior.NoAction);
    }
}
