using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Data.Configurations;
using AlMotaheda.Modules.Projects.Features.Prices;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.PriceControl;

/// <summary>
/// The app-wide managed lists: units (Price Control's units) and kinds of work, the item category (التصنيف) that is
/// also the work type of daily reports, attendance, trades and subcontract items. Every signed-in user reads them
/// (<c>/api/code-lists</c>) to fill pickers; Price Control editors (catalog Create) add, rename, reorder, deactivate
/// and remove entries. Removing an entry that a record uses, or a built-in one code refers to, only deactivates it,
/// so history keeps its label.
/// </summary>
internal static class CodeListEndpoints
{
    internal sealed record CodeListsResponse(IReadOnlyList<PriceUnitView> Units, IReadOnlyList<WorkCategoryView> WorkCategories);

    /// <param name="Deleted">The entry is gone.</param>
    /// <param name="Deactivated">The entry is in use or built in: it was kept and deactivated instead.</param>
    internal sealed record RemoveResponse(bool Deleted, bool Deactivated);

    /// <param name="Name">What the user typed in a category picker: one name, or "Arabic name / English name".</param>
    internal sealed record FindOrCreateRequest(string? Name);

    /// <param name="Category">The category to select in the form.</param>
    /// <param name="Created">This call added it; false when a category with the same name already existed.</param>
    internal sealed record FindOrCreateResponse(WorkCategoryView Category, bool Created);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/code-lists", ListAsync)
            .WithName("ListCodeLists")
            .WithSummary("The units and categories (kinds of work) every form picks from (includeInactive)");

        api.MapPost("/work-categories", CreateCategoryAsync)
            .RequirePermission(PricePermissions.Module, PermissionAction.Create)
            .WithName("CreateWorkCategory")
            .WithSummary("Add a category (kind of work); the code is made from the English name when left out");

        api.MapPost("/work-categories/find-or-create", FindOrCreateCategoryAsync)
            .RequirePermission(PricePermissions.Module, PermissionAction.Create)
            .WithName("FindOrCreateWorkCategory")
            .WithSummary("Pick a category by name from a form: the existing one with the same name (case and spaces ignored), or a new one");

        api.MapPut("/work-categories/{categoryId:int}", UpdateCategoryAsync)
            .RequirePermission(PricePermissions.Module, PermissionAction.Create)
            .WithName("UpdateWorkCategory")
            .WithSummary("Rename, reorder, deactivate or reactivate a category (its code is fixed)");

        api.MapDelete("/work-categories/{categoryId:int}", RemoveCategoryAsync)
            .RequirePermission(PricePermissions.Module, PermissionAction.Create)
            .WithName("RemoveWorkCategory")
            .WithSummary("Delete an unused category; one in use or built in is deactivated instead");

        api.MapDelete("/price-units/{unitId:int}", RemoveUnitAsync)
            .RequirePermission(PricePermissions.Module, PermissionAction.Create)
            .WithName("RemovePriceUnit")
            .WithSummary("Delete an unused unit; one in use or built in is deactivated instead");
    }

    internal static async Task<Ok<CodeListsResponse>> ListAsync(ProjectsDbContext db, CancellationToken cancellationToken, bool includeInactive = false)
    {
        var units = await db.PriceUnits.AsNoTracking()
            .Where(unit => includeInactive || unit.IsActive)
            .OrderBy(unit => unit.SortOrder).ThenBy(unit => unit.Id)
            .ToListAsync(cancellationToken);
        var categories = await db.WorkCategories.AsNoTracking()
            .Where(category => includeInactive || category.IsActive)
            .OrderBy(category => category.SortOrder).ThenBy(category => category.Id)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new CodeListsResponse(
            units.Select(PriceUnitView.From).ToList(), categories.Select(WorkCategoryView.From).ToList()));
    }

    internal static async Task<Results<Created<WorkCategoryView>, ValidationProblem, ProblemHttpResult>> CreateCategoryAsync(
        PriceCatalogEndpoints.Request request, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (httpContext.User.GetUserId() is not { } userId)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var code = PriceCatalogEndpoints.Code(request.Code, request.NameEn, WorkCategoryConfiguration.CodeMaxLength, errors);
        var (nameAr, nameEn) = PriceCatalogEndpoints.Names(request, WorkCategoryConfiguration.NameMaxLength, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (await db.WorkCategories.AnyAsync(category => category.Code == code, cancellationToken)
            || await FindByNameAsync(db, [nameAr!, nameEn!], null, cancellationToken) is not null)
        {
            return PriceControlProblems.WorkCategoryCodeTaken();
        }

        var category = new WorkCategory
        {
            Code = code!, NameAr = nameAr!, NameEn = nameEn!, IsActive = request.IsActive ?? true,
            SortOrder = request.SortOrder ?? (await db.WorkCategories.MaxAsync(other => (int?)other.SortOrder, cancellationToken) ?? 0) + 1,
            UpdatedAt = clock.UtcNow, UpdatedBy = userId,
        };
        db.WorkCategories.Add(category);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, WorkCategoryConfiguration.CodeIndex))
        {
            return PriceControlProblems.WorkCategoryCodeTaken();
        }

        log.WorkCategorySaved(userId, category.Id, category.Code);
        return TypedResults.Created($"/api/work-categories/{category.Id}", WorkCategoryView.From(category));
    }

    /// <summary>
    /// The category picker's "add" step: a name that matches an existing category (trimmed, repeated spaces collapsed,
    /// case ignored, against either name) selects that one, reactivating it if it was deactivated; otherwise the category
    /// is added with a code made from the English name (or <c>Category{n}</c> for an Arabic-only name). Two people adding
    /// the same name at once both get the one row: the loser of the unique code index re-reads it.
    /// </summary>
    internal static async Task<Results<Ok<FindOrCreateResponse>, Created<FindOrCreateResponse>, ValidationProblem, ProblemHttpResult>> FindOrCreateCategoryAsync(
        FindOrCreateRequest request, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, ProjectsLog log, CancellationToken cancellationToken)
    {
        if (httpContext.User.GetUserId() is not { } userId)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var (nameAr, nameEn) = CategoryNames.FromTyped(request.Name, WorkCategoryConfiguration.NameMaxLength, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        for (var attempt = 0; ; attempt++)
        {
            if (await FindByNameAsync(db, [nameAr!, nameEn!], null, cancellationToken) is { } existing)
            {
                if (!existing.IsActive)
                {
                    existing.IsActive = true;
                    existing.UpdatedAt = clock.UtcNow;
                    existing.UpdatedBy = userId;
                    await db.SaveChangesAsync(cancellationToken);
                    log.WorkCategorySaved(userId, existing.Id, existing.Code);
                }

                return TypedResults.Ok(new FindOrCreateResponse(WorkCategoryView.From(existing), false));
            }

            var fromName = PriceCatalogEndpoints.CodeFromName(nameEn, WorkCategoryConfiguration.CodeMaxLength);
            var code = fromName is not null && attempt == 0 && !await db.WorkCategories.AnyAsync(category => category.Code == fromName, cancellationToken)
                ? fromName
                : $"Category{(await db.WorkCategories.MaxAsync(category => (int?)category.Id, cancellationToken) ?? 0) + 1 + attempt}";
            var category = new WorkCategory
            {
                Code = code, NameAr = nameAr!, NameEn = nameEn!, IsActive = true,
                SortOrder = (await db.WorkCategories.MaxAsync(other => (int?)other.SortOrder, cancellationToken) ?? 0) + 1,
                UpdatedAt = clock.UtcNow, UpdatedBy = userId,
            };
            db.WorkCategories.Add(category);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (attempt < 3 && SqlViolations.IsUnique(exception, WorkCategoryConfiguration.CodeIndex))
            {
                db.ChangeTracker.Clear();
                continue;
            }

            log.WorkCategoryAddedFromForm(userId, category.Id, category.Code);
            return TypedResults.Created($"/api/work-categories/{category.Id}", new FindOrCreateResponse(WorkCategoryView.From(category), true));
        }
    }

    /// <summary>The category, other than <paramref name="exceptId"/>, either of whose names matches one of <paramref name="names"/>.</summary>
    private static async Task<WorkCategory?> FindByNameAsync(ProjectsDbContext db, string[] names, int? exceptId, CancellationToken cancellationToken)
    {
        var keys = names.Select(CategoryNames.Key).ToHashSet();
        var categories = await db.WorkCategories.Where(category => category.Id != exceptId).ToListAsync(cancellationToken);
        return categories
            .OrderByDescending(category => category.IsActive).ThenBy(category => category.Id)
            .FirstOrDefault(category => keys.Contains(CategoryNames.Key(category.NameAr)) || keys.Contains(CategoryNames.Key(category.NameEn)));
    }

    internal static async Task<Results<Ok<WorkCategoryView>, ValidationProblem, ProblemHttpResult>> UpdateCategoryAsync(
        int categoryId, PriceCatalogEndpoints.Request request, HttpContext httpContext, ProjectsDbContext db, CompanyClock clock, ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (httpContext.User.GetUserId() is not { } userId)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var (nameAr, nameEn) = PriceCatalogEndpoints.Names(request, WorkCategoryConfiguration.NameMaxLength, errors);
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var category = await db.WorkCategories.SingleOrDefaultAsync(candidate => candidate.Id == categoryId, cancellationToken);
        if (category is null)
        {
            return PriceControlProblems.WorkCategoryNotFound();
        }

        if (await FindByNameAsync(db, [nameAr!, nameEn!], categoryId, cancellationToken) is not null)
        {
            return PriceControlProblems.WorkCategoryCodeTaken();
        }

        category.NameAr = nameAr!;
        category.NameEn = nameEn!;
        category.IsActive = request.IsActive ?? category.IsActive;
        category.SortOrder = request.SortOrder ?? category.SortOrder;
        category.UpdatedAt = clock.UtcNow;
        category.UpdatedBy = userId;
        db.Entry(category).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        log.WorkCategorySaved(userId, category.Id, category.Code);
        return TypedResults.Ok(WorkCategoryView.From(category));
    }

    internal static async Task<Results<Ok<RemoveResponse>, ProblemHttpResult>> RemoveCategoryAsync(
        int categoryId, HttpContext httpContext, ProjectsDbContext db, IEnumerable<ICodeListUsage> usages, CompanyClock clock, ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (httpContext.User.GetUserId() is not { } userId)
        {
            return ApiProblem.ForbiddenResult();
        }

        var category = await db.WorkCategories.SingleOrDefaultAsync(candidate => candidate.Id == categoryId, cancellationToken);
        if (category is null)
        {
            return PriceControlProblems.WorkCategoryNotFound();
        }

        var keep = WorkTypes.All.Contains(category.Code)
            || await AnyAsync(usages, usage => usage.UsesWorkTypeAsync(category.Code, cancellationToken));
        if (keep)
        {
            category.IsActive = false;
            category.UpdatedAt = clock.UtcNow;
            category.UpdatedBy = userId;
        }
        else
        {
            db.WorkCategories.Remove(category);
        }

        await db.SaveChangesAsync(cancellationToken);
        log.CodeListEntryRemoved(userId, "category", category.Code, !keep, keep);
        return TypedResults.Ok(new RemoveResponse(!keep, keep));
    }

    internal static async Task<Results<Ok<RemoveResponse>, ProblemHttpResult>> RemoveUnitAsync(
        int unitId, HttpContext httpContext, ProjectsDbContext db, IEnumerable<ICodeListUsage> usages, CompanyClock clock, ProjectsLog log,
        CancellationToken cancellationToken)
    {
        if (httpContext.User.GetUserId() is not { } userId)
        {
            return ApiProblem.ForbiddenResult();
        }

        var unit = await db.PriceUnits.SingleOrDefaultAsync(candidate => candidate.Id == unitId, cancellationToken);
        if (unit is null)
        {
            return PriceControlProblems.UnitNotFound();
        }

        var keep = MeasurementUnits.All.Contains(unit.Code)
            || await AnyAsync(usages, usage => usage.UsesUnitAsync(unit.Code, cancellationToken));
        if (keep)
        {
            unit.IsActive = false;
            unit.UpdatedAt = clock.UtcNow;
            unit.UpdatedBy = userId;
        }
        else
        {
            db.PriceUnits.Remove(unit);
        }

        await db.SaveChangesAsync(cancellationToken);
        log.CodeListEntryRemoved(userId, "unit", unit.Code, !keep, keep);
        return TypedResults.Ok(new RemoveResponse(!keep, keep));
    }

    private static async Task<bool> AnyAsync(IEnumerable<ICodeListUsage> usages, Func<ICodeListUsage, Task<bool>> uses)
    {
        foreach (var usage in usages)
        {
            if (await uses(usage))
            {
                return true;
            }
        }

        return false;
    }
}
