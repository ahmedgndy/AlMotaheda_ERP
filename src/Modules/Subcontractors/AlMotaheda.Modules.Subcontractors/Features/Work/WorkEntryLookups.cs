using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Subcontractors.Features.Accounts;
using AlMotaheda.Modules.Subcontractors.Features.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Work;

/// <summary>
/// What the work and payment forms look up: the unpaid work of one account (to pick what a payment pays) and the work
/// descriptions already used (to search before typing a new one; a new description is simply typed).
/// </summary>
internal static class WorkEntryLookups
{
    /// <param name="Kind"><c>Measurement</c> or <c>Manpower</c>, as a payment pick names it.</param>
    /// <param name="Remaining">Amount − paid (allocations of payments that are not voided).</param>
    internal sealed record OpenWorkItem(
        string Kind, int Id, DateOnly Date, string Description, string? Unit, decimal? Quantity, decimal? UnitPrice,
        decimal Amount, decimal Paid, decimal Remaining, string Status, int? ProjectItemId, int CreatedBy,
        string PricingMethod = PricingMethods.Quantity, string? RateUnit = null);

    /// <param name="Outstanding">Approved work not paid yet (Σ remaining of approved items).</param>
    /// <param name="Figures">The account's paid, pending and payable-now figures (<see cref="PayableFigures"/>): a new payment is
    /// never more than <c>payableNow</c>.</param>
    internal sealed record OpenWorkResponse(
        int ContractId, string Model, IReadOnlyList<OpenWorkItem> Items, decimal Outstanding, decimal PendingReview, PayableFigures? Figures = null);

    /// <param name="LastPricingMethod">How it was priced last time: a hint the form starts from, never a rule.</param>
    internal sealed record DescriptionItem(
        string Description, string Unit, string WorkType, decimal? LastUnitPrice, int Uses,
        string LastPricingMethod = PricingMethods.Quantity, string? LastRateUnit = null);

    internal sealed record DescriptionsResponse(IReadOnlyList<DescriptionItem> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/projects/{projectId:int}/subcontracts/{contractId:int}/open-work", OpenWorkAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.SeeMoney)
            .WithName("ListSubcontractOpenWork")
            .WithSummary("An account's work not fully paid, oldest first: approved (payable) and waiting for review (not yet payable), with paid and remaining");

        api.MapGet("/subcontractor-work/descriptions", DescriptionsAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.View)
            .WithName("SearchSubcontractorWorkDescriptions")
            .WithSummary("Work descriptions already used on the projects you can see (search), with their unit and, with See money, the last unit price");
    }

    internal static async Task<Results<Ok<OpenWorkResponse>, ProblemHttpResult>> OpenWorkAsync(
        int projectId, int contractId, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access, IPaymentRequests requests,
        CancellationToken cancellationToken)
    {
        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        var model = await db.SubContracts.AsNoTracking()
            .Where(contract => contract.Id == contractId && contract.ProjectId == projectId)
            .Select(contract => (ContractModel?)contract.Model)
            .SingleOrDefaultAsync(cancellationToken);
        if (model is null)
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        var items = await OpenItemsAsync(db, contractId, cancellationToken);
        var figures = await SubPaymentRequests.ReadFiguresAsync(db, requests, projectId, contractId, cancellationToken);
        return TypedResults.Ok(new OpenWorkResponse(
            contractId,
            model.Value.ToString(),
            items,
            items.Where(item => item.Status == nameof(WorkStatus.Approved)).Sum(item => item.Remaining),
            items.Where(item => item.Status == nameof(WorkStatus.Recorded)).Sum(item => item.Remaining),
            figures));
    }

    /// <summary>
    /// The account's work not fully paid (approved and waiting for review), oldest first: date, then measurements before
    /// manpower, then id: the order the settlement pays it in (<see cref="SubSettlement"/>).
    /// </summary>
    internal static async Task<List<OpenWorkItem>> OpenItemsAsync(SubcontractorsDbContext db, int contractId, CancellationToken cancellationToken)
    {
        var measurements = await db.ProgressMeasurements.AsNoTracking()
            .Where(measurement => measurement.ContractItem.ContractId == contractId && measurement.Status != WorkStatus.Rejected)
            .Select(measurement => new OpenWorkItem(
                nameof(WorkKind.Measurement), measurement.Id, measurement.MeasuredOn, measurement.ContractItem.Name, measurement.ContractItem.Unit,
                measurement.Quantity, measurement.UnitPrice, measurement.Amount,
                db.SubPaymentAllocations.Where(allocation => allocation.MeasurementId == measurement.Id && allocation.Payment.VoidedAt == null)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0,
                0, measurement.Status.ToString(), measurement.ContractItem.ProjectItemId, measurement.CreatedBy,
                measurement.ContractItem.PricingMethod, measurement.ContractItem.RateUnit))
            .ToListAsync(cancellationToken);
        var sheets = await db.ManpowerSheets.AsNoTracking()
            .Where(sheet => sheet.ContractId == contractId && sheet.Status != WorkStatus.Rejected)
            .Select(sheet => new OpenWorkItem(
                nameof(WorkKind.Manpower), sheet.Id, sheet.ToDate, sheet.WorkType, "Day", sheet.Workers * sheet.Days, sheet.DailyRate, sheet.Amount,
                db.SubPaymentAllocations.Where(allocation => allocation.ManpowerSheetId == sheet.Id && allocation.Payment.VoidedAt == null)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0,
                0, sheet.Status.ToString(), sheet.ProjectItemId, sheet.CreatedBy, PricingMethods.Daily))
            .ToListAsync(cancellationToken);

        return measurements.Concat(sheets)
            .Select(item => item with { Remaining = item.Amount - item.Paid })
            .Where(item => item.Remaining > 0)
            .OrderBy(item => item.Date).ThenBy(item => item.Kind == nameof(WorkKind.Measurement) ? 0 : 1).ThenBy(item => item.Id)
            .ToList();
    }

    internal static async Task<Results<Ok<DescriptionsResponse>, ProblemHttpResult>> DescriptionsAsync(
        HttpContext httpContext, SubcontractorsDbContext db, IVisibleProjects visibleProjects, CancellationToken cancellationToken, string? search = null)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var query = db.ContractItems.AsNoTracking();
        if (visible is not null)
        {
            var ids = visible.ToArray();
            query = query.Where(item => ids.Contains(item.Contract.ProjectId));
        }

        if (Input.Clean(search) is { } text)
        {
            query = query.Where(item => item.Name.Contains(text));
        }

        var rows = await query
            .GroupBy(item => new { item.Name, item.Unit, item.WorkType })
            .Select(group => new
            {
                group.Key.Name,
                group.Key.Unit,
                group.Key.WorkType,
                Uses = group.Count(),
                Last = group.Max(item => item.Id),
            })
            .OrderByDescending(row => row.Uses).ThenByDescending(row => row.Last)
            .Take(20)
            .ToListAsync(cancellationToken);

        var lastIds = rows.Select(row => row.Last).ToArray();
        var last = await db.ContractItems.AsNoTracking()
            .Where(item => lastIds.Contains(item.Id))
            .Select(item => new { item.Id, item.UnitPrice, item.PricingMethod, item.RateUnit })
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        return TypedResults.Ok(new DescriptionsResponse(rows
            .Select(row => last.TryGetValue(row.Last, out var item)
                ? new DescriptionItem(row.Name, row.Unit, row.WorkType, caller.SeesMoney ? item.UnitPrice : null, row.Uses, item.PricingMethod, item.RateUnit)
                : new DescriptionItem(row.Name, row.Unit, row.WorkType, null, row.Uses))
            .ToList()));
    }
}
