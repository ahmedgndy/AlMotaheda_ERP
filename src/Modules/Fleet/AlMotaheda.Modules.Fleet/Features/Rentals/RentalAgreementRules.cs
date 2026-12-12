using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>One change of an agreement as the rules see it.</summary>
internal sealed record RentalChangeRow(
    int Id,
    int AgreementId,
    RentalChangeKind Kind,
    RentalChangeStatus Status,
    DateOnly? PreviousExpectedEnd,
    DateOnly? NewExpectedEnd,
    decimal? Quantity,
    decimal? Rate,
    decimal Amount);

/// <summary>The terms of an agreement as the rules see them: the original terms and every change.</summary>
internal sealed record RentalTermsRow(
    int AgreementId,
    RateBasis? RateBasis,
    decimal Rate,
    DateOnly StartDate,
    DateOnly ExpectedEndDate,
    decimal AgreedQuantity,
    decimal OriginalAmount,
    RentalAgreementStatus Status,
    IReadOnlyList<RentalChangeRow> Changes);

/// <summary>
/// The money of one rental agreement, kept apart as the overview requires (section 3): what was agreed, what was
/// recognized, what was paid. Never one "remaining" figure.
/// </summary>
/// <param name="OriginalAmount">The original terms: agreed quantity × rate.</param>
/// <param name="ApprovedExtensions">Approved extensions.</param>
/// <param name="ApprovedCharges">Approved extra charges.</param>
/// <param name="Commitment">Original + approved changes: the current contractual commitment.</param>
/// <param name="PendingChanges">Requested changes waiting for a decision. Never in the commitment.</param>
/// <param name="AwaitingReview">Rental invoices recorded and not reviewed yet. Never a cost.</param>
/// <param name="Recognized">Approved rental invoices (with their approved corrections): the project cost.</param>
/// <param name="Paid">The part of <paramref name="Recognized"/> settled (custody at approval, credit once paid).</param>
/// <param name="PayableOutstanding">Recognized − paid: what is owed to the lessor for invoices already approved.</param>
/// <param name="RemainingCommitment">max(0, commitment − recognized): agreed and not yet invoiced and approved.</param>
internal sealed record RentalAgreementFigures(
    decimal OriginalAmount,
    decimal ApprovedExtensions,
    decimal ApprovedCharges,
    decimal Commitment,
    decimal PendingChanges,
    decimal AwaitingReview,
    decimal Recognized,
    decimal Paid,
    decimal PayableOutstanding,
    decimal RemainingCommitment);

/// <summary>
/// The rental agreement rules (16-project-equipment.md, section 3), with no database access: current terms,
/// figures, what a rental invoice may bill, extensions and their decisions, the state shown on a stay.
/// </summary>
internal static class RentalAgreementRules
{
    /// <summary>The current expected end: the newest approved extension's end, or the original one.</summary>
    public static DateOnly CurrentExpectedEnd(RentalTermsRow terms) =>
        terms.Changes
            .Where(change => change.Kind == RentalChangeKind.Extension && change.Status == RentalChangeStatus.Approved)
            .Select(change => change.NewExpectedEnd!.Value)
            .DefaultIfEmpty(terms.ExpectedEndDate)
            .Max();

    /// <summary>The billable hours, days or months agreed so far: the original quantity plus approved extensions.</summary>
    public static decimal BillableQuantity(RentalTermsRow terms) =>
        terms.AgreedQuantity + terms.Changes
            .Where(change => change.Kind == RentalChangeKind.Extension && change.Status == RentalChangeStatus.Approved)
            .Sum(change => change.Quantity!.Value);

    /// <summary>The rates a rental invoice of this agreement may bill: the agreement's and approved extensions' rates.</summary>
    public static IReadOnlySet<decimal> AllowedRates(RentalTermsRow terms) =>
        terms.Changes
            .Where(change => change.Kind == RentalChangeKind.Extension && change.Status == RentalChangeStatus.Approved)
            .Select(change => change.Rate!.Value)
            .Append(terms.Rate)
            .ToHashSet();

    public static bool HasPendingExtension(RentalTermsRow terms) =>
        terms.Changes.Any(change => change.Kind == RentalChangeKind.Extension && change.Status == RentalChangeStatus.Requested);

    /// <summary>The contractual commitment: original amount plus approved extensions and charges.</summary>
    public static decimal Commitment(RentalTermsRow terms) =>
        terms.OriginalAmount + terms.Changes.Where(change => change.Status == RentalChangeStatus.Approved).Sum(change => change.Amount);

    /// <summary>
    /// The figures of one agreement from its terms and its rental invoices (the cost rows that name it). Recognized
    /// and paid use <see cref="EquipmentCostSettlement"/>, the rule of every other equipment figure, so the
    /// agreement, the project totals and the work items read the same rows the same way.
    /// </summary>
    public static RentalAgreementFigures Figures(RentalTermsRow terms, IEnumerable<EquipmentCostSettlementRow> invoices)
    {
        decimal extensions = 0, charges = 0, pending = 0;
        foreach (var change in terms.Changes)
        {
            if (change.Status == RentalChangeStatus.Requested)
            {
                pending += change.Amount;
            }
            else if (change.Status == RentalChangeStatus.Approved)
            {
                if (change.Kind == RentalChangeKind.Extension)
                {
                    extensions += change.Amount;
                }
                else
                {
                    charges += change.Amount;
                }
            }
        }

        decimal awaiting = 0, recognized = 0, paid = 0;
        foreach (var invoice in invoices)
        {
            if (invoice.Status == EquipmentCostStatus.Recorded)
            {
                awaiting += invoice.Amount;
            }

            recognized += EquipmentCostSettlement.Recognized(invoice);
            paid += EquipmentCostSettlement.Paid(invoice);
        }

        var commitment = terms.OriginalAmount + extensions + charges;
        return new RentalAgreementFigures(
            terms.OriginalAmount,
            extensions,
            charges,
            commitment,
            pending,
            awaiting,
            recognized,
            paid,
            recognized - paid,
            Math.Max(0, commitment - recognized));
    }

    /// <summary>
    /// The amount a new or fixed rental invoice may bill: the commitment minus every other invoice of the agreement that
    /// still counts (recorded, returned to be fixed, or approved with its corrections). A rejected invoice never counts.
    /// </summary>
    public static decimal Billable(decimal commitment, IEnumerable<(EquipmentCostStatus Status, decimal Amount)> otherInvoices) =>
        commitment - otherInvoices.Where(invoice => invoice.Status != EquipmentCostStatus.Rejected).Sum(invoice => invoice.Amount);

    /// <summary>
    /// What a rental invoice under an agreement may be: the agreement's basis at an allowed rate, or a lump total.
    /// Returns the field and message of the problem, or <c>null</c>.
    /// </summary>
    public static (string Field, string Message)? InvoiceTerms(RentalTermsRow terms, CostBasis? basis, decimal? rate)
    {
        if (basis == CostBasis.Lump)
        {
            return null;
        }

        if (terms.RateBasis is null)
        {
            return ("rentalAgreementId", "This agreement is billed by usage entries, not by rental invoices.");
        }

        if (basis?.ToString() != terms.RateBasis.ToString())
        {
            return ("basis", $"This agreement bills per {terms.RateBasis}. Use that basis (or a lump invoice total); a rate is never converted between bases.");
        }

        return rate is { } value && AllowedRates(terms).Contains(value)
            ? null
            : ("rate", "The rate must be the agreement's rate or the rate of an approved extension.");
    }

    /// <summary>The answer to "may this change be decided now by this caller?".</summary>
    public static RentalChangeDecision Decide(RentalTermsRow terms, RentalChangeRow change, int requesterId, int callerId)
    {
        if (requesterId == callerId)
        {
            return RentalChangeDecision.OwnRequest;
        }

        if (change.Status != RentalChangeStatus.Requested)
        {
            return RentalChangeDecision.WrongStatus;
        }

        if (change.Kind == RentalChangeKind.Extension)
        {
            if (terms.Status != RentalAgreementStatus.Active)
            {
                return RentalChangeDecision.AgreementReturned;
            }

            if (change.PreviousExpectedEnd != CurrentExpectedEnd(terms))
            {
                return RentalChangeDecision.Stale;
            }
        }

        return RentalChangeDecision.Allowed;
    }

    /// <summary>The additional amount of an extension: quantity × rate, rounded once.</summary>
    public static decimal ExtensionAmount(decimal quantity, decimal rate) => Money.Round(quantity * rate);

    /// <summary>The original amount of an agreement: agreed quantity × rate, rounded once.</summary>
    public static decimal OriginalAmount(decimal agreedQuantity, decimal rate) => Money.Round(agreedQuantity * rate);
}

internal enum RentalChangeDecision
{
    Allowed,

    /// <summary>The requester can't decide their own request (409 <c>own_record</c>).</summary>
    OwnRequest,

    /// <summary>Already decided (409 <c>invalid_status</c>).</summary>
    WrongStatus,

    /// <summary>An extension of an agreement already returned (409 <c>invalid_status</c>).</summary>
    AgreementReturned,

    /// <summary>The expected end moved since the extension was requested (409 <c>extension_stale</c>).</summary>
    Stale,
}

/// <summary>
/// The state of a machine's stay on a project, as the project's equipment list shows it. Derived from the machine,
/// the stay and its agreement every time; never stored. The expected end passing never returns a machine.
/// </summary>
internal static class ProjectEquipmentStates
{
    public const string Archived = "Archived";
    public const string UnderMaintenance = "UnderMaintenance";
    public const string Returned = "Returned";
    public const string Ended = "Ended";
    public const string ExtensionPending = "ExtensionPending";
    public const string AwaitingReturn = "AwaitingReturn";
    public const string RentalActive = "RentalActive";
    public const string Assigned = "Assigned";

    /// <param name="agreement">The stay's newest agreement, or <c>null</c> (an owned machine, or a rental without one).</param>
    public static string Of(EquipmentStatus machine, bool stayOpen, RentalTermsRow? agreement, DateOnly today)
    {
        if (machine is EquipmentStatus.Lost or EquipmentStatus.Retired)
        {
            return Archived;
        }

        if (agreement is { Status: RentalAgreementStatus.Returned })
        {
            return Returned;
        }

        if (!stayOpen)
        {
            return Ended;
        }

        if (machine == EquipmentStatus.UnderMaintenance)
        {
            return UnderMaintenance;
        }

        if (agreement is null)
        {
            return Assigned;
        }

        if (RentalAgreementRules.HasPendingExtension(agreement))
        {
            return ExtensionPending;
        }

        return RentalAgreementRules.CurrentExpectedEnd(agreement) < today ? AwaitingReturn : RentalActive;
    }
}
