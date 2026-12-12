using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Fleet.Common;
using AlMotaheda.Modules.Fleet.Data;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using AlMotaheda.Modules.Fleet.Security;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Fleet.Features.OwnerAccounts;

/// <summary>The money of an owner, a machine or an agreement: from approved records only; pending shown apart.</summary>
internal sealed record BalanceView(
    decimal Rental, decimal Charges, decimal OwnerFuel, decimal Gross, decimal Deductions, decimal Net, decimal Paid, decimal Remaining,
    decimal PendingReview, string PaymentState)
{
    public static BalanceView Of(OwnerBalance balance, decimal pending) => new(
        balance.Rental, balance.Charges, balance.OwnerFuel, balance.Gross, balance.Deductions, balance.Net, balance.Paid, balance.Remaining, pending,
        OwnerPaymentStates.Of(balance));

    public static BalanceView Of(IReadOnlyCollection<StatementLine> lines) => Of(OwnerLedger.Balance(lines), OwnerLedger.PendingReview(lines));
}

internal sealed record OwnerListItem(
    int Id, string Number, string Name, string? ContactPerson, string? Phone, string? Address, bool IsActive, int MachineCount, int ActiveAgreements,
    BalanceView? Totals, string RowVersion);

internal sealed record OwnerMachine(int Id, string AssetNo, string NameAr, string TypeName, string Category, string Status, bool IsGeneric,
    string? DefaultPricingMethod, decimal? DefaultRate);

internal sealed record OwnerAgreement(
    int Id, string Number, int ProjectId, int EquipmentId, string AssetNo, string EquipmentNameAr, string? PricingMethod, string? RateBasis,
    decimal? Rate, DateOnly StartDate, DateOnly ExpectedEndDate, string Status, BalanceView? Balance);

internal sealed record OwnerDetails(
    int Id, string Number, string Name, string? ContactPerson, string? Phone, string? Address, string? Notes, bool IsActive, int? LegacySupplierId,
    IReadOnlyList<OwnerMachine> Machines, IReadOnlyList<OwnerAgreement> Agreements, BalanceView? Totals, DateTime CreatedAt, FleetPerson CreatedBy,
    string RowVersion);

internal sealed record StatementLineView(
    string Kind, int RecordId, DateOnly Date, int ProjectId, int AgreementId, string AgreementNumber, int EquipmentId, string AssetNo,
    string EquipmentNameAr, string Description, decimal? Quantity, string? Unit, decimal? Rate, decimal Owed, decimal Settled, decimal? Balance,
    string Status, bool Counts, string AgreementPaymentState, int? PaymentRequestId, int? EquipmentCostId);

/// <summary>A statement (owner or machine): the lines, a running balance of the counted ones, and the totals.</summary>
internal sealed record StatementView(IReadOnlyList<StatementLineView> Lines, BalanceView Totals, int HiddenLines);

/// <summary>Builds statements: filters, visible projects, the payment-state filter and the running balance.</summary>
internal static class Statements
{
    public static async Task<Results<Ok<StatementView>, ValidationProblem, ProblemHttpResult>> BuildAsync(
        FleetDbContext db,
        IVisibleProjects visibleProjects,
        HttpContext httpContext,
        LedgerFilter baseFilter,
        string? projectId,
        string? equipmentId,
        string? agreementId,
        string? from,
        string? to,
        string? kind,
        string? paymentStatus,
        CancellationToken cancellationToken)
    {
        var errors = new ValidationErrors();
        var fromDate = Input.OptionalDate(from, errors, "from", "from");
        var toDate = Input.OptionalDate(to, errors, "to", "to");
        var project = ParseId(projectId, errors, "projectId");
        var machine = ParseId(equipmentId, errors, "equipmentId");
        var agreement = ParseId(agreementId, errors, "agreementId");
        var wantedKind = Input.Clean(kind);
        if (wantedKind is not null && !StatementKinds.All.Contains(wantedKind))
        {
            errors.Add("kind", $"kind must be one of: {string.Join(", ", StatementKinds.All)}.");
        }

        var wantedState = Input.Clean(paymentStatus);
        if (wantedState is not null && !OwnerPaymentStates.All.Contains(wantedState))
        {
            errors.Add("paymentStatus", $"paymentStatus must be one of: {string.Join(", ", OwnerPaymentStates.All)}.");
        }

        if (errors.HasErrors)
        {
            return FleetProblems.Validation(errors);
        }

        var filter = baseFilter with
        {
            ProjectId = baseFilter.ProjectId ?? project,
            EquipmentId = baseFilter.EquipmentId ?? machine,
            AgreementId = baseFilter.AgreementId ?? agreement,
            From = fromDate,
            To = toDate,
            Kind = wantedKind,
        };

        var lines = await OwnerLedger.LinesAsync(db, filter, cancellationToken);

        // The payment state of each agreement is over its whole life (no date or kind filter), as it is on the agreement.
        var agreementIds = lines.Select(line => line.AgreementId).Distinct().ToList();
        var states = new Dictionary<int, string>();
        foreach (var id in agreementIds)
        {
            states[id] = OwnerPaymentStates.Of(await OwnerLedger.AgreementBalanceAsync(db, id, cancellationToken));
        }

        if (wantedState is not null)
        {
            lines = lines.Where(line => states[line.AgreementId] == wantedState).ToList();
        }

        var visible = await visibleProjects.IdsAsync(httpContext.User, cancellationToken);
        var hidden = visible is null ? 0 : lines.Count(line => !visible.Contains(line.ProjectId));
        if (visible is not null)
        {
            lines = lines.Where(line => visible.Contains(line.ProjectId)).ToList();
        }

        decimal running = 0;
        var views = new List<StatementLineView>(lines.Count);
        foreach (var line in lines)
        {
            decimal? balance = null;
            if (line.Counts)
            {
                running = Money.Round(running + line.Owed - line.Settled);
                balance = running;
            }

            views.Add(new StatementLineView(
                line.Kind, line.RecordId, line.Date, line.ProjectId, line.AgreementId, line.AgreementNumber, line.EquipmentId, line.AssetNo,
                line.EquipmentNameAr, line.Description, line.Quantity, line.Unit, line.Rate, line.Owed, line.Settled, balance, line.Status, line.Counts,
                states[line.AgreementId], line.PaymentRequestId, line.EquipmentCostId));
        }

        return TypedResults.Ok(new StatementView(views, BalanceView.Of(lines), hidden));
    }

    private static int? ParseId(string? value, ValidationErrors errors, string field)
    {
        if (Input.Clean(value) is not { } text)
        {
            return null;
        }

        if (int.TryParse(text, out var id) && id > 0)
        {
            return id;
        }

        errors.Add(field, $"{field} is not valid.");
        return null;
    }
}

/// <summary>
/// The equipment owners (ملاك ومؤجرو المعدات): a list of its own, never the supplier list. View with equipment View;
/// totals and statements with equipment See money; add with equipment Create; edit with equipment Edit.
/// </summary>
internal static class EquipmentOwnerEndpoints
{
    internal sealed record OwnerForm(string? Name, string? ContactPerson, string? Phone, string? Address, string? Notes, bool? IsActive, string? RowVersion = null);

    internal sealed record ListResponse(IReadOnlyList<OwnerListItem> Items);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/equipment-owners", ListAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("ListEquipmentOwners")
            .WithSummary("Equipment owners and rental companies (never suppliers), with their totals (See money). search, active");

        api.MapGet("/equipment-owners/{ownerId:int}", GetAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.View)
            .WithName("GetEquipmentOwner")
            .WithSummary("One equipment owner: details, machines, agreements and totals (See money)");

        api.MapPost("/equipment-owners", CreateAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Create)
            .WithName("CreateEquipmentOwner")
            .WithSummary("Add an equipment owner or rental company. 409 owner_name_taken");

        api.MapPut("/equipment-owners/{ownerId:int}", UpdateAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.Edit)
            .WithName("UpdateEquipmentOwner")
            .WithSummary("Edit an equipment owner (rowVersion). Deactivating keeps its history");

        api.MapGet("/equipment-owners/{ownerId:int}/statement", StatementAsync)
            .RequirePermission(FleetPermissions.Module, PermissionAction.SeeMoney)
            .WithName("GetEquipmentOwnerStatement")
            .WithSummary("An owner's account statement: work, charges, owner-billed fuel, deductions and payments. Filters: projectId, equipmentId, agreementId, from, to, kind, paymentStatus");
    }

    internal static async Task<Results<Ok<ListResponse>, ValidationProblem, ProblemHttpResult>> ListAsync(
        HttpContext httpContext, FleetDbContext db, CancellationToken cancellationToken, string? search = null, bool? active = null)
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

        var query = db.EquipmentOwners.AsNoTracking();
        if (text is not null)
        {
            query = query.Where(owner => owner.Name.Contains(text) || owner.Number.Contains(text) || (owner.Phone != null && owner.Phone.Contains(text))
                                         || (owner.ContactPerson != null && owner.ContactPerson.Contains(text)));
        }

        if (active is { } wanted)
        {
            query = query.Where(owner => owner.IsActive == wanted);
        }

        var owners = await query.OrderByDescending(owner => owner.IsActive).ThenBy(owner => owner.Name)
            .Select(owner => new
            {
                Owner = owner,
                Machines = db.Equipment.Count(machine => machine.OwnerId == owner.Id),
                Active = db.EquipmentRentalAgreements.Count(agreement => agreement.OwnerId == owner.Id && agreement.Status == RentalAgreementStatus.Active),
            })
            .ToListAsync(cancellationToken);

        Dictionary<int, List<StatementLine>>? byOwner = null;
        if (caller.SeesMoney && owners.Count > 0)
        {
            byOwner = (await OwnerLedger.LinesAsync(db, new LedgerFilter(), cancellationToken))
                .GroupBy(line => line.OwnerId).ToDictionary(group => group.Key, group => group.ToList());
        }

        var items = owners.Select(row => new OwnerListItem(
                row.Owner.Id, row.Owner.Number, row.Owner.Name, row.Owner.ContactPerson, row.Owner.Phone, row.Owner.Address, row.Owner.IsActive,
                row.Machines, row.Active,
                byOwner is null ? null : BalanceView.Of(byOwner.GetValueOrDefault(row.Owner.Id) ?? []),
                RowVersions.Format(row.Owner.RowVersion)))
            .ToList();
        return TypedResults.Ok(new ListResponse(items));
    }

    internal static async Task<Results<Ok<OwnerDetails>, ProblemHttpResult>> GetAsync(
        int ownerId, HttpContext httpContext, FleetDbContext db, IUserDirectory users, CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var details = await LoadAsync(db, users, ownerId, caller.SeesMoney, cancellationToken);
        return details is null ? OwnerNotFound() : TypedResults.Ok(details);
    }

    internal static async Task<Results<Created<OwnerDetails>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        OwnerForm request, HttpContext httpContext, FleetDbContext db, IUserDirectory users, CompanyClock clock, FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var owner = new EquipmentOwner { CreatedAt = clock.UtcNow, CreatedBy = caller.UserId };
        if (!Apply(request, owner, errors))
        {
            return FleetProblems.Validation(errors);
        }

        if (await db.EquipmentOwners.AnyAsync(candidate => candidate.Name == owner.Name, cancellationToken))
        {
            return NameTaken();
        }

        db.EquipmentOwners.Add(owner);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentOwnerConfiguration.NameIndex))
        {
            return NameTaken();
        }

        log.OwnerSaved(caller.UserId, owner.Id, "created");
        var details = await LoadAsync(db, users, owner.Id, caller.SeesMoney, cancellationToken);
        return TypedResults.Created($"/api/equipment-owners/{owner.Id}", details!);
    }

    internal static async Task<Results<Ok<OwnerDetails>, ValidationProblem, ProblemHttpResult>> UpdateAsync(
        int ownerId, OwnerForm request, HttpContext httpContext, FleetDbContext db, IUserDirectory users, CompanyClock clock, FleetLog log,
        CancellationToken cancellationToken)
    {
        if (FleetCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        var owner = await db.EquipmentOwners.SingleOrDefaultAsync(candidate => candidate.Id == ownerId, cancellationToken);
        if (owner is null)
        {
            return OwnerNotFound();
        }

        if (!Apply(request, owner, errors) || rowVersion is null)
        {
            return FleetProblems.Validation(errors);
        }

        if (await db.EquipmentOwners.AnyAsync(candidate => candidate.Name == owner.Name && candidate.Id != ownerId, cancellationToken))
        {
            return NameTaken();
        }

        owner.UpdatedAt = clock.UtcNow;
        owner.UpdatedBy = caller.UserId;
        db.Entry(owner).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, EquipmentOwnerConfiguration.NameIndex))
        {
            return NameTaken();
        }

        log.OwnerSaved(caller.UserId, owner.Id, "updated");
        return TypedResults.Ok((await LoadAsync(db, users, owner.Id, caller.SeesMoney, cancellationToken))!);
    }

    internal static async Task<Results<Ok<StatementView>, ValidationProblem, ProblemHttpResult>> StatementAsync(
        int ownerId, HttpContext httpContext, FleetDbContext db, IVisibleProjects visibleProjects, CancellationToken cancellationToken,
        string? projectId = null, string? equipmentId = null, string? agreementId = null, string? from = null, string? to = null, string? kind = null,
        string? paymentStatus = null)
    {
        if (!await db.EquipmentOwners.AnyAsync(owner => owner.Id == ownerId, cancellationToken))
        {
            return OwnerNotFound();
        }

        return await Statements.BuildAsync(db, visibleProjects, httpContext, new LedgerFilter(OwnerId: ownerId), projectId, equipmentId, agreementId, from, to,
            kind, paymentStatus, cancellationToken);
    }

    internal static async Task<OwnerDetails?> LoadAsync(FleetDbContext db, IUserDirectory users, int ownerId, bool seesMoney, CancellationToken cancellationToken)
    {
        var owner = await db.EquipmentOwners.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == ownerId, cancellationToken);
        if (owner is null)
        {
            return null;
        }

        var machines = await db.Equipment.AsNoTracking().Where(machine => machine.OwnerId == ownerId).OrderBy(machine => machine.AssetNo)
            .Select(machine => new OwnerMachine(machine.Id, machine.AssetNo, machine.NameAr, machine.TypeName, machine.Category.ToString(), machine.Status.ToString(),
                machine.IsGeneric, machine.DefaultPricingMethod.HasValue ? machine.DefaultPricingMethod.Value.ToString() : null, seesMoney ? machine.DefaultRate : null))
            .ToListAsync(cancellationToken);

        var agreements = await db.EquipmentRentalAgreements.AsNoTracking().Where(agreement => agreement.OwnerId == ownerId)
            .OrderBy(agreement => agreement.Status == RentalAgreementStatus.Active ? 0 : 1).ThenByDescending(agreement => agreement.StartDate)
            .Select(agreement => new
            {
                agreement.Id, agreement.Number, agreement.ProjectId, agreement.EquipmentId, agreement.Equipment.AssetNo, agreement.Equipment.NameAr,
                agreement.PricingMethod, agreement.RateBasis, agreement.Rate, agreement.StartDate, agreement.ExpectedEndDate, agreement.Status,
            })
            .ToListAsync(cancellationToken);

        Dictionary<int, List<StatementLine>> lines = [];
        BalanceView? totals = null;
        if (seesMoney)
        {
            var all = await OwnerLedger.LinesAsync(db, new LedgerFilter(OwnerId: ownerId), cancellationToken);
            lines = all.GroupBy(line => line.AgreementId).ToDictionary(group => group.Key, group => group.ToList());
            totals = BalanceView.Of(all);
        }

        var people = await Lookups.UsersAsync(users, [owner.CreatedBy], cancellationToken);
        return new OwnerDetails(
            owner.Id, owner.Number, owner.Name, owner.ContactPerson, owner.Phone, owner.Address, owner.Notes, owner.IsActive, owner.LegacySupplierId, machines,
            agreements.Select(agreement => new OwnerAgreement(
                agreement.Id, agreement.Number, agreement.ProjectId, agreement.EquipmentId, agreement.AssetNo, agreement.NameAr, agreement.PricingMethod?.ToString(),
                agreement.RateBasis?.ToString(), seesMoney ? agreement.Rate : null, agreement.StartDate, agreement.ExpectedEndDate, agreement.Status.ToString(),
                seesMoney ? BalanceView.Of(lines.GetValueOrDefault(agreement.Id) ?? []) : null)).ToList(),
            totals, owner.CreatedAt, FleetPerson.From(owner.CreatedBy, people), RowVersions.Format(owner.RowVersion));
    }

    private static bool Apply(OwnerForm request, EquipmentOwner owner, ValidationErrors errors)
    {
        var name = Input.RequiredText(request.Name, EquipmentOwnerConfiguration.NameMaxLength, errors, "name", "The name");
        var contact = Input.OptionalText(request.ContactPerson, EquipmentOwnerConfiguration.ContactMaxLength, errors, "contactPerson", "The contact person");
        var phone = Input.OptionalText(request.Phone, EquipmentOwnerConfiguration.PhoneMaxLength, errors, "phone", "The phone");
        var address = Input.OptionalText(request.Address, EquipmentOwnerConfiguration.AddressMaxLength, errors, "address", "The address");
        var notes = Input.OptionalText(request.Notes, EquipmentOwnerConfiguration.NotesMaxLength, errors, "notes", "Notes");
        if (errors.HasErrors)
        {
            return false;
        }

        owner.Name = name!;
        owner.ContactPerson = contact;
        owner.Phone = phone;
        owner.Address = address;
        owner.Notes = notes;
        owner.IsActive = request.IsActive ?? owner.IsActive;
        return true;
    }

    public const string NameTakenCode = "owner_name_taken";

    private static ProblemHttpResult NameTaken() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, NameTakenCode, "Another equipment owner already has this name.");

    public static ProblemHttpResult OwnerNotFound() => FleetProblems.NotFound("equipment owner");
}
