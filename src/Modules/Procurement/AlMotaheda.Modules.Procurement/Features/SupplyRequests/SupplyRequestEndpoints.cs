using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Procurement.Common;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Procurement.Data;
using AlMotaheda.Modules.Procurement.Data.Configurations;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Procurement.Features.SupplyRequests;

/// <summary>
/// <c>POST /api/procurement/supply-requests</c> (procurement Create: engineers, managers, Accountants, Executives; a
/// project the caller can see): a supply request to one named supplier. Every line is a Price Control item (its unit is
/// the item's unit), on a sub-item of the project, with the supplier's proposed unit price; the server computes every
/// amount and compares each price with its reference range, keeping the comparison on the line (a snapshot that later
/// ranges never change). Above the range, the company policy opens a price case for the Executive (or refuses outright).
/// The request then waits for its single review (<see cref="DecideSupplyRequest"/>). Idempotent by <c>idempotencyKey</c>.
/// </summary>
internal static class CreateSupplyRequest
{
    public const int MaxLines = 20;

    internal sealed record LineRequest(int? PriceItemId, int? MainItemId, int? ProjectItemId, decimal? Quantity, decimal? ProposedUnitPrice, string? Description = null);

    internal sealed record Request(int? ProjectId, int? SupplierId, string? NeededBy, string? Notes, string? IdempotencyKey, IReadOnlyList<LineRequest>? Lines);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/procurement/supply-requests", HandleAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.Create)
            .WithName("CreateSupplyRequest")
            .WithSummary("Submit a supply request to a supplier, priced from Price Control, for review (idempotent by idempotencyKey). 409 supplier_inactive, price_above_range");

    internal static async Task<Results<Created<SupplyRequestView>, Ok<SupplyRequestView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        Request request,
        HttpContext httpContext,
        ProcurementDbContext db,
        IProjectAccess access,
        IProjectItems projectItems,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        IProjectDirectory directory,
        IUserDirectory users,
        SupplyRequestViews views,
        CompanyClock clock,
        ProcurementLog log,
        ICodeLists codeLists,
        CancellationToken cancellationToken)
    {
        var lists = await codeLists.GetAsync(cancellationToken);
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.ProjectId is not > 0)
        {
            errors.Add("projectId", "The project is required.");
        }

        if (request.SupplierId is not > 0)
        {
            errors.Add("supplierId", "The supplier is required.");
        }

        var neededBy = Input.OptionalDate(request.NeededBy, errors, "neededBy", "The date needed");
        var notes = Input.OptionalText(request.Notes, ProcurementColumns.NoteMaxLength, errors, "notes", "Notes");
        if (!Guid.TryParse(Input.Clean(request.IdempotencyKey), out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this request.");
        }

        var lines = request.Lines ?? [];
        if (lines.Count is 0 or > MaxLines)
        {
            errors.Add("lines", $"A supply request has 1 to {MaxLines} lines.");
        }

        for (var index = 0; index < lines.Count && index < MaxLines; index++)
        {
            var line = lines[index];
            if (line.PriceItemId is not > 0)
            {
                errors.Add($"lines[{index}].priceItemId", "Choose the material from the price list (Price Control).");
            }

            if (line.MainItemId is not > 0)
            {
                errors.Add($"lines[{index}].mainItemId", "The main project item is required.");
            }

            if (line.ProjectItemId is not > 0)
            {
                errors.Add($"lines[{index}].projectItemId", "The sub-item is required.");
            }

            NumberInput.RequiredQuantity(line.Quantity, errors, $"lines[{index}].quantity", "The quantity");
            if (NumberInput.RequiredMoney(line.ProposedUnitPrice, errors, $"lines[{index}].proposedUnitPrice", "The supplier's unit price") is <= 0)
            {
                errors.Add($"lines[{index}].proposedUnitPrice", "The supplier's unit price must be more than zero.");
            }

            Input.OptionalText(line.Description, ProcurementColumns.DescriptionMaxLength, errors, $"lines[{index}].description", "The description");
        }

        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, request.ProjectId!.Value, cancellationToken);
        if (project is null)
        {
            return ProcurementProblems.ProjectNotFound();
        }

        if (await RepeatAsync(db, views, idempotencyKey, caller, project.ProjectId, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        if (project.WritesBlocked)
        {
            return ProcurementProblems.CompletedProject();
        }

        var supplierId = request.SupplierId!.Value;
        if (!(await suppliers.FindAsync([supplierId], cancellationToken)).TryGetValue(supplierId, out var supplier) || !supplier.IsActive)
        {
            return ProcurementProblems.InactiveSupplier();
        }

        if (supplier.CostsInSiteEquipment)
        {
            return ProcurementProblems.EquipmentSupplier();
        }

        var itemIds = lines.SelectMany(line => new[] { line.MainItemId!.Value, line.ProjectItemId!.Value }).Distinct().ToList();
        var items = await projectItems.FindAsync(project.ProjectId, itemIds, cancellationToken);
        var priceItems = await priceControl.FindItemsAsync(lines.Select(line => line.PriceItemId!.Value).Distinct().ToList(), cancellationToken);

        var today = clock.Today;
        var requisition = new Requisition
        {
            ProjectId = project.ProjectId,
            Kind = RequisitionKind.Supply,
            SupplierId = supplierId,
            IdempotencyKey = idempotencyKey,
            NeededBy = neededBy,
            Notes = notes,
            CreatedAt = clock.UtcNow,
            CreatedBy = caller.UserId,
        };
        var verdicts = new List<(RequisitionLine Line, PriceVerdict Verdict)>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (!items.TryGetValue(line.MainItemId!.Value, out var main) || main.ParentItemId is not null)
            {
                errors.Add($"lines[{index}].mainItemId", "This isn't a main item of this project.");
            }

            if (!items.TryGetValue(line.ProjectItemId!.Value, out var child) || !child.IsActive)
            {
                errors.Add($"lines[{index}].projectItemId", "This isn't an active item of this project.");
            }
            else if (child.ParentItemId != line.MainItemId)
            {
                errors.Add($"lines[{index}].projectItemId", "This sub-item doesn't belong to the chosen main item.");
            }

            if (!priceItems.TryGetValue(line.PriceItemId!.Value, out var priced) || !priced.IsActive)
            {
                errors.Add($"lines[{index}].priceItemId", "The material isn't an active item of the price list.");
                continue;
            }

            // A supply is recorded in the shared measurement units; a price item priced per another unit (a meal, an hour) isn't a material.
            if (!lists.TryUnit(priced.Unit, out var unit))
            {
                errors.Add($"lines[{index}].priceItemId", $"The price list item is priced per {priced.Unit}, which isn't a supply unit.");
                continue;
            }

            var quantity = line.Quantity!.Value;
            var proposed = line.ProposedUnitPrice!.Value;
            var verdict = await priceControl.CheckAsync(new PriceCheckRequest(priced.Id, supplierId, today, unit, proposed, quantity), cancellationToken);
            if (verdict.IsAboveRange && verdict.Blocked)
            {
                return ProcurementProblems.PriceBlocked(priced.NameEn, proposed, verdict.MaxPrice ?? 0);
            }

            var requisitionLine = new RequisitionLine
            {
                PriceItemId = priced.Id,
                ProjectItemId = line.ProjectItemId,
                Description = Input.Clean(line.Description) ?? priced.NameAr,
                Unit = unit,
                Quantity = quantity,
                EstimatedUnitPrice = verdict.ReferencePrice,
                ProposedUnitPrice = proposed,
                PriceRangeId = verdict.RangeId,
                ReferenceMinPrice = verdict.MinPrice,
                ReferenceMaxPrice = verdict.MaxPrice,
                ReferencePrice = verdict.ReferencePrice,
                PriceCheck = verdict.Result,
                PriceVariancePercent = verdict.ReferencePrice is > 0 ? decimal.Round(verdict.VariancePercent, 2) : null,
            };
            requisition.Lines.Add(requisitionLine);
            verdicts.Add((requisitionLine, verdict));
        }

        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        requisition.Record("Submit", caller.UserId, null, null, now, null);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Requisitions.Add(requisition);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, RequisitionConfiguration.IdempotencyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await RepeatAsync(db, views, idempotencyKey, caller, project.ProjectId, cancellationToken) ?? ProcurementProblems.KeyUsedElsewhere();
        }

        // Above the range under the gating policy: a case for the Executive, one per line; nobody approves the request before it is decided.
        var gated = verdicts.Where(entry => entry.Verdict.IsAboveRange && entry.Verdict.Gates).ToList();
        foreach (var (line, verdict) in gated)
        {
            line.PriceExceptionId = await priceControl.OpenExceptionAsync(
                new PriceExceptionDraft(
                    PriceExceptionSources.SupplyRequestLine, line.Id, project.ProjectId, supplierId, line.PriceItemId!.Value, verdict, line.Unit,
                    line.Quantity, line.ProposedUnitPrice!.Value, null, $"{line.Description} · {requisition.Number}", today, caller.UserId),
                SharedTransaction.Of(db),
                cancellationToken);
        }

        // The reviewers: the Executives and the Accountants (one of them decides it), and the project's managers to know.
        var reviewers = await users.ListActiveAsync([AccessRoles.Executive, AccessRoles.Accountant], cancellationToken);
        var managers = await directory.ManagerIdsAsync(project.ProjectId, cancellationToken);
        var text = SupplyNotices.Lines(requisition.Lines);
        var above = verdicts.Where(entry => entry.Verdict.IsAboveRange).ToList();
        var warningAr = above.Count == 0 ? "" : $" — تحذير: السعر أعلى من السعر المرجعي بنسبة {SupplyNotices.Percent(above.Max(entry => entry.Verdict.VariancePercent))}%";
        var warningEn = above.Count == 0 ? "" : $" — warning: the price is {SupplyNotices.Percent(above.Max(entry => entry.Verdict.VariancePercent))}% above its reference";
        db.Notify(reviewers.Select(user => user.Id).Concat(managers), caller.UserId, NoticeTypes.SupplyRequestSubmitted, requisition, project.ProjectId,
            $"طلب {{actor}} توريد {text.Ar} لمشروع {project.NameAr} من المورد {supplier.NameAr}{warningAr} — في انتظار المراجعة.",
            $"{{actor}} asked for {text.En} for project {project.NameEn} from {supplier.NameEn}{warningEn} — waiting for review.");

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        log.SupplyRequested(caller.UserId, project.ProjectId, requisition.Id, supplierId);
        return TypedResults.Created($"/api/procurement/supply-requests/{requisition.Id}", (await views.DetailAsync(requisition.Id, caller, cancellationToken))!);
    }

    /// <summary>The request made with this key: 200 when it is the caller's on this project, 409 otherwise; <c>null</c> for a new key.</summary>
    private static async Task<Results<Created<SupplyRequestView>, Ok<SupplyRequestView>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        ProcurementDbContext db, SupplyRequestViews views, Guid key, ProcurementCaller caller, int projectId, CancellationToken cancellationToken)
    {
        var existing = await db.Requisitions.AsNoTracking().Where(requisition => requisition.IdempotencyKey == key)
            .Select(requisition => new { requisition.Id, requisition.ProjectId, requisition.CreatedBy }).SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.ProjectId == projectId && existing.CreatedBy == caller.UserId
            ? TypedResults.Ok((await views.DetailAsync(existing.Id, caller, cancellationToken))!)
            : ProcurementProblems.KeyUsedElsewhere();
    }
}

/// <summary>
/// <c>GET /api/procurement/supply-requests</c> (procurement View; <c>scope=mine|review|all</c>, <c>projectId</c>,
/// <c>supplierId</c>, <c>status</c>, paging) and <c>GET /api/procurement/supply-requests/{id}</c>: supply requests of the
/// projects the caller sees, each with its order, deliveries (ordered, delivered, accepted, remaining), invoices and
/// payment state. Amounts only with procurement See money, or on the caller's own requests (they typed them).
/// </summary>
internal static class ReadSupplyRequests
{
    internal sealed record Response(IReadOnlyList<SupplyRequestView> Items, int Page, int PageSize, int TotalCount);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/procurement/supply-requests", ListAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.View)
            .WithName("ListSupplyRequests")
            .WithSummary("List supply requests with their order, delivery and payment progress (scope=mine|review|all; projectId, supplierId, status; paging)");

        api.MapGet("/procurement/supply-requests/{requisitionId:int}", GetAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.View)
            .WithName("GetSupplyRequest")
            .WithSummary("Get one supply request with its price snapshot, order, funding source, deliveries, invoices and history");
    }

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext, ProcurementDbContext db, IVisibleProjects projects, SupplyRequestViews views, CancellationToken cancellationToken,
        string? scope = null, int? projectId = null, int? supplierId = null, string? status = null, int page = 1, int pageSize = Paging.DefaultPageSize)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        var wanted = Input.OptionalName<RequisitionStatus>(status, errors, "status");
        if (scope is not (null or "mine" or "review" or "all"))
        {
            errors.Add("scope", "scope must be mine, review or all.");
        }

        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var query = db.Requisitions.AsNoTracking().Where(requisition => requisition.Kind == RequisitionKind.Supply);
        if (await caller.VisibleProjectsAsync(projects, cancellationToken) is { } visible)
        {
            query = query.Where(requisition => visible.Contains(requisition.ProjectId));
        }

        query = scope switch
        {
            "mine" => query.Where(requisition => requisition.CreatedBy == caller.UserId),
            "review" => query.Where(requisition => requisition.Status == RequisitionStatus.Submitted && requisition.CreatedBy != caller.UserId),
            _ => query,
        };

        if (wanted is { } wantedStatus)
        {
            query = query.Where(requisition => requisition.Status == wantedStatus);
        }

        if (projectId is { } wantedProject)
        {
            query = query.Where(requisition => requisition.ProjectId == wantedProject);
        }

        if (supplierId is { } wantedSupplier)
        {
            query = query.Where(requisition => requisition.SupplierId == wantedSupplier);
        }

        var total = await query.CountAsync(cancellationToken);
        var ids = await query.OrderByDescending(requisition => requisition.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(requisition => requisition.Id).ToListAsync(cancellationToken);
        return TypedResults.Ok(new Response(await views.ManyAsync(ids, caller, withHistory: false, cancellationToken), page, pageSize, total));
    }

    internal static async Task<Results<Ok<SupplyRequestView>, ProblemHttpResult>> GetAsync(
        int requisitionId, HttpContext httpContext, ProcurementDbContext db, IProjectAccess access, SupplyRequestViews views, CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var projectId = await db.Requisitions.AsNoTracking().Where(requisition => requisition.Id == requisitionId && requisition.Kind == RequisitionKind.Supply)
            .Select(requisition => (int?)requisition.ProjectId).SingleOrDefaultAsync(cancellationToken);
        if (await DocumentScope.ProjectAsync(access, httpContext.User, projectId, cancellationToken) is null)
        {
            return ProcurementProblems.NotFound("supply request");
        }

        return TypedResults.Ok((await views.DetailAsync(requisitionId, caller, cancellationToken))!);
    }
}

/// <summary>
/// The single review of a supply request (procurement Approve; an Accountant or an Executive, never its author):
/// <c>POST /api/procurement/supply-requests/{id}/approve</c> <c>{ funding: { kind, holderUserId?, custodyAccountId? }, expectedDelivery?, note?, rowVersion }</c>
/// approves it with the source that will pay it, checked on the server, and issues the purchase order at the approved
/// quantities and prices in the same transaction (nothing is delivered, owed or paid yet);
/// <c>POST /api/procurement/supply-requests/{id}/reject</c> <c>{ reason, rowVersion }</c> rejects it (kept, with its reason).
/// A price above its range must first be approved by the Executive in Price Control.
/// </summary>
internal static class DecideSupplyRequest
{
    internal sealed record ApproveRequest(FundingRequest? Funding, string? ExpectedDelivery, string? Note, string? RowVersion);

    internal sealed record RejectRequest(string? Reason, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/procurement/supply-requests/{requisitionId:int}/approve", ApproveAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.Approve)
            .WithName("ApproveSupplyRequest")
            .WithSummary("Approve a supply request with its funding source and issue its purchase order. 409 own_record, invalid_status, price_exception_pending");

        api.MapPost("/procurement/supply-requests/{requisitionId:int}/reject", RejectAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.Approve)
            .WithName("RejectSupplyRequest")
            .WithSummary("Reject a supply request with a reason. 409 own_record, invalid_status");
    }

    internal static async Task<Results<Ok<SupplyRequestView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int requisitionId,
        ApproveRequest request,
        HttpContext httpContext,
        ProcurementDbContext db,
        IProjectAccess access,
        ISupplierDirectory suppliers,
        IPriceControl priceControl,
        ICustodyLedger projectCustody,
        IPaymentRequests financeCustody,
        IUserDirectory users,
        IProjectDirectory directory,
        SupplyRequestViews views,
        CompanyClock clock,
        ProcurementLog log,
        CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var expected = Input.OptionalDate(request.ExpectedDelivery, errors, "expectedDelivery", "The expected delivery date");
        var note = Input.OptionalText(request.Note, ProcurementColumns.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        FundingRules.Parse(request.Funding, errors);
        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var (requisition, project, refused) = await LoadForDecisionAsync(db, access, httpContext, requisitionId, caller, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (!(await suppliers.FindAsync([requisition!.SupplierId!.Value], cancellationToken)).TryGetValue(requisition.SupplierId.Value, out var supplier) || !supplier.IsActive)
        {
            return ProcurementProblems.InactiveSupplier();
        }

        // A price above its range waits for the Executive's decision in Price Control; a rejected one can only be rejected here.
        var cased = requisition.Lines.Where(line => line.PriceExceptionId != null).Select(line => line.Id).ToList();
        if (cased.Count > 0)
        {
            var states = await priceControl.StatesAsync(PriceExceptionSources.SupplyRequestLine, cased, cancellationToken);
            var open = states.Values.FirstOrDefault(state => !state.IsApproved);
            if (open is not null)
            {
                return open.Status == "Rejected" ? ProcurementProblems.PriceExceptionWasRejected(open.ExceptionId) : ProcurementProblems.PriceExceptionIsPending(open.ExceptionId);
            }
        }

        var funding = await FundingRules.ValidateAsync(request.Funding!, project!.ProjectId, projectCustody, financeCustody, users, errors, cancellationToken);
        if (funding is null)
        {
            return ProcurementProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(project.ProjectId), cancellationToken))
        {
            return ProcurementProblems.TryAgainLater();
        }

        var now = clock.UtcNow;
        requisition.ApproveSupply(caller.UserId, now, note);
        var order = new PurchaseOrder
        {
            RequisitionId = requisition.Id,
            ProjectId = requisition.ProjectId,
            SupplierId = requisition.SupplierId.Value,
            ExpectedDelivery = expected ?? requisition.NeededBy,
            Notes = requisition.Notes,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        foreach (var line in requisition.Lines.OrderBy(line => line.Id))
        {
            // The approved quantity, unit and price: the supplier's proposed price as reviewed, never recalculated.
            order.Lines.Add(new PurchaseOrderLine
            {
                RequisitionLineId = line.Id,
                PriceItemId = line.PriceItemId,
                ProjectItemId = line.ProjectItemId,
                Description = line.Description,
                Unit = line.Unit,
                Quantity = line.Quantity,
                UnitPrice = line.ProposedUnitPrice!.Value,
            });
        }

        order.SetFunding(funding, null, caller.UserId, now);
        db.PurchaseOrders.Add(order);
        requisition.MarkOrdered(true, caller.UserId, now);
        db.Entry(requisition).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        var holderNames = funding.HolderUserId is { } holderId ? await users.FindAsync([holderId], cancellationToken) : new Dictionary<int, UserSummary>();
        var label = SupplyNotices.Funding(funding, holderNames);
        var text = SupplyNotices.Lines(requisition.Lines);
        db.Notify(
            (await directory.ManagerIdsAsync(project.ProjectId, cancellationToken)).Append(requisition.CreatedBy),
            caller.UserId, NoticeTypes.SupplyRequestApproved, requisition, project.ProjectId,
            $"اعتمد {{actor}} طلب التوريد {requisition.Number}: {text.Ar} لمشروع {project.NameAr} من المورد {supplier.NameAr} — صدر أمر الشراء {order.Number}، والدفع من {label.Ar}.",
            $"{{actor}} approved supply request {requisition.Number}: {text.En} for project {project.NameEn} from {supplier.NameEn} — order {order.Number} issued, paid from {label.En}.");
        if (funding.HolderUserId is { } holder && holder != requisition.CreatedBy)
        {
            db.Notify([holder], caller.UserId, NoticeTypes.FundingSourceAssigned, order, project.ProjectId,
                $"حدّد {{actor}} {label.Ar} مصدرًا لتمويل أمر الشراء {order.Number} ({text.Ar}) لمشروع {project.NameAr}.",
                $"{{actor}} named {label.En} to fund order {order.Number} ({text.En}) for project {project.NameEn}.");
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        log.SupplyApproved(caller.UserId, requisition.Id, order.Id, funding.Kind.ToString());
        return TypedResults.Ok((await views.DetailAsync(requisition.Id, caller, cancellationToken))!);
    }

    internal static async Task<Results<Ok<SupplyRequestView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int requisitionId, RejectRequest request, HttpContext httpContext, ProcurementDbContext db, IProjectAccess access, IPriceControl priceControl,
        SupplyRequestViews views, CompanyClock clock, ProcurementLog log, CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(request.Reason, ProcurementColumns.NoteMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var (requisition, project, refused) = await LoadForDecisionAsync(db, access, httpContext, requisitionId, caller, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        requisition!.Reject(caller.UserId, clock.UtcNow, reason!);
        db.Entry(requisition).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        var text = SupplyNotices.Lines(requisition.Lines);
        db.Notify([requisition.CreatedBy], caller.UserId, NoticeTypes.SupplyRequestRejected, requisition, project!.ProjectId,
            $"رفض {{actor}} طلب التوريد {requisition.Number} ({text.Ar}) لمشروع {project.NameAr} — السبب: {reason}",
            $"{{actor}} rejected supply request {requisition.Number} ({text.En}) for project {project.NameEn} — reason: {reason}");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        // A price case still waiting on a rejected request has nothing left to decide.
        foreach (var line in requisition.Lines.Where(line => line.PriceExceptionId != null))
        {
            await priceControl.WithdrawExceptionsAsync(PriceExceptionSources.SupplyRequestLine, line.Id, caller.UserId, SharedTransaction.Of(db), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        log.SupplyRejected(caller.UserId, requisition.Id);
        return TypedResults.Ok((await views.DetailAsync(requisition.Id, caller, cancellationToken))!);
    }

    /// <summary>The checks both decisions share: in scope, a reviewer, not the author, still waiting.</summary>
    private static async Task<(Requisition? Requisition, ProjectAccessInfo? Project, ProblemHttpResult? Refused)> LoadForDecisionAsync(
        ProcurementDbContext db, IProjectAccess access, HttpContext httpContext, int requisitionId, ProcurementCaller caller, CancellationToken cancellationToken)
    {
        var requisition = await db.Requisitions.Include(candidate => candidate.Lines).Include(candidate => candidate.Events)
            .SingleOrDefaultAsync(candidate => candidate.Id == requisitionId && candidate.Kind == RequisitionKind.Supply, cancellationToken);
        var project = await DocumentScope.ProjectAsync(access, httpContext.User, requisition?.ProjectId, cancellationToken);
        if (requisition is null || project is null)
        {
            return (null, null, ProcurementProblems.NotFound("supply request"));
        }

        if (!caller.IsExecutive && !caller.IsAccountant)
        {
            return (null, null, ProcurementProblems.NotASupplyReviewer());
        }

        if (requisition.CreatedBy == caller.UserId)
        {
            return (null, null, ProcurementProblems.OwnSupplyRequest());
        }

        if (project.WritesBlocked)
        {
            return (null, null, ProcurementProblems.CompletedProject());
        }

        if (requisition.Status != RequisitionStatus.Submitted)
        {
            return (null, null, ProcurementProblems.WrongStatus($"Only a supply request waiting for review can be decided. This one is {requisition.Status}."));
        }

        return (requisition, project, null);
    }
}

/// <summary>
/// <c>POST /api/procurement/purchase-orders/{id}/funding</c> <c>{ funding, reason, rowVersion }</c>: an Executive (checked
/// in the database) corrects who pays an approved supply order, with a reason. Refused once money is paid or asked for
/// on the order (409 <c>funding_locked</c>). Every setting stays in the order's funding history.
/// </summary>
internal static class ChangeOrderFunding
{
    internal sealed record Request(FundingRequest? Funding, string? Reason, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/procurement/purchase-orders/{orderId:int}/funding", HandleAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.Approve)
            .WithName("ChangeOrderFunding")
            .WithSummary("Correct the funding source of an approved supply order (Executive, with a reason). 409 funding_locked");

    internal static async Task<Results<Ok<SupplyRequestView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int orderId,
        Request request,
        HttpContext httpContext,
        ProcurementDbContext db,
        IProjectAccess access,
        IExecutiveCheck executives,
        ICustodyLedger projectCustody,
        IPaymentRequests payments,
        IInvoicePosting posting,
        IUserDirectory users,
        SupplyRequestViews views,
        CompanyClock clock,
        ProcurementLog log,
        CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(request.Reason, ProcurementColumns.NoteMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        FundingRules.Parse(request.Funding, errors);
        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var order = await db.PurchaseOrders.Include(candidate => candidate.FundingChanges).SingleOrDefaultAsync(candidate => candidate.Id == orderId, cancellationToken);
        var project = await DocumentScope.ProjectAsync(access, httpContext.User, order?.ProjectId, cancellationToken);
        if (order?.Funding is null || project is null)
        {
            return ProcurementProblems.NotFound("supply order");
        }

        if (!await caller.IsActiveExecutiveAsync(executives, cancellationToken))
        {
            return ProcurementProblems.Executive();
        }

        if (order.Status == PurchaseOrderStatus.Cancelled)
        {
            return ProcurementProblems.WrongStatus("The order is cancelled.");
        }

        var funding = await FundingRules.ValidateAsync(request.Funding!, order.ProjectId, projectCustody, payments, users, errors, cancellationToken);
        if (funding is null)
        {
            return ProcurementProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(order.ProjectId), cancellationToken))
        {
            return ProcurementProblems.TryAgainLater();
        }

        // Money paid or asked for from the current source stays with it: the source can't change under it.
        var invoiceLineIds = await db.SupplierInvoiceLines.AsNoTracking()
            .Join(db.SupplierInvoices.Where(invoice => invoice.OrderId == order.Id), line => line.InvoiceId, invoice => invoice.Id, (line, _) => line.Id)
            .ToListAsync(cancellationToken);
        var states = await posting.StatesAsync(invoiceLineIds, cancellationToken);
        var recordIds = states.Values.Select(state => state.RecordId).ToList();
        var held = recordIds.Count == 0 ? new Dictionary<int, decimal>() : await payments.ReservedAsync(PaidRecordTypes.ProjectExpense, recordIds, SharedTransaction.Of(db), cancellationToken);
        if (states.Values.Any(state => state.Paid > 0) || held.Values.Any(amount => amount > 0))
        {
            return ProcurementProblems.FundingIsLocked();
        }

        var previous = order.Funding;
        order.SetFunding(funding, reason, caller.UserId, clock.UtcNow);
        db.Entry(order).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var people = await users.FindAsync(new[] { previous.HolderUserId, funding.HolderUserId }.Where(id => id != null).Select(id => id!.Value).Distinct().ToList(), cancellationToken);
        var before = SupplyNotices.Funding(previous, people);
        var after = SupplyNotices.Funding(funding, people);
        var requester = await db.Requisitions.AsNoTracking().Where(requisition => requisition.Id == order.RequisitionId).Select(requisition => requisition.CreatedBy).SingleAsync(cancellationToken);
        var recipients = new[] { previous.HolderUserId, funding.HolderUserId, requester }.Where(id => id != null).Select(id => id!.Value);
        db.Notify(recipients, caller.UserId, NoticeTypes.FundingSourceAssigned, order, order.ProjectId,
            $"غيّر {{actor}} مصدر تمويل أمر الشراء {order.Number} لمشروع {project.NameAr} من {before.Ar} إلى {after.Ar} — السبب: {reason}",
            $"{{actor}} changed the funding of order {order.Number} for project {project.NameEn} from {before.En} to {after.En} — reason: {reason}");

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.FundingChanged(caller.UserId, order.Id, funding.Kind.ToString());
        return TypedResults.Ok((await views.DetailAsync(order.RequisitionId, caller, cancellationToken))!);
    }
}

/// <param name="Kind">ProjectCustody, FinanceCustody or Treasury.</param>
/// <param name="HolderUserId">ProjectCustody: the member of the project who holds the custody. FinanceCustody: the account's holder.</param>
/// <param name="CustodyAccountId">FinanceCustody only: the custody account (Accountant or Executive) that pays.</param>
internal sealed record FundingRequest(string? Kind, int? HolderUserId, int? CustodyAccountId);

/// <summary>
/// The server's check of a funding source. The client names it; nothing is trusted: a project custody must be held by an
/// active member of the project, a Finance custody must be an active account Finance ledgers and held by the named
/// (active Accountant or Executive) user, and the treasury names neither.
/// </summary>
internal static class FundingRules
{
    public static void Parse(FundingRequest? request, ValidationErrors errors)
    {
        if (request is null)
        {
            errors.Add("funding", "Choose who pays this order (funding source).");
            return;
        }

        if (!Enum.TryParse<FundingSourceKind>(request.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind) || int.TryParse(request.Kind, out _))
        {
            errors.Add("funding.kind", $"kind must be one of: {string.Join(", ", Enum.GetNames<FundingSourceKind>())}.");
            return;
        }

        switch (kind)
        {
            case FundingSourceKind.ProjectCustody:
                if (request.HolderUserId is not > 0)
                {
                    errors.Add("funding.holderUserId", "Name the custody holder on the project.");
                }

                if (request.CustodyAccountId is not null)
                {
                    errors.Add("funding.custodyAccountId", "A project custody is named by its holder only.");
                }

                break;
            case FundingSourceKind.FinanceCustody:
                if (request.CustodyAccountId is not > 0)
                {
                    errors.Add("funding.custodyAccountId", "Name the custody account.");
                }

                if (request.HolderUserId is not > 0)
                {
                    errors.Add("funding.holderUserId", "Name the account's holder.");
                }

                break;
            case FundingSourceKind.Treasury:
                if (request.HolderUserId is not null || request.CustodyAccountId is not null)
                {
                    errors.Add("funding", "The treasury names no holder or custody account.");
                }

                break;
        }
    }

    /// <summary>The validated source, or <c>null</c> with the reasons on <paramref name="errors"/>. <see cref="Parse"/> passed first.</summary>
    public static async Task<FundingSource?> ValidateAsync(
        FundingRequest request, int projectId, ICustodyLedger projectCustody, IPaymentRequests financeCustody, IUserDirectory users, ValidationErrors errors,
        CancellationToken cancellationToken)
    {
        var kind = Enum.Parse<FundingSourceKind>(request.Kind!, ignoreCase: true);
        if (kind == FundingSourceKind.Treasury)
        {
            return new FundingSource(kind, null, null);
        }

        var holderId = request.HolderUserId!.Value;
        var holder = (await users.FindAsync([holderId], cancellationToken)).GetValueOrDefault(holderId);
        if (holder is not { IsActive: true })
        {
            errors.Add("funding.holderUserId", "The holder isn't an active user.");
            return null;
        }

        if (kind == FundingSourceKind.ProjectCustody)
        {
            if (!await projectCustody.CanHoldAsync(projectId, holderId, cancellationToken))
            {
                errors.Add("funding.holderUserId", "The holder isn't an active member of this project, so holds no custody on it.");
                return null;
            }

            return new FundingSource(kind, holderId, null);
        }

        if (holder.RoleCode is not (AccessRoles.Accountant or AccessRoles.Executive))
        {
            errors.Add("funding.holderUserId", "A Finance custody that pays suppliers is held by an Accountant or an Executive.");
            return null;
        }

        switch (await financeCustody.CheckCustodySourceAsync(request.CustodyAccountId!.Value, holderId, cancellationToken))
        {
            case CustodySourceCheck.Ok:
                return new FundingSource(kind, holderId, request.CustodyAccountId);
            case CustodySourceCheck.NotHolder:
                errors.Add("funding.custodyAccountId", "This custody account is held by someone else.");
                return null;
            case CustodySourceCheck.NotLedgered:
                errors.Add("funding.custodyAccountId", "This is a project or vehicle custody: choose ProjectCustody with its holder.");
                return null;
            default:
                errors.Add("funding.custodyAccountId", "The custody account doesn't exist or is closed.");
                return null;
        }
    }
}

/// <summary>The wording of the supply notices, Arabic and English.</summary>
internal static class SupplyNotices
{
    internal sealed record Text(string Ar, string En);

    /// <summary>"50 Ton Reinforcing steel at 40,000 EGP per Ton", lines joined.</summary>
    public static Text Lines(IEnumerable<RequisitionLine> lines)
    {
        var list = lines.OrderBy(line => line.Id).ToList();
        return new Text(
            string.Join("، ", list.Select(line =>
                $"{Receipts.ReceiptNotices.Format(line.Quantity)} {line.Unit} {line.Description}" + (line.ProposedUnitPrice is { } price ? $" بسعر {Receipts.ReceiptNotices.Format(price)} جنيه للـ{line.Unit}" : ""))),
            string.Join(", ", list.Select(line =>
                $"{Receipts.ReceiptNotices.Format(line.Quantity)} {line.Unit} {line.Description}" + (line.ProposedUnitPrice is { } price ? $" at EGP {Receipts.ReceiptNotices.Format(price)} per {line.Unit}" : ""))));
    }

    public static Text Funding(FundingSource source, IReadOnlyDictionary<int, UserSummary> people)
    {
        var holder = source.HolderUserId is { } id && people.TryGetValue(id, out var user) ? user : null;
        return source.Kind switch
        {
            FundingSourceKind.ProjectCustody => new Text($"عهدة المشروع لدى {holder?.NameAr}", $"the project custody held by {holder?.NameEn}"),
            FundingSourceKind.FinanceCustody => new Text($"عهدة {holder?.NameAr}", $"{holder?.NameEn}'s custody"),
            _ => new Text("خزينة الشركة", "the company treasury"),
        };
    }

    public static string Percent(decimal value) => decimal.Round(value, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
}
