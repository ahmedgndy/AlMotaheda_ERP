using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>The kinds of line on an owner's (or a machine's) statement. Stored nowhere: built from the records.</summary>
internal static class StatementKinds
{
    /// <summary>Approved work of a usage-billed agreement (gross rental).</summary>
    public const string Usage = "Usage";

    /// <summary>An approved additional charge (transport, mobilisation…) of a usage-billed agreement.</summary>
    public const string Charge = "Charge";

    /// <summary>Approved fuel the owner supplied and bills.</summary>
    public const string OwnerFuel = "OwnerFuel";

    public const string Deduction = "Deduction";

    /// <summary>The part of a posted owner payment that settles this agreement.</summary>
    public const string Payment = "Payment";

    /// <summary>An approved rental invoice (equipment cost) of an agreement made before usage billing.</summary>
    public const string LegacyInvoice = "LegacyInvoice";

    /// <summary>The payment of a legacy invoice (its one payment, or custody when approved).</summary>
    public const string LegacyPayment = "LegacyPayment";

    public static IReadOnlyList<string> All { get; } = [Usage, Charge, OwnerFuel, Deduction, Payment, LegacyInvoice, LegacyPayment];
}

/// <summary>Whether an agreement's net is paid. Derived, never stored.</summary>
internal static class OwnerPaymentStates
{
    public const string Unpaid = "Unpaid";
    public const string Partial = "Partial";
    public const string Paid = "Paid";

    public static IReadOnlyList<string> All { get; } = [Unpaid, Partial, Paid];

    public static string Of(OwnerBalance balance) =>
        balance.Net <= 0 || balance.Remaining <= 0 ? Paid : balance.Paid > 0 ? Partial : Unpaid;
}

/// <summary>
/// One line of a statement, traceable to its record (<paramref name="Kind"/> + <paramref name="RecordId"/>).
/// <paramref name="Owed"/> raises what the owner is owed (work, charges, fuel, legacy invoices); <paramref name="Settled"/>
/// lowers it (deductions, payments). <paramref name="Counts"/> is false for records waiting for review or rejected or
/// reversed: they are listed but never in a total.
/// </summary>
internal sealed record StatementLine(
    string Kind,
    int RecordId,
    DateOnly Date,
    int ProjectId,
    int AgreementId,
    string AgreementNumber,
    int EquipmentId,
    string AssetNo,
    string EquipmentNameAr,
    int OwnerId,
    string Description,
    decimal? Quantity,
    string? Unit,
    decimal? Rate,
    decimal Owed,
    decimal Settled,
    string Status,
    bool Counts,
    int? PaymentRequestId = null,
    int? EquipmentCostId = null);

/// <summary>Which lines a statement takes. Every filter is optional.</summary>
internal sealed record LedgerFilter(
    int? OwnerId = null,
    int? EquipmentId = null,
    int? ProjectId = null,
    int? AgreementId = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? Kind = null);

/// <summary>
/// The one place that reads an owner's money: statements, balances, totals of an owner or a machine, deduction and
/// payment limits and the project's equipment cost all come from <see cref="LinesAsync"/> and
/// <see cref="Balance(IEnumerable{StatementLine})"/>, so no two screens can disagree and nothing is counted twice.
/// </summary>
internal static class OwnerLedger
{
    public static OwnerBalance Balance(IEnumerable<StatementLine> lines)
    {
        decimal rental = 0, charges = 0, fuel = 0, deductions = 0, paid = 0;
        foreach (var line in lines.Where(line => line.Counts))
        {
            switch (line.Kind)
            {
                case StatementKinds.Usage:
                case StatementKinds.LegacyInvoice:
                    rental += line.Owed;
                    break;
                case StatementKinds.Charge:
                    charges += line.Owed;
                    break;
                case StatementKinds.OwnerFuel:
                    fuel += line.Owed;
                    break;
                case StatementKinds.Deduction:
                    deductions += line.Settled;
                    break;
                case StatementKinds.Payment:
                case StatementKinds.LegacyPayment:
                    paid += line.Settled;
                    break;
            }
        }

        return new OwnerBalance(rental, charges, fuel, deductions, paid);
    }

    /// <summary>Approved amounts waiting for nothing but payment are counted; this is what waits for review.</summary>
    public static decimal PendingReview(IEnumerable<StatementLine> lines) =>
        lines.Where(line => line.Status == nameof(RecordStatus.Recorded) || line.Status == nameof(RentalChangeStatus.Requested))
            .Sum(line => line.Owed - line.Settled);

    /// <summary>The lines matching <paramref name="filter"/>, oldest first. Small per owner: loaded and merged in memory.</summary>
    public static async Task<List<StatementLine>> LinesAsync(FleetDbContext db, LedgerFilter filter, CancellationToken cancellationToken)
    {
        var agreements = Agreements(db, filter);
        var info = await agreements
            .Select(agreement => new
            {
                agreement.Id,
                agreement.Number,
                agreement.ProjectId,
                agreement.EquipmentId,
                agreement.Equipment.AssetNo,
                agreement.Equipment.NameAr,
                agreement.OwnerId,
                agreement.PricingMethod,
                agreement.RateBasis,
                agreement.CustomUnit,
            })
            .ToDictionaryAsync(agreement => agreement.Id, cancellationToken);
        if (info.Count == 0)
        {
            return [];
        }

        var ids = info.Keys.ToArray();
        var lines = new List<StatementLine>();

        StatementLine Line(string kind, int recordId, DateOnly date, int agreementId, string description, decimal? quantity, string? unit,
            decimal? rate, decimal owed, decimal settled, string status, bool counts, int? requestId = null, int? costId = null)
        {
            var agreement = info[agreementId];
            return new StatementLine(kind, recordId, date, agreement.ProjectId, agreementId, agreement.Number, agreement.EquipmentId, agreement.AssetNo,
                agreement.NameAr, agreement.OwnerId, description, quantity, unit, rate, owed, settled, status, counts, requestId, costId);
        }

        if (Wants(filter, StatementKinds.Usage))
        {
            var usage = await db.EquipmentUsages.AsNoTracking()
                .Where(row => ids.Contains(row.AgreementId))
                .Where(row => (filter.From == null || row.WorkDate >= filter.From) && (filter.To == null || row.WorkDate <= filter.To))
                .ToListAsync(cancellationToken);
            lines.AddRange(usage.Select(row => Line(
                StatementKinds.Usage, row.Id, row.WorkDate, row.AgreementId, Describe(row), UsagePricing.BillableQuantity(row.Method, new UsageQuantity(row.Quantity, row.Hours, row.Minutes)),
                UnitOf(row.Method, info[row.AgreementId].CustomUnit), row.Rate, row.Amount, 0, row.Status.ToString(), row.Status == RecordStatus.Approved)));
        }

        if (Wants(filter, StatementKinds.Charge))
        {
            var usageBilled = info.Values.Where(agreement => agreement.PricingMethod != null).Select(agreement => agreement.Id).ToArray();
            var charges = await db.EquipmentRentalChanges.AsNoTracking()
                .Where(change => usageBilled.Contains(change.AgreementId) && change.Kind == RentalChangeKind.Charge)
                .ToListAsync(cancellationToken);
            lines.AddRange(charges
                .Select(change => (change, date: DateOnly.FromDateTime(change.RequestedAt)))
                .Where(pair => (filter.From == null || pair.date >= filter.From) && (filter.To == null || pair.date <= filter.To))
                .Select(pair => Line(
                    StatementKinds.Charge, pair.change.Id, pair.date, pair.change.AgreementId,
                    (pair.change.ChargeType?.ToString() ?? "Charge") + ": " + pair.change.Reason, null, null, null, pair.change.Amount, 0,
                    pair.change.Status.ToString(), pair.change.Status == RentalChangeStatus.Approved)));
        }

        if (Wants(filter, StatementKinds.OwnerFuel))
        {
            var fuel = await db.EquipmentFuelRecords.AsNoTracking()
                .Where(row => ids.Contains(row.AgreementId) && row.Posting == FuelPosting.OwnerStatement)
                .Where(row => (filter.From == null || row.FuelDate >= filter.From) && (filter.To == null || row.FuelDate <= filter.To))
                .ToListAsync(cancellationToken);
            lines.AddRange(fuel.Select(row => Line(
                StatementKinds.OwnerFuel, row.Id, row.FuelDate, row.AgreementId, row.SuppliedBy ?? "Fuel", row.Liters, MeasurementUnits.Liter,
                row.PricePerLiter, row.Amount ?? 0, 0, row.Status.ToString(), row.Status == RecordStatus.Approved)));
        }

        if (Wants(filter, StatementKinds.Deduction))
        {
            var deductions = await db.EquipmentDeductions.AsNoTracking()
                .Where(row => ids.Contains(row.AgreementId))
                .Where(row => (filter.From == null || row.DeductionDate >= filter.From) && (filter.To == null || row.DeductionDate <= filter.To))
                .ToListAsync(cancellationToken);
            lines.AddRange(deductions.Select(row => Line(
                StatementKinds.Deduction, row.Id, row.DeductionDate, row.AgreementId, row.Reason, null, null, null, 0, row.Amount,
                row.Status.ToString(), row.Status == RecordStatus.Approved)));
        }

        if (Wants(filter, StatementKinds.Payment))
        {
            var payments = await db.EquipmentOwnerPaymentAllocations.AsNoTracking()
                .Where(allocation => ids.Contains(allocation.AgreementId))
                .Where(allocation => (filter.From == null || allocation.Payment.PaidOn >= filter.From) && (filter.To == null || allocation.Payment.PaidOn <= filter.To))
                .Select(allocation => new
                {
                    allocation.PaymentId,
                    allocation.AgreementId,
                    allocation.Amount,
                    allocation.Payment.PaidOn,
                    allocation.Payment.Method,
                    allocation.Payment.Reference,
                    allocation.Payment.PaymentRequestId,
                    Voided = allocation.Payment.VoidedAt != null,
                })
                .ToListAsync(cancellationToken);
            lines.AddRange(payments.Select(row => Line(
                StatementKinds.Payment, row.PaymentId, row.PaidOn, row.AgreementId, row.Method + (row.Reference is null ? "" : " " + row.Reference),
                null, null, null, 0, row.Amount, row.Voided ? "Voided" : "Paid", !row.Voided, row.PaymentRequestId)));
        }

        if (Wants(filter, StatementKinds.LegacyInvoice) || Wants(filter, StatementKinds.LegacyPayment))
        {
            var legacy = info.Values.Where(agreement => agreement.PricingMethod == null).Select(agreement => agreement.Id).ToArray();
            var invoices = await db.EquipmentCosts.AsNoTracking()
                .Where(cost => cost.RentalAgreementId != null && legacy.Contains(cost.RentalAgreementId.Value) && cost.Type == EquipmentCostType.Rental)
                .Where(cost => (filter.From == null || cost.CostDate >= filter.From) && (filter.To == null || cost.CostDate <= filter.To))
                .Select(cost => new
                {
                    cost.Id,
                    AgreementId = cost.RentalAgreementId!.Value,
                    cost.CostDate,
                    cost.Status,
                    cost.Channel,
                    cost.Quantity,
                    cost.Rate,
                    cost.InvoiceNo,
                    cost.PaidOn,
                    Amount = cost.Amount + (cost.Adjustments.Where(adjustment => adjustment.Status == AdjustmentStatus.Approved).Sum(adjustment => (decimal?)adjustment.Amount) ?? 0),
                })
                .ToListAsync(cancellationToken);
            foreach (var cost in invoices)
            {
                var approved = cost.Status == EquipmentCostStatus.Approved;
                if (Wants(filter, StatementKinds.LegacyInvoice))
                {
                    lines.Add(Line(StatementKinds.LegacyInvoice, cost.Id, cost.CostDate, cost.AgreementId, cost.InvoiceNo ?? "Rental invoice", cost.Quantity,
                        info[cost.AgreementId].RateBasis?.ToString(), cost.Rate, cost.Amount, 0, cost.Status.ToString(), approved, costId: cost.Id));
                }

                // Custody money counts as paid once approved; credit when its payment is recorded (EquipmentCostSettlement).
                var paidOn = cost.Channel == CostChannel.Custody ? cost.CostDate : cost.PaidOn;
                if (approved && paidOn is { } on && Wants(filter, StatementKinds.LegacyPayment))
                {
                    lines.Add(Line(StatementKinds.LegacyPayment, cost.Id, on, cost.AgreementId, cost.Channel.ToString(), null, null, null, 0, cost.Amount,
                        "Paid", true, costId: cost.Id));
                }
            }
        }

        return lines.OrderBy(line => line.Date).ThenBy(line => line.Settled > 0 ? 1 : 0).ThenBy(line => line.RecordId).ToList();
    }

    /// <summary>Each agreement's balance from these lines (approved records only).</summary>
    public static Dictionary<int, OwnerBalance> ByAgreement(IEnumerable<StatementLine> lines) =>
        lines.GroupBy(line => line.AgreementId).ToDictionary(group => group.Key, Balance);

    /// <summary>The whole balance of one agreement, for a deduction or a payment check (no date filter).</summary>
    public static async Task<OwnerBalance> AgreementBalanceAsync(FleetDbContext db, int agreementId, CancellationToken cancellationToken) =>
        Balance(await LinesAsync(db, new LedgerFilter(AgreementId: agreementId), cancellationToken));

    private static IQueryable<EquipmentRentalAgreement> Agreements(FleetDbContext db, LedgerFilter filter)
    {
        var query = db.EquipmentRentalAgreements.AsNoTracking();
        if (filter.OwnerId is { } ownerId)
        {
            query = query.Where(agreement => agreement.OwnerId == ownerId);
        }

        if (filter.EquipmentId is { } equipmentId)
        {
            query = query.Where(agreement => agreement.EquipmentId == equipmentId);
        }

        if (filter.ProjectId is { } projectId)
        {
            query = query.Where(agreement => agreement.ProjectId == projectId);
        }

        if (filter.AgreementId is { } agreementId)
        {
            query = query.Where(agreement => agreement.Id == agreementId);
        }

        return query;
    }

    private static bool Wants(LedgerFilter filter, string kind) => filter.Kind is null || filter.Kind == kind;

    private static string Describe(EquipmentUsage row)
    {
        var text = row.Method == PricingMethod.Hour ? $"{row.Hours}h {row.Minutes:00}m" : row.Method.ToString();
        return row.OperatorName is null ? text : $"{text} · {row.OperatorName}";
    }

    /// <summary>The unit a quantity of this method is in, for display.</summary>
    public static string? UnitOf(PricingMethod method, string? customUnit) => method switch
    {
        PricingMethod.Day => "Day",
        PricingMethod.HalfDay => "HalfDay",
        PricingMethod.Hour => "Hour",
        PricingMethod.Trip => "Trip",
        PricingMethod.Month => "Month",
        PricingMethod.Custom => customUnit,
        _ => null,
    };
}
