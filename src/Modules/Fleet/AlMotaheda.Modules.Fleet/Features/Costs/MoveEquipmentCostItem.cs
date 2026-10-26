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

namespace AlMotaheda.Modules.Fleet.Features.Costs;

/// <summary>
/// <c>PUT /api/projects/{pid}/equipment-costs/{id}/item</c>: move an approved cost to another work item of the project, or
/// to none (the whole site). Only the reference changes: the amount, approval, payment and corrections stay as they are,
/// so the project total is the same and the cost is still counted once (decision F1). Needs equipment Approve; the
/// audit trail keeps the old and new item. A recorded or returned cost is fixed by its recorder instead.
/// </summary>
internal static class MoveEquipmentCostItem
{
    internal sealed record Request(int? ProjectItemId, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPut("/projects/{projectId:int}/equipment-costs/{costId:int}/item", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("MoveEquipmentCostItem")
            .WithSummary("Move an approved equipment cost to another work item (or none); the money is untouched (equipment Approve). 409 invalid_status, item_inactive");

    internal static async Task<Results<Ok<EquipmentCostView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        int costId,
        Request request,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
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

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var cost = await db.EquipmentCosts.SingleOrDefaultAsync(candidate => candidate.Id == costId && candidate.ProjectId == projectId, cancellationToken);
        if (cost is null)
        {
            return FleetProblems.CostNotFound();
        }

        if (cost.Status != EquipmentCostStatus.Approved)
        {
            return FleetProblems.WrongStatus("Only an approved cost is moved here. A recorded or returned cost is fixed by its recorder.");
        }

        if (request.ProjectItemId is { } itemId
            && await WorkItemChoice.CheckAsync(projectItems, projectId, itemId, cost.ProjectItemId, errors, cancellationToken) is { } itemProblem)
        {
            return itemProblem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var oldItemId = cost.ProjectItemId;
        cost.ProjectItemId = request.ProjectItemId;
        db.Entry(cost).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (cost.ProjectItemId is not null && SqlViolations.IsReferenceOrCheck(exception))
        {
            return FleetProblems.ItemRemoved();
        }

        await transaction.CommitAsync(cancellationToken);
        log.CostItemMoved(caller.UserId, projectId, cost.Id, oldItemId, cost.ProjectItemId);

        var view = await EquipmentCostView.LoadAsync(db, users, suppliers, projectId, cost.Id, cancellationToken);
        return view is null ? FleetProblems.CostNotFound() : TypedResults.Ok(view);
    }
}
