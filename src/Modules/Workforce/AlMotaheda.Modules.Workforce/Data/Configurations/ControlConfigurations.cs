using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Workforce.Data.Configurations;

internal sealed class WorkerRateConfiguration : IEntityTypeConfiguration<WorkerRate>
{
    public const string ProjectForeignKey = "FK_WorkerRate_Project_ProjectId";
    public const int ReasonMaxLength = 300;

    public void Configure(EntityTypeBuilder<WorkerRate> builder)
    {
        builder.ToTable(nameof(WorkerRate), table => table.HasCheckConstraint("CK_WorkerRate_DailyRate", "[DailyRate] > 0"));
        builder.Property(rate => rate.Reason).HasMaxLength(ReasonMaxLength).IsUnicode();

        // The rate of a worker's day: the newest row of that worker (and project) that starts on or before the day.
        builder.HasIndex(rate => new { rate.WorkerId, rate.ProjectId, rate.EffectiveFrom }, "IX_WorkerRate_Worker_Project_From");

        builder.HasOne(rate => rate.Worker).WithMany().HasForeignKey(rate => rate.WorkerId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class WorkerAlertConfiguration : IEntityTypeConfiguration<WorkerAlert>
{
    public const string OnceIndex = "UX_WorkerAlert_Worker_Recipient";
    public const string RecipientForeignKey = "FK_WorkerAlert_User_RecipientUserId";

    public void Configure(EntityTypeBuilder<WorkerAlert> builder)
    {
        builder.ToTable(nameof(WorkerAlert));
        builder.HasIndex(alert => new { alert.WorkerId, alert.RecipientUserId }).IsUnique().HasDatabaseName(OnceIndex);
        builder.HasOne(alert => alert.Worker).WithMany().HasForeignKey(alert => alert.WorkerId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SheetAlertConfiguration : IEntityTypeConfiguration<SheetAlert>
{
    public const string RecipientForeignKey = "FK_SheetAlert_User_RecipientUserId";

    public void Configure(EntityTypeBuilder<SheetAlert> builder)
    {
        builder.ToTable(nameof(SheetAlert));

        // One row per submission and reviewer: a sheet submitted again after a return tells the reviewers again.
        builder.HasIndex(alert => new { alert.SheetId, alert.RecipientUserId }, "IX_SheetAlert_Sheet_Recipient");
        builder.HasIndex(alert => new { alert.ProjectId, alert.CreatedAt }, "IX_SheetAlert_Project_CreatedAt");
        builder.HasOne(alert => alert.Sheet).WithMany().HasForeignKey(alert => alert.SheetId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class LineCorrectionConfiguration : IEntityTypeConfiguration<LineCorrection>
{
    public const string PendingIndex = "UX_LineCorrection_Line_Pending";
    public const int ReasonMaxLength = 500;

    public void Configure(EntityTypeBuilder<LineCorrection> builder)
    {
        builder.ToTable(nameof(LineCorrection), table =>
        {
            table.HasCheckConstraint("CK_LineCorrection_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<CorrectionStatus>())})");
            table.HasCheckConstraint("CK_LineCorrection_Days", "[Days] IN (0.5, 1)");
            table.HasCheckConstraint("CK_LineCorrection_Amounts",
                "[OvertimeHours] >= 0 AND [OvertimeHours] <= 12 AND [DailyRate] > 0 AND [Allowances] >= 0 AND [Deductions] >= 0 AND [Net] >= 0");
            table.HasCheckConstraint("CK_LineCorrection_Net", "[Net] = [BaseAmount] + [OvertimeAmount] + [Allowances] - [Deductions]");
            table.HasCheckConstraint("CK_LineCorrection_Review",
                "([Status] = 'Pending' AND [ReviewedBy] IS NULL AND [ReviewedAt] IS NULL) "
                + "OR ([Status] <> 'Pending' AND [ReviewedBy] IS NOT NULL AND [ReviewedAt] IS NOT NULL)");
        });

        builder.Property(correction => correction.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(correction => correction.Reason).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(correction => correction.ReviewNote).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(correction => correction.RowVersion).IsRowVersion();

        builder.HasIndex(correction => correction.LineId).IsUnique().HasFilter("[Status] = 'Pending'").HasDatabaseName(PendingIndex);
        builder.HasIndex(correction => new { correction.ProjectId, correction.Status }, "IX_LineCorrection_Project_Status");

        builder.HasOne(correction => correction.Line).WithMany().HasForeignKey(correction => correction.LineId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class CorrectionAlertConfiguration : IEntityTypeConfiguration<CorrectionAlert>
{
    public const string OnceIndex = "UX_CorrectionAlert_Correction_Recipient";
    public const string RecipientForeignKey = "FK_CorrectionAlert_User_RecipientUserId";

    public void Configure(EntityTypeBuilder<CorrectionAlert> builder)
    {
        builder.ToTable(nameof(CorrectionAlert));
        builder.HasIndex(alert => new { alert.CorrectionId, alert.RecipientUserId }).IsUnique().HasDatabaseName(OnceIndex);
        builder.HasOne(alert => alert.Correction).WithMany().HasForeignKey(alert => alert.CorrectionId).OnDelete(DeleteBehavior.NoAction);
    }
}
