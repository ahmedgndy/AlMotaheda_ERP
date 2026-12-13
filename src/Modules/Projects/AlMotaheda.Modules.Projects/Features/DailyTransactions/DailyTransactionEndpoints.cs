using System.Security.Claims;
using System.Text.Json;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Access.Contracts;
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

namespace AlMotaheda.Modules.Projects.Features.DailyTransactions;

/// <param name="CustodyOnlyCategories">Categories the module refuses on credit; null when the type has no category.</param>
internal sealed record DailyCapabilityView(
    string Key, string Group, string Method, string Route, IReadOnlyList<string> RouteValues, IReadOnlyList<string>? CustodyOnlyCategories);

internal sealed record DailyCountsView(int Draft, int Ready, int Processing, int Posted, int PendingApproval, int NeedsCorrection, int Failed)
{
    public static DailyCountsView Of(IEnumerable<DailyEntryState> states)
    {
        var list = states.ToList();
        int Count(DailyEntryState state) => list.Count(item => item == state);
        return new DailyCountsView(
            Count(DailyEntryState.Draft), Count(DailyEntryState.Ready), Count(DailyEntryState.Processing), Count(DailyEntryState.Posted),
            Count(DailyEntryState.PendingApproval), Count(DailyEntryState.NeedsCorrection), Count(DailyEntryState.Failed));
    }
}

internal sealed record DailyGroupCountView(string Capability, string Group, int Count);

/// <param name="Retired">Its capability is no longer offered: it can be removed (if never sent) but not sent.</param>
internal sealed record DailyEntryView(
    int Id,
    string Capability,
    string Group,
    int ProjectId,
    DateOnly EntryDate,
    string State,
    string AmountKind,
    string? EntityLabel,
    string? Description,
    decimal? Amount,
    decimal? Quantity,
    string? Unit,
    IReadOnlyList<int> DocumentIds,
    bool DocumentsLinked,
    JsonElement Route,
    JsonElement Body,
    JsonElement Labels,
    int Attempts,
    DateTime? LastAttemptAt,
    DateTime? PostedAt,
    string? PostedRecordType,
    int? PostedRecordId,
    string? PostedRoute,
    string? ModuleStatus,
    decimal? PostedAmount,
    string? ErrorCode,
    string? ErrorMessage,
    JsonElement? ErrorFields,
    bool Retired,
    bool CanEdit,
    bool CanRemove,
    bool CanSend,
    DateTime CreatedAt,
    string RowVersion)
{
    public static DailyEntryView From(DailyEntry entry)
    {
        var capability = DailyCapabilities.Find(entry.Capability);
        using var payload = JsonDocument.Parse(entry.Payload);
        var route = payload.RootElement.TryGetProperty("route", out var r) ? r.Clone() : EmptyObject();
        var body = payload.RootElement.TryGetProperty("body", out var b) ? b.Clone() : EmptyObject();
        var labels = payload.RootElement.TryGetProperty("labels", out var l) ? l.Clone() : EmptyObject();
        JsonElement? fields = null;
        if (entry.ErrorFields is { Length: > 0 } text)
        {
            using var parsed = JsonDocument.Parse(text);
            fields = parsed.RootElement.Clone();
        }

        var posted = DailyEntryRules.IsPosted(entry.State);
        return new DailyEntryView(
            entry.Id, entry.Capability, capability?.Group ?? "retired", entry.ProjectId, entry.EntryDate, entry.State.ToString(), entry.AmountKind.ToString(),
            entry.EntityLabel, entry.Description, entry.Amount, entry.Quantity, entry.Unit, DailyDocuments.Parse(entry.DocumentIds), entry.DocumentsLinked,
            route, body, labels, entry.Attempts, entry.LastAttemptAt, entry.PostedAt, entry.PostedRecordType, entry.PostedRecordId, entry.PostedRoute,
            entry.ModuleStatus, entry.PostedAmount, entry.ErrorCode, entry.ErrorMessage, fields,
            Retired: capability is null && !posted,
            CanEdit: capability is not null && DailyEntryRules.CanEdit(entry.State),
            CanRemove: DailyEntryRules.CanRemove(entry.State),
            CanSend: capability is not null && DailyEntryRules.CanSend(entry.State),
            entry.CreatedAt, RowVersions.Format(entry.RowVersion));
    }

    private static JsonElement EmptyObject()
    {
        using var empty = JsonDocument.Parse("{}");
        return empty.RootElement.Clone();
    }
}

internal sealed record DailyBatchView(
    int Id,
    int ProjectId,
    DateOnly BatchDate,
    string Status,
    DateTime CreatedAt,
    DateTime? ClosedAt,
    DailyCountsView Counts,
    IReadOnlyList<DailyGroupCountView> ByCapability,
    IReadOnlyList<DailyTotalView> Totals,
    IReadOnlyList<DailyEntryView> Entries,
    string RowVersion)
{
    public static DailyBatchView From(DailyBatch batch)
    {
        var entries = batch.Entries.OrderBy(entry => entry.SortOrder).ThenBy(entry => entry.Id).ToList();
        return new DailyBatchView(
            batch.Id, batch.ProjectId, batch.BatchDate, batch.Status.ToString(), batch.CreatedAt, batch.ClosedAt,
            DailyCountsView.Of(entries.Select(entry => entry.State)),
            entries.GroupBy(entry => entry.Capability)
                .Select(group => new DailyGroupCountView(group.Key, DailyCapabilities.Find(group.Key)?.Group ?? "retired", group.Count()))
                .ToList(),
            DailyEntryRules.Totals(entries.Select(entry => (entry.AmountKind, entry.State, entry.Amount, entry.PostedAmount))),
            entries.Select(DailyEntryView.From).ToList(),
            RowVersions.Format(batch.RowVersion));
    }
}

internal sealed record DailyBatchSummaryView(
    int Id, int ProjectId, string? ProjectCode, string? ProjectNameAr, string? ProjectNameEn, DateOnly BatchDate, string Status, DateTime CreatedAt, DailyCountsView Counts);

/// <summary>What the app sends to the module: the resolved route and the body with the entry's own key.</summary>
internal sealed record DailySendView(int EntryId, string Capability, string Method, string Path, Guid IdempotencyKey, JsonElement Body, int Attempt);

/// <summary>Archive document ids of an entry, kept as a small JSON array.</summary>
internal static class DailyDocuments
{
    public const int Max = 10;

    public static IReadOnlyList<int> Parse(string? text) =>
        string.IsNullOrEmpty(text) ? [] : JsonSerializer.Deserialize<List<int>>(text) ?? [];

    public static string? Format(IReadOnlyList<int>? ids) => ids is null or { Count: 0 } ? null : JsonSerializer.Serialize(ids);
}

/// <summary>
/// The daily transactions hub (doc 24): <c>/api/daily-transactions</c>. A private queue of the caller's day; every entry
/// is posted by the app through its own module's endpoint (<see cref="DailyCapabilities"/>) with the entry's key, and
/// the answer is recorded here. Nothing here changes a balance, a cost or an approval.
/// </summary>
internal static class DailyTransactionEndpoints
{
    internal sealed record BatchRequest(int? ProjectId, string? BatchDate);

    internal sealed record EntryRequest(
        string? Capability,
        int? ProjectId,
        string? EntryDate,
        JsonElement? Route,
        JsonElement? Body,
        bool? Complete,
        string? EntityLabel,
        string? Description,
        decimal? Amount,
        decimal? Quantity,
        string? Unit,
        IReadOnlyList<int>? DocumentIds,
        string? RowVersion = null,
        JsonElement? Labels = null);

    /// <param name="Outcome"><c>posted</c>, <c>refused</c> or <c>failed</c> (no clear answer).</param>
    internal sealed record ResultRequest(
        string? Outcome,
        int? HttpStatus,
        string? RecordType,
        int? RecordId,
        string? ModuleStatus,
        bool? PendingApproval,
        decimal? PostedAmount,
        string? ErrorCode,
        string? ErrorMessage,
        JsonElement? ErrorFields,
        bool? DocumentsLinked);

    internal sealed record BatchListResponse(IReadOnlyList<DailyBatchSummaryView> Items);

    internal sealed record CapabilitiesResponse(IReadOnlyList<DailyCapabilityView> Items);

    private const int MaxLabels = 40;
    private const int MaxLabelLength = 200;

    public const string EntryPosted = "entry_posted";
    public const string EntryLocked = "entry_locked";
    public const string EntryDraft = "entry_incomplete";
    public const string CapabilityRetired = "capability_retired";
    public const string BatchClosed = "batch_closed";
    public const string BatchUnsettled = "batch_unsettled";
    public const string NotProcessing = "entry_not_processing";

    public static void Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/daily-transactions");

        group.MapGet("/capabilities", Capabilities)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListDailyCapabilities")
            .WithSummary("The daily transaction types the caller may queue, each with the module endpoint that records it");

        group.MapGet("/batches", ListBatchesAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListDailyBatches")
            .WithSummary("The caller's own daily batches (open ones first), with their entry counts");

        group.MapPost("/batches", CreateBatchAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("CreateDailyBatch")
            .WithSummary("Start a day of transactions on a project in scope");

        group.MapGet("/batches/{batchId:int}", GetBatchAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("GetDailyBatch")
            .WithSummary("A daily batch: its entries, their states, counts by type and totals by kind (obligations, payments, expenses, transfers apart)");

        group.MapPost("/batches/{batchId:int}/close", CloseBatchAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("CloseDailyBatch")
            .WithSummary("Close a daily batch; refused (409 batch_unsettled) while an entry is being sent or failed without a clear answer");

        group.MapPost("/batches/{batchId:int}/entries", AddEntryAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("AddDailyEntry")
            .WithSummary("Queue a transaction as the exact request of its module (no balance changes)");

        group.MapPut("/batches/{batchId:int}/entries/{entryId:int}", UpdateEntryAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("UpdateDailyEntry")
            .WithSummary("Edit a queued transaction that its module holds nothing of (Draft, Ready, Needs correction)");

        group.MapDelete("/batches/{batchId:int}/entries/{entryId:int}", RemoveEntryAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("RemoveDailyEntry")
            .WithSummary("Remove a queued transaction that was never recorded by its module");

        group.MapPost("/batches/{batchId:int}/entries/{entryId:int}/send", SendAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("SendDailyEntry")
            .WithSummary("Re-check an entry (permission in the database, project scope, capability) and hand out its module route and body with its own idempotency key");

        group.MapPost("/batches/{batchId:int}/entries/{entryId:int}/result", RecordResultAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("RecordDailyEntryResult")
            .WithSummary("Record the module's answer to a sent entry: posted (with the record), refused (with the reason) or failed");

        group.MapPost("/batches/{batchId:int}/entries/{entryId:int}/documents-linked", DocumentsLinkedAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("MarkDailyEntryDocumentsLinked")
            .WithSummary("Note that a posted entry's documents are now linked to its record");
    }

    internal static Ok<CapabilitiesResponse> Capabilities(HttpContext httpContext) =>
        TypedResults.Ok(new CapabilitiesResponse(DailyCapabilities.All
            .Where(capability => capability.AllowedFor(httpContext.User))
            .Select(capability => new DailyCapabilityView(capability.Key, capability.Group, "POST", capability.Route, capability.RouteValues, capability.CustodyOnlyCategories))
            .ToList()));

    internal static async Task<Results<Ok<BatchListResponse>, ProblemHttpResult>> ListBatchesAsync(
        string? status, HttpContext httpContext, ProjectsDbContext db, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var query = db.DailyBatches.AsNoTracking().Where(batch => batch.UserId == caller.UserId);
        if (Input.TryParseName<DailyBatchStatus>(status, out var wanted))
        {
            query = query.Where(batch => batch.Status == wanted);
        }

        var rows = await query
            .OrderBy(batch => batch.Status)
            .ThenByDescending(batch => batch.BatchDate)
            .ThenByDescending(batch => batch.Id)
            .Take(50)
            .Select(batch => new
            {
                batch.Id, batch.ProjectId, batch.BatchDate, batch.Status, batch.CreatedAt,
                Project = db.Projects.Where(project => project.Id == batch.ProjectId).Select(project => new { project.Code, project.NameAr, project.NameEn }).FirstOrDefault(),
                States = batch.Entries.Select(entry => entry.State).ToList(),
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new BatchListResponse(rows
            .Select(row => new DailyBatchSummaryView(row.Id, row.ProjectId, row.Project?.Code, row.Project?.NameAr, row.Project?.NameEn, row.BatchDate, row.Status.ToString(), row.CreatedAt, DailyCountsView.Of(row.States)))
            .ToList()));
    }

    internal static async Task<Results<Created<DailyBatchView>, ValidationProblem, ProblemHttpResult>> CreateBatchAsync(
        BatchRequest request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CompanyClock clock, ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.ProjectId is null or < 1)
        {
            errors.Add("projectId", "Choose the project.");
        }

        var date = request.BatchDate is null ? clock.Today : Input.RequiredDate(request.BatchDate, errors, "batchDate", "The date");
        if (date > clock.Today)
        {
            errors.Add("batchDate", "The date can't be in the future.");
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, request.ProjectId!.Value, cancellationToken) is not { } project)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        var now = clock.UtcNow;
        var batch = new DailyBatch
        {
            UserId = caller.UserId,
            ProjectId = project.ProjectId,
            BatchDate = date!.Value,
            Status = DailyBatchStatus.Open,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.DailyBatches.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        log.DailyBatchStarted(caller.UserId, batch.Id, batch.ProjectId);
        return TypedResults.Created($"/api/daily-transactions/batches/{batch.Id}", DailyBatchView.From(batch));
    }

    internal static async Task<Results<Ok<DailyBatchView>, ProblemHttpResult>> GetBatchAsync(
        int batchId, HttpContext httpContext, ProjectsDbContext db, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var batch = await db.DailyBatches.AsNoTracking().Include(row => row.Entries)
            .FirstOrDefaultAsync(row => row.Id == batchId && row.UserId == caller.UserId, cancellationToken);
        return batch is null ? BatchNotFound() : TypedResults.Ok(DailyBatchView.From(batch));
    }

    internal static async Task<Results<Ok<DailyBatchView>, ProblemHttpResult>> CloseBatchAsync(
        int batchId, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var batch = await LoadAsync(db, caller, batchId, cancellationToken);
        if (batch is null)
        {
            return BatchNotFound();
        }

        if (batch.Status == DailyBatchStatus.Closed)
        {
            return TypedResults.Ok(DailyBatchView.From(batch));
        }

        if (batch.Entries.Any(entry => DailyEntryRules.BlocksClosing(entry.State)))
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, BatchUnsettled,
                "Some entries were sent without a clear answer. Retry them before closing the day.");
        }

        var now = clock.UtcNow;
        batch.Status = DailyBatchStatus.Closed;
        batch.ClosedAt = now;
        batch.UpdatedAt = now;
        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        log.DailyBatchClosed(caller.UserId, batch.Id);
        return TypedResults.Ok(DailyBatchView.From(batch));
    }

    internal static async Task<Results<Created<DailyEntryView>, ValidationProblem, ProblemHttpResult>> AddEntryAsync(
        int batchId, EntryRequest request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CompanyClock clock,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var batch = await LoadAsync(db, caller, batchId, cancellationToken);
        if (batch is null)
        {
            return BatchNotFound();
        }

        if (batch.Status == DailyBatchStatus.Closed)
        {
            return Closed();
        }

        var (form, problem) = await ValidateAsync(request, httpContext.User, access, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (form!.Errors is { } errors)
        {
            return ProjectProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        var entry = new DailyEntry
        {
            Batch = batch,
            IdempotencyKey = Guid.NewGuid(),
            SortOrder = batch.Entries.Count == 0 ? 1 : batch.Entries.Max(row => row.SortOrder) + 1,
            CreatedAt = now,
        };
        form.ApplyTo(entry, now);
        batch.Entries.Add(entry);
        batch.UpdatedAt = now;
        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return TypedResults.Created($"/api/daily-transactions/batches/{batch.Id}/entries/{entry.Id}", DailyEntryView.From(entry));
    }

    internal static async Task<Results<Ok<DailyEntryView>, ValidationProblem, ProblemHttpResult>> UpdateEntryAsync(
        int batchId, int entryId, EntryRequest request, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, CompanyClock clock,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var versionErrors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(request.RowVersion, versionErrors);
        if (versionErrors.HasErrors)
        {
            return ProjectProblems.Validation(versionErrors);
        }

        var (batch, entry) = await LoadEntryAsync(db, caller, batchId, entryId, cancellationToken);
        if (entry is null)
        {
            return EntryNotFound();
        }

        if (batch!.Status == DailyBatchStatus.Closed)
        {
            return Closed();
        }

        if (!DailyEntryRules.CanEdit(entry.State))
        {
            return Locked(entry.State);
        }

        if (!entry.RowVersion.AsSpan().SequenceEqual(rowVersion))
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        // The type of a queued entry stays: another type is another entry (and another key).
        if (request.Capability is not null && request.Capability != entry.Capability)
        {
            var errors = new ValidationErrors();
            errors.Add("capability", "The type of a queued transaction can't change. Remove it and add a new one.");
            return ProjectProblems.Validation(errors);
        }

        var (form, problem) = await ValidateAsync(request with { Capability = entry.Capability }, httpContext.User, access, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (form!.Errors is { } fieldErrors)
        {
            return ProjectProblems.Validation(fieldErrors);
        }

        var now = clock.UtcNow;
        form.ApplyTo(entry, now);
        batch.UpdatedAt = now;
        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return TypedResults.Ok(DailyEntryView.From(entry));
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> RemoveEntryAsync(
        int batchId, int entryId, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var (batch, entry) = await LoadEntryAsync(db, caller, batchId, entryId, cancellationToken);
        if (entry is null)
        {
            return EntryNotFound();
        }

        if (batch!.Status == DailyBatchStatus.Closed)
        {
            return Closed();
        }

        if (!DailyEntryRules.CanRemove(entry.State))
        {
            return Locked(entry.State);
        }

        db.DailyEntries.Remove(entry);
        batch.UpdatedAt = clock.UtcNow;
        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return TypedResults.NoContent();
    }

    internal static async Task<Results<Ok<DailySendView>, ProblemHttpResult>> SendAsync(
        int batchId, int entryId, HttpContext httpContext, ProjectsDbContext db, IProjectAccess access, IPermissionCheck permissions,
        CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var (batch, entry) = await LoadEntryAsync(db, caller, batchId, entryId, cancellationToken);
        if (entry is null)
        {
            return EntryNotFound();
        }

        if (batch!.Status == DailyBatchStatus.Closed)
        {
            return Closed();
        }

        if (DailyEntryRules.IsPosted(entry.State))
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, EntryPosted, "This transaction is already recorded in its module. It is never sent twice.");
        }

        if (entry.State == DailyEntryState.Draft)
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, EntryDraft, "Complete this transaction before submitting it.");
        }

        if (DailyCapabilities.Find(entry.Capability) is not { } capability)
        {
            log.DailyEntryRefused(caller.UserId, entry.Id, entry.Capability, "capability retired");
            return ApiProblem.Create(StatusCodes.Status409Conflict, CapabilityRetired, "This type of transaction is no longer offered here. Use its own screen.");
        }

        // The server checks again now: the permission in the database (the token may be 15 minutes old) and the project.
        if (!await StillAllowedAsync(httpContext.User, caller.UserId, capability, permissions, cancellationToken))
        {
            log.DailyEntryRefused(caller.UserId, entry.Id, entry.Capability, "permission no longer held");
            return ApiProblem.ForbiddenResult("You may no longer record this type of transaction.");
        }

        if (await access.FindVisibleAsync(httpContext.User, entry.ProjectId, cancellationToken) is not { } project)
        {
            log.DailyEntryRefused(caller.UserId, entry.Id, entry.Capability, "project out of scope");
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        using var payload = JsonDocument.Parse(entry.Payload);
        var routeValues = new Dictionary<string, int> { ["projectId"] = entry.ProjectId };
        if (payload.RootElement.TryGetProperty("route", out var route) && route.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in route.EnumerateObject())
            {
                if (property.Value.TryGetInt32(out var value))
                {
                    routeValues[property.Name] = value;
                }
            }
        }

        if (capability.RouteValues.Any(name => !routeValues.ContainsKey(name)))
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, EntryDraft, "This transaction misses what it is for. Edit it first.");
        }

        var now = clock.UtcNow;
        entry.State = DailyEntryState.Processing;
        entry.Attempts++;
        entry.LastAttemptAt = now;
        entry.UpdatedAt = now;
        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        log.DailyEntrySent(caller.UserId, entry.Id, entry.Capability, entry.Attempts);
        var body = WithKey(payload.RootElement.GetProperty("body"), entry.IdempotencyKey);
        return TypedResults.Ok(new DailySendView(entry.Id, entry.Capability, "POST", DailyRoutes.Fill(capability.Route, routeValues), entry.IdempotencyKey, body, entry.Attempts));
    }

    internal static async Task<Results<Ok<DailyEntryView>, ValidationProblem, ProblemHttpResult>> RecordResultAsync(
        int batchId, int entryId, ResultRequest request, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var outcome = request.Outcome?.Trim().ToLowerInvariant();
        if (outcome is not (DailyEntryRules.Outcomes.Posted or DailyEntryRules.Outcomes.Refused or DailyEntryRules.Outcomes.Failed))
        {
            errors.Add("outcome", "outcome must be posted, refused or failed.");
        }

        if (outcome == DailyEntryRules.Outcomes.Posted && request.RecordId is < 1)
        {
            errors.Add("recordId", "recordId is not valid.");
        }

        var recordType = Input.OptionalText(request.RecordType, DailyEntryConfiguration.RecordTypeMaxLength, errors, "recordType", "The record type");
        var moduleStatus = Input.OptionalText(request.ModuleStatus, DailyEntryConfiguration.ModuleStatusMaxLength, errors, "moduleStatus", "The status");
        var errorCode = Input.OptionalText(request.ErrorCode, DailyEntryConfiguration.ErrorCodeMaxLength, errors, "errorCode", "The error code");
        var message = Clip(Input.Clean(request.ErrorMessage), DailyEntryConfiguration.ErrorMessageMaxLength);
        var fields = request.ErrorFields is { ValueKind: JsonValueKind.Object } errorFields ? Clip(errorFields.GetRawText(), DailyEntryConfiguration.ErrorFieldsMaxLength) : null;
        if (fields is not null && fields.Length == DailyEntryConfiguration.ErrorFieldsMaxLength)
        {
            fields = null; // clipped JSON would not parse; the message still says why
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var (_, entry) = await LoadEntryAsync(db, caller, batchId, entryId, cancellationToken);
        if (entry is null)
        {
            return EntryNotFound();
        }

        var next = DailyEntryRules.AfterAnswer(outcome!, request.PendingApproval == true);

        // A posted entry stays posted: a late or repeated answer never moves it back, and never posts it again.
        if (DailyEntryRules.IsPosted(entry.State))
        {
            return DailyEntryRules.IsPosted(next)
                ? TypedResults.Ok(DailyEntryView.From(entry))
                : ApiProblem.Create(StatusCodes.Status409Conflict, EntryPosted, "This transaction is already recorded in its module.");
        }

        if (entry.State != DailyEntryState.Processing)
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, NotProcessing, "This transaction was not being sent.");
        }

        var now = clock.UtcNow;
        entry.State = next;
        entry.UpdatedAt = now;
        if (DailyEntryRules.IsPosted(next))
        {
            entry.PostedAt = now;
            entry.PostedBy = caller.UserId;
            entry.PostedRecordType = recordType;
            entry.PostedRecordId = request.RecordId;
            entry.PostedRoute = DailyCapabilities.Find(entry.Capability) is { } capability
                ? Clip(ResolvedRoute(capability, entry), DailyEntryConfiguration.RouteMaxLength)
                : null;
            entry.ModuleStatus = moduleStatus;
            entry.PostedAmount = request.PostedAmount;
            entry.DocumentsLinked = request.DocumentsLinked == true || DailyDocuments.Parse(entry.DocumentIds).Count == 0;
            entry.ErrorCode = null;
            entry.ErrorMessage = null;
            entry.ErrorFields = null;
        }
        else
        {
            entry.ErrorCode = errorCode ?? (request.HttpStatus is { } status ? $"http_{status}" : "no_answer");
            entry.ErrorMessage = message;
            entry.ErrorFields = fields;
        }

        if (await SaveAsync(db, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (DailyEntryRules.IsPosted(next))
        {
            log.DailyEntryPosted(entry.Id, entry.Capability, next.ToString(), recordType, request.RecordId);
        }
        else
        {
            log.DailyEntryNotPosted(entry.Id, entry.Capability, next.ToString(), request.HttpStatus, entry.ErrorCode);
        }

        return TypedResults.Ok(DailyEntryView.From(entry));
    }

    internal static async Task<Results<Ok<DailyEntryView>, ProblemHttpResult>> DocumentsLinkedAsync(
        int batchId, int entryId, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var (_, entry) = await LoadEntryAsync(db, caller, batchId, entryId, cancellationToken);
        if (entry is null)
        {
            return EntryNotFound();
        }

        if (!DailyEntryRules.IsPosted(entry.State))
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, NotProcessing, "Documents are linked once the transaction is recorded.");
        }

        if (!entry.DocumentsLinked)
        {
            entry.DocumentsLinked = true;
            entry.UpdatedAt = clock.UtcNow;
            if (await SaveAsync(db, cancellationToken) is { } conflict)
            {
                return conflict;
            }
        }

        return TypedResults.Ok(DailyEntryView.From(entry));
    }

    /// <summary>A checked entry form, or the field errors.</summary>
    private sealed record EntryForm(
        DailyCapability Capability,
        int ProjectId,
        DateOnly EntryDate,
        bool Complete,
        string Payload,
        DailyAmountKind Kind,
        string? EntityLabel,
        string? Description,
        decimal? Amount,
        decimal? Quantity,
        string? Unit,
        IReadOnlyList<int> DocumentIds,
        ValidationErrors? Errors)
    {
        public void ApplyTo(DailyEntry entry, DateTime now)
        {
            entry.Capability = Capability.Key;
            entry.ProjectId = ProjectId;
            entry.EntryDate = EntryDate;
            entry.State = Complete ? DailyEntryState.Ready : DailyEntryState.Draft;
            entry.Payload = Payload;
            entry.AmountKind = Kind;
            entry.EntityLabel = EntityLabel;
            entry.Description = Description;
            entry.Amount = Amount;
            entry.Quantity = Quantity;
            entry.Unit = Unit;
            entry.DocumentIds = DailyDocuments.Format(DocumentIds);
            entry.DocumentsLinked = false;
            entry.ErrorCode = null;
            entry.ErrorMessage = null;
            entry.ErrorFields = null;
            entry.UpdatedAt = now;
        }

        public static EntryForm Invalid(ValidationErrors errors) =>
            new(null!, 0, default, false, string.Empty, DailyAmountKind.None, null, null, null, null, null, [], errors);
    }

    private static async Task<(EntryForm? Form, ProblemHttpResult? Problem)> ValidateAsync(
        EntryRequest request, ClaimsPrincipal user, IProjectAccess access, CompanyClock clock, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var capability = DailyCapabilities.Find(request.Capability);
        if (capability is null)
        {
            errors.Add("capability", "This type of transaction is not offered here.");
        }
        else if (!capability.AllowedFor(user))
        {
            return (null, ApiProblem.ForbiddenResult("You may not record this type of transaction."));
        }

        if (request.ProjectId is null or < 1)
        {
            errors.Add("projectId", "Choose the project.");
        }

        var date = Input.RequiredDate(request.EntryDate, errors, "entryDate", "The date");
        if (date > clock.Today)
        {
            errors.Add("entryDate", "The date can't be in the future.");
        }

        var routeValues = new Dictionary<string, int>();
        if (request.Route is { ValueKind: JsonValueKind.Object } route)
        {
            foreach (var property in route.EnumerateObject())
            {
                if (capability is not null && !capability.RouteValues.Contains(property.Name))
                {
                    errors.Add($"route.{property.Name}", "This value is not part of the transaction's route.");
                }
                else if (!property.Value.TryGetInt32(out var value) || value < 1)
                {
                    errors.Add($"route.{property.Name}", "Not a valid id.");
                }
                else
                {
                    routeValues[property.Name] = value;
                }
            }
        }
        else if (request.Route is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            errors.Add("route", "route must be an object.");
        }

        var body = request.Body is { ValueKind: JsonValueKind.Object } given ? given : (JsonElement?)null;
        if (body is null)
        {
            errors.Add("body", "body must be the module's request, as an object.");
        }
        else if (capability?.BodyKind is { } bodyKind && !string.Equals(DailyCapabilities.Text(body.Value, "kind"), bodyKind, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("body.kind", $"This type of transaction sends kind {bodyKind}.");
        }

        var complete = request.Complete == true;
        if (complete && capability is not null && capability.RouteValues.Any(name => !routeValues.ContainsKey(name)))
        {
            errors.Add("route", "Choose what this transaction is for.");
        }

        var label = Input.OptionalText(request.EntityLabel, DailyEntryConfiguration.EntityLabelMaxLength, errors, "entityLabel", "The name");
        var description = Input.OptionalText(request.Description, DailyEntryConfiguration.DescriptionMaxLength, errors, "description", "The description");
        var unit = Input.OptionalText(request.Unit, DailyEntryConfiguration.UnitMaxLength, errors, "unit", "The unit");
        if (request.Amount is < 0 or > 999_999_999_999m)
        {
            errors.Add("amount", "The amount is not valid.");
        }

        if (request.Quantity is < 0 or > 999_999_999m)
        {
            errors.Add("quantity", "The quantity is not valid.");
        }

        // The names the app shows for the ids it picked (worker, item…): kept for the queue, never sent to the module.
        var labels = new Dictionary<string, string>();
        if (request.Labels is { ValueKind: JsonValueKind.Object } givenLabels)
        {
            foreach (var property in givenLabels.EnumerateObject())
            {
                if (labels.Count >= MaxLabels || property.Value.ValueKind != JsonValueKind.String || property.Name.Length > MaxLabelLength
                    || property.Value.GetString()!.Length > MaxLabelLength)
                {
                    errors.Add("labels", $"Up to {MaxLabels} names of up to {MaxLabelLength} characters.");
                    break;
                }

                labels[property.Name] = property.Value.GetString()!;
            }
        }
        else if (request.Labels is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            errors.Add("labels", "labels must be an object.");
        }

        var documents = request.DocumentIds?.Distinct().ToList() ?? [];
        if (documents.Count > DailyDocuments.Max || documents.Any(id => id < 1))
        {
            errors.Add("documentIds", $"Up to {DailyDocuments.Max} documents.");
        }

        string payload = string.Empty;
        if (body is not null)
        {
            payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["route"] = routeValues,
                ["body"] = WithoutKey(body.Value),
                ["labels"] = labels,
            });
            if (payload.Length > DailyEntryConfiguration.PayloadMaxLength)
            {
                errors.Add("body", "The transaction is too large.");
            }
        }

        if (errors.HasErrors)
        {
            return (EntryForm.Invalid(errors), null);
        }

        if (await access.FindVisibleAsync(user, request.ProjectId!.Value, cancellationToken) is not { } project)
        {
            return (null, ProjectProblems.ProjectNotFound());
        }

        if (project.WritesBlocked)
        {
            return (null, ProjectProblems.CompletedProject());
        }

        return (new EntryForm(
            capability!, project.ProjectId, date!.Value, complete, payload, capability!.Kind(body!.Value), label, description, request.Amount,
            request.Quantity, unit, documents, null), null);
    }

    private static async Task<bool> StillAllowedAsync(
        ClaimsPrincipal user, int userId, DailyCapability capability, IPermissionCheck permissions, CancellationToken cancellationToken)
    {
        if (user.GetSessionId() is not { } sessionId)
        {
            return false;
        }

        foreach (var (module, action) in capability.AnyOf)
        {
            if (await permissions.HoldsAsync(userId, sessionId, module, action.ToString(), cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The body as stored: any key the app sent is dropped, the entry's own key is added at send time.</summary>
    private static JsonElement WithoutKey(JsonElement body) => Rewrite(body, key: null);

    private static JsonElement WithKey(JsonElement body, Guid key) => Rewrite(body, key);

    private static JsonElement Rewrite(JsonElement body, Guid? key)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in body.EnumerateObject())
            {
                if (!property.Name.Equals("idempotencyKey", StringComparison.OrdinalIgnoreCase))
                {
                    property.WriteTo(writer);
                }
            }

            if (key is { } value)
            {
                writer.WriteString("idempotencyKey", value.ToString());
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static string ResolvedRoute(DailyCapability capability, DailyEntry entry)
    {
        using var payload = JsonDocument.Parse(entry.Payload);
        var values = new Dictionary<string, int> { ["projectId"] = entry.ProjectId };
        if (payload.RootElement.TryGetProperty("route", out var route) && route.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in route.EnumerateObject())
            {
                if (property.Value.TryGetInt32(out var value))
                {
                    values[property.Name] = value;
                }
            }
        }

        return capability.RouteValues.All(values.ContainsKey) ? DailyRoutes.Fill(capability.Route, values) : capability.Route;
    }

    private static Task<DailyBatch?> LoadAsync(ProjectsDbContext db, ProjectCaller caller, int batchId, CancellationToken cancellationToken) =>
        db.DailyBatches.Include(batch => batch.Entries).FirstOrDefaultAsync(batch => batch.Id == batchId && batch.UserId == caller.UserId, cancellationToken);

    private static async Task<(DailyBatch? Batch, DailyEntry? Entry)> LoadEntryAsync(
        ProjectsDbContext db, ProjectCaller caller, int batchId, int entryId, CancellationToken cancellationToken)
    {
        var entry = await db.DailyEntries.Include(row => row.Batch)
            .FirstOrDefaultAsync(row => row.Id == entryId && row.BatchId == batchId && row.Batch.UserId == caller.UserId, cancellationToken);
        return (entry?.Batch, entry);
    }

    private static async Task<ProblemHttpResult?> SaveAsync(ProjectsDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
    }

    private static string? Clip(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];

    private static ProblemHttpResult BatchNotFound() => ApiProblem.NotFoundResult("The day's transactions were not found.");

    private static ProblemHttpResult EntryNotFound() => ApiProblem.NotFoundResult("The transaction was not found.");

    private static ProblemHttpResult Closed() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, BatchClosed, "This day's transactions are closed.");

    private static ProblemHttpResult Locked(DailyEntryState state) => DailyEntryRules.IsPosted(state)
        ? ApiProblem.Create(StatusCodes.Status409Conflict, EntryPosted, "This transaction is already recorded in its module; change it there.")
        : ApiProblem.Create(StatusCodes.Status409Conflict, EntryLocked, "This transaction may already be recorded in its module. Retry it; it can't be edited or removed now.");
}
