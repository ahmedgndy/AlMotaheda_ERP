using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlMotaheda.Modules.Projects.Data.Configurations;

/// <summary>Lengths and limits shared by the contract terms and a change request that proposes them.</summary>
internal static class ContractTermLimits
{
    public const int PartyMaxLength = 200;
    public const int AwardOrderNoMaxLength = 50;
    public const int ReasonMaxLength = 500;
    public const int NoteMaxLength = 500;
    public const int ReferenceMaxLength = 100;

    /// <summary>Ten years: far above a construction contract, and stops date overflow.</summary>
    public const int MaxDays = 3650;
}

internal sealed class ProjectContractConfiguration : IEntityTypeConfiguration<ProjectContract>
{
    public void Configure(EntityTypeBuilder<ProjectContract> builder)
    {
        builder.ToTable(nameof(ProjectContract), table =>
        {
            table.HasCheckConstraint("CK_ProjectContract_Value", "[AwardOrderValue] IS NULL OR [AwardOrderValue] > 0");
            table.HasCheckConstraint("CK_ProjectContract_Duration", $"[DurationDays] IS NULL OR [DurationDays] BETWEEN 1 AND {ContractTermLimits.MaxDays}");
        });

        builder.HasKey(contract => contract.ProjectId);
        builder.Property(contract => contract.ProjectId).ValueGeneratedNever();
        builder.Property(contract => contract.FundingSource).HasMaxLength(ContractTermLimits.PartyMaxLength).IsUnicode();
        builder.Property(contract => contract.SupervisingAuthority).HasMaxLength(ContractTermLimits.PartyMaxLength).IsUnicode();
        builder.Property(contract => contract.AwardOrderNo).HasMaxLength(ContractTermLimits.AwardOrderNoMaxLength).IsUnicode();
        builder.Property(contract => contract.RowVersion).IsRowVersion();

        builder.HasOne<Project>().WithOne().HasForeignKey<ProjectContract>(contract => contract.ProjectId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProjectExtensionConfiguration : IEntityTypeConfiguration<ProjectExtension>
{
    public const string OneOpenIndex = "UX_ProjectExtension_OneOpen";

    public void Configure(EntityTypeBuilder<ProjectExtension> builder)
    {
        builder.ToTable(nameof(ProjectExtension), table =>
        {
            table.HasCheckConstraint("CK_ProjectExtension_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<DecisionStatus>())})");
            table.HasCheckConstraint("CK_ProjectExtension_Days", $"[Days] BETWEEN 1 AND {ContractTermLimits.MaxDays}");
        });

        builder.Property(extension => extension.Reason).HasMaxLength(ContractTermLimits.ReasonMaxLength).IsUnicode();
        builder.Property(extension => extension.Reference).HasMaxLength(ContractTermLimits.ReferenceMaxLength).IsUnicode();
        builder.Property(extension => extension.DecisionNote).HasMaxLength(ContractTermLimits.NoteMaxLength).IsUnicode();
        builder.Property(extension => extension.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(extension => extension.RowVersion).IsRowVersion();

        builder.HasOne<Project>().WithMany().HasForeignKey(extension => extension.ProjectId).OnDelete(DeleteBehavior.NoAction);

        // One extension waits for a decision at a time, so two can't be approved against the same date.
        builder.HasIndex(extension => extension.ProjectId).IsUnique().HasFilter("[Status] = 'Requested'").HasDatabaseName(OneOpenIndex);
        builder.HasIndex(extension => new { extension.ProjectId, extension.Status }, "IX_ProjectExtension_Project_Status");
    }
}

internal sealed class ContractChangeRequestConfiguration : IEntityTypeConfiguration<ContractChangeRequest>
{
    public const string OneOpenIndex = "UX_ContractChangeRequest_OneOpen";

    public void Configure(EntityTypeBuilder<ContractChangeRequest> builder)
    {
        builder.ToTable(nameof(ContractChangeRequest), table =>
        {
            table.HasCheckConstraint("CK_ContractChangeRequest_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<DecisionStatus>())})");
            table.HasCheckConstraint("CK_ContractChangeRequest_Value", "[AwardOrderValue] IS NULL OR [AwardOrderValue] > 0");
            table.HasCheckConstraint("CK_ContractChangeRequest_Duration", $"[DurationDays] IS NULL OR [DurationDays] BETWEEN 1 AND {ContractTermLimits.MaxDays}");
        });

        builder.Property(request => request.FundingSource).HasMaxLength(ContractTermLimits.PartyMaxLength).IsUnicode();
        builder.Property(request => request.SupervisingAuthority).HasMaxLength(ContractTermLimits.PartyMaxLength).IsUnicode();
        builder.Property(request => request.AwardOrderNo).HasMaxLength(ContractTermLimits.AwardOrderNoMaxLength).IsUnicode();
        builder.Property(request => request.Reason).HasMaxLength(ContractTermLimits.ReasonMaxLength).IsUnicode();
        builder.Property(request => request.DecisionNote).HasMaxLength(ContractTermLimits.NoteMaxLength).IsUnicode();
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(request => request.RowVersion).IsRowVersion();

        builder.HasOne<Project>().WithMany().HasForeignKey(request => request.ProjectId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(request => request.ProjectId).IsUnique().HasFilter("[Status] = 'Requested'").HasDatabaseName(OneOpenIndex);
        builder.HasIndex(request => new { request.ProjectId, request.Status }, "IX_ContractChangeRequest_Project_Status");
    }
}

internal sealed class ClientCertificateConfiguration : IEntityTypeConfiguration<ClientCertificate>
{
    public const string NumberIndex = "UX_ClientCertificate_Number";
    public const string IdempotencyIndex = "UX_ClientCertificate_IdempotencyKey";
    public const int ReferenceMaxLength = 100;
    public const int NotesMaxLength = 1000;
    public const int DescriptionMaxLength = 500;

    public void Configure(EntityTypeBuilder<ClientCertificate> builder)
    {
        builder.ToTable(nameof(ClientCertificate), table =>
        {
            table.HasCheckConstraint("CK_ClientCertificate_Status", $"[Status] IN ({SqlList.Of(Enum.GetNames<CertificateStatus>())})");
            table.HasCheckConstraint("CK_ClientCertificate_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_ClientCertificate_Deductions", "[Deductions] >= 0 AND [Deductions] <= [Amount]");
            table.HasCheckConstraint("CK_ClientCertificate_Period", "[PeriodTo] >= [PeriodFrom]");
            table.HasCheckConstraint("CK_ClientCertificate_Number", "[Number] >= 1");
        });

        builder.Property(certificate => certificate.ClientReference).HasMaxLength(ReferenceMaxLength).IsUnicode();
        builder.Property(certificate => certificate.Notes).HasMaxLength(NotesMaxLength).IsUnicode();
        builder.Property(certificate => certificate.Description).HasMaxLength(DescriptionMaxLength).IsUnicode();
        builder.Property(certificate => certificate.Deductions).HasDefaultValue(0m);
        builder.Property(certificate => certificate.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(certificate => certificate.RowVersion).IsRowVersion();

        builder.HasOne<Project>().WithMany().HasForeignKey(certificate => certificate.ProjectId).OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(certificate => certificate.Events)
            .WithOne()
            .HasForeignKey(entry => entry.CertificateId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(certificate => new { certificate.ProjectId, certificate.Number }).IsUnique().HasDatabaseName(NumberIndex);
        builder.HasIndex(certificate => new { certificate.SubmittedBy, certificate.IdempotencyKey })
            .IsUnique()
            .HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName(IdempotencyIndex);
        builder.HasIndex(certificate => new { certificate.ProjectId, certificate.Status }, "IX_ClientCertificate_Project_Status");
    }
}

internal sealed class ClientCertificateEventConfiguration : IEntityTypeConfiguration<ClientCertificateEvent>
{
    public void Configure(EntityTypeBuilder<ClientCertificateEvent> builder)
    {
        builder.ToTable(nameof(ClientCertificateEvent), table =>
            table.HasCheckConstraint("CK_ClientCertificateEvent_Action", $"[Action] IN ({SqlList.Of(Enum.GetNames<CertificateAction>())})"));

        builder.Property(entry => entry.Action).HasConversion<string>().HasMaxLength(30);
        builder.Property(entry => entry.Note).HasMaxLength(ContractTermLimits.NoteMaxLength).IsUnicode();
        builder.HasIndex(entry => entry.CertificateId, "IX_ClientCertificateEvent_Certificate");
    }
}
