using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Members;

/// <summary>
/// <c>PUT /api/projects/{id}/members/{memberId}/scope</c>: an Executive limits what one membership opens on its project
/// to some module actions (for example subcontractors View only), or lifts the limit. Access changes at once, on every
/// endpoint whose project check goes through <see cref="ProjectAccess"/>.
/// </summary>
/// <remarks>
/// The scope only narrows (19-permissions.md, precedence): the member still needs their own permission for each
/// action, so a scope can never give more than the person's role and overrides. The project manager can't be limited
/// (the manager's rules assume the whole project). The old rows are removed through the change tracker, so the
/// audit trail keeps what was allowed before, by whom and when.
/// </remarks>
internal static class SetMemberScope
{
    internal sealed record Request(bool? Limited, Dictionary<string, string[]?>? Permissions, string? RowVersion);

    public static void Map(IEndpointRouteBuilder projects) =>
        projects.MapPut("/{projectId:int}/members/{memberId:int}/scope", HandleAsync)
            .RequireExecutive()
            .WithName("SetProjectMemberScope")
            .WithSummary("Limit a membership to some module actions on its project, or lift the limit (Executive only)");

    internal static async Task<Results<Ok<MemberScopeView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        int memberId,
        Request request,
        HttpContext httpContext,
        ProjectsDbContext db,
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
        if (request.Limited is null)
        {
            errors.Add("limited", "limited is required: true to allow only the listed module actions, false for the member's own permissions.");
        }

        var keys = MemberScopes.Parse(request.Permissions, errors);
        if (request.Limited == false && keys.Count > 0)
        {
            errors.Add("permissions", "Send no permissions when limited is false.");
        }

        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await gate.CheckAsync(httpContext.User, nameof(SetMemberScope), cancellationToken) is { } refusal)
        {
            return refusal;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (!await ProjectLock.TryAcquireAsync(db, projectId, cancellationToken))
        {
            return ProjectProblems.TryAgainLater();
        }

        var member = await db.ProjectMembers
            .Include(candidate => candidate.Scopes)
            .SingleOrDefaultAsync(candidate => candidate.Id == memberId && candidate.ProjectId == projectId, cancellationToken);

        if (member is null)
        {
            return ProjectProblems.MembershipNotFound();
        }

        if (member.EndDate is not null)
        {
            return ProjectProblems.AlreadyEnded();
        }

        if (member.Responsibility == MemberResponsibility.ProjectManager)
        {
            return ProjectProblems.ManagerScopeFixed();
        }

        var before = MemberScopes.Describe(member.ModulesLimited, member.Scopes.Select(scope => scope.Permission));
        var now = calendar.UtcNow;

        db.ProjectMemberScopes.RemoveRange(member.Scopes);
        member.Scopes = keys.Select(key => new ProjectMemberScope { MemberId = member.Id, Permission = key, CreatedAt = now, CreatedBy = caller.UserId }).ToList();
        member.ModulesLimited = request.Limited!.Value;
        member.ScopeChangedAt = now;
        member.ScopeChangedBy = caller.UserId;
        db.Entry(member).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.MemberScopeChanged(caller.UserId, projectId, member.Id, member.UserId, member.ModulesLimited, before, MemberScopes.Describe(member.ModulesLimited, keys));

        return TypedResults.Ok(MemberScopeView.From(member));
    }
}

/// <summary>A membership's module scope as the API returns it.</summary>
/// <param name="Permissions">Module code to action names. Null when <paramref name="Limited"/> is false.</param>
internal sealed record MemberScopeView(
    int MemberId,
    int ProjectId,
    int UserId,
    bool Limited,
    IReadOnlyDictionary<string, string[]>? Permissions,
    DateTime? ChangedAt,
    int? ChangedBy,
    string RowVersion)
{
    public static MemberScopeView From(ProjectMember member) => new(
        member.Id,
        member.ProjectId,
        member.UserId,
        member.ModulesLimited,
        MemberScopes.ToResponse(member.ModulesLimited, member.Scopes.Select(scope => scope.Permission)),
        member.ScopeChangedAt,
        member.ScopeChangedBy,
        RowVersions.Format(member.RowVersion));
}

/// <summary>Converts a membership's stored scope keys (<c>module:letter</c>) to and from the API shape.</summary>
internal static class MemberScopes
{
    public static List<string> Parse(Dictionary<string, string[]?>? permissions, ValidationErrors errors)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (module, actions) in permissions ?? [])
        {
            if (!PermissionModules.IsKnown(module))
            {
                errors.Add($"permissions.{module}", "Unknown module.");
                continue;
            }

            foreach (var name in actions ?? [])
            {
                if (PermissionActions.TryParse(name, out var action))
                {
                    keys.Add(EndpointPermissions.Key(module, action));
                }
                else
                {
                    errors.Add($"permissions.{module}", $"Unknown action '{name}'. Use View, Create, Edit, Approve or SeeMoney.");
                }
            }
        }

        return keys.ToList();
    }

    /// <summary>Module code to action names, in catalog order; null for an unlimited membership.</summary>
    public static IReadOnlyDictionary<string, string[]>? ToResponse(bool limited, IEnumerable<string> keys)
    {
        if (!limited)
        {
            return null;
        }

        var byModule = keys
            .Select(key => key.Split(':'))
            .Where(parts => parts.Length == 2 && parts[1].Length == 1 && PermissionActions.TryFromLetter(parts[1][0], out _))
            .GroupBy(parts => parts[0])
            .ToDictionary(
                group => group.Key,
                group => group.Select(parts => { PermissionActions.TryFromLetter(parts[1][0], out var action); return action; }).Distinct().Order().Select(action => action.ToString()).ToArray());

        return PermissionModules.All.Where(byModule.ContainsKey).ToDictionary(module => module, module => byModule[module]);
    }

    /// <summary>For logs: "all" or the keys, for example "subcontractors:V,workers:VC".</summary>
    public static string Describe(bool limited, IEnumerable<string> keys) =>
        !limited ? "all" : string.Join(',', keys.Order(StringComparer.Ordinal)) is { Length: > 0 } text ? text : "none";
}
