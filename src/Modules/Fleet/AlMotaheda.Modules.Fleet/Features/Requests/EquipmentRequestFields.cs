using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.Rentals;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Fleet.Features.Requests;

/// <summary>The equipment request form, as sent on submit and on resubmit after a return.</summary>
internal sealed record EquipmentRequestForm(
    string? Kind,
    int? EquipmentId,
    string? NameAr,
    string? NameEn,
    string? Category,
    string? TypeName,
    string? SerialNo,
    int? ProjectItemId,
    string? StartDate,
    string? StartTime,
    string? ExpectedEndDate,
    string? ExpectedEndTime,
    int? ResponsibleUserId,
    string? OperatorName,
    int? SupplierId,
    string? ContractNo,
    string? RateBasis,
    decimal? Rate,
    decimal? AgreedQuantity,
    int? PriceItemId,
    string? PriceJustification,
    decimal? EstimatedFuelCost,
    string? Notes,
    Guid? IdempotencyKey = null,
    string? RowVersion = null,
    string? Funding = null);

/// <summary>The form after validation. Only the columns of its kind are set.</summary>
internal sealed record EquipmentRequestFields(
    EquipmentRequestKind Kind,
    int? EquipmentId,
    string? NameAr,
    string? NameEn,
    EquipmentCategory? Category,
    string? TypeName,
    string? SerialNo,
    int ProjectItemId,
    DateOnly StartDate,
    TimeOnly? StartTime,
    DateOnly? ExpectedEndDate,
    TimeOnly? ExpectedEndTime,
    int? ResponsibleUserId,
    string? OperatorName,
    int? SupplierId,
    string? ContractNo,
    RateBasis? RateBasis,
    decimal? Rate,
    decimal? AgreedQuantity,
    decimal? EstimatedAmount,
    int? PriceItemId,
    string? PriceJustification,
    decimal? EstimatedFuelCost,
    string? Notes,
    RequestFunding Funding = RequestFunding.Credit)
{
    /// <summary>
    /// Checks the form on its own (no database). The start may be in the future (a machine needed next week); an
    /// approval starts it on that day. A rental names its lessor, its basis (hour, day or month), the quoted rate and
    /// the billable quantity in that basis: never derived from the dates, never converted between bases.
    /// </summary>
    public static EquipmentRequestFields? Validate(EquipmentRequestForm form, DateOnly today, ValidationErrors errors)
    {
        var kind = Input.RequiredName<EquipmentRequestKind>(form.Kind, errors, "kind");

        if (form.ProjectItemId is null or < 1)
        {
            errors.Add("projectItemId", "Choose the work item the machine is for.");
        }

        var startDate = Input.RequiredDate(form.StartDate, errors, "startDate", "The start date");
        var startTime = TimeInput.Optional(form.StartTime, errors, "startTime", "The start time");
        var expectedEnd = Input.OptionalDate(form.ExpectedEndDate, errors, "expectedEndDate", "The expected end");
        var expectedEndTime = TimeInput.Optional(form.ExpectedEndTime, errors, "expectedEndTime", "The expected end time");

        if (startDate is { } start && start < today.AddDays(-30))
        {
            errors.Add("startDate", "A request is for a machine needed now or later, not more than 30 days ago.");
        }

        if (startDate is { } from && expectedEnd is { } to && to < from)
        {
            errors.Add("expectedEndDate", "The expected end can't be before the start date.");
        }

        if (expectedEndTime is not null && expectedEnd is null)
        {
            errors.Add("expectedEndTime", "Give the expected end date with its time.");
        }

        TimeInput.CheckOrder(startDate, startTime, expectedEnd, expectedEndTime, errors, "expectedEndTime");

        if (form.ResponsibleUserId is < 1)
        {
            errors.Add("responsibleUserId", "responsibleUserId is not valid.");
        }

        var operatorName = Input.OptionalText(form.OperatorName, EquipmentAssignmentConfiguration.OperatorNameMaxLength, errors, "operatorName", "The operator name");
        var notes = Input.OptionalText(form.Notes, EquipmentRequestConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var fuelEstimate = NumberInput.OptionalMoney(form.EstimatedFuelCost, errors, "estimatedFuelCost", "The fuel estimate");
        var justification = Input.OptionalText(form.PriceJustification, EquipmentRequestConfiguration.NoteMaxLength, errors, "priceJustification", "The justification");
        var funding = RequestFunding.Credit;
        if (Input.Clean(form.Funding) is { } fundingText && !Input.TryParseName(fundingText, out funding))
        {
            errors.Add("funding", "funding must be Credit or Custody.");
        }

        int? equipmentId = null;
        string? nameAr = null, nameEn = null, typeName = null, serialNo = null;
        EquipmentCategory? category = null;
        int? supplierId = null;
        string? contractNo = null;
        RateBasis? basis = null;
        decimal? rate = null, quantity = null, estimatedAmount = null;

        var needsNewMachine = kind == EquipmentRequestKind.NewCompanyEquipment
                              || (kind == EquipmentRequestKind.Rental && form.EquipmentId is null);
        if (kind == EquipmentRequestKind.CompanyEquipment || (kind == EquipmentRequestKind.Rental && form.EquipmentId is not null))
        {
            if (form.EquipmentId is null or < 1)
            {
                errors.Add("equipmentId", "Choose the machine from the register.");
            }
            else
            {
                equipmentId = form.EquipmentId;
            }
        }
        else if (kind == EquipmentRequestKind.NewCompanyEquipment && form.EquipmentId is not null)
        {
            errors.Add("equipmentId", "A new company machine is not in the register yet: describe it instead of choosing one.");
        }

        if (needsNewMachine)
        {
            nameAr = Input.RequiredText(form.NameAr, EquipmentConfiguration.NameMaxLength, errors, "nameAr", "The Arabic name");
            nameEn = Input.RequiredText(form.NameEn, EquipmentConfiguration.NameMaxLength, errors, "nameEn", "The English name");
            typeName = Input.RequiredText(form.TypeName, EquipmentConfiguration.TypeNameMaxLength, errors, "typeName", "The machine type");
            serialNo = Input.OptionalText(form.SerialNo, EquipmentConfiguration.SerialNoMaxLength, errors, "serialNo", "The serial number");
            category = Input.RequiredName<EquipmentCategory>(form.Category, errors, "category");
            if (category == EquipmentCategory.Vehicle)
            {
                errors.Add("category", "Vehicles are registered in the fleet with their plate, not requested as site equipment.");
            }
        }

        if (kind == EquipmentRequestKind.Rental)
        {
            if (form.SupplierId is null or < 1)
            {
                errors.Add("supplierId", "The lessor (supplierId) is required.");
            }
            else
            {
                supplierId = form.SupplierId;
            }

            contractNo = Input.OptionalText(form.ContractNo, EquipmentRentalAgreementConfiguration.ContractNoMaxLength, errors, "contractNo", "The contract number");
            basis = Input.RequiredName<RateBasis>(form.RateBasis, errors, "rateBasis");
            rate = NumberInput.RequiredMoney(form.Rate, errors, "rate", "The rate");
            quantity = NumberInput.RequiredQuantity(form.AgreedQuantity, errors, "agreedQuantity", "The billable quantity");
            if (expectedEnd is null && !errors.Has("expectedEndDate"))
            {
                errors.Add("expectedEndDate", "A rental needs its expected end.");
            }

            if (rate is { } r && quantity is { } q)
            {
                estimatedAmount = RentalAgreementRules.OriginalAmount(q, r);
                if (estimatedAmount <= 0 || estimatedAmount > NumberInput.MaxMoney)
                {
                    errors.Add("agreedQuantity", $"The rental amount must be between 0.01 and {NumberInput.MaxMoney:0.00}.");
                }
            }

            if (form.PriceItemId is < 1)
            {
                errors.Add("priceItemId", "priceItemId is not valid.");
            }
        }
        else if (form.SupplierId is not null || form.RateBasis is not null || form.Rate is not null || form.AgreedQuantity is not null || form.PriceItemId is not null)
        {
            errors.Add("rate", "Rental terms belong to a rental request only.");
        }

        return errors.HasErrors
            ? null
            : new EquipmentRequestFields(
                kind!.Value, equipmentId, nameAr, nameEn, category, typeName, serialNo, form.ProjectItemId!.Value, startDate!.Value, startTime, expectedEnd,
                expectedEndTime, form.ResponsibleUserId, operatorName, supplierId, contractNo, basis, rate, quantity, estimatedAmount,
                kind == EquipmentRequestKind.Rental ? form.PriceItemId : null, justification, fuelEstimate, notes,
                kind == EquipmentRequestKind.Rental ? funding : RequestFunding.Credit);
    }

    public void ApplyTo(EquipmentRequest request)
    {
        request.Kind = Kind;
        request.EquipmentId = EquipmentId;
        request.NameAr = NameAr;
        request.NameEn = NameEn;
        request.Category = Category;
        request.TypeName = TypeName;
        request.SerialNo = SerialNo;
        request.ProjectItemId = ProjectItemId;
        request.StartDate = StartDate;
        request.StartTime = StartTime;
        request.ExpectedEndDate = ExpectedEndDate;
        request.ExpectedEndTime = ExpectedEndTime;
        request.ResponsibleUserId = ResponsibleUserId;
        request.OperatorName = OperatorName;
        request.SupplierId = SupplierId;
        request.ContractNo = ContractNo;
        request.RateBasis = RateBasis;
        request.Rate = Rate;
        request.AgreedQuantity = AgreedQuantity;
        request.EstimatedAmount = EstimatedAmount;
        request.PriceItemId = PriceItemId;
        request.PriceJustification = PriceJustification;
        request.EstimatedFuelCost = EstimatedFuelCost;
        request.Notes = Notes;
        request.Funding = Funding;
    }
}

/// <summary>A rental request's rate compared with Price Control, and whether the request must wait for the Executive.</summary>
internal sealed record RequestPriceCheck(PriceVerdict Verdict, string Unit, bool Gates);

/// <summary>
/// Price Control on a rental request (doc 10, doc 16 sections 3 and 8): the quoted rate per its own basis (an hourly
/// rate with an hourly price item, a daily rate with a daily one; never converted), at the start date, the lessor's own
/// range first. The same policy as every other price: above the range it is refused under <c>Block</c>; otherwise a
/// justification is required, and under <c>ExecutiveApproval</c> a case is opened and the request can't be approved
/// until the Executive approves the price. With no price item, or none in force, the verdict is kept as "no reference"
/// and shown to the approver: never taken as within range.
/// </summary>
internal static class EquipmentRequestPriceControl
{
    /// <returns>The comparison (<c>null</c> when the request names no price item), or a 409 under the Block policy.</returns>
    public static async Task<(RequestPriceCheck? Check, ProblemHttpResult? Problem)> CheckAsync(
        IPriceControl priceControl, EquipmentRequestFields fields, ValidationErrors errors, CancellationToken cancellationToken)
    {
        if (fields.Kind != EquipmentRequestKind.Rental || fields.PriceItemId is not { } priceItemId)
        {
            return (null, null);
        }

        var items = await priceControl.FindItemsAsync([priceItemId], cancellationToken);
        if (!items.TryGetValue(priceItemId, out var item) || !item.IsActive)
        {
            errors.Add("priceItemId", "The price item was not found or is inactive.");
            return (null, null);
        }

        var unit = EquipmentPricing.UnitOf(fields.RateBasis!.Value);
        var verdict = await priceControl.CheckAsync(
            new PriceCheckRequest(priceItemId, fields.SupplierId, fields.StartDate, unit, fields.Rate!.Value, fields.AgreedQuantity!.Value), cancellationToken);
        if (verdict.Result == PriceVerdict.UnitMismatch)
        {
            errors.Add("priceItemId", $"The price item is per {item.Unit}, not per {unit}, so the rate can't be compared.");
            return (null, null);
        }

        if (verdict.IsAboveRange)
        {
            if (verdict.Blocked)
            {
                return (null, FleetProblems.PriceBlocked(fields.Rate!.Value, verdict.MaxPrice ?? 0, unit));
            }

            if (fields.PriceJustification is null)
            {
                errors.Add("priceJustification", $"The rate per {unit} is {verdict.VariancePerUnit:0.00} above the highest reference price {verdict.MaxPrice:0.00}: say why.");
                return (null, null);
            }
        }

        return (new RequestPriceCheck(verdict, unit, verdict.IsAboveRange && verdict.Gates), null);
    }

    /// <summary>Copies the comparison onto the request, as made. A request without a price item is "no reference".</summary>
    public static void Apply(EquipmentRequest request, RequestPriceCheck? check)
    {
        request.PriceCheck = request.Kind == EquipmentRequestKind.Rental ? check?.Verdict.Result ?? PriceVerdict.NoReference : null;
        request.ReferenceMaxPrice = check?.Verdict.MaxPrice;
        request.PriceExceptionId = null;
    }

    /// <summary>Opens the Executive's case for a gated request, in the caller's transaction, after the request has its id.</summary>
    public static async Task OpenCaseAsync(
        IPriceControl priceControl, FleetDbContext db, EquipmentRequest request, RequestPriceCheck check, string machine, int userId, CancellationToken cancellationToken)
    {
        request.PriceExceptionId = await priceControl.OpenExceptionAsync(
            new PriceExceptionDraft(
                PriceExceptionSources.EquipmentRequest, request.Id, request.ProjectId, request.SupplierId, request.PriceItemId!.Value, check.Verdict, check.Unit,
                request.AgreedQuantity!.Value, request.Rate!.Value, request.PriceJustification, $"Rental · {machine} · {request.Number}", request.StartDate, userId),
            SharedTransaction.Of(db),
            cancellationToken);
    }
}
