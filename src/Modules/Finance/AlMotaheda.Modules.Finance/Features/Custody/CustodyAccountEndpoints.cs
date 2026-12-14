using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Common;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Finance.Data;
using AlMotaheda.Modules.Finance.Data.Configurations;
using AlMotaheda.Modules.Finance.Requests;
using AlMotaheda.Modules.Finance.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Finance.Features.Custody;

/// <summary>A custody account as the screens show it. Figures are <c>null</c> for a caller who may not see money on it.</summary>
internal sealed record CustodyAccountView(
    int Id,
    string Number,
    string Kind,
    int? HolderUserId,
    PersonView? Holder,
    int? ReferenceId,
    int? ParentAccountId,
    string NameAr,
    string NameEn,
    string Status,
    string? Notes,
    decimal? Posted,
    decimal? Pending,
    decimal? Reserved,
    decimal? InTransit,
    decimal? Available,
    string LedgerOwner,
    string? StatementPath,
    DateOnly? LastPeriodEnd,
    DateTime OpenedAt,
    PersonView? OpenedBy,
    DateTime? ClosedAt,
    PersonView? ClosedBy,
    string? CloseReason,
    string RowVersion);

/// <summary>One movement of an account Finance ledgers, oldest first, with the running posted balance after it.</summary>
internal sealed record CustodyMovementView(
    long Id, DateOnly EntryDate, string Kind, string Status, decimal Amount, decimal BalanceAfter, string SourceType, int SourceId,
    int? TransferId, int? PaymentRequestId, long? ReversesMovementId, string? Reason, string? Reference, DateTime CreatedAt, PersonView? CreatedBy,
    FundingLink? Funding = null, MovementProjectView? Project = null);

/// <summary>The project a line of a person's custody was spent on (S13), kept even when the project was deleted later.</summary>
internal sealed record MovementProjectView(int Id, string? Code, string? NameAr, string? NameEn);

/// <summary>On a statement line of a funding (S9): which way it went, the other person, and the transfer both statements share.</summary>
/// <param name="Direction"><c>In</c> (تمويل وارد من) or <c>Out</c> (تمويل صادر إلى).</param>
internal sealed record FundingLink(string Direction, PersonView? Counterparty, int CounterpartyAccountId, int TransferId, string TransferNumber, string Status);

/// <summary>Who may see and do what on a custody account, and the views, shared by every custody slice.</summary>
internal sealed class CustodyAccountViews(FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, IProjectDirectory projects)
{
    /// <summary>The holder sees their own account; a custody reviewer or anyone who sees the ledger sees every account.</summary>
    public static bool MaySee(FinanceCaller caller, CustodyAccount account) =>
        caller.SeesAllCustody || account.HolderUserId == caller.UserId;

    /// <summary>The holder, or a custody reviewer, may move money out of the account (ask a transfer, disburse it).</summary>
    public static bool MayOperate(FinanceCaller caller, CustodyAccount account) =>
        caller.ReviewsCustody || account.HolderUserId == caller.UserId;

    public static string LedgerOwnerOf(string kind) => kind switch
    {
        CustodyAccountKinds.EngineerProject or CustodyAccountKinds.Employee or CustodyAccountKinds.Executive => "Projects",
        CustodyAccountKinds.Vehicle => "Fleet",
        CustodyAccountKinds.Office => "Office",
        _ => "Finance",
    };

    public static string? StatementPathOf(CustodyAccount account) => account.Kind switch
    {
        CustodyAccountKinds.EngineerProject => $"/api/projects/{account.ReferenceId}/custody/{account.HolderUserId}",
        CustodyAccountKinds.Vehicle => $"/api/vehicles/{account.ReferenceId}/custody",
        _ => $"/api/custody-accounts/{account.Id}",
    };

    public async Task<CustodyAccount?> FindVisibleAsync(FinanceCaller caller, int accountId, CancellationToken cancellationToken)
    {
        var account = await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == accountId, cancellationToken);
        return account is null || !MaySee(caller, account) ? null : account;
    }

    public async Task<CustodyAccountView> ViewAsync(CustodyAccount account, FinanceCaller caller, CancellationToken cancellationToken)
    {
        var people = await users.FindAsync(new[] { account.HolderUserId, account.OpenedBy, account.ClosedBy }.OfType<int>().Distinct().ToList(), cancellationToken);
        var figures = MaySee(caller, account) ? await ledgers.FiguresAsync(account, cancellationToken) : null;
        return View(account, figures, people, await ledgers.LastPeriodEndAsync(account.Id, cancellationToken));
    }

    public async Task<IReadOnlyList<CustodyAccountView>> ViewsAsync(IReadOnlyList<CustodyAccount> accounts, FinanceCaller caller, CancellationToken cancellationToken)
    {
        var people = await users.FindAsync(
            accounts.SelectMany(account => new[] { account.HolderUserId, account.OpenedBy, account.ClosedBy }).OfType<int>().Distinct().ToList(), cancellationToken);
        // Every account's figures and last close in a few grouped queries, not five per account.
        var figures = await ledgers.FiguresAsync(accounts.Where(account => MaySee(caller, account)).ToList(), cancellationToken);
        var closes = await ledgers.LastPeriodEndsAsync(accounts.Select(account => account.Id).ToList(), cancellationToken);
        return accounts
            .Select(account => View(account, figures.GetValueOrDefault(account.Id), people, closes.TryGetValue(account.Id, out var last) ? last : null))
            .ToList();
    }

    /// <summary>The most lines a person's custody statement returns at once (newest kept).</summary>
    public const int PersonStatementLimit = 500;

    public async Task<IReadOnlyList<CustodyMovementView>> StatementAsync(CustodyAccount account, CancellationToken cancellationToken)
    {
        if (CustodyAccountKinds.IsPersonal(account.Kind))
        {
            return await PersonStatementAsync(account, cancellationToken);
        }

        if (!account.IsLedgeredByFinance)
        {
            return [];
        }

        var movements = await ledgers.Movements(account.Id)
            .OrderBy(movement => movement.EntryDate).ThenBy(movement => movement.Id)
            .ToListAsync(cancellationToken);
        var transferIds = movements.Select(movement => movement.TransferId).OfType<int>().Distinct().ToList();
        var fundings = await db.CustodyTransfers.AsNoTracking()
            .Where(transfer => transferIds.Contains(transfer.Id) && transfer.IsFundingRequest)
            .Select(transfer => new { transfer.Id, transfer.Number, transfer.Status, transfer.SourceAccountId, transfer.DestinationAccountId })
            .ToDictionaryAsync(transfer => transfer.Id, cancellationToken);
        var otherIds = fundings.Values.SelectMany(transfer => new[] { transfer.SourceAccountId, transfer.DestinationAccountId }).OfType<int>().Where(id => id != account.Id).Distinct().ToList();
        var otherHolders = await db.CustodyAccounts.AsNoTracking().Where(other => otherIds.Contains(other.Id)).ToDictionaryAsync(other => other.Id, other => other.HolderUserId, cancellationToken);
        var people = await users.FindAsync(movements.Select(movement => movement.CreatedBy).Concat(otherHolders.Values.OfType<int>()).Distinct().ToList(), cancellationToken);

        FundingLink? FundingOf(CustodyMovement movement)
        {
            if (movement.TransferId is not { } transferId || !fundings.TryGetValue(transferId, out var transfer))
            {
                return null;
            }

            var incoming = transfer.DestinationAccountId == account.Id;
            var otherId = (incoming ? transfer.SourceAccountId : transfer.DestinationAccountId)!.Value;
            return new FundingLink(incoming ? "In" : "Out", Person(otherHolders.GetValueOrDefault(otherId), people), otherId, transfer.Id, transfer.Number, transfer.Status.ToString());
        }

        decimal balance = 0;
        var lines = new List<CustodyMovementView>();
        foreach (var movement in movements)
        {
            if (movement.Status == CustodyMovementStatus.Posted)
            {
                balance += movement.Amount;
            }

            lines.Add(new CustodyMovementView(
                movement.Id, movement.EntryDate, movement.Kind.ToString(), movement.Status.ToString(), movement.Amount, balance, movement.SourceType,
                movement.SourceId, movement.TransferId, movement.PaymentRequestId, movement.ReversesMovementId, movement.Reason, movement.Reference,
                movement.CreatedAt, Person(movement.CreatedBy, people), FundingOf(movement)));
        }

        return lines;
    }

    /// <summary>
    /// A person's custody (S13), oldest first with the running balance: every line of their custody on every project
    /// (fundings, returns, purchases, expenses, wages, payments), each with the project it was spent on.
    /// </summary>
    private async Task<IReadOnlyList<CustodyMovementView>> PersonStatementAsync(CustodyAccount account, CancellationToken cancellationToken)
    {
        var page = await ledgers.StatementPageAsync(account, null, null, 1, PersonStatementLimit, cancellationToken);
        var lines = page.Lines.Reverse().ToList();
        var transferIds = lines.Where(line => line.SourceType is CustodyLedgerSources.Transfer or CustodyLedgerSources.TransferReversal).Select(line => line.SourceId).Distinct().ToList();
        var transfers = await db.CustodyTransfers.AsNoTracking()
            .Where(transfer => transferIds.Contains(transfer.Id))
            .Select(transfer => new { transfer.Id, transfer.Number, transfer.Status, transfer.SourceAccountId, transfer.DestinationAccountId })
            .ToDictionaryAsync(transfer => transfer.Id, cancellationToken);
        var otherIds = transfers.Values.SelectMany(transfer => new[] { transfer.SourceAccountId, transfer.DestinationAccountId }).OfType<int>().Distinct().ToList();
        var otherHolders = await db.CustodyAccounts.AsNoTracking().Where(other => otherIds.Contains(other.Id)).ToDictionaryAsync(other => other.Id, other => other.HolderUserId, cancellationToken);
        var people = await users.FindAsync(lines.Select(line => line.ActorUserId).Concat(otherHolders.Values).OfType<int>().Distinct().ToList(), cancellationToken);
        var names = await projects.FindAsync(lines.Select(line => line.ProjectId).OfType<int>().Distinct().ToList(), cancellationToken);

        decimal balance = 0;
        var views = new List<CustodyMovementView>();
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            balance += line.Amount;
            var transfer = line.SourceType is CustodyLedgerSources.Transfer or CustodyLedgerSources.TransferReversal ? transfers.GetValueOrDefault(line.SourceId) : null;
            FundingLink? link = null;
            if (transfer is not null)
            {
                var incoming = line.Amount > 0;
                var otherId = incoming ? transfer.SourceAccountId : transfer.DestinationAccountId;
                link = new FundingLink(incoming ? "In" : "Out", otherId is { } id ? Person(otherHolders.GetValueOrDefault(id), people) : null, otherId ?? 0, transfer.Id, transfer.Number, transfer.Status.ToString());
            }

            var project = line.ProjectId is { } projectId
                ? names.TryGetValue(projectId, out var name) ? new MovementProjectView(projectId, name.Code, name.NameAr, name.NameEn) : new MovementProjectView(projectId, null, null, null)
                : null;
            views.Add(new CustodyMovementView(
                index + 1, line.EntryDate, line.Kind, line.Status, line.Amount, balance, line.SourceType, line.SourceId, transfer?.Id, null, null,
                line.Notes, line.Reference, line.EntryDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), Person(line.ActorUserId, people), link, project));
        }

        return views;
    }

    public static PersonView? Person(int? userId, IReadOnlyDictionary<int, UserSummary> people) =>
        userId is { } id
            ? people.TryGetValue(id, out var user) ? new PersonView(id, user.NameAr, user.NameEn) : new PersonView(id, null, null)
            : null;

    private static CustodyAccountView View(CustodyAccount account, CustodyFigures? figures, IReadOnlyDictionary<int, UserSummary> people, DateOnly? lastPeriodEnd) => new(
        account.Id, account.Number, account.Kind, account.HolderUserId, Person(account.HolderUserId, people), account.ReferenceId, account.ParentAccountId,
        account.NameAr, account.NameEn, account.Status.ToString(), account.Notes,
        figures?.Posted, figures?.Pending, figures?.Reserved, figures?.InTransit, figures?.Available,
        LedgerOwnerOf(account.Kind), StatementPathOf(account), lastPeriodEnd,
        account.OpenedAt, Person(account.OpenedBy, people), account.ClosedAt, Person(account.ClosedBy, people), account.CloseReason,
        RowVersions.Format(account.RowVersion));
}

/// <summary>
/// The custody accounts of the hierarchy: <c>GET /api/custody-accounts</c> (custody View: your own, or every one for
/// a reviewer), <c>GET /api/custody-accounts/{id}</c> (figures and, for an account Finance ledgers, the statement),
/// <c>POST /api/custody-accounts</c> (custody Approve: open an accountant's, an engineer's project or a vehicle
/// account under a parent) and <c>POST /api/custody-accounts/{id}/close</c> (custody Approve: only once empty).
/// </summary>
internal static class CustodyAccountEndpoints
{
    internal sealed record ListResponse(IReadOnlyList<CustodyAccountView> Items, bool SeesAll, string BalancePolicy);

    /// <param name="Received">Posted cash received by transfer (TransferIn), for an account Finance ledgers; null otherwise.</param>
    /// <param name="Sent">Posted cash handed out by transfer (TransferOut, as a positive amount), for an account Finance ledgers; null otherwise.</param>
    internal sealed record AccountResponse(
        CustodyAccountView Account, IReadOnlyList<CustodyMovementView> Movements, string BalancePolicy, decimal? Received = null, decimal? Sent = null);

    internal sealed record OpenRequest(string? Kind, int? HolderUserId, int? ReferenceId, int? ParentAccountId, string? NameAr, string? NameEn, string? Notes);

    internal sealed record CloseRequest(string? Reason, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/custody-accounts", ListAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.View)
            .WithName("ListCustodyAccounts")
            .WithSummary("The custody accounts (kind, holderUserId, status): your own, or every one for a custody reviewer");

        api.MapGet("/custody-accounts/{accountId:int}", GetAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.View)
            .WithName("GetCustodyAccount")
            .WithSummary("One custody account: posted, pending, reserved, in transit, available, and the statement when Finance keeps its ledger");

        api.MapPost("/custody-accounts", OpenAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.Approve)
            .WithName("OpenCustodyAccount")
            .WithSummary("Open a custody account (custody Approve): Accountant, EngineerProject or Vehicle, under a parent. 409 custody_account_exists");

        api.MapPost("/custody-accounts/executive", OpenExecutiveAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.View)
            .WithName("OpenMyExecutiveCustody")
            .WithSummary("The calling Executive's own custody (S12): returned when it exists (200), opened at a zero balance otherwise (201). Active Executives only (403)");

        api.MapPost("/custody-accounts/{accountId:int}/close", CloseAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.Approve)
            .WithName("CloseCustodyAccount")
            .WithSummary("Close an empty custody account (custody Approve). 409 custody_not_empty");
    }

    internal static async Task<Results<Ok<ListResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyAccountViews views,
        CustodyBalancePolicy policy,
        CancellationToken cancellationToken,
        string? kind = null,
        int? holderUserId = null,
        string? status = null)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var wantedKind = Input.Clean(kind);
        if (wantedKind is not null && !CustodyAccountKinds.All.Contains(wantedKind))
        {
            errors.Add("kind", $"kind must be one of: {string.Join(", ", CustodyAccountKinds.All)}.");
        }

        var wantedStatus = Input.OptionalName<CustodyAccountStatus>(status, errors, "status");
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        var query = db.CustodyAccounts.AsNoTracking();
        if (!caller.SeesAllCustody)
        {
            query = query.Where(account => account.HolderUserId == caller.UserId);
        }

        if (wantedKind is not null)
        {
            query = query.Where(account => account.Kind == wantedKind);
        }

        if (holderUserId is { } holder)
        {
            query = query.Where(account => account.HolderUserId == holder);
        }

        if (wantedStatus is { } wanted)
        {
            query = query.Where(account => account.Status == wanted);
        }

        var accounts = await query.OrderBy(account => account.Status).ThenBy(account => account.Kind).ThenBy(account => account.Id).Take(500).ToListAsync(cancellationToken);
        return TypedResults.Ok(new ListResponse(await views.ViewsAsync(accounts, caller, cancellationToken), caller.SeesAllCustody, policy.Value));
    }

    internal static async Task<Results<Ok<AccountResponse>, ProblemHttpResult>> GetAsync(
        int accountId, HttpContext httpContext, CustodyAccountViews views, CustodyBalancePolicy policy, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var account = await views.FindVisibleAsync(caller, accountId, cancellationToken);
        if (account is null)
        {
            return FinanceProblems.CustodyAccountNotFound();
        }

        var movements = await views.StatementAsync(account, cancellationToken);
        return TypedResults.Ok(Response(await views.ViewAsync(account, caller, cancellationToken), account, movements, policy.Value));
    }

    internal static AccountResponse Response(CustodyAccountView view, CustodyAccount account, IReadOnlyList<CustodyMovementView> movements, string policy)
    {
        // Totals of what came in and went out by transfer, from the same posted statement (no second ledger).
        decimal? Sum(string kind) => account.IsLedgeredByFinance && view.Posted is not null
            ? Math.Abs(movements.Where(line => line.Kind == kind && line.Status == nameof(CustodyMovementStatus.Posted)).Sum(line => line.Amount))
            : null;
        if (CustodyAccountKinds.IsPersonal(account.Kind) && view.Posted is not null)
        {
            // A person's custody (S13): transfers in and out are its fundings and returns written by Finance.
            var moves = movements.Where(line => line.SourceType is CustodyLedgerSources.Transfer or CustodyLedgerSources.TransferReversal).ToList();
            return new AccountResponse(view, movements, policy,
                moves.Where(line => line.Amount > 0).Sum(line => line.Amount), Math.Abs(moves.Where(line => line.Amount < 0).Sum(line => line.Amount)));
        }

        return new AccountResponse(view, movements, policy, Sum(nameof(CustodyMovementKind.TransferIn)), Sum(nameof(CustodyMovementKind.TransferOut)));
    }

    internal static async Task<Results<Created<CustodyAccountView>, ValidationProblem, ProblemHttpResult>> OpenAsync(
        OpenRequest request,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyAccountViews views,
        IUserDirectory users,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var kind = Input.Clean(request.Kind);
        if (kind is null || !CustodyAccountKinds.All.Contains(kind))
        {
            errors.Add("kind", $"kind must be one of: {string.Join(", ", CustodyAccountKinds.All)}.");
        }
        else if (kind is CustodyAccountKinds.PayrollBatch)
        {
            errors.Add("kind", "A payroll batch account is opened with its batch.");
        }

        if (request.HolderUserId is < 1)
        {
            errors.Add("holderUserId", "holderUserId must be a user id.");
        }

        if (request.ReferenceId is < 1)
        {
            errors.Add("referenceId", "referenceId must be an id.");
        }

        if (request.ParentAccountId is < 1)
        {
            errors.Add("parentAccountId", "parentAccountId must be an account id.");
        }

        var nameAr = Input.OptionalText(request.NameAr, CustodyAccountConfiguration.NameMaxLength, errors, "nameAr", "The Arabic name");
        var nameEn = Input.OptionalText(request.NameEn, CustodyAccountConfiguration.NameMaxLength, errors, "nameEn", "The English name");
        var notes = Input.OptionalText(request.Notes, CustodyAccountConfiguration.NotesMaxLength, errors, "notes", "Notes");
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        var draft = await CustodyAccountOpening.PrepareAsync(db, ledgers, users, kind!, request.HolderUserId, request.ReferenceId, request.ParentAccountId, nameAr, nameEn, notes, caller.UserId, clock.UtcNow, errors, cancellationToken);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        db.CustodyAccounts.Add(draft!);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, CustodyAccountConfiguration.ActiveIndex))
        {
            return FinanceProblems.AccountExists();
        }

        log.CustodyAccountOpened(caller.UserId, draft!.Id, draft.Kind, draft.HolderUserId);
        return TypedResults.Created($"/api/custody-accounts/{draft.Id}", await views.ViewAsync(draft, caller, cancellationToken));
    }

    /// <summary>
    /// The Executive's own custody (S12): one active <c>Executive</c> account per Executive, opened on first use at a zero
    /// balance by the Executive themself (an active Executive on a live session, checked in the database). Idempotent:
    /// asking again, or two asks at once, return the same account.
    /// </summary>
    internal static async Task<Results<Ok<AccountResponse>, Created<AccountResponse>, ValidationProblem, ProblemHttpResult>> OpenExecutiveAsync(
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyAccountViews views,
        CustodyBalancePolicy policy,
        IUserDirectory users,
        IExecutiveCheck executives,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller || !caller.IsExecutive
            || caller.SessionId is not { } session || !await executives.IsActiveExecutiveAsync(caller.UserId, session, cancellationToken))
        {
            return ApiProblem.ForbiddenResult("Only an active Executive has an Executive custody.");
        }

        async Task<CustodyAccount?> ExistingAsync() => await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(
            account => account.Kind == CustodyAccountKinds.Executive && account.HolderUserId == caller.UserId && account.Status == CustodyAccountStatus.Active, cancellationToken);

        async Task<AccountResponse> ViewOf(CustodyAccount account) =>
            Response(await views.ViewAsync(account, caller, cancellationToken), account, await views.StatementAsync(account, cancellationToken), policy.Value);

        if (await ExistingAsync() is { } existing)
        {
            return TypedResults.Ok(await ViewOf(existing));
        }

        var errors = new ValidationErrors();
        var draft = await CustodyAccountOpening.PrepareAsync(
            db, ledgers, users, CustodyAccountKinds.Executive, caller.UserId, null, null, null, null, null, caller.UserId, clock.UtcNow, errors, cancellationToken);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        db.CustodyAccounts.Add(draft!);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, CustodyAccountConfiguration.ActiveIndex))
        {
            // Opened by a second tab at the same moment: the one that won is the Executive's custody.
            db.ChangeTracker.Clear();
            return TypedResults.Ok(await ViewOf((await ExistingAsync())!));
        }

        log.CustodyAccountOpened(caller.UserId, draft!.Id, draft.Kind, draft.HolderUserId);
        return TypedResults.Created($"/api/custody-accounts/{draft.Id}", await ViewOf(draft));
    }

    internal static async Task<Results<Ok<CustodyAccountView>, ValidationProblem, ProblemHttpResult>> CloseAsync(
        int accountId,
        CloseRequest request,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyAccountViews views,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(request.Reason, CustodyAccountConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await CustodyLedgers.TryLockAsync(db, accountId, cancellationToken))
        {
            return FinanceProblems.CustodyIsBusy();
        }

        var account = await db.CustodyAccounts.SingleOrDefaultAsync(candidate => candidate.Id == accountId, cancellationToken);
        if (account is null)
        {
            return FinanceProblems.CustodyAccountNotFound();
        }

        if (account.Status == CustodyAccountStatus.Closed)
        {
            return FinanceProblems.AccountClosed();
        }

        var figures = await ledgers.FiguresAsync(account, cancellationToken);
        if (figures.Posted != 0 || figures.Pending != 0 || figures.Reserved != 0 || figures.InTransit != 0)
        {
            return FinanceProblems.AccountNotEmpty(figures.Posted);
        }

        account.Status = CustodyAccountStatus.Closed;
        account.ClosedAt = clock.UtcNow;
        account.ClosedBy = caller.UserId;
        account.CloseReason = reason;
        db.Entry(account).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.CustodyAccountClosed(caller.UserId, account.Id);
        return TypedResults.Ok(await views.ViewAsync(account, caller, cancellationToken));
    }
}

/// <summary>Builds a new custody account from a validated form, checking what each kind must name. Shared with transfers that open the destination on the way.</summary>
internal static class CustodyAccountOpening
{
    public static async Task<CustodyAccount?> PrepareAsync(
        FinanceDbContext db,
        CustodyLedgers ledgers,
        IUserDirectory users,
        string kind,
        int? holderUserId,
        int? referenceId,
        int? parentAccountId,
        string? nameAr,
        string? nameEn,
        string? notes,
        int actorUserId,
        DateTime now,
        ValidationErrors errors,
        CancellationToken cancellationToken)
    {
        string? targetAr = null, targetEn = null;
        switch (kind)
        {
            case CustodyAccountKinds.Accountant:
                if (holderUserId is null)
                {
                    errors.Add("holderUserId", "An accountant's custody needs its holder.");
                }

                if (referenceId is not null)
                {
                    errors.Add("referenceId", "An accountant's custody has no reference.");
                }

                break;

            case CustodyAccountKinds.Executive:
                if (holderUserId is null)
                {
                    errors.Add("holderUserId", "An Executive custody needs its holder.");
                }

                if (referenceId is not null)
                {
                    errors.Add("referenceId", "An Executive custody has no reference.");
                }

                if (parentAccountId is not null)
                {
                    errors.Add("parentAccountId", "An Executive custody is at the top: it has no parent.");
                }

                break;

            case CustodyAccountKinds.Employee:
                if (holderUserId is null)
                {
                    errors.Add("holderUserId", "An employee's custody needs its holder.");
                }

                if (referenceId is not null)
                {
                    errors.Add("referenceId", "An employee's custody belongs to the person, not to a project: it has no reference.");
                }

                break;

            case CustodyAccountKinds.EngineerProject:
                // S13: custody belongs to the employee. A custody per project is no longer opened.
                errors.Add("kind", "Custody belongs to the employee: open their Employee custody instead of a project custody.");
                break;

            case CustodyAccountKinds.Office:
                if (referenceId is null)
                {
                    errors.Add("referenceId", "An office custody needs its office custody record (referenceId).");
                }

                break;
            case CustodyAccountKinds.Vehicle:
                if (holderUserId is not null)
                {
                    errors.Add("holderUserId", "A vehicle custody has no holder user: its driver is recorded in Fleet.");
                }

                if (referenceId is null)
                {
                    errors.Add("referenceId", "A vehicle custody needs its vehicle (referenceId).");
                }

                break;
        }

        if (errors.HasErrors)
        {
            return null;
        }

        if (holderUserId is { } holder)
        {
            var found = (await users.FindAsync([holder], cancellationToken)).GetValueOrDefault(holder);
            if (found is not { IsActive: true })
            {
                errors.Add("holderUserId", "The holder must be an active user.");
            }
            else if (kind == CustodyAccountKinds.Executive && found.RoleCode != AccessRoles.Executive)
            {
                errors.Add("holderUserId", "An Executive custody is held by an Executive.");
            }
            else if (kind == CustodyAccountKinds.Employee && found.RoleCode == AccessRoles.Executive)
            {
                errors.Add("holderUserId", "The Executive's custody is their Executive custody.");
            }
            else
            {
                (targetAr, targetEn) = (found.NameAr, found.NameEn);
            }
        }

        if (referenceId is { } reference && ledgers.SourceOf(kind) is { } source)
        {
            var target = await source.FindAsync(reference, holderUserId, cancellationToken);
            if (target is null)
            {
                errors.Add("referenceId", kind == CustodyAccountKinds.Vehicle
                    ? "The vehicle was not found."
                    : "The project was not found, or the holder is not an active member of it.");
            }
            else
            {
                (targetAr, targetEn) = (targetAr is null ? target.NameAr : $"{targetAr} – {target.NameAr}", targetEn is null ? target.NameEn : $"{targetEn} – {target.NameEn}");

                // A kind whose holder is recorded by the owning module (an office custody's custodian) takes it from there.
                holderUserId ??= target.HolderUserId;
            }
        }

        if (parentAccountId is { } parentId)
        {
            var parent = await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == parentId, cancellationToken);
            if (parent is null || parent.Status != CustodyAccountStatus.Active)
            {
                errors.Add("parentAccountId", "The parent account was not found or is closed.");
            }
        }

        if (errors.HasErrors)
        {
            return null;
        }

        return new CustodyAccount
        {
            Kind = kind,
            HolderUserId = holderUserId,
            ReferenceId = referenceId,
            ParentAccountId = parentAccountId,
            NameAr = nameAr ?? (kind switch
            {
                CustodyAccountKinds.Executive => $"عهدة المدير التنفيذي – {targetAr}",
                CustodyAccountKinds.Employee => $"عهدة {targetAr}",
                _ => targetAr,
            }) ?? kind,
            NameEn = nameEn ?? (kind switch
            {
                CustodyAccountKinds.Executive => $"Executive custody – {targetEn}",
                CustodyAccountKinds.Employee => $"{targetEn} custody",
                _ => targetEn,
            }) ?? kind,
            Notes = notes,
            OpenedAt = now,
            OpenedBy = actorUserId,
        };
    }
}
