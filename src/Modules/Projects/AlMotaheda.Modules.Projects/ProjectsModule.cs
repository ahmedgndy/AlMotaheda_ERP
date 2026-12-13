using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Modules;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features;
using AlMotaheda.Modules.Projects.Features.Inbox;
using AlMotaheda.Modules.Projects.Features.Members;
using AlMotaheda.Modules.Projects.Features.Projects;
using AlMotaheda.Modules.Projects.Features.SiteLocation;
using AlMotaheda.Modules.Projects.Integration;
using AlMotaheda.Modules.Projects.Security;
using AlMotaheda.Modules.Projects.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Projects;

/// <summary>
/// Entry point of the Projects module: construction projects, who is on each project, and who may open which
/// project. This is the only public type in the module.
/// </summary>
/// <remarks>
/// <para>It uses the Access module only through <c>AlMotaheda.Modules.Access.Contracts</c>: user names and roles
/// (<c>IUserDirectory</c>) and the database check that a caller is still an active Executive (<c>IExecutiveCheck</c>).</para>
/// <para>Other modules use it only through <c>AlMotaheda.Modules.Projects.Contracts</c>. Labor and subcontract
/// figures on the project items screens come back the same way, from the modules that own those records.</para>
/// </remarks>
public sealed class ProjectsModule : IModule
{
    public string Name => "Projects";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<ProjectsDbContext>(configuration, ProjectsDatabase.Configure);

        services.AddOptions<ProjectsOptions>().Bind(configuration.GetSection(ProjectsOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ProjectsOptions>, ProjectsOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<BusinessCalendar>();
        services.AddSingleton<ProjectsLog>();
        services.AddScoped<ProjectAccess>();
        services.AddScoped<ExecutiveGate>();
        services.AddScoped<ProjectRetention>();

        // The project workspace: shared pieces first, then each feature area's own services.
        services.AddCompanyClock();
        services.AddScoped<WorkspaceAccess>();
        services.AddScoped<IProjectAccess, ProjectAccessContract>();
        services.AddScoped<INoticeDetails, ProjectNoticeDetails>();
        services.AddScoped<IVisibleProjects, VisibleProjectsContract>();
        services.AddScoped<IPaymentSource, SupplierPaymentSource>();
        services.AddScoped<IPaymentSource, CustodyFundingSource>();
        services.AddScoped<ICustodyLedger, CustodyLedgerContract>();
        services.AddScoped<ICustodyLedgerSource, ProjectCustodyLedgerSource>();
        services.AddScoped<ICustodyLedgerSource, EmployeeCustodyLedgerSource>();
        services.AddScoped<ICustodyLedgerSource, ExecutiveCustodyLedgerSource>();
        services.AddScoped<Features.PriceControl.PriceExceptionCases>();
        services.AddScoped<IPriceControl, PriceControlContract>();
        services.AddScoped<IProjectItems, ProjectItemsContract>();
        services.AddScoped<IProjectDirectory, ProjectDirectoryContract>();
        services.AddScoped<ISupplierDirectory, SupplierDirectoryContract>();
        services.AddScoped<IProjectCatalog, ProjectCatalogContract>();
        services.AddScoped<ICodeLists, CodeListsContract>();
        services.AddScoped<ICodeListUsage, ProjectsCodeListUsage>();
        services.AddScoped<IInvoicePosting, InvoicePostingContract>();
        services.AddScoped<ISupplierInvoiceRegister, SupplierInvoiceRegister>();
        services.AddScoped<ISupplierInvoiceRegister, SupplierInvoiceRegister>();
        services.AddScoped<AlMotaheda.Modules.Reports.Contracts.IReportSource, ProjectReports>();
        services.AddScoped<AlMotaheda.Modules.Reports.Contracts.IReportSource, PriceControlReports>();
        services.AddScoped<IProjectRecordOwnership, ProjectRecordOwnership>();
        CoreFeatures.AddServices(services);
        PlanningFeatures.AddServices(services);
        ReportingFeatures.AddServices(services);
        services.AddScoped<IWorkInboxSource, ProjectsInboxSource>();

        // Site engineers' location sharing and its alerts (owner's rules of 2026-10-17).
        services.AddOptions<SiteLocationOptions>().Bind(configuration.GetSection(SiteLocationOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<SiteLocationOptions>, SiteLocationOptionsValidator>();
        services.AddScoped<SiteLocationAlerts>();
        services.AddScoped<SiteLocationTracker>();

        services.AddHostedService<ProjectsStartup>();
        services.AddHostedService<SiteLocationWorker>();
        services.AddHostedService<ProjectRetentionWorker>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Every projects endpoint needs a signed-in user, whatever the host adds.
        var projects = endpoints.MapGroup("/projects").WithTags(Name).RequireAuthorization();

        ListProjects.Map(projects);
        GetProject.Map(projects);
        CreateProject.Map(projects);
        UpdateProject.Map(projects);
        RecycleBin.Map(projects);

        ListProjectMembers.Map(projects);
        SetProjectManager.Map(projects);
        AddProjectMember.Map(projects);
        EndProjectMember.Map(projects);
        SetMemberScope.Map(projects);
        ListUserProjects.Map(projects);
        ListAssignableUsers.Map(projects);

        // The project workspace. Company-wide routes (such as /suppliers) hang off the shared /api group.
        var api = endpoints.MapGroup("").WithTags(Name).RequireAuthorization();
        CoreFeatures.Map(api, projects);
        Features.Contract.ContractEndpoints.Map(projects);
        Features.Contract.ClientCertificateEndpoints.Map(projects);
        PlanningFeatures.Map(api, projects);
        Features.Prices.PriceFeatures.Map(api);
        ReportingFeatures.Map(projects);
        Features.Custody.CustodyEndpoints.Map(projects);
        SiteLocationEndpoints.Map(projects);
        TrackingEndpoints.Map(api);
        GetWorkInbox.Map(api);
        Features.Overview.PersonalOverview.Map(api);
        Features.DailyTransactions.DailyTransactionEndpoints.Map(api);
    }
}
