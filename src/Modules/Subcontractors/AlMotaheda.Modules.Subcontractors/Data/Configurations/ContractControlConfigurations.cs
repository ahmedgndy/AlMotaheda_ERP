using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Subcontractors.Data.Configurations;

internal sealed class ContractAmendmentConfiguration : IEntityTypeConfiguration<ContractAmendment>
{
    /// <summary>One amendment waits for a decision per contract at a time (409 <c>amendment_pending</c>).</summary>
    public const string PendingIndex = "UX_ContractAmendment_Pending";

    public const int ReasonMaxLength = 500;
    public const int ReferenceMaxLength = 50;

    public void Configure(EntityTypeBuilder<ContractAmendment> builder)
    {
        builder.ToTable(nameof(ContractAmendment), table =>
        {
            table.HasCheckConstraint("CK_ContractAmendment_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<AmendmentStatus>())})");
            table.HasCheckConstraint("CK_ContractAmendment_ValueChange", "[ValueChange] IS NULL OR [ValueChange] <> 0");
            table.HasCheckConstraint(
                "CK_ContractAmendment_Decision",
                "([Status] = 'Pending' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) "
                + "OR ([Status] <> 'Pending' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)");
        });

        builder.Property(amendment => amendment.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(amendment => amendment.NewScope).HasMaxLength(SubContractConfiguration.ScopeMaxLength).IsUnicode();
        builder.Property(amendment => amendment.Reason).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(amendment => amendment.Reference).HasMaxLength(ReferenceMaxLength).IsUnicode();
        builder.Property(amendment => amendment.DecisionNote).HasMaxLength(ReasonMaxLength).IsUnicode();
        builder.Property(amendment => amendment.RowVersion).IsRowVersion();

        builder.HasIndex(amendment => amendment.ContractId, PendingIndex).IsUnique().HasFilter("[Status] = 'Pending'");
        builder.HasIndex(amendment => new { amendment.ContractId, amendment.Status }, "IX_ContractAmendment_Contract_Status");

        builder.HasOne(amendment => amendment.Contract).WithMany().HasForeignKey(amendment => amendment.ContractId).OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(amendment => amendment.Lines).WithOne(line => line.Amendment).HasForeignKey(line => line.AmendmentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ContractAmendmentLineConfiguration : IEntityTypeConfiguration<ContractAmendmentLine>
{
    public void Configure(EntityTypeBuilder<ContractAmendmentLine> builder)
    {
        builder.ToTable(nameof(ContractAmendmentLine), table =>
        {
            table.HasCheckConstraint("CK_ContractAmendmentLine_Quantity", "[Quantity] > 0");
            table.HasCheckConstraint("CK_ContractAmendmentLine_UnitPrice", "[UnitPrice] > 0");

            // A new line names what it is; a changed line points to its item. IS (NOT) NULL first.
            table.HasCheckConstraint(
                "CK_ContractAmendmentLine_Kind",
                "([ContractItemId] IS NOT NULL) "
                + "OR ([ContractItemId] IS NULL AND [Name] IS NOT NULL AND [WorkType] IS NOT NULL AND [Unit] IS NOT NULL)");
        });

        builder.Property(line => line.Name).HasMaxLength(ContractItemConfiguration.NameMaxLength).IsUnicode();
        builder.Property(line => line.WorkType).HasMaxLength(30);
        builder.Property(line => line.Unit).HasMaxLength(20);
        builder.Property(line => line.Quantity).HasPrecision(18, 3);

        builder.HasIndex(line => line.AmendmentId, "IX_ContractAmendmentLine_AmendmentId");
        builder.HasOne<ContractItem>().WithMany().HasForeignKey(line => line.ContractItemId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ContractVersionConfiguration : IEntityTypeConfiguration<ContractVersion>
{
    /// <summary>Each version number once per contract: two approvals at once can't both write version n.</summary>
    public const string NumberIndex = "UX_ContractVersion_Contract_VersionNo";

    public void Configure(EntityTypeBuilder<ContractVersion> builder)
    {
        builder.ToTable(nameof(ContractVersion), table => table.HasCheckConstraint("CK_ContractVersion_No", "[VersionNo] >= 1"));

        builder.Property(version => version.Snapshot).IsUnicode();
        builder.HasIndex(version => new { version.ContractId, version.VersionNo }).IsUnique().HasDatabaseName(NumberIndex);
        builder.HasOne<SubContract>().WithMany().HasForeignKey(version => version.ContractId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<ContractAmendment>().WithMany().HasForeignKey(version => version.AmendmentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SubCashPaymentConfiguration : IEntityTypeConfiguration<SubCashPayment>
{
    /// <summary>The client's key: the same form sent twice records one cash payment.</summary>
    public const string IdempotencyKeyIndex = "UX_SubCashPayment_IdempotencyKey";

    /// <summary>A confirmed cash payment wrote exactly one subcontractor payment.</summary>
    public const string PaymentIndex = "UX_SubCashPayment_PaymentId";

    public const int ReferenceMaxLength = 50;
    public const int NotesMaxLength = 500;

    public void Configure(EntityTypeBuilder<SubCashPayment> builder)
    {
        builder.ToTable(nameof(SubCashPayment), table =>
        {
            table.HasCheckConstraint("CK_SubCashPayment_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<CashPaymentStatus>())})");
            table.HasCheckConstraint("CK_SubCashPayment_Amount", "[Amount] > 0");
            table.HasCheckConstraint(
                "CK_SubCashPayment_Review",
                "([Status] = 'Pending' AND [ReviewedAt] IS NULL AND [ReviewedBy] IS NULL AND [PaymentId] IS NULL) "
                + "OR ([Status] = 'Confirmed' AND [ReviewedAt] IS NOT NULL AND [ReviewedBy] IS NOT NULL AND [PaymentId] IS NOT NULL) "
                + "OR ([Status] = 'Rejected' AND [ReviewedAt] IS NOT NULL AND [ReviewedBy] IS NOT NULL AND [ReviewNote] IS NOT NULL AND [PaymentId] IS NULL)");
        });

        builder.Property(payment => payment.Status).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(payment => payment.Reference).HasMaxLength(ReferenceMaxLength).IsUnicode();
        builder.Property(payment => payment.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(payment => payment.ReviewNote).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(payment => payment.RowVersion).IsRowVersion();

        builder.HasIndex(payment => payment.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyKeyIndex);
        builder.HasIndex(payment => payment.PaymentId).IsUnique().HasFilter("[PaymentId] IS NOT NULL").HasDatabaseName(PaymentIndex);
        builder.HasIndex(payment => new { payment.ContractId, payment.Status }, "IX_SubCashPayment_Contract_Status");
        builder.HasIndex(payment => new { payment.ProjectId, payment.HolderUserId, payment.Status }, "IX_SubCashPayment_Project_Holder_Status");

        builder.HasOne(payment => payment.Contract).WithMany().HasForeignKey(payment => payment.ContractId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<SubPayment>().WithMany().HasForeignKey(payment => payment.PaymentId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SubcontractAlertConfiguration : IEntityTypeConfiguration<SubcontractAlert>
{
    /// <summary>One alert per record, stage and person: a retried request tells nobody twice.</summary>
    public const string OnceIndex = "UX_SubcontractAlert_Record_Stage_Round_Recipient";

    public void Configure(EntityTypeBuilder<SubcontractAlert> builder)
    {
        builder.ToTable(nameof(SubcontractAlert), table =>
            table.HasCheckConstraint("CK_SubcontractAlert_Stage", $"[Stage] IN ({SqlList.Of(SubcontractAlertStages.All)})"));

        builder.Property(alert => alert.Stage).HasMaxLength(30).IsUnicode(false);
        builder.HasIndex(alert => new { alert.RecordId, alert.Stage, alert.Round, alert.RecipientUserId }).IsUnique().HasDatabaseName(OnceIndex);
        builder.HasIndex(alert => new { alert.ProjectId, alert.CreatedAt }, "IX_SubcontractAlert_Project_CreatedAt");
    }
}
