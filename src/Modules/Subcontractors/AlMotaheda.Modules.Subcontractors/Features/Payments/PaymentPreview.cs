using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Features.Accounts;
using AlMotaheda.Modules.Subcontractors.Features.Work;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Payments;

/// <summary>One approved entry in a payment preview: what it owes, what this payment pays of it, what is left after.</summary>
/// <param name="Paid">Already paid (allocations of payments that are not voided).</param>
/// <param name="Pending">Taken, oldest first, by payments waiting to be paid (approval, receipt, bank, custody review).</param>
/// <param name="Allocated">What this payment pays of the entry.</param>
internal sealed record PreviewLine(
    string Kind, int Id, DateOnly Date, string Description, string PricingMethod, decimal Amount, decimal Paid, decimal Pending, decimal Allocated,
    decimal RemainingAfter);

/// <param name="Fits">The amount is above zero and at most <c>figures.payableNow</c>; otherwise the server refuses it.</param>
/// <param name="OutstandingAfter">Approved work still unpaid once this payment (and those waiting) are paid.</param>
internal sealed record PaymentPreviewResponse(
    int ContractId, decimal Amount, bool Fits, PayableFigures Figures, IReadOnlyList<PreviewLine> Lines, decimal OutstandingAfter);

/// <summary>
/// <c>GET /api/projects/{pid}/subcontracts/{cid}/payment-preview?amount=</c>: how one total amount would settle the
/// account's approved work, oldest first (date, then measurements before manpower sheets, then id), before it is sent.
/// The same <see cref="SubSettlement"/> that settles a payment when its money leaves computes it, so the preview and
/// the posting can't disagree: payments waiting to be paid take the oldest work first, then this amount, each entry
/// at most what is left on it. Nothing is written.
/// </summary>
internal static class PaymentPreview
{
    public static void Map(IEndpointRouteBuilder api) =>
        api.MapGet("/projects/{projectId:int}/subcontracts/{contractId:int}/payment-preview", HandleAsync)
            .RequirePermission(SubPermissions.Module, PermissionAction.SeeMoney)
            .WithName("PreviewSubcontractPayment")
            .WithSummary("How one total payment amount settles the account's approved work, oldest first (FIFO), with paid, pending and payable-now figures; writes nothing");

    internal static async Task<Results<Ok<PaymentPreviewResponse>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        int contractId,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IPaymentRequests requests,
        CancellationToken cancellationToken,
        decimal? amount = null)
    {
        var errors = new ValidationErrors();
        var wanted = NumberInput.RequiredMoney(amount, errors, "amount", "The amount");
        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (!await db.SubContracts.AnyAsync(contract => contract.Id == contractId && contract.ProjectId == projectId, cancellationToken))
        {
            return SubcontractorsProblems.ContractNotFound();
        }

        var items = (await WorkEntryLookups.OpenItemsAsync(db, contractId, cancellationToken))
            .Where(item => item.Status == nameof(WorkStatus.Approved))
            .ToList();
        var figures = await SubPaymentRequests.ReadFiguresAsync(db, requests, projectId, contractId, cancellationToken);
        var lines = Allocate(items, figures.PendingPayments, wanted!.Value);

        return TypedResults.Ok(new PaymentPreviewResponse(
            contractId, wanted.Value, SubPaymentRequestRules.Fits(figures.PayableNow, wanted.Value), figures, lines,
            lines.Sum(line => line.RemainingAfter)));
    }

    /// <summary>
    /// What is pending, then <paramref name="amount"/>, over the open entries oldest first, through
    /// <see cref="SubSettlement.Apply"/>: two payments (pending first) and the work as it stands (what is left on each).
    /// </summary>
    internal static List<PreviewLine> Allocate(IReadOnlyList<WorkEntryLookups.OpenWorkItem> items, decimal pending, decimal amount)
    {
        const int pendingId = -2, newId = -1;
        static WorkKey KeyOf(WorkEntryLookups.OpenWorkItem item) => new(Enum.Parse<WorkKind>(item.Kind), item.Id);

        var payments = new List<SettlementPayment> { new(newId, DateOnly.MaxValue, amount) };
        if (pending > 0)
        {
            payments.Insert(0, new SettlementPayment(pendingId, DateOnly.MinValue, pending));
        }

        var settled = SubSettlement.Apply(payments, items.Select(item => new SettlementWork(KeyOf(item), item.Date, item.Remaining)).ToList(), []);
        decimal Share(int paymentId, WorkKey work) => settled.Where(line => line.PaymentId == paymentId && line.Work == work).Sum(line => line.Amount);

        return items
            .Select(item =>
            {
                var key = KeyOf(item);
                var held = Share(pendingId, key);
                var allocated = Share(newId, key);
                return new PreviewLine(item.Kind, item.Id, item.Date, item.Description, item.PricingMethod, item.Amount, item.Paid, held, allocated,
                    item.Remaining - held - allocated);
            })
            .ToList();
    }
}
