using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Features.Accounts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Companies;

/// <summary>A project a company works on, among the projects the caller may see.</summary>
/// <param name="Active">It has a contract there that isn't completed.</param>
internal sealed record DirectoryProject(int ProjectId, string? Code, string? NameAr, string? NameEn, bool Active);

/// <summary>The company's account over the caller's visible projects: the same <see cref="ContractAccount"/> figures as its account page.</summary>
internal sealed record DirectoryMoney(decimal Executed, decimal PaidTotal, decimal OutstandingWork, decimal DueNow);

/// <param name="Money"><c>null</c> without subcontractors See money.</param>
internal sealed record DirectoryEntry(SubcontractorView Company, IReadOnlyList<DirectoryProject> Projects, int ActiveProjectCount, DirectoryMoney? Money);

/// <summary>
/// <c>GET /api/subcontractors/directory</c>: the quick-access directory of subcontractors. The same company rows as the
/// company list (one row per company, whatever the projects), with the projects each works on among the caller's own
/// and, for whoever sees money, its account summary over those projects. Filter by a project the caller sees.
/// </summary>
internal static class SubcontractorDirectory
{
    internal sealed record Response(IReadOnlyList<DirectoryEntry> Items, int Page, int PageSize, int TotalCount, bool SeesMoney);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/subcontractors/directory", HandleAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.View)
            .WithName("SubcontractorDirectory")
            .WithSummary("Find a subcontractor fast (search: names, contact, phone, email or number; projectId; status): each with its projects among yours and, with See money, its account summary");

    internal static async Task<Results<Ok<Response>, ValidationProblem>> HandleAsync(
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IVisibleProjects visibleProjects,
        IProjectDirectory directory,
        CancellationToken cancellationToken,
        string? search = null,
        int? projectId = null,
        string? status = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        SubcontractorStatus? statusFilter = null;
        if (Input.Clean(status) is { } statusText)
        {
            if (Input.TryParseName<SubcontractorStatus>(statusText, out var parsed))
            {
                statusFilter = parsed;
            }
            else
            {
                errors.Add("status", "status must be Active or Inactive.");
            }
        }

        if (projectId is < 1)
        {
            errors.Add("projectId", "projectId must be a project id.");
        }

        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var query = SubcontractorQueries.Search(db, Input.Clean(search), null, statusFilter);
        if (projectId is { } wanted)
        {
            // A project the caller doesn't see filters to nothing: it never says who works there.
            query = visible is not null && !visible.Contains(wanted)
                ? query.Where(_ => false)
                : query.Where(company => db.SubContracts.Any(contract => contract.SubcontractorId == company.Id && contract.ProjectId == wanted));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var companies = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var companyIds = companies.Select(company => company.Id).ToList();

        var contracts = (await db.SubContracts.AsNoTracking()
                .Where(contract => companyIds.Contains(contract.SubcontractorId))
                .Select(contract => new
                {
                    contract.Id,
                    contract.SubcontractorId,
                    contract.ProjectId,
                    contract.Value,
                    contract.RetentionPercent,
                    contract.Status,
                    ApprovedVariations = contract.Variations.Where(variation => variation.Status == VariationStatus.Approved).Sum(variation => (decimal?)variation.Amount) ?? 0,
                })
                .ToListAsync(cancellationToken))
            .Where(contract => visible is null || visible.Contains(contract.ProjectId))
            .ToList();
        var projects = await directory.FindAsync(contracts.Select(contract => contract.ProjectId).Distinct().ToList(), cancellationToken);

        var seesMoney = httpContext.User.HasPermission(SubPermissions.Module, PermissionAction.SeeMoney);
        var accounts = new Dictionary<int, ContractAccount>();
        if (seesMoney && contracts.Count > 0)
        {
            var ids = contracts.Select(contract => contract.Id).ToArray();
            var work = (await CompanyQueries.Measurements(db, ids).ToListAsync(cancellationToken))
                .Concat(await CompanyQueries.Manpower(db, ids).ToListAsync(cancellationToken))
                .ToLookup(row => row.ContractId);
            var payments = (await CompanyQueries.Payments(db, ids).ToListAsync(cancellationToken)).ToLookup(row => row.ContractId);
            foreach (var contract in contracts)
            {
                accounts[contract.Id] = ContractAccount.Compute(
                    new ContractRow(contract.Id, contract.SubcontractorId, contract.Value + contract.ApprovedVariations, contract.RetentionPercent, contract.Status),
                    work[contract.Id].Select(row => row.Row),
                    payments[contract.Id].Select(row => new PaymentRow(row.Id, row.ContractId, row.PaymentDate, row.Amount, row.VoidedAt != null, row.Applied)));
            }
        }

        var byCompany = contracts.ToLookup(contract => contract.SubcontractorId);
        var items = companies.Select(company =>
        {
            var own = byCompany[company.Id].ToList();
            var onProjects = own
                .GroupBy(contract => contract.ProjectId)
                .Select(group =>
                {
                    var project = projects.GetValueOrDefault(group.Key);
                    return new DirectoryProject(group.Key, project?.Code, project?.NameAr, project?.NameEn, group.Any(contract => contract.Status != ContractStatus.Completed));
                })
                .OrderByDescending(project => project.Active).ThenBy(project => project.Code)
                .ToList();
            DirectoryMoney? money = null;
            if (seesMoney)
            {
                var totals = ContractTotals.Sum(own.Select(contract => accounts[contract.Id]).ToList());
                money = new DirectoryMoney(totals.Executed, totals.PaidTotal, totals.OutstandingWork, totals.DueNow);
            }

            return new DirectoryEntry(SubcontractorView.From(company), onProjects, onProjects.Count(project => project.Active), money);
        }).ToList();

        return TypedResults.Ok(new Response(items, page, pageSize, totalCount, seesMoney));
    }
}
