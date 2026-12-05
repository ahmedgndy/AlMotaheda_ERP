using System.Security.Claims;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Integration;

/// <summary>The Projects module's answer to <see cref="IProjectAccess"/>, for the other modules.</summary>
internal sealed class ProjectAccessContract(WorkspaceAccess workspace, ProjectAccess access) : IProjectAccess
{
    public async Task<IReadOnlySet<int>> VisibleAmongAsync(ClaimsPrincipal caller, IReadOnlyCollection<int> projectIds, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(caller) is not { } projectCaller || projectIds.Count == 0)
        {
            return new HashSet<int>();
        }

        // History across projects (a worker's account, the ledger) keeps the projects in the Recycle Bin.
        var ids = projectIds.Distinct().ToArray();
        return (await access.VisibleProjectsWithHistory(projectCaller).Where(project => ids.Contains(project.Id)).Select(project => project.Id).ToListAsync(cancellationToken)).ToHashSet();
    }

    public async Task<ProjectAccessInfo?> FindVisibleAsync(ClaimsPrincipal caller, int projectId, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(caller) is not { } projectCaller)
        {
            return null;
        }

        var project = await workspace.FindAsync(projectCaller, projectId, cancellationToken);

        return project is null
            ? null
            : new ProjectAccessInfo(
                project.Id,
                project.Code,
                project.NameAr,
                project.NameEn,
                project.IsCompleted,
                project.Responsibility?.ToString(),
                projectCaller.IsExecutive);
    }
}

/// <summary>The Projects module's answer to <see cref="IVisibleProjects"/>, from the same scope rule as the project list.</summary>
internal sealed class VisibleProjectsContract(ProjectAccess access) : IVisibleProjects
{
    public async Task<IReadOnlySet<int>?> IdsAsync(ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(caller) is not { } projectCaller)
        {
            return new HashSet<int>();
        }

        if (projectCaller.SeesAllProjects)
        {
            return null;
        }

        return (await access.VisibleProjectsWithHistory(projectCaller).Select(project => project.Id).ToListAsync(cancellationToken)).ToHashSet();
    }
}

/// <summary>The Projects module's answer to <see cref="IProjectItems"/>.</summary>
internal sealed class ProjectItemsContract(ProjectsDbContext db) : IProjectItems
{
    public async Task<IReadOnlyDictionary<int, ProjectItemRef>> FindAsync(
        int projectId, IReadOnlyCollection<int> itemIds, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return new Dictionary<int, ProjectItemRef>();
        }

        var ids = itemIds.Distinct().ToArray();

        var items = await db.ProjectItems
            .AsNoTracking()
            .Where(item => item.ProjectId == projectId && ids.Contains(item.Id))
            .Select(item => new ProjectItemRef(item.Id, item.ProjectId, item.NameAr, item.NameEn, item.Status == ProjectItemStatus.Active, item.ParentItemId))
            .ToListAsync(cancellationToken);

        return items.ToDictionary(item => item.Id);
    }
}

/// <summary>The Projects module's answer to <see cref="ISupplierDirectory"/>.</summary>
internal sealed class SupplierDirectoryContract(ProjectsDbContext db) : ISupplierDirectory
{
    public async Task<IReadOnlyDictionary<int, SupplierRef>> FindAsync(
        IReadOnlyCollection<int> supplierIds, CancellationToken cancellationToken)
    {
        if (supplierIds.Count == 0)
        {
            return new Dictionary<int, SupplierRef>();
        }

        var ids = supplierIds.Distinct().ToArray();

        var suppliers = await db.Suppliers
            .AsNoTracking()
            .Where(supplier => ids.Contains(supplier.Id))
            .Select(supplier => new SupplierRef(
                supplier.Id,
                supplier.NameAr,
                supplier.NameEn,
                supplier.Status == SupplierStatus.Active,
                supplier.Kind == SupplierKind.Fuel || supplier.Kind == SupplierKind.Equipment))
            .ToListAsync(cancellationToken);

        return suppliers.ToDictionary(supplier => supplier.Id);
    }
}

/// <summary>The Projects module's answer to <see cref="IProjectDirectory"/>: names and managers, never a permission.</summary>
internal sealed class ProjectDirectoryContract(ProjectsDbContext db) : IProjectDirectory
{
    public async Task<IReadOnlyDictionary<int, ProjectName>> FindAsync(IReadOnlyCollection<int> projectIds, CancellationToken cancellationToken)
    {
        if (projectIds.Count == 0)
        {
            return new Dictionary<int, ProjectName>();
        }

        var ids = projectIds.Distinct().ToArray();
        return await db.Projects.AsNoTracking()
            .Where(project => ids.Contains(project.Id))
            .Select(project => new ProjectName(project.Id, project.Code, project.NameAr, project.NameEn))
            .ToDictionaryAsync(project => project.Id, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<int, ProjectItemRef>> ItemsAsync(IReadOnlyCollection<int> itemIds, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return new Dictionary<int, ProjectItemRef>();
        }

        var ids = itemIds.Distinct().ToArray();
        return await db.ProjectItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => new ProjectItemRef(item.Id, item.ProjectId, item.NameAr, item.NameEn, item.Status == ProjectItemStatus.Active, item.ParentItemId))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<int>> ManagerIdsAsync(int projectId, CancellationToken cancellationToken) =>
        await db.ProjectMembers.AsNoTracking()
            .Where(member => member.ProjectId == projectId && member.EndDate == null && member.Responsibility == MemberResponsibility.ProjectManager)
            .Select(member => member.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
}
