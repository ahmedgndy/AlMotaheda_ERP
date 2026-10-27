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

/// <summary>Who may do what with the client contract. The <c>income</c> permission module guards its money.</summary>
internal static class ContractAccess
{
    public const string IncomeModule = "income";

    /// <summary>Writes the terms directly: an Executive, or a holder of income Edit (by default the Accountant).</summary>
    public static bool CanEdit(ProjectCaller caller) =>
        caller.IsExecutive || caller.Principal.HasPermission(IncomeModule, PermissionAction.Edit);

    /// <summary>Sees the assignment-order value: income See money.</summary>
    public static bool SeesValue(ProjectCaller caller) => caller.Principal.HasPermission(IncomeModule, PermissionAction.SeeMoney);

    /// <summary>Asks for a change or an extension: whoever may edit the project (its manager) or record income.</summary>
    public static bool CanRequest(ProjectCaller caller) =>
        CanEdit(caller)
        || caller.Can(PermissionAction.Edit)
        || caller.Principal.HasPermission(IncomeModule, PermissionAction.Create);
}

/// <summary>The contract terms as sent and as stored. A field left empty is "none".</summary>
internal sealed record ContractTerms(
    string? FundingSource,
    string? SupervisingAuthority,
    string? AwardOrderNo,
    DateOnly? AwardOrderDate,
    decimal? AwardOrderValue,
    DateOnly? ContractDate,
    int? DurationDays,
    DateOnly? SiteHandoverDate)
{
    /// <summary>The body fields every contract form sends.</summary>
    internal record Form(
        string? FundingSource,
        string? SupervisingAuthority,
        string? AwardOrderNo,
        string? AwardOrderDate,
        decimal? AwardOrderValue,
        string? ContractDate,
        int? DurationDays,
        string? SiteHandoverDate);

    public static ContractTerms? Parse(Form form, ValidationErrors errors)
    {
        var funding = Input.OptionalText(form.FundingSource, ContractTermLimits.PartyMaxLength, errors, "fundingSource", "The funding source");
        var supervisor = Input.OptionalText(form.SupervisingAuthority, ContractTermLimits.PartyMaxLength, errors, "supervisingAuthority", "The supervising authority");
        var orderNo = Input.OptionalText(form.AwardOrderNo, ContractTermLimits.AwardOrderNoMaxLength, errors, "awardOrderNo", "The assignment order number");
        var orderDate = Input.OptionalDate(form.AwardOrderDate, errors, "awardOrderDate", "The assignment order date");
        var value = NumberInput.OptionalMoney(form.AwardOrderValue, errors, "awardOrderValue", "The assignment order value");
        var contractDate = Input.OptionalDate(form.ContractDate, errors, "contractDate", "The contract date");
        var handover = Input.OptionalDate(form.SiteHandoverDate, errors, "siteHandoverDate", "The site handover date");
        if (form.DurationDays is { } days && days is < 1 or > ContractTermLimits.MaxDays)
        {
            errors.Add("durationDays", $"The duration must be between 1 and {ContractTermLimits.MaxDays} days.");
        }

        return errors.HasErrors
            ? null
            : new ContractTerms(funding, supervisor, orderNo, orderDate, value, contractDate, form.DurationDays, handover);
    }

    public static ContractTerms Of(ProjectContract? contract) => contract is null
        ? new ContractTerms(null, null, null, null, null, null, null, null)
        : new ContractTerms(contract.FundingSource, contract.SupervisingAuthority, contract.AwardOrderNo, contract.AwardOrderDate,
            contract.AwardOrderValue, contract.ContractDate, contract.DurationDays, contract.SiteHandoverDate);

    /// <summary>A change request names only the fields it changes; the others keep the stored value.</summary>
    public ContractTerms Over(ContractTerms stored) => new(
        FundingSource ?? stored.FundingSource,
        SupervisingAuthority ?? stored.SupervisingAuthority,
        AwardOrderNo ?? stored.AwardOrderNo,
        AwardOrderDate ?? stored.AwardOrderDate,
        AwardOrderValue ?? stored.AwardOrderValue,
        ContractDate ?? stored.ContractDate,
        DurationDays ?? stored.DurationDays,
        SiteHandoverDate ?? stored.SiteHandoverDate);

    public bool IsEmpty => this == new ContractTerms(null, null, null, null, null, null, null, null);

    public void WriteTo(ProjectContract contract)
    {
        contract.FundingSource = FundingSource;
        contract.SupervisingAuthority = SupervisingAuthority;
        contract.AwardOrderNo = AwardOrderNo;
        contract.AwardOrderDate = AwardOrderDate;
        contract.AwardOrderValue = AwardOrderValue;
        contract.ContractDate = ContractDate;
        contract.DurationDays = DurationDays;
        contract.SiteHandoverDate = SiteHandoverDate;
    }

    /// <summary>The value is left out (null) for a caller without income See money.</summary>
    public ContractTerms ForCaller(bool seesValue) => seesValue ? this : this with { AwardOrderValue = null };
}

internal sealed record ExtensionView(
    int Id, int Days, string Reason, string? Reference, string Status,
    DateTime RequestedAt, int RequestedBy, DateTime? DecidedAt, int? DecidedBy, string? DecisionNote, string RowVersion)
{
    public static ExtensionView Of(ProjectExtension extension) => new(
        extension.Id, extension.Days, extension.Reason, extension.Reference, extension.Status.ToString(),
        extension.RequestedAt, extension.RequestedBy, extension.DecidedAt, extension.DecidedBy, extension.DecisionNote,
        RowVersions.Format(extension.RowVersion));
}

internal sealed record ChangeRequestView(
    int Id, ContractTerms Proposed, string Reason, string Status,
    DateTime RequestedAt, int RequestedBy, DateTime? DecidedAt, int? DecidedBy, string? DecisionNote, string RowVersion)
{
    public static ChangeRequestView Of(ContractChangeRequest request, bool seesValue) => new(
        request.Id,
        new ContractTerms(request.FundingSource, request.SupervisingAuthority, request.AwardOrderNo, request.AwardOrderDate,
            request.AwardOrderValue, request.ContractDate, request.DurationDays, request.SiteHandoverDate).ForCaller(seesValue),
        request.Reason, request.Status.ToString(), request.RequestedAt, request.RequestedBy, request.DecidedAt, request.DecidedBy,
        request.DecisionNote, RowVersions.Format(request.RowVersion));
}

/// <summary>The contract of one project as the screen shows it.</summary>
/// <param name="ExpectedEndDate">The project's own expected end (the project form), kept apart from the contract's planned completion.</param>
/// <param name="PlannedCompletionDate">Site handover + duration + approved extensions; null until both are recorded.</param>
/// <param name="RowVersion">Null until the terms are first saved.</param>
internal sealed record ContractView(
    int ProjectId,
    string? ContractNo,
    DateOnly ExpectedEndDate,
    ContractTerms Terms,
    bool SeesValue,
    int ApprovedExtensionDays,
    DateOnly? PlannedCompletionDate,
    ExtensionView? OpenExtension,
    ChangeRequestView? OpenChangeRequest,
    bool CanEdit,
    bool CanRequest,
    DateTime? UpdatedAt,
    int? UpdatedBy,
    string? RowVersion)
{
    public static async Task<ContractView> LoadAsync(ProjectsDbContext db, int projectId, ProjectCaller caller, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking()
            .Where(candidate => candidate.Id == projectId)
            .Select(candidate => new { candidate.ContractNo, candidate.EndDate })
            .SingleAsync(cancellationToken);
        var contract = await db.ProjectContracts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId, cancellationToken);
        var extensionDays = await db.ProjectExtensions.AsNoTracking()
            .Where(extension => extension.ProjectId == projectId && extension.Status == DecisionStatus.Approved)
            .SumAsync(extension => (int?)extension.Days, cancellationToken) ?? 0;
        var openExtension = await db.ProjectExtensions.AsNoTracking()
            .SingleOrDefaultAsync(extension => extension.ProjectId == projectId && extension.Status == DecisionStatus.Requested, cancellationToken);
        var openRequest = await db.ContractChangeRequests.AsNoTracking()
            .SingleOrDefaultAsync(request => request.ProjectId == projectId && request.Status == DecisionStatus.Requested, cancellationToken);

        var seesValue = ContractAccess.SeesValue(caller);
        return new ContractView(
            projectId,
            project.ContractNo,
            project.EndDate,
            ContractTerms.Of(contract).ForCaller(seesValue),
            seesValue,
            extensionDays,
            ContractSchedule.PlannedCompletion(contract?.SiteHandoverDate, contract?.DurationDays, extensionDays),
            openExtension is null ? null : ExtensionView.Of(openExtension),
            openRequest is null ? null : ChangeRequestView.Of(openRequest, seesValue),
            ContractAccess.CanEdit(caller),
            ContractAccess.CanRequest(caller),
            contract?.UpdatedAt,
            contract?.UpdatedBy,
            contract is null ? null : RowVersions.Format(contract.RowVersion));
    }
}

/// <summary>
/// The client contract of a project: <c>GET/PUT /api/projects/{pid}/contract</c>, its change requests and its
/// extensions. Every write is checked here, on the server: the terms by an Executive (re-checked in the database) or
/// income Edit; a change request or an extension by an Executive who did not ask for it.
/// </summary>
internal static class ContractEndpoints
{
    internal sealed record SaveRequest(
        string? FundingSource, string? SupervisingAuthority, string? AwardOrderNo, string? AwardOrderDate, decimal? AwardOrderValue,
        string? ContractDate, int? DurationDays, string? SiteHandoverDate, string? RowVersion)
        : ContractTerms.Form(FundingSource, SupervisingAuthority, AwardOrderNo, AwardOrderDate, AwardOrderValue, ContractDate, DurationDays, SiteHandoverDate);

    internal sealed record ChangeRequestBody(
        string? FundingSource, string? SupervisingAuthority, string? AwardOrderNo, string? AwardOrderDate, decimal? AwardOrderValue,
        string? ContractDate, int? DurationDays, string? SiteHandoverDate, string? Reason)
        : ContractTerms.Form(FundingSource, SupervisingAuthority, AwardOrderNo, AwardOrderDate, AwardOrderValue, ContractDate, DurationDays, SiteHandoverDate);

    internal sealed record ExtensionBody(int? Days, string? Reason, string? Reference);

    internal sealed record DecisionBody(string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder projects)
    {
        projects.MapGet("/{projectId:int}/contract", GetAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("GetProjectContract")
            .WithSummary("The client contract of a project: funding, supervisor, assignment order, dates, extensions; the value with income See money");

        projects.MapPut("/{projectId:int}/contract", SaveAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("SaveProjectContract")
            .WithSummary("Write the contract terms (Executive or income Edit); others send a change request");

        projects.MapGet("/{projectId:int}/contract/change-requests", ListChangeRequestsAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListContractChangeRequests")
            .WithSummary("Every change request of the contract, newest first");

        projects.MapPost("/{projectId:int}/contract/change-requests", RequestChangeAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("RequestContractChange")
            .WithSummary("Ask an Executive to change the contract terms (only the fields sent change), with a reason");

        projects.MapPost("/{projectId:int}/contract-change-requests/{requestId:int}/approve", (int projectId, int requestId, DecisionBody body,
                HttpContext http, ProjectsDbContext db, IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken ct) =>
                DecideChangeAsync(DecisionStatus.Approved, projectId, requestId, body, http, db, access, gate, clock, log, ct))
            .RequireExecutive()
            .WithName("ApproveContractChange")
            .WithSummary("Approve a contract change (Executive, not its requester): the proposed terms are written");

        projects.MapPost("/{projectId:int}/contract-change-requests/{requestId:int}/reject", (int projectId, int requestId, DecisionBody body,
                HttpContext http, ProjectsDbContext db, IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken ct) =>
                DecideChangeAsync(DecisionStatus.Rejected, projectId, requestId, body, http, db, access, gate, clock, log, ct))
            .RequireExecutive()
            .WithName("RejectContractChange")
            .WithSummary("Reject a contract change with a note (Executive, not its requester)");

        projects.MapGet("/{projectId:int}/extensions", ListExtensionsAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListProjectExtensions")
            .WithSummary("Every extension of the contract duration, requested, approved and rejected, newest first");

        projects.MapPost("/{projectId:int}/extensions", RequestExtensionAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("RequestProjectExtension")
            .WithSummary("Ask for an extension of the contract duration (days and reason); an Executive decides");

        projects.MapPost("/{projectId:int}/extensions/{extensionId:int}/approve", (int projectId, int extensionId, DecisionBody body,
                HttpContext http, ProjectsDbContext db, IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken ct) =>
                DecideExtensionAsync(DecisionStatus.Approved, projectId, extensionId, body, http, db, access, gate, clock, log, ct))
            .RequireExecutive()
            .WithName("ApproveProjectExtension")
            .WithSummary("Approve an extension (Executive, not its requester): its days move the planned completion");

        projects.MapPost("/{projectId:int}/extensions/{extensionId:int}/reject", (int projectId, int extensionId, DecisionBody body,
                HttpContext http, ProjectsDbContext db, IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken ct) =>
                DecideExtensionAsync(DecisionStatus.Rejected, projectId, extensionId, body, http, db, access, gate, clock, log, ct))
            .RequireExecutive()
            .WithName("RejectProjectExtension")
            .WithSummary("Reject an extension with a note (Executive, not its requester)");
    }

    internal static async Task<Results<Ok<ContractView>, ProblemHttpResult>> GetAsync(
        int projectId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        return TypedResults.Ok(await ContractView.LoadAsync(db, projectId, caller, cancellationToken));
    }

    internal static async Task<Results<Ok<ContractView>, ValidationProblem, ProblemHttpResult>> SaveAsync(
        int projectId, SaveRequest request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, ExecutiveGate gate,
        CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (!ContractAccess.CanEdit(caller))
        {
            log.ActionRefused(caller.UserId, "SaveProjectContract", "neither Executive nor income Edit");
            return ContractProblems.EditNotAllowed();
        }

        var errors = new ValidationErrors();
        var terms = ContractTerms.Parse(request, errors);
        byte[]? rowVersion = null;
        if (!string.IsNullOrWhiteSpace(request.RowVersion))
        {
            rowVersion = RowVersions.Parse(request.RowVersion, errors);
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        // An Executive's role in the token can be 15 minutes old: re-checked in the database, like membership changes.
        if (caller.IsExecutive && await gate.CheckAsync(httpContext.User, "SaveProjectContract", cancellationToken) is { } notExecutive)
        {
            return notExecutive;
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        var contract = await db.ProjectContracts.SingleOrDefaultAsync(row => row.ProjectId == projectId, cancellationToken);
        if (contract is null)
        {
            contract = new ProjectContract { ProjectId = projectId };
            db.ProjectContracts.Add(contract);
        }
        else
        {
            if (rowVersion is null)
            {
                errors.Add("rowVersion", "rowVersion is required. Send the value from your last read of this contract.");
                return ProjectProblems.Validation(errors);
            }

            db.Entry(contract).Property(row => row.RowVersion).OriginalValue = rowVersion;
        }

        // Someone who can't see the value can't overwrite it with an empty field.
        var written = ContractAccess.SeesValue(caller) ? terms! : terms! with { AwardOrderValue = contract.AwardOrderValue };
        written.WriteTo(contract);
        contract.UpdatedAt = clock.UtcNow;
        contract.UpdatedBy = caller.UserId;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, "PK_ProjectContract"))
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.ContractSaved(caller.UserId, projectId);
        return TypedResults.Ok(await ContractView.LoadAsync(db, projectId, caller, cancellationToken));
    }

    internal static async Task<Results<Ok<IReadOnlyList<ChangeRequestView>>, ProblemHttpResult>> ListChangeRequestsAsync(
        int projectId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        var seesValue = ContractAccess.SeesValue(caller);
        var rows = await db.ContractChangeRequests.AsNoTracking()
            .Where(request => request.ProjectId == projectId)
            .OrderByDescending(request => request.Id)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<ChangeRequestView>>(rows.Select(row => ChangeRequestView.Of(row, seesValue)).ToList());
    }

    internal static async Task<Results<Created<ChangeRequestView>, ValidationProblem, ProblemHttpResult>> RequestChangeAsync(
        int projectId, ChangeRequestBody request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access,
        CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (!ContractAccess.CanRequest(caller))
        {
            log.ActionRefused(caller.UserId, "RequestContractChange", "may not ask for contract changes");
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var proposed = ContractTerms.Parse(request, errors);
        var reason = Input.RequiredText(request.Reason, ContractTermLimits.ReasonMaxLength, errors, "reason", "The reason");
        if (proposed is not null && proposed.AwardOrderValue is not null && !ContractAccess.SeesValue(caller))
        {
            errors.Add("awardOrderValue", "Only someone who may see income amounts proposes a new contract value.");
        }
        else if (proposed is { IsEmpty: true })
        {
            errors.Add("fundingSource", "Name at least one term to change.");
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        var change = new ContractChangeRequest
        {
            ProjectId = projectId,
            Reason = reason!,
            RequestedAt = clock.UtcNow,
            RequestedBy = caller.UserId,
            FundingSource = proposed!.FundingSource,
            SupervisingAuthority = proposed.SupervisingAuthority,
            AwardOrderNo = proposed.AwardOrderNo,
            AwardOrderDate = proposed.AwardOrderDate,
            AwardOrderValue = proposed.AwardOrderValue,
            ContractDate = proposed.ContractDate,
            DurationDays = proposed.DurationDays,
            SiteHandoverDate = proposed.SiteHandoverDate,
        };
        db.ContractChangeRequests.Add(change);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ContractChangeRequestConfiguration.OneOpenIndex))
        {
            return ContractProblems.ChangeRequestAlreadyOpen();
        }

        log.ContractChangeRequested(caller.UserId, projectId, change.Id);
        return TypedResults.Created(
            $"/api/projects/{projectId}/contract/change-requests", ChangeRequestView.Of(change, ContractAccess.SeesValue(caller)));
    }

    private static async Task<Results<Ok<ContractView>, ValidationProblem, ProblemHttpResult>> DecideChangeAsync(
        DecisionStatus outcome, int projectId, int requestId, DecisionBody body, HttpContext httpContext, ProjectsDbContext db,
        IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = DecisionNote(outcome, body.Note, errors);
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, $"Decide{nameof(ContractChangeRequest)}", cancellationToken) is { } notExecutive)
        {
            return notExecutive;
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var change = await db.ContractChangeRequests.SingleOrDefaultAsync(
            candidate => candidate.Id == requestId && candidate.ProjectId == projectId, cancellationToken);
        if (change is null)
        {
            return ContractProblems.ChangeRequestNotFound();
        }

        if (change.RequestedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Decide{nameof(ContractChangeRequest)}", "deciding own request");
            return WorkspaceProblems.ReviewerIsRecorder();
        }

        if (change.Status != DecisionStatus.Requested)
        {
            return WorkspaceProblems.WrongStatus($"This change request was already decided: {change.Status}.");
        }

        change.Decide(outcome, caller.UserId, clock.UtcNow, note);
        db.Entry(change).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        if (outcome == DecisionStatus.Approved)
        {
            var contract = await db.ProjectContracts.SingleOrDefaultAsync(row => row.ProjectId == projectId, cancellationToken);
            if (contract is null)
            {
                contract = new ProjectContract { ProjectId = projectId };
                db.ProjectContracts.Add(contract);
            }

            var proposed = new ContractTerms(change.FundingSource, change.SupervisingAuthority, change.AwardOrderNo, change.AwardOrderDate,
                change.AwardOrderValue, change.ContractDate, change.DurationDays, change.SiteHandoverDate);
            proposed.Over(ContractTerms.Of(contract)).WriteTo(contract);
            contract.UpdatedAt = clock.UtcNow;
            contract.UpdatedBy = caller.UserId;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.ContractChangeDecided(caller.UserId, projectId, change.Id, outcome.ToString());
        return TypedResults.Ok(await ContractView.LoadAsync(db, projectId, caller, cancellationToken));
    }

    internal static async Task<Results<Ok<IReadOnlyList<ExtensionView>>, ProblemHttpResult>> ListExtensionsAsync(
        int projectId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CancellationToken cancellationToken)
    {
        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        var rows = await db.ProjectExtensions.AsNoTracking()
            .Where(extension => extension.ProjectId == projectId)
            .OrderByDescending(extension => extension.Id)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<ExtensionView>>(rows.Select(ExtensionView.Of).ToList());
    }

    internal static async Task<Results<Created<ExtensionView>, ValidationProblem, ProblemHttpResult>> RequestExtensionAsync(
        int projectId, ExtensionBody request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access,
        CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (!ContractAccess.CanRequest(caller))
        {
            log.ActionRefused(caller.UserId, "RequestProjectExtension", "may not ask for extensions");
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.Days is not { } days || days is < 1 or > ContractTermLimits.MaxDays)
        {
            errors.Add("days", $"The extension is a whole number of days between 1 and {ContractTermLimits.MaxDays}.");
        }

        var reason = Input.RequiredText(request.Reason, ContractTermLimits.ReasonMaxLength, errors, "reason", "The reason");
        var reference = Input.OptionalText(request.Reference, ContractTermLimits.ReferenceMaxLength, errors, "reference", "The reference");
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        var extension = new ProjectExtension
        {
            ProjectId = projectId,
            Days = request.Days!.Value,
            Reason = reason!,
            Reference = reference,
            RequestedAt = clock.UtcNow,
            RequestedBy = caller.UserId,
        };
        db.ProjectExtensions.Add(extension);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ProjectExtensionConfiguration.OneOpenIndex))
        {
            return ContractProblems.ExtensionAlreadyOpen();
        }

        log.ExtensionRequested(caller.UserId, projectId, extension.Id);
        return TypedResults.Created($"/api/projects/{projectId}/extensions", ExtensionView.Of(extension));
    }

    private static async Task<Results<Ok<ContractView>, ValidationProblem, ProblemHttpResult>> DecideExtensionAsync(
        DecisionStatus outcome, int projectId, int extensionId, DecisionBody body, HttpContext httpContext, ProjectsDbContext db,
        IProjectAccess access, ExecutiveGate gate, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = DecisionNote(outcome, body.Note, errors);
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, $"Decide{nameof(ProjectExtension)}", cancellationToken) is { } notExecutive)
        {
            return notExecutive;
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        var extension = await db.ProjectExtensions.SingleOrDefaultAsync(
            candidate => candidate.Id == extensionId && candidate.ProjectId == projectId, cancellationToken);
        if (extension is null)
        {
            return ContractProblems.ExtensionNotFound();
        }

        if (extension.RequestedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Decide{nameof(ProjectExtension)}", "deciding own extension");
            return WorkspaceProblems.ReviewerIsRecorder();
        }

        if (extension.Status != DecisionStatus.Requested)
        {
            return WorkspaceProblems.WrongStatus($"This extension was already decided: {extension.Status}.");
        }

        extension.Decide(outcome, caller.UserId, clock.UtcNow, note);
        db.Entry(extension).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.ExtensionDecided(caller.UserId, projectId, extension.Id, outcome.ToString());
        return TypedResults.Ok(await ContractView.LoadAsync(db, projectId, caller, cancellationToken));
    }

    /// <summary>A rejection needs a note; an approval may carry one.</summary>
    internal static string? DecisionNote(DecisionStatus outcome, string? value, ValidationErrors errors) =>
        outcome == DecisionStatus.Rejected
            ? Input.RequiredText(value, ContractTermLimits.NoteMaxLength, errors, "note", "The note")
            : Input.OptionalText(value, ContractTermLimits.NoteMaxLength, errors, "note", "The note");
}
