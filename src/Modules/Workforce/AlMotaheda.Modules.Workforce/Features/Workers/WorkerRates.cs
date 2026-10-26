using AlMotaheda.BuildingBlocks.Authorization;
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

/// <summary>Writing the agreed-rate history (insert-only) and the rule that keeps submitted days at their rate.</summary>
internal static class RateHistory
{
    /// <summary>
    /// A new rate from <paramref name="effectiveFrom"/> can't reach a day that waits for review at the old rate (the
    /// reviewer would approve another amount than the one shown). Approved days are frozen, so they don't block.
    /// </summary>
    public static async Task<ProblemHttpResult?> CheckAsync(
        WorkforceDbContext db, int workerId, int? projectId, DateOnly effectiveFrom, CancellationToken cancellationToken)
    {
        var waiting = await db.AttendanceLines.AsNoTracking()
            .Where(line => line.WorkerId == workerId && !line.IsVoid && line.WorkDate >= effectiveFrom
                           && line.RateOverride == null && line.Sheet.Status == SheetStatus.Submitted
                           && (projectId == null || line.Sheet.ProjectId == projectId))
            .OrderBy(line => line.WorkDate)
            .Select(line => (DateOnly?)line.WorkDate)
            .FirstOrDefaultAsync(cancellationToken);
        return waiting is { } day ? WorkforceProblems.SubmittedDaysAtOldRate(day) : null;
    }

    public static WorkerRate Add(WorkforceDbContext db, Worker? worker, int workerId, int? projectId, decimal rate, DateOnly from, string? reason, int userId, DateTime now)
    {
        var row = new WorkerRate
        {
            WorkerId = workerId,
            ProjectId = projectId,
            DailyRate = rate,
            EffectiveFrom = from,
            Reason = reason,
            CreatedAt = now,
            CreatedBy = userId,
        };
        if (worker is not null)
        {
            row.Worker = worker;
        }

        db.WorkerRates.Add(row);
        return row;
    }
}

/// <summary>One row of a worker's rate history.</summary>
internal sealed record WorkerRateView(int Id, int? ProjectId, decimal DailyRate, DateOnly EffectiveFrom, string? Reason, DateTime CreatedAt, int CreatedBy);

/// <summary>A worker that may be the same person as the one being registered.</summary>
internal sealed record DuplicateCandidate(int Id, string NameAr, string NameEn, int TradeId, string? TradeNameAr, string? TradeNameEn, string Status, string? PhoneEnding, bool SamePhone, bool SameName);

/// <summary>
/// The agreed-rate history of a worker (<c>GET/POST /api/workers/{id}/rates</c>) and the duplicate check of the
/// registration form (<c>GET /api/workers/duplicates</c>).
/// </summary>
internal static class WorkerRateEndpoints
{
    internal sealed record RateRequest(decimal? DailyRate, string? EffectiveFrom, int? ProjectId, string? Reason);

    internal sealed record RatesResponse(IReadOnlyList<WorkerRateView> Items);

    internal sealed record DuplicatesResponse(IReadOnlyList<DuplicateCandidate> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/workers/duplicates", DuplicatesAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.Create), (WorkforcePermissions.Workers, PermissionAction.Edit))
            .WithName("FindPossibleDuplicateWorkers")
            .WithSummary("Workers with the same phone number (any format) or the same name, before registering a new one");

        api.MapGet("/workers/{workerId:int}/rates", ListAsync)
            .RequireAnyPermission((WorkforcePermissions.Workers, PermissionAction.SeeMoney), (WorkforcePermissions.Workers, PermissionAction.Edit))
            .WithName("ListWorkerRates")
            .WithSummary("The worker's agreed daily rates, newest first (own and per project)");

        api.MapPost("/workers/{workerId:int}/rates", AddAsync)
            .RequirePermission(WorkforcePermissions.Workers, PermissionAction.Edit)
            .WithName("SetWorkerRate")
            .WithSummary("A new agreed daily rate from a day on; earlier days keep their rate, days waiting for review block it");
    }

    internal static async Task<Results<Ok<DuplicatesResponse>, ValidationProblem>> DuplicatesAsync(
        string? phone, string? name, WorkforceDbContext db, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var key = PhoneKeys.Of(phone);
        var cleanName = Input.Clean(name);
        if (key is null && cleanName is null)
        {
            errors.Add("phone", "Give a phone number or a name.");
            return WorkforceProblems.Validation(errors);
        }

        return TypedResults.Ok(new DuplicatesResponse(await DuplicateWorkers.FindAsync(db, key, cleanName, cancellationToken)));
    }

    internal static async Task<Results<Ok<RatesResponse>, ProblemHttpResult>> ListAsync(
        int workerId, HttpContext httpContext, WorkforceDbContext db, IProjectAccess access, CancellationToken cancellationToken)
    {
        if (!await db.Workers.AnyAsync(worker => worker.Id == workerId, cancellationToken))
        {
            return WorkforceProblems.WorkerNotFound();
        }

        var rows = await db.WorkerRates.AsNoTracking()
            .Where(rate => rate.WorkerId == workerId)
            .OrderByDescending(rate => rate.EffectiveFrom).ThenByDescending(rate => rate.Id)
            .Select(rate => new WorkerRateView(rate.Id, rate.ProjectId, rate.DailyRate, rate.EffectiveFrom, rate.Reason, rate.CreatedAt, rate.CreatedBy))
            .ToListAsync(cancellationToken);

        // A project rate shows only to callers who see that project, as on the worker page.
        var visible = new Dictionary<int, bool>();
        var shown = new List<WorkerRateView>();
        foreach (var row in rows)
        {
            if (row.ProjectId is { } projectId)
            {
                if (!visible.TryGetValue(projectId, out var sees))
                {
                    sees = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is not null;
                    visible[projectId] = sees;
                }

                if (!sees)
                {
                    continue;
                }
            }

            shown.Add(row);
        }

        return TypedResults.Ok(new RatesResponse(shown));
    }

    internal static async Task<Results<Created<WorkerRateView>, ValidationProblem, ProblemHttpResult>> AddAsync(
        int workerId,
        RateRequest request,
        HttpContext httpContext,
        WorkforceDbContext db,
        IProjectAccess access,
        CompanyClock clock,
        WorkforceLog log,
        CancellationToken cancellationToken)
    {
        if (WorkforceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rate = NumberInput.OptionalMoney(request.DailyRate, errors, "dailyRate", "The daily rate");
        if (rate is null && !errors.HasErrors)
        {
            errors.Add("dailyRate", "dailyRate is required.");
        }

        var from = Input.OptionalDate(request.EffectiveFrom, errors, "effectiveFrom", "The first day") ?? clock.Today;
        var reason = Input.RequiredText(request.Reason, WorkerRateConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        if (errors.HasErrors)
        {
            return WorkforceProblems.Validation(errors);
        }

        var worker = await db.Workers.SingleOrDefaultAsync(candidate => candidate.Id == workerId, cancellationToken);
        if (worker is null)
        {
            return WorkforceProblems.WorkerNotFound();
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

        if (await RateHistory.CheckAsync(db, workerId, request.ProjectId, from, cancellationToken) is { } refused)
        {
            return refused;
        }

        var now = clock.UtcNow;
        var row = RateHistory.Add(db, worker, workerId, request.ProjectId, rate!.Value, from, reason, caller.UserId, now);

        // The columns keep the newest agreed rate (what the lists show); the pay always reads the history.
        if (request.ProjectId is null)
        {
            worker.DailyRate = rate;
            worker.UpdatedAt = now;
            worker.UpdatedBy = caller.UserId;
        }
        else
        {
            var open = await db.WorkerAssignments.SingleOrDefaultAsync(
                assignment => assignment.WorkerId == workerId && assignment.ProjectId == request.ProjectId && assignment.EndDate == null, cancellationToken);
            if (open is not null)
            {
                open.DailyRate = rate;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        log.WorkerRateSet(caller.UserId, workerId, request.ProjectId, from);

        return TypedResults.Created(
            $"/api/workers/{workerId}/rates",
            new WorkerRateView(row.Id, row.ProjectId, row.DailyRate, row.EffectiveFrom, row.Reason, row.CreatedAt, row.CreatedBy));
    }
}

/// <summary>Who might already be the person being registered: the same phone (compared as <see cref="PhoneKeys"/>) or the same name.</summary>
internal static class DuplicateWorkers
{
    public const int MaxCandidates = 10;

    public static async Task<IReadOnlyList<DuplicateCandidate>> FindAsync(
        WorkforceDbContext db, string? phoneKey, string? name, CancellationToken cancellationToken)
    {
        var rows = await db.Workers.AsNoTracking()
            .Where(worker => (phoneKey != null && worker.PhoneKey == phoneKey)
                             || (name != null && (worker.NameAr == name || worker.NameEn == name)))
            .OrderBy(worker => worker.Id)
            .Take(MaxCandidates)
            .Select(worker => new
            {
                worker.Id, worker.NameAr, worker.NameEn, worker.TradeId, TradeNameAr = worker.Trade.NameAr, TradeNameEn = worker.Trade.NameEn,
                worker.Status, worker.Phone, worker.PhoneKey,
            })
            .ToListAsync(cancellationToken);

        // Only the last digits of a phone: enough to recognize the person, not to copy the number.
        return rows.Select(row => new DuplicateCandidate(
                row.Id, row.NameAr, row.NameEn, row.TradeId, row.TradeNameAr, row.TradeNameEn, row.Status.ToString(),
                row.PhoneKey is { Length: > 3 } digits ? digits[^3..] : null,
                phoneKey != null && row.PhoneKey == phoneKey,
                name != null && (row.NameAr == name || row.NameEn == name)))
            .ToList();
    }
}

/// <summary>Who hears about workforce events: the people who decide, never the person who acted.</summary>
internal static class WorkforceRecipients
{
    /// <summary>The active Executives.</summary>
    public static async Task<IReadOnlyList<int>> ExecutivesAsync(IUserDirectory users, int actorUserId, CancellationToken cancellationToken) =>
        (await users.ListActiveAsync([AccessRoles.Executive], cancellationToken))
            .Select(user => user.Id).Where(id => id != actorUserId).Distinct().Order().ToList();

    /// <summary>The project's managers and the active Executives: who reviews labor sheets and their corrections.</summary>
    public static async Task<IReadOnlyList<int>> ReviewersAsync(
        IProjectDirectory directory, IUserDirectory users, int projectId, int actorUserId, CancellationToken cancellationToken)
    {
        var managers = await directory.ManagerIdsAsync(projectId, cancellationToken);
        var executives = await users.ListActiveAsync([AccessRoles.Executive], cancellationToken);
        return managers.Concat(executives.Select(user => user.Id)).Where(id => id != actorUserId).Distinct().Order().ToList();
    }
}

/// <summary>The alert rows of a submitted labor sheet: one per reviewer (the project's managers and the Executives).</summary>
internal static class SheetAlerts
{
    /// <summary>Adds the rows with the sheet; saved by the caller, so a rolled-back submission tells nobody. Returns how many.</summary>
    public static async Task<int> AddAsync(
        WorkforceDbContext db, IProjectDirectory directory, IUserDirectory users, DailySheet sheet, int actorUserId, DateTime now,
        CancellationToken cancellationToken)
    {
        var recipients = await WorkforceRecipients.ReviewersAsync(directory, users, sheet.ProjectId, actorUserId, cancellationToken);
        db.SheetAlerts.AddRange(recipients.Select(recipient => new SheetAlert
        {
            Sheet = sheet,
            ProjectId = sheet.ProjectId,
            RecipientUserId = recipient,
            CreatedAt = now,
        }));
        return recipients.Count;
    }
}
