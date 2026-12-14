using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Features.Reviews;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

internal sealed record OwnerRef(int Id, string Number, string Name);

internal sealed record RentedMachineItem(
    int Id, string AssetNo, string NameAr, string NameEn, string Category, string TypeName, string? SerialNo, OwnerRef? Owner, bool IsGeneric,
    string? DefaultPricingMethod, decimal? DefaultRate, bool? FuelIncludedByDefault, string Status, bool IsActive, int? CurrentProjectId,
    int ActiveAgreements, BalanceView? Totals, string RowVersion, string RegistrationStatus = "Approved");

/// <summary>What the machine did under one agreement: quantities per unit, fuel litres, money.</summary>
internal sealed record MachineAgreementHistory(
    int AgreementId, string Number, int ProjectId, string? PricingMethod, string? RateBasis, decimal? Rate, DateOnly StartDate, DateOnly ExpectedEndDate,
    DateOnly? ActualReturnDate, string Status, decimal UsageQuantity, string? Unit, int UsageEntries, decimal FuelLiters, BalanceView? Balance);

internal sealed record RentedMachineDetails(
    RentedMachineItem Machine, string? Description, string? Notes, string Condition, IReadOnlyList<MachineAgreementHistory> History, int HiddenHistory,
    decimal TotalFuelLiters, DateTime CreatedAt, FleetPerson CreatedBy);

/// <summary>
/// The rented-equipment registry (سجل المعدات المؤجرة): machines owned by equipment owners, kept apart from the company's
/// own assets (<c>GET /api/equipment</c> still lists both). Each machine has an owner, an internal code (made by the
/// server when none is given), optional plate or serial, defaults for new agreements, and its history across projects.
/// </summary>
internal static class RentedEquipmentEndpoints
{
    internal sealed record MachineForm(
        string? NameAr,
        string? NameEn,
        string? Category,
        string? TypeName,
        string? AssetNo,
        string? SerialNo,
        int? OwnerId,
        string? Description,
        string? DefaultPricingMethod,
        decimal? DefaultRate,
        bool? FuelIncludedByDefault,
        bool? IsGeneric,
        string? Notes,
        bool? IsActive = null,
        string? RowVersion = null);

    internal sealed record ListResponse(IReadOnlyList<RentedMachineItem> Items);

    /// <summary>The prefix of internal codes made by the server: <c>RNT-000123</c>.</summary>
    public const string CodePrefix = "RNT-";

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/rented-equipment", ListAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListRentedEquipment")
            .WithSummary("The rented-equipment registry (owners' machines, not company assets). search, ownerId, active, available=true for machines free to rent");

        api.MapGet("/rented-equipment/{equipmentId:int}", GetAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetRentedEquipment")
            .WithSummary("One rented machine with its rental history, projects, usage, fuel and money (See money)");

        api.MapPost("/rented-equipment", CreateAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("CreateRentedEquipment")
            .WithSummary("Register an owner's machine: name, category, type, owner, optional code/plate, pricing defaults, generic flag. Anyone but an active Executive submits it for its registration review (stage 1)");

        api.MapPut("/rented-equipment/{equipmentId:int}", UpdateAsync)
            .WithName("UpdateRentedEquipment")
            .WithSummary("Edit a rented machine (rowVersion; equipment Edit, or its submitter with Create while it is in review, which resubmits it). A material change by anyone but an active Executive sends an approved machine back to review. The owner can't change while the machine is rented");

        api.MapGet("/rented-equipment/{equipmentId:int}/statement", StatementAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.SeeMoney)
            .WithName("GetRentedEquipmentStatement")
            .WithSummary("A machine's statement across projects and agreements. Filters: projectId, agreementId, from, to, kind, paymentStatus");
    }

    internal static async Task<Results<Ok<ListResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext, FleetDbContext db, IVisibleProjects visibleProjects, CancellationToken cancellationToken,
        string? search = null, int? ownerId = null, bool? active = null, bool? available = null)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var text = Input.OptionalText(search, 100, errors, "search", "search");
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        // A machine still in review is listed only to its submitter and to the reviewers (equipment Approve).
        var me = caller.UserId;
        var query = db.Equipment.AsNoTracking().Where(machine => machine.Ownership == EquipmentOwnership.Rented);
        if (!caller.Can(PermissionAction.Approve))
        {
            query = query.Where(machine => machine.RegistrationStatus == StageStatus.Approved || machine.CreatedBy == me);
        }

        if (available == true)
        {
            query = query.Where(machine => machine.RegistrationStatus == StageStatus.Approved || machine.CreatedBy == me);
        }

        if (text is not null)
        {
            query = query.Where(machine => machine.AssetNo.Contains(text) || machine.NameAr.Contains(text) || machine.NameEn.Contains(text)
                                           || machine.TypeName.Contains(text) || (machine.SerialNo != null && machine.SerialNo.Contains(text)));
        }

        if (ownerId is { } owner)
        {
            query = query.Where(machine => machine.OwnerId == owner);
        }

        if (active is { } wanted)
        {
            query = wanted
                ? query.Where(machine => machine.Status == EquipmentStatus.InService)
                : query.Where(machine => machine.Status != EquipmentStatus.InService);
        }

        // Free to rent: in service, and either generic or on no project and under no active agreement.
        if (available == true)
        {
            query = query.Where(machine => machine.Status == EquipmentStatus.InService
                                           && (machine.IsGeneric
                                               || (!db.EquipmentAssignments.Any(stay => stay.EquipmentId == machine.Id && stay.EndDate == null)
                                                   && !db.EquipmentRentalAgreements.Any(agreement => agreement.EquipmentId == machine.Id && agreement.Status == RentalAgreementStatus.Active))));
        }

        var rows = await Project(db, query.OrderBy(machine => machine.NameAr).ThenBy(machine => machine.AssetNo)).ToListAsync(cancellationToken);
        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);

        Dictionary<int, List<StatementLine>>? byMachine = null;
        if (caller.SeesMoney && rows.Count > 0)
        {
            byMachine = (await OwnerLedger.LinesAsync(db, new LedgerFilter(), cancellationToken))
                .GroupBy(line => line.EquipmentId).ToDictionary(group => group.Key, group => group.ToList());
        }

        var items = rows.Select(row => View(row, caller.SeesMoney, visible, byMachine?.GetValueOrDefault(row.Id) ?? (byMachine is null ? null : []))).ToList();
        return TypedResults.Ok(new ListResponse(items));
    }

    internal static async Task<Results<Ok<RentedMachineDetails>, ProblemHttpResult>> GetAsync(
        int equipmentId, HttpContext httpContext, FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var details = await LoadAsync(db, users, visibleProjects, httpContext, equipmentId, caller.SeesMoney, cancellationToken);
        return details is null ? FleetProblems.EquipmentNotFound() : TypedResults.Ok(details);
    }

    internal static async Task<Results<Created<RentedMachineDetails>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        MachineForm request, HttpContext httpContext, FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects, IExecutiveCheck executives,
        CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var now = clock.UtcNow;
        var executiveNow = await FleetExecutive.IsActiveAsync(httpContext.User, executives, cancellationToken);
        var machine = new Equipment
        {
            Ownership = EquipmentOwnership.Rented,
            Condition = EquipmentCondition.Good,
            Status = EquipmentStatus.InService,
            CreatedAt = now,
            CreatedBy = caller.UserId,
            RegistrationStatus = executiveNow ? StageStatus.Approved : StageStatus.Pending,
        };
        var errors = new ValidationErrors();
        var assetNo = await ApplyAsync(request, machine, db, errors, isNew: true, cancellationToken);
        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        if (assetNo is not null && await db.Equipment.AnyAsync(candidate => candidate.AssetNo == assetNo, cancellationToken))
        {
            return FleetProblems.AssetNoAlreadyUsed();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // No code given: a unique placeholder first, then RNT-<id> in the same transaction.
        machine.AssetNo = assetNo ?? "TMP-" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
        db.Equipment.Add(machine);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (assetNo is null)
            {
                machine.AssetNo = $"{CodePrefix}{machine.Id:000000}";
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentConfiguration.AssetNoIndex))
        {
            return FleetProblems.AssetNoAlreadyUsed();
        }

        ReviewHistory.Add(db, ReviewStage.Registration, machine.Id, machine.Id, null, null, ReviewAction.Submitted, caller, now, machine.Notes, log);
        if (executiveNow)
        {
            ReviewHistory.Add(db, ReviewStage.Registration, machine.Id, machine.Id, null, null, ReviewAction.ApprovedAtOnce, caller, now, OwnerAccountRules.ExecutiveAtOnceNote, log);
        }
        else
        {
            var reviewers = (await users.ListActiveAsync([AccessRoles.Accountant, AccessRoles.Executive, AccessRoles.Manager], cancellationToken)).Select(user => user.Id);
            db.Notify(reviewers, caller.UserId, NoticeTypes.EquipmentReviewWaiting, machine, null,
                $"سجّل {{actor}} معدة مؤجرة «{machine.NameAr}» — في انتظار مراجعة التسجيل (المرحلة 1).",
                $"{{actor}} registered the rented machine «{machine.NameEn}» — waiting for its registration review (stage 1).");
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        log.EquipmentCreated(caller.UserId, machine.Id, machine.Ownership.ToString());

        var details = await LoadAsync(db, users, visibleProjects, httpContext, machine.Id, caller.SeesMoney, cancellationToken);
        return TypedResults.Created($"/api/rented-equipment/{machine.Id}", details!);
    }

    internal static async Task<Results<Ok<RentedMachineDetails>, ValidationProblem, ProblemHttpResult>> UpdateAsync(
        int equipmentId, MachineForm request, HttpContext httpContext, FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects,
        IExecutiveCheck executives, CompanyClock clock, FleetLog log, CancellationToken cancellationToken)
    {
        // Neither Edit nor Create: refused before anything is read.
        if (FleetCaller.From(httpContext.User) is not { } caller || !caller.CanRecordCosts)
        {
            return ApiProblem.ForbiddenResult("Editing a rented machine needs equipment Edit (or be its submitter while it is in review).");
        }

        var machine = await db.Equipment.SingleOrDefaultAsync(candidate => candidate.Id == equipmentId && candidate.Ownership == EquipmentOwnership.Rented, cancellationToken);
        if (machine is null)
        {
            return FleetProblems.EquipmentNotFound();
        }

        // Equipment Edit edits any machine; the submitter (equipment Create) corrects their own machine while it is in review.
        var submitter = await ReviewRules.SubmitterAsync(db, ReviewStage.Registration, equipmentId, cancellationToken) ?? machine.CreatedBy;
        var correcting = machine.RegistrationStatus != StageStatus.Approved && submitter == caller.UserId && caller.Can(PermissionAction.Create);
        if (!caller.Can(PermissionAction.Edit) && !correcting)
        {
            return ApiProblem.ForbiddenResult("Editing a rented machine needs equipment Edit (or be its submitter while it is in review).");
        }

        var identity = (machine.NameAr, machine.NameEn, machine.TypeName, machine.SerialNo, machine.AssetNo, machine.OwnerId, machine.Category);

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        var previousOwner = machine.OwnerId;
        var previousStatus = machine.Status;
        var assetNo = await ApplyAsync(request, machine, db, errors, isNew: false, cancellationToken);
        if (errors.HasErrors || rowVersion is null)
        {
            return FleetProblems.Validation(errors);
        }

        if (assetNo is not null && assetNo != machine.AssetNo)
        {
            if (await db.Equipment.AnyAsync(candidate => candidate.AssetNo == assetNo && candidate.Id != equipmentId, cancellationToken))
            {
                return FleetProblems.AssetNoAlreadyUsed();
            }

            machine.AssetNo = assetNo;
        }

        // An agreement names its owner: the machine can't change hands while it is rented.
        if (machine.OwnerId != previousOwner
            && await db.EquipmentRentalAgreements.AnyAsync(agreement => agreement.EquipmentId == equipmentId && agreement.Status == RentalAgreementStatus.Active, cancellationToken))
        {
            return FleetProblems.WrongStatus("The machine is rented under an active agreement. Return it before changing its owner.");
        }

        if (request.IsActive is { } isActive)
        {
            machine.Status = isActive ? EquipmentStatus.InService : EquipmentStatus.Retired;
        }

        var now = clock.UtcNow;
        machine.UpdatedAt = now;
        machine.UpdatedBy = caller.UserId;
        db.Entry(machine).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion;

        // Stage 1 again: a corrected machine is resubmitted; a material change of an approved machine (its identity or
        // owner) by anyone but an active Executive reopens its review (owner request, 2026-12-14).
        var materialChange = identity != (machine.NameAr, machine.NameEn, machine.TypeName, machine.SerialNo, machine.AssetNo, machine.OwnerId, machine.Category);
        if (machine.RegistrationStatus is StageStatus.Rejected or StageStatus.CorrectionRequested && correcting)
        {
            machine.RegistrationStatus = StageStatus.Pending;
            ReviewHistory.Add(db, ReviewStage.Registration, machine.Id, machine.Id, null, null, ReviewAction.Resubmitted, caller, now, request.Notes, log);
        }
        else if (machine.RegistrationStatus == StageStatus.Approved && materialChange && !await FleetExecutive.IsActiveAsync(httpContext.User, executives, cancellationToken))
        {
            machine.RegistrationStatus = StageStatus.Pending;
            ReviewHistory.Add(db, ReviewStage.Registration, machine.Id, machine.Id, null, null, ReviewAction.Reopened, caller, now,
                "Identity or owner changed after approval.", log);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentConfiguration.AssetNoIndex))
        {
            return FleetProblems.AssetNoAlreadyUsed();
        }

        log.EquipmentUpdated(caller.UserId, machine.Id, "rented-registry", previousStatus.ToString(), machine.Status.ToString());
        return TypedResults.Ok((await LoadAsync(db, users, visibleProjects, httpContext, machine.Id, caller.SeesMoney, cancellationToken))!);
    }

    internal static async Task<Results<Ok<StatementView>, ValidationProblem, ProblemHttpResult>> StatementAsync(
        int equipmentId, HttpContext httpContext, FleetDbContext db, IVisibleProjects visibleProjects, CancellationToken cancellationToken,
        string? projectId = null, string? agreementId = null, string? from = null, string? to = null, string? kind = null, string? paymentStatus = null)
    {
        if (!await db.Equipment.AnyAsync(machine => machine.Id == equipmentId, cancellationToken))
        {
            return FleetProblems.EquipmentNotFound();
        }

        return await Statements.BuildAsync(db, visibleProjects, httpContext, new LedgerFilter(EquipmentId: equipmentId), projectId, null, agreementId, from, to,
            kind, paymentStatus, cancellationToken);
    }

    private sealed class MachineRow
    {
        public int Id { get; init; }
        public string AssetNo { get; init; } = "";
        public string NameAr { get; init; } = "";
        public string NameEn { get; init; } = "";
        public EquipmentCategory Category { get; init; }
        public string TypeName { get; init; } = "";
        public string? SerialNo { get; init; }
        public int? OwnerId { get; init; }
        public string? OwnerNumber { get; init; }
        public string? OwnerName { get; init; }
        public bool IsGeneric { get; init; }
        public PricingMethod? DefaultPricingMethod { get; init; }
        public decimal? DefaultRate { get; init; }
        public bool? FuelIncludedByDefault { get; init; }
        public EquipmentStatus Status { get; init; }
        public EquipmentCondition Condition { get; init; }
        public string? Description { get; init; }
        public string? Notes { get; init; }
        public int? CurrentProjectId { get; init; }
        public int ActiveAgreements { get; init; }
        public DateTime CreatedAt { get; init; }
        public int CreatedBy { get; init; }
        public StageStatus RegistrationStatus { get; init; }
        public byte[] RowVersion { get; init; } = [];
    }

    private static IQueryable<MachineRow> Project(FleetDbContext db, IQueryable<Equipment> query) =>
        query.Select(machine => new MachineRow
        {
            Id = machine.Id,
            AssetNo = machine.AssetNo,
            NameAr = machine.NameAr,
            NameEn = machine.NameEn,
            Category = machine.Category,
            TypeName = machine.TypeName,
            SerialNo = machine.SerialNo,
            OwnerId = machine.OwnerId,
            OwnerNumber = db.EquipmentOwners.Where(owner => owner.Id == machine.OwnerId).Select(owner => owner.Number).FirstOrDefault(),
            OwnerName = db.EquipmentOwners.Where(owner => owner.Id == machine.OwnerId).Select(owner => owner.Name).FirstOrDefault(),
            IsGeneric = machine.IsGeneric,
            DefaultPricingMethod = machine.DefaultPricingMethod,
            DefaultRate = machine.DefaultRate,
            FuelIncludedByDefault = machine.FuelIncludedByDefault,
            Status = machine.Status,
            Condition = machine.Condition,
            Description = machine.Description,
            Notes = machine.Notes,
            CurrentProjectId = machine.IsGeneric
                ? null
                : db.EquipmentAssignments.Where(stay => stay.EquipmentId == machine.Id && stay.EndDate == null).Select(stay => (int?)stay.ProjectId).FirstOrDefault(),
            ActiveAgreements = db.EquipmentRentalAgreements.Count(agreement => agreement.EquipmentId == machine.Id && agreement.Status == RentalAgreementStatus.Active),
            CreatedAt = machine.CreatedAt,
            CreatedBy = machine.CreatedBy,
            RegistrationStatus = machine.RegistrationStatus,
            RowVersion = machine.RowVersion,
        });

    private static RentedMachineItem View(MachineRow row, bool seesMoney, IReadOnlySet<int>? visible, List<StatementLine>? lines) => new(
        row.Id, row.AssetNo, row.NameAr, row.NameEn, row.Category.ToString(), row.TypeName, row.SerialNo,
        row.OwnerId is { } ownerId ? new OwnerRef(ownerId, row.OwnerNumber ?? "", row.OwnerName ?? "") : null,
        row.IsGeneric, row.DefaultPricingMethod?.ToString(), seesMoney ? row.DefaultRate : null, row.FuelIncludedByDefault, row.Status.ToString(),
        row.Status == EquipmentStatus.InService,
        row.CurrentProjectId is { } projectId && (visible is null || visible.Contains(projectId)) ? projectId : null,
        row.ActiveAgreements,
        seesMoney && lines is not null ? BalanceView.Of(lines) : null,
        RowVersions.Format(row.RowVersion), row.RegistrationStatus.ToString());

    private static async Task<RentedMachineDetails?> LoadAsync(
        FleetDbContext db, IUserDirectory users, IVisibleProjects visibleProjects, HttpContext httpContext, int equipmentId, bool seesMoney,
        CancellationToken cancellationToken)
    {
        var row = await Project(db, db.Equipment.AsNoTracking().Where(machine => machine.Id == equipmentId && machine.Ownership == EquipmentOwnership.Rented))
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var lines = await OwnerLedger.LinesAsync(db, new LedgerFilter(EquipmentId: equipmentId), cancellationToken);
        var byAgreement = lines.GroupBy(line => line.AgreementId).ToDictionary(group => group.Key, group => group.ToList());

        var agreements = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.EquipmentId == equipmentId)
            .OrderByDescending(agreement => agreement.StartDate)
            .Select(agreement => new
            {
                agreement.Id, agreement.Number, agreement.ProjectId, agreement.PricingMethod, agreement.RateBasis, agreement.Rate, agreement.StartDate,
                agreement.ExpectedEndDate, agreement.ActualReturnDate, agreement.Status, agreement.CustomUnit,
                Usage = db.EquipmentUsages.Where(usage => usage.AgreementId == agreement.Id && usage.Status == RecordStatus.Approved)
                    .Select(usage => new { usage.Method, usage.Quantity, usage.Hours, usage.Minutes }).ToList(),
                Fuel = db.EquipmentFuelRecords.Where(fuel => fuel.AgreementId == agreement.Id && fuel.Status != RecordStatus.Rejected && fuel.Status != RecordStatus.Reversed)
                    .Sum(fuel => (decimal?)fuel.Liters) ?? 0,
            })
            .ToListAsync(cancellationToken);

        var shown = agreements.Where(agreement => visible is null || visible.Contains(agreement.ProjectId)).ToList();
        var history = shown.Select(agreement => new MachineAgreementHistory(
                agreement.Id, agreement.Number, agreement.ProjectId, agreement.PricingMethod?.ToString(), agreement.RateBasis?.ToString(),
                seesMoney ? agreement.Rate : null, agreement.StartDate, agreement.ExpectedEndDate, agreement.ActualReturnDate, agreement.Status.ToString(),
                agreement.Usage.Sum(usage => UsagePricing.BillableQuantity(usage.Method, new UsageQuantity(usage.Quantity, usage.Hours, usage.Minutes))),
                agreement.PricingMethod is { } method ? OwnerLedger.UnitOf(method, agreement.CustomUnit) : agreement.RateBasis?.ToString(),
                agreement.Usage.Count,
                agreement.Fuel,
                seesMoney ? BalanceView.Of(byAgreement.GetValueOrDefault(agreement.Id) ?? []) : null))
            .ToList();

        var people = await Lookups.UsersAsync(users, [row.CreatedBy], cancellationToken);
        return new RentedMachineDetails(
            View(row, seesMoney, visible, lines), row.Description, row.Notes, row.Condition.ToString(), history, agreements.Count - shown.Count,
            agreements.Sum(agreement => agreement.Fuel), row.CreatedAt, FleetPerson.From(row.CreatedBy, people));
    }

    /// <summary>Validates the form onto the machine. Returns the typed internal code (upper-case), or null when none was given.</summary>
    private static async Task<string?> ApplyAsync(MachineForm request, Equipment machine, FleetDbContext db, ValidationErrors errors, bool isNew, CancellationToken cancellationToken)
    {
        var nameAr = Input.RequiredText(request.NameAr, EquipmentConfiguration.NameMaxLength, errors, "nameAr", "The name");
        var nameEn = Input.OptionalText(request.NameEn, EquipmentConfiguration.NameMaxLength, errors, "nameEn", "The English name");
        var category = Input.RequiredName<EquipmentCategory>(request.Category, errors, "category");
        var typeName = Input.RequiredText(request.TypeName, EquipmentConfiguration.TypeNameMaxLength, errors, "typeName", "The type");
        var serialNo = Input.OptionalText(request.SerialNo, EquipmentConfiguration.SerialNoMaxLength, errors, "serialNo", "The plate or serial number");
        var description = Input.OptionalText(request.Description, EquipmentConfiguration.NotesMaxLength, errors, "description", "The description");
        var notes = Input.OptionalText(request.Notes, EquipmentConfiguration.NotesMaxLength, errors, "notes", "Notes");
        var method = Input.OptionalName<PricingMethod>(request.DefaultPricingMethod, errors, "defaultPricingMethod");
        var rate = NumberInput.OptionalMoney(request.DefaultRate, errors, "defaultRate", "The default rate");
        if (method == PricingMethod.Month)
        {
            errors.Add("defaultPricingMethod", "Per month is kept for old agreements only. Choose day, half-day, hour, trip, fixed or custom.");
        }

        if (category == EquipmentCategory.Vehicle)
        {
            errors.Add("category", "Road vehicles are registered in the vehicles section.");
        }

        string? assetNo = null;
        if (Input.Clean(request.AssetNo) is { } code)
        {
            assetNo = code.ToUpperInvariant();
            if (assetNo.Length is < 2 or > EquipmentConfiguration.AssetNoMaxLength || !System.Text.RegularExpressions.Regex.IsMatch(assetNo, "^[A-Z0-9]+(-[A-Z0-9]+)*$"))
            {
                errors.Add("assetNo", "The internal code must be letters or digits in groups joined by single hyphens, for example LD-12.");
            }
        }

        if (request.OwnerId is null or < 1)
        {
            errors.Add("ownerId", "Choose the machine's owner.");
        }
        else if (request.OwnerId != machine.OwnerId || isNew)
        {
            var owner = await db.EquipmentOwners.AsNoTracking().Where(candidate => candidate.Id == request.OwnerId)
                .Select(candidate => new { candidate.IsActive }).SingleOrDefaultAsync(cancellationToken);
            if (owner is null)
            {
                errors.Add("ownerId", "The owner was not found.");
            }
            else if (!owner.IsActive)
            {
                errors.Add("ownerId", "This owner is inactive and can't be given new machines.");
            }
        }

        if (errors.HasErrors)
        {
            return null;
        }

        machine.NameAr = nameAr!;
        machine.NameEn = nameEn ?? nameAr!;
        machine.Category = category!.Value;
        machine.TypeName = typeName!;
        machine.SerialNo = serialNo;
        machine.OwnerId = request.OwnerId;
        machine.Description = description;
        machine.Notes = notes;
        machine.DefaultPricingMethod = method;
        machine.DefaultRate = rate;
        machine.FuelIncludedByDefault = request.FuelIncludedByDefault;
        if (isNew)
        {
            // Generic or identified is decided once: stays and agreements copied it.
            machine.IsGeneric = request.IsGeneric ?? false;
        }

        return assetNo;
    }
}
