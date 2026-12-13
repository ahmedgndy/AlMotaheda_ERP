using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Projects.Data.Configurations;

internal sealed class DailyBatchConfiguration : IEntityTypeConfiguration<DailyBatch>
{
    /// <summary>The foreign key to <c>access.User</c>. Added by hand in the migration: Access owns that table.</summary>
    public const string UserForeignKey = "FK_DailyBatch_User_UserId";

    public void Configure(EntityTypeBuilder<DailyBatch> builder)
    {
        builder.ToTable(nameof(DailyBatch), table =>
            table.HasCheckConstraint("CK_DailyBatch_Closed", "[Status] <> 'Closed' OR [ClosedAt] IS NOT NULL"));

        builder.Property(batch => batch.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(batch => batch.RowVersion).IsRowVersion();

        // The engineer's open batches, newest first.
        builder.HasIndex(batch => new { batch.UserId, batch.Status, batch.BatchDate }, "IX_DailyBatch_User_Status_Date");

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(batch => batch.ProjectId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DailyEntryConfiguration : IEntityTypeConfiguration<DailyEntry>
{
    public const string IdempotencyKeyIndex = "UX_DailyEntry_IdempotencyKey";
    public const int CapabilityMaxLength = 64;
    public const int PayloadMaxLength = 32_000;
    public const int EntityLabelMaxLength = 200;
    public const int DescriptionMaxLength = 300;
    public const int UnitMaxLength = 40;
    public const int DocumentIdsMaxLength = 1000;
    public const int RecordTypeMaxLength = 64;
    public const int RouteMaxLength = 300;
    public const int ModuleStatusMaxLength = 64;
    public const int ErrorCodeMaxLength = 100;
    public const int ErrorMessageMaxLength = 1000;
    public const int ErrorFieldsMaxLength = 4000;

    public void Configure(EntityTypeBuilder<DailyEntry> builder)
    {
        builder.ToTable(nameof(DailyEntry), table =>
        {
            // Posted entries always say when and by whom; nothing else is called posted.
            table.HasCheckConstraint(
                "CK_DailyEntry_Posted",
                "[State] NOT IN ('Posted', 'PendingApproval') OR ([PostedAt] IS NOT NULL AND [PostedBy] IS NOT NULL)");
            table.HasCheckConstraint("CK_DailyEntry_Attempts", "[Attempts] >= 0");
        });

        builder.Property(entry => entry.Capability).HasMaxLength(CapabilityMaxLength).IsUnicode(false);
        builder.Property(entry => entry.State).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(entry => entry.AmountKind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        // Names, descriptions and module messages are Arabic: these columns must be nvarchar.
        builder.Property(entry => entry.Payload).HasMaxLength(PayloadMaxLength).IsUnicode();
        builder.Property(entry => entry.EntityLabel).HasMaxLength(EntityLabelMaxLength).IsUnicode();
        builder.Property(entry => entry.Description).HasMaxLength(DescriptionMaxLength).IsUnicode();
        builder.Property(entry => entry.Unit).HasMaxLength(UnitMaxLength).IsUnicode();
        builder.Property(entry => entry.Amount).HasPrecision(18, 2);
        builder.Property(entry => entry.Quantity).HasPrecision(18, 3);
        builder.Property(entry => entry.PostedAmount).HasPrecision(18, 2);
        builder.Property(entry => entry.DocumentIds).HasMaxLength(DocumentIdsMaxLength).IsUnicode(false);
        builder.Property(entry => entry.PostedRecordType).HasMaxLength(RecordTypeMaxLength).IsUnicode(false);
        builder.Property(entry => entry.PostedRoute).HasMaxLength(RouteMaxLength).IsUnicode(false);
        builder.Property(entry => entry.ModuleStatus).HasMaxLength(ModuleStatusMaxLength).IsUnicode(false);
        builder.Property(entry => entry.ErrorCode).HasMaxLength(ErrorCodeMaxLength).IsUnicode(false);
        builder.Property(entry => entry.ErrorMessage).HasMaxLength(ErrorMessageMaxLength).IsUnicode();
        builder.Property(entry => entry.ErrorFields).HasMaxLength(ErrorFieldsMaxLength).IsUnicode();
        builder.Property(entry => entry.RowVersion).IsRowVersion();

        // The key the module receives: one entry, one key, for ever.
        builder.HasIndex(entry => entry.IdempotencyKey, IdempotencyKeyIndex).IsUnique();
        builder.HasIndex(entry => new { entry.BatchId, entry.SortOrder }, "IX_DailyEntry_Batch_Order");

        builder.HasOne(entry => entry.Batch)
            .WithMany(batch => batch.Entries)
            .HasForeignKey(entry => entry.BatchId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(entry => entry.ProjectId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
