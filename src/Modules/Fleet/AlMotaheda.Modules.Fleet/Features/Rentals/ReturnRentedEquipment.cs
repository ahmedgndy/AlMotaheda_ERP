using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>
/// <c>POST /api/projects/{pid}/equipment-rentals/{id}/return</c>: the machine actually went back to the lessor. Records
/// the actual return date (and time), the condition and notes; ends the machine's stay on that date if it is still
/// open; keeps the terms, changes, invoices and payments as they are. Charges (damage) may still be requested after.
/// </summary>
/// <remarks>409 <c>extension_pending</c> while an extension waits: decide it first. The expected end passing never returns a machine.</remarks>
internal static class ReturnRentedEquipment
{
    internal sealed record Request(string? ActualReturnDate, string? ActualReturnTime, string? Condition, string? Notes, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals/{agreementId:int}/return", HandleAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Edit)
            .WithName("ReturnRentedEquipment")
            .WithSummary("Record the actual return of a rented machine (date, optional time, condition, notes); ends its stay. 409 extension_pending");

    internal static async Task<Results<Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        int agreementId,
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
        var date = Input.RequiredDate(request.ActualReturnDate, errors, "actualReturnDate", "The return date");
        if (date > clock.Today)
        {
            errors.Add("actualReturnDate", "The return date can't be in the future: record the return when it happens.");
        }

        TimeOnly? time = null;
        if (Input.Clean(request.ActualReturnTime) is { } timeText)
        {
            if (TimeOnly.TryParseExact(timeText, ["HH:mm", "HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            {
                time = parsed;
            }
            else
            {
                errors.Add("actualReturnTime", "The return time must be HH:mm.");
            }
        }

        var condition = Input.RequiredName<ReturnCondition>(request.Condition, errors, "condition");
        var notes = Input.OptionalText(request.Notes, EquipmentRentalAgreementConfiguration.NotesMaxLength, errors, "notes", "Notes");
        if (condition == ReturnCondition.Damaged && notes is null && !errors.Has("notes"))
        {
            errors.Add("notes", "Describe the damage.");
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

        var agreement = await db.EquipmentRentalAgreements
            .Include(candidate => candidate.Changes)
            .SingleOrDefaultAsync(candidate => candidate.Id == agreementId && candidate.ProjectId == projectId, cancellationToken);
        if (agreement is null)
        {
            return FleetProblems.RentalNotFound();
        }

        if (agreement.Status != RentalAgreementStatus.Active)
        {
            return FleetProblems.WrongStatus("The return of this machine is already recorded.");
        }

        if (agreement.Changes.Any(change => change.Kind == RentalChangeKind.Extension && change.Status == RentalChangeStatus.Requested))
        {
            return FleetProblems.ExtensionWaiting();
        }

        if (date < agreement.StartDate)
        {
            errors.Add("actualReturnDate", $"The rental started on {agreement.StartDate:yyyy-MM-dd}; it can't be returned before that.");
            return FleetProblems.Validation(errors);
        }

        var stay = await db.EquipmentAssignments.SingleAsync(assignment => assignment.Id == agreement.AssignmentId, cancellationToken);
        if (stay.EndDate is null && date < stay.StartDate)
        {
            errors.Add("actualReturnDate", $"The machine has been on the project since {stay.StartDate:yyyy-MM-dd}; it can't leave before that.");
            return FleetProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        agreement.Return(date!.Value, time, condition!.Value, notes, caller.UserId, now);
        db.Entry(agreement).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        // The stay ends with the return; a stay already ended (by hand) keeps its own end.
        int? ended = null;
        if (stay.EndDate is null)
        {
            stay.EndDate = date;
            stay.EndedAt = now;
            stay.EndedBy = caller.UserId;
            ended = stay.Id;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        // A rental an equipment request paid from custody: returned, its held total is final.
        var fromCustody = await db.EquipmentRequests.SingleOrDefaultAsync(request => request.ResultAgreementId == agreementId, cancellationToken);
        if (fromCustody is not null && Requests.RentalCustodyHold.Applies(fromCustody))
        {
            await Requests.RentalCustodyHold.PostAsync(httpContext, db, fromCustody, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        log.RentalReturned(caller.UserId, projectId, agreementId, condition.Value.ToString(), ended);
        if (ended is { } endedId)
        {
            log.AssignmentEnded(caller.UserId, projectId, agreement.EquipmentId, endedId);
        }

        var details = await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreementId, caller.SeesMoney, clock, cancellationToken);
        return TypedResults.Ok(details!);
    }
}
