using System.Security.Claims;
using AlMotaheda.BuildingBlocks.Authorization;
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
