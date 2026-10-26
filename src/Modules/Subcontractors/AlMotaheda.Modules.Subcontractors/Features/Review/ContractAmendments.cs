using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Data.Configurations;
using AlMotaheda.Modules.Subcontractors.Features.ContractItems;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Review;

/// <summary>One line of an amendment as the client sees it. Prices are <c>null</c> without See money.</summary>
internal sealed record AmendmentLineView(
    int Id, int? ContractItemId, string? Name, string? WorkType, string? Unit, int? ProjectItemId, decimal Quantity, decimal? UnitPrice, int? ResultItemId);

internal sealed record AmendmentView(
    int Id,
    int ContractId,
    int ProjectId,
    decimal? ValueChange,
    DateOnly? NewEndDate,
    string? NewScope,
    string Reason,
    string? Reference,
    string Status,
    DateTime RequestedAt,
    SubPersonRef RequestedBy,
    DateTime? DecidedAt,
    SubPersonRef? DecidedBy,
    string? DecisionNote,
    IReadOnlyList<AmendmentLineView> Lines,
    string RowVersion)
{
    public static AmendmentView From(ContractAmendment row, IReadOnlyDictionary<int, UserSummary> people, bool seesMoney) => new(
        row.Id, row.ContractId, row.ProjectId, seesMoney ? row.ValueChange : null, row.NewEndDate, row.NewScope, row.Reason, row.Reference,
        row.Status.ToString(), row.RequestedAt, SubPersonRef.From(row.RequestedBy, people), row.DecidedAt, SubPersonRef.From(row.DecidedBy, people),
        row.DecisionNote,
        row.Lines.OrderBy(line => line.Id)
            .Select(line => new AmendmentLineView(
                line.Id, line.ContractItemId, line.Name, line.WorkType, line.Unit, line.ProjectItemId, line.Quantity, seesMoney ? line.UnitPrice : null,
                line.ResultItemId))
            .ToList(),
        RowVersions.Format(row.RowVersion));
}

/// <summary>
/// Change requests on a signed contract (17-engineer-workspace.md, decision E4): asked by whoever writes contracts
/// (subcontractors Create or Edit), decided by an active Executive who did not ask. Until then the contract is what
/// it was. An approval applies the whole request in one transaction: the value change becomes an approved variation
/// (the one rule for the contract value), dates, scope and lines change, and a new version keeps the result. The
/// approved original (version 1) and every earlier version stay as they were.
/// </summary>
internal static class ContractAmendments
{
    internal sealed record LineRequest(
        int? ContractItemId, string? Name, string? WorkType, string? Unit, int? ProjectItemId, decimal? Quantity, decimal? UnitPrice);

    internal sealed record Request(
        decimal? ValueChange, string? NewEndDate, string? NewScope, string? Reason, string? Reference, IReadOnlyList<LineRequest>? Lines);

    internal sealed record DecisionRequest(string? Note, string? RowVersion);

    internal sealed record ListResponse(IReadOnlyList<AmendmentView> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/projects/{projectId:int}/subcontracts/{contractId:int}/amendments", ListAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.View)
            .WithName("ListSubcontractAmendments")
            .WithSummary("The change requests of a contract, newest first, with their lines and decisions");

        api.MapPost("/projects/{projectId:int}/subcontracts/{contractId:int}/amendments", RequestAsync)
            .WithName("RequestSubcontractAmendment")
            .WithSummary("Ask to change a signed contract (subcontractors Create or Edit): value, end date, scope, lines; an Executive decides");

        api.MapPost("/projects/{projectId:int}/subcontract-amendments/{amendmentId:int}/approve", ApproveAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.Approve)
            .WithName("ApproveSubcontractAmendment")
            .WithSummary("Approve a contract amendment (an active Executive, never its requester): it is applied and a new contract version kept");

        api.MapPost("/projects/{projectId:int}/subcontract-amendments/{amendmentId:int}/reject", RejectAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.Approve)
            .WithName("RejectSubcontractAmendment")
            .WithSummary("Reject a contract amendment with a note (an active Executive, never its requester): the contract stays as it is");
    }

    internal static async Task<Results<Ok<ListResponse>, ProblemHttpResult>> ListAsync(
        int projectId, int contractId, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access, IUserDirectory users,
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

        var rows = await db.ContractAmendments.AsNoTracking().Include(amendment => amendment.Lines)
            .Where(amendment => amendment.ContractId == contractId && amendment.ProjectId == projectId)
            .OrderByDescending(amendment => amendment.RequestedAt).ThenByDescending(amendment => amendment.Id)
            .ToListAsync(cancellationToken);
        var people = await users.FindAsync(rows.SelectMany(row => new[] { (int?)row.RequestedBy, row.DecidedBy }).OfType<int>().Distinct().ToList(), cancellationToken);
        return TypedResults.Ok(new ListResponse(rows.Select(row => AmendmentView.From(row, people, caller.SeesMoney)).ToList()));
    }

    internal static async Task<Results<Created<AmendmentView>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        int projectId,
        int contractId,
        Request request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IProjectItems projectItems,
        IUserDirectory users,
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
        decimal? valueChange = null;
        if (request.ValueChange is { } change)
        {
            if (change == 0 || Math.Abs(change) > NumberInput.MaxMoney || decimal.Round(change, 2) != change)
            {
                errors.Add("valueChange", "The value change must be a non-zero amount with at most two decimals (negative to reduce).");
            }
            else
            {
                valueChange = change;
            }
        }

        var newEndDate = Input.OptionalDate(request.NewEndDate, errors, "newEndDate", "The new end date");
        var newScope = Input.OptionalText(request.NewScope, SubContractConfiguration.ScopeMaxLength, errors, "newScope", "The new scope");
        var reason = Input.RequiredText(request.Reason, ContractAmendmentConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        var reference = Input.OptionalText(request.Reference, ContractAmendmentConfiguration.ReferenceMaxLength, errors, "reference", "The reference");

        var lines = new List<ContractAmendmentLine>();
        foreach (var (line, index) in (request.Lines ?? []).Select((line, index) => (line, index)))
        {
            var field = $"lines[{index}]";
            var quantity = NumberInput.RequiredQuantity(line.Quantity, errors, $"{field}.quantity", "The quantity");
            var unitPrice = NumberInput.RequiredMoney(line.UnitPrice, errors, $"{field}.unitPrice", "The unit price");
            var amendmentLine = new ContractAmendmentLine { ContractItemId = line.ContractItemId, Quantity = quantity ?? 0, UnitPrice = unitPrice ?? 0 };
            if (line.ContractItemId is null)
            {
                amendmentLine.Name = Input.RequiredText(line.Name, ContractItemConfiguration.NameMaxLength, errors, $"{field}.name", "The line name");
                if (!WorkTypes.TryParse(line.WorkType, out var workType))
                {
                    errors.Add($"{field}.workType", $"workType must be one of: {string.Join(", ", WorkTypes.All)}.");
                }

                if (!MeasurementUnits.TryParse(line.Unit, out var unit))
                {
                    errors.Add($"{field}.unit", $"unit must be one of: {string.Join(", ", MeasurementUnits.All)}.");
                }

                if (line.ProjectItemId is not > 0)
                {
                    errors.Add($"{field}.projectItemId", "A new line must name a work item of the project.");
                }

                amendmentLine.WorkType = workType;
                amendmentLine.Unit = unit;
                amendmentLine.ProjectItemId = line.ProjectItemId;
            }

            lines.Add(amendmentLine);
        }

        if (lines.Select(line => line.ContractItemId).OfType<int>().GroupBy(id => id).Any(group => group.Count() > 1))
        {
            errors.Add("lines", "A contract line can be changed once per amendment.");
        }

        if (valueChange is null && newEndDate is null && newScope is null && lines.Count == 0 && !errors.HasErrors)
        {
            errors.Add("valueChange", "The amendment changes nothing: send a value change, an end date, a scope or lines.");
        }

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

        var contract = await db.SubContracts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == contractId && candidate.ProjectId == projectId, cancellationToken);
        if (contract is null)
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        if (!ContractReviews.IsSigned(contract.Review))
        {
            return SubcontractorsProblems.ContractNotApproved();
        }

        if (contract.IsCompleted)
        {
            return SubcontractorsProblems.CompletedContract();
        }

        if (newEndDate is { } end && end < contract.StartDate)
        {
            errors.Add("newEndDate", "The end date can't be before the contract's start date.");
        }

        var existing = await db.ContractItems.AsNoTracking().Where(item => item.ContractId == contractId).Select(item => item.Id).ToListAsync(cancellationToken);
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            if (line.ContractItemId is { } itemId)
            {
                if (!existing.Contains(itemId))
                {
                    errors.Add($"lines[{index}].contractItemId", "The line is not on this contract.");
                }
                else if (await MeasuredAsync(db, itemId, cancellationToken) > line.Quantity)
                {
                    return SubcontractorsProblems.AmendmentBelowMeasured(itemId);
                }
            }
            else
            {
                switch (await ProjectItemLinks.CheckAsync(projectItems, projectId, line.ProjectItemId!.Value, cancellationToken, contract.ProjectItemId))
                {
                    case ProjectItemCheck.NotFound:
                        errors.Add($"lines[{index}].projectItemId", "The work item was not found on this project.");
                        break;
                    case ProjectItemCheck.Inactive:
                        return SubcontractorsProblems.InactiveItem();
                    case ProjectItemCheck.OutsideScope:
                        return SubcontractorsProblems.OutsideContractScope();
                }
            }
        }

        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        if (await db.ContractAmendments.AnyAsync(amendment => amendment.ContractId == contractId && amendment.Status == AmendmentStatus.Pending, cancellationToken))
        {
            return SubcontractorsProblems.AmendmentAlreadyPending();
        }

        var now = clock.UtcNow;
        var amendment = new ContractAmendment
        {
            ContractId = contractId,
            ProjectId = projectId,
            ValueChange = valueChange,
            NewEndDate = newEndDate,
            NewScope = newScope,
            Reason = reason!,
            Reference = reference,
            RequestedAt = now,
            RequestedBy = caller.UserId,
        };
        amendment.Lines.AddRange(lines);
        db.ContractAmendments.Add(amendment);

        try
        {
            await db.SaveChangesAsync(cancellationToken);

            // The Executives decide amendments, so they hear of it; never the requester.
            var executives = (await users.ListActiveAsync([AccessRoles.Executive], cancellationToken))
                .Select(user => user.Id).Where(id => id != caller.UserId).Order().ToList();
            await SubcontractAlerts.AddAsync(db, projectId, contractId, amendment.Id, SubcontractAlertStages.AmendmentRequested, executives, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ContractAmendmentConfiguration.PendingIndex))
        {
            return SubcontractorsProblems.AmendmentAlreadyPending();
        }

        await transaction.CommitAsync(cancellationToken);
        log.AmendmentRequested(caller.UserId, projectId, contractId, amendment.Id);

        var people = await users.FindAsync([caller.UserId], cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/subcontracts/{contractId}/amendments", AmendmentView.From(amendment, people, caller.SeesMoney));
    }

    internal static Task<Results<Ok<AmendmentView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int projectId, int amendmentId, DecisionRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        IUserDirectory users, ContractGate gate, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(AmendmentStatus.Approved, projectId, amendmentId, request, httpContext, db, access, users, gate, clock, log, cancellationToken);

    internal static Task<Results<Ok<AmendmentView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int projectId, int amendmentId, DecisionRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        IUserDirectory users, ContractGate gate, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(AmendmentStatus.Rejected, projectId, amendmentId, request, httpContext, db, access, users, gate, clock, log, cancellationToken);

    private static async Task<Results<Ok<AmendmentView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        AmendmentStatus outcome,
        int projectId,
        int amendmentId,
        DecisionRequest request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IUserDirectory users,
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
        var note = outcome == AmendmentStatus.Approved
            ? Input.OptionalText(request.Note, ContractAmendmentConfiguration.ReasonMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, ContractAmendmentConfiguration.ReasonMaxLength, errors, "note", "The note");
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

        if (!await gate.IsActiveExecutiveAsync(httpContext.User, cancellationToken))
        {
            log.ActionRefused(caller.UserId, $"Amendment{outcome}", "not an active Executive");
            return SubcontractorsProblems.ExecutiveOnly();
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

        var amendment = await db.ContractAmendments.Include(candidate => candidate.Lines)
            .SingleOrDefaultAsync(candidate => candidate.Id == amendmentId && candidate.ProjectId == projectId, cancellationToken);
        if (amendment is null)
        {
            return SubcontractorsProblems.AmendmentNotFound();
        }

        if (amendment.RequestedBy == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"Amendment{outcome}", "deciding own request");
            return SubcontractorsProblems.ReviewerIsRecorder();
        }

        if (amendment.Status != AmendmentStatus.Pending)
        {
            return SubcontractorsProblems.WrongStatus($"Only a pending amendment can be decided. This one is {amendment.Status}.");
        }

        db.Entry(amendment).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        var now = clock.UtcNow;
        int? versionNo = null;

        try
        {
            if (outcome == AmendmentStatus.Approved)
            {
                var contract = await db.SubContracts.SingleAsync(candidate => candidate.Id == amendment.ContractId, cancellationToken);
                if (await ApplyAsync(db, contract, amendment, caller.UserId, now, cancellationToken) is { } refused)
                {
                    return refused;
                }

                amendment.Decide(AmendmentStatus.Approved, caller.UserId, now, note);
                await db.SaveChangesAsync(cancellationToken);

                // Saved first, so the version reads the lines as they now are.
                var version = await ContractSnapshots.AddAsync(db, contract, amendment.Id, caller.UserId, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                versionNo = version.VersionNo;
            }
            else
            {
                amendment.Decide(AmendmentStatus.Rejected, caller.UserId, now, note);
                await db.SaveChangesAsync(cancellationToken);
            }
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
        log.AmendmentDecided(caller.UserId, projectId, amendment.ContractId, amendment.Id, outcome.ToString(), versionNo);

        var people = await users.FindAsync([amendment.RequestedBy, caller.UserId], cancellationToken);
        return TypedResults.Ok(AmendmentView.From(amendment, people, caller.SeesMoney));
    }

    /// <summary>
    /// Applies an approved amendment to the tracked contract: checked again under the lock (work may have been
    /// measured or paid since the request). Returns the refusal, or <c>null</c>.
    /// </summary>
    private static async Task<ProblemHttpResult?> ApplyAsync(
        SubcontractorsDbContext db, SubContract contract, ContractAmendment amendment, int deciderId, DateTime now, CancellationToken cancellationToken)
    {
        if (contract.IsCompleted)
        {
            return SubcontractorsProblems.CompletedContract();
        }

        if (amendment.ValueChange is { } change)
        {
            var effective = await ContractValues.EffectiveAsync(db, contract.Id, cancellationToken);
            var executed = await db.ProgressMeasurements
                    .Where(measurement => measurement.ContractItem.ContractId == contract.Id && measurement.Status == WorkStatus.Approved)
                    .SumAsync(measurement => measurement.Amount, cancellationToken)
                + await db.ManpowerSheets.Where(sheet => sheet.ContractId == contract.Id && sheet.Status == WorkStatus.Approved)
                    .SumAsync(sheet => sheet.Amount, cancellationToken);
            var paid = await db.SubPayments.Where(payment => payment.ContractId == contract.Id && payment.VoidedAt == null)
                .SumAsync(payment => payment.Amount, cancellationToken);
            var floor = Math.Max(Math.Max(executed, paid), 0.01m);
            if (effective + change < floor)
            {
                return SubcontractorsProblems.BelowExecuted(floor);
            }

            // The value change is an approved variation: the contract's value has one rule (signed + approved variations).
            var reason = $"Amendment {amendment.Id}: {amendment.Reason}";
            var variation = new ContractVariation
            {
                ContractId = contract.Id,
                ProjectId = contract.ProjectId,
                Amount = change,
                Reason = reason[..Math.Min(ContractVariationConfiguration.ReasonMaxLength, reason.Length)],
                Reference = amendment.Reference,
                Status = VariationStatus.Approved,
                RequestedAt = amendment.RequestedAt,
                RequestedBy = amendment.RequestedBy,
                DecidedAt = now,
                DecidedBy = deciderId,
            };
            db.ContractVariations.Add(variation);
            await db.SaveChangesAsync(cancellationToken);
            amendment.VariationId = variation.Id;
        }

        if (amendment.NewEndDate is { } endDate)
        {
            contract.EndDate = endDate;
        }

        if (amendment.NewScope is { } scope)
        {
            contract.Scope = scope;
        }

        var items = await db.ContractItems.Where(item => item.ContractId == contract.Id).ToDictionaryAsync(item => item.Id, cancellationToken);
        var added = new List<(ContractAmendmentLine Line, ContractItem Item)>();
        foreach (var line in amendment.Lines)
        {
            if (line.ContractItemId is { } itemId)
            {
                if (await MeasuredAsync(db, itemId, cancellationToken) > line.Quantity)
                {
                    return SubcontractorsProblems.AmendmentBelowMeasured(itemId);
                }

                var item = items[itemId];
                item.Quantity = line.Quantity;
                item.UnitPrice = line.UnitPrice;
                item.UpdatedAt = now;
                item.UpdatedBy = deciderId;
                line.ResultItemId = itemId;
            }
            else
            {
                var item = new ContractItem
                {
                    ContractId = contract.Id,
                    Name = line.Name!,
                    WorkType = line.WorkType!,
                    Unit = line.Unit!,
                    ProjectItemId = line.ProjectItemId,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    CreatedAt = now,
                    CreatedBy = amendment.RequestedBy,
                };
                db.ContractItems.Add(item);
                added.Add((line, item));
            }
        }

        contract.UpdatedAt = now;
        contract.UpdatedBy = deciderId;
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (line, item) in added)
        {
            line.ResultItemId = item.Id;
        }

        return null;
    }

    /// <summary>The quantity measured on a line that is not rejected: a line never goes below it.</summary>
    private static Task<decimal> MeasuredAsync(SubcontractorsDbContext db, int contractItemId, CancellationToken cancellationToken) =>
        db.ProgressMeasurements.Where(measurement => measurement.ContractItemId == contractItemId && measurement.Status != WorkStatus.Rejected)
            .SumAsync(measurement => measurement.Quantity, cancellationToken);
}
