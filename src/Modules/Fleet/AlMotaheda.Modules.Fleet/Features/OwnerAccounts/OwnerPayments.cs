using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>Where the money of an owner payment comes from.</summary>
internal enum OwnerPaymentFunding
{
    /// <summary>The company's bank or cash: a Finance request. An Executive approves and pays it at once (owner decision 4).</summary>
    Treasury,

    /// <summary>Cash from the requester's own custody on one project: held on the custody now, posted when Finance pays it.</summary>
    ProjectCustody,

    /// <summary>Cash from a Finance custody account the requester holds (the accountant's custody).</summary>
    CustodyAccount,
}

/// <summary>One agreement an owner payment settles, and how much of it.</summary>
internal sealed record OwnerAllocation(int AgreementId, int ProjectId, decimal Amount);

/// <summary>What may still be paid on each of an owner's usage-billed agreements, read under the owner's lock.</summary>
internal sealed record PayableAgreement(int AgreementId, string Number, int ProjectId, DateOnly StartDate, decimal Remaining, decimal Held, decimal PayableNow);

/// <summary>The answer of an owner payment request.</summary>
/// <param name="ExecutiveMayPayNow">The caller is an active Executive and the request is from the treasury: the app may approve and pay it at once.</param>
internal sealed record OwnerPaymentRequestResult(PaymentRequestRef Request, IReadOnlyList<OwnerAllocation> Allocations, bool ExecutiveMayPayNow);

internal sealed record OwnerPaymentView(
    int Id, int PaymentRequestId, DateOnly PaidOn, decimal Amount, string Method, string? Reference, IReadOnlyList<OwnerAllocation> Allocations, DateTime RecordedAt,
    DateTime? VoidedAt, string? VoidReason, string RowVersion);

/// <summary>Allocation of an owner payment over agreements, with no database access.</summary>
internal static class OwnerPaymentRules
{
    /// <summary>Oldest agreement first (start date, then id), each up to what may be paid on it now.</summary>
    public static IReadOnlyList<OwnerAllocation>? OldestFirst(IReadOnlyList<PayableAgreement> payable, decimal amount)
    {
        var left = amount;
        var lines = new List<OwnerAllocation>();
        foreach (var agreement in payable.Where(row => row.PayableNow > 0).OrderBy(row => row.StartDate).ThenBy(row => row.AgreementId))
        {
            if (left <= 0)
            {
                break;
            }

            var take = Math.Min(left, agreement.PayableNow);
            lines.Add(new OwnerAllocation(agreement.AgreementId, agreement.ProjectId, take));
            left -= take;
        }

        return left > 0 ? null : lines;
    }

    /// <summary>The first chosen line above what may be paid on its agreement, or null when every line fits.</summary>
    public static int? FirstOverpaid(IReadOnlyList<PayableAgreement> payable, IEnumerable<OwnerAllocation> lines)
    {
        var byId = payable.ToDictionary(row => row.AgreementId);
        foreach (var group in lines.GroupBy(line => line.AgreementId))
        {
            if (!byId.TryGetValue(group.Key, out var agreement) || group.Sum(line => line.Amount) > agreement.PayableNow)
            {
                return group.Key;
            }
        }

        return null;
    }
}

/// <summary>
/// Paying an equipment owner (owner decision 4). <c>POST /api/equipment-owners/{id}/payment-requests</c> (payments
/// Create) makes a Finance payment request over the owner's usage-billed agreements, never above what is owed now less
/// what open requests already hold (409 <c>exceeds_owed</c>), under the owner's lock and idempotent by key. The payment is
/// written only when Finance pays it (<see cref="Integration.EquipmentOwnerPaymentSource"/>). <c>.../payments/{id}/void</c>
/// (payments Approve) voids a paid one through Finance's reversal.
/// </summary>
internal static class OwnerPayments
{
    internal sealed record AllocationRequest(int? AgreementId, decimal? Amount);

    internal sealed record Request(
        Guid? IdempotencyKey, decimal? Amount, string? Method, string? PaymentDate, string? Funding, int? ProjectId, int? SourceCustodyAccountId,
        string? Reference, string? Notes, IReadOnlyList<AllocationRequest>? Allocations);

    internal sealed record VoidRequest(string? Reason, string? RowVersion);

    internal sealed record PayableResponse(IReadOnlyList<PayableAgreement> Agreements, decimal PayableNow);

    internal sealed record PaymentsResponse(IReadOnlyList<OwnerPaymentView> Items);

    public const string ExceedsOwed = "exceeds_owed";

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/equipment-owners/{ownerId:int}/payable", GetPayableAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.SeeMoney)
            .WithName("GetEquipmentOwnerPayable")
            .WithSummary("What may be paid now on each of an owner's usage-billed rentals (owed less what open payment requests hold)");

        api.MapGet("/equipment-owners/{ownerId:int}/payments", ListAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.SeeMoney)
            .WithName("ListEquipmentOwnerPayments")
            .WithSummary("Payments made to an equipment owner, with the rentals each settled");

        api.MapPost("/equipment-owners/{ownerId:int}/payment-requests", RequestAsync)
            .RequirePermission(FleetPermissions.PaymentsModule, PermissionAction.Create)
            .WithName("RequestEquipmentOwnerPayment")
            .WithSummary("Ask to pay an equipment owner from the treasury, your project custody or a custody account; never above what is owed. 409 exceeds_owed");

        api.MapPost("/equipment-owners/{ownerId:int}/payments/{paymentId:int}/void", VoidAsync)
            .RequirePermission(FleetPermissions.PaymentsModule, PermissionAction.Approve)
            .WithName("VoidEquipmentOwnerPayment")
            .WithSummary("Void a paid owner payment with a reason (payments Approve): Finance reverses it and the rentals are owed again");
    }

    /// <summary>Each usage-billed agreement of the owner on a visible project, with what may be paid on it now.</summary>
    internal static async Task<IReadOnlyList<PayableAgreement>> PayableAsync(
        FleetDbContext db, IPaymentRequests requests, int ownerId, IReadOnlySet<int>? visible, CancellationToken cancellationToken)
    {
        var agreements = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.OwnerId == ownerId && agreement.PricingMethod != null)
            .Select(agreement => new { agreement.Id, agreement.Number, agreement.ProjectId, agreement.StartDate })
            .ToListAsync(cancellationToken);
        agreements = agreements.Where(agreement => visible is null || visible.Contains(agreement.ProjectId)).ToList();
        if (agreements.Count == 0)
        {
            return [];
        }

        var held = await OwnerHolds.HeldAsync(db, requests, agreements.Select(agreement => agreement.Id).ToList(), cancellationToken);
        var lines = await OwnerLedger.LinesAsync(db, new LedgerFilter(OwnerId: ownerId), cancellationToken);
        var byAgreement = lines.GroupBy(line => line.AgreementId).ToDictionary(group => group.Key, group => OwnerLedger.Balance(group.ToList()));
        return agreements.Select(agreement =>
            {
                var balance = byAgreement.GetValueOrDefault(agreement.Id) ?? new OwnerBalance(0, 0, 0, 0, 0);
                var hold = held.GetValueOrDefault(agreement.Id);
                return new PayableAgreement(agreement.Id, agreement.Number, agreement.ProjectId, agreement.StartDate, balance.Remaining, hold, balance.PayableNow(hold));
            })
            .OrderBy(row => row.StartDate).ThenBy(row => row.AgreementId)
            .ToList();
    }

    internal static async Task<Results<Ok<PayableResponse>, ProblemHttpResult>> GetPayableAsync(
        int ownerId, HttpContext httpContext, FleetDbContext db, IPaymentRequests requests, IVisibleProjects visibleProjects, CancellationToken cancellationToken)
    {
        if (!await db.EquipmentOwners.AnyAsync(owner => owner.Id == ownerId, cancellationToken))
        {
            return EquipmentOwnerEndpoints.OwnerNotFound();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var rows = await PayableAsync(db, requests, ownerId, visible, cancellationToken);
        return TypedResults.Ok(new PayableResponse(rows, rows.Sum(row => row.PayableNow)));
    }

    internal static async Task<Results<Ok<PaymentsResponse>, ProblemHttpResult>> ListAsync(
        int ownerId, HttpContext httpContext, FleetDbContext db, IVisibleProjects visibleProjects, CancellationToken cancellationToken)
    {
        if (!await db.EquipmentOwners.AnyAsync(owner => owner.Id == ownerId, cancellationToken))
        {
            return EquipmentOwnerEndpoints.OwnerNotFound();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var payments = await db.EquipmentOwnerPayments.AsNoTracking().Include(payment => payment.Allocations)
            .Where(payment => payment.OwnerId == ownerId).OrderByDescending(payment => payment.PaidOn).ThenByDescending(payment => payment.Id)
            .ToListAsync(cancellationToken);
        var items = payments
            .Where(payment => visible is null || payment.Allocations.All(line => visible.Contains(line.ProjectId)))
            .Select(View)
            .ToList();
        return TypedResults.Ok(new PaymentsResponse(items));
    }

    private static OwnerPaymentView View(EquipmentOwnerPayment payment) => new(
        payment.Id, payment.PaymentRequestId, payment.PaidOn, payment.Amount, payment.Method, payment.Reference,
        payment.Allocations.Select(line => new OwnerAllocation(line.AgreementId, line.ProjectId, line.Amount)).ToList(), payment.RecordedAt, payment.VoidedAt,
        payment.VoidReason, RowVersions.Format(payment.RowVersion));

    internal static async Task<Results<Created<OwnerPaymentRequestResult>, Ok<OwnerPaymentRequestResult>, ValidationProblem, ProblemHttpResult>> RequestAsync(
        int ownerId,
        Request request,
        HttpContext httpContext,
        FleetDbContext db,
        IPaymentRequests requests,
        ICustodyLedger custody,
        IVisibleProjects visibleProjects,
        IProjectAccess access,
        Access.Contracts.IExecutiveCheck executives,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var date = Input.RequiredDate(request.PaymentDate, errors, "paymentDate", "The payment date");
        if (date > clock.Today)
        {
            errors.Add("paymentDate", "The payment date can't be in the future.");
        }

        if (!Input.TryParseName<OwnerPaymentFunding>(request.Funding, out var funding))
        {
            errors.Add("funding", $"funding must be one of: {string.Join(", ", Enum.GetNames<OwnerPaymentFunding>())}.");
        }

        var method = Input.Clean(request.Method) ?? (funding == OwnerPaymentFunding.Treasury ? null : PaymentMethods.Cash);
        if (method is null || !PaymentMethods.All.Contains(method))
        {
            errors.Add("method", $"method must be one of: {string.Join(", ", PaymentMethods.All)}.");
        }
        else if (funding != OwnerPaymentFunding.Treasury && method != PaymentMethods.Cash)
        {
            errors.Add("method", "Money from a custody is paid in cash.");
        }

        if (funding == OwnerPaymentFunding.ProjectCustody && request.ProjectId is null or < 1)
        {
            errors.Add("projectId", "Choose the project whose custody pays.");
        }

        if (funding == OwnerPaymentFunding.CustodyAccount && request.SourceCustodyAccountId is null or < 1)
        {
            errors.Add("sourceCustodyAccountId", "Choose the custody account that pays.");
        }

        var reference = Input.OptionalText(request.Reference, EquipmentOwnerPaymentConfiguration.ReferenceMaxLength, errors, "reference", "The reference");
        var notes = Input.OptionalText(request.Notes, EquipmentOwnerConfiguration.NotesMaxLength, errors, "notes", "Notes");
        if (request.IdempotencyKey is null || request.IdempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the app for this form.");
        }

        var chosen = new List<(int AgreementId, decimal Amount)>();
        foreach (var (line, index) in (request.Allocations ?? []).Select((line, index) => (line, index)))
        {
            if (line.AgreementId is null or < 1)
            {
                errors.Add($"allocations[{index}].agreementId", "agreementId is not valid.");
            }

            if (NumberInput.RequiredMoney(line.Amount, errors, $"allocations[{index}].amount", "The amount") is { } part && line.AgreementId is > 0)
            {
                chosen.Add((line.AgreementId.Value, part));
            }
        }

        if (chosen.Count > 0 && amount is { } total && chosen.Sum(line => line.Amount) != total)
        {
            errors.Add("allocations", "The amounts of the rentals must add up to the payment.");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (!await db.EquipmentOwners.AnyAsync(owner => owner.Id == ownerId, cancellationToken))
        {
            return EquipmentOwnerEndpoints.OwnerNotFound();
        }

        var key = request.IdempotencyKey!.Value;
        if (await RepeatAsync(requests, ownerId, key, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        if (funding == OwnerPaymentFunding.ProjectCustody)
        {
            if (await access.FindVisibleAsync(httpContext.User, request.ProjectId!.Value, cancellationToken) is null)
            {
                return FleetProblems.ProjectNotFound();
            }

            if (!await custody.CanHoldAsync(request.ProjectId.Value, caller.UserId, cancellationToken))
            {
                return ApiProblem.ForbiddenResult("Cash can come only from your own custody on a project you are a member of.");
            }
        }

        if (funding == OwnerPaymentFunding.CustodyAccount
            && await requests.CheckCustodySourceAsync(request.SourceCustodyAccountId!.Value, caller.UserId, cancellationToken) != CustodySourceCheck.Ok)
        {
            return FleetProblems.Conflict("custody_source_invalid", "The custody account is closed or not yours.");
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(ownerId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var payable = await PayableAsync(db, requests, ownerId, visible, cancellationToken);
        if (funding == OwnerPaymentFunding.ProjectCustody)
        {
            // A project custody pays only that project's rentals.
            payable = payable.Where(row => row.ProjectId == request.ProjectId).ToList();
        }

        IReadOnlyList<OwnerAllocation>? lines;
        if (chosen.Count > 0)
        {
            var projects = payable.ToDictionary(row => row.AgreementId, row => row.ProjectId);
            lines = chosen.Select(line => new OwnerAllocation(line.AgreementId, projects.GetValueOrDefault(line.AgreementId), line.Amount)).ToList();
            if (OwnerPaymentRules.FirstOverpaid(payable, lines) is { } over)
            {
                var row = payable.FirstOrDefault(candidate => candidate.AgreementId == over);
                return FleetProblems.Conflict(ExceedsOwed, row is null
                    ? $"Rental agreement {over} is not one of this owner's usage-billed rentals you can pay."
                    : $"Only {row.PayableNow:0.00} may be paid now on {row.Number} ({row.Held:0.00} is held by open payment requests).");
            }
        }
        else
        {
            lines = OwnerPaymentRules.OldestFirst(payable, amount!.Value);
            if (lines is null)
            {
                return FleetProblems.Conflict(ExceedsOwed,
                    $"Only {payable.Sum(row => row.PayableNow):0.00} may be paid now ({payable.Sum(row => row.Held):0.00} is held by open payment requests).");
            }
        }

        var projectIds = lines.Select(line => line.ProjectId).Distinct().ToList();
        var shared = SharedTransaction.Of(db);
        PaymentRequestRef created;
        try
        {
            created = await requests.SubmitAsync(
                new NewPaymentRequest(
                    OwnerPaymentCodes.SourceType, OwnerPaymentCodes.PayeeType, ownerId, projectIds.Count == 1 ? projectIds[0] : null, OwnerPaymentCodes.Purpose,
                    amount!.Value, method!, date!.Value, reference, notes, key, caller.UserId,
                    lines.Select(line => new PaymentLine(OwnerPaymentCodes.RecordType, line.AgreementId, line.ProjectId, line.Amount)).ToList(),
                    SourceCustodyAccountId: funding == OwnerPaymentFunding.CustodyAccount ? request.SourceCustodyAccountId : null,
                    FromProjectCustody: funding == OwnerPaymentFunding.ProjectCustody),
                shared,
                cancellationToken);

            if (funding == OwnerPaymentFunding.ProjectCustody)
            {
                await custody.HoldAsync(
                    new CustodyOutflow(request.ProjectId!.Value, caller.UserId, amount.Value, date.Value, CustodySourceTypes.EquipmentOwnerPaymentRequest, created.Id,
                        PaymentMethods.Cash, reference ?? created.Number, caller.UserId),
                    shared,
                    cancellationToken);
            }
        }
        catch (CustodyRefusedException refused)
        {
            await transaction.RollbackAsync(cancellationToken);
            return refused.Code == CustodyRefusedException.Busy ? FleetProblems.TryAgainLater() : FleetProblems.Conflict(refused.Code, refused.Message);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, PaymentRequestIndexes.IdempotencyKey))
        {
            await transaction.RollbackAsync(cancellationToken);
            return await RepeatAsync(requests, ownerId, key, cancellationToken) ?? FleetProblems.KeyUsedElsewhere();
        }

        await transaction.CommitAsync(cancellationToken);
        log.OwnerPaymentRequested(caller.UserId, ownerId, created.Id, created.Amount, funding.ToString());

        var executiveNow = funding == OwnerPaymentFunding.Treasury && await FleetExecutive.IsActiveAsync(httpContext.User, executives, cancellationToken);
        return TypedResults.Created($"/api/payment-requests/{created.Id}", new OwnerPaymentRequestResult(created, lines, executiveNow));
    }

    private static async Task<Results<Created<OwnerPaymentRequestResult>, Ok<OwnerPaymentRequestResult>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        IPaymentRequests requests, int ownerId, Guid key, CancellationToken cancellationToken)
    {
        if (await requests.FindByKeyAsync(key, cancellationToken) is not { } first)
        {
            return null;
        }

        if (first.SourceType != OwnerPaymentCodes.SourceType || first.PayeeId != ownerId)
        {
            return FleetProblems.KeyUsedElsewhere();
        }

        return TypedResults.Ok(new OwnerPaymentRequestResult(
            first, first.Lines.Select(line => new OwnerAllocation(line.RecordId, line.ProjectId, line.Amount)).ToList(), false));
    }

    internal static async Task<Results<Ok<OwnerPaymentView>, ValidationProblem, ProblemHttpResult>> VoidAsync(
        int ownerId, int paymentId, VoidRequest request, HttpContext httpContext, FleetDbContext db, IPaymentRequests requests, ICustodyLedger custody,
        IVisibleProjects visibleProjects, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var reason = Input.RequiredText(request.Reason, EquipmentOwnerPaymentConfiguration.VoidReasonMaxLength, errors, "reason", "The reason");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(ownerId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var payment = await db.EquipmentOwnerPayments.Include(candidate => candidate.Allocations)
            .SingleOrDefaultAsync(candidate => candidate.Id == paymentId && candidate.OwnerId == ownerId, cancellationToken);
        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        if (payment is null || (visible is not null && payment.Allocations.Any(line => !visible.Contains(line.ProjectId))))
        {
            return FleetProblems.NotFound("owner payment");
        }

        if (payment.VoidedAt is not null)
        {
            return FleetProblems.WrongStatus("This payment is already voided.");
        }

        payment.VoidedAt = clock.UtcNow;
        payment.VoidedBy = caller.UserId;
        payment.VoidReason = reason;
        db.Entry(payment).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        var shared = SharedTransaction.Of(db);
        await requests.ReverseAsync(OwnerPaymentCodes.SourceType, payment.Id, reason!, caller.UserId, shared, cancellationToken);

        // Paid from the requester's project custody: the voided payment's cash goes back to that custody.
        await custody.ReleaseAsync(CustodySourceTypes.EquipmentOwnerPaymentRequest, payment.PaymentRequestId, shared, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        log.OwnerPaymentVoided(payment.Id, payment.PaymentRequestId);
        return TypedResults.Ok(View(payment));
    }
}
