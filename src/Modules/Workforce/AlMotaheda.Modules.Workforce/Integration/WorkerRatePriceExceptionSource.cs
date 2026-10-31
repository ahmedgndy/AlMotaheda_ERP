using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Features.Workers;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Workforce.Integration;

/// <summary>
/// The Executive decided the price case of a new worker's wage in Price Control (in Projects' transaction). Approved
/// (once, or with a new central range): the worker becomes active, the proposed wage starts their rate history, and a
/// worker registered for a project joins it.
/// Rejected: the worker is kept as refused with the case's note and is never active. The proposed wage stays on the
/// worker and the case either way.
/// </summary>
internal sealed class WorkerRatePriceExceptionSource(DbContextOptions<WorkforceDbContext> options, CompanyClock clock) : IPriceExceptionSource
{
    public string SourceType => PriceExceptionSources.WorkerRate;

    public async Task OnDecidedAsync(PriceExceptionDecision decision, SharedTransaction transaction, CancellationToken cancellationToken)
    {
        await using var joined = await transaction.JoinAsync(options, WorkforceDatabase.Configure, joinedOptions => new WorkforceDbContext(joinedOptions), cancellationToken);
        var worker = await joined.Workers.SingleOrDefaultAsync(candidate => candidate.Id == decision.SourceId, cancellationToken);

        // Only the worker's current case decides, and only once.
        if (worker is null || worker.PriceExceptionId != decision.ExceptionId || worker.Status != WorkerStatus.PendingApproval)
        {
            return;
        }

        var now = clock.UtcNow;
        if (decision.Approved && worker.ProposedDailyRate is { } rate)
        {
            worker.Status = WorkerStatus.Active;
            worker.DailyRate = rate;
            RateHistory.Add(joined, worker, worker.Id, null, rate, new DateOnly(2000, 1, 1), $"Approved in Price Control (case #{decision.ExceptionId})", decision.DecidedBy, now);

            // Registered for a project: the worker joins it now, from the same day a registration would have.
            if (decision.ProjectId is { } projectId
                && !await joined.WorkerAssignments.AnyAsync(assignment => assignment.WorkerId == worker.Id && assignment.ProjectId == projectId && assignment.EndDate == null, cancellationToken))
            {
                joined.WorkerAssignments.Add(new WorkerAssignment
                {
                    WorkerId = worker.Id,
                    ProjectId = projectId,
                    StartDate = clock.Today.AddDays(-Features.Sheets.SheetForm.DaysBack),
                    AssignedAt = now,
                    AssignedBy = decision.DecidedBy,
                });
            }
        }
        else
        {
            worker.Status = WorkerStatus.Rejected;
        }

        worker.UpdatedAt = now;
        worker.UpdatedBy = decision.DecidedBy;
        await joined.SaveChangesAsync(cancellationToken);
    }
}
