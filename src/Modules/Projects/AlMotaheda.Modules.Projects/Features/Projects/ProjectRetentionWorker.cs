using AlMotaheda.Modules.Projects.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AlMotaheda.Modules.Projects.Features.Projects;

/// <summary>
/// Ends the Recycle Bin retention of deleted projects (<see cref="ProjectRetention"/>) every few hours. The first round
/// waits, so startup and its migrations come first. A project is only ever removed when it has no records at all.
/// </summary>
internal sealed class ProjectRetentionWorker(IServiceScopeFactory scopes, BusinessCalendar calendar, ProjectsLog log) : BackgroundService
{
    private static readonly TimeSpan FirstRound = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(FirstRound, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ProjectRetention>().RunAsync(calendar.UtcNow, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A database outage must not stop the rounds; the next one tries again.
                log.RetentionFailed(exception);
            }

            await Task.Delay(Every, stoppingToken);
        }
    }
}
