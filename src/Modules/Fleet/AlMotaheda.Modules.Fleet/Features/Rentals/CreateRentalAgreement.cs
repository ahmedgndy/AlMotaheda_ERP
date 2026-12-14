using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Assignments;
using AlMotaheda.Modules.Fleet.Features.Costs;
using AlMotaheda.Modules.Fleet.Features.OwnerAccounts;
using AlMotaheda.Modules.Fleet.Features.Register;
using AlMotaheda.Modules.Fleet.Features.Reviews;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlMotaheda.Modules.Fleet.Features.Rentals;

/// <summary>
/// <c>POST /api/projects/{pid}/equipment-rentals</c>: rent a machine for this project. In one transaction: the machine
/// is registered when it is new (<c>newEquipment</c>, needs equipment Create too), its stay on the project starts (or
/// its open stay here is used), the register's rental terms follow the agreement, and the agreement is saved.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>The basis is chosen explicitly and the billable quantity is typed: the server never infers it from dates.</item>
///   <item>The original amount is agreed quantity × rate, rounded once. It is a commitment, not a cost.</item>
///   <item>409 <c>rental_active</c> when the machine already has an active agreement; <c>equipment_assigned</c> when it is
///   on another project; <c>equipment_unavailable</c>; <c>invalid_status</c> for an owned machine (assign it instead).</item>
///   <item>A resend with the same <c>idempotencyKey</c> returns the first agreement (200).</item>
/// </list>
/// </remarks>
internal static class CreateRentalAgreement
{
    internal sealed record NewEquipmentRequest(
        string? AssetNo, string? NameAr, string? NameEn, string? Category, string? TypeName, string? SerialNo, string? Condition, bool? IsGeneric = null);

    /// <summary>An extra charge agreed with the rental (transport, mobilisation, ...): a rental charge of the agreement.</summary>
    internal sealed record ChargeLine(string? Type, decimal? Amount, string? Description);

    internal sealed record Request(
        Guid? IdempotencyKey,
        int? EquipmentId,
        NewEquipmentRequest? NewEquipment,
        int? SupplierId,
        string? ContractNo,
        string? RateBasis,
        decimal? Rate,
        string? StartDate,
        string? ExpectedEndDate,
        decimal? AgreedQuantity,
        int? ProjectItemId,
        int? PriceItemId,
        int? ResponsibleUserId,
        string? OperatorName,
        string? Notes,
        string? StartTime = null,
        string? ExpectedEndTime = null,
        decimal? EstimatedFuelCost = null,
        int? OwnerId = null,
        string? PricingMethod = null,
        string? CustomUnit = null,
        bool? FuelIncluded = null,
        IReadOnlyList<ChargeLine>? Charges = null);

    /// <summary>The register form of a machine registered with its first rental.</summary>
    private sealed record NewMachine(NewEquipmentRequest Source, RentalTermsRequest? Terms) : IEquipmentFieldsRequest
    {
        public string? AssetNo => Source.AssetNo;
        public string? NameAr => Source.NameAr;
        public string? NameEn => Source.NameEn;
        public string? Category => Source.Category;
        public string? TypeName => Source.TypeName;
        public string? SerialNo => Source.SerialNo;
        public string? Ownership => nameof(EquipmentOwnership.Rented);
        public string? Condition => Source.Condition ?? nameof(EquipmentCondition.Good);
        public string? Status => null;
        public string? Notes => null;
        public RentalTermsRequest? Rental => Terms;
    }

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/equipment-rentals", HandleAsync)
            .WithName("CreateEquipmentRental")
            .WithSummary("Rent a machine for a project from an equipment owner: machine (or a new one), method, rate, period, charges (equipment Create or Edit; a supplier lessor needs Edit). Anyone but an active Executive submits a new machine for its registration review (stage 1); the agreed rate is the default of each operation, priced against Price Control (stage 2). 409 rental_active, equipment_assigned, equipment_unavailable, registration_pending");

    internal static Task<Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        Request request,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        CancellationToken cancellationToken) =>
        RentAsync(projectId, request, httpContext, db, access, users, suppliers, projectItems, priceControl, clock, log, registrationApproved: false, cancellationToken);

    /// <summary>
    /// The rental itself. <paramref name="registrationApproved"/> is true only when an approved equipment request runs
    /// it (its approver decided the new machine); the endpoint always passes false, so a new machine there needs
    /// equipment Create. Inside an open transaction (an approval) it joins it and leaves commit and rollback to it.
    /// </summary>
    internal static async Task<Results<Created<RentalAgreementDetails>, Ok<RentalAgreementDetails>, ValidationProblem, ProblemHttpResult>> RentAsync(
        int projectId,
        Request request,
        HttpContext httpContext,
        FleetDbContext db,
        IProjectAccess access,
        IUserDirectory users,
        ISupplierDirectory suppliers,
        IProjectItems projectItems,
        IPriceControl priceControl,
        CompanyClock clock,
        FleetLog log,
        bool registrationApproved,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        // Equipment Create submits a rental for review (an engineer, owner request 2026-12-14); Edit as before.
        if (!registrationApproved && !caller.CanRecordCosts)
        {
            return ApiProblem.ForbiddenResult("Renting a machine needs equipment Create or Edit.");
        }

        if (request.NewEquipment is not null && !registrationApproved && !caller.Can(PermissionAction.Create))
        {
            return ApiProblem.ForbiddenResult("Registering a new machine needs equipment Create.");
        }

        // The older supplier (invoice-billed) path stays with equipment Edit.
        if (request.OwnerId is null && !registrationApproved && !caller.Can(PermissionAction.Edit))
        {
            return ApiProblem.ForbiddenResult("Renting from a supplier needs equipment Edit. Choose the equipment owner instead.");
        }

        var today = clock.Today;
        var errors = new ValidationErrors();

        if (request.IdempotencyKey is null || request.IdempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the app for this form.");
        }

        if ((request.EquipmentId is null) == (request.NewEquipment is null))
        {
            errors.Add("equipmentId", "Choose a machine of the register (equipmentId) or register a new one (newEquipment), not both.");
        }
        else if (request.EquipmentId is < 1)
        {
            errors.Add("equipmentId", "equipmentId is not valid.");
        }

        // The lessor is an equipment owner (ownerId). A supplier (supplierId) comes only from an older app or an equipment
        // request made before owners existed; it is mapped to its owner below.
        if (request.OwnerId is < 1)
        {
            errors.Add("ownerId", "ownerId is not valid.");
        }
        else if (request.OwnerId is null && request.SupplierId is null or < 1)
        {
            errors.Add("ownerId", "Choose the equipment owner or rental company.");
        }

        // How it is priced: a pricing method (usage-billed). The older day/hour basis maps to its method; a monthly
        // basis is kept on the old invoice-billed path only for a supplier from an older app or an older request.
        RateBasis? basis = null;
        var method = Input.OptionalName<PricingMethod>(request.PricingMethod, errors, "pricingMethod");
        if (method == OwnerAccounts.PricingMethod.Month)
        {
            errors.Add("pricingMethod", "Per month is kept for old agreements only. Choose day, half-day, hour, trip, fixed or custom.");
        }
        else if (method is null && request.PricingMethod is null)
        {
            var legacyBasis = Input.OptionalName<RateBasis>(request.RateBasis, errors, "rateBasis");
            if (request.OwnerId is null)
            {
                // A supplier as lessor (an older app, or an equipment request): the invoice-billed path, unchanged.
                basis = legacyBasis;
            }
            else if (legacyBasis == RateBasis.Day || legacyBasis == RateBasis.Hour)
            {
                method = legacyBasis == RateBasis.Day ? OwnerAccounts.PricingMethod.Day : OwnerAccounts.PricingMethod.Hour;
            }
            else if (legacyBasis == RateBasis.Month)
            {
                errors.Add("rateBasis", "Per month is kept for old agreements only. Choose day, half-day, hour, trip, fixed or custom.");
            }

            if (basis is null && method is null && !errors.Has("rateBasis") && !errors.Has("pricingMethod"))
            {
                errors.Add(request.OwnerId is null ? "rateBasis" : "pricingMethod", "Choose how the machine is priced: day, half-day, hour, trip, fixed or custom.");
            }
        }
        else if (method is not null && request.OwnerId is null)
        {
            errors.Add("ownerId", "A pricing method goes with an equipment owner (ownerId), not a supplier.");
        }

        var customUnit = method == OwnerAccounts.PricingMethod.Custom
            ? Input.RequiredText(request.CustomUnit, EquipmentRentalAgreementConfiguration.CustomUnitMaxLength, errors, "customUnit", "The unit")
            : null;
        var rate = NumberInput.RequiredMoney(request.Rate, errors, "rate", "The rate");
        var startDate = Input.RequiredDate(request.StartDate, errors, "startDate", "The start date");
        var expectedEnd = Input.RequiredDate(request.ExpectedEndDate, errors, "expectedEndDate", "The expected end");

        // A fixed price is one unit at its amount; otherwise the agreed quantity is the expected billable quantity (the commitment).
        var quantity = method == OwnerAccounts.PricingMethod.Fixed
            ? 1m
            : NumberInput.RequiredQuantity(request.AgreedQuantity, errors, "agreedQuantity", "The agreed billable quantity");
        var charges = new List<(ChargeType Type, decimal Amount, string Reason)>();
        foreach (var (line, index) in (request.Charges ?? []).Select((line, index) => (line, index)))
        {
            var type = Input.RequiredName<ChargeType>(line.Type, errors, $"charges[{index}].type");
            var amount = NumberInput.RequiredMoney(line.Amount, errors, $"charges[{index}].amount", "The charge");
            var reason = Input.OptionalText(line.Description, EquipmentRentalChangeConfiguration.ReasonMaxLength, errors, $"charges[{index}].description", "The description");
            if (type is { } chargeType && amount is { } chargeAmount)
            {
                charges.Add((chargeType, chargeAmount, reason ?? chargeType.ToString()));
            }
        }

        if (charges.Count > 0 && method is null)
        {
            errors.Add("charges", "Extra charges go on usage-billed rentals only.");
        }
        var contractNo = Input.OptionalText(request.ContractNo, EquipmentRentalAgreementConfiguration.ContractNoMaxLength, errors, "contractNo", "The contract number");
        var notes = Input.OptionalText(request.Notes, EquipmentRentalAgreementConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var operatorName = Input.OptionalText(request.OperatorName, EquipmentAssignmentConfiguration.OperatorNameMaxLength, errors, "operatorName", "The operator name");
        var startTime = TimeInput.Optional(request.StartTime, errors, "startTime", "The start time");
        var expectedEndTime = TimeInput.Optional(request.ExpectedEndTime, errors, "expectedEndTime", "The expected end time");
        var fuelEstimate = NumberInput.OptionalMoney(request.EstimatedFuelCost, errors, "estimatedFuelCost", "The fuel estimate");
        TimeInput.CheckOrder(startDate, startTime, expectedEnd, expectedEndTime, errors, "expectedEndTime");

        if (startDate > today)
        {
            errors.Add("startDate", "The rental starts when the machine is on site: the start date can't be in the future.");
        }

        if (startDate is { } start && expectedEnd is { } end && end < start)
        {
            errors.Add("expectedEndDate", "The expected end can't be before the start date.");
        }

        if (request.ProjectItemId is < 1)
        {
            errors.Add("projectItemId", "projectItemId is not valid.");
        }

        if (request.ResponsibleUserId is < 1)
        {
            errors.Add("responsibleUserId", "responsibleUserId is not valid.");
        }

        decimal originalAmount = 0;
        if (rate is { } agreedRate && quantity is { } agreedQuantity)
        {
            originalAmount = RentalAgreementRules.OriginalAmount(agreedQuantity, agreedRate);
            if (originalAmount <= 0 || originalAmount > NumberInput.MaxMoney)
            {
                errors.Add("agreedQuantity", $"The agreed amount must be between 0.01 and {NumberInput.MaxMoney:0.00}.");
            }
        }

        EquipmentFields? machine = null;
        if (request.NewEquipment is { } newEquipment)
        {
            machine = EquipmentFields.Validate(
                new NewMachine(newEquipment, basis is null ? null : new RentalTermsRequest(request.SupplierId, request.RateBasis, request.Rate, request.StartDate, null)), errors);
        }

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

        var key = request.IdempotencyKey!.Value;
        if (await RepeatAsync(db, users, suppliers, projectItems, projectId, key, caller, clock, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        // The ids on the form, each reported on its own field.
        SupplierRef? lessorSupplier = null;
        if (request.OwnerId is { } ownerChoice)
        {
            var owner = await db.EquipmentOwners.AsNoTracking().Where(candidate => candidate.Id == ownerChoice).Select(candidate => new { candidate.IsActive }).SingleOrDefaultAsync(cancellationToken);
            if (owner is null)
            {
                errors.Add("ownerId", "The equipment owner was not found.");
            }
            else if (!owner.IsActive)
            {
                errors.Add("ownerId", "This equipment owner is inactive and can't be given new rentals.");
            }
        }
        else
        {
            var found = await suppliers.FindAsync([request.SupplierId!.Value], cancellationToken);
            SupplierChoice.Check(request.SupplierId.Value, found, errors, "supplierId");
            lessorSupplier = found.GetValueOrDefault(request.SupplierId.Value);
        }

        if (request.ProjectItemId is { } itemId)
        {
            var items = await projectItems.FindAsync(projectId, [itemId], cancellationToken);
            if (!items.TryGetValue(itemId, out var item))
            {
                errors.Add("projectItemId", "The work item was not found on this project.");
            }
            else if (!item.IsActive)
            {
                return FleetProblems.InactiveItem();
            }
        }

        if (request.ResponsibleUserId is { } responsibleId)
        {
            var people = await users.FindAsync([responsibleId], cancellationToken);
            if (!people.TryGetValue(responsibleId, out var person) || !person.IsActive)
            {
                errors.Add("responsibleUserId", "The user was not found or is disabled.");
            }
        }

        // The rate compared with Price Control, as information on the agreement (the binding check is on each invoice).
        PriceVerdict? verdict = null;
        if (request.PriceItemId is { } priceItemId)
        {
            var found = await priceControl.FindItemsAsync([priceItemId], cancellationToken);
            if (!found.TryGetValue(priceItemId, out var priceItem) || !priceItem.IsActive)
            {
                errors.Add("priceItemId", "The price item was not found or is inactive.");
            }
            else
            {
                var unit = basis is { } legacyBasis ? EquipmentPricing.UnitOf(legacyBasis) : method == OwnerAccounts.PricingMethod.Custom ? customUnit! : method!.Value.ToString();
                verdict = await priceControl.CheckAsync(
                    new PriceCheckRequest(priceItemId, lessorSupplier?.Id, startDate!.Value, unit, rate!.Value, quantity!.Value), cancellationToken);
                if (verdict.Result == PriceVerdict.UnitMismatch)
                {
                    errors.Add("priceItemId", $"The price item is per {priceItem.Unit}, not per {unit}, so the rate can't be compared.");
                }
            }
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var now = clock.UtcNow;
        var executiveNow = await FleetExecutive.IsActiveAsync(httpContext.User, httpContext.RequestServices.GetRequiredService<IExecutiveCheck>(), cancellationToken);

        // Stage 1: a usage-billed rental's new machine waits for its review unless an active Executive (or an approved
        // equipment request) registers it.
        var reviewed = method is not null && !executiveNow && !registrationApproved;
        await using var transaction = await OwnedTransaction.BeginAsync(db, cancellationToken);
        var ownerId = request.OwnerId ?? await OwnerMapping.ForSupplierAsync(db, lessorSupplier!, now, caller.UserId, cancellationToken);

        int equipmentId;
        if (machine is not null)
        {
            if (await db.Equipment.AnyAsync(candidate => candidate.AssetNo == machine.AssetNo, cancellationToken))
            {
                return FleetProblems.AssetNoAlreadyUsed();
            }

            var registered = new Equipment
            {
                CreatedAt = now, CreatedBy = caller.UserId, OwnerId = ownerId, IsGeneric = request.NewEquipment!.IsGeneric ?? false,
                RegistrationStatus = reviewed ? StageStatus.Pending : StageStatus.Approved,
            };
            machine.ApplyTo(registered);
            db.Equipment.Add(registered);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentConfiguration.AssetNoIndex))
            {
                return FleetProblems.AssetNoAlreadyUsed();
            }

            equipmentId = registered.Id;
            log.EquipmentCreated(caller.UserId, equipmentId, registered.Ownership.ToString());
            if (method is not null)
            {
                ReviewHistory.Add(db, ReviewStage.Registration, equipmentId, equipmentId, null, projectId, ReviewAction.Submitted, caller, now, notes, log);
                if (!reviewed)
                {
                    ReviewHistory.Add(db, ReviewStage.Registration, equipmentId, equipmentId, null, projectId, ReviewAction.ApprovedAtOnce, caller, now,
                        registrationApproved ? "Approved with the equipment request." : OwnerAccountRules.ExecutiveAtOnceNote, log);
                }
                else
                {
                    var reviewers = await httpContext.RequestServices.GetRequiredService<IProjectDirectory>().ManagerIdsAsync(projectId, cancellationToken);
                    var finance = (await users.ListActiveAsync([AccessRoles.Accountant, AccessRoles.Executive], cancellationToken)).Select(user => user.Id);
                    db.Notify(reviewers.Concat(finance), caller.UserId, NoticeTypes.EquipmentReviewWaiting, registered, projectId,
                        $"سجّل {{actor}} معدة مؤجرة جديدة «{registered.NameAr}» — في انتظار مراجعة التسجيل (المرحلة 1).",
                        $"{{actor}} registered a new rented machine «{registered.NameEn}» — waiting for its registration review (stage 1).");
                }
            }
        }
        else
        {
            equipmentId = request.EquipmentId!.Value;
        }

        if (!await AppLock.TryAcquireAsync(db, AppLock.Equipment(equipmentId), cancellationToken))
        {
            return FleetProblems.TryAgainLater();
        }

        // Read under the lock: the machine, where it is, its terms and whether it is already rented.
        var state = await db.Equipment.AsNoTracking()
            .Where(candidate => candidate.Id == equipmentId)
            .Select(candidate => new
            {
                candidate.Ownership,
                candidate.Status,
                candidate.OwnerId,
                candidate.IsGeneric,
                candidate.RegistrationStatus,
                candidate.CreatedBy,
                Open = db.EquipmentAssignments
                    .Where(assignment => assignment.EquipmentId == candidate.Id && assignment.EndDate == null)
                    .Select(assignment => new { assignment.Id, assignment.ProjectId, assignment.StartDate })
                    .FirstOrDefault(),
                LastEnd = db.EquipmentAssignments
                    .Where(assignment => assignment.EquipmentId == candidate.Id && assignment.EndDate != null)
                    .Max(assignment => assignment.EndDate),
                Rented = db.EquipmentRentalAgreements.Any(agreement => agreement.EquipmentId == candidate.Id && agreement.Status == RentalAgreementStatus.Active),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (state is null)
        {
            errors.Add("equipmentId", "The machine was not found in the register.");
            return FleetProblems.Validation(errors);
        }

        if (state.Ownership != EquipmentOwnership.Rented)
        {
            return FleetProblems.WrongStatus("This machine is owned by the company. Assign it to the project instead of renting it.");
        }

        // A machine still in review is not offered to other agreements: only its own submitter goes on with it (the same
        // draft), and stage 1 must still approve it before any of its money is approved.
        if (machine is null && state.RegistrationStatus != StageStatus.Approved && state.CreatedBy != caller.UserId)
        {
            return FleetProblems.MachineInReview();
        }

        // A generic machine (a kind of machine, not one identified unit) may be rented on several projects at once.
        var parallel = state.IsGeneric;
        if (state.Rented && !parallel)
        {
            return FleetProblems.RentalAlreadyActive();
        }

        if (request.OwnerId is not null && state.OwnerId is { } machineOwner && machineOwner != ownerId)
        {
            errors.Add("ownerId", "This machine belongs to another owner in the rented-equipment registry.");
            return FleetProblems.Validation(errors);
        }

        if (state.OwnerId is null)
        {
            await db.Equipment.Where(candidate => candidate.Id == equipmentId).ExecuteUpdateAsync(set => set.SetProperty(candidate => candidate.OwnerId, ownerId), cancellationToken);
        }

        // The open stay here is used as it is (a rented machine already on site); otherwise a new stay starts.
        EquipmentAssignment? stay = null;
        int assignmentId;
        if (!parallel && state.Open is { } open && open.ProjectId == projectId)
        {
            if (startDate < open.StartDate)
            {
                errors.Add("startDate", $"The machine has been on this project since {open.StartDate:yyyy-MM-dd}; the rental can't start before that.");
                return FleetProblems.Validation(errors);
            }

            assignmentId = open.Id;
        }
        else
        {
            switch (parallel
                        ? AssignmentRules.CanAssign(state.Status, false, null, startDate!.Value)
                        : AssignmentRules.CanAssign(state.Status, state.Open is not null, state.LastEnd, startDate!.Value))
            {
                case AssignDecision.AlreadyAssigned:
                    return FleetProblems.AlreadyAssigned();
                case AssignDecision.Unavailable:
                    return FleetProblems.Unavailable(state.Status.ToString());
                case AssignDecision.OverlapsHistory:
                    errors.Add("startDate", $"The machine was on a project until {state.LastEnd:yyyy-MM-dd}; the start date can't be before that.");
                    return FleetProblems.Validation(errors);
            }

            stay = new EquipmentAssignment
            {
                EquipmentId = equipmentId,
                ProjectId = projectId,
                ProjectItemId = request.ProjectItemId,
                ResponsibleUserId = request.ResponsibleUserId,
                OperatorName = operatorName,
                StartDate = startDate.Value,
                EstimatedFuelCost = fuelEstimate,
                ParallelAllowed = parallel,
                AssignedAt = now,
                AssignedBy = caller.UserId,
            };
            db.EquipmentAssignments.Add(stay);
            assignmentId = 0;
        }

        // The register's reference terms follow an invoice-billed (supplier) agreement when they can (never backwards in time).
        var terms = basis is null ? [] : await db.EquipmentRentals.Where(rental => rental.EquipmentId == equipmentId).ToListAsync(cancellationToken);
        var earliest = RentalTimeline.EarliestNextStart(terms.Select(term => (term.StartDate, term.EndDate)).ToList());
        if (basis is not null && (earliest is null || startDate >= earliest))
        {
            var openTerms = terms.SingleOrDefault(term => term.EndDate is null);
            if (openTerms is not null)
            {
                openTerms.EndDate = RentalTimeline.CloseBefore(startDate!.Value);
                await db.SaveChangesAsync(cancellationToken);
            }

            db.EquipmentRentals.Add(new RentalTermsFields(request.SupplierId!.Value, basis.Value, rate!.Value, startDate!.Value, null).ToRow(equipmentId, now, caller.UserId));
        }

        var agreement = new EquipmentRentalAgreement
        {
            EquipmentId = equipmentId,
            ProjectId = projectId,
            OwnerId = ownerId,
            SupplierId = basis is null ? null : request.SupplierId,
            ContractNo = contractNo,
            RateBasis = basis,
            PricingMethod = method,
            CustomUnit = customUnit,
            FuelIncluded = request.FuelIncluded ?? false,
            ParallelAllowed = parallel,
            Rate = rate!.Value,
            StartDate = startDate!.Value,
            StartTime = startTime,
            ExpectedEndDate = expectedEnd!.Value,
            ExpectedEndTime = expectedEndTime,
            AgreedQuantity = quantity!.Value,
            OriginalAmount = originalAmount,
            PriceItemId = request.PriceItemId,
            PriceCheck = verdict?.Result,
            ReferenceMaxPrice = verdict?.MaxPrice,
            Status = RentalAgreementStatus.Active,
            Notes = notes,
            IdempotencyKey = key,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        if (stay is not null)
        {
            agreement.Assignment = stay;
        }
        else
        {
            agreement.AssignmentId = assignmentId;
        }

        db.EquipmentRentalAgreements.Add(agreement);

        // Extra charges agreed with it (stage 3 money): an active Executive's count at once; anyone else's wait for an
        // Accountant or an Executive (owner decisions 2026-12-12 and 2026-12-14).
        foreach (var charge in charges)
        {
            agreement.Changes.Add(new EquipmentRentalChange
            {
                Kind = RentalChangeKind.Charge,
                Amount = charge.Amount,
                Reason = charge.Reason,
                ChargeType = charge.Type,
                Status = executiveNow ? RentalChangeStatus.Approved : RentalChangeStatus.Requested,
                IdempotencyKey = Guid.NewGuid(),
                RequestedAt = now,
                RequestedBy = caller.UserId,
                DecidedAt = executiveNow ? now : null,
                DecidedBy = executiveNow ? caller.UserId : null,
                DecisionNote = executiveNow ? OwnerAccountRules.ExecutiveAtOnceNote : null,
            });
        }

        if (transaction.Owns)
        {
            // Created directly (not through an approved equipment request): the Executives are told, for visibility
            // only — their acknowledgement is never a prerequisite (G11). Queued now, written with the save below.
            var executives = (await users.ListActiveAsync([AccessRoles.Executive], cancellationToken)).Select(user => user.Id);
            db.Notify(executives, caller.UserId, NoticeTypes.EquipmentRentalCreated, agreement, projectId,
                "أنشأ {actor} عقد إيجار معدة للمشروع مباشرة — للعلم.", "{actor} created an equipment rental on the project directly — for your information.");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentRentalAgreementConfiguration.IdempotencyKeyIndex))
        {
            if (!transaction.Owns)
            {
                // Inside an approval: its owner rolls back; the request's own key makes a second approval impossible.
                return FleetProblems.Conflict(FleetProblems.IdempotencyKeyReused, "This rental was already created.");
            }

            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            if (await RepeatAsync(db, users, suppliers, projectItems, projectId, key, caller, clock, cancellationToken) is { } first)
            {
                return first;
            }

            return FleetProblems.Conflict(FleetProblems.IdempotencyKeyReused, "This form was already used on another project.");
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentRentalAgreementConfiguration.ActiveAgreementIndex))
        {
            return FleetProblems.RentalAlreadyActive();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentAssignmentConfiguration.OpenAssignmentIndex))
        {
            return FleetProblems.AlreadyAssigned();
        }
        catch (DbUpdateException exception) when (request.ProjectItemId is not null && SqlViolations.IsReferenceOrCheck(exception))
        {
            return FleetProblems.ItemRemoved();
        }

        await transaction.CommitAsync(cancellationToken);
        if (stay is not null)
        {
            log.EquipmentAssigned(caller.UserId, projectId, equipmentId, stay.Id);
        }

        log.RentalAgreementCreated(caller.UserId, projectId, equipmentId, agreement.Id, agreement.OwnerId);

        var details = await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, agreement.Id, caller.SeesMoney, clock, cancellationToken);
        return TypedResults.Created($"/api/projects/{projectId}/equipment-rentals/{agreement.Id}", details!);
    }

    /// <summary>The agreement already saved with this key on this project (a resend), or <c>null</c>.</summary>
    private static async Task<Ok<RentalAgreementDetails>?> RepeatAsync(
        FleetDbContext db, IUserDirectory users, ISupplierDirectory suppliers, IProjectItems projectItems, int projectId, Guid key, FleetCaller caller,
        CompanyClock clock, CancellationToken cancellationToken)
    {
        var first = await db.EquipmentRentalAgreements.AsNoTracking()
            .Where(agreement => agreement.IdempotencyKey == key && agreement.ProjectId == projectId)
            .Select(agreement => (int?)agreement.Id)
            .SingleOrDefaultAsync(cancellationToken);
        return first is { } id
            ? TypedResults.Ok((await RentalAgreementViews.LoadAsync(db, users, suppliers, projectItems, projectId, id, caller.SeesMoney, clock, cancellationToken))!)
            : null;
    }
}
