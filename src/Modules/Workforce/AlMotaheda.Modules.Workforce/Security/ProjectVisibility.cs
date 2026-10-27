using System.Security.Claims;
using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Workforce.Security;

/// <summary>
/// Which of a worker's projects the caller may see. Workers are company-wide, but their assignments, rates, pay
/// and payments belong to projects, and a project the caller can't see must not leak through the worker screens.
/// </summary>
internal static class ProjectVisibility
{
    /// <summary>The ids among <paramref name="projectIds"/> that the caller may see: one query for all of them.</summary>
    public static Task<IReadOnlySet<int>> AmongAsync(
        IProjectAccess access, ClaimsPrincipal caller, IEnumerable<int> projectIds, CancellationToken cancellationToken) =>
        access.VisibleAmongAsync(caller, projectIds.Distinct().ToList(), cancellationToken);
}
