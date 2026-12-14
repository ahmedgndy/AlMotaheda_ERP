using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Procurement.Contracts;
using AlMotaheda.Modules.Projects.Common;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using AlMotaheda.Modules.Projects.Data.Configurations;
using AlMotaheda.Modules.Projects.Features.Custody;
using AlMotaheda.Modules.Projects.Features.PriceControl;
using AlMotaheda.Modules.Projects.Features.Suppliers;

namespace AlMotaheda.Modules.Projects.Features.Expenses;

/// <summary>
/// <c>POST /api/projects/{pid}/expenses</c>: record a supplier delivery (<c>Supply</c>) or a site expense
/// (<c>Expense</c>). It is saved as <c>Recorded</c>: a cost only once someone else approves it.
/// </summary>
/// <remarks>
/// <para>The server computes a supply's amount (quantity × unit price) and copies the approved catalog price of the
/// day when a catalog item is named, so a later price change never changes what was recorded.</para>
/// <para><b>Price check:</b> when a price list item is named (<c>priceItemId</c>), the server compares the unit price
/// with the reference range on the purchase date (the supplier's own range first) and copies the range and the result
/// onto the record. Above the range, the configured policy applies (<see cref="PriceCheckPolicy"/>): a justification
/// is required, or the record is refused; the project's manager and the Executives are alerted.</para>
/// <para><b>Retries:</b> with an <c>idempotencyKey</c>, sending the same save again returns the first record (200) and
/// records nothing; the same key from someone else or on another project answers 409 <c>idempotency_key_reused</c>.</para>
/// </remarks>
internal static class CreateExpense
{
    internal sealed record Request(
        string? Kind,
        string? ExpenseDate,
        int? SupplierId,
        string? ItemName,
        string? Unit,
        decimal? Quantity,
        decimal? UnitPrice,
        string? Category,
        string? Description,
        decimal? Amount,
        string? Channel,
        string? InvoiceNo,
        string? DeliveryNoteNo,
        int? CatalogItemId,
        int? ProjectItemId,
        string? Notes,
        int? PriceItemId = null,
        string? PriceJustification = null,
        string? IdempotencyKey = null,
        int? SupplyAgreementId = null,
        string? PayeeName = null) : IExpenseFieldsRequest;

    public static void Map(IEndpointRouteBuilder projects) =>
        projects.MapPost("/{projectId:int}/expenses", HandleAsync)
            .RequirePermission(ProjectPermissions.Module, PermissionAction.Create)
            .WithName("CreateProjectExpense")
            .WithSummary("Record a supply or a site expense on a project (saved as Recorded, waiting for review)");

    internal static async Task<Results<Created<ExpenseView>, Ok<ExpenseView>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        Request request,
        HttpContext httpContext,
        ProjectsDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        CostAlerts alerts,
        PriceExceptionCases cases,
        ISupplierOrders orders,
        IOptions<ProjectsOptions> options,
        CompanyClock clock,
        ProjectsLog log,
        ICodeLists codeLists,
        CancellationToken cancellationToken)
    {
        var lists = await codeLists.GetAsync(cancellationToken);
        if (ProjectCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var fields = ExpenseFields.Validate(request, clock.Today, errors, lists);
        ExpenseCatalogRule.Check(fields, options.Value, errors);
        Guid? idempotencyKey = null;
        if (Input.Clean(request.IdempotencyKey) is { } keyText)
        {
            if (Guid.TryParse(keyText, out var key) && key != Guid.Empty)
            {
                idempotencyKey = key;
            }
            else
            {
                errors.Add("idempotencyKey", "idempotencyKey must be a GUID.");
            }
        }

        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return ProjectProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return ProjectProblems.CompletedProject();
        }

        if (idempotencyKey is { } repeatKey
            && await RepeatAsync(db, users, projectId, caller, repeatKey, log, cancellationToken) is { } repeated)
        {
            return repeated;
        }

        // A supply under an agreement takes the agreement's work item (and must match its supplier and unit).
        var (withAgreement, agreementProblem) = await ExpenseAgreements.ApplyAsync(db, projectId, fields!, errors, cancellationToken);
        fields = withAgreement;
        if (agreementProblem is not null && !errors.HasErrors)
        {
            return agreementProblem;
        }

        var references = await ExpenseReferences.ResolveAsync(db, projectId, fields, errors, cancellationToken);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (references.IsEquipmentCost)
        {
            return CoreProblems.UseEquipmentCosts();
        }

        if (references.ItemStatus is ProjectItemStatus.Inactive)
        {
            return WorkspaceProblems.InactiveItem();
        }

        var policy = options.Value.PriceCheckPolicy;
        var priceProblem = ExpensePricing.Check(fields!, references, policy, errors);
        if (errors.HasErrors)
        {
            return ProjectProblems.Validation(errors);
        }

        if (priceProblem is not null)
        {
            log.ActionRefused(caller.UserId, nameof(CreateExpense), "unit price above the reference range (policy Block)");
            return priceProblem;
        }

        // Paid from the recorder's custody: checked against what their custody holds across every project (S13: never overdrawn).
        var custody = fields!.Channel == PaymentChannel.Custody
            ? await CustodySpendCheck.CheckAsync(db, projectId, caller.UserId, fields.Amount, null, block: true,
                caller.Principal.HasPermission(CustodyPermissions.Module, PermissionAction.View), cancellationToken)
            : CustodySpend.None;
        if (custody.Problem is not null)
        {
            // A twin of this save (a retry sent while the first was still running) may have been saved while we waited
            // for the custody lock: it spent the cash, so answer with it rather than "more than the custody holds".
            if (idempotencyKey is { } twinKey && await RepeatAsync(db, users, projectId, caller, twinKey, log, cancellationToken) is { } twin)
            {
                return twin;
            }

            log.ActionRefused(caller.UserId, nameof(CreateExpense), "more than the custody holds (S13)");
            return custody.Problem;
        }

        // One transaction for the record, its alerts and its price case (the custody check may have opened it).
        await using var transaction = custody.Transaction ?? await db.Database.BeginTransactionAsync(cancellationToken);

        // G4: one supplier invoice is one debt. Under the supplier's invoice lock, the number must not already be a
        // Procurement invoice or a record of another project (records of this project are lines of the same invoice).
        if (await SupplierInvoiceDuplicates.CheckManualAsync(db, orders, projectId, fields!.SupplierId, fields.InvoiceNo, null, cancellationToken) is { } duplicate)
        {
            log.ActionRefused(caller.UserId, nameof(CreateExpense), "supplier invoice number already recorded (G4)");
            return duplicate;
        }

        var now = clock.UtcNow;
        var expense = new ProjectExpense
        {
            ProjectId = projectId,
            Status = ExpenseStatus.Recorded,
            CatalogPriceAtRecording = references.CatalogPrice,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        fields!.ApplyTo(expense);
        fields.ApplyPriceCheckTo(expense, references.Price);

        if (fields.ProjectItemId is { } itemId)
        {
            expense.ProjectItemId = itemId;
            expense.ItemLinkedAt = now;
            expense.ItemLinkedBy = caller.UserId;
        }

        db.ProjectExpenses.Add(expense);

        // The alerts are saved with the record: the reviewer hears of a new cost, and a price above its range goes to
        // the manager and the Executives. Nobody is told about their own record.
        // Cash paid from a custody also goes to the Executives and the accountants, who fund and reconcile custodies.
        // Above its range, the price exception below tells the same people (and the Executives and accountants) about
        // the same record: one notice per person for one event (issue 4), so the generic one is left out.
        if (references.Price is not { Comparison.IsAboveRange: true })
        {
            var reviewers = expense.Channel == PaymentChannel.Custody
                ? await alerts.CustodyWatchersAsync(projectId, caller.UserId, cancellationToken)
                : await alerts.ManagersAsync(projectId, caller.UserId, cancellationToken);
            await alerts.AddAsync<CostRecordedAlert>(expense, reviewers, now, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (idempotencyKey is { } raceKey && SqlViolations.IsUnique(exception, ProjectExpenseConfiguration.IdempotencyIndex))
        {
            // The same save arrived twice at once and the other one won: answer with its record.
            db.ChangeTracker.Clear();
            return await RepeatAsync(db, users, projectId, caller, raceKey, log, cancellationToken) ?? CoreProblems.KeyUsedElsewhere();
        }
        catch (DbUpdateException exception) when (expense.ProjectItemId is not null && SqlViolations.IsReferenceOrCheck(exception))
        {
            // The item was deleted by someone else after our check: a lost race is a 409, never a 500.
            return CoreProblems.ItemRemoved();
        }

        // Above its reference range: a price exception for the Executive, with its alerts, in the same transaction.
        var told = -1;
        if (references.Price is { Comparison.IsAboveRange: true } above)
        {
            var exception = await cases.OpenAsync(
                PriceExceptionSources.ProjectExpense, expense.Id, projectId, expense.SupplierId, above, ExpenseLabel.Of(expense), expense.ExpenseDate,
                caller.UserId, cancellationToken);
            exception.Reason = fields.PriceJustification;
            await db.SaveChangesAsync(cancellationToken);
            told = await db.PriceExceptionAlerts.CountAsync(alert => alert.ExceptionId == exception.Id, cancellationToken);
            log.PriceExceptionOpened(caller.UserId, exception.Id, PriceExceptionSources.ProjectExpense, expense.Id, projectId, above.PriceItemId, told);
        }

        await transaction.CommitAsync(cancellationToken);

        log.ExpenseRecorded(caller.UserId, projectId, expense.Id, expense.Kind.ToString(), expense.Channel.ToString());
        if (custody.Overdrawn)
        {
            log.CustodyOverdrawn(caller.UserId, projectId, expense.Id);
        }

        if (told >= 0)
        {
            log.PriceAboveRange(caller.UserId, projectId, expense.Id, policy.ToString(), told);
        }

        var view = await ExpenseView.LoadAsync(db, users, projectId, expense.Id, caller.Can(PermissionAction.SeeMoney), cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/expenses/{expense.Id}", view!);
    }

    /// <summary>
    /// The record an earlier save with this key created: 200 with it when it is the caller's on this project, 409 when
    /// the key belongs to someone else's record, <c>null</c> when the key is new.
    /// </summary>
    private static async Task<Results<Created<ExpenseView>, Ok<ExpenseView>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        ProjectsDbContext db, IUserDirectory users, int projectId, ProjectCaller caller, Guid key, ProjectsLog log, CancellationToken cancellationToken)
    {
        var first = await db.ProjectExpenses.AsNoTracking()
            .Where(expense => expense.IdempotencyKey == key)
            .Select(expense => new { expense.Id, expense.ProjectId, expense.CreatedBy })
            .SingleOrDefaultAsync(cancellationToken);
        if (first is null)
        {
            return null;
        }

        if (first.ProjectId != projectId || first.CreatedBy != caller.UserId)
        {
            return CoreProblems.ExpenseKeyUsedElsewhere();
        }

        log.ExpenseRepeated(caller.UserId, projectId, first.Id);
        var view = await ExpenseView.LoadAsync(db, users, projectId, first.Id, caller.Can(PermissionAction.SeeMoney), cancellationToken);
        return TypedResults.Ok(view!);
    }
}
