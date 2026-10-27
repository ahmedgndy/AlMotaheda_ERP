using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Data.Configurations;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Contract;

internal sealed record CertificateEventView(string Action, decimal Amount, string? Note, DateTime At, int By);

/// <param name="CumulativeApproved">The approved total up to this certificate, in number order.</param>
/// <param name="ExceedsContract">Approved past the contract value, or waiting and approving it would go past it. A flag, never a block.</param>
/// <param name="DocumentCount">Archive documents linked to it (the evidence).</param>
internal sealed record CertificateView(
    int Id,
    int Number,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    decimal Amount,
    string? ClientReference,
    string? Notes,
    string Status,
    decimal CumulativeApproved,
    bool ExceedsContract,
    int DocumentCount,
    DateTime SubmittedAt,
    int SubmittedBy,
    DateTime? DecidedAt,
    int? DecidedBy,
    IReadOnlyList<CertificateEventView>? History,
    string RowVersion);

internal sealed record CertificateListView(CertificateTotals Totals, IReadOnlyList<CertificateView> Items);

/// <summary>
/// Client payment certificates (المستخلصات) of a project: <c>/api/projects/{pid}/client-certificates</c>. Every
/// endpoint needs income View and income See money (by default the Executive and the Accountant; anyone else only
/// when an Executive grants it), checked here on the server. Recording and correcting need income Create; deciding
/// needs income Approve and is never done by the person who recorded it.
/// </summary>
internal static class ClientCertificateEndpoints
{
    internal sealed record CertificateBody(
        string? PeriodFrom, string? PeriodTo, decimal? Amount, string? ClientReference, string? Notes, string? IdempotencyKey, string? RowVersion);

    internal sealed record DecisionBody(string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder projects)
    {
        projects.MapGet("/{projectId:int}/client-certificates", ListAsync)
            .RequirePermission(ContractAccess.IncomeModule, PermissionAction.View)
            .WithName("ListClientCertificates")
            .WithSummary("The client certificates of a project with the certified total against the contract value (income View + See money)");

        projects.MapGet("/{projectId:int}/client-certificates/{certificateId:int}", GetAsync)
            .RequirePermission(ContractAccess.IncomeModule, PermissionAction.View)
            .WithName("GetClientCertificate")
            .WithSummary("One client certificate with its review history");

        projects.MapPost("/{projectId:int}/client-certificates", RecordAsync)
            .RequirePermission(ContractAccess.IncomeModule, PermissionAction.Create)
            .WithName("RecordClientCertificate")
            .WithSummary("Record a client certificate for a period; it waits for review by someone else");

        projects.MapPut("/{projectId:int}/client-certificates/{certificateId:int}", ResubmitAsync)
            .RequirePermission(ContractAccess.IncomeModule, PermissionAction.Create)
            .WithName("ResubmitClientCertificate")
            .WithSummary("Correct a returned certificate and send it for review again");

        foreach (var (action, outcome) in new[]
                 {
                     ("approve", CertificateStatus.Approved), ("return", CertificateStatus.Returned), ("reject", CertificateStatus.Rejected),
                 })
        {
            projects.MapPost($"/{{projectId:int}}/client-certificates/{{certificateId:int}}/{action}",
                    (int projectId, int certificateId, DecisionBody body, HttpContext http, ProjectsDbContext db, IProjectAccess access,
                        IRecordDocuments documents, CompanyClock clock, ProjectsLog log, CancellationToken ct) =>
                        DecideAsync(outcome, projectId, certificateId, body, http, db, access, documents, clock, log, ct))
                .RequirePermission(ContractAccess.IncomeModule, PermissionAction.Approve)
                .WithName($"{char.ToUpperInvariant(action[0])}{action[1..]}ClientCertificate")
                .WithSummary($"Decide a client certificate: {action} (income Approve, never its recorder)");
        }
    }

    /// <summary>income View and income See money: the amounts are the whole record.</summary>
    internal static bool SeesCertificates(ProjectCaller caller) =>
        caller.Principal.HasPermission(ContractAccess.IncomeModule, PermissionAction.View) && ContractAccess.SeesValue(caller);

    internal static async Task<Results<Ok<CertificateListView>, ProblemHttpResult>> ListAsync(
        int projectId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, IRecordDocuments documents,
        CancellationToken cancellationToken)
    {
        if (await CheckAsync(httpContext, projectId, access, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        return TypedResults.Ok(await LoadListAsync(db, documents, projectId, cancellationToken));
    }

    internal static async Task<Results<Ok<CertificateView>, ProblemHttpResult>> GetAsync(
        int projectId, int certificateId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, IRecordDocuments documents,
        CancellationToken cancellationToken)
    {
        if (await CheckAsync(httpContext, projectId, access, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        var view = await LoadOneAsync(db, documents, projectId, certificateId, cancellationToken);
        return view is null ? ContractProblems.CertificateNotFound() : TypedResults.Ok(view);
    }

    internal static async Task<Results<Created<CertificateView>, Ok<CertificateView>, ValidationProblem, ProblemHttpResult>> RecordAsync(
        int projectId, CertificateBody request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, IRecordDocuments documents,
        CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (await CheckAsync(httpContext, projectId, access, cancellationToken, write: true) is { } refusal)
        {
            return refusal;
        }

        var caller = ProjectCaller.From(httpContext.User)!;
        var errors = new ValidationErrors();
        var fields = Parse(request, errors);
        Guid? idempotencyKey = null;
        if (Input.Clean(request.IdempotencyKey) is { } key)
        {
            if (Guid.TryParse(key, out var parsed) && parsed != Guid.Empty)
            {
                idempotencyKey = parsed;
            }
            else
            {
                errors.Add("idempotencyKey", "The idempotency key must be a GUID.");
            }
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (idempotencyKey is { } resend
            && await db.ClientCertificates.AsNoTracking()
                .Where(row => row.SubmittedBy == caller.UserId && row.IdempotencyKey == resend)
                .Select(row => new { row.Id, row.ProjectId })
                .SingleOrDefaultAsync(cancellationToken) is { } first)
        {
            return first.ProjectId == projectId
                ? TypedResults.Ok((await LoadOneAsync(db, documents, projectId, first.Id, cancellationToken))!)
                : WorkspaceProblems.Conflict(WorkspaceProblems.IdempotencyKeyReused, "This idempotency key was used for another project.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var number = (await db.ClientCertificates.Where(row => row.ProjectId == projectId).MaxAsync(row => (int?)row.Number, cancellationToken) ?? 0) + 1;
        var now = clock.UtcNow;
        var certificate = new ClientCertificate
        {
            ProjectId = projectId,
            Number = number,
            PeriodFrom = fields!.Value.From,
            PeriodTo = fields.Value.To,
            Amount = fields.Value.Amount,
            ClientReference = fields.Value.Reference,
            Notes = fields.Value.Notes,
            SubmittedAt = now,
            SubmittedBy = caller.UserId,
            IdempotencyKey = idempotencyKey,
        };
        certificate.Events.Add(new ClientCertificateEvent { Action = CertificateAction.Submitted, Amount = certificate.Amount, At = now, By = caller.UserId });
        db.ClientCertificates.Add(certificate);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ClientCertificateConfiguration.NumberIndex))
        {
            return ContractProblems.CertificateNumberTaken();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ClientCertificateConfiguration.IdempotencyIndex))
        {
            return WorkspaceProblems.Conflict(WorkspaceProblems.IdempotencyKeyReused, "This certificate was already recorded. Load it again.");
        }

        await transaction.CommitAsync(cancellationToken);
        log.CertificateRecorded(caller.UserId, projectId, certificate.Id);

        var view = await LoadOneAsync(db, documents, projectId, certificate.Id, cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/client-certificates/{certificate.Id}", view!);
    }

    internal static async Task<Results<Ok<CertificateView>, ValidationProblem, ProblemHttpResult>> ResubmitAsync(
        int projectId, int certificateId, CertificateBody request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access,
        IRecordDocuments documents, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (await CheckAsync(httpContext, projectId, access, cancellationToken, write: true) is { } refusal)
        {
            return refusal;
        }

        var caller = ProjectCaller.From(httpContext.User)!;
        var errors = new ValidationErrors();
        var fields = Parse(request, errors);
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var certificate = await db.ClientCertificates.SingleOrDefaultAsync(
            row => row.Id == certificateId && row.ProjectId == projectId, cancellationToken);
        if (certificate is null)
        {
            return ContractProblems.CertificateNotFound();
        }

        // Only a returned certificate is corrected; a waiting one is decided first, a decided one is final.
        if (certificate.Status != CertificateStatus.Returned)
        {
            return WorkspaceProblems.WrongStatus($"Only a returned certificate is corrected and sent again. This one is {certificate.Status}.");
        }

        certificate.Move(CertificateStatus.Submitted);
        certificate.PeriodFrom = fields!.Value.From;
        certificate.PeriodTo = fields.Value.To;
        certificate.Amount = fields.Value.Amount;
        certificate.ClientReference = fields.Value.Reference;
        certificate.Notes = fields.Value.Notes;
        certificate.SubmittedAt = clock.UtcNow;
        certificate.SubmittedBy = caller.UserId;
        certificate.DecidedAt = null;
        certificate.DecidedBy = null;
        db.ClientCertificateEvents.Add(new ClientCertificateEvent
        {
            CertificateId = certificate.Id, Action = CertificateAction.Resubmitted, Amount = certificate.Amount, At = clock.UtcNow, By = caller.UserId,
        });
        db.Entry(certificate).Property(row => row.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.CertificateMoved(caller.UserId, projectId, certificate.Id, certificate.Status.ToString());
        return TypedResults.Ok((await LoadOneAsync(db, documents, projectId, certificate.Id, cancellationToken))!);
    }

    private static async Task<Results<Ok<CertificateView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        CertificateStatus outcome, int projectId, int certificateId, DecisionBody body, HttpContext httpContext, ProjectsDbContext db,
        IProjectAccess access, IRecordDocuments documents, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (await CheckAsync(httpContext, projectId, access, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        var caller = ProjectCaller.From(httpContext.User)!;
        var errors = new ValidationErrors();
        var note = outcome == CertificateStatus.Approved
            ? Input.OptionalText(body.Note, ContractTermLimits.NoteMaxLength, errors, "note", "The note")
            : Input.RequiredText(body.Note, ContractTermLimits.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var certificate = await db.ClientCertificates.SingleOrDefaultAsync(
            row => row.Id == certificateId && row.ProjectId == projectId, cancellationToken);
        if (certificate is null)
        {
            return ContractProblems.CertificateNotFound();
        }

        if (certificate.SubmittedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Decide{nameof(ClientCertificate)}", "deciding own certificate");
            return WorkspaceProblems.ReviewerIsRecorder();
        }

        if (certificate.Status != CertificateStatus.Submitted)
        {
            return WorkspaceProblems.WrongStatus($"Only a certificate waiting for review is decided. This one is {certificate.Status}.");
        }

        var now = clock.UtcNow;
        certificate.Move(outcome);
        certificate.DecidedAt = now;
        certificate.DecidedBy = caller.UserId;
        var action = outcome switch
        {
            CertificateStatus.Approved => CertificateAction.Approved,
            CertificateStatus.Returned => CertificateAction.Returned,
            _ => CertificateAction.Rejected,
        };
        db.ClientCertificateEvents.Add(new ClientCertificateEvent
        {
            CertificateId = certificate.Id, Action = action, Amount = certificate.Amount, Note = note, At = now, By = caller.UserId,
        });
        db.Entry(certificate).Property(row => row.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.CertificateMoved(caller.UserId, projectId, certificate.Id, outcome.ToString());
        return TypedResults.Ok((await LoadOneAsync(db, documents, projectId, certificate.Id, cancellationToken))!);
    }

    /// <summary>The permission and scope checks every certificate endpoint shares. Returns the problem, or null to go ahead.</summary>
    private static async Task<ProblemHttpResult?> CheckAsync(
        HttpContext httpContext, int projectId, IProjectAccess access, CancellationToken cancellationToken, bool write = false)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (!SeesCertificates(caller))
        {
            return ContractProblems.CertificatesHidden();
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        return write && project.WritesBlocked ? ProjectProblems.CompletedProject() : null;
    }

    private static (DateOnly From, DateOnly To, decimal Amount, string? Reference, string? Notes)? Parse(CertificateBody request, ValidationErrors errors)
    {
        var from = Input.RequiredDate(request.PeriodFrom, errors, "periodFrom", "The start of the period");
        var to = Input.RequiredDate(request.PeriodTo, errors, "periodTo", "The end of the period");
        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The certified amount");
        var reference = Input.OptionalText(request.ClientReference, ClientCertificateConfiguration.ReferenceMaxLength, errors, "clientReference", "The client reference");
        var notes = Input.OptionalText(request.Notes, ClientCertificateConfiguration.NotesMaxLength, errors, "notes", "The notes");
        if (from is { } start && to is { } end && end < start)
        {
            errors.Add("periodTo", "The period can't end before it starts.");
        }

        return errors.HasErrors ? null : (from!.Value, to!.Value, amount!.Value, reference, notes);
    }

    internal static async Task<CertificateListView> LoadListAsync(
        ProjectsDbContext db, IRecordDocuments documents, int projectId, CancellationToken cancellationToken)
    {
        var value = await db.ProjectContracts.AsNoTracking()
            .Where(contract => contract.ProjectId == projectId)
            .Select(contract => contract.AwardOrderValue)
            .SingleOrDefaultAsync(cancellationToken);
        var rows = await db.ClientCertificates.AsNoTracking()
            .Where(certificate => certificate.ProjectId == projectId)
            .OrderByDescending(certificate => certificate.Number)
            .ToListAsync(cancellationToken);
        var totals = CertificateFigures.Compute(value, rows.Select(row => new CertificateRow(row.Id, row.Number, row.Status, row.Amount)));
        var counts = await documents.CountAsync(ProjectRecordKinds.ClientCertificate, rows.Select(row => row.Id).ToList(), cancellationToken);
        var positions = totals.Positions.ToDictionary(position => position.Id);
        return new CertificateListView(totals, rows.Select(row => ViewOf(row, positions[row.Id], counts.GetValueOrDefault(row.Id), null)).ToList());
    }

    private static async Task<CertificateView?> LoadOneAsync(
        ProjectsDbContext db, IRecordDocuments documents, int projectId, int certificateId, CancellationToken cancellationToken)
    {
        var list = await LoadListAsync(db, documents, projectId, cancellationToken);
        if (list.Items.SingleOrDefault(item => item.Id == certificateId) is not { } item)
        {
            return null;
        }

        var history = await db.ClientCertificateEvents.AsNoTracking()
            .Where(entry => entry.CertificateId == certificateId)
            .OrderBy(entry => entry.Id)
            .Select(entry => new CertificateEventView(entry.Action.ToString(), entry.Amount, entry.Note, entry.At, entry.By))
            .ToListAsync(cancellationToken);
        return item with { History = history };
    }

    private static CertificateView ViewOf(ClientCertificate row, CertificatePosition position, int documentCount, IReadOnlyList<CertificateEventView>? history) => new(
        row.Id, row.Number, row.PeriodFrom, row.PeriodTo, row.Amount, row.ClientReference, row.Notes, row.Status.ToString(),
        position.CumulativeApproved, position.ExceedsContract, documentCount, row.SubmittedAt, row.SubmittedBy, row.DecidedAt, row.DecidedBy,
        history, RowVersions.Format(row.RowVersion));
}
