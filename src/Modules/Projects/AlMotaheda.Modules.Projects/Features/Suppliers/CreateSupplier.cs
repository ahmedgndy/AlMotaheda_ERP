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
/// <c>POST /api/suppliers</c>: add a supplier to the company list. The English name must be new. Whoever may review or
/// edit suppliers adds it active (<see cref="AddsDirectly"/>); a site engineer registers it for review: it waits in
/// PendingReview, visible to everyone who sees suppliers but usable nowhere, until one reviewer decides it
/// (<see cref="ReviewSupplier"/>).
/// </summary>
internal static class CreateSupplier
{
    internal sealed record Request(
        string? NameAr,
        string? NameEn,
        string? Kind,
        string? Phone,
        string? TaxNumber,
        string? Notes,
        string? Status,
        string? SuppliedItems = null,
        int? ProjectId = null) : ISupplierFieldsRequest;

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/suppliers", HandleAsync)
            // One supplier list for the project screens and for Purchasing (12-procurement-design.md §4).
            .RequireAnyPermission((ProjectPermissions.Module, PermissionAction.Create), (ProjectPermissions.ProcurementModule, PermissionAction.Edit))
            .WithName("CreateSupplier")
            .WithSummary("Add a supplier to the company list (registered for review unless the caller may add it directly)");

    /// <summary>
    /// Who adds a supplier straight to the list: whoever may review one (projects Approve), whoever may edit suppliers
    /// anyway (projects Edit, procurement Edit: a Manager, Purchasing). Everyone else, a site engineer with projects
    /// Create only, registers it for review.
    /// </summary>
    internal static bool AddsDirectly(ProjectCaller caller) =>
        caller.Can(PermissionAction.Approve) || caller.Can(PermissionAction.Edit)
        || caller.Principal.HasPermission(ProjectPermissions.ProcurementModule, PermissionAction.Edit);

    internal static async Task<Results<Created<SupplierView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        Request request,
        HttpContext httpContext,
        ProjectsDbContext db,
        ProjectAccess access,
        CompanyClock clock,
        ProjectsLog log,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var direct = AddsDirectly(caller);
        var errors = new ValidationErrors();
        var fields = SupplierFields.Validate(request, defaultStatus: SupplierStatus.Active, errors);
        if (!direct && fields is { SuppliedItems: null })
        {
            errors.Add("suppliedItems", "Say what this supplier provides.");
        }

        // A registration names only a project the caller works on.
        if (request.ProjectId is > 0 and var projectId
            && !await access.VisibleProjects(caller).AnyAsync(project => project.Id == projectId, cancellationToken))
        {
            errors.Add("projectId", "This project was not found.");
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await db.Suppliers.AnyAsync(other => other.NameEn == fields!.NameEn || other.NameAr == fields.NameAr, cancellationToken))
        {
            return CoreProblems.SupplierNameTaken();
        }

        if (fields!.TaxNumber is { } taxNumber && await db.Suppliers.AnyAsync(other => other.TaxNumber == taxNumber, cancellationToken))
        {
            return CoreProblems.SupplierTaxNumberTaken();
        }

        var supplier = new Supplier
        {
            NameAr = fields.NameAr,
            NameEn = fields.NameEn,
            CreatedAt = clock.UtcNow,
            CreatedBy = caller.UserId,
        };
        fields.ApplyTo(supplier);
        if (!direct)
        {
            // The form's status is not the engineer's to choose: the registration waits for its one review.
            supplier.Status = SupplierStatus.PendingReview;
        }

        db.Suppliers.Add(supplier);

        if (direct)
        {
            // A new supplier is reviewed by the Executives and the Accountants (prices, payments); told with this save only.
            var reviewers = await users.ListActiveAsync([AccessRoles.Executive, AccessRoles.Accountant], cancellationToken);
            db.Notify(reviewers.Select(user => user.Id), caller.UserId, NoticeTypes.SupplierRegistered, supplier, null,
                $"أضاف {{actor}} موردًا جديدًا: {supplier.NameAr} — برجاء المراجعة.", $"{{actor}} added a new supplier: {supplier.NameEn} — please review.");
        }
        else
        {
            await NotifyReviewersAsync(db, users, caller.UserId, supplier, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, SupplierConfiguration.NameIndex)
                                                   || SqlViolations.IsUnique(exception, SupplierConfiguration.NameArIndex))
        {
            return CoreProblems.SupplierNameTaken();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, SupplierConfiguration.TaxNumberIndex))
        {
            return CoreProblems.SupplierTaxNumberTaken();
        }

        log.SupplierCreated(caller.UserId, supplier.Id);

        // Suppliers are read through the list, so there is no single-supplier location.
        var view = (await SupplierView.ListAsync(db, users, [supplier], cancellationToken))[0];
        return TypedResults.Created((string?)null, view);
    }

    /// <summary>
    /// Tells the people who may decide a registration: every active Executive and Accountant, and the managers of the
    /// project it names (a manager decides only when allowed to approve; the server checks that on the review).
    /// </summary>
    private static async Task NotifyReviewersAsync(ProjectsDbContext db, IUserDirectory users, int actorUserId, Supplier supplier, CancellationToken cancellationToken)
    {
        var company = await users.ListActiveAsync([AccessRoles.Executive, AccessRoles.Accountant], cancellationToken);
        var recipients = company.Select(user => user.Id).ToList();
        string? projectAr = null, projectEn = null;
        if (supplier.ProjectId is { } projectId)
        {
            var project = await db.Projects.AsNoTracking().Where(candidate => candidate.Id == projectId)
                .Select(candidate => new { candidate.Code, candidate.NameAr, candidate.NameEn })
                .SingleAsync(cancellationToken);
            projectAr = $" لمشروع {project.Code} {project.NameAr}";
            projectEn = $" for project {project.Code} {project.NameEn}";
            recipients.AddRange(await db.ProjectMembers.AsNoTracking()
                .Where(member => member.ProjectId == projectId && member.EndDate == null && member.Responsibility == MemberResponsibility.ProjectManager)
                .Select(member => member.UserId)
                .ToListAsync(cancellationToken));
        }

        db.Notify(recipients, actorUserId, NoticeTypes.SupplierSubmitted, supplier, supplier.ProjectId,
            $"سجّل المهندس {{actor}} المورد «{supplier.NameAr}» (يورّد: {supplier.SuppliedItems}){projectAr} — بانتظار المراجعة.",
            $"Engineer {{actor}} registered the supplier \"{supplier.NameEn}\" (supplies: {supplier.SuppliedItems}){projectEn} — waiting for review.");
    }
}
