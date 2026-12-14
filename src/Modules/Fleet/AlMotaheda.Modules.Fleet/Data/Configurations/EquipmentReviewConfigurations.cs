using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Fleet.Data.Configurations;

internal sealed class EquipmentReviewEntryConfiguration : IEntityTypeConfiguration<EquipmentReviewEntry>
{
    public const int CommentMaxLength = 500;

    public void Configure(EntityTypeBuilder<EquipmentReviewEntry> builder)
    {
        builder.ToTable(nameof(EquipmentReviewEntry), table =>
        {
            table.HasCheckConstraint("CK_EquipmentReviewEntry_Stage", $"[Stage] IN ({SqlList.Of(Enum.GetNames<ReviewStage>())})");
            table.HasCheckConstraint("CK_EquipmentReviewEntry_Action", $"[Action] IN ({SqlList.Of(Enum.GetNames<ReviewAction>())})");

            // A refusal and a request for correction always say why.
            table.HasCheckConstraint("CK_EquipmentReviewEntry_Comment", "[Action] NOT IN ('Rejected', 'CorrectionRequested') OR LEN([Comment]) > 0");
        });

        builder.Property(entry => entry.Stage).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(entry => entry.Action).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(entry => entry.Role).HasMaxLength(30).IsUnicode(false);
        builder.Property(entry => entry.Comment).HasMaxLength(CommentMaxLength).IsUnicode();

        builder.HasIndex(entry => new { entry.Stage, entry.SubjectId, entry.Id }, "IX_EquipmentReviewEntry_Subject");
        builder.HasIndex(entry => new { entry.AgreementId, entry.Id }, "IX_EquipmentReviewEntry_Agreement").HasFilter("[AgreementId] IS NOT NULL");
        builder.HasIndex(entry => new { entry.EquipmentId, entry.Id }, "IX_EquipmentReviewEntry_Equipment");
    }
}
