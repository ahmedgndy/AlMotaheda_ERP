using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Assignments;

/// <summary>
/// <c>PUT /api/projects/{pid}/equipment/{assignmentId}/item</c>: set or clear the work item a machine works for on this
/// stay. It is the default item of the stay's new costs; costs already recorded keep their own item, so the change
/// never moves or copies money. The change is in the audit trail.
/// </summary>
internal static class SetAssignmentItem
{
    internal sealed record Request(int? ProjectItemId, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPut("/projects/{projectId:int}/equipment/{assignmentId:int}/item", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Edit)
            .WithName("SetEquipmentAssignmentItem")
            .WithSummary("Set or clear the work item of a machine's stay (the default item of its new costs; recorded costs keep theirs). 409 item_inactive");

    internal static async Task<Results<Ok<EquipmentAssignmentView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        int assignmentId,
        Request request,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.ProjectItemId is < 1)
        {
            errors.Add("projectItemId", "projectItemId is not valid.");
        }

        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return FleetProblems.CompletedProject();
        }

        var assignment = await db.EquipmentAssignments
            .SingleOrDefaultAsync(candidate => candidate.Id == assignmentId && candidate.ProjectId == projectId, cancellationToken);
        if (assignment is null)
        {
            return FleetProblems.AssignmentNotFound();
        }

        if (request.ProjectItemId is { } itemId
            && await WorkItemChoice.CheckAsync(projectItems, projectId, itemId, assignment.ProjectItemId, errors, cancellationToken) is { } itemProblem)
        {
            return itemProblem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var oldItemId = assignment.ProjectItemId;
        assignment.ProjectItemId = request.ProjectItemId;
        db.Entry(assignment).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (assignment.ProjectItemId is not null && SqlViolations.IsReferenceOrCheck(exception))
        {
            return FleetProblems.ItemRemoved();
        }

        log.AssignmentItemSet(caller.UserId, projectId, assignment.Id, assignment.ProjectItemId, oldItemId);

        var row = await AssignmentQueries.One(db, projectId, assignment.Id).SingleAsync(cancellationToken);
        var views = await EquipmentAssignmentView.FromAsync([row], project, users, cancellationToken);
        return TypedResults.Ok((await ProjectEquipmentDetails.FillAsync(db, suppliers, projectItems, projectId, views, caller.SeesMoney, clock.Today, cancellationToken))[0]);
    }
}
