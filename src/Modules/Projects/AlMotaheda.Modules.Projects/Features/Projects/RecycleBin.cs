using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Data.Configurations;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Projects;

/// <summary>
/// The project Recycle Bin: <c>POST /api/projects/{id}/delete</c>, <c>POST /api/projects/{id}/restore</c> and
/// <c>GET /api/projects/recycle-bin</c>. Executive only, like creating a project.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>Deleting only marks the project (<see cref="Project.DeletedAt"/>). Nothing else is changed or removed: its
///   expenses, payments, custody, certificates, documents, team history and audit trail all stay, and the reports and
///   ledgers that span projects keep counting them. The project leaves every active list and screen, and no new work
///   can be recorded on it.</item>
///   <item>Restoring clears the mark on the same row, so the project comes back with its id and every record linked to
///   it, without copying or re-posting anything. It is refused when another project in use took its code meanwhile.</item>
///   <item>Both run under the project's lock and refuse a second delete or restore (409), so a double tap or two people
///   at once change it once.</item>
///   <item>After <see cref="Project.RetentionDays"/> days <see cref="ProjectRetention"/> removes a project with no
///   records at all, and keeps one that has records, with its history, no longer restorable.</item>
/// </list>
/// </remarks>
internal static class RecycleBin
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    internal sealed record DeleteRequest(string? Reason, string? RowVersion);

    internal sealed record RestoreRequest(string? RowVersion);

    /// <param name="DaysLeft">Whole days left to restore it (0 on the last day); 0 once the retention ended.</param>
    /// <param name="Archived">The retention ended and the project is kept with its records; it can't be restored.</param>
    internal sealed record Item(
        int Id,
        string Code,
        string NameAr,
        string NameEn,
        string? ClientNameAr,
        string ClientNameEn,
        string Status,
        DateTime DeletedAt,
        PersonRef DeletedBy,
        string? Reason,
        DateTime RetainUntil,
        int DaysLeft,
        bool Archived,
        bool CanRestore,
        string RowVersion);

    internal sealed record Response(IReadOnlyList<Item> Items, int Page, int PageSize, int TotalCount);

    public static void Map(IEndpointRouteBuilder projects)
    {
        projects.MapGet("/recycle-bin", ListAsync)
            .RequireExecutive()
            .WithName("ListDeletedProjects")
            .WithSummary("The projects in the Recycle Bin, newest first (search: code or name). Executive only");

        projects.MapPost("/{projectId:int}/delete", DeleteAsync)
            .RequireExecutive()
            .WithName("DeleteProject")
            .WithSummary("Move a project to the Recycle Bin for 90 days; all its records stay (Executive only)");

        projects.MapPost("/{projectId:int}/restore", RestoreAsync)
            .RequireExecutive()
            .WithName("RestoreProject")
            .WithSummary("Bring a project back from the Recycle Bin with all its records (Executive only)");
    }

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext,
        ProjectsDbContext db,
        IUserDirectory users,
        ExecutiveGate gate,
        BusinessCalendar calendar,
        CancellationToken cancellationToken,
        string? search = null,
        int page = 1,
        int pageSize = DefaultPageSize)
    {
        var errors = new ValidationErrors();
        if (page is < 1 or > ListProjects.MaxPage)
        {
            errors.Add("page", $"page must be between 1 and {ListProjects.MaxPage}.");
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors.Add("pageSize", $"pageSize must be between 1 and {MaxPageSize}.");
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, "ListDeletedProjects", cancellationToken) is { } refusal)
        {
            return refusal;
        }

        var query = db.Projects.AsNoTracking().Where(project => project.DeletedAt != null);
        if (Input.Clean(search) is { } text)
        {
            query = query.Where(project => project.Code.Contains(text) || project.NameEn.Contains(text) || project.NameAr.Contains(text));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(project => project.DeletedAt)
            .ThenByDescending(project => project.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var people = await users.FindAsync(rows.Select(row => row.DeletedBy!.Value).Distinct().ToList(), cancellationToken);
        var now = calendar.UtcNow;
        var items = rows.Select(row => ToItem(row, people, now)).ToList();
        return TypedResults.Ok(new Response(items, page, pageSize, totalCount));
    }

    internal static async Task<Results<Ok<Item>, ValidationProblem, ProblemHttpResult>> DeleteAsync(
        int projectId,
        DeleteRequest request,
        HttpContext httpContext,
        ProjectsDbContext db,
        IUserDirectory users,
        ExecutiveGate gate,
        BusinessCalendar calendar,
        ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.Clean(request.Reason);
        if (reason?.Length > ProjectConfiguration.DeletionReasonMaxLength)
        {
            errors.Add("reason", $"The reason can be at most {ProjectConfiguration.DeletionReasonMaxLength} characters.");
        }

        var rowVersion = request.RowVersion is null ? null : RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, "DeleteProject", cancellationToken) is { } refusal)
        {
            return refusal;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var project = await db.Projects.SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.DeletedAt is not null)
        {
            return ProjectProblems.AlreadyDeleted();
        }

        var now = calendar.UtcNow;
        project.DeletedAt = now;
        project.DeletedBy = caller.UserId;
        project.DeletionReason = reason;
        project.RetainUntil = now.AddDays(Project.RetentionDays);
        project.UpdatedAt = now;
        project.UpdatedBy = caller.UserId;
        if (rowVersion is not null)
        {
            db.Entry(project).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion;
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
        log.ProjectDeleted(caller.UserId, project.Id, project.RetainUntil.Value);

        var people = await users.FindAsync([caller.UserId], cancellationToken);
        return TypedResults.Ok(ToItem(project, people, now));
    }

    internal static async Task<Results<Ok<ProjectDetails>, ValidationProblem, ProblemHttpResult>> RestoreAsync(
        int projectId,
        RestoreRequest request,
        HttpContext httpContext,
        ProjectsDbContext db,
        ProjectAccess access,
        IUserDirectory users,
        ExecutiveGate gate,
        BusinessCalendar calendar,
        ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = request.RowVersion is null ? null : RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, "RestoreProject", cancellationToken) is { } refusal)
        {
            return refusal;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var project = await db.Projects.SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.DeletedAt is null)
        {
            return ProjectProblems.NotDeleted();
        }

        var now = calendar.UtcNow;
        if (project.ArchivedAt is not null || project.RetainUntil <= now)
        {
            return ProjectProblems.RetentionOver();
        }

        if (await db.Projects.AnyAsync(other => other.Id != projectId && other.Code == project.Code && other.DeletedAt == null, cancellationToken))
        {
            return ProjectProblems.CodeTakenOnRestore(project.Code);
        }

        project.DeletedAt = null;
        project.DeletedBy = null;
        project.DeletionReason = null;
        project.RetainUntil = null;
        project.RestoredAt = now;
        project.RestoredBy = caller.UserId;
        project.UpdatedAt = now;
        project.UpdatedBy = caller.UserId;
        if (rowVersion is not null)
        {
            db.Entry(project).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (UniqueViolations.IndexOf(exception) == ProjectConfiguration.CodeIndex)
        {
            return ProjectProblems.CodeTakenOnRestore(project.Code);
        }

        await transaction.CommitAsync(cancellationToken);
        log.ProjectRestored(caller.UserId, project.Id);

        var details = await ProjectDetails.LoadAsync(db, access, users, caller, project.Id, cancellationToken);
        return details is null ? ProjectProblems.ProjectNotFound() : TypedResults.Ok(details);
    }

    private static Item ToItem(Project project, IReadOnlyDictionary<int, UserSummary> people, DateTime now)
    {
        var retainUntil = project.RetainUntil!.Value;
        var archived = project.ArchivedAt is not null;
        var open = !archived && retainUntil > now;
        return new Item(
            project.Id,
            project.Code,
            project.NameAr,
            project.NameEn,
            project.ClientNameAr,
            project.ClientNameEn,
            project.Status.ToString(),
            project.DeletedAt!.Value,
            PersonRef.From(project.DeletedBy!.Value, people),
            project.DeletionReason,
            retainUntil,
            open ? (int)Math.Floor((retainUntil - now).TotalDays) : 0,
            archived,
            open,
            RowVersions.Format(project.RowVersion));
    }
}

/// <summary>
/// The end of the 90 days: a deleted project with no records anywhere is removed with its team list; one with any
/// record (money, documents, work, notifications aside) is kept with all of it, and is no longer restorable.
/// </summary>
/// <remarks>
/// "Any record" is every column named <c>…ProjectId</c> in every schema of the database, read from the database's own
/// catalog, so a table added later is covered without changing this class. Only the project's team rows are removed
/// with it; the append-only audit trail and notifications stay as they are. A removal that still meets a foreign key
/// is rolled back and the project is kept instead. Never touches a project in use.
/// </remarks>
internal sealed class ProjectRetention(ProjectsDbContext db, ProjectsLog log)
{
    /// <summary>Columns that don't make a project worth keeping: its own team, and records about records.</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "projects.ProjectMember.ProjectId",
        "platform.AuditEntry.ProjectId",
        "platform.Notification.ProjectId",
    };

    /// <summary>Ends the retention of every deleted project whose 90 days are over. Returns (removed, kept).</summary>
    public async Task<(int Removed, int Kept)> RunAsync(DateTime now, CancellationToken cancellationToken)
    {
        var due = await db.Projects.AsNoTracking()
            .Where(project => project.DeletedAt != null && project.ArchivedAt == null && project.RetainUntil <= now)
            .OrderBy(project => project.Id)
            .Select(project => project.Id)
            .ToListAsync(cancellationToken);

        var removed = 0;
        var kept = 0;
        foreach (var projectId in due)
        {
            switch (await EndAsync(projectId, now, cancellationToken))
            {
                case true: removed++; break;
                case false: kept++; break;
            }
        }

        return (removed, kept);
    }

    /// <summary>True: removed. False: kept with its records. Null: no longer due (restored meanwhile) or busy.</summary>
    private async Task<bool?> EndAsync(int projectId, DateTime now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return null;
        }

        var project = await db.Projects.SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
        if (project is not { DeletedAt: not null, ArchivedAt: null } || project.RetainUntil > now)
        {
            return null;
        }

        if (await FirstRecordAsync(projectId, cancellationToken) is { } holder)
        {
            await KeepAsync(project, now, transaction, $"has records in {holder}", cancellationToken);
            return false;
        }

        var memberIds = await db.ProjectMembers.Where(member => member.ProjectId == projectId).Select(member => member.Id).ToListAsync(cancellationToken);
        try
        {
            db.ProjectMemberScopes.RemoveRange(await db.ProjectMemberScopes.Where(scope => memberIds.Contains(scope.MemberId)).ToListAsync(cancellationToken));
            db.ProjectMembers.RemoveRange(await db.ProjectMembers.Where(member => member.ProjectId == projectId).ToListAsync(cancellationToken));
            db.Projects.Remove(project);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            log.ProjectPurged(projectId, project.Code);
            return true;
        }
        catch (DbUpdateException exception)
        {
            // Something still points at the project: keep it.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            await using var retry = await db.Database.BeginTransactionAsync(cancellationToken);
            var again = await db.Projects.SingleAsync(candidate => candidate.Id == projectId, cancellationToken);
            await KeepAsync(again, now, retry, $"removal refused: {exception.GetBaseException().GetType().Name}", cancellationToken);
            return false;
        }
    }

    private async Task KeepAsync(Project project, DateTime now, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, string reason, CancellationToken cancellationToken)
    {
        project.ArchivedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        log.ProjectArchived(project.Id, reason);
    }

    /// <summary>The first table (schema.table.column) holding a record of the project, or null when there is none.</summary>
    internal async Task<string?> FirstRecordAsync(int projectId, CancellationToken cancellationToken)
    {
        var columns = await db.Database.SqlQueryRaw<ProjectColumn>(
                """
                SELECT s.name AS [Schema], t.name AS [Table], c.name AS [Column]
                FROM sys.columns c
                JOIN sys.tables t ON t.object_id = c.object_id
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE c.name LIKE N'%ProjectId' AND TYPE_NAME(c.user_type_id) = N'int'
                ORDER BY s.name, t.name, c.name
                """)
            .ToListAsync(cancellationToken);

        foreach (var column in columns)
        {
            var name = $"{column.Schema}.{column.Table}.{column.Column}";
            if (Ignored.Contains(name))
            {
                continue;
            }

            // The names come from the database's own catalog, quoted; the project id is a parameter.
            var sql = $"SELECT TOP (1) 1 AS [Value] FROM {Quote(column.Schema)}.{Quote(column.Table)} WHERE {Quote(column.Column)} = {{0}}";
            if (await db.Database.SqlQueryRaw<int>(sql, projectId).AnyAsync(cancellationToken))
            {
                return name;
            }
        }

        return null;
    }

    private static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    internal sealed record ProjectColumn(string Schema, string Table, string Column);
}
