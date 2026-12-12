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
    internal sealed record UsageRequest(
        Guid? IdempotencyKey, string? WorkDate, string? OperatorName, decimal? Quantity, int? Hours, int? Minutes, decimal? MeterStart, decimal? MeterEnd,
        string? Notes);

    internal sealed record FuelRequest(
        Guid? IdempotencyKey, string? FuelDate, decimal? Liters, decimal? PricePerLiter, string? SuppliedBy, string? PaidBy, bool? IncludedInRate,
        string? Channel, int? SupplierId, string? Notes);

    internal sealed record DeductionRequest(Guid? IdempotencyKey, string? DeductionDate, decimal? Amount, string? Reason, string? Notes);

    internal sealed record ReviewRequest(string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        const string agreement = "/projects/{projectId:int}/equipment-rentals/{agreementId:int}";

        api.MapGet(agreement + "/account", AccountAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentRentalAccount")
            .WithSummary("A usage-billed rental's work, fuel, deductions and payments, with its balance and what may be paid now (money with See money)");

        api.MapPost(agreement + "/usage", RecordUsageAsync)
            .WithName("RecordEquipmentUsage")
            .WithSummary("Record a machine's work in the agreement's pricing method (days, half-days, hours+minutes, trips, units, or the fixed amount); the rate is frozen on the entry");

        api.MapPost(agreement + "/fuel", RecordFuelAsync)
            .WithName("RecordEquipmentFuel")
            .WithSummary("Record fuel for a rented machine: litres always; money only when not included in the rate — owner-billed on the owner's statement, company-paid as an equipment cost");

        api.MapPost(agreement + "/deductions", RecordDeductionAsync)
            .WithName("RecordEquipmentDeduction")
            .WithSummary("Record a deduction from what the owner is owed on the agreement (at most what is still owed, unless an active Executive authorises more)");

        foreach (var kind in new[] { "usage", "fuel", "deductions" })
        {
            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/approve", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Approved, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"ApproveEquipment{Name(kind)}")
                .WithSummary($"Approve a {kind} record (equipment Approve, not the recorder). 409 own_record");

            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/reject", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Rejected, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"RejectEquipment{Name(kind)}")
                .WithSummary($"Reject a {kind} record with a note (equipment Approve, not the recorder)");

            api.MapPost($"{agreement}/{kind}/{{recordId:int}}/reverse", (int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext,
                    FleetDbContext db, IProjectAccess access, IUserDirectory users, IPaymentRequests requests, CompanyClock clock, FleetLog log, CancellationToken cancellationToken) =>
                    ReviewAsync(kind, RecordStatus.Reversed, projectId, agreementId, recordId, request, httpContext, db, access, users, requests, clock, log, cancellationToken))
                .RequirePermission(FleetPermissions.Module, PermissionAction.Approve)
                .WithName($"ReverseEquipment{Name(kind)}")
                .WithSummary($"Reverse an approved {kind} record with a reason (audited; it stops counting). 409 would_overpay when the owner was already paid for it");
        }
    }

    private static string Name(string kind) => kind switch { "usage" => "Usage", "fuel" => "Fuel", _ => "Deduction" };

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

        var view = await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller.SeesMoney, caller.UserId, cancellationToken);
        return view is null ? FleetProblems.RentalNotFound() : TypedResults.Ok(view);
    }

    /// <summary>What a record form needs of its agreement, read once.</summary>
    private sealed record AgreementFacts(
        int Id, int OwnerId, int EquipmentId, PricingMethod? Method, decimal Rate, DateOnly StartDate, DateOnly? ActualReturnDate, bool FuelIncluded);

    /// <summary>The shared checks of a record form: caller, project, agreement, date window, key, the Executive.</summary>
    private sealed record Gate(FleetCaller Caller, AgreementFacts Agreement, bool ExecutiveNow);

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
                candidate.StartDate, candidate.ActualReturnDate, candidate.FuelIncluded))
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
        IPaymentRequests requests, IExecutiveCheck executives, IProjectDirectory directory, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var date = Input.RequiredDate(request.WorkDate, errors, "workDate", "The work date");
        var operatorName = Input.OptionalText(request.OperatorName, EquipmentUsageConfiguration.OperatorMaxLength, errors, "operatorName", "The operator");
        var notes = Input.OptionalText(request.Notes, EquipmentUsageConfiguration.NotesMaxLength, errors, "notes", "Notes");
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

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var key = request.IdempotencyKey!.Value;
        if (await RepeatAsync(db.EquipmentUsages, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        var amount = UsagePricing.Amount(method, gate.Agreement.Rate, measure);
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
            Rate = gate.Agreement.Rate,
            Amount = amount,
            Notes = notes,
            IdempotencyKey = key,
            RecordedAt = now,
            RecordedBy = gate.Caller.UserId,
        };
        if (gate.ExecutiveNow)
        {
            ApproveAtOnce(usage, gate.Caller.UserId, now, OwnerAccountRules.ExecutiveAtOnceNote);
        }
        else
        {
            db.Notify(await directory.ManagerIdsAsync(projectId, cancellationToken), gate.Caller.UserId, NoticeTypes.EquipmentCostRecorded, usage, projectId,
                "سجّل {actor} تشغيل معدة مؤجرة — في انتظار المراجعة.", "{actor} recorded rented-equipment work — waiting for review.");
        }

        db.EquipmentUsages.Add(usage);
        if (await SaveAsync(db, transaction, EquipmentUsageConfiguration.IdempotencyKeyIndex, cancellationToken) is false)
        {
            return await RepeatAsync(db.EquipmentUsages, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, "usage", usage.Id, usage.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller.SeesMoney, gate.Caller.UserId, cancellationToken))!);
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
        else if (gate.ExecutiveNow)
        {
            ApproveAtOnce(fuel, gate.Caller.UserId, now, OwnerAccountRules.ExecutiveAtOnceNote);
        }

        db.EquipmentFuelRecords.Add(fuel);
        if (await SaveAsync(db, transaction, EquipmentFuelRecordConfiguration.IdempotencyKeyIndex, cancellationToken) is false)
        {
            return await RepeatAsync(db.EquipmentFuelRecords, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, "fuel:" + posting, fuel.Id, fuel.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller.SeesMoney, gate.Caller.UserId, cancellationToken))!);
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
        if (await SaveAsync(db, transaction, EquipmentDeductionConfiguration.IdempotencyKeyIndex, cancellationToken) is false)
        {
            return await RepeatAsync(db.EquipmentDeductions, key, agreementId, db, users, requests, projectId, gate.Caller, cancellationToken)
                   ?? FleetProblems.KeyUsedElsewhere();
        }

        log.OwnerRecordSaved(gate.Caller.UserId, projectId, agreementId, deduction.OverAuthorized ? "deduction:over" : "deduction", deduction.Id, deduction.Status.ToString());
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreementId}/account",
            (await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, gate.Caller.SeesMoney, gate.Caller.UserId, cancellationToken))!);
    }

    /// <summary>Approve, reject or reverse a usage, fuel or deduction record, under the owner's lock.</summary>
    internal static async Task<Results<Ok<AgreementAccountView>, ValidationProblem, ProblemHttpResult>> ReviewAsync(
        string kind, RecordStatus outcome, int projectId, int agreementId, int recordId, ReviewRequest request, HttpContext httpContext, FleetDbContext db,
        IProjectAccess access, IUserDirectory users, IPaymentRequests requests, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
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

        var decision = outcome == RecordStatus.Reversed ? OwnerAccountRules.Reverse(record.Status) : OwnerAccountRules.Decide(record.Status, record.RecordedBy, caller.UserId);
        switch (decision)
        {
            case ReviewDecision.OwnRecord:
                return FleetProblems.ReviewerIsRecorder();
            case ReviewDecision.WrongStatus:
                return FleetProblems.WrongStatus($"This record is {record.Status}.");
        }

        // A company-paid fuel record is reversed through its equipment cost, never here.
        if (record is EquipmentFuelRecord { Posting: not FuelPosting.OwnerStatement } && outcome == RecordStatus.Reversed)
        {
            return FleetProblems.WrongStatus("Only owner-billed fuel carries owner money. Correct a company fuel cost in the equipment costs.");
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
        return TypedResults.Ok((await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller.SeesMoney, caller.UserId, cancellationToken))!);
    }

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

    /// <summary>Saves and commits; false when the same key won a race (the caller answers with the first record).</summary>
    private static async Task<bool> SaveAsync(FleetDbContext db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, string keyIndex, CancellationToken cancellationToken)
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

        return TypedResults.Ok((await AgreementAccounts.LoadAsync(db, users, requests, projectId, agreementId, caller.SeesMoney, caller.UserId, cancellationToken))!);
    }
}
