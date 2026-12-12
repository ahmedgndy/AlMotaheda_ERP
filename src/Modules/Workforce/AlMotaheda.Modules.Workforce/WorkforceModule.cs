using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Modules;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Features;
using AlMotaheda.Modules.Workforce.Integration;
using AlMotaheda.Modules.Workforce.Startup;
using AlMotaheda.Modules.Reports.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Workforce;

/// <summary>
/// Entry point of the Workforce module: daily-paid workers, their assignment to projects, daily labor sheets, the allocation of labor to project items, and worker payments.
/// This is the only public type in the module.
/// </summary>
/// <remarks>
/// It uses the Projects module only through <c>AlMotaheda.Modules.Projects.Contracts</c> (which projects a caller may
/// see, project items) and the Access module only through <c>AlMotaheda.Modules.Access.Contracts</c> (user names).
/// </remarks>
public sealed class WorkforceModule : IModule
{
    public string Name => "Workforce";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<WorkforceDbContext>(configuration, WorkforceDatabase.Configure);

        services.AddOptions<WorkforceOptions>().Bind(configuration.GetSection(WorkforceOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkforceOptions>, WorkforceOptionsValidator>();

        services.AddCompanyClock();
        services.AddSingleton<WorkforceLog>();
        services.AddScoped<ILaborItemCosts, LaborItemCosts>();
        services.AddScoped<INoticeDetails, WorkforceNoticeDetails>();
        services.AddScoped<IProjectCostSource, LaborCostSource>();
        services.AddScoped<IWorkInboxSource, WorkforceInboxSource>();
        services.AddScoped<ICodeListUsage, WorkforceCodeListUsage>();
        services.AddScoped<IPersonalOverviewSource, Integration.WorkforcePersonalOverview>();
        services.AddScoped<IPaymentSource, WorkerPaymentSource>();
        services.AddScoped<IPriceExceptionSource, WorkerRatePriceExceptionSource>();
        services.AddScoped<IPayrollEntitlementSource, LaborEntitlementSource>();
        services.AddScoped<IProjectRecordOwnership, WorkforceRecordOwnership>();
        services.AddScoped<IReportSource, WorkforceReports>();
        WorkforceFeatures.AddServices(services);

        services.AddHostedService<WorkforceStartup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Every endpoint of this module needs a signed-in user, whatever the host adds.
        var api = endpoints.MapGroup("").WithTags(Name).RequireAuthorization();

        WorkforceFeatures.Map(api);
    }
}
