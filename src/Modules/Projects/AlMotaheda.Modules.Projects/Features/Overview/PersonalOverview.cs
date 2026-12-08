using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Custody;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Features.Overview;

/// <summary>
/// One person's home page (<c>GET /api/me/overview</c>, section 12.A): the projects they are on, the cash custody
/// they hold on each (what they received, spent, have pending and hold now), their purchases and expenses waiting
/// for review, the latest custody movements, and each module's own section (funding requests, labor sheets and
/// settlements, HR requests). Everything is the caller's own; nothing of anyone else is shown. The person's salary
/// is not here: that is HR's, and never the money they hold for the company.
/// </summary>
internal static class PersonalOverview
{
    private const int Limit = 20;

    internal sealed record ProjectRow(int ProjectId, string Code, string NameAr, string NameEn, string Status, string Responsibility, DateOnly MemberSince);

    /// <param name="Balance">Available now: pending expenses are already reserved out of it.</param>
    /// <param name="ConfirmedBalance">With nothing pending in it: what the custody holds once every pending record is approved or released.</param>
    internal sealed record CustodyRow(int ProjectId, string Code, decimal Received, decimal Returned, decimal SpentApproved, decimal SpentPending, decimal Adjusted, decimal Balance, int PendingCount, DateOnly? LastMovementDate, decimal ConfirmedBalance = 0);

    /// <summary>A custody expense of the caller that a reviewer rejected: its reserved amount went back to the balance.</summary>
    internal sealed record RejectedExpenseRow(int ProjectId, int ExpenseId, string Kind, string? Category, DateOnly ExpenseDate, decimal RestoredAmount, string? Description, string? ReviewNote, DateTime? ReviewedAt, int? ReviewedBy);

    internal sealed record PendingExpenseRow(int ProjectId, int ExpenseId, string Kind, DateOnly ExpenseDate, decimal Amount, string Status, string? Description, string? ReviewNote);

    /// <param name="ProjectId">The project the line was spent on; 0 for a funding or a return of the person's own custody (S13), so older apps still read it.</param>
    /// <param name="ProjectCode">That project's code, kept on the person's own line after they leave the project or it is deleted (S13).</param>
    internal sealed record MovementRow(int ProjectId, DateOnly Date, string Type, decimal Amount, bool Pending, string Status, string SourceType, int SourceId, string? Description, DateTime RecordedAt, string? ProjectCode = null);

    internal sealed record SectionView(string Section, IReadOnlyDictionary<string, decimal> Figures, IReadOnlyList<PersonalOverviewItem> Items);

    internal sealed record Response(
        int UserId,
        DateOnly Today,
        IReadOnlyList<ProjectRow> Projects,
        IReadOnlyList<CustodyRow> Custody,
        decimal CustodyBalanceTotal,
        decimal CustodyPendingTotal,
        IReadOnlyList<PendingExpenseRow> PendingExpenses,
        IReadOnlyList<MovementRow> RecentMovements,
        IReadOnlyList<SectionView> Sections,
        string BalancePolicy,
        IReadOnlyList<MovementRow>? PendingSettlements = null,
        IReadOnlyList<RejectedExpenseRow>? RejectedExpenses = null,
        CustodyRow? PersonCustody = null);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/me/overview", HandleAsync)
            .WithName("GetPersonalOverview")
            .WithSummary("The caller's own home page: projects, custody per project, pending expenses, recent movements, and each module's section (funding, labor, HR)");

    internal static async Task<Results<Ok<Response>, ProblemHttpResult>> HandleAsync(
        HttpContext httpContext,
        ProjectsDbContext db,
        ProjectAccess access,
        IEnumerable<IPersonalOverviewSource> sources,
        CompanyClock clock,
        Microsoft.Extensions.Options.IOptions<Common.ProjectsOptions> settings,
        CancellationToken cancellationToken)
    {
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var me = caller.UserId;
        var visible = access.VisibleProjects(caller).AsNoTracking();
        var memberships = await db.ProjectMembers.AsNoTracking()
            .Where(member => member.UserId == me && member.EndDate == null)
            .Join(visible, member => member.ProjectId, project => project.Id, (member, project) => new { member, project })
            .OrderBy(row => row.project.Code)
            .Select(row => new ProjectRow(row.project.Id, row.project.Code, row.project.NameAr, row.project.NameEn, row.project.Status.ToString(), row.member.Responsibility.ToString(), row.member.StartDate))
            .ToListAsync(cancellationToken);

        // The custody the person holds on each project they are on, and on any other visible project where they still hold cash.
        // Custody figures are for holders with custody View (engineers too, decision P5b): only their own custody. Without
        // it the caller gets their projects, requests and sections, and the custody queries are skipped.
        var seesCustody = caller.Principal.HasPermission(CustodyPermissions.Module, PermissionAction.View);
        var projectIds = memberships.Select(row => row.ProjectId).ToList();
        var holding = !seesCustody ? [] : await db.CustodyEntries.AsNoTracking().Where(entry => entry.HolderUserId == me && entry.ProjectId != null && !projectIds.Contains(entry.ProjectId.Value))
            .Join(visible, entry => entry.ProjectId!.Value, project => project.Id, (entry, project) => project.Id).Distinct().ToListAsync(cancellationToken);
        var codes = memberships.ToDictionary(row => row.ProjectId, row => row.Code);
        foreach (var code in await visible.Where(project => holding.Contains(project.Id)).Select(project => new { project.Id, project.Code }).ToListAsync(cancellationToken))
        {
            codes[code.Id] = code.Code;
        }

        var custody = new List<CustodyRow>();
        var movements = new List<MovementRow>();
        foreach (var projectId in seesCustody ? projectIds.Concat(holding) : [])
        {
            var rows = (await CustodyQueries.MovementsAsync(db, projectId, me, cancellationToken)).Select(row => row.Movement).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            var figures = CustodyBalance.Compute(rows);
            custody.Add(new CustodyRow(projectId, codes[projectId], figures.Received, figures.Returned, figures.SpentApproved, figures.SpentPending, figures.Adjusted, figures.Balance, figures.PendingCount, rows.Max(row => row.Date), figures.ConfirmedBalance));
        }

        // S13: the custody is the person's. The balance and the movements are their whole custody (fundings to the
        // person have no project; each spending line keeps its project); the rows above are what each project used.
        var person = seesCustody ? (await CustodyQueries.MovementsAsync(db, null, me, cancellationToken)).Select(row => row.Movement).ToList() : [];
        var personFigures = CustodyBalance.Compute(person);
        // The person's own lines name their project even when the person left it or it was deleted (S13).
        var spentOn = person.Where(row => row.ProjectId is { } id && !codes.ContainsKey(id)).Select(row => row.ProjectId!.Value).Distinct().ToList();
        foreach (var code in spentOn.Count == 0 ? [] : await db.Projects.AsNoTracking().Where(project => spentOn.Contains(project.Id)).Select(project => new { project.Id, project.Code }).ToListAsync(cancellationToken))
        {
            codes[code.Id] = code.Code;
        }

        movements.AddRange(person.Select(row => new MovementRow(row.ProjectId ?? 0, row.Date, row.Type, row.Kind is { } kind && CustodyEntryKinds.IsCashIn(kind) ? row.Amount : -row.Amount, row.Pending, row.Status, row.SourceType, row.SourceId, row.Description, row.RecordedAt,
            row.ProjectId is { } project ? codes.GetValueOrDefault(project) : null)));

        var pending = await db.ProjectExpenses.AsNoTracking()
            .Where(expense => expense.CreatedBy == me && projectIds.Contains(expense.ProjectId) && (expense.Status == ExpenseStatus.Recorded || expense.Status == ExpenseStatus.Returned))
            .OrderByDescending(expense => expense.ExpenseDate).ThenByDescending(expense => expense.Id)
            .Take(Limit)
            .Select(expense => new PendingExpenseRow(expense.ProjectId, expense.Id, expense.Kind.ToString(), expense.ExpenseDate, expense.Amount, expense.Status.ToString(), expense.Description, expense.ReviewNote))
            .ToListAsync(cancellationToken);

        // Custody expenses a reviewer rejected lately, with the reason: their reserved amount is back in the balance.
        var rejectedIds = seesCustody ? projectIds.Concat(holding).ToList() : [];
        var rejectedRows = new List<RejectedExpenseRow>();
        if (rejectedIds.Count > 0)
        {
            var rejected = await db.ProjectExpenses.AsNoTracking()
                .Where(expense => expense.CreatedBy == me && rejectedIds.Contains(expense.ProjectId) && expense.Channel == PaymentChannel.Custody && expense.Status == ExpenseStatus.Rejected)
                .OrderByDescending(expense => expense.ReviewedAt).ThenByDescending(expense => expense.Id)
                .Take(Limit)
                .Select(expense => new { expense.ProjectId, expense.Id, expense.Kind, expense.Category, expense.ExpenseDate, expense.Amount, Description = expense.Description ?? expense.ItemName, expense.ReviewNote, expense.ReviewedAt, expense.ReviewedBy })
                .ToListAsync(cancellationToken);
            rejectedRows = rejected
                .Select(row => new RejectedExpenseRow(row.ProjectId, row.Id, row.Kind.ToString(), row.Category?.ToString(), row.ExpenseDate, row.Amount, row.Description, row.ReviewNote, row.ReviewedAt, row.ReviewedBy))
                .ToList();
        }

        var sections = new List<SectionView>();
        var query = new PersonalOverviewQuery(httpContext.User, me, projectIds, clock.Today, Limit);
        foreach (var source in sources)
        {
            if (await source.LoadAsync(query, cancellationToken) is { } section)
            {
                sections.Add(new SectionView(section.Section, section.Figures, section.Items));
            }
        }

        // Cash already paid out that waits for its review (weekly pay, subcontractor cash, purchases on custody): it is
        // out of the balance now, and listed apart so it is never mistaken for money approved or still in hand.
        var waiting = movements.Where(row => row.Pending).OrderBy(row => row.Date).ThenBy(row => row.RecordedAt).ThenBy(row => row.SourceId).ToList();

        return TypedResults.Ok(new Response(
            me, clock.Today, memberships, custody, personFigures.Balance, personFigures.SpentPending, pending,
            movements.OrderByDescending(row => row.Date).ThenByDescending(row => row.RecordedAt).ThenByDescending(row => row.SourceType).ThenByDescending(row => row.SourceId).Take(Limit).ToList(), sections, settings.Value.CustodyBalanceCheck, waiting, rejectedRows,
            person.Count == 0 ? null : new CustodyRow(0, string.Empty, personFigures.Received, personFigures.Returned, personFigures.SpentApproved, personFigures.SpentPending, personFigures.Adjusted, personFigures.Balance, personFigures.PendingCount, person.Max(row => row.Date), personFigures.ConfirmedBalance)));
    }
}
