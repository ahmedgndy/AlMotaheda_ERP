using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

internal sealed record ReviewView(
    string Status, DateTime RecordedAt, FleetPerson RecordedBy, DateTime? DecidedAt, FleetPerson? DecidedBy, string? DecisionNote, DateTime? ReversedAt,
    FleetPerson? ReversedBy, string? ReverseReason, string RowVersion);

/// <param name="PriceStatus">Stage 2: Approved (an approved price, or its case approved), Pending or Rejected in the Price Control Center; null before the price stage.</param>
/// <param name="WaitingFor">The earlier stage this operation still waits for (Registration or Price), or null.</param>
internal sealed record UsageView(
    int Id, DateOnly WorkDate, string? OperatorName, string Method, decimal? Quantity, int? Hours, int? Minutes, decimal? MeterStart, decimal? MeterEnd,
    decimal? Rate, decimal? Amount, string? Notes, ReviewView Review, int? PriceItemId = null, string? PriceItemNameAr = null, string? PriceItemNameEn = null,
    string? PriceUnit = null, string? PriceCheck = null, string? PriceStatus = null, int? PriceExceptionId = null, string? PriceReason = null, string? WaitingFor = null);

internal sealed record FuelView(
    int Id, DateOnly FuelDate, decimal Liters, decimal? PricePerLiter, decimal? Amount, string? SuppliedBy, string PaidBy, bool IncludedInRate,
    string Posting, int? EquipmentCostId, string? Notes, ReviewView Review);

internal sealed record DeductionView(int Id, DateOnly DeductionDate, decimal? Amount, string Reason, string? Notes, bool OverAuthorized, ReviewView Review);

internal sealed record AgreementPaymentView(int PaymentId, int PaymentRequestId, DateOnly PaidOn, decimal Amount, string Method, string? Reference, bool Voided);

/// <summary>
/// <c>GET /api/projects/{pid}/equipment-rentals/{id}/account</c>: a usage-billed agreement's work, fuel, deductions and
/// payments, its balance, what open payment requests already hold and what may be paid now. Money with See money.
/// </summary>
internal sealed record AgreementAccountView(
    int AgreementId,
    string Number,
    int OwnerId,
    string OwnerName,
    string? PricingMethod,
    string? CustomUnit,
    decimal? Rate,
    bool FuelIncluded,
    bool UsageBilled,
    BalanceView? Balance,
    decimal? HeldByOpenRequests,
    decimal? PayableNow,
    IReadOnlyList<UsageView> Usage,
    IReadOnlyList<FuelView> Fuel,
    IReadOnlyList<DeductionView> Deductions,
    IReadOnlyList<AgreementPaymentView>? Payments,
    string RegistrationStatus = "Approved",
    string? WaitingFor = null,
    int? PriceItemId = null);

internal static class AgreementAccounts
{
    public static async Task<AgreementAccountView?> LoadAsync(
        FleetDbContext db, IUserDirectory users, IPaymentRequests requests, int projectId, int agreementId, Security.FleetCaller caller,
        CancellationToken cancellationToken, Projects.Contracts.IPriceControl? prices = null)
    {
        var seesMoney = caller.SeesMoney;
        var callerId = caller.UserId;
        var agreement = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(candidate => candidate.Id == agreementId && candidate.ProjectId == projectId)
            .Select(candidate => new
            {
                candidate.Id, candidate.Number, candidate.OwnerId, OwnerName = db.EquipmentOwners.Where(owner => owner.Id == candidate.OwnerId).Select(owner => owner.Name).FirstOrDefault(),
                candidate.PricingMethod, candidate.CustomUnit, candidate.Rate, candidate.FuelIncluded, candidate.PriceItemId,
                Registration = db.Equipment.Where(machine => machine.Id == candidate.EquipmentId).Select(machine => machine.RegistrationStatus).First(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (agreement is null)
        {
            return null;
        }

        var usage = await db.EquipmentUsages.AsNoTracking().Where(row => row.AgreementId == agreementId).OrderBy(row => row.WorkDate).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        var fuel = await db.EquipmentFuelRecords.AsNoTracking().Where(row => row.AgreementId == agreementId).OrderBy(row => row.FuelDate).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        var deductions = await db.EquipmentDeductions.AsNoTracking().Where(row => row.AgreementId == agreementId).OrderBy(row => row.DeductionDate).ThenBy(row => row.Id).ToListAsync(cancellationToken);

        var reviewed = usage.Cast<IReviewedRecord>().Concat(fuel).Concat(deductions).ToList();
        var people = await Lookups.UsersAsync(
            users, reviewed.SelectMany(row => new[] { (int?)row.RecordedBy, row.DecidedBy, row.ReversedBy }), cancellationToken);

        ReviewView Review(IReviewedRecord row, DateTime recordedAt) => new(
            row.Status.ToString(), recordedAt, FleetPerson.From(row.RecordedBy, people), row.DecidedAt, FleetPerson.FromOptional(row.DecidedBy, people),
            row.DecisionNote, row.ReversedAt, FleetPerson.FromOptional(row.ReversedBy, people), row.ReverseReason, RowVersions.Format(row.RowVersion));

        // Money is shown with See money, and to the person who recorded the line. The operations of a machine are one shared
        // history (owner request 2026-12-14): everyone who records them on the project sees each day's rate and amount.
        bool Shows(IReviewedRecord row) => seesMoney || row.RecordedBy == callerId || (row is EquipmentUsage && caller.CanRecordCosts);

        // Stage 2 of each operation: its Price Control item and where its price stands.
        var priceStates = await UsagePrice.StatesAsync(prices, usage, cancellationToken);
        var itemIds = usage.Where(row => row.PriceItemId is not null).Select(row => row.PriceItemId!.Value).Distinct().ToList();
        var priceItems = prices is null || itemIds.Count == 0
            ? new Dictionary<int, Projects.Contracts.PriceItemRef>()
            : await prices.FindItemsAsync(itemIds, cancellationToken);
        UsageView Usage(EquipmentUsage row)
        {
            var item = row.PriceItemId is { } itemId ? priceItems.GetValueOrDefault(itemId) : null;
            var priceStatus = UsagePrice.Status(row, priceStates);
            var waiting = row.Status is RecordStatus.Recorded
                ? Reviews.ReviewRules.Waiting(agreement.Registration, priceStatus is "Pending" or "Rejected")?.ToString()
                : null;
            return new UsageView(row.Id, row.WorkDate, row.OperatorName, row.Method.ToString(), row.Quantity, row.Hours, row.Minutes, row.MeterStart,
                row.MeterEnd, Shows(row) ? row.Rate : null, Shows(row) ? row.Amount : null, row.Notes, Review(row, row.RecordedAt), row.PriceItemId,
                item?.NameAr, item?.NameEn, item?.Unit, row.PriceCheck, priceStatus, row.PriceExceptionId, row.PriceReason, waiting);
        }

        BalanceView? balance = null;
        decimal? held = null, payable = null;
        List<AgreementPaymentView>? payments = null;
        if (seesMoney)
        {
            var lines = await OwnerLedger.LinesAsync(db, new LedgerFilter(AgreementId: agreementId), cancellationToken);
            var owed = OwnerLedger.Balance(lines);
            balance = BalanceView.Of(owed, OwnerLedger.PendingReview(lines));
            held = (await OwnerHolds.HeldAsync(db, requests, [agreementId], cancellationToken)).GetValueOrDefault(agreementId);
            payable = owed.PayableNow(held.Value);
            payments = await db.EquipmentOwnerPaymentAllocations.AsNoTracking().Where(allocation => allocation.AgreementId == agreementId)
                .OrderBy(allocation => allocation.Payment.PaidOn)
                .Select(allocation => new AgreementPaymentView(allocation.PaymentId, allocation.Payment.PaymentRequestId, allocation.Payment.PaidOn, allocation.Amount,
                    allocation.Payment.Method, allocation.Payment.Reference, allocation.Payment.VoidedAt != null))
                .ToListAsync(cancellationToken);
        }

        return new AgreementAccountView(
            agreement.Id, agreement.Number, agreement.OwnerId, agreement.OwnerName ?? "", agreement.PricingMethod?.ToString(), agreement.CustomUnit,
            seesMoney ? agreement.Rate : null, agreement.FuelIncluded, agreement.PricingMethod is not null, balance, held, payable,
            usage.Select(Usage).ToList(),
            fuel.Select(row => new FuelView(row.Id, row.FuelDate, row.Liters, Shows(row) ? row.PricePerLiter : null, Shows(row) ? row.Amount : null, row.SuppliedBy,
                row.PaidBy.ToString(), row.IncludedInRate, row.Posting.ToString(), row.EquipmentCostId, row.Notes, Review(row, row.RecordedAt))).ToList(),
            deductions.Select(row => new DeductionView(row.Id, row.DeductionDate, Shows(row) ? row.Amount : null, row.Reason, row.Notes, row.OverAuthorized,
                Review(row, row.RecordedAt))).ToList(),
            payments,
            agreement.Registration.ToString(),
            Reviews.ReviewRules.Waiting(agreement.Registration)?.ToString(),
            agreement.PriceItemId);
    }
}

/// <summary>What open payment requests hold on agreements, read in the caller's transaction or a short read one.</summary>
internal static class OwnerHolds
{
    public static async Task<IReadOnlyDictionary<int, decimal>> HeldAsync(
        FleetDbContext db, IPaymentRequests requests, IReadOnlyCollection<int> agreementIds, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await requests.ReservedAsync(OwnerPaymentCodes.RecordType, agreementIds, SharedTransaction.Of(db), cancellationToken);
        }

        await using var read = await db.Database.BeginTransactionAsync(cancellationToken);
        var held = await requests.ReservedAsync(OwnerPaymentCodes.RecordType, agreementIds, SharedTransaction.Of(db), cancellationToken);
        await read.CommitAsync(cancellationToken);
        return held;
    }
}

/// <summary>The Finance codes of owner payments (added to the Finance lists and their CHECKs by migration).</summary>
internal static class OwnerPaymentCodes
{
    public const string SourceType = PaymentSourceTypes.EquipmentOwnerPayment;
    public const string PayeeType = PayeeTypes.EquipmentOwner;
    public const string Purpose = PaymentPurposes.EquipmentRental;
    public const string RecordType = PaidRecordTypes.EquipmentRentalAgreement;
}
