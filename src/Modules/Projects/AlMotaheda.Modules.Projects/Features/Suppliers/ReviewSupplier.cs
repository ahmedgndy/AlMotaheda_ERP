using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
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

namespace AlMotaheda.Modules.Projects.Features.Suppliers;

/// <summary>
/// <c>POST /api/suppliers/{supplierId}/review</c>: approve or reject a supplier registered for review. One decision by
/// one reviewer (projects Approve: the Executive and the Accountant by default, a Manager when allowed) settles it; the
/// person who registered it can't decide it. The first decision wins: a second one, or one on a supplier changed since
/// it was read, is refused (409), so two reviewers never decide the same supplier two ways.
/// </summary>
internal static class ReviewSupplier
{
    internal sealed record Request(string? Decision, string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/suppliers/{supplierId:int}/review", HandleAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.Approve)
            .WithName("ReviewSupplier")
            .WithSummary("Approve or reject a supplier waiting for review (a rejection needs a reason)");

    internal static async Task<Results<Ok<SupplierView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int supplierId,
        Request request,
        HttpContext httpContext,
        ProjectsDbContext db,
        CompanyClock clock,
        ProjectsLog log,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var approve = Input.Clean(request.Decision)?.ToLowerInvariant() switch
        {
            "approve" => true,
            "reject" => false,
            _ => (bool?)null,
        };
        if (approve is null)
        {
            errors.Add("decision", "decision must be approve or reject.");
        }

        var note = Input.OptionalText(request.Note, SupplierConfiguration.ReviewNoteMaxLength, errors, "note", "The note");
        if (approve == false && note is null)
        {
            errors.Add("note", "Say why the supplier is rejected.");
        }

        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var supplier = await db.Suppliers.SingleOrDefaultAsync(candidate => candidate.Id == supplierId, cancellationToken);
        if (supplier is null)
        {
            return CoreProblems.SupplierNotFound();
        }

        if (supplier.CreatedBy == caller.UserId)
        {
            return WorkspaceProblems.ReviewerIsRecorder();
        }

        if (supplier.Status != SupplierStatus.PendingReview)
        {
            return WorkspaceProblems.WrongStatus("This supplier is not waiting for review. It was decided already.");
        }

        var now = clock.UtcNow;
        supplier.Status = approve!.Value ? SupplierStatus.Active : SupplierStatus.Rejected;
        supplier.ReviewedBy = caller.UserId;
        supplier.ReviewedAt = now;
        supplier.ReviewNote = note;
        supplier.UpdatedAt = now;
        supplier.UpdatedBy = caller.UserId;
        db.Entry(supplier).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var engineer = (await users.FindAsync([supplier.CreatedBy], cancellationToken)).GetValueOrDefault(supplier.CreatedBy);
        var items = supplier.SuppliedItems is { } supplied ? $" (يورّد: {supplied})" : "";
        var itemsEn = supplier.SuppliedItems is { } suppliedEn ? $" (supplies: {suppliedEn})" : "";
        if (approve.Value)
        {
            db.Notify([supplier.CreatedBy], caller.UserId, NoticeTypes.SupplierApproved, supplier, supplier.ProjectId,
                $"اعتمد {{actor}} المورد «{supplier.NameAr}»{items} الذي سجّله المهندس {engineer?.NameAr} — أصبح متاحًا للاستخدام.",
                $"{{actor}} approved the supplier \"{supplier.NameEn}\"{itemsEn} registered by engineer {engineer?.NameEn} — it can now be used.");
        }
        else
        {
            db.Notify([supplier.CreatedBy], caller.UserId, NoticeTypes.SupplierRejected, supplier, supplier.ProjectId,
                $"رفض {{actor}} المورد «{supplier.NameAr}»{items} الذي سجّله المهندس {engineer?.NameAr} — السبب: {note}",
                $"{{actor}} rejected the supplier \"{supplier.NameEn}\"{itemsEn} registered by engineer {engineer?.NameEn} — reason: {note}");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another reviewer decided it (or someone edited it) since the caller read it.
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.SupplierReviewed(caller.UserId, supplier.Id, supplier.Status.ToString());
        return TypedResults.Ok((await SupplierView.ListAsync(db, users, [supplier], cancellationToken))[0]);
    }
}
