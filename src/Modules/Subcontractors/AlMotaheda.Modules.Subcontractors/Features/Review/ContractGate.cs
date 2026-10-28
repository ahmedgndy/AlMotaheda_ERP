using System.Security.Claims;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlMotaheda.Modules.Subcontractors.Features.Review;

/// <summary>
/// The one place that says whether a contract's terms may still change and whether it may take work and payments
/// (17-engineer-workspace.md). Every write on a contract asks it, so no path skips the review.
/// </summary>
internal sealed class ContractGate(SubcontractorsDbContext db, IOptions<SubcontractorsOptions> options, IExecutiveCheck executives)
{
    public bool ReviewRequired => options.Value.ReviewRequired;

    /// <summary>
    /// The caller is still an active, signed-in Executive, checked in the database (the token can be 15 minutes old).
    /// Amendments and value changes of a reviewed contract need one.
    /// </summary>
    public async Task<bool> IsActiveExecutiveAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        caller.GetUserId() is { } userId && caller.GetSessionId() is { } sessionId
        && await executives.IsActiveExecutiveAsync(userId, sessionId, cancellationToken);

    /// <summary>
    /// <c>null</c> when the contract's terms and lines may change (a draft or returned contract, or any contract while
    /// review is off), or when the contract is not on the project (the caller answers 404 as before).
    /// </summary>
    public async Task<ProblemHttpResult?> EditableAsync(int projectId, int contractId, CancellationToken cancellationToken)
    {
        var review = await ReviewOfAsync(projectId, contractId, cancellationToken);
        if (review is not { } state || ContractReviews.IsEditable(state, ReviewRequired))
        {
            return null;
        }

        return state == ContractReview.Submitted
            ? SubcontractorsProblems.WrongStatus("This contract is waiting for review. It can't change until it is approved or returned.")
            : SubcontractorsProblems.ContractLocked();
    }

    /// <summary>
    /// <see cref="EditableAsync"/> for a contract's lines, plus who: its author, or someone with subcontractors Edit
    /// (the project manager). Subcontractors Create alone never changes a colleague's contract, a draft or one in use.
    /// </summary>
    public async Task<ProblemHttpResult?> LinesEditableAsync(int projectId, int contractId, int callerId, bool callerCanEdit, CancellationToken cancellationToken)
    {
        if (await EditableAsync(projectId, contractId, cancellationToken) is { } problem)
        {
            return problem;
        }

        if (callerCanEdit)
        {
            return null;
        }

        var contract = await db.SubContracts.AsNoTracking()
            .Where(candidate => candidate.Id == contractId && candidate.ProjectId == projectId)
            .Select(candidate => new { candidate.Review, candidate.CreatedBy })
            .SingleOrDefaultAsync(cancellationToken);
        return contract is not null && contract.CreatedBy != callerId
            ? ApiProblem.ForbiddenResult("Only its author, or someone with subcontractors Edit, can change this contract's lines.")
            : null;
    }

    /// <summary>
    /// <c>null</c> when the lines of a unit-rate or lump-sum contract stay within its value (a day-rate crew contract has
    /// no priced lines, and a contract without lines yet is not checked). Submit and approve ask it, so a reviewer
    /// never signs lines worth more than the value.
    /// </summary>
    public async Task<ProblemHttpResult?> LinesMatchValueAsync(SubContract contract, CancellationToken cancellationToken)
    {
        if (contract.Model == ContractModel.DailyRate)
        {
            return null;
        }

        var lines = await db.ContractItems.AsNoTracking().Where(item => item.ContractId == contract.Id)
            .Select(item => new { item.Quantity, item.UnitPrice }).ToListAsync(cancellationToken);
        if (lines.Count == 0)
        {
            return null;
        }

        var total = lines.Sum(line => Math.Round(line.Quantity * line.UnitPrice, 2, MidpointRounding.AwayFromZero));
        // Lines worth more than the value would let measured work be paid beyond what was approved; lines below it are
        // a contract still being detailed.
        return total > contract.Value + 0.01m ? SubcontractorsProblems.ValueMismatch(contract.Value, total) : null;
    }

    /// <summary>Submitting a contract for review: its author, or someone with subcontractors Edit.</summary>
    public static ProblemHttpResult? MaySubmit(int authorId, int callerId, bool callerCanEdit) =>
        callerCanEdit || authorId == callerId
            ? null
            : ApiProblem.ForbiddenResult("Only its author, or someone with subcontractors Edit, can submit this contract.");

    /// <summary><c>null</c> when the contract is signed (approved, or older than review) and may take work and payments.</summary>
    public async Task<ProblemHttpResult?> SignedAsync(int projectId, int contractId, CancellationToken cancellationToken)
    {
        var review = await ReviewOfAsync(projectId, contractId, cancellationToken);
        return review is not { } state || ContractReviews.IsSigned(state) ? null : SubcontractorsProblems.ContractNotApproved();
    }

    private Task<ContractReview?> ReviewOfAsync(int projectId, int contractId, CancellationToken cancellationToken) =>
        db.SubContracts.AsNoTracking()
            .Where(contract => contract.Id == contractId && contract.ProjectId == projectId)
            .Select(contract => (ContractReview?)contract.Review)
            .SingleOrDefaultAsync(cancellationToken);
}
