using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Data.Configurations;
using AlMotaheda.Modules.Subcontractors.Features.ContractItems;
using AlMotaheda.Modules.Subcontractors.Features.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Review;

/// <summary>
/// The review of a contract before it is used (17-engineer-workspace.md): its author submits it, someone else with
/// subcontractors Approve approves it or returns it with a note. The approval writes version 1, the original that
/// every later amendment keeps. Only while <c>Subcontractors:ContractReview</c> is <c>Required</c>.
/// </summary>
internal static class ContractReviewEndpoints
{
    internal sealed record ReviewRequest(string? Note, string? RowVersion);

    internal sealed record VersionView(int Id, int VersionNo, int? AmendmentId, decimal? EffectiveValue, ContractSnapshot? Terms, DateTime CreatedAt, SubPersonRef CreatedBy);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/projects/{projectId:int}/subcontracts/{contractId:int}/submit", SubmitAsync)
            .WithName("SubmitSubcontract")
            .WithSummary("Send a draft or returned contract for review (subcontractors Create or Edit); every line must name a work item of the project");

        api.MapPost("/projects/{projectId:int}/subcontracts/{contractId:int}/approve", ApproveAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.Approve)
            .WithName("ApproveSubcontract")
            .WithSummary("Approve a submitted contract (subcontractors Approve, not its author or submitter): its terms are frozen and version 1 is kept");

        api.MapPost("/projects/{projectId:int}/subcontracts/{contractId:int}/return", ReturnAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.Approve)
            .WithName("ReturnSubcontract")
            .WithSummary("Return a submitted contract to its author with a note (subcontractors Approve, not its author or submitter)");

        api.MapGet("/projects/{projectId:int}/subcontracts/{contractId:int}/versions", VersionsAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.View)
            .WithName("ListSubcontractVersions")
            .WithSummary("Every approved state of a contract, oldest first: the original and each approved amendment (money only with See money)");
    }

    internal static async Task<Results<Ok<SubcontractDetailView>, ValidationProblem, ProblemHttpResult>> SubmitAsync(
        int projectId,
        int contractId,
        ReviewRequest request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IProjectDirectory directory,
        IUserDirectory users,
        ContractDetails details,
        ContractGate gate,
        CompanyClock clock,
        SubcontractorsLog log,
        CancellationToken cancellationToken)
    {
        if (SubCaller.From(httpContext.User) is not { } caller || !ItemPermissions.CanWrite(caller))
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return SubcontractorsProblems.CompletedProject();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return SubcontractorsProblems.TryAgainLater();
        }

        var contract = await db.SubContracts.SingleOrDefaultAsync(candidate => candidate.Id == contractId && candidate.ProjectId == projectId, cancellationToken);
        if (contract is null)
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        if (!gate.ReviewRequired || contract.Review is not (ContractReview.Draft or ContractReview.Returned))
        {
            return SubcontractorsProblems.WrongStatus("Only a draft or returned contract can be submitted for review.");
        }

        if (ContractGate.MaySubmit(contract.CreatedBy, caller.UserId, caller.Can(PermissionAction.Edit)) is { } notTheirs)
        {
            return notTheirs;
        }

        // A contract is tied to the project's real work: a main item, and every line on an item of the project.
        var lines = await db.ContractItems.AsNoTracking().Where(item => item.ContractId == contractId)
            .Select(item => new { item.Id, item.ProjectItemId }).ToListAsync(cancellationToken);
        if (contract.ProjectItemId is null)
        {
            errors.Add("projectItemId", "Choose the main work item of the contract before submitting it.");
        }

        if (lines.Count == 0)
        {
            errors.Add("items", "Add at least one contract line before submitting.");
        }
        else if (lines.Where(line => line.ProjectItemId is null).Select(line => line.Id).ToList() is { Count: > 0 } unlinked)
        {
            errors.Add("items", $"Every line must name a work item of the project. Not linked: {string.Join(", ", unlinked)}.");
        }

        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        if (await gate.LinesMatchValueAsync(contract, cancellationToken) is { } mismatch)
        {
            return mismatch;
        }

        var now = clock.UtcNow;
        contract.Review = ContractReviews.Move(contract.Review, ContractReview.Submitted);
        contract.SubmittedAt = now;
        contract.SubmittedBy = caller.UserId;
        contract.ReviewedAt = null;
        contract.ReviewedBy = null;
        db.Entry(contract).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var recipients = await SubcontractAlerts.RecipientsAsync(directory, users, projectId, caller.UserId, withAccountants: false, cancellationToken);
        await SubcontractAlerts.AddAsync(db, projectId, contractId, contractId, SubcontractAlertStages.ContractSubmitted, recipients, now, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.ContractReviewed(caller.UserId, projectId, contractId, nameof(ContractReview.Submitted));

        return TypedResults.Ok((await details.LoadAsync(projectId, contractId, caller.SeesMoney, cancellationToken))!);
    }

    internal static Task<Results<Ok<SubcontractDetailView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int projectId, int contractId, ReviewRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        ContractDetails details, ContractGate gate, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(ContractReview.Approved, projectId, contractId, request, httpContext, db, access, details, gate, clock, log, cancellationToken);

    internal static Task<Results<Ok<SubcontractDetailView>, ValidationProblem, ProblemHttpResult>> ReturnAsync(
        int projectId, int contractId, ReviewRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        ContractDetails details, ContractGate gate, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(ContractReview.Returned, projectId, contractId, request, httpContext, db, access, details, gate, clock, log, cancellationToken);

    private static async Task<Results<Ok<SubcontractDetailView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        ContractReview outcome,
        int projectId,
        int contractId,
        ReviewRequest request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        ContractDetails details,
        ContractGate gate,
        CompanyClock clock,
        SubcontractorsLog log,
        CancellationToken cancellationToken)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == ContractReview.Approved
            ? Input.OptionalText(request.Note, SubContractConfiguration.ReviewNoteMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, SubContractConfiguration.ReviewNoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return SubcontractorsProblems.CompletedProject();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return SubcontractorsProblems.TryAgainLater();
        }

        var contract = await db.SubContracts.SingleOrDefaultAsync(candidate => candidate.Id == contractId && candidate.ProjectId == projectId, cancellationToken);
        if (contract is null)
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        // Independent review: whoever wrote or sent the contract never decides it.
        if (contract.CreatedBy == caller.UserId || contract.SubmittedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Contract{outcome}", "reviewing own contract");
            return SubcontractorsProblems.ReviewerIsRecorder();
        }

        if (!gate.ReviewRequired || contract.Review != ContractReview.Submitted)
        {
            return SubcontractorsProblems.WrongStatus("Only a submitted contract can be approved or returned.");
        }

        if (outcome == ContractReview.Approved && await gate.LinesMatchValueAsync(contract, cancellationToken) is { } mismatch)
        {
            return mismatch;
        }

        var now = clock.UtcNow;
        contract.Review = ContractReviews.Move(contract.Review, outcome);
        contract.ReviewedAt = now;
        contract.ReviewedBy = caller.UserId;
        contract.ReviewNote = note;
        db.Entry(contract).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var author = contract.SubmittedBy ?? contract.CreatedBy;
        await SubcontractAlerts.AddAsync(
            db, projectId, contractId, contractId,
            outcome == ContractReview.Approved ? SubcontractAlertStages.ContractApproved : SubcontractAlertStages.ContractReturned,
            [author], now, cancellationToken);

        try
        {
            if (outcome == ContractReview.Approved)
            {
                await ContractSnapshots.AddAsync(db, contract, null, caller.UserId, now, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ContractVersionConfiguration.NumberIndex))
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.ContractReviewed(caller.UserId, projectId, contractId, outcome.ToString());

        return TypedResults.Ok((await details.LoadAsync(projectId, contractId, caller.SeesMoney, cancellationToken))!);
    }

    internal sealed record VersionsResponse(IReadOnlyList<VersionView> Items);

    internal static async Task<Results<Ok<VersionsResponse>, ProblemHttpResult>> VersionsAsync(
        int projectId,
        int contractId,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (!await db.SubContracts.AnyAsync(contract => contract.Id == contractId && contract.ProjectId == projectId, cancellationToken))
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        var versions = await db.ContractVersions.AsNoTracking()
            .Where(version => version.ContractId == contractId && version.ProjectId == projectId)
            .OrderBy(version => version.VersionNo)
            .ToListAsync(cancellationToken);
        var people = await users.FindAsync(versions.Select(version => version.CreatedBy).Distinct().ToList(), cancellationToken);

        // Without See money the terms are left out: they are prices.
        return TypedResults.Ok(new VersionsResponse(versions
            .Select(version => new VersionView(
                version.Id, version.VersionNo, version.AmendmentId, caller.SeesMoney ? version.EffectiveValue : null,
                caller.SeesMoney ? ContractSnapshots.Read(version.Snapshot) : null, version.CreatedAt, SubPersonRef.From(version.CreatedBy, people)))
            .ToList()));
    }
}
