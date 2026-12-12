using AlMotaheda.Modules.Projects.Contracts;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>What an owner is owed, from posted (approved) records only. Pending records are shown apart, never counted.</summary>
/// <param name="Rental">Approved usage: the machine's work at the frozen rates (the gross rental).</param>
/// <param name="Charges">Approved additional charges: transport, mobilisation, damage…</param>
/// <param name="OwnerFuel">Approved fuel the owner supplied and bills separately. Fuel included in the rate or paid by the company is never here.</param>
/// <param name="Deductions">Approved deductions.</param>
/// <param name="Paid">Posted payments (paid Finance requests), reversals already taken out.</param>
internal sealed record OwnerBalance(decimal Rental, decimal Charges, decimal OwnerFuel, decimal Deductions, decimal Paid)
{
    public static readonly OwnerBalance Zero = new(0, 0, 0, 0, 0);

    /// <summary>Gross = rental + charges + owner-billed fuel: preserved whatever is deducted.</summary>
    public decimal Gross => Money.Round(Rental + Charges + OwnerFuel);

    /// <summary>Net = gross − approved deductions.</summary>
    public decimal Net => Money.Round(Gross - Deductions);

    /// <summary>Remaining = net − posted payments. Negative only if an authorised adjustment over-deducted.</summary>
    public decimal Remaining => Money.Round(Net - Paid);

    public static OwnerBalance operator +(OwnerBalance a, OwnerBalance b) =>
        new(a.Rental + b.Rental, a.Charges + b.Charges, a.OwnerFuel + b.OwnerFuel, a.Deductions + b.Deductions, a.Paid + b.Paid);

    /// <summary>
    /// A new deduction may take at most what is still eligible: net of earlier deductions, less what is already paid
    /// (money paid can't be deducted afterwards). Above that only an authorised adjustment is allowed.
    /// </summary>
    public decimal DeductibleNow => Math.Max(0, Remaining);

    /// <summary>A new payment may take at most the remaining balance less what open payment requests already hold.</summary>
    public decimal PayableNow(decimal heldByOpenRequests) => Math.Max(0, Money.Round(Remaining - heldByOpenRequests));
}

/// <summary>How fuel for a rented machine was supplied and paid. Stored by name.</summary>
internal enum FuelPaidBy
{
    /// <summary>The company bought it (treasury, custody): a company equipment cost on the project, never on the owner's statement.</summary>
    Company,

    /// <summary>The owner supplied it and bills it as a separate charge on the owner's statement.</summary>
    Owner,

    /// <summary>Another party (a client, a subcontractor): consumption only, no payable here.</summary>
    Other,
}

/// <summary>Where a fuel record's money goes. Consumption (litres) is reported for every record, whatever this says.</summary>
internal enum FuelPosting
{
    /// <summary>Included in the rental rate, or paid by another party: litres only, no money.</summary>
    ConsumptionOnly,

    /// <summary>Owner-billed: a charge on the owner's statement (and project equipment cost through it).</summary>
    OwnerStatement,

    /// <summary>Company-paid: a company equipment fuel cost on the project, from the real payment source.</summary>
    CompanyCost,
}

internal static class FuelRules
{
    /// <summary>One answer to "does this fuel create money, and where", so fuel is never counted twice.</summary>
    public static FuelPosting PostingOf(FuelPaidBy paidBy, bool includedInRate) => (paidBy, includedInRate) switch
    {
        (_, true) => FuelPosting.ConsumptionOnly,
        (FuelPaidBy.Owner, false) => FuelPosting.OwnerStatement,
        (FuelPaidBy.Company, false) => FuelPosting.CompanyCost,
        _ => FuelPosting.ConsumptionOnly,
    };
}
