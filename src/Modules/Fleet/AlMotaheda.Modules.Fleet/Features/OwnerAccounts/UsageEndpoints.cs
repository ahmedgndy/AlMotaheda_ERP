using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Finance.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.Reviews;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>
/// Usage, fuel and deductions of a usage-billed rental agreement, and their review. Recording needs equipment Create or
/// Edit; an active Executive's record counts at once, anyone else's waits for an equipment approver who is not the
/// recorder (owner decision, 2026-12-12). Approved records change only through an audited reversal. The server computes
/// every amount; a resend with the same <c>idempotencyKey</c> answers with the account and creates nothing.
/// </summary>
internal static class UsageEndpoints
{
    /// <param name="PriceItemId">The Price Control item the rate is priced by; the rental's own item when left out.</param>
    /// <param name="Rate">The rate per unit: an approved price, or a proposal with <paramref name="PriceReason"/>; the rental's agreed rate when left out.</param>
    internal sealed record UsageRequest(
        Guid? IdempotencyKey, string? WorkDate, string? OperatorName, decimal? Quantity, int? Hours, int? Minutes, decimal? MeterStart, decimal? MeterEnd,
        string? Notes, int? PriceItemId = null, decimal? Rate = null, string? PriceReason = null);

    internal sealed record FuelRequest(
        Guid? IdempotencyKey, string? FuelDate, decimal? Liters, decimal? PricePerLiter, string? SuppliedBy, string? PaidBy, bool? IncludedInRate,
        string? Channel, int? SupplierId, string? Notes);

    internal sealed record DeductionRequest(Guid? IdempotencyKey, string? DeductionDate, decimal? Amount, string? Reason, string? Notes);

    internal sealed record ReviewRequest(string? Note, string? RowVersion);

    /// <summary>A recorder's correction of returned (or rejected) work: the same fields as recording it.</summary>
    internal sealed record UsageCorrectionRequest(
        string? WorkDate, string? OperatorName, decimal? Quantity, int? Hours, int? Minutes, decimal? MeterStart, decimal? MeterEnd, string? Notes, string? RowVersion,
        int? PriceItemId = null, decimal? Rate = null, string? PriceReason = null);

    public static void Map(IEndpointRouteBuilder api)
    {
        const string agreement = "/projects/{projectId:int}/equipment-rentals/{agreementId:int}";

        api.MapGet(agreement + "/account", AccountAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentRentalAccount")
            .WithSummary("A usage-billed rental's work, fuel, deductions and payments, with its balance and what may be paid now (money with See money)");

        api.MapGet("/equipment-rate-items", RateItemsAsync)
            .RequireAnyPermission((FleetPermissions.Module, PermissionAction.View), (FleetPermissions.Module, PermissionAction.Create))
            .WithName("ListEquipmentRateItems")
            .WithSummary("The Price Control items of equipment rental (\"Excavator daily rate\", per Day) with the approved price in force on a date (default today): what an operation's rate is picked from or proposed against");

        api.MapPost(agreement + "/usage", RecordUsageAsync)
            .WithName("RecordEquipmentUsage")
            .WithSummary("Record a machine's work in the agreement's pricing method (days, half-days, hours+minutes, trips, units, or the fixed amount) at a rate priced by its Price Control item (priceItemId, rate; priceReason for a rate that is not an approved price, which opens a price case). The rate and amount are frozen on the entry");

        api.MapPost(agreement + "/fuel", RecordFuelAsync)
            .WithName("RecordEquipmentFuel")
            .WithSummary("Record fuel for a rented machine: litres always; money only when not included in the rate — owner-billed on the owner's statement, company-paid as an equipment cost");

        api.MapPost(agreement + "/deductions", RecordDeductionAsync)
            .WithName("RecordEquipmentDeduction")
            .WithSummary("Record a deduction from what the owner is owed on the agreement (at most what is still owed, unless an active Executive authorises more)");

        foreach (var kind in new[] { "usage", "fuel", "deductions" })
        {
            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/approve", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log,
                    CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Approved, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, executives, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"ApproveEquipment{Name(kind)}")
                .WithSummary($"Stage 3: approve a {kind} record (an Accountant or Executive, not the recorder; first decision is final; stages 1 and 2 approved first). 403 financial_reviewer_required; 409 own_record, already_decided, earlier_stage_pending");

            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/reject", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log,
                    CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Rejected, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, executives, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"RejectEquipment{Name(kind)}")
                .WithSummary($"Stage 3: reject a {kind} record with a reason (an Accountant or Executive, not the recorder)");

            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/reverse", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log,
                    CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Reversed, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, executives, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"ReverseEquipment{Name(kind)}")
                .WithSummary($"Reverse an approved {kind} record with a reason (audited; it stops counting). 409 would_overpay when the owner was already paid for it");
        }
    }

    /// <summary>Stage 3 for usage only: return it to its recorder for correction, and the recorder's correction.</summary>
    public static void MapCorrections(IEndpointRouteBuilder api)
    {
        const string usage = "/projects/{projectId:int}/equipment-rentals/{agreementId:int}/usage/{recordId:int}";
        api.MapPost(usage + "/return", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log,
                CancellationToken cancellationToken) =>
                ReviewAsync("usage", RecordStatus.CorrectionRequested, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, executives, clock, log,
                    cancellationToken))
            .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
            .WithName("ReturnEquipmentUsage")
            .WithSummary("Stage 3: return a usage record to its recorder for correction, with comments (an Accountant or Executive, not the recorder)");

        api.MapPut(usage, CorrectUsageAsync)
            .WithName("CorrectEquipmentUsage")
            .WithSummary("The recorder corrects a returned or rejected usage record: it is priced again and waits for review again (equipment Create or Edit). 409 invalid_status");
    }

    private static string Name(string kind) => kind switch { "usage" => "Usage", "fuel" => "Fuel", _ => "Deduction" };

    /// <summary>One equipment-rental price item with its approved price on the asked date (all null when none is approved).</summary>
    internal sealed record RateItemView(int Id, string NameAr, string NameEn, string Unit, decimal? MinPrice, decimal? MaxPrice, decimal? ReferencePrice);

    /// <summary>The Price Control category of equipment rental rates (seeded "تأجير معدات").</summary>
    internal const string RateCategory = "EquipmentRental";

    internal static async Task<Results<Ok<List<RateItemView>>, ValidationProblem>> RateItemsAsync(
        IPriceControl priceControl, CompanyClock clock, CancellationToken cancellationToken, string? date = null)
    {
        var errors = new ValidationErrors();
        var day = Input.OptionalDate(date, errors, "date", "The date") ?? clock.Today;
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var items = await priceControl.ListItemsAsync([RateCategory], day, cancellationToken);
        return TypedResults.Ok(items
            .Select(listing => new RateItemView(listing.Item.Id, listing.Item.NameAr, listing.Item.NameEn, listing.Item.Unit, listing.MinPrice, listing.MaxPrice,
                listing.ReferencePrice))
            .ToList());
    }

    internal static async Task<Results<Ok<AgreementAccountView>, ProblemHttpResult>> AccountAsync(
        int projectId, int agreementId, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        if (await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken) is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        var view = await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller, cancellationToken, Prices(httpContext));
        return view is null ? FleetProblems.RentalNotFound() : TypedResults.Ok(view);
    }

    /// <summary>What a record form needs of its agreement, read once.</summary>
    private sealed record AgreementFacts(
        int Id, int OwnerId, int EquipmentId, PricingMethod? Method, decimal Rate, DateOnly StartDate, DateOnly? ActualReturnDate, bool FuelIncluded,
        StageStatus Registration, int? PriceItemId, string? CustomUnit, int? OwnerSupplierId, string MachineName);

    /// <summary>The shared checks of a record form: caller, project, agreement, date window, key, the Executive.</summary>
    private sealed record Gate(FleetCaller Caller, AgreementFacts Agreement, bool ExecutiveNow)
    {
        /// <summary>Stage 1 is approved: an Executive's own record may count at once (stage order still applies).</summary>
        public bool RegistrationApproved => Agreement.Registration == StageStatus.Approved;
    }

    private static async Task<(Gate? Gate, ProblemHttpResult? Problem)> OpenAsync(
        int projectId, int agreementId, DateOnly? date, string dateField, ValidationErrors errors, HttpContext httpContext, FleetDbContext db,
        IProjectAccess access, IExecutiveCheck executives, CompanyClock clock, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return (null, ApiProblem.ForbiddenResult());
        }

        if (!caller.CanRecordCosts)
        {
            return (null, FleetProblems.RecordingNeedsCreateOrEdit());
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return (null, FleetProblems.ProjectNotFound());
        }

        if (project.WritesBlocked)
        {
            return (null, FleetProblems.CompletedProject());
        }

        var agreement = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(candidate => candidate.Id == agreementId && candidate.ProjectId == projectId)
            .Select(candidate => new AgreementFacts(candidate.Id, candidate.OwnerId, candidate.EquipmentId, candidate.PricingMethod, candidate.Rate,
                candidate.StartDate, candidate.ActualReturnDate, candidate.FuelIncluded,
                db.Equipment.Where(machine => machine.Id == candidate.EquipmentId).Select(machine => machine.RegistrationStatus).First(),
                candidate.PriceItemId, candidate.CustomUnit,
                db.EquipmentOwners.Where(owner => owner.Id == candidate.OwnerId).Select(owner => owner.LegacySupplierId).FirstOrDefault(),
                db.Equipment.Where(machine => machine.Id == candidate.EquipmentId).Select(machine => machine.AssetNo + " " + machine.NameEn).First()))
            .SingleOrDefaultAsync(cancellationToken);
        if (agreement is null)
        {
            return (null, FleetProblems.RentalNotFound());
        }

        if (agreement.Method is null)
        {
            return (null, FleetProblems.WrongStatus("This rental was made before usage billing: it is billed by rental invoices (equipment costs)."));
        }

        if (date is { } day)
        {
            if (day > clock.Today)
            {
                errors.Add(dateField, "The date can't be in the future.");
            }
            else if (day < agreement.StartDate)
            {
                errors.Add(dateField, $"The rental started on {agreement.StartDate:yyyy-MM-dd}.");
            }
            else if (agreement.ActualReturnDate is { } returned && day > returned)
            {
                errors.Add(dateField, $"The machine went back to its owner on {returned:yyyy-MM-dd}.");
            }
        }

        var executiveNow = await FleetExecutive.IsActiveAsync(httpContext.User, executives, cancellationToken);
        return (new Gate(caller, agreement, executiveNow), null);
    }

    private static void ApproveAtOnce(IReviewedRecord record, int userId, DateTime now, string note)
    {
        record.Status = RecordStatus.Approved;
        record.DecidedAt = now;
        record.DecidedBy = userId;
        record.DecisionNote = note;
    }

    internal static async Task<Results<Created<AgreementAccountView>, Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> RecordUsageAsync(
        int projectId, int agreementId, UsageRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users,
        IPaymentRequests requests, IExecutiveCheck executives, IProjectDirectory directory, IPriceControl priceControl, CompanyClock clock, FleetLog log,
        CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var date = Input.RequiredDate(request.WorkDate, errors, "workDate", "The work date");
        var operatorName = Input.OptionalText(request.OperatorName, EquipmentUsageConfiguration.OperatorMaxLength, errors, "operatorName", "The operator");
        var notes = Input.OptionalText(request.Notes, EquipmentUsageConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var priceReason = Input.OptionalText(request.PriceReason, EquipmentUsageConfiguration.NoteMaxLength, errors, "priceReason", "The reason");
        if (request.Rate is <= 0)
        {
            errors.Add("rate", "The rate must be above zero.");
        }
        if (request.MeterStart is < 0 || request.MeterEnd is < 0 || (request.MeterStart is { } start && request.MeterEnd is { } end && end < start))
        {
            errors.Add("meterEnd", "The closing meter reading can't be below the opening one.");
        }

        CheckKey(request.IdempotencyKey, errors);
        var (gate, problem) = await OpenAsync(projectId, agreementId, date, "workDate", errors, httpContext, db, access, executives, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var method = gate!.Agreement.Method!.Value;
        var measure = new UsageQuantity(request.Quantity, request.Hours, request.Minutes);
        foreach (var (field, messages) in UsagePricing.Validate(method, measure))
        {
            errors.Add(field, messages[0]);
        }

        var key = request.IdempotencyKey ?? Guid.Empty;
        if (!errors.HasErrors && await RepeatAsync(db.EquipmentUsages, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        // Stage 2: the rate is priced by its Price Control item (an approved price, or a proposal with its reason).
        var (price, priceProblem) = await UsagePrice.CheckAsync(priceControl, request.PriceItemId ?? gate.Agreement.PriceItemId, request.Rate ?? gate.Agreement.Rate,
            method, gate.Agreement.CustomUnit, measure, date, gate.Agreement.OwnerSupplierId, priceReason, errors, cancellationToken);
        if (priceProblem is not null)
        {
            return priceProblem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var amount = UsagePricing.Amount(method, price!.Rate, measure);
        if (amount <= 0)
        {
            errors.Add("quantity", "The amount comes to zero.");
            return FleetProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(gate.Agreement.OwnerId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        // A fixed agreement is recognised once: one live entry (recorded or approved) at a time.
        if (method == PricingMethod.Fixed
            && await db.EquipmentUsages.AnyAsync(usage => usage.AgreementId == agreementId && (usage.Status == RecordStatus.Recorded || usage.Status == RecordStatus.Approved), cancellationToken))
        {
            return FleetProblems.Conflict(FixedAlreadyRecorded, "This fixed-price agreement already has its amount recorded. Reverse it first to record it again.");
        }

        var now = clock.UtcNow;
        var usage = new EquipmentUsage
        {
            AgreementId = agreementId,
            ProjectId = projectId,
            EquipmentId = gate.Agreement.EquipmentId,
            OwnerId = gate.Agreement.OwnerId,
            WorkDate = date!.Value,
            OperatorName = operatorName,
            Method = method,
            Quantity = method is PricingMethod.Hour or PricingMethod.Fixed ? null : request.Quantity,
            Hours = method == PricingMethod.Hour ? request.Hours : null,
            Minutes = method == PricingMethod.Hour ? request.Minutes : null,
            MeterStart = request.MeterStart,
            MeterEnd = request.MeterEnd,
            Amount = amount,
            Notes = notes,
            IdempotencyKey = key,
            RecordedAt = now,
            RecordedBy = gate.Caller.UserId,
        };
        UsagePrice.Apply(usage, price);

        // An active Executive's own operation counts at once only at an approved price on an approved machine.
        var atOnce = gate.ExecutiveNow && gate.RegistrationApproved && !price.IsProposal;
        if (atOnce)
        {
            ApproveAtOnce(usage, gate.Caller.UserId, now, OwnerAccountRules.ExecutiveAtOnceNote);
        }
        else
        {
            // Stage 3 is financial: the Accountants and Executives review it; the project's managers are told too.
            var finance = (await users.ListActiveAsync([AccessRoles.Accountant, AccessRoles.Executive], cancellationToken)).Select(user => user.Id);
            db.Notify((await directory.ManagerIdsAsync(projectId, cancellationToken)).Concat(finance), gate.Caller.UserId, NoticeTypes.EquipmentCostRecorded, usage, projectId,
                "سجّل {actor} تشغيل معدة مؤجرة — في انتظار المراجعة.", "{actor} recorded rented-equipment work — waiting for review.");
        }

        db.EquipmentUsages.Add(usage);
        if (await SaveAsync(db, transaction, EquipmentUsageConfiguration.IdempotencyKeyIndex, cancellationToken, () =>
            {
                ReviewHistory.Add(db, ReviewStage.Usage, usage.Id, usage.EquipmentId, agreementId, projectId, ReviewAction.Submitted, gate.Caller, now, notes, log);
                if (atOnce)
                {
                    ReviewHistory.Add(db, ReviewStage.Usage, usage.Id, usage.EquipmentId, agreementId, projectId, ReviewAction.ApprovedAtOnce, gate.Caller, now,
                        OwnerAccountRules.ExecutiveAtOnceNote, log);
                }
            },
            // A price-change proposal goes to the Price Control Center in the same transaction.
            price.IsProposal
                ? () => UsagePrice.OpenCaseAsync(priceControl, db, usage, price, gate.Agreement.MachineName, gate.Agreement.OwnerSupplierId, gate.Caller.UserId, cancellationToken)
                : null) is false)
        {
            return await RepeatAsync(db.EquipmentUsages, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, "usage", usage.Id, usage.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller, cancellationToken, Prices(httpContext)))!);
    }

    internal static async Task<Results<Created<AgreementAccountView>, Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> RecordFuelAsync(
        int projectId, int agreementId, FuelRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users,
        IPaymentRequests requests, IExecutiveCheck executives, ISupplierDirectory suppliers, IProjectItems projectItems, IPriceControl priceControl,
        IProjectDirectory directory, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var date = Input.RequiredDate(request.FuelDate, errors, "fuelDate", "The fuel date");
        var liters = NumberInput.RequiredQuantity(request.Liters, errors, "liters", "Litres");
        var price = NumberInput.OptionalMoney(request.PricePerLiter, errors, "pricePerLiter", "The price per litre");
        var paidBy = Input.RequiredName<FuelPaidBy>(request.PaidBy, errors, "paidBy");
        var suppliedBy = Input.OptionalText(request.SuppliedBy, EquipmentFuelRecordConfiguration.SuppliedByMaxLength, errors, "suppliedBy", "Supplied by");
        var notes = Input.OptionalText(request.Notes, EquipmentFuelRecordConfiguration.NotesMaxLength, errors, "notes", "Notes");
        CheckKey(request.IdempotencyKey, errors);
        var (gate, problem) = await OpenAsync(projectId, agreementId, date, "fuelDate", errors, httpContext, db, access, executives, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var included = request.IncludedInRate ?? gate!.Agreement.FuelIncluded;
        var posting = paidBy is { } payer ? FuelRules.PostingOf(payer, included) : FuelPosting.ConsumptionOnly;
        if (posting != FuelPosting.ConsumptionOnly && price is null && !errors.Has("pricePerLiter"))
        {
            errors.Add("pricePerLiter", "Fuel that is paid for needs its price per litre.");
        }

        if (posting == FuelPosting.CompanyCost && !Input.TryParseName<CostChannel>(request.Channel, out _))
        {
            errors.Add("channel", "Say how the company paid: Custody (from the payer's custody) or Credit (a fuel supplier the treasury pays).");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var key = request.IdempotencyKey!.Value;
        if (await RepeatAsync(db.EquipmentFuelRecords, key, agreementId, db, users, requests, projectId, gate!.Caller, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        // Company-paid fuel is an equipment cost in the cost workflow, with the same checks as the cost form.
        EquipmentCostFields? costFields = null;
        CostPriceCheck? priceCheck = null;
        if (posting == FuelPosting.CompanyCost)
        {
            var form = new CreateEquipmentCost.Request(
                gate.Agreement.EquipmentId, request.FuelDate, nameof(EquipmentCostType.Fuel), null, null, null, liters, price, null,
                suppliedBy ?? "Rented equipment fuel", request.SupplierId, request.Channel, null);
            costFields = EquipmentCostFields.Validate(form, clock.Today, errors);
            if (costFields is not null)
            {
                var conflict = await EquipmentCostReferences.CheckAsync(db, suppliers, projectItems, projectId, costFields, currentItemId: null, errors, cancellationToken);
                if (EquipmentCostReferences.ProblemOf(conflict) is { } refused)
                {
                    return refused;
                }

                (priceCheck, var priceProblem) = await EquipmentCostPriceControl.CheckAsync(priceControl, costFields, errors, cancellationToken);
                if (priceProblem is not null)
                {
                    return priceProblem;
                }
            }

            if (errors.HasErrors)
            {
                return FleetProblems.Validation(errors);
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(gate.Agreement.OwnerId), cancellationToken)
            || (costFields is not null && !await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken)))
        {
            return FleetProblems.TryAgainLater();
        }

        var now = clock.UtcNow;
        EquipmentCost? cost = null;
        if (costFields is not null)
        {
            cost = new EquipmentCost { ProjectId = projectId, Status = EquipmentCostStatus.Recorded, CreatedAt = now, CreatedBy = gate.Caller.UserId };
            costFields.ApplyTo(cost);
            EquipmentCostPriceControl.Apply(cost, priceCheck);
            db.EquipmentCosts.Add(cost);
            await db.SaveChangesAsync(cancellationToken);
            if (priceCheck is { Gates: true })
            {
                var machine = await db.Equipment.AsNoTracking().Where(equipment => equipment.Id == cost.EquipmentId).Select(equipment => equipment.AssetNo).SingleAsync(cancellationToken);
                await EquipmentCostPriceControl.OpenCaseAsync(priceControl, db, cost, priceCheck, machine, gate.Caller.UserId, cancellationToken);
            }

            db.Notify(await directory.ManagerIdsAsync(projectId, cancellationToken), gate.Caller.UserId, NoticeTypes.EquipmentCostRecorded, cost, projectId,
                "سجّل {actor} وقودًا لمعدة مؤجرة على حساب الشركة — في انتظار المراجعة.", "{actor} recorded company-paid fuel for a rented machine — waiting for review.");
        }

        var fuel = new EquipmentFuelRecord
        {
            AgreementId = agreementId,
            ProjectId = projectId,
            EquipmentId = gate.Agreement.EquipmentId,
            OwnerId = gate.Agreement.OwnerId,
            FuelDate = date!.Value,
            Liters = liters!.Value,
            PricePerLiter = price,
            Amount = price is { } perLiter ? EquipmentCostAmounts.Fuel(liters.Value, perLiter) : null,
            SuppliedBy = suppliedBy,
            PaidBy = paidBy!.Value,
            IncludedInRate = included,
            Posting = posting,
            EquipmentCostId = cost?.Id,
            Notes = notes,
            IdempotencyKey = key,
            RecordedAt = now,
            RecordedBy = gate.Caller.UserId,
        };

        // Only owner-billed fuel is owner money and waits for review; consumption and company costs (reviewed as costs) count at once here.
        if (posting != FuelPosting.OwnerStatement)
        {
            ApproveAtOnce(fuel, gate.Caller.UserId, now, posting == FuelPosting.CompanyCost
                ? "Company-paid: the equipment cost is reviewed in the cost workflow."
                : "Consumption only: no money is owed for it.");
        }
        else if (gate.ExecutiveNow && gate.RegistrationApproved)
        {
            ApproveAtOnce(fuel, gate.Caller.UserId, now, OwnerAccountRules.ExecutiveAtOnceNote);
        }

        db.EquipmentFuelRecords.Add(fuel);
        if (await SaveAsync(db, transaction, EquipmentFuelRecordConfiguration.IdempotencyKeyIndex, cancellationToken, () =>
                ReviewSteps.Recorded(db, ReviewStage.Fuel, fuel, fuel.EquipmentId, projectId, gate.Caller, now, notes, log)) is false)
        {
            return await RepeatAsync(db.EquipmentFuelRecords, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, "fuel:" + posting, fuel.Id, fuel.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller, cancellationToken, Prices(httpContext)))!);
    }

    internal static async Task<Results<Created<AgreementAccountView>, Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> RecordDeductionAsync(
        int projectId, int agreementId, DeductionRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access, IUserDirectory users,
        IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var date = Input.RequiredDate(request.DeductionDate, errors, "deductionDate", "The date");
        var amount = NumberInput.RequiredMoney(request.Amount, errors, "amount", "The amount");
        var reason = Input.RequiredText(request.Reason, EquipmentDeductionConfiguration.ReasonMaxLength, errors, "reason", "The reason");
        var notes = Input.OptionalText(request.Notes, EquipmentDeductionConfiguration.NotesMaxLength, errors, "notes", "Notes");
        CheckKey(request.IdempotencyKey, errors);
        var (gate, problem) = await OpenAsync(projectId, agreementId, date, "deductionDate", errors, httpContext, db, access, executives, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var key = request.IdempotencyKey!.Value;
        if (await RepeatAsync(db.EquipmentDeductions, key, agreementId, db, users, requests, projectId, gate!.Caller, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(gate.Agreement.OwnerId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        // Under the owner's lock: what is still owed, less pending deductions and what open payment requests hold.
        var balance = await OwnerLedger.AgreementBalanceAsync(db, agreementId, cancellationToken);
        var pending = await db.EquipmentDeductions.Where(row => row.AgreementId == agreementId && row.Status == RecordStatus.Recorded).SumAsync(row => (decimal?)row.Amount, cancellationToken) ?? 0;
        var held = (await requests.ReservedAsync(OwnerPaymentCodes.RecordType, [agreementId], SharedTransaction.Of(db), cancellationToken)).GetValueOrDefault(agreementId);
        var fits = OwnerAccountRules.DeductionFits(balance, pending + held, amount!.Value);
        if (!fits && !gate.ExecutiveNow)
        {
            return FleetProblems.Conflict(DeductionTooLarge,
                $"Only {Math.Max(0, balance.Remaining - pending - held):0.00} is still owed on this rental. A larger deduction needs the Executive.");
        }

        var now = clock.UtcNow;
        var deduction = new EquipmentDeduction
        {
            AgreementId = agreementId,
            ProjectId = projectId,
            EquipmentId = gate.Agreement.EquipmentId,
            OwnerId = gate.Agreement.OwnerId,
            DeductionDate = date!.Value,
            Amount = amount.Value,
            Reason = reason!,
            Notes = notes,
            OverAuthorized = !fits,
            IdempotencyKey = key,
            RecordedAt = now,
            RecordedBy = gate.Caller.UserId,
        };
        if (gate.ExecutiveNow)
        {
            ApproveAtOnce(deduction, gate.Caller.UserId, now, fits ? OwnerAccountRules.ExecutiveAtOnceNote : "Authorised by the Executive above the amount owed.");
        }

        db.EquipmentDeductions.Add(deduction);
        if (await SaveAsync(db, transaction, EquipmentDeductionConfiguration.IdempotencyKeyIndex, cancellationToken, () =>
                ReviewSteps.Recorded(db, ReviewStage.Deduction, deduction, deduction.EquipmentId, projectId, gate.Caller, now, reason, log)) is false)
        {
            return await RepeatAsync(db.EquipmentDeductions, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, deduction.OverAuthorized ? "deduction:over" : "deduction", deduction.Id, deduction.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller, cancellationToken, Prices(httpContext)))!);
    }

    /// <summary>
    /// Approve, reject, return (usage) or reverse a usage, fuel or deduction record, under the owner's lock. Stage 3 is
    /// financial: an Accountant or an active Executive with equipment Approve, never the recorder, once. Approval waits
    /// for stages 1 and 2 and prices the work at the agreement's approved rate (frozen from then on).
    /// </summary>
    internal static async Task<Results<Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> ReviewAsync(
        string kind, RecordStatus outcome, int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext, FleetDbContext db,
        IProjectAccess access, IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = outcome == RecordStatus.Approved
            ? Input.OptionalText(request.Note, EquipmentUsageConfiguration.NoteMaxLength, errors, "note", "The note")
            : Input.RequiredText(request.Note, EquipmentUsageConfiguration.NoteMaxLength, errors, "note", outcome == RecordStatus.Reversed ? "The reason" : "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return FleetProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return FleetProblems.CompletedProject();
        }

        // Stage 3 is financial: an Accountant or an active Executive (checked after the project, which a caller who
        // can't see it never learns exists).
        if (!await ReviewRules.IsFinancialReviewerAsync(caller, httpContext.User, executives, cancellationToken))
        {
            log.ActionRefused(caller.UserId, $"Review{Name(kind)}", "not an Accountant or active Executive");
            return FleetProblems.FinancialReviewerOnly();
        }

        var ownerId = await db.EquipmentRentalAgreements.Where(agreement => agreement.Id == agreementId && agreement.ProjectId == projectId)
            .Select(agreement => (int?)agreement.OwnerId).SingleOrDefaultAsync(cancellationToken);
        if (ownerId is null)
        {
            return FleetProblems.RentalNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(ownerId.Value), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        // Read under the lock: the terms in force now and where stage 1 stands.
        var terms = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.Id == agreementId)
            .Select(agreement => new
            {
                agreement.PricingMethod,
                Registration = db.Equipment.Where(machine => machine.Id == agreement.EquipmentId).Select(machine => machine.RegistrationStatus).First(),
            })
            .SingleAsync(cancellationToken);

        IReviewedRecord? record = kind switch
        {
            "usage" => await db.EquipmentUsages.SingleOrDefaultAsync(row => row.Id == recordId && row.AgreementId == agreementId, cancellationToken),
            "fuel" => await db.EquipmentFuelRecords.SingleOrDefaultAsync(row => row.Id == recordId && row.AgreementId == agreementId, cancellationToken),
            _ => await db.EquipmentDeductions.SingleOrDefaultAsync(row => row.Id == recordId && row.AgreementId == agreementId, cancellationToken),
        };
        if (record is null)
        {
            return FleetProblems.NotFound(kind == "deductions" ? "deduction" : kind + " record");
        }

        var stage = StageOf(kind);
        var decision = outcome == RecordStatus.Reversed ? OwnerAccountRules.Reverse(record.Status) : OwnerAccountRules.Decide(record.Status, record.RecordedBy, caller.UserId);
        switch (decision)
        {
            case ReviewDecision.OwnRecord:
                log.ActionRefused(caller.UserId, $"Review{Name(kind)}", "deciding own record");
                return FleetProblems.ReviewerIsRecorder();
            case ReviewDecision.WrongStatus when outcome != RecordStatus.Reversed && record.DecidedBy is { } decider:
            {
                // The first decision is final: the second reviewer is told who decided and when.
                var people = await Lookups.UsersAsync(users, [decider], cancellationToken);
                var last = await ReviewRules.LastDecisionAsync(db, stage, recordId, cancellationToken);
                var person = FleetPerson.From(decider, people);
                return FleetProblems.DecidedAlready(record.Status.ToString(), person.NameEn.Length > 0 ? person.NameEn : person.NameAr, last?.Role, record.DecidedAt);
            }
            case ReviewDecision.WrongStatus:
                return FleetProblems.WrongStatus($"This record is {record.Status}.");
        }

        // The stages run in order: the machine's registration, then the operation's price in the Price Control Center.
        var priceOpen = outcome == RecordStatus.Approved && record is EquipmentUsage priced
                        && await UsagePrice.IsOpenAsync(Prices(httpContext)!, priced, cancellationToken);
        if (outcome == RecordStatus.Approved && ReviewRules.Waiting(terms.Registration, priceOpen) is { } waiting)
        {
            return FleetProblems.StageWaiting(waiting);
        }

        // A company-paid fuel record is reversed through its equipment cost, never here.
        if (record is EquipmentFuelRecord { Posting: not FuelPosting.OwnerStatement } && outcome == RecordStatus.Reversed)
        {
            return FleetProblems.WrongStatus("Only owner-billed fuel carries owner money. Correct a company fuel cost in the equipment costs.");
        }

        // Approved work keeps its own rate and amount (priced when recorded, its price reviewed in stage 2): never repriced.
        if (outcome == RecordStatus.Approved && record is EquipmentUsage work && terms.PricingMethod != work.Method)
        {
            return FleetProblems.WrongStatus("The rental's pricing method changed after this work was recorded. Return it for correction.");
        }

        var balance = await OwnerLedger.AgreementBalanceAsync(db, agreementId, cancellationToken);
        var held = (await requests.ReservedAsync(OwnerPaymentCodes.RecordType, [agreementId], SharedTransaction.Of(db), cancellationToken)).GetValueOrDefault(agreementId);
        if (record is EquipmentDeduction deduction)
        {
            // Approving a deduction re-checks what is still owed (unless the Executive authorised more when recording it).
            if (outcome == RecordStatus.Approved && !deduction.OverAuthorized && !OwnerAccountRules.DeductionFits(balance, held, deduction.Amount))
            {
                return FleetProblems.Conflict(DeductionTooLarge, $"Only {balance.PayableNow(held):0.00} is still owed on this rental.");
            }
        }
        else if (outcome == RecordStatus.Reversed)
        {
            // Taking owed money away must not leave the owner paid (or being paid) more than the net.
            var amountOff = record switch { EquipmentUsage usage => usage.Amount, EquipmentFuelRecord fuel => fuel.Amount ?? 0, _ => 0 };
            if (!OwnerAccountRules.ReversalKeepsPaymentsCovered(balance with { Paid = balance.Paid + held }, amountOff))
            {
                return FleetProblems.Conflict(WouldOverpay, "The owner was already paid (or a payment is on its way) for this. Record a deduction instead.");
            }
        }

        var now = clock.UtcNow;
        if (outcome == RecordStatus.Reversed)
        {
            record.Status = RecordStatus.Reversed;
            record.ReversedAt = now;
            record.ReversedBy = caller.UserId;
            record.ReverseReason = note;
        }
        else
        {
            record.Status = outcome;
            record.DecidedAt = now;
            record.DecidedBy = caller.UserId;
            record.DecisionNote = note;
        }

        var equipmentId = record switch { EquipmentUsage usage => usage.EquipmentId, EquipmentFuelRecord fuel => fuel.EquipmentId, EquipmentDeduction row => row.EquipmentId, _ => 0 };
        ReviewHistory.Add(db, stage, recordId, equipmentId, agreementId, projectId,
            outcome switch
            {
                RecordStatus.Approved => ReviewAction.Approved,
                RecordStatus.Rejected => ReviewAction.Rejected,
                RecordStatus.CorrectionRequested => ReviewAction.CorrectionRequested,
                _ => ReviewAction.Reversed,
            },
            caller, now, note, log);
        if (outcome != RecordStatus.Reversed)
        {
            db.Notify([record.RecordedBy], caller.UserId, NoticeTypes.EquipmentReviewDecided, record, projectId,
                outcome switch
                {
                    RecordStatus.Approved => "اعتُمد تسجيل تشغيل/مصروف معدة مؤجرة.",
                    RecordStatus.Rejected => $"رُفض تسجيل معدة مؤجرة: {note}",
                    _ => $"أُعيد تسجيل تشغيل معدة للتصحيح: {note}",
                },
                outcome switch
                {
                    RecordStatus.Approved => "A rented-equipment record was approved.",
                    RecordStatus.Rejected => $"A rented-equipment record was rejected: {note}",
                    _ => $"A rented-equipment usage record was returned for correction: {note}",
                });
        }

        db.Entry(record).Property(nameof(IReviewedRecord.RowVersion)).OriginalValue = rowVersion;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.OwnerRecordReviewed(caller.UserId, projectId, agreementId, kind, recordId, outcome.ToString());
        return TypedResults.Ok((await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller, cancellationToken, Prices(httpContext)))!);
    }

    private static ReviewStage StageOf(string kind) => kind switch { "usage" => ReviewStage.Usage, "fuel" => ReviewStage.Fuel, _ => ReviewStage.Deduction };

    /// <summary>
    /// <c>PUT …/usage/{id}</c>: the recorder corrects returned (or rejected) work. Kept as the same record with its
    /// history; it is priced again at the agreement's current terms and waits for its review again.
    /// </summary>
    internal static async Task<Results<Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> CorrectUsageAsync(
        int projectId, int agreementId, int recordId, UsageCorrectionRequest request, HttpContext httpContext, FleetDbContext db, IProjectAccess access,
        IUserDirectory users, IPaymentRequests requests, IExecutiveCheck executives, IProjectDirectory directory, IPriceControl priceControl, CompanyClock clock,
        FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var date = Input.RequiredDate(request.WorkDate, errors, "workDate", "The work date");
        var operatorName = Input.OptionalText(request.OperatorName, EquipmentUsageConfiguration.OperatorMaxLength, errors, "operatorName", "The operator");
        var notes = Input.OptionalText(request.Notes, EquipmentUsageConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var priceReason = Input.OptionalText(request.PriceReason, EquipmentUsageConfiguration.NoteMaxLength, errors, "priceReason", "The reason");
        if (request.Rate is <= 0)
        {
            errors.Add("rate", "The rate must be above zero.");
        }
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        if (request.MeterStart is < 0 || request.MeterEnd is < 0 || (request.MeterStart is { } start && request.MeterEnd is { } end && end < start))
        {
            errors.Add("meterEnd", "The closing meter reading can't be below the opening one.");
        }

        var (gate, problem) = await OpenAsync(projectId, agreementId, date, "workDate", errors, httpContext, db, access, executives, clock, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var method = gate!.Agreement.Method!.Value;
        var measure = new UsageQuantity(request.Quantity, request.Hours, request.Minutes);
        foreach (var (field, messages) in UsagePricing.Validate(method, measure))
        {
            errors.Add(field, messages[0]);
        }

        // The record being corrected: its own price item and rate stay unless the correction changes them.
        var current = await db.EquipmentUsages.AsNoTracking().Where(row => row.Id == recordId && row.AgreementId == agreementId)
            .Select(row => new { row.PriceItemId, row.Rate }).SingleOrDefaultAsync(cancellationToken);
        var (price, priceProblem) = await UsagePrice.CheckAsync(priceControl, request.PriceItemId ?? current?.PriceItemId ?? gate.Agreement.PriceItemId,
            request.Rate ?? current?.Rate ?? gate.Agreement.Rate, method, gate.Agreement.CustomUnit, measure, date, gate.Agreement.OwnerSupplierId, priceReason, errors,
            cancellationToken);
        if (priceProblem is not null)
        {
            return priceProblem;
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var amount = UsagePricing.Amount(method, price!.Rate, measure);
        if (amount <= 0)
        {
            errors.Add("quantity", "The amount comes to zero.");
            return FleetProblems.Validation(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Owner(gate.Agreement.OwnerId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        var usage = await db.EquipmentUsages.SingleOrDefaultAsync(row => row.Id == recordId && row.AgreementId == agreementId, cancellationToken);
        if (usage is null)
        {
            return FleetProblems.NotFound("usage record");
        }

        if (usage.RecordedBy != gate.Caller.UserId)
        {
            return FleetProblems.NotTheRecorder();
        }

        // Returned or rejected work is corrected; so is waiting work whose price the Price Control Center rejected.
        var priceRejected = usage.Status == RecordStatus.Recorded && usage.PriceExceptionId is not null
                            && UsagePrice.Status(usage, await UsagePrice.StatesAsync(priceControl, [usage], cancellationToken)) == "Rejected";
        if (usage.Status is not (RecordStatus.CorrectionRequested or RecordStatus.Rejected) && !priceRejected)
        {
            return FleetProblems.WrongStatus($"Only work returned for correction, rejected, or with its price rejected is corrected. This record is {usage.Status}.");
        }

        var now = clock.UtcNow;
        usage.WorkDate = date!.Value;
        usage.OperatorName = operatorName;
        usage.Method = method;
        usage.Quantity = method is PricingMethod.Hour or PricingMethod.Fixed ? null : request.Quantity;
        usage.Hours = method == PricingMethod.Hour ? request.Hours : null;
        usage.Minutes = method == PricingMethod.Hour ? request.Minutes : null;
        usage.MeterStart = request.MeterStart;
        usage.MeterEnd = request.MeterEnd;
        usage.Amount = amount;
        usage.Notes = notes;
        usage.Status = RecordStatus.Recorded;
        usage.DecidedAt = null;
        usage.DecidedBy = null;
        usage.DecisionNote = null;
        db.Entry(usage).Property(row => row.RowVersion).OriginalValue = rowVersion!;
        ReviewHistory.Add(db, ReviewStage.Usage, usage.Id, usage.EquipmentId, agreementId, projectId, ReviewAction.Resubmitted, gate.Caller, now, notes, log);

        // Stage 2 again: a case still counting against the old price is withdrawn, and a proposal opens a fresh one.
        var previousCase = usage.PriceExceptionId;
        UsagePrice.Apply(usage, price);
        if (previousCase is not null)
        {
            await priceControl.WithdrawExceptionsAsync(UsagePrice.Source, usage.Id, gate.Caller.UserId, SharedTransaction.Of(db), cancellationToken);
        }

        if (price.IsProposal)
        {
            await UsagePrice.OpenCaseAsync(priceControl, db, usage, price, gate.Agreement.MachineName, gate.Agreement.OwnerSupplierId, gate.Caller.UserId, cancellationToken);
        }

        var finance = (await users.ListActiveAsync([AccessRoles.Accountant, AccessRoles.Executive], cancellationToken)).Select(user => user.Id);
        db.Notify((await directory.ManagerIdsAsync(projectId, cancellationToken)).Concat(finance), gate.Caller.UserId, NoticeTypes.EquipmentReviewWaiting, usage, projectId,
            "صحّح {actor} تشغيل معدة مؤجرة — في انتظار المراجعة.", "{actor} corrected rented-equipment work — waiting for review.");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, "usage:corrected", usage.Id, usage.Status.ToString());
        return TypedResults.Ok((await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller, cancellationToken, Prices(httpContext)))!);
    }

    /// <summary>Price Control, for the account view's price names and the stage-2 state (resolved per request).</summary>
    private static IPriceControl? Prices(HttpContext httpContext) => httpContext.RequestServices.GetService(typeof(IPriceControl)) as IPriceControl;

    public const string FixedAlreadyRecorded = "fixed_already_recorded";
    public const string DeductionTooLarge = "deduction_exceeds_owed";
    public const string WouldOverpay = "would_overpay";

    private static void CheckKey(Guid? key, ValidationErrors errors)
    {
        if (key is null || key == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the app for this form.");
        }
    }

    /// <summary>
    /// Saves and commits; false when the same key won a race (the caller answers with the first record). <paramref name="then"/>
    /// adds what needs the new record's id (its review history), saved in the same transaction.
    /// </summary>
    private static async Task<bool> SaveAsync(
        FleetDbContext db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, string keyIndex, CancellationToken cancellationToken, Action? then = null,
        Func<Task>? thenAsync = null)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, keyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return false;
        }

        if (then is not null || thenAsync is not null)
        {
            then?.Invoke();
            if (thenAsync is not null)
            {
                await thenAsync();
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>A record already saved with this key: the account (200) when on this agreement, 409 elsewhere, null when new.</summary>
    private static async Task<Results<Created<AgreementAccountView>, Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>?> RepeatAsync<T>(
        DbSet<T> set, Guid key, int agreementId, FleetDbContext db, IUserDirectory users, IPaymentRequests requests, int projectId, FleetCaller caller,
        CancellationToken cancellationToken)
        where T : class, IReviewedRecord
    {
        var found = await set.AsNoTracking().Where(row => EF.Property<Guid>(row, "IdempotencyKey") == key).Select(row => (int?)row.AgreementId).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        if (found != agreementId)
        {
            return FleetProblems.KeyUsedElsewhere();
        }

        return TypedResults.Ok((await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller, cancellationToken))!);
    }
}

/// <summary>The review history of a stage-3 record when it is recorded.</summary>
internal static class ReviewSteps
{
    public static void Recorded(FleetDbContext db, ReviewStage stage, IReviewedRecord record, int equipmentId, int projectId, FleetCaller caller, DateTime now, string? note, FleetLog log)
    {
        ReviewHistory.Add(db, stage, record.Id, equipmentId, record.AgreementId, projectId, ReviewAction.Submitted, caller, now, note, log);
        if (record.Status == RecordStatus.Approved)
        {
            ReviewHistory.Add(db, stage, record.Id, equipmentId, record.AgreementId, projectId, ReviewAction.ApprovedAtOnce, caller, now, record.DecisionNote, log);
        }
    }
}
