using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Data;

/// <summary>The client contract of a project: its terms, extensions, change requests and client certificates.</summary>
internal sealed partial class ProjectsDbContext
{
    public DbSet<ProjectContract> ProjectContracts => Set<ProjectContract>();
    public DbSet<ProjectExtension> ProjectExtensions => Set<ProjectExtension>();
    public DbSet<ContractChangeRequest> ContractChangeRequests => Set<ContractChangeRequest>();
    public DbSet<ClientCertificate> ClientCertificates => Set<ClientCertificate>();
    public DbSet<ClientCertificateEvent> ClientCertificateEvents => Set<ClientCertificateEvent>();
}
