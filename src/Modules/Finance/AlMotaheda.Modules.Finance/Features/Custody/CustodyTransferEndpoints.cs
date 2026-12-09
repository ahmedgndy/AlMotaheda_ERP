using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Common;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Finance.Data;
using AlMotaheda.Modules.Finance.Data.Configurations;
using AlMotaheda.Modules.Finance.Features.Payroll;
using AlMotaheda.Modules.Finance.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Finance.Features.Custody;

/// <summary>
/// Custody transfers: <c>GET /api/custody-transfers</c> and <c>/{id}</c> (custody View: the ones the caller is part
/// of, or every one for a reviewer), <c>POST /api/custody-transfers</c> (custody Create or Approve; treasury-sourced
/// also needs finance Create), then <c>/approve</c>, <c>/reject</c> (payments Approve, never the requester), <c>/disburse</c>,
/// <c>/receive</c>, <c>/cancel</c> and <c>/reverse</c> (custody Approve). See <see cref="CustodyTransferWorkflow"/>.
/// </summary>
internal static class CustodyTransferEndpoints
{
    /// <summary>Where the money goes: an existing account, or one to open on the way (an engineer's project custody, a vehicle).</summary>
    /// <summary>The approval note of a transfer posted at once by its sender (S14).</summary>
    public const string PostedAtOnceNote = "Posted at once by the sender (person to person, owner 2026-12-09).";

    internal sealed record EndpointRequest(string? Kind, string? TreasuryAccount, int? AccountId, string? AccountKind, int? HolderUserId, int? ReferenceId);

    internal sealed record RequestBody(
        EndpointRequest? Source,
        EndpointRequest? Destination,
        decimal? Amount,
        string? Purpose,
        int? PayrollBatchId,
        string? Reference,
        string? Notes,
        int? EvidenceDocumentId,
        string? EvidenceReference,
        string? IdempotencyKey);

    /// <summary>Asking for cash into a custody one answers for (a driver for the vehicle's cash), from the account that funds it.</summary>
    /// <param name="AccountId">The custody account; or name it by <paramref name="AccountKind"/> and <paramref name="ReferenceId"/> (a vehicle's id).</param>
    internal sealed record TopUpRequest(int? AccountId, string? AccountKind, int? ReferenceId, decimal? Amount, string? Notes, string? IdempotencyKey);

    internal sealed record DecisionRequest(string? Note, string? RowVersion);

    internal sealed record MoveRequest(string? On, string? Reference, string? Note, string? RowVersion);

    internal sealed record ReasonRequest(string? Reason, string? RowVersion);

    internal sealed record ListResponse(IReadOnlyList<CustodyTransferView> Items, int Page, int PageSize, int TotalCount, IReadOnlyDictionary<string, int> CountsByStatus);

    /// <remarks>
    /// The caller's own transfers (list, one, disburse, receive, cancel) need custody View or Create: a site engineer
    /// holds no custody View (no balances or statements, decision P5) but still asks for cash, hands out cash they hold
    /// and confirms receiving it. The handlers show a non-reviewer only the transfers they requested or hold an end of,
    /// and the workflow lets only the source's holder or a custody reviewer disburse.
    /// </remarks>
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/custody-transfers", ListAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create))
            .WithName("ListCustodyTransfers")
            .WithSummary("Custody transfers (status, accountId, payrollBatchId; page, pageSize): yours, or every one for a reviewer, with counts per status");

        api.MapGet("/custody-transfers/{transferId:int}", GetAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create))
            .WithName("GetCustodyTransfer")
            .WithSummary("One custody transfer with its history");

        api.MapPost("/custody-transfers", RequestAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.Create), (FinancePermissions.Custody, PermissionAction.Approve))
            .WithName("RequestCustodyTransfer")
            .WithSummary("Ask for a transfer: treasury → custody (an advance), custody → custody (a distribution), custody → parent or treasury (a return). Idempotent by idempotencyKey");

        api.MapPost("/custody-top-ups", TopUpAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.Create)
            .WithName("RequestCustodyTopUp")
            .WithSummary("Ask for cash into a custody you answer for (its holder; a vehicle's current driver), from the account that funds it. The usual chain follows: an Executive approves, the payer pays out, the cash is confirmed received. Idempotent by idempotencyKey");

        var transfers = api.MapGroup("/custody-transfers/{transferId:int}");

        transfers.MapPost("/approve", ApproveAsync)
            .RequirePermission(FinancePermissions.Payments, PermissionAction.Approve)
            .WithName("ApproveCustodyTransfer")
            .WithSummary("Approve a requested transfer (payments Approve; never the requester): the amount is reserved on the source");

        transfers.MapPost("/reject", RejectAsync)
            .RequirePermission(FinancePermissions.Payments, PermissionAction.Approve)
            .WithName("RejectCustodyTransfer")
            .WithSummary("Reject a requested transfer with a note (payments Approve; never the requester). Final");

        transfers.MapPost("/disburse", DisburseAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create))
            .WithName("DisburseCustodyTransfer")
            .WithSummary("The cash leaves the source: finance Edit for the treasury, the holder or a custody reviewer for a custody. Posts the source side");

        transfers.MapPost("/receive", ReceiveAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create))
            .WithName("ReceiveCustodyTransfer")
            .WithSummary("The destination confirms the cash is in hand (its holder, a custody reviewer, finance Edit for the treasury). Posts the destination side");

        transfers.MapPost("/cancel", CancelAsync)
            .RequireAnyPermission((FinancePermissions.Custody, PermissionAction.View), (FinancePermissions.Custody, PermissionAction.Create))
            .WithName("CancelCustodyTransfer")
            .WithSummary("Cancel a requested or approved transfer with a reason (the requester, a custody reviewer or an Executive). Frees the reservation");

        transfers.MapPost("/reverse", ReverseAsync)
            .RequirePermission(FinancePermissions.Custody, PermissionAction.Approve)
            .WithName("ReverseCustodyTransfer")
            .WithSummary("Reverse a disbursed or received transfer with a reason (custody Approve): opposite movements pointing to the originals");
    }

    internal static async Task<Results<Ok<ListResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyTransferWorkflow workflow,
        CancellationToken cancellationToken,
        string? status = null,
        int? accountId = null,
        int? payrollBatchId = null,
        int page = 1,
        int pageSize = Paging.DefaultPageSize)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var wantedStatus = Input.OptionalName<CustodyTransferStatus>(status, errors, "status");
        Paging.Validate(page, pageSize, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        var query = Query(db, caller, accountId, payrollBatchId);
        var counts = await query.GroupBy(transfer => transfer.Status).Select(group => new { group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        if (wantedStatus is { } wanted)
        {
            query = query.Where(transfer => transfer.Status == wanted);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(transfer => transfer.Id).Skip((page - 1) * pageSize).Take(pageSize).Include(transfer => transfer.Events).ToListAsync(cancellationToken);
        var items = new List<CustodyTransferView>();
        foreach (var transfer in rows)
        {
            items.Add(await workflow.ViewAsync(transfer, caller, cancellationToken));
        }

        return TypedResults.Ok(new ListResponse(items, page, pageSize, totalCount, counts.ToDictionary(entry => entry.Key.ToString(), entry => entry.Count)));
    }

    /// <summary>The transfers the caller may see, in SQL: every one for a reviewer, else those they requested or hold an end of.</summary>
    internal static IQueryable<CustodyTransfer> Query(FinanceDbContext db, FinanceCaller caller, int? accountId, int? payrollBatchId)
    {
        var query = db.CustodyTransfers.AsNoTracking();
        if (!caller.SeesAllCustody)
        {
            var me = caller.UserId;
            var treasuryOperator = caller.Can(FinancePermissions.Finance, PermissionAction.Edit);
            query = query.Where(transfer =>
                transfer.RequestedBy == me
                || db.CustodyAccounts.Any(account => account.HolderUserId == me && (account.Id == transfer.SourceAccountId || account.Id == transfer.DestinationAccountId))
                || (treasuryOperator && (transfer.SourceKind == TransferEndpointKind.Treasury || transfer.DestinationKind == TransferEndpointKind.Treasury)));
        }

        if (accountId is { } id)
        {
            query = query.Where(transfer => transfer.SourceAccountId == id || transfer.DestinationAccountId == id);
        }

        if (payrollBatchId is { } batchId)
        {
            query = query.Where(transfer => transfer.PayrollBatchId == batchId);
        }

        return query;
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ProblemHttpResult>> GetAsync(
        int transferId, HttpContext httpContext, FinanceDbContext db, CustodyTransferWorkflow workflow, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var transfer = await Query(db, caller, null, null).Include(candidate => candidate.Events).SingleOrDefaultAsync(candidate => candidate.Id == transferId, cancellationToken);
        return transfer is null ? FinanceProblems.TransferNotFound() : TypedResults.Ok(await workflow.ViewAsync(transfer, caller, cancellationToken));
    }

    /// <summary>
    /// Requests a transfer. The caller must hold the source (or review custody); a treasury source needs finance
    /// Create. A destination account of kind EngineerProject or Vehicle is opened on the way when it doesn't exist,
    /// under the source account. A payroll distribution is checked against the batch's allocation and the owing
    /// module's entitlement (409 <c>over_distribution</c>). Nothing moves until it is disbursed and received.
    /// </summary>
    internal static Task<Results<Created<CustodyTransferView>, Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        RequestBody request,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyTransferWorkflow workflow,
        PayrollBatchRules batches,
        IUserDirectory users,
        IExecutiveCheck executives,
        IProjectDirectory projects,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken) =>
        CreateAsync(request, null, httpContext, db, ledgers, workflow, batches, users, executives, projects, clock, log, cancellationToken);

    /// <summary>
    /// A top-up: the caller answers for the account (<see cref="CustodyLedgers.IsAccountableAsync"/>) and asks for cash
    /// from its parent, the account that funded it. Only the asking is opened to them: an Executive approves as for any
    /// transfer, the parent's holder or a reviewer pays it out, and it is confirmed received as usual.
    /// </summary>
    internal static async Task<Results<Created<CustodyTransferView>, Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> TopUpAsync(
        TopUpRequest request,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyTransferWorkflow workflow,
        PayrollBatchRules batches,
        IUserDirectory users,
        IExecutiveCheck executives,
        IProjectDirectory projects,
        CompanyClock clock,
        FinanceLog log,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var kind = Input.Clean(request.AccountKind);
        if (request.AccountId is null && (kind is null || request.ReferenceId is null))
        {
            var missing = new ValidationErrors();
            missing.Add("accountId", "Name the custody: accountId, or accountKind with referenceId.");
            return FinanceProblems.Validation(missing);
        }

        var account = request.AccountId is { } accountId
            ? await db.CustodyAccounts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == accountId, cancellationToken)
            : await db.CustodyAccounts.AsNoTracking().FirstOrDefaultAsync(
                candidate => candidate.Kind == kind && candidate.ReferenceId == request.ReferenceId && candidate.Status == CustodyAccountStatus.Active, cancellationToken);
        if (account is null && request.AccountId is null)
        {
            var none = new ValidationErrors();
            none.Add("referenceId", "This custody has no cash account yet: the accountant opens it by handing cash on to it.");
            return FinanceProblems.Validation(none);
        }

        var accountable = account is not null && await ledgers.IsAccountableAsync(account, caller.UserId, cancellationToken);
        if (account is null || !(accountable || CustodyAccountViews.MaySee(caller, account)))
        {
            return FinanceProblems.CustodyAccountNotFound();
        }

        if (!accountable)
        {
            return FinanceProblems.OnlyTheHolder("ask for cash into it");
        }

        if (account.Status == CustodyAccountStatus.Closed)
        {
            return FinanceProblems.AccountClosed();
        }

        if (account.ParentAccountId is not { } parentId)
        {
            var errors = new ValidationErrors();
            errors.Add("accountId", "This custody has no account that funds it; ask the accountant to hand cash on to it first.");
            return FinanceProblems.Validation(errors);
        }

        var body = new RequestBody(
            new EndpointRequest("Custody", null, parentId, null, null, null),
            new EndpointRequest("Custody", null, account.Id, null, null, null),
            request.Amount, PaymentPurposes.CustodyAdvance, null, null, request.Notes, null, null, request.IdempotencyKey);
        return await CreateAsync(body, account.Id, httpContext, db, ledgers, workflow, batches, users, executives, projects, clock, log, cancellationToken);
    }

    /// <param name="topUpOf">Set for a top-up the caller may ask for (checked by <see cref="TopUpAsync"/>): the source is
    /// then the parent of that account, which the caller need not hold.</param>
    internal static async Task<Results<Created<CustodyTransferView>, Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        RequestBody request,
        int? topUpOf,
        HttpContext httpContext,
        FinanceDbContext db,
        CustodyLedgers ledgers,
        CustodyTransferWorkflow workflow,
        PayrollBatchRules batches,
        IUserDirectory users,
        IExecutiveCheck executives,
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
        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var purpose = Input.Clean(request.Purpose) ?? PaymentPurposes.CustodyAdvance;
        if (!PaymentPurposes.IsInternalTransfer(purpose))
        {
            errors.Add("purpose", "purpose must be CustodyAdvance or CustodyReturn.");
        }

        var reference = Input.OptionalText(request.Reference, CustodyTransferConfiguration.ReferenceMaxLength, errors, "reference", "The reference");
        var notes = Input.OptionalText(request.Notes, CustodyTransferConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var evidence = Input.OptionalText(request.EvidenceReference, CustodyTransferConfiguration.EvidenceMaxLength, errors, "evidenceReference", "The evidence reference");
        if (request.EvidenceDocumentId is < 1)
        {
            errors.Add("evidenceDocumentId", "evidenceDocumentId must be a document id.");
        }

        if (request.PayrollBatchId is < 1)
        {
            errors.Add("payrollBatchId", "payrollBatchId must be a batch id.");
        }

        if (!Guid.TryParse(Input.Clean(request.IdempotencyKey), out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this transfer.");
        }

        var source = TransferEnd.Parse(request.Source, "source", errors);
        var destination = TransferEnd.Parse(request.Destination, "destination", errors);
        if (source?.Kind == TransferEndpointKind.Treasury && destination?.Kind == TransferEndpointKind.Treasury)
        {
            errors.Add("destination", "A transfer between the two treasury accounts is not a custody transfer.");
        }

        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        if (source!.Kind == TransferEndpointKind.Treasury && !caller.Can(FinancePermissions.Finance, PermissionAction.Create))
        {
            return ApiProblem.ForbiddenResult("Asking for cash out of the treasury needs finance Create.");
        }

        if (await db.CustodyTransfers.AsNoTracking().Include(candidate => candidate.Events).SingleOrDefaultAsync(candidate => candidate.IdempotencyKey == idempotencyKey, cancellationToken) is { } repeat)
        {
            return repeat.RequestedBy == caller.UserId && repeat.Amount == amount
                ? TypedResults.Ok(await workflow.ViewAsync(repeat, caller, cancellationToken))
                : FinanceProblems.KeyUsedElsewhere();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The source: an account the caller answers for (its holder; a vehicle's current driver), or any for an Executive;
        // active; a treasury account exists. Reviewing custody (custody Approve) is not a licence to spend someone else's.
        CustodyAccount? sourceAccount = null;
        if (source.Kind == TransferEndpointKind.Custody)
        {
            sourceAccount = await db.CustodyAccounts.SingleOrDefaultAsync(account => account.Id == source.AccountId, cancellationToken);
            var answersFor = sourceAccount is not null && await ledgers.IsAccountableAsync(sourceAccount, caller.UserId, cancellationToken);
            if (sourceAccount is null || (topUpOf is null && !answersFor && !CustodyAccountViews.MaySee(caller, sourceAccount)))
            {
                errors.Add("source.accountId", "The source custody account was not found.");
                return FinanceProblems.Validation(errors);
            }

            if (topUpOf is null && !caller.IsExecutive && !answersFor)
            {
                return FinanceProblems.NotYourCustody();
            }

            if (sourceAccount.Status == CustodyAccountStatus.Closed)
            {
                return FinanceProblems.AccountClosed();
            }

            if (!await CustodyLedgers.TryLockAsync(db, sourceAccount.Id, cancellationToken))
            {
                return FinanceProblems.CustodyIsBusy();
            }
        }

        // The destination: an existing account, or one opened now under the source.
        CustodyAccount? destinationAccount = null;
        if (destination!.Kind == TransferEndpointKind.Custody)
        {
            destinationAccount = await ResolveDestinationAsync(db, ledgers, users, destination, sourceAccount, caller, clock.UtcNow, errors, cancellationToken);
            if (errors.HasErrors)
            {
                return FinanceProblems.Validation(errors);
            }

            if (destinationAccount!.Status == CustodyAccountStatus.Closed)
            {
                return FinanceProblems.AccountClosed();
            }

            if (sourceAccount is not null && sourceAccount.Id == destinationAccount.Id)
            {
                return FinanceProblems.SourceIsDestination();
            }

            if (await RecipientProblemAsync(destinationAccount, sourceAccount, caller, users, cancellationToken) is { } refused)
            {
                return refused;
            }
        }

        // S13: the project a transfer is for is context, never the custody's own: a legacy project custody names it, or
        // the sender names one with a person's custody (destination.referenceId). Payroll allocations and reports read it.
        var namedProject = destinationAccount is { Kind: CustodyAccountKinds.EngineerProject } ? destinationAccount.ReferenceId
            : destinationAccount is not null && CustodyAccountKinds.IsPersonal(destinationAccount.Kind)
              && destination.AccountKind is CustodyAccountKinds.EngineerProject or CustodyAccountKinds.Employee ? destination.ReferenceId
            : sourceAccount is { Kind: CustodyAccountKinds.EngineerProject } ? sourceAccount.ReferenceId : null;
        if (namedProject is { } named && destinationAccount is not { Kind: CustodyAccountKinds.EngineerProject } && sourceAccount is not { Kind: CustodyAccountKinds.EngineerProject }
            && !(await projects.FindAsync([named], cancellationToken)).ContainsKey(named))
        {
            errors.Add("destination.referenceId", "The project was not found.");
            return FinanceProblems.Validation(errors);
        }

        // A return goes up: to the parent, the treasury, or any account a reviewer names.
        if (purpose == PaymentPurposes.CustodyReturn && source.Kind == TransferEndpointKind.Treasury)
        {
            errors.Add("purpose", "A return comes out of a custody, never out of the treasury.");
            return FinanceProblems.Validation(errors);
        }

        // Payroll: the batch must be open; a distribution out of its account is checked against its allocation and entitlement.
        var batchId = request.PayrollBatchId;
        if (batchId is { } wantedBatch)
        {
            var batch = await db.PayrollBatches.AsNoTracking().Include(candidate => candidate.Allocations).SingleOrDefaultAsync(candidate => candidate.Id == wantedBatch, cancellationToken);
            if (batch is null)
            {
                errors.Add("payrollBatchId", "The payroll batch was not found.");
                return FinanceProblems.Validation(errors);
            }

            if (batch.Status == PayrollBatchStatus.Closed)
            {
                return FinanceProblems.ClosedBatch();
            }

            // A distribution to a person's custody names the project it pays (S13), so its allocation is still checked.
            if (sourceAccount?.Id == batch.AccountId && destinationAccount is not null
                && (destinationAccount.Kind == CustodyAccountKinds.EngineerProject || CustodyAccountKinds.IsPersonal(destinationAccount.Kind)))
            {
                if (namedProject is null)
                {
                    errors.Add("destination.referenceId", "A payroll distribution names the project it pays.");
                    return FinanceProblems.Validation(errors);
                }

                var check = await batches.CheckDistributionAsync(batch, namedProject.Value, amount!.Value, null, cancellationToken);
                if (check is { } problem)
                {
                    return problem;
                }
            }
        }

        // The treasury is the money the Executive puts in. An Executive hands it to anyone; anyone else only asks for it
        // into a custody they answer for themselves (their own funding, still approved by an Executive) and hands cash
        // on from there.
        if (source.Kind == TransferEndpointKind.Treasury && !caller.IsExecutive
            && !(destinationAccount is not null && await ledgers.IsAccountableAsync(destinationAccount, caller.UserId, cancellationToken)))
        {
            return FinanceProblems.TreasuryExecutiveOnly();
        }

        if (await workflow.ShortOnSourceAsync(source.Treasury, sourceAccount, amount!.Value, 0, cancellationToken) is { } shortfall)
        {
            return shortfall;
        }

        var now = clock.UtcNow;
        var transfer = new CustodyTransfer
        {
            SourceKind = source.Kind,
            SourceTreasuryAccount = source.Treasury,
            SourceAccountId = sourceAccount?.Id,
            DestinationKind = destination.Kind,
            DestinationTreasuryAccount = destination.Treasury,
            DestinationAccountId = destinationAccount?.Id,
            Amount = amount!.Value,
            Purpose = purpose,
            PayrollBatchId = batchId,
            ProjectId = namedProject,
            Reference = reference,
            Notes = notes,
            EvidenceDocumentId = request.EvidenceDocumentId,
            EvidenceReference = evidence,
            RequestedAt = now,
            RequestedBy = caller.UserId,
            IdempotencyKey = idempotencyKey,
        };
        transfer.Events.Add(new CustodyTransferEvent { Action = "Request", FromStatus = null, ToStatus = CustodyTransferStatus.Requested, ActorUserId = caller.UserId, At = now, Note = notes });
        db.CustodyTransfers.Add(transfer);

        // An Executive's own transfer needs no Executive's decision (owner, 2026-10-30): it is approved as it is made and
        // the cash is paid out at once through the usual disbursement (balances, ledger, the recipient's alert to confirm
        // receipt). Decided on the server only: the token says Executive, payments Approve, and the database confirms an
        // active Executive on a live session. Anyone else's transfer waits for an Executive, as before.
        var executiveDecides = caller.IsExecutive && caller.Can(FinancePermissions.Payments, PermissionAction.Approve)
            && caller.SessionId is { } session && await executives.IsActiveExecutiveAsync(caller.UserId, session, cancellationToken);

        // S14 (owner, 2026-12-09): cash from a person's own custody to another person's custody posts at once: approved,
        // paid out and received in this transaction, so the sender is debited and the recipient credited once, or nothing
        // moves. Never more than the sender's available cash, whatever the balance policy. Treasury cash (paid out at once
        // by an Executive, confirmed in hand by the recipient), a top-up, a payroll distribution, a vehicle, an office and
        // a funding request keep their own steps.
        var atOnce = destinationAccount is not null && PersonCustody.Kinds.Contains(destinationAccount.Kind) && batchId is null && topUpOf is null
            && sourceAccount is not null && PersonCustody.Kinds.Contains(sourceAccount.Kind) && await ledgers.IsAccountableAsync(sourceAccount, caller.UserId, cancellationToken);
        if (atOnce && sourceAccount is not null && (await ledgers.FiguresAsync(sourceAccount, cancellationToken)).Available is var available && available < transfer.Amount)
        {
            await transaction.RollbackAsync(cancellationToken);
            return FinanceProblems.NotEnoughCustody(available, transfer.Amount);
        }

        if (executiveDecides || atOnce)
        {
            transfer.Approve(caller.UserId, now, executiveDecides ? null : PostedAtOnceNote);
        }
        else
        {
            // The Executives who decide hear of it; never the requester.
            var approvers = await users.ListActiveAsync([AccessRoles.Executive], cancellationToken);
            db.CustodyTransferAlerts.AddRange(approvers.Where(user => user.Id != caller.UserId).Select(user => new CustodyTransferAlert
            {
                Transfer = transfer, RecipientUserId = user.Id, Stage = "Requested", CreatedAt = now,
            }));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, CustodyTransferConfiguration.IdempotencyKeyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var first = await db.CustodyTransfers.AsNoTracking().Include(candidate => candidate.Events).SingleAsync(candidate => candidate.IdempotencyKey == idempotencyKey, cancellationToken);
            return first.RequestedBy == caller.UserId ? TypedResults.Ok(await workflow.ViewAsync(first, caller, cancellationToken)) : FinanceProblems.KeyUsedElsewhere();
        }

        if (atOnce)
        {
            var paid = await workflow.DisburseAsync(transfer, sourceAccount, destinationAccount, caller, clock.Today, transfer.Reference, cancellationToken);
            if (paid.Problem is { } notPaid)
            {
                await transaction.RollbackAsync(cancellationToken);
                return notPaid;
            }

            await db.SaveChangesAsync(cancellationToken);
            var credited = await workflow.ReceiveOnSendersWordAsync(transfer, destinationAccount!, caller, clock.Today, cancellationToken);
            if (credited.Problem is { } notCredited)
            {
                await transaction.RollbackAsync(cancellationToken);
                return notCredited;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            log.TransferRequested(caller.UserId, transfer.Id, transfer.Purpose);
            return TypedResults.Created($"/api/custody-transfers/{transfer.Id}", await workflow.ViewAsync(transfer, caller, cancellationToken));
        }

        // Paid out by the Executive now when the cash is theirs to hand out (the treasury, or a custody they may operate),
        // in this transaction: a refusal (the source short, a closed period) rolls the whole transfer back. Cash in
        // someone else's custody stays Approved for its holder to pay out, as for any approved transfer.
        if (executiveDecides && (transfer.SourceKind == TransferEndpointKind.Treasury || (sourceAccount is not null && CustodyAccountViews.MayOperate(caller, sourceAccount))))
        {
            var paidOut = await workflow.DisburseAsync(transfer, sourceAccount, destinationAccount, caller, clock.Today, transfer.Reference, cancellationToken);
            if (paidOut.Problem is { } refused)
            {
                await transaction.RollbackAsync(cancellationToken);
                return refused;
            }

            await db.SaveChangesAsync(cancellationToken);

            // Into the Executive's own custody (S12): the cash is already in their hands, so it is received now, in the
            // same transaction, through the usual receipt (the destination's TransferIn movement). No confirm-to-self step.
            if (destinationAccount is { Kind: CustodyAccountKinds.Executive } && destinationAccount.HolderUserId == caller.UserId)
            {
                var received = await workflow.ReceiveAsync(transfer, destinationAccount, caller, clock.Today, null, cancellationToken);
                if (received.Problem is { } notReceived)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return notReceived;
                }

                await db.SaveChangesAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        log.TransferRequested(caller.UserId, transfer.Id, transfer.Purpose);
        return TypedResults.Created($"/api/custody-transfers/{transfer.Id}", await workflow.ViewAsync(transfer, caller, cancellationToken));
    }

    /// <summary>
    /// Who cash may go to (S12). An Executive custody only while its holder is an active Executive. Anyone who is
    /// neither an Executive nor a custody reviewer sends only to their own custody, to an active person's custody of an
    /// eligible kind (an Executive's, an employee's, an accountant's or an office custody) or to a vehicle; never into a
    /// payroll batch, which a reviewer funds (a return up to the account that funded the source stays allowed). Checked on
    /// the server whatever the screen offered.
    /// </summary>
    private static async Task<ProblemHttpResult?> RecipientProblemAsync(
        CustodyAccount destination, CustodyAccount? source, FinanceCaller caller, IUserDirectory users, CancellationToken cancellationToken)
    {
        var holder = destination.HolderUserId is { } holderId ? (await users.FindAsync([holderId], cancellationToken)).GetValueOrDefault(holderId) : null;
        if (destination.Kind == CustodyAccountKinds.Executive && holder is not { IsActive: true, RoleCode: AccessRoles.Executive })
        {
            return FinanceProblems.ExecutiveCustodyInactive();
        }

        // S14: a disabled person's own custody receives nothing new, whoever sends (their history and balance stay).
        if (CustodyAccountKinds.IsPersonal(destination.Kind) && holder is not { IsActive: true })
        {
            return FinanceProblems.EmployeeInactive(holder?.EmployeeCode ?? destination.Number);
        }

        if (caller.IsExecutive || caller.ReviewsCustody || destination.HolderUserId == caller.UserId || destination.Id == source?.ParentAccountId)
        {
            return null;
        }

        var eligible = destination.Kind == CustodyAccountKinds.Vehicle
            || (CustodyFundingEndpoints.EligibleKinds.Contains(destination.Kind) && holder is { IsActive: true });
        return eligible ? null : FinanceProblems.RecipientNotAllowed();
    }

    private static async Task<CustodyAccount?> ResolveDestinationAsync(
        FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, TransferEnd destination, CustodyAccount? sourceAccount, FinanceCaller caller,
        DateTime now, ValidationErrors errors, CancellationToken cancellationToken)
    {
        if (destination.AccountId is { } accountId)
        {
            var existing = await db.CustodyAccounts.SingleOrDefaultAsync(account => account.Id == accountId, cancellationToken);
            if (existing is null)
            {
                errors.Add("destination.accountId", "The destination custody account was not found.");
            }

            return existing;
        }

        var kind = destination.AccountKind!;
        var referenceId = destination.ReferenceId;

        // S13: custody belongs to the person. A project custody asked for (an older app) is the holder's own custody:
        // their Executive custody for an Executive, their Employee custody for anyone else; never one per project.
        if (kind is CustodyAccountKinds.EngineerProject or CustodyAccountKinds.Employee && destination.HolderUserId is { } personId)
        {
            var person = (await users.FindAsync([personId], cancellationToken)).GetValueOrDefault(personId);
            kind = person is { RoleCode: AccessRoles.Executive } ? CustodyAccountKinds.Executive : CustodyAccountKinds.Employee;
            referenceId = null;
        }

        var found = await db.CustodyAccounts.SingleOrDefaultAsync(
            account => account.Kind == kind && account.HolderUserId == destination.HolderUserId && account.ReferenceId == referenceId && account.Status == CustodyAccountStatus.Active,
            cancellationToken);
        if (found is not null)
        {
            return found;
        }

        // An Executive opens their own custody (S12); it is never opened on the way.
        if (kind is not (CustodyAccountKinds.Employee or CustodyAccountKinds.Vehicle or CustodyAccountKinds.Accountant or CustodyAccountKinds.Office))
        {
            errors.Add("destination.accountKind", "Only an employee's custody, a vehicle custody, an office custody or an accountant's custody can be opened on the way.");
            return null;
        }

        if (kind == CustodyAccountKinds.Accountant && !caller.ReviewsCustody)
        {
            errors.Add("destination.accountKind", "An accountant's custody is opened by a custody reviewer first.");
            return null;
        }

        var opened = await CustodyAccountOpening.PrepareAsync(
            db, ledgers, users, kind, destination.HolderUserId, referenceId, sourceAccount?.Id, null, null, null, caller.UserId, now, errors, cancellationToken);
        if (opened is null)
        {
            return null;
        }

        db.CustodyAccounts.Add(opened);
        await db.SaveChangesAsync(cancellationToken);
        return opened;
    }

    internal static Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> ApproveAsync(
        int transferId, DecisionRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, CancellationToken cancellationToken) =>
        DecideAsync(transferId, body.Note, body.RowVersion, httpContext, workflow, noteRequired: false, "Approve",
            (transfer, source, _, caller, note, token) => workflow.ApproveAsync(transfer, source, caller, note, token), cancellationToken);

    internal static Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int transferId, DecisionRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, CancellationToken cancellationToken) =>
        DecideAsync(transferId, body.Note, body.RowVersion, httpContext, workflow, noteRequired: true, "Reject",
            (transfer, _, _, caller, note, _) => Task.FromResult(workflow.Reject(transfer, caller, note!)), cancellationToken);

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> DisburseAsync(
        int transferId, MoveRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, IPermissionCheck permissions, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var on = Date(body.On, clock, errors, "on");
        var reference = Input.OptionalText(body.Reference, CustodyTransferConfiguration.ReferenceMaxLength, errors, "reference", "The reference");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        // Money leaves: whoever does it must still hold their permission in the database. The holder hands out with
        // custody View or Create (decision P5), the same two the endpoint accepts.
        if (!await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.View, cancellationToken)
            && !await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.Create, cancellationToken))
        {
            return FinanceProblems.Revoked();
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Disburse", null,
            (transfer, source, destination, token) => workflow.DisburseAsync(transfer, source, destination, caller, on!.Value, reference, token), cancellationToken);
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> ReceiveAsync(
        int transferId, MoveRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, IPermissionCheck permissions, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var on = Date(body.On, clock, errors, "on");
        var note = Input.OptionalText(body.Note, CustodyTransferConfiguration.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        // The holder confirms with custody View or Create (decision P5): the same two the endpoint accepts.
        if (!await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.View, cancellationToken)
            && !await caller.StillHoldsAsync(permissions, FinancePermissions.Custody, PermissionAction.Create, cancellationToken))
        {
            return FinanceProblems.Revoked();
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Receive", null,
            (transfer, _, destination, token) => workflow.ReceiveAsync(transfer, destination, caller, on!.Value, note, token), cancellationToken);
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> CancelAsync(
        int transferId, ReasonRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(body.Reason, CustodyTransferConfiguration.NoteMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Cancel", null,
            (transfer, _, _, _) => Task.FromResult(workflow.Cancel(transfer, caller, reason!)), cancellationToken);
    }

    internal static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> ReverseAsync(
        int transferId, ReasonRequest body, HttpContext httpContext, CustodyTransferWorkflow workflow, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(body.Reason, CustodyTransferConfiguration.NoteMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(body.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, "Reverse", (FinancePermissions.Custody, PermissionAction.Approve),
            (transfer, source, destination, token) => workflow.ReverseAsync(transfer, source, destination, caller, reason!, token), cancellationToken);
    }

    private static async Task<Results<Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        int transferId,
        string? noteText,
        string? rowVersionText,
        HttpContext httpContext,
        CustodyTransferWorkflow workflow,
        bool noteRequired,
        string actionName,
        Func<CustodyTransfer, CustodyAccount?, CustodyAccount?, FinanceCaller, string?, CancellationToken, Task<TransferOutcome>> step,
        CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = noteRequired
            ? Input.RequiredText(noteText, CustodyTransferConfiguration.NoteMaxLength, errors, "note", "The note")
            : Input.OptionalText(noteText, CustodyTransferConfiguration.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(rowVersionText, errors);
        if (errors.HasErrors)
        {
            return FinanceProblems.Validation(errors);
        }

        return await workflow.RunAsync(transferId, rowVersion!, caller, actionName, (FinancePermissions.Payments, PermissionAction.Approve),
            (transfer, source, destination, token) => step(transfer, source, destination, caller, note, token), cancellationToken);
    }

    /// <summary>The business date of a step: today when not given, never in the future.</summary>
    private static DateOnly? Date(string? value, CompanyClock clock, ValidationErrors errors, string field)
    {
        var date = Input.OptionalDate(value, errors, field, "The date") ?? clock.Today;
        if (date > clock.Today)
        {
            errors.Add(field, "The date can't be in the future.");
        }

        return date;
    }

    /// <summary>One end of a transfer after validation.</summary>
    internal sealed record TransferEnd(TransferEndpointKind Kind, LedgerAccount? Treasury, int? AccountId, string? AccountKind, int? HolderUserId, int? ReferenceId)
    {
        public static TransferEnd? Parse(EndpointRequest? request, string field, ValidationErrors errors)
        {
            if (request is null)
            {
                errors.Add(field, $"{field} is required.");
                return null;
            }

            var kind = Input.OptionalName<TransferEndpointKind>(request.Kind, errors, $"{field}.kind");
            if (kind is null)
            {
                if (!errors.Has($"{field}.kind"))
                {
                    errors.Add($"{field}.kind", $"{field}.kind is required (Treasury or Custody).");
                }

                return null;
            }

            if (kind == TransferEndpointKind.Treasury)
            {
                var treasury = Input.OptionalName<LedgerAccount>(request.TreasuryAccount, errors, $"{field}.treasuryAccount");
                if (treasury is null or LedgerAccount.Custody)
                {
                    errors.Add($"{field}.treasuryAccount", $"{field}.treasuryAccount must be Bank or Cash.");
                    return null;
                }

                return new TransferEnd(kind.Value, treasury, null, null, null, null);
            }

            if (request.AccountId is { } accountId)
            {
                if (accountId < 1)
                {
                    errors.Add($"{field}.accountId", $"{field}.accountId must be an account id.");
                    return null;
                }

                return new TransferEnd(kind.Value, null, accountId, null, null, null);
            }

            var accountKind = Input.Clean(request.AccountKind);
            if (accountKind is null || !CustodyAccountKinds.All.Contains(accountKind))
            {
                errors.Add($"{field}.accountKind", $"Give {field}.accountId, or {field}.accountKind with holderUserId and referenceId.");
                return null;
            }

            if (request.HolderUserId is < 1 || request.ReferenceId is < 1)
            {
                errors.Add($"{field}.holderUserId", "holderUserId and referenceId must be ids.");
                return null;
            }

            return new TransferEnd(kind.Value, null, null, accountKind, request.HolderUserId, request.ReferenceId);
        }
    }
}
