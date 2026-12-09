using AlMotaheda.BuildingBlocks.Data;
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
/// A person's own custody (S13, S14): one per person, whatever their role or projects. An Executive's is their
/// Executive custody, an accountant's the accountant custody they hold, anyone else's their Employee custody.
/// </summary>
internal static class PersonCustody
{
    /// <summary>The kinds that are a person's own custody, in the order one is chosen when someone holds two.</summary>
    public static readonly string[] Kinds = [CustodyAccountKinds.Executive, CustodyAccountKinds.Accountant, CustodyAccountKinds.Employee];

    public static Task<CustodyAccount?> FindAsync(FinanceDbContext db, int userId, CancellationToken cancellationToken) =>
        db.CustodyAccounts.AsNoTracking()
            .Where(account => account.HolderUserId == userId && account.Status == CustodyAccountStatus.Active && Kinds.Contains(account.Kind))
            .OrderBy(account => account.Kind == CustodyAccountKinds.Executive ? 0 : account.Kind == CustodyAccountKinds.Accountant ? 1 : 2)
            .ThenBy(account => account.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The person's custody, opened now when an active person has none (every user has one; the S14 migration opened
    /// it for everyone there was, this opens it for anyone added since). Never a second one: a race ends on the unique
    /// indexes and reads the winner. <c>null</c> for a disabled person without one.
    /// </summary>
    public static async Task<CustodyAccount?> EnsureAsync(
        FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, UserSummary person, int actorUserId, DateTime now, CancellationToken cancellationToken)
    {
        if (await FindAsync(db, person.Id, cancellationToken) is { } found)
        {
            return found;
        }

        if (!person.IsActive)
        {
            return null;
        }

        var kind = person.RoleCode == AccessRoles.Executive ? CustodyAccountKinds.Executive : CustodyAccountKinds.Employee;
        var opened = await CustodyAccountOpening.PrepareAsync(
            db, ledgers, users, kind, person.Id, null, null, null, null, OpenedNote, actorUserId, now, new ValidationErrors(), cancellationToken);
        if (opened is null)
        {
            return null;
        }

        db.CustodyAccounts.Add(opened);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, CustodyAccountConfiguration.ActiveIndex)
                                                   || SqlViolations.IsUnique(exception, CustodyAccountConfiguration.PersonIndex))
        {
            db.Entry(opened).State = EntityState.Detached;
            return await FindAsync(db, person.Id, cancellationToken);
        }

        return opened;
    }

    public const string OpenedNote = "Opened for the employee: one custody per person (S14).";
}

/// <summary>
/// Company-wide employee custody (S14): <c>GET /api/employee-custody/me</c> (the caller's own custody and employee
/// code), <c>GET /api/employee-custody/people?search=</c> (anyone in the company, by employee code, name or job,
/// never by project) and <c>POST /api/employee-custody/transfers</c> (cash from the caller's own custody to another
/// person's custody, posted at once on both sides: owner, 2026-12-09). Every signed-in person may use them for their
/// own custody; the money rules are the transfer's own (<see cref="CustodyTransferEndpoints"/>): the sender answers
/// for the source, never more than its available cash, never to a disabled person, never a project expense.
/// </summary>
internal static class EmployeeCustodyEndpoints
{
    /// <summary>A person as the transfer screen shows them: who they are and whether their custody can receive.</summary>
    internal sealed record EmployeeView(
        int UserId, string EmployeeCode, string NameAr, string NameEn, string? JobTitleAr, string? JobTitleEn, string RoleCode, bool IsActive,
        int? AccountId, string? AccountNumber, string? AccountKind, bool CanReceive);

    internal sealed record PeopleResponse(IReadOnlyList<EmployeeView> Items, EmployeeView? ExactMatch);

    internal sealed record MeResponse(string EmployeeCode, CustodyAccountEndpoints.AccountResponse Custody);

    internal sealed record TransferBody(
        int? RecipientUserId, string? RecipientCode, decimal? Amount, string? Reference, string? Notes, int? EvidenceDocumentId, string? EvidenceReference, string? IdempotencyKey);

    public const int PeopleLimit = 30;

    public static void Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/employee-custody").RequireAuthorization().WithTags("Custody");

        group.MapGet("/me", MeAsync)
            .WithName("GetMyEmployeeCustody")
            .WithSummary("Your own custody (opened if you have none yet), its figures and full history, and your employee code");

        group.MapGet("/people", PeopleAsync)
            .WithName("SearchEmployees")
            .WithSummary("Anyone in the company by employee code, name or job title, whatever their project, with their custody");

        group.MapPost("/transfers", TransferAsync)
            .WithName("SendFromMyCustody")
            .WithSummary("Send cash from your custody to another person's custody: posted on both sides at once");
    }

    internal static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> MeAsync(
        HttpContext httpContext, FinanceDbContext db, CustodyLedgers ledgers, CustodyAccountViews views, IUserDirectory users, CustodyBalancePolicy policy,
        CompanyClock clock, CancellationToken cancellationToken)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller
            || (await users.FindAsync([caller.UserId], cancellationToken)).GetValueOrDefault(caller.UserId) is not { } me)
        {
            return ApiProblem.ForbiddenResult();
        }

        var account = await PersonCustody.EnsureAsync(db, ledgers, users, me, caller.UserId, clock.UtcNow, cancellationToken);
        if (account is null)
        {
            return FinanceProblems.CustodyAccountNotFound();
        }

        var movements = await views.StatementAsync(account, cancellationToken);
        var response = CustodyAccountEndpoints.Response(await views.ViewAsync(account, caller, cancellationToken), account, movements, policy.Value);
        return TypedResults.Ok(new MeResponse(me.EmployeeCode, response));
    }

    internal static async Task<Results<Ok<PeopleResponse>, ProblemHttpResult>> PeopleAsync(
        HttpContext httpContext, FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, CompanyClock clock, CancellationToken cancellationToken,
        string? search = null)
    {
        if (FinanceCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var text = Input.Clean(search);
        var code = EmployeeCodes.Normalize(text);
        var people = (await users.SearchAsync(text, includeDisabled: true, PeopleLimit + 1, cancellationToken)).Where(person => person.Id != caller.UserId).Take(PeopleLimit).ToList();
        if (code is not null && people.All(person => person.EmployeeCode != code))
        {
            return FinanceProblems.EmployeeNotFound(code);
        }

        var items = new List<EmployeeView>();
        foreach (var person in people)
        {
            items.Add(await ViewAsync(db, ledgers, users, person, caller.UserId, clock.UtcNow, cancellationToken));
        }

        return TypedResults.Ok(new PeopleResponse(items, items.FirstOrDefault(item => item.EmployeeCode == code)));
    }

    private static async Task<EmployeeView> ViewAsync(
        FinanceDbContext db, CustodyLedgers ledgers, IUserDirectory users, UserSummary person, int actorUserId, DateTime now, CancellationToken cancellationToken)
    {
        var account = await PersonCustody.EnsureAsync(db, ledgers, users, person, actorUserId, now, cancellationToken);
        return new EmployeeView(
            person.Id, person.EmployeeCode, person.NameAr, person.NameEn, person.JobTitleAr, person.JobTitleEn, person.RoleCode, person.IsActive,
            account?.Id, account?.Number, account?.Kind, person.IsActive && account is not null);
    }

    /// <summary>
    /// Sends cash from the caller's own custody to the person named by <c>recipientUserId</c> or <c>recipientCode</c>.
    /// Both custodies are opened if missing; the transfer is requested, approved, paid out and received in one
    /// transaction (<see cref="CustodyTransferEndpoints.CreateAsync"/>), so the sender is debited and the recipient
    /// credited once, or nothing moves. The same <c>idempotencyKey</c> returns the first transfer.
    /// </summary>
    internal static async Task<Results<Created<CustodyTransferView>, Ok<CustodyTransferView>, ValidationProblem, ProblemHttpResult>> TransferAsync(
        TransferBody body,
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
        if (FinanceCaller.From(httpContext.User) is not { } caller
            || (await users.FindAsync([caller.UserId], cancellationToken)).GetValueOrDefault(caller.UserId) is not { IsActive: true } me)
        {
            return ApiProblem.ForbiddenResult();
        }

        UserSummary? recipient = null;
        if (body.RecipientUserId is { } recipientId)
        {
            recipient = (await users.FindAsync([recipientId], cancellationToken)).GetValueOrDefault(recipientId);
        }
        else if (EmployeeCodes.Normalize(body.RecipientCode) is { } code)
        {
            recipient = (await users.SearchAsync(code, includeDisabled: true, 1, cancellationToken)).FirstOrDefault(person => person.EmployeeCode == code);
        }
        else
        {
            var errors = new ValidationErrors();
            errors.Add("recipientCode", "Name the recipient: their employee code (EMP-001) or recipientUserId.");
            return FinanceProblems.Validation(errors);
        }

        if (recipient is null)
        {
            return FinanceProblems.EmployeeNotFound(EmployeeCodes.Normalize(body.RecipientCode) ?? body.RecipientCode ?? $"#{body.RecipientUserId}");
        }

        if (recipient.Id == me.Id)
        {
            return FinanceProblems.SourceIsDestination();
        }

        // Company policy for a disabled person: they receive nothing new (their history and balance stay).
        if (!recipient.IsActive)
        {
            return FinanceProblems.EmployeeInactive(recipient.EmployeeCode);
        }

        var mine = await PersonCustody.EnsureAsync(db, ledgers, users, me, caller.UserId, clock.UtcNow, cancellationToken);
        var theirs = await PersonCustody.EnsureAsync(db, ledgers, users, recipient, caller.UserId, clock.UtcNow, cancellationToken);
        if (mine is null || theirs is null)
        {
            return FinanceProblems.CustodyAccountNotFound();
        }

        var request = new CustodyTransferEndpoints.RequestBody(
            new CustodyTransferEndpoints.EndpointRequest("Custody", null, mine.Id, null, null, null),
            new CustodyTransferEndpoints.EndpointRequest("Custody", null, theirs.Id, null, null, null),
            body.Amount, PaymentPurposes.CustodyAdvance, null, body.Reference, body.Notes, body.EvidenceDocumentId, body.EvidenceReference, body.IdempotencyKey);
        return await CustodyTransferEndpoints.CreateAsync(request, null, httpContext, db, ledgers, workflow, batches, users, executives, projects, clock, log, cancellationToken);
    }
}
