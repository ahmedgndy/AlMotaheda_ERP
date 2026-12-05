using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Projects.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Security;

/// <summary>
/// The one place that decides which projects a caller may see and what they may do on one. Every slice uses it,
/// so the rules can't drift apart. Other modules will reach it through a contract when they need it.
/// </summary>
internal sealed class ProjectAccess(ProjectsDbContext db, IHttpContextAccessor httpContextAccessor)
{
    /// <summary>
    /// The projects the caller may see, as a query, so the filter runs in SQL: every project for company-wide
    /// roles, otherwise projects with an active membership of the caller. A membership limited to some modules
    /// (<see cref="ProjectMember.ModulesLimited"/>) counts only when it allows what the endpoint being called asks for
    /// (its <c>RequirePermission</c> metadata), so every module's project check narrows the same way.
    /// </summary>
    public IQueryable<Project> VisibleProjects(ProjectCaller caller) =>
        VisibleProjects(caller, EndpointPermissions.Of(httpContextAccessor.HttpContext));

    /// <summary>
    /// <see cref="VisibleProjects(ProjectCaller)"/> together with the caller's projects in the Recycle Bin, for history
    /// that spans projects (the ledger, reports, a worker's or machine's records): deleting a project hides it from work,
    /// never from the history it already has.
    /// </summary>
    public IQueryable<Project> VisibleProjectsWithHistory(ProjectCaller caller) =>
        Scope(caller, EndpointPermissions.Of(httpContextAccessor.HttpContext));

    /// <summary>
    /// <see cref="VisibleProjects(ProjectCaller)"/> for the given endpoint permissions. Deny by default: with no
    /// permission to compare (a role-only endpoint, a report with its own check), a limited membership doesn't count.
    /// </summary>
    public IQueryable<Project> VisibleProjects(ProjectCaller caller, EndpointPermissions needs) =>
        Scope(caller, needs).Where(project => project.DeletedAt == null);

    private IQueryable<Project> Scope(ProjectCaller caller, EndpointPermissions needs)
    {
        if (caller.SeesAllProjects)
        {
            return db.Projects;
        }

        var memberships = db.ProjectMembers.Where(member => member.UserId == caller.UserId && member.EndDate == null);

        // The project list and header (ShowsProjectIdentity): a limited member still sees which projects they are on.
        if (needs.ShowsProjectIdentity)
        {
            return db.Projects.Where(project => memberships.Any(member => member.ProjectId == project.Id));
        }

        if (needs.IsEmpty)
        {
            memberships = memberships.Where(member => !member.ModulesLimited);
        }
        else
        {
            foreach (var requirement in needs.All)
            {
                var key = EndpointPermissions.Key(requirement.Module, requirement.Action);
                memberships = memberships.Where(member => !member.ModulesLimited || member.Scopes.Any(scope => scope.Permission == key));
            }

            foreach (var alternatives in needs.AnyOf)
            {
                var keys = alternatives.Select(requirement => EndpointPermissions.Key(requirement.Module, requirement.Action)).ToArray();
                memberships = memberships.Where(member => !member.ModulesLimited || member.Scopes.Any(scope => keys.Contains(scope.Permission)));
            }
        }

        return db.Projects.Where(project => memberships.Any(member => member.ProjectId == project.Id));
    }

    /// <summary>The caller's active responsibility on the project, or <c>null</c> when they aren't on it.</summary>
    public Task<MemberResponsibility?> ResponsibilityAsync(int userId, int projectId, CancellationToken cancellationToken) =>
        db.ProjectMembers
            .AsNoTracking()
            .Where(member => member.ProjectId == projectId && member.UserId == userId && member.EndDate == null)
            .Select(member => (MemberResponsibility?)member.Responsibility)
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>
/// The rules for changing a project. Decisions D3, D4, D8 and D14 of the Project Domain Analysis.
/// </summary>
internal static class ProjectRules
{
    /// <summary>
    /// Editing project information needs projects Edit, and, for anyone but an Executive, being this project's
    /// active manager. A completed project can only be changed by an Executive.
    /// </summary>
    public static EditDecision Edit(ProjectCaller caller, MemberResponsibility? responsibility, ProjectStatus status)
    {
        if (!caller.Can(PermissionAction.Edit))
        {
            return EditDecision.NotAllowed;
        }

        if (caller.IsExecutive)
        {
            return EditDecision.Allowed;
        }

        if (responsibility != MemberResponsibility.ProjectManager)
        {
            return EditDecision.NotAllowed;
        }

        return status == ProjectStatus.Completed ? EditDecision.ProjectCompleted : EditDecision.Allowed;
    }

    public static bool CanEdit(ProjectCaller caller, MemberResponsibility? responsibility, ProjectStatus status) =>
        Edit(caller, responsibility, status) == EditDecision.Allowed;

    /// <summary>The code appears on documents, so only an Executive changes it.</summary>
    public static bool CanChangeCode(ProjectCaller caller) => caller.IsExecutive;

    /// <summary>
    /// Membership decides who may open a project, so changing it is a change of access: Executive only, the same
    /// rule as for permissions. The token check is followed by a database check (<see cref="ExecutiveGate"/>).
    /// </summary>
    public static bool CanManageMembers(ProjectCaller caller) => caller.IsExecutive;
}

/// <summary>The answer to "may this caller edit this project?", with the reason when not.</summary>
internal enum EditDecision
{
    Allowed,

    /// <summary>No projects Edit permission, or not an Executive and not this project's active manager (403).</summary>
    NotAllowed,

    /// <summary>The project is completed and the caller isn't an Executive (409 <c>project_completed</c>).</summary>
    ProjectCompleted,
}
