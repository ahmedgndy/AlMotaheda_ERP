using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Workforce.Common;
using AlMotaheda.Modules.Workforce.Data;
using AlMotaheda.Modules.Workforce.Data.Configurations;
using AlMotaheda.Modules.Workforce.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Workforce.Features.Workers;

/// <summary>
/// <c>POST /api/workers</c>: add a worker to the company list, once. The same person on another project reuses this
/// row through an assignment; a second row with the same national id answers 409 <c>national_id_taken</c>.
/// </summary>
/// <remarks>
/// <para>A site engineer (workers Create) registers a worker for a project they work on: the worker is assigned to it
/// at once. A workers editor may register without a project. The agreed rate (or the trade's default) starts the
/// worker's rate history.</para>
/// <para>The same phone number (in any format) or the same name answers 409 <c>possible_duplicate</c> unless the
/// caller confirms it is another person (<c>confirmNotDuplicate</c>); the form shows <c>GET /workers/duplicates</c>
/// first, so the engineer can pick the existing worker instead. The Executives are told of every new worker.</para>
/// </remarks>
internal static class CreateWorker
{
    internal sealed record Request(
        string? NameAr,
        string? NameEn,
        string? NationalId,
        string? Phone,
        int? TradeId,
        decimal? DailyRate,
        string? Notes,
        int? ProjectId = null,
        bool? ConfirmNotDuplicate = null,
        string? RateJustification = null) : IWorkerFieldsRequest;

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/workers", HandleAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.Create), (WorkforcePermissions.Workers, PermissionAction.Edit))
            .WithName("CreateWorker")
            .WithSummary("Register a daily worker (national id unique; same phone or name needs confirmNotDuplicate); with projectId the worker is assigned to it");

    internal static async Task<Results<Created<WorkerView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        Request request,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        IPriceControl prices,
        CompanyClock clock,
        WorkforceLog log,
        CancellationToken cancellationToken)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var fields = WorkerForm.Validate(request, errors, registering: true);
        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        // Without workers Edit, a worker is registered for one of the caller's projects (and assigned to it).
        if (request.ProjectId is null && !caller.Can(PermissionAction.Edit))
        {
            errors.Add("projectId", "Choose the project the worker is joining.");
            return WorkforceProblems.Validation(errors);
        }

        if (request.ProjectId is { } projectId)
        {
            var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
            if (project is null)
            {
                return WorkforceProblems.ProjectNotFound();
            }

            if (project.WritesBlocked)
            {
                return WorkforceProblems.CompletedProject();
            }
        }

        var trade = await db.Trades.AsNoTracking()
            .Where(candidate => candidate.Id == fields!.TradeId)
            .Select(candidate => new { candidate.IsActive, candidate.DefaultDailyRate, candidate.PriceItemId, candidate.NameAr })
            .SingleOrDefaultAsync(cancellationToken);
        if (trade is null || !trade.IsActive)
        {
            errors.Add("tradeId", trade is null ? "The trade was not found." : "The trade is inactive.");
            return WorkforceProblems.Validation(errors);
        }

        // Labor Price Control: outside the trade's range the wage needs a reason and the Executive's decision.
        var rate = fields!.DailyRate!.Value;
        var verdict = await WorkerWages.CheckAsync(prices, trade.PriceItemId, rate, clock.Today, cancellationToken);
        var needsApproval = WorkerWages.NeedsApproval(verdict);
        var justification = Input.OptionalText(request.RateJustification, WorkerConfiguration.NotesMaxLength, errors, "rateJustification", "The reason");
        if (needsApproval && justification is null)
        {
            errors.Add("rateJustification", $"The daily wage {rate:0.00} is outside the trade's range {verdict!.MinPrice:0.00}–{verdict.MaxPrice:0.00}: say why. The worker waits for the Executive's approval.");
        }

        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        if (fields.NationalId is { } nationalId && await db.Workers.AnyAsync(worker => worker.NationalId == nationalId, cancellationToken))
        {
            return WorkforceProblems.NationalIdUsed();
        }

        // The same person twice is a payroll risk: a same phone or name needs an explicit "this is someone else".
        var confirmed = request.ConfirmNotDuplicate == true;
        if (!confirmed)
        {
            var candidates = await DuplicateWorkers.FindAsync(db, PhoneKeys.Of(fields.Phone), fields.NameAr, cancellationToken);
            if (candidates.Count > 0)
            {
                return WorkforceProblems.LooksLikeDuplicate(candidates.Select(candidate => $"#{candidate.Id} {candidate.NameAr}"));
            }
        }

        var now = clock.UtcNow;
        var worker = new Worker
        {
            Status = needsApproval ? WorkerStatus.PendingApproval : WorkerStatus.Active,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        fields.ApplyTo(worker);
        worker.ProposedDailyRate = rate;
        db.Workers.Add(worker);

        if (needsApproval)
        {
            // No rate of their own until the Executive decides: the proposal stays on ProposedDailyRate and the case.
            worker.DailyRate = null;
        }
        else
        {
            // The agreed rate starts the history, so a later change of the trade's default never moves past days.
            RateHistory.Add(db, worker, 0, null, rate, new DateOnly(2000, 1, 1), "Agreed at registration", caller.UserId, now);
        }

        // A worker whose wage waits for the Executive joins the project only once approved (the case keeps the project).
        if (request.ProjectId is { } joining && !needsApproval)
        {
            db.WorkerAssignments.Add(new WorkerAssignment
            {
                Worker = worker,
                ProjectId = joining,
                StartDate = clock.Today.AddDays(-Sheets.SheetForm.DaysBack),
                AssignedAt = now,
                AssignedBy = caller.UserId,
            });
        }

        var recipients = await WorkforceRecipients.ExecutivesAsync(users, caller.UserId, cancellationToken);
        db.WorkerAlerts.AddRange(recipients.Select(recipient => new WorkerAlert
        {
            Worker = worker,
            ProjectId = request.ProjectId,
            RecipientUserId = recipient,
            CreatedAt = now,
        }));

        // The worker and its price case commit together.
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, WorkerConfiguration.NationalIdIndex))
            {
                return WorkforceProblems.NationalIdUsed();
            }

            if (needsApproval)
            {
                worker.PriceExceptionId = await prices.OpenExceptionAsync(
                    new PriceExceptionDraft(
                        PriceExceptionSources.WorkerRate, worker.Id, request.ProjectId, null, trade.PriceItemId!.Value, verdict!, MeasurementUnits.Day, 1m, rate,
                        justification, $"{worker.NameAr} · {trade.NameAr}", clock.Today, caller.UserId),
                    SharedTransaction.Of(db), cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        log.WorkerCreated(caller.UserId, worker.Id);
        log.WorkerRegistered(caller.UserId, worker.Id, request.ProjectId, recipients.Count, confirmed);

        var row = await WorkerQueries.One(db, worker.Id).SingleAsync(cancellationToken);
        return TypedResults.Created($"/api/workers/{worker.Id}", WorkerView.From(row, fullNationalId: true, caller.SeesMoney));
    }
}
