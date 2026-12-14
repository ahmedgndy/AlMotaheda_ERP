using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Data.Configurations;
using AlMotaheda.Modules.Subcontractors.Features.Accounts;
using AlMotaheda.Modules.Subcontractors.Features.Review;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Payments;

/// <summary>How much a payment request may still ask for, with no database access.</summary>
internal static class SubPaymentRequestRules
{
    /// <summary>
    /// What is owed on approved work now (<c>dueNow</c>: approved work − retention − paid) minus what is already asked
    /// for (open Finance requests) and minus cash paid from a custody that waits for review. Never below zero.
    /// </summary>
    public static decimal Requestable(decimal dueNow, decimal reserved, decimal pendingCash) => Math.Max(0, dueNow - reserved - pendingCash);

    public static bool Fits(decimal requestable, decimal amount) => amount <= requestable;
}

/// <summary>Where the money of a subcontractor payment request comes from.</summary>
internal enum PaymentFunding
{
    /// <summary>The company's bank or cash: a Finance payment request that the Executive decides.</summary>
    Company,

    /// <summary>Cash the site engineer already paid out of their project custody: a custody reviewer confirms it.</summary>
    Custody,
}

internal sealed record CashPaymentView(
    int Id,
    int ContractId,
    int ProjectId,
    int HolderUserId,
    decimal? Amount,
    DateOnly PaidOn,
    string? Reference,
    string? Notes,
    string Status,
    DateTime RecordedAt,
    SubPersonRef RecordedBy,
    DateTime? ReviewedAt,
    SubPersonRef? ReviewedBy,
    string? ReviewNote,
    int? PaymentId,
    string RowVersion)
{
    public static CashPaymentView From(SubCashPayment row, IReadOnlyDictionary<int, UserSummary> people, bool seesAmount) => new(
        row.Id, row.ContractId, row.ProjectId, row.HolderUserId, seesAmount ? row.Amount : null, row.PaidOn, row.Reference, row.Notes,
        row.Status.ToString(), row.RecordedAt, SubPersonRef.From(row.RecordedBy, people), row.ReviewedAt, SubPersonRef.From(row.ReviewedBy, people),
        row.ReviewNote, row.PaymentId, RowVersions.Format(row.RowVersion));
}

/// <summary>The answer of a payment request: the Finance request (Company) or the cash payment waiting for review (Custody).</summary>
/// <param name="Figures">The account after this request: paid (only money that left), pending (this request until it is
/// paid) and what may still be paid. <c>null</c> on a repeat.</param>
internal sealed record PaymentRequestResult(string Funding, PaymentRequestRef? FinanceRequest, CashPaymentView? CashPayment, PayableFigures? Figures = null);

/// <summary>
/// What an account owes and may be paid now (<see cref="ContractAccount"/> plus what is on its way).
/// </summary>
/// <param name="PaidTotal">Payments not voided: money that has left. A request not paid yet is never in it.</param>
/// <param name="OutstandingWork">Approved work not settled by a payment: executed − applied.</param>
/// <param name="PendingPayments">Held by payment requests not paid yet and custody cash waiting for review.</param>
/// <param name="PayableNow">What a new payment may be: dueNow − pending, never below zero.</param>
internal sealed record PayableFigures(
    decimal Executed, decimal PaidTotal, decimal OutstandingWork, decimal RetentionHeld, decimal DueNow, decimal PendingPayments, decimal PayableNow)
{
    public static PayableFigures Of(ContractAccount account, decimal pending) => new(
        account.Executed, account.PaidTotal, account.OutstandingWork, account.RetentionHeld, account.DueNow, pending,
        SubPaymentRequestRules.Requestable(account.DueNow, pending, 0));
}

/// <summary>
/// <c>POST /api/projects/{pid}/subcontracts/{cid}/payment-requests</c>: the site engineer asks to pay a subcontractor
/// for approved work (17-engineer-workspace.md). Needs subcontractors Create on a signed contract; never more than
/// what is owed now (409 <c>exceeds_outstanding</c>; no advance through this path, decision E5); idempotent by
/// <c>idempotencyKey</c>.
/// <list type="bullet">
///   <item><c>Company</c>: a Finance payment request (Submitted). The Executive decides; Finance never lets the requester
///   decide their own request. The payment is written when the money leaves (<c>SubcontractPaymentSource</c>).</item>
///   <item><c>Custody</c>: cash the caller already paid from their own custody on this project. The custody outflow is
///   held at once (it lowers the balance); a custody reviewer confirms (the payment is written and the outflow posted,
///   once) or rejects (the outflow is released).</item>
/// </list>
/// </summary>
internal static class SubPaymentRequests
{
    internal sealed record Request(
        string? Funding, string? PaymentDate, decimal? Amount, string? Method, string? Reference, string? Notes, string? IdempotencyKey,
        IReadOnlyList<WorkPickRequest>? Allocations = null);

    internal sealed record ReviewRequest(string? Note, string? RowVersion);

    internal sealed record ListResponse(IReadOnlyList<CashPaymentView> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/projects/{projectId:int}/subcontracts/{contractId:int}/payment-requests", RequestAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.Create)
            .WithName("RequestSubcontractPayment")
            .WithSummary("Ask to pay a subcontractor for approved work, from the company (Finance request) or from your custody (cash already paid); never above what is owed");

        api.MapGet("/projects/{projectId:int}/subcontract-cash-payments", ListAsync)
            .RequireAnyPermission((SubPermissions.Module, PermissionAction.View), (SubPermissions.Custody, PermissionAction.Approve))
            .WithName("ListSubcontractCashPayments")
            .WithSummary("Cash paid to subcontractors from custodies on a project (custody Approve: all; otherwise your own), newest first");

        api.MapPost("/projects/{projectId:int}/subcontract-cash-payments/{cashPaymentId:int}/confirm", ConfirmAsync)
            .RequirePermission(SubPermissions.Custody, PermissionAction.Approve)
            .WithName("ConfirmSubcontractCashPayment")
            .WithSummary("Confirm cash paid to a subcontractor from a custody (custody Approve; not the recorder or the holder): the payment is written and the custody outflow posted once");

        api.MapPost("/projects/{projectId:int}/subcontract-cash-payments/{cashPaymentId:int}/reject", RejectAsync)
            .RequirePermission(SubPermissions.Custody, PermissionAction.Approve)
            .WithName("RejectSubcontractCashPayment")
            .WithSummary("Reject cash paid to a subcontractor from a custody, with a note: the custody gets the amount back");
    }

    internal static async Task<Results<Created<PaymentRequestResult>, Ok<PaymentRequestResult>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        int projectId,
        int contractId,
        Request request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IProjectDirectory directory,
        IPaymentRequests requests,
        ICustodyLedger custody,
        IUserDirectory users,
        ContractGate gate,
        CompanyClock clock,
        SubcontractorsLog log,
        CancellationToken cancellationToken)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (!Input.TryParseName<PaymentFunding>(request.Funding, out var funding))
        {
            errors.Add("funding", $"funding must be one of: {string.Join(", ", Enum.GetNames<PaymentFunding>())}.");
        }

        var paymentDate = Input.RequiredDate(request.PaymentDate, errors, "paymentDate", "The payment date");
        if (paymentDate > clock.Today)
        {
            errors.Add("paymentDate", "The payment date can't be in the future.");
        }

        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var picks = WorkAllocations.Validate(request.Allocations, amount, errors);

        // Cash from a custody is cash; a company payment names how the company pays.
        var method = SubPaymentMethod.Cash;
        if (!errors.Has("funding") && funding == PaymentFunding.Company && !Input.TryParseName(request.Method, out method))
        {
            errors.Add("method", $"method must be one of: {string.Join(", ", Enum.GetNames<SubPaymentMethod>())}.");
        }

        var reference = Input.OptionalText(request.Reference, SubCashPaymentConfiguration.ReferenceMaxLength, errors, "reference", "The reference");
        var notes = Input.OptionalText(request.Notes, SubCashPaymentConfiguration.NotesMaxLength, errors, "notes", "Notes");
        if (!Guid.TryParse(Input.Clean(request.IdempotencyKey), out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this request.");
        }

        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return SubcontractorsProblems.CompletedProject();
        }

        var contract = await db.SubContracts.AsNoTracking()
            .Where(candidate => candidate.Id == contractId && candidate.ProjectId == projectId)
            .Select(candidate => new { candidate.SubcontractorId, candidate.Review })
            .SingleOrDefaultAsync(cancellationToken);
        if (contract is null)
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        if (!ContractReviews.IsSigned(contract.Review))
        {
            return SubcontractorsProblems.ContractNotApproved();
        }

        var sent = new RecordSubPayment.PaymentContent(paymentDate!.Value, amount!.Value, method, SubPaymentPurpose.Progress);
        if (funding == PaymentFunding.Custody && !await custody.CanHoldAsync(projectId, caller.UserId, cancellationToken))
        {
            return ApiProblem.ForbiddenResult("Cash can come only from your own custody on a project you are a member of.");
        }

        // A retried request answers with what the first one made.
        if (await RepeatAsync(db, requests, users, projectId, contractId, funding, idempotencyKey, sent, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return SubcontractorsProblems.TryAgainLater();
        }

        if (await RepeatAsync(db, requests, users, projectId, contractId, funding, idempotencyKey, sent, cancellationToken) is { } committed)
        {
            return committed;
        }

        var shared = SharedTransaction.Of(db);
        var figures = await FiguresAsync(db, requests, projectId, contractId, null, shared, cancellationToken);
        if (!SubPaymentRequestRules.Fits(figures.PayableNow, amount.Value))
        {
            return SubcontractorsProblems.OverOutstanding(figures.PayableNow, figures.PendingPayments);
        }

        if (picks is not null && await WorkAllocations.CheckAsync(db, contractId, picks, cancellationToken) is { } notPayable)
        {
            return notPayable;
        }

        if (funding == PaymentFunding.Company)
        {
            PaymentRequestRef created;
            try
            {
                created = await requests.SubmitAsync(
                    new NewPaymentRequest(
                        PaymentSourceTypes.SubcontractPayment, PayeeTypes.Subcontractor, contract.SubcontractorId, projectId, PaymentPurposes.SubcontractWork,
                        amount.Value, method.ToString(), paymentDate.Value, reference, notes, idempotencyKey, caller.UserId,
                        [new PaymentLine(PaidRecordTypes.SubContract, contractId, projectId, amount.Value)],
                        SubcontractPayload.Of(SubPaymentPurpose.Progress, picks)),
                    shared,
                    cancellationToken);
            }
            catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, PaymentRequestIndexes.IdempotencyKey))
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await RepeatAsync(db, requests, users, projectId, contractId, funding, idempotencyKey, sent, cancellationToken)
                    ?? SubcontractorsProblems.KeyUsedElsewhere();
            }

            await transaction.CommitAsync(cancellationToken);
            log.PaymentRequested(caller.UserId, projectId, contractId, created.Id);
            var after = await ReadFiguresAsync(db, requests, projectId, contractId, cancellationToken);
            return TypedResults.Created($"/api/payment-requests/{created.Id}", new PaymentRequestResult(nameof(PaymentFunding.Company), created, null, after));
        }

        var now = clock.UtcNow;
        var cash = new SubCashPayment
        {
            ContractId = contractId,
            ProjectId = projectId,
            HolderUserId = caller.UserId,
            Amount = amount.Value,
            PaidOn = paymentDate.Value,
            Reference = reference,
            Notes = notes,
            IdempotencyKey = idempotencyKey,
            Allocations = WorkAllocations.ToJson(picks),
            RecordedAt = now,
            RecordedBy = caller.UserId,
        };
        db.SubCashPayments.Add(cash);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            var recipients = await SubcontractAlerts.RecipientsAsync(directory, users, projectId, caller.UserId, withAccountants: true, cancellationToken);
            await SubcontractAlerts.AddAsync(db, projectId, contractId, cash.Id, SubcontractAlertStages.CashPaymentRecorded, recipients, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            // The cash is already out of the custody: held (Pending) until a reviewer confirms or rejects it.
            await custody.HoldAsync(
                new CustodyOutflow(projectId, caller.UserId, cash.Amount, cash.PaidOn, CustodySourceTypes.SubcontractCashPayment, cash.Id,
                    nameof(SubPaymentMethod.Cash), reference, caller.UserId),
                shared,
                cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, SubCashPaymentConfiguration.IdempotencyKeyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await RepeatAsync(db, requests, users, projectId, contractId, funding, idempotencyKey, sent, cancellationToken)
                ?? SubcontractorsProblems.KeyUsedElsewhere();
        }
        catch (CustodyRefusedException refused)
        {
            await transaction.RollbackAsync(cancellationToken);
            return refused.Code == CustodyRefusedException.Busy
                ? SubcontractorsProblems.TryAgainLater()
                : SubcontractorsProblems.Conflict(refused.Code, refused.Message);
        }

        await transaction.CommitAsync(cancellationToken);
        log.CashPaymentRecorded(caller.UserId, projectId, contractId, cash.Id, caller.UserId);

        var people = await users.FindAsync([caller.UserId], cancellationToken);
        var afterCash = await ReadFiguresAsync(db, requests, projectId, contractId, cancellationToken);
        return TypedResults.Created(
            $"/api/projects/{projectId}/subcontract-cash-payments",
            new PaymentRequestResult(nameof(PaymentFunding.Custody), null, CashPaymentView.From(cash, people, seesAmount: true), afterCash));
    }

    internal static async Task<Results<Ok<ListResponse>, ProblemHttpResult>> ListAsync(
        int projectId,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        CancellationToken cancellationToken,
        string? status = null)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        var reviewer = httpContext.User.HasPermission(SubPermissions.Custody, PermissionAction.Approve);
        var query = db.SubCashPayments.AsNoTracking().Where(payment => payment.ProjectId == projectId);
        if (!reviewer)
        {
            // Someone who is not a custody reviewer sees only the cash they recorded or paid.
            query = query.Where(payment => payment.RecordedBy == caller.UserId || payment.HolderUserId == caller.UserId);
        }

        if (Input.Clean(status) is not null && Input.TryParseName<CashPaymentStatus>(status, out var wanted))
        {
            query = query.Where(payment => payment.Status == wanted);
        }

        var rows = await query.OrderByDescending(payment => payment.RecordedAt).ThenByDescending(payment => payment.Id).Take(200).ToListAsync(cancellationToken);
        var people = await users.FindAsync(rows.SelectMany(row => new[] { (int?)row.RecordedBy, row.ReviewedBy }).OfType<int>().Distinct().ToList(), cancellationToken);

        // The amount is the holder's own cash; a reviewer or someone with See money sees every amount.
        return TypedResults.Ok(new ListResponse(rows
            .Select(row => CashPaymentView.From(row, people, reviewer || caller.SeesMoney || row.HolderUserId == caller.UserId || row.RecordedBy == caller.UserId))
            .ToList()));
    }

    internal static Task<Results<Ok<CashPaymentView>, ValidationProblem, ProblemHttpResult>> ConfirmAsync(
        int projectId, int cashPaymentId, ReviewRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        IPaymentRequests requests, ICustodyLedger custody, IUserDirectory users, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(CashPaymentStatus.Confirmed, projectId, cashPaymentId, request, httpContext, db, access, requests, custody, users, clock, log, cancellationToken);

    internal static Task<Results<Ok<CashPaymentView>, ValidationProblem, ProblemHttpResult>> RejectAsync(
        int projectId, int cashPaymentId, ReviewRequest request, HttpContext httpContext, SubcontractorsDbContext db, IProjectAccess access,
        IPaymentRequests requests, ICustodyLedger custody, IUserDirectory users, CompanyClock clock, SubcontractorsLog log, CancellationToken cancellationToken) =>
        DecideAsync(CashPaymentStatus.Rejected, projectId, cashPaymentId, request, httpContext, db, access, requests, custody, users, clock, log, cancellationToken);

    /// <summary>
    /// Confirm or reject cash paid from a custody: custody Approve, never the recorder nor the holder (decision E7),
    /// only while pending, under the project's lock. A confirmation checks the outstanding amount again (work may have
    /// been paid since), writes the payment, settles the oldest approved work and posts the custody outflow, once.
    /// </summary>
    private static async Task<Results<Ok<CashPaymentView>, ValidationProblem, ProblemHttpResult>> DecideAsync(
        CashPaymentStatus outcome,
        int projectId,
        int cashPaymentId,
        ReviewRequest request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IPaymentRequests requests,
        ICustodyLedger custody,
        IUserDirectory users,
        CompanyClock clock,
        SubcontractorsLog log,
        CancellationToken cancellationToken)
    {
        if (SubCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == CashPaymentStatus.Confirmed
            ? Input.OptionalText(request.Note, SubCashPaymentConfiguration.NotesMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, SubCashPaymentConfiguration.NotesMaxLength, errors, "note", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return SubcontractorsProblems.TryAgainLater();
        }

        var cash = await db.SubCashPayments.SingleOrDefaultAsync(candidate => candidate.Id == cashPaymentId && candidate.ProjectId == projectId, cancellationToken);
        if (cash is null)
        {
            return SubcontractorsProblems.CashPaymentNotFound();
        }

        if (cash.RecordedBy == caller.UserId || cash.HolderUserId == caller.UserId)
        {
            log.ActionRefused(caller.UserId, $"CashPayment{outcome}", "the recorder or the holder");
            return SubcontractorsProblems.ReviewerIsRecorder();
        }

        if (cash.Status != CashPaymentStatus.Pending)
        {
            return SubcontractorsProblems.WrongStatus("Only a pending cash payment can be confirmed or rejected.");
        }

        var now = clock.UtcNow;
        var shared = SharedTransaction.Of(db);
        db.Entry(cash).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        try
        {
            if (outcome == CashPaymentStatus.Confirmed)
            {
                var requestable = await RequestableAsync(db, requests, projectId, cash.ContractId, cash.Id, shared, cancellationToken);
                if (!SubPaymentRequestRules.Fits(requestable, cash.Amount))
                {
                    return SubcontractorsProblems.OverOutstanding(requestable);
                }

                var payment = new SubPayment
                {
                    ContractId = cash.ContractId,
                    PaymentDate = cash.PaidOn,
                    Amount = cash.Amount,
                    Method = SubPaymentMethod.Cash,
                    Purpose = SubPaymentPurpose.Progress,
                    Reference = cash.Reference ?? $"SCP-{cash.Id}",
                    Notes = cash.Notes,
                    IdempotencyKey = Guid.NewGuid(),
                    CreatedAt = now,
                    CreatedBy = cash.RecordedBy,
                };
                db.SubPayments.Add(payment);
                await db.SaveChangesAsync(cancellationToken);
                // The work the payer chose first; any rest oldest first, as before.
                if (WorkAllocations.FromJson(cash.Allocations) is { } chosen)
                {
                    await WorkAllocations.ApplyAsync(db, payment, chosen, now, cancellationToken);
                    await db.SaveChangesAsync(cancellationToken);
                }

                await ContractSettlement.ApplyAsync(db, cash.ContractId, now, cancellationToken);

                cash.PaymentId = payment.Id;
                cash.Review(CashPaymentStatus.Confirmed, caller.UserId, now, note);
                await db.SaveChangesAsync(cancellationToken);
                await custody.PostAsync(CustodySourceTypes.SubcontractCashPayment, cash.Id, shared, cancellationToken);
            }
            else
            {
                cash.Review(CashPaymentStatus.Rejected, caller.UserId, now, note);
                await db.SaveChangesAsync(cancellationToken);
                await custody.ReleaseAsync(CustodySourceTypes.SubcontractCashPayment, cash.Id, shared, cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (CustodyRefusedException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SubcontractorsProblems.TryAgainLater();
        }

        await transaction.CommitAsync(cancellationToken);
        log.CashPaymentReviewed(caller.UserId, projectId, cash.Id, outcome.ToString(), cash.PaymentId);

        var people = await users.FindAsync([cash.RecordedBy, caller.UserId], cancellationToken);
        return TypedResults.Ok(CashPaymentView.From(cash, people, seesAmount: true));
    }

    /// <summary>
    /// What may still be asked for on a contract, in the caller's transaction (Finance's reservations need it).
    /// <paramref name="exceptCashPaymentId"/> leaves out the cash payment being confirmed.
    /// </summary>
    internal static async Task<decimal> RequestableAsync(
        SubcontractorsDbContext db, IPaymentRequests requests, int projectId, int contractId, int? exceptCashPaymentId, SharedTransaction shared,
        CancellationToken cancellationToken) =>
        (await FiguresAsync(db, requests, projectId, contractId, exceptCashPaymentId, shared, cancellationToken)).PayableNow;

    /// <summary>
    /// The one calculation of what an account owes and may be paid now: the payment checks, the payment form (open
    /// work), the allocation preview and the answer of a payment all read it, so they can't disagree. In the caller's
    /// transaction (Finance's reservations need it; a read takes no lock).
    /// </summary>
    internal static async Task<PayableFigures> FiguresAsync(
        SubcontractorsDbContext db, IPaymentRequests requests, int projectId, int contractId, int? exceptCashPaymentId, SharedTransaction shared,
        CancellationToken cancellationToken)
    {
        // The project's contract terms are a handful of rows (decision G5); the one asked for is picked in memory.
        var terms = (await WorkQueries.Contracts(db, projectId).ToListAsync(cancellationToken)).Single(contract => contract.Id == contractId);
        var work = await WorkQueries.LoadWorkAsync(db, projectId, contractId, cancellationToken);
        var payments = await WorkQueries.Payments(db, projectId, contractId).ToListAsync(cancellationToken);
        var account = ContractAccount.Compute(terms, work, payments);

        var reserved = (await requests.ReservedAsync(PaidRecordTypes.SubContract, [contractId], shared, cancellationToken)).GetValueOrDefault(contractId);
        var pendingCash = await PendingCashAsync(db, contractId, exceptCashPaymentId, cancellationToken);

        return PayableFigures.Of(account, reserved + pendingCash);
    }

    /// <summary>
    /// Custody cash recorded on the contract and not yet reviewed: already in the subcontractor's hands, so every
    /// "what may still be paid" check counts it (the request, its payout and the cash form itself).
    /// </summary>
    internal static async Task<decimal> PendingCashAsync(SubcontractorsDbContext db, int contractId, int? exceptCashPaymentId, CancellationToken cancellationToken) =>
        await db.SubCashPayments
            .Where(payment => payment.ContractId == contractId && payment.Status == CashPaymentStatus.Pending && payment.Id != exceptCashPaymentId)
            .SumAsync(payment => (decimal?)payment.Amount, cancellationToken) ?? 0;

    /// <summary><see cref="FiguresAsync"/> for a read: Finance's reservations are read in a transaction shared with this module.</summary>
    internal static async Task<PayableFigures> ReadFiguresAsync(
        SubcontractorsDbContext db, IPaymentRequests requests, int projectId, int contractId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        return await FiguresAsync(db, requests, projectId, contractId, null, SharedTransaction.Of(db), cancellationToken);
    }

    private static async Task<Results<Created<PaymentRequestResult>, Ok<PaymentRequestResult>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        SubcontractorsDbContext db, IPaymentRequests requests, IUserDirectory users, int projectId, int contractId, PaymentFunding funding, Guid key,
        RecordSubPayment.PaymentContent sent, CancellationToken cancellationToken)
    {
        // A key belongs to one kind of request: the same key on the other kind is a different request.
        if (funding == PaymentFunding.Company
                ? await db.SubCashPayments.AnyAsync(payment => payment.IdempotencyKey == key, cancellationToken)
                : await requests.FindByKeyAsync(key, cancellationToken) is not null)
        {
            return SubcontractorsProblems.KeyUsedElsewhere();
        }

        if (funding == PaymentFunding.Company)
        {
            return await RecordSubPayment.FindRepeatAsync(requests, projectId, contractId, key, sent, cancellationToken) switch
            {
                null => null,
                { Result: Ok<PaymentRequestRef> ok } => TypedResults.Ok(new PaymentRequestResult(nameof(PaymentFunding.Company), ok.Value, null)),
                { Result: ProblemHttpResult problem } => problem,
                _ => SubcontractorsProblems.KeyUsedElsewhere(),
            };
        }

        var first = await db.SubCashPayments.AsNoTracking().SingleOrDefaultAsync(payment => payment.IdempotencyKey == key, cancellationToken);
        if (first is null)
        {
            return null;
        }

        if (first.ContractId != contractId || first.ProjectId != projectId || first.Amount != sent.Amount || first.PaidOn != sent.PaymentDate)
        {
            return SubcontractorsProblems.KeyUsedElsewhere();
        }

        var people = await users.FindAsync([first.RecordedBy], cancellationToken);
        return TypedResults.Ok(new PaymentRequestResult(nameof(PaymentFunding.Custody), null, CashPaymentView.From(first, people, seesAmount: true)));
    }
}
