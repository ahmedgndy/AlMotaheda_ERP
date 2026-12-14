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

/// <summary>A custody account that can give or receive a funding, with its holder. <see cref="Available"/> is <c>null</c> for a caller who may not see it.</summary>
internal sealed record FundingAccountView(
    int AccountId, string Number, string Kind, string NameAr, string NameEn, PersonView Holder, string? HolderJobTitleAr, string? HolderJobTitleEn, int? ProjectId, decimal? Available,
    string? HolderEmployeeCode = null);

/// <summary>The caller's funding figures: every one a sum of funding transfers, never a stored total.</summary>
/// <param name="ToDecideCount">Requests waiting for the caller's decision as provider.</param>
/// <param name="WaitingCount">The caller's own requests waiting for their provider.</param>
/// <param name="ReceivedTotal">Fundings paid into the caller's custodies (not reversed).</param>
/// <param name="ProvidedTotal">Fundings paid out of the caller's custodies (not reversed).</param>
internal sealed record FundingSummary(
    int ToDecideCount, decimal ToDecideAmount, int WaitingCount, decimal WaitingAmount, int ReceivedCount, decimal ReceivedTotal, int ProvidedCount, decimal ProvidedTotal);

/// <summary>
/// Funding requests between custody holders (S9): <c>GET /api/custody-funding/providers</c> (who can be asked, and the
/// caller's own accounts that can receive), <c>POST /api/custody-funding</c> (ask), <c>GET /api/custody-funding</c>
/// (the caller's requests and the requests sent to them, with their figures), and on a request
/// <c>POST /api/custody-transfers/{id}/fund</c> (the provider approves and pays it) and <c>/decline</c>.
/// </summary>
/// <remarks>
/// A funding request is a <see cref="CustodyTransfer"/> flagged <see cref="CustodyTransfer.IsFundingRequest"/>: the same
/// record, history, locks, idempotency, ledgers and reversal as every custody transfer. It is an internal move of cash
/// between two custodies, never an expense, a payment request or a ledger (treasury) entry, so company cash and project
/// costs don't change. The other transfer steps (approve, reject, disburse, receive) refuse it: only its provider
/// decides, and paying it posts both ends at once.
/// </remarks>
internal static class CustodyFundingEndpoints
{
    /// <summary>The kinds that can give or receive funding: held by a person, spent freely. A payroll batch is earmarked, a vehicle has no holder user.</summary>
    internal static readonly string[] EligibleKinds = [CustodyAccountKinds.Executive, CustodyAccountKinds.Employee, CustodyAccountKinds.Accountant, CustodyAccountKinds.EngineerProject, CustodyAccountKinds.Office];

    internal sealed record ProvidersResponse(IReadOnlyList<FundingAccountView> MyAccounts, IReadOnlyList<FundingAccountView> Providers, bool SeesBalances);

    internal sealed record RequestBody(
        int? ProviderAccountId,
        int? DestinationAccountId,
        decimal? Amount,
        string? Reason,
        int? ProjectId,
        string? NeededBy,
        string? Notes,
        int? EvidenceDocumentId,
        string? EvidenceReference,
        string? IdempotencyKey);

    internal sealed record ListResponse(IReadOnlyList<CustodyTransferView> Items, int Page, int PageSize, int TotalCount, FundingSummary Summary);

    internal sealed record FundRequest(string? On, string? Note, string? RowVersion);

    internal sealed record DeclineRequest(string? Note, string? RowVersion);

    public const string BoxToMe = "toMe";
    public const string BoxMine = "mine";
    public const string BoxAll = "all";

    public static void Map(IEndpointRouteBuilder api)
    {
        var custodyPeople = new[] { (FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create) };

        api.MapGet("/custody-funding/providers", ProvidersAsync)
            .RequireAnyPermission(custodyPeople)
            .WithName("ListFundingProviders")
            .WithSummary("Who you can ask for funding (active custody accounts of other active holders: Executive, accountant, project or office custody; search by name or account number) and your own accounts that can receive it. Balances only for whoever may see them");

        api.MapPost("/custody-funding", RequestAsync)
            .RequireAnyPermission(custodyPeople)
            .WithName("RequestFundingFromHolder")
            .WithSummary("Ask another custody holder for funding into a custody you hold. Nothing moves and nothing is reserved until the provider approves and pays it. Idempotent by idempotencyKey");

        api.MapGet("/custody-funding", ListAsync)
            .RequireAnyPermission(custodyPeople)
            .WithName("ListCustodyFunding")
            .WithSummary("Funding requests (box: toMe = sent to you as provider, mine = yours, all = every one for a custody reviewer; status; page) with your funding figures");

        var transfers = api.MapGroup("/custody-transfers/{transferId:int}");
        transfers.MapPost("/fund", FundAsync)
            .RequireAnyPermission(custodyPeople)
            .WithName("FundCustodyTransfer")
            .WithSummary("The provider approves a funding request and pays it: their custody is debited and the requester's credited by the same amount, in one transaction");

        transfers.MapPost("/decline", DeclineAsync)
            .RequireAnyPermission(custodyPeople)
            .WithName("DeclineCustodyFunding")
            .WithSummary("The provider declines a funding request with a reason. Nothing moves");
    }

    internal static async Task<Results<Ok<ProvidersResponse>, ProblemHttpResult>> ProvidersAsync(
        HttpContext httpContext, FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, CompanyClock clock, CancellationToken cancellationToken, string? search = null)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        // S14: a person typed by code is found even before anyone sent them cash: their custody is opened now.
        if (EmployeeCodes.Normalize(Input.Clean(search)) is { } typed
            && (await users.SearchAsync(typed, includeDisabled: false, 1, cancellationToken)).FirstOrDefault(person => person.EmployeeCode == typed) is { } named)
        {
            await PersonCustody.EnsureAsync(db, ledgers, users, named, caller.UserId, clock.UtcNow, cancellationToken);
        }

        var accounts = await db.CustodyAccounts.AsNoTracking()
            .Where(account => account.Status == CustodyAccountStatus.Active && account.HolderUserId != null && EligibleKinds.Contains(account.Kind))
            .OrderBy(account => account.Id)
            .ToListAsync(cancellationToken);
        var holders = await users.FindAsync(accounts.Select(account => account.HolderUserId!.Value).Distinct().ToList(), cancellationToken);
        accounts = accounts.Where(account => holders.TryGetValue(account.HolderUserId!.Value, out var holder) && holder.IsActive).ToList();

        var text = Input.Clean(search);
        var code = EmployeeCodes.Normalize(text);
        bool Matches(CustodyAccount account)
        {
            if (text is null)
            {
                return true;
            }

            // S14: found by employee code (EMP-007, emp7, 7) as well as by name, job or account number.
            var holder = holders[account.HolderUserId!.Value];
            if (code is not null && holder.EmployeeCode == code)
            {
                return true;
            }

            return new[] { account.Number, account.NameAr, account.NameEn, holder.NameAr, holder.NameEn, holder.JobTitleAr, holder.JobTitleEn, holder.EmployeeCode }
                .Any(value => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
        }

        var seesBalances = caller.SeesAllCustody || caller.SeesAmounts;
        var mine = new List<CustodyAccount>();
        var providers = new List<CustodyAccount>();
        foreach (var account in accounts)
        {
            var isMine = account.HolderUserId == caller.UserId;
            if (!isMine && (providers.Count >= 50 || !Matches(account)))
            {
                continue;
            }

            (isMine ? mine : providers).Add(account);
        }

        // The balances of the listed accounts in a few grouped queries, not five per account.
        var figures = await ledgers.FiguresAsync(seesBalances ? [.. mine, .. providers] : mine, cancellationToken);
        FundingAccountView ViewOf(CustodyAccount account) =>
            View(account, holders[account.HolderUserId!.Value], figures.TryGetValue(account.Id, out var known) ? known.Available : null);

        return TypedResults.Ok(new ProvidersResponse(mine.Select(ViewOf).ToList(), providers.Select(ViewOf).ToList(), seesBalances));
    }

    internal static FundingAccountView View(CustodyAccount account, UserSummary holder, decimal? available) => new(
        account.Id, account.Number, account.Kind, account.NameAr, account.NameEn, new PersonView(holder.Id, holder.NameAr, holder.NameEn),
        holder.JobTitleAr, holder.JobTitleEn, account.Kind == CustodyAccountKinds.EngineerProject ? account.ReferenceId : null, available, holder.EmployeeCode);

    /// <summary>
    /// Asks for funding. The destination is a custody the caller answers for; the provider's account is another
    /// person's active, eligible custody. The request names the provider and alerts them (alert stage Requested); it
    /// reserves nothing on their custody and their balance is checked when they pay.
    /// </summary>
    internal static async Task<Results<Created<CustodyTransferView>, Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        RequestBody request,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyTransferWorkflow workflow,
        IUserDirectory users,
        IVisibleProjects visibleProjects,
        IProjectDirectory projects,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.ProviderAccountId is not > 0)
        {
            errors.Add("providerAccountId", "Choose who you are asking for funding.");
        }

        if (request.DestinationAccountId is not > 0)
        {
            errors.Add("destinationAccountId", "Choose the custody that receives the funding.");
        }

        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var reason = Input.RequiredText(request.Reason, CustodyTransferConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        var notes = Input.OptionalText(request.Notes, CustodyTransferConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var evidence = Input.OptionalText(request.EvidenceReference, CustodyTransferConfiguration.EvidenceMaxLength, errors, "evidenceReference", "The attachment reference");
        var neededBy = Input.OptionalDate(request.NeededBy, errors, "neededBy", "The date needed");
        if (neededBy is { } needed && needed < clock.Today)
        {
            errors.Add("neededBy", "The date needed can't be in the past.");
        }

        if (request.EvidenceDocumentId is < 1)
        {
            errors.Add("evidenceDocumentId", "evidenceDocumentId must be a document id.");
        }

        if (request.ProjectId is < 1)
        {
            errors.Add("projectId", "projectId must be a project id.");
        }

        if (!Guid.TryParse(Input.Clean(request.IdempotencyKey), out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this request.");
        }

        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        if (await db.CustodyTransfers.AsNoTracking().Include(candidate => candidate.Events).SingleOrDefaultAsync(candidate => candidate.IdempotencyKey == idempotencyKey, cancellationToken) is { } repeat)
        {
            return repeat.RequestedBy == caller.UserId && repeat.IsFundingRequest && repeat.Amount == amount
                ? TypedResults.Ok(await workflow.ViewAsync(repeat, caller, cancellationToken))
                : FinanceProblems.KeyUsedElsewhere();
        }

        var destination = await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(account => account.Id == request.DestinationAccountId, cancellationToken);
        if (destination is null || !await ledgers.IsAccountableAsync(destination, caller.UserId, cancellationToken))
        {
            errors.Add("destinationAccountId", "Funding is asked for into a custody you hold.");
            return FinanceProblems.Validation(errors);
        }

        var provider = await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(account => account.Id == request.ProviderAccountId, cancellationToken);
        if (provider is null)
        {
            errors.Add("providerAccountId", "The provider's custody account was not found.");
            return FinanceProblems.Validation(errors);
        }

        if (provider.Id == destination.Id || provider.HolderUserId == caller.UserId)
        {
            return FinanceProblems.SelfFunding();
        }

        if (!EligibleKinds.Contains(provider.Kind) || provider.HolderUserId is null)
        {
            return FinanceProblems.FundingAccountIneligible("This custody can't provide funding: only an Executive's, an accountant's, a project or an office custody held by a person can.");
        }

        if (!EligibleKinds.Contains(destination.Kind))
        {
            return FinanceProblems.FundingAccountIneligible("This custody can't receive funding: only an Executive's, an accountant's, a project or an office custody can.");
        }

        if (provider.Status == CustodyAccountStatus.Closed || destination.Status == CustodyAccountStatus.Closed)
        {
            return FinanceProblems.AccountClosed();
        }

        var holders = await users.FindAsync([provider.HolderUserId.Value], cancellationToken);
        if (!holders.TryGetValue(provider.HolderUserId.Value, out var providerHolder) || !providerHolder.IsActive)
        {
            return FinanceProblems.FundingAccountIneligible("The holder of this custody is disabled and can't provide funding.");
        }

        // The project: the requester's project custody's own, or one the requester names among the projects they may see.
        var projectId = destination.Kind == CustodyAccountKinds.EngineerProject ? destination.ReferenceId : request.ProjectId;
        if (request.ProjectId is { } named && named != projectId)
        {
            errors.Add("projectId", "A project custody is funded for its own project.");
            return FinanceProblems.Validation(errors);
        }

        if (destination.Kind != CustodyAccountKinds.EngineerProject && projectId is { } chosen)
        {
            var visible = await caller.VisibleProjectsAsync(visibleProjects, cancellationToken);
            var found = await projects.FindAsync([chosen], cancellationToken);
            if (!found.ContainsKey(chosen) || !FinanceCaller.Sees(visible, chosen))
            {
                errors.Add("projectId", "The project was not found.");
                return FinanceProblems.Validation(errors);
            }
        }

        var now = clock.UtcNow;
        var transfer = new CustodyTransfer
        {
            SourceKind = TransferEndpointKind.Custody,
            SourceAccountId = provider.Id,
            DestinationKind = TransferEndpointKind.Custody,
            DestinationAccountId = destination.Id,
            Amount = amount!.Value,
            Purpose = PaymentPurposes.CustodyAdvance,
            ProjectId = projectId,
            Notes = notes,
            EvidenceDocumentId = request.EvidenceDocumentId,
            EvidenceReference = evidence,
            IsFundingRequest = true,
            Reason = reason,
            NeededBy = neededBy,
            RequestedAt = now,
            RequestedBy = caller.UserId,
            IdempotencyKey = idempotencyKey,
        };
        transfer.Events.Add(new CustodyTransferEvent { Action = "Request", FromStatus = null, ToStatus = CustodyTransferStatus.Requested, ActorUserId = caller.UserId, At = now, Note = reason });
        db.CustodyTransfers.Add(transfer);

        // The provider hears of it through the usual alert (stage Requested: waiting for your decision); never the Executives.
        db.CustodyTransferAlerts.Add(new CustodyTransferAlert { Transfer = transfer, RecipientUserId = provider.HolderUserId.Value, Stage = "Requested", CreatedAt = now });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, CustodyTransferConfiguration.IdempotencyKeyIndex))
        {
            db.ChangeTracker.Clear();
            var first = await db.CustodyTransfers.AsNoTracking().Include(candidate => candidate.Events).SingleAsync(candidate => candidate.IdempotencyKey == idempotencyKey, cancellationToken);
            return first.RequestedBy == caller.UserId && first.IsFundingRequest
                ? TypedResults.Ok(await workflow.ViewAsync(first, caller, cancellationToken))
                : FinanceProblems.KeyUsedElsewhere();
        }

        log.TransferRequested(caller.UserId, transfer.Id, "Funding");
        return TypedResults.Created($"/api/custody-transfers/{transfer.Id}", await workflow.ViewAsync(transfer, caller, cancellationToken));
    }

    internal static async Task<Results<Ok<ListResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyTransferWorkflow workflow,
        CancellationToken cancellationToken,
        string? box = null,
        string? status = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var wantedBox = Input.Clean(box) ?? BoxToMe;
        if (wantedBox is not (BoxToMe or BoxMine or BoxAll))
        {
            errors.Add("box", "box must be toMe, mine or all.");
        }
        else if (wantedBox == BoxAll && !caller.SeesAllCustody)
        {
            errors.Add("box", "Only a custody reviewer sees every funding request.");
        }

        var wantedStatus = Input.OptionalName<CustodyTransferStatus>(status, errors, "status");
        Paging.Validate(page, pageSize, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        var me = caller.UserId;
        var fundings = db.CustodyTransfers.AsNoTracking().Where(transfer => transfer.IsFundingRequest);
        var toMe = fundings.Where(transfer => db.CustodyAccounts.Any(account => account.Id == transfer.SourceAccountId && account.HolderUserId == me));
        var mine = fundings.Where(transfer => transfer.RequestedBy == me || db.CustodyAccounts.Any(account => account.Id == transfer.DestinationAccountId && account.HolderUserId == me));

        var query = wantedBox switch { BoxMine => mine, BoxAll => fundings, _ => toMe };
        if (wantedStatus is { } wanted)
        {
            query = query.Where(transfer => transfer.Status == wanted);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(transfer => transfer.Id).Skip((page - 1) * pageSize).Take(pageSize).Include(transfer => transfer.Events).ToListAsync(cancellationToken);
        var items = (await workflow.ViewsAsync(rows, caller, cancellationToken)).ToList();

        var toDecide = await toMe.Where(transfer => transfer.Status == CustodyTransferStatus.Requested)
            .GroupBy(_ => 1).Select(group => new { Count = group.Count(), Amount = group.Sum(transfer => transfer.Amount) }).SingleOrDefaultAsync(cancellationToken);
        var waiting = await mine.Where(transfer => transfer.Status == CustodyTransferStatus.Requested)
            .GroupBy(_ => 1).Select(group => new { Count = group.Count(), Amount = group.Sum(transfer => transfer.Amount) }).SingleOrDefaultAsync(cancellationToken);
        var received = await fundings.Where(transfer => transfer.Status == CustodyTransferStatus.Received
                                                        && db.CustodyAccounts.Any(account => account.Id == transfer.DestinationAccountId && account.HolderUserId == me))
            .GroupBy(_ => 1).Select(group => new { Count = group.Count(), Amount = group.Sum(transfer => transfer.Amount) }).SingleOrDefaultAsync(cancellationToken);
        var provided = await toMe.Where(transfer => transfer.Status == CustodyTransferStatus.Received)
            .GroupBy(_ => 1).Select(group => new { Count = group.Count(), Amount = group.Sum(transfer => transfer.Amount) }).SingleOrDefaultAsync(cancellationToken);

        var summary = new FundingSummary(
            toDecide?.Count ?? 0, toDecide?.Amount ?? 0, waiting?.Count ?? 0, waiting?.Amount ?? 0,
            received?.Count ?? 0, received?.Amount ?? 0, provided?.Count ?? 0, provided?.Amount ?? 0);
        return TypedResults.Ok(new ListResponse(items, page, pageSize, totalCount, summary));
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> FundAsync(
        int transferId, FundRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, IPermissionCheck permissions, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var on = Input.OptionalDate(body.On, errors, "on", "The date") ?? clock.Today;
        if (on > clock.Today)
        {
            errors.Add("on", "The date can't be in the future.");
        }

        var note = Input.OptionalText(body.Note, CustodyTransferConfiguration.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        // Money leaves the provider's custody: they must still hold custody View or Create in the database.
        if (!await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.View, cancellationToken)
            && !await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.Create, cancellationToken))
        {
            return FinanceProblems.Revoked();
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Fund", null,
            (transfer, source, destination, token) => workflow.FundAsync(transfer, source, destination, caller, on, note, token), cancellationToken);
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> DeclineAsync(
        int transferId, DeclineRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = Input.RequiredText(body.Note, CustodyTransferConfiguration.NoteMaxLength, errors, "note", "The reason");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Decline", null,
            (transfer, source, _, token) => workflow.DeclineAsync(transfer, source, caller, note!, token), cancellationToken);
    }
}
