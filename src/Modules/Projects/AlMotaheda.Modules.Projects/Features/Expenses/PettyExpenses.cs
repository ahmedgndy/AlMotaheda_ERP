using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Expenses;

/// <summary>
/// Project petty expenses ("مصاريف النثريات", docs/project-workspace/21-petty-expenses.md): small site expenses
/// (food, drinking water, hospitality, minor consumables, other petty items) paid in cash from the recorder's project
/// custody. They are ordinary <see cref="ProjectExpense"/> records (kind Expense, channel Custody): the same review,
/// the same custody ledger and the same notifications, so nothing is counted twice.
/// </summary>
/// <remarks>
/// <para><b>Every amount is reviewed.</b> There is no threshold: a petty expense of EGP 1 is saved as Recorded like
/// one of EGP 5,000, and only a reviewer with projects Approve (never its recorder) approves it.</para>
/// <para><b>Custody:</b> the record itself is the custody movement of its recorder (<see cref="Custody.CustodyQueries"/>).
/// Pending (recorded or returned) it is "spent, waiting for review"; approved it is the finalized deduction; rejected
/// it counts nowhere.</para>
/// </remarks>
internal static class PettyExpenseRules
{
    /// <summary>A petty description must say what was bought and why.</summary>
    public const int MinDescriptionLength = 5;

    /// <summary>The categories of the petty expense form and list, in the form's order.</summary>
    public static IReadOnlyList<ExpenseCategory> Categories { get; } =
    [
        ExpenseCategory.Meals, ExpenseCategory.DrinkingWater, ExpenseCategory.Hospitality, ExpenseCategory.Consumables, ExpenseCategory.PettyCash,
    ];

    /// <summary>Categories that exist only for petty expenses (Consumables is shared with ordinary site expenses).</summary>
    public static bool IsPettyOnly(ExpenseCategory category) =>
        category is ExpenseCategory.Meals or ExpenseCategory.DrinkingWater or ExpenseCategory.Hospitality or ExpenseCategory.PettyCash;

    /// <summary>Food, water and hospitality are always cash from a custody, never a supplier's credit.</summary>
    public static bool IsCustodyOnly(ExpenseCategory category) =>
        category is ExpenseCategory.Meals or ExpenseCategory.DrinkingWater or ExpenseCategory.Hospitality;

    /// <summary>A record shown as a petty expense: a site expense paid from custody in one of <see cref="Categories"/>.</summary>
    public static bool IsPetty(ExpenseKind kind, PaymentChannel channel, ExpenseCategory? category) =>
        kind == ExpenseKind.Expense && channel == PaymentChannel.Custody && category is { } value && Categories.Contains(value);

    /// <summary>What has been deducted from the recorder's custody for good: the adjusted amount once approved, else 0.</summary>
    public static decimal Deducted(ExpenseStatus status, decimal adjustedAmount) => status == ExpenseStatus.Approved ? adjustedAmount : 0;

    /// <summary>The caller's own petty expenses in figures; pending = recorded or returned (spent, not reviewed yet).</summary>
    public static PettySummary Summarize(IEnumerable<(ExpenseStatus Status, decimal Amount)> rows)
    {
        int pendingCount = 0, returnedCount = 0, approvedCount = 0, rejectedCount = 0;
        decimal pending = 0, approved = 0;
        foreach (var (status, amount) in rows)
        {
            switch (status)
            {
                case ExpenseStatus.Recorded:
                    pendingCount++;
                    pending += amount;
                    break;
                case ExpenseStatus.Returned:
                    returnedCount++;
                    pending += amount;
                    break;
                case ExpenseStatus.Approved:
                    approvedCount++;
                    approved += amount;
                    break;
                case ExpenseStatus.Rejected:
                    rejectedCount++;
                    break;
            }
        }

        return new PettySummary(pendingCount, returnedCount, approvedCount, rejectedCount, pending, approved);
    }
}

/// <param name="PendingAmount">Recorded and returned: waiting for review or for your correction. Not a finalized deduction.</param>
/// <param name="DeductedAmount">Approved: deducted from your custody for good.</param>
internal sealed record PettySummary(int PendingCount, int ReturnedCount, int ApprovedCount, int RejectedCount, decimal PendingAmount, decimal DeductedAmount);

/// <summary>One petty expense in the cross-project list, with its project and what the caller may do with it.</summary>
/// <param name="CustodyDeducted">Deducted from the recorder's custody for good (approved), else 0.</param>
/// <param name="CanReview">The caller may approve, return or reject it now (the server checks again on the action).</param>
/// <param name="CanResubmit">The caller recorded it and may fix and send it again.</param>
internal sealed record PettyExpenseView(
    ExpenseView Expense, string ProjectCode, string ProjectNameAr, string ProjectNameEn, decimal CustodyDeducted, bool CanReview, bool CanResubmit);

/// <summary>
/// <c>GET /api/petty-expenses</c>: the petty expenses of every project the caller may open. Without projects See
/// money only the caller's own (the same rule as a project's expense list). <c>scope=mine</c> keeps the caller's own;
/// <c>scope=review</c> keeps the ones waiting for the caller's review (projects Approve, never their own).
/// </summary>
internal static class ListPettyExpenses
{
    /// <param name="Mine">The caller's own petty expenses on these projects, whatever the filters.</param>
    /// <param name="CanReview">The caller holds projects Approve (the review tab is theirs).</param>
    internal sealed record Response(
        IReadOnlyList<PettyExpenseView> Items, int Page, int PageSize, int TotalCount, PettySummary Mine, bool CanReview, IReadOnlyList<string> Categories);

    private static readonly EndpointPermissions ReviewNeeds = new([new PermissionRequirement(ProjectPermissions.Module, PermissionAction.Approve)], [], false);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/petty-expenses", HandleAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.View)
            .WithName("ListPettyExpenses")
            .WithSummary("Petty expenses (food, water, hospitality, minor consumables) of your projects. scope=mine|review|all; "
                         + "filters projectId, status, category, recordedBy, from, to. Without See money: only your own");

    internal static async Task<Results<Ok<Response>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        HttpContext httpContext,
        ProjectsDbContext db,
        ProjectAccess access,
        IUserDirectory users,
        CancellationToken cancellationToken,
        string? scope = null,
        int? projectId = null,
        string? status = null,
        string? category = null,
        int? recordedBy = null,
        string? from = null,
        string? to = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        Paging.Validate(page, pageSize, errors);
        var scopeKey = Input.Clean(scope)?.ToLowerInvariant() ?? "all";
        if (scopeKey is not ("all" or "mine" or "review"))
        {
            errors.Add("scope", "scope must be all, mine or review.");
        }

        if (projectId is < 1)
        {
            errors.Add("projectId", "projectId is not valid.");
        }

        if (recordedBy is < 1)
        {
            errors.Add("recordedBy", "recordedBy is not valid.");
        }

        ExpenseStatus? statusFilter = null;
        if (Input.Clean(status) is { } statusText)
        {
            if (Input.TryParseName<ExpenseStatus>(statusText, out var parsed))
            {
                statusFilter = parsed;
            }
            else
            {
                errors.Add("status", $"status must be one of: {string.Join(", ", Enum.GetNames<ExpenseStatus>())}.");
            }
        }

        ExpenseCategory? categoryFilter = null;
        if (Input.Clean(category) is { } categoryText)
        {
            if (Input.TryParseName<ExpenseCategory>(categoryText, out var parsed) && PettyExpenseRules.Categories.Contains(parsed))
            {
                categoryFilter = parsed;
            }
            else
            {
                errors.Add("category", $"category must be one of: {string.Join(", ", PettyExpenseRules.Categories)}.");
            }
        }

        var fromDate = Input.OptionalDate(from, errors, "from", "from");
        var toDate = Input.OptionalDate(to, errors, "to", "to");
        if (fromDate is { } f && toDate is { } t && t < f)
        {
            errors.Add("to", "to must not be before from.");
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var canReview = caller.Can(PermissionAction.Approve);
        if (scopeKey == "review" && !canReview)
        {
            return ApiProblem.ForbiddenResult();
        }

        var me = caller.UserId;
        var seesMoney = caller.Can(PermissionAction.SeeMoney);
        var visible = access.VisibleProjects(caller).Select(project => project.Id);
        var categories = PettyExpenseRules.Categories.Select(value => (ExpenseCategory?)value).ToArray();

        var petty = db.ProjectExpenses.AsNoTracking()
            .Where(expense => visible.Contains(expense.ProjectId)
                              && expense.Kind == ExpenseKind.Expense
                              && expense.Channel == PaymentChannel.Custody
                              && categories.Contains(expense.Category));

        // The caller's own figures first, before any filter narrows the list.
        var mineRows = await petty.Where(expense => expense.CreatedBy == me)
            .Select(expense => new
            {
                expense.Status,
                Amount = expense.Amount + (expense.Adjustments.Where(adjustment => adjustment.Status == AdjustmentStatus.Approved)
                    .Sum(adjustment => (decimal?)adjustment.Amount) ?? 0),
            })
            .ToListAsync(cancellationToken);
        var mine = PettyExpenseRules.Summarize(mineRows.Select(row => (row.Status, row.Amount)));

        var query = petty;
        if (!seesMoney || scopeKey == "mine")
        {
            query = query.Where(expense => expense.CreatedBy == me);
        }

        if (scopeKey == "review")
        {
            // The same rule as the review itself: only Recorded, never your own, on a project where your membership
            // (if limited) allows projects Approve, and not completed (an Executive still may).
            var reviewable = access.VisibleProjects(caller, ReviewNeeds)
                .Where(project => caller.IsExecutive || project.Status != ProjectStatus.Completed)
                .Select(project => project.Id);
            query = query.Where(expense => expense.Status == ExpenseStatus.Recorded && expense.CreatedBy != me && reviewable.Contains(expense.ProjectId));
        }

        if (projectId is { } onProject)
        {
            query = query.Where(expense => expense.ProjectId == onProject);
        }

        if (statusFilter is { } wanted)
        {
            query = query.Where(expense => expense.Status == wanted);
        }

        if (categoryFilter is { } inCategory)
        {
            query = query.Where(expense => expense.Category == inCategory);
        }

        if (recordedBy is { } recorder)
        {
            query = query.Where(expense => expense.CreatedBy == recorder);
        }

        if (fromDate is { } fromValue)
        {
            query = query.Where(expense => expense.ExpenseDate >= fromValue);
        }

        if (toDate is { } toValue)
        {
            query = query.Where(expense => expense.ExpenseDate <= toValue);
        }

        // The review queue is first come, first served; the other lists are newest first.
        query = scopeKey == "review"
            ? query.OrderBy(expense => expense.CreatedAt).ThenBy(expense => expense.Id)
            : query.OrderByDescending(expense => expense.ExpenseDate).ThenByDescending(expense => expense.Id);

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await ExpenseQueries.Project(db, query.Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(cancellationToken);
        var views = await ExpenseView.FromAsync(rows, users, seesMoney, cancellationToken);

        var projectIds = rows.Select(row => row.ProjectId).Distinct().ToList();
        var projects = await db.Projects.AsNoTracking()
            .Where(project => projectIds.Contains(project.Id))
            .Select(project => new { project.Id, project.Code, project.NameAr, project.NameEn, project.Status })
            .ToDictionaryAsync(project => project.Id, cancellationToken);
        var reviewableIds = canReview && projectIds.Count > 0
            ? (await access.VisibleProjects(caller, ReviewNeeds).Where(project => projectIds.Contains(project.Id)).Select(project => project.Id).ToListAsync(cancellationToken)).ToHashSet()
            : [];

        var items = rows.Zip(views, (row, view) =>
        {
            var project = projects[row.ProjectId];
            var writable = caller.IsExecutive || project.Status != ProjectStatus.Completed;
            return new PettyExpenseView(
                view, project.Code, project.NameAr, project.NameEn,
                PettyExpenseRules.Deducted(row.Status, row.AdjustedAmount),
                CanReview: writable && reviewableIds.Contains(row.ProjectId) && ExpenseRules.Review(row.Status, row.CreatedBy, me) == ExpenseDecision.Allowed,
                CanResubmit: writable && caller.Can(PermissionAction.Create) && ExpenseRules.Resubmit(row.Status, row.CreatedBy, me) == ExpenseDecision.Allowed);
        }).ToList();

        return TypedResults.Ok(new Response(
            items, page, pageSize, totalCount, mine, canReview, PettyExpenseRules.Categories.Select(value => value.ToString()).ToList()));
    }
}
