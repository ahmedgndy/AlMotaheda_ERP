using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Data.Configurations;
using AlMotaheda.Modules.Subcontractors.Features.ContractItems;
using AlMotaheda.Modules.Subcontractors.Features.Contracts;
using AlMotaheda.Modules.Subcontractors.Features.Payments;
using AlMotaheda.Modules.Subcontractors.Features.Review;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Work;

/// <summary>
/// <c>POST /api/projects/{pid}/subcontractor-work</c>: one line of work done by a subcontractor ("16 يومية إيجار زرجينة",
/// 16 × Day × 450), recorded in one step on the company's <b>open account</b> on the project, opened here the first
/// time (owner decision, 2026-12-05). The amount is computed here; a sent total is never read.
/// </summary>
/// <remarks>
/// <c>pricingMethod</c> is chosen per entry (<see cref="PricingMethods"/>; absent means <c>Quantity</c>, as before):
/// <list type="bullet">
///   <item><c>Quantity</c>: quantity, unit, unit price.</item>
///   <item><c>FixedAmount</c>: only <c>agreedAmount</c>; stored as 1 Lot × the amount.</item>
///   <item><c>Hourly</c> / <c>Daily</c> / <c>PerTrip</c>: quantity (hours, days, whole trips) and unitPrice (the rate); the unit
///   follows the method.</item>
///   <item><c>Custom</c>: quantity, unitPrice and <c>rateUnit</c>, the unit's name as typed.</item>
/// </list>
/// </remarks>
/// <remarks>
/// <list type="bullet">
///   <item>Needs subcontractors Create or Edit and the project in scope; a completed project takes nothing except from
///   an Executive.</item>
///   <item>The entry is a contract item (description, unit, quantity, unit price, project item) and one measurement of
///   all of it, so it is cost, payable and settled exactly like measured contract work, and shows in the project's cost,
///   the subcontractor's account and the item breakdown without copying an amount.</item>
///   <item>Recorded by an active Executive it is approved at once (owner decision, 2026-12-05); anyone else's waits for
///   review (S1). Approval settles any unapplied advance on the account, as an approval always does.</item>
///   <item>A company with a signed contract that covers the whole project (no work item) records on that contract's
///   items instead (409 <c>already_contracted</c>).</item>
///   <item>Idempotent by <c>idempotencyKey</c>: a resend returns the first entry with 200 and records nothing.</item>
/// </list>
/// </remarks>
internal static class RecordWorkEntry
{
    internal sealed record Request(
        int? SubcontractorId,
        string? WorkDate,
        string? Description,
        string? Unit,
        decimal? Quantity,
        decimal? UnitPrice,
        string? WorkType,
        int? ProjectItemId,
        string? Notes,
        string? IdempotencyKey,
        string? PricingMethod = null,
        decimal? AgreedAmount = null,
        string? RateUnit = null);

    /// <param name="OpenedAccount">True when this entry opened the company's open account on the project.</param>
    internal sealed record Result(int ContractId, int ContractItemId, bool OpenedAccount, MeasurementView Measurement);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/projects/{projectId:int}/subcontractor-work", HandleAsync)
            .WithName("RecordSubcontractorWorkEntry")
            .WithSummary("Record a line of subcontractor work (description, unit, quantity × unit price) on the company's open account; an Executive's entry counts at once (idempotent by idempotencyKey)");

    internal static async Task<Results<Created<Result>, Ok<Result>, ValidationProblem, ProblemHttpResult>> HandleAsync(
        int projectId,
        Request request,
        HttpContext httpContext,
        SubcontractorsDbContext db,
        IProjectAccess access,
        IProjectItems projectItems,
        IProjectDirectory directory,
        ContractDetails details,
        ContractGate gate,
        CompanyClock clock,
        SubcontractorsLog log,
        ICodeLists codeLists,
        CancellationToken cancellationToken)
    {
        var lists = await codeLists.GetAsync(cancellationToken);
        if (SubCaller.From(httpContext.User) is not { } caller || !ItemPermissions.CanWrite(caller))
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        if (request.SubcontractorId is null or < 1)
        {
            errors.Add("subcontractorId", "Choose the subcontractor.");
        }

        var workDate = Input.RequiredDate(request.WorkDate, errors, "workDate", "The work date");
        if (workDate > clock.Today)
        {
            errors.Add("workDate", "The work date can't be in the future.");
        }

        var description = Input.RequiredText(request.Description, ContractItemConfiguration.NameMaxLength, errors, "description", "The description");
        var (method, unit, quantity, unitPrice, rateUnit) = Pricing.Read(request, errors, lists);

        var workType = WorkTypes.General;
        if (Input.Clean(request.WorkType) is not null && !lists.TryWorkType(request.WorkType, out workType))
        {
            errors.Add("workType", lists.WorkTypeError("workType"));
        }

        var notes = Input.OptionalText(request.Notes, WorkReview.NoteMaxLength, errors, "notes", "Notes");
        if (request.ProjectItemId is < 1)
        {
            errors.Add("projectItemId", "projectItemId must be a positive number.");
        }

        if (!Guid.TryParse(Input.Clean(request.IdempotencyKey), out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this entry.");
        }

        // The total is the server's: quantity × rate, rounded to piastres, never a typed number (a fixed amount is 1 × it).
        var amount = quantity is { } q && unitPrice is { } p ? WorkRules.MeasurementAmount(q, p) : 0;
        if (quantity is not null && unitPrice is not null)
        {
            if (amount <= 0)
            {
                errors.Add("quantity", "This is too small to be worth anything at this unit price.");
            }
            else if (amount > NumberInput.MaxMoney)
            {
                errors.Add("quantity", $"The total (quantity × unit price) must be at most {NumberInput.MaxMoney:0.00}.");
            }
        }

        if (errors.HasErrors)
        {
            return SubcontractorsProblems.Validation(errors);
        }

        var project = await access.FindVisibleAsync(httpContext.User, projectId, cancellationToken);
        if (project is null)
        {
            return SubcontractorsProblems.ProjectNotFound();
        }

        if (project.WritesBlocked)
        {
            return SubcontractorsProblems.CompletedProject();
        }

        if (await RepeatAsync(db, details, projectId, request.SubcontractorId!.Value, idempotencyKey, caller, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        var company = await db.Subcontractors.AsNoTracking()
            .Where(candidate => candidate.Id == request.SubcontractorId)
            .Select(candidate => new { candidate.Id, candidate.Status })
            .SingleOrDefaultAsync(cancellationToken);
        if (company is null)
        {
            errors.Add("subcontractorId", "The subcontractor was not found.");
            return SubcontractorsProblems.Validation(errors);
        }

        if (request.ProjectItemId is { } projectItemId)
        {
            switch (await ProjectItemLinks.CheckAsync(projectItems, projectId, projectItemId, cancellationToken))
            {
                case ProjectItemCheck.NotFound:
                    errors.Add("projectItemId", "The project item was not found on this project.");
                    return SubcontractorsProblems.Validation(errors);
                case ProjectItemCheck.Inactive:
                    return SubcontractorsProblems.InactiveItem();
            }
        }

        // Asked before the transaction: the Executive check reads Access.
        var approveNow = await gate.IsActiveExecutiveAsync(caller.Principal, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(projectId), cancellationToken))
        {
            return SubcontractorsProblems.TryAgainLater();
        }

        // A resend that raced this one and committed first.
        if (await RepeatAsync(db, details, projectId, company.Id, idempotencyKey, caller, cancellationToken) is { } committed)
        {
            return committed;
        }

        var now = clock.UtcNow;
        var account = await db.SubContracts
            .Where(contract => contract.ProjectId == projectId && contract.SubcontractorId == company.Id && contract.ProjectItemId == null)
            .SingleOrDefaultAsync(cancellationToken);
        var opened = false;
        if (account is null)
        {
            if (company.Status != SubcontractorStatus.Active)
            {
                return SubcontractorsProblems.InactiveSubcontractor();
            }

            account = new SubContract
            {
                SubcontractorId = company.Id,
                ProjectId = projectId,
                Model = ContractModel.OpenAccount,
                Value = 0,
                RetentionPercent = 0,
                StartDate = workDate!.Value,
                Status = ContractStatus.Active,
                Review = ContractReview.NotRequired,
                Scope = "حساب مفتوح — Open account",
                CreatedAt = now,
                CreatedBy = caller.UserId,
            };
            db.SubContracts.Add(account);
            opened = true;
        }
        else if (account.Model != ContractModel.OpenAccount)
        {
            return SubcontractorsProblems.Conflict(
                SubcontractorsProblems.AlreadyContracted,
                "This subcontractor has a contract on this project. Record the work on that contract's items.");
        }
        else if (account.Status == ContractStatus.Completed)
        {
            return SubcontractorsProblems.CompletedContract();
        }

        var item = new ContractItem
        {
            Contract = account,
            ProjectItemId = request.ProjectItemId,
            Name = description!,
            WorkType = workType,
            Unit = unit,
            Quantity = quantity!.Value,
            UnitPrice = unitPrice!.Value,
            PricingMethod = method,
            RateUnit = rateUnit,
            Notes = notes,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        db.ContractItems.Add(item);

        var measurement = new ProgressMeasurement
        {
            ContractItem = item,
            MeasuredOn = workDate!.Value,
            Quantity = quantity.Value,
            UnitPrice = unitPrice.Value,
            Amount = amount,
            Status = approveNow ? WorkStatus.Approved : WorkStatus.Recorded,
            Note = notes,
            IdempotencyKey = idempotencyKey,
            ReviewedAt = approveNow ? now : null,
            ReviewedBy = approveNow ? caller.UserId : null,
            CreatedAt = now,
            CreatedBy = caller.UserId,
        };
        db.ProgressMeasurements.Add(measurement);

        if (!approveNow)
        {
            db.Notify(await directory.ManagerIdsAsync(projectId, cancellationToken), caller.UserId, NoticeTypes.MeasurementRecorded, measurement, projectId,
                "سجّل {actor} أعمال مقاول باطن جديدة — في انتظار المراجعة.", "{actor} recorded new subcontractor work — waiting for review.");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (approveNow)
            {
                // Approved work takes any money already paid on the account and not applied yet (S3).
                await ContractSettlement.ApplyAsync(db, account.Id, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (SqlViolations.IsUnique(exception, ProgressMeasurementConfiguration.IdempotencyKeyIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await RepeatAsync(db, details, projectId, company.Id, idempotencyKey, caller, cancellationToken) ?? SubcontractorsProblems.KeyUsedElsewhere();
        }
        catch (DbUpdateException exception) when (item.ProjectItemId is not null && SqlViolations.IsReferenceOrCheck(exception))
        {
            return SubcontractorsProblems.ItemRemoved();
        }

        await transaction.CommitAsync(cancellationToken);
        log.WorkEntryRecorded(caller.UserId, projectId, account.Id, measurement.Id, opened, approveNow);

        var view = await details.MeasurementAsync(projectId, measurement.Id, caller.SeesMoney, cancellationToken);
        return TypedResults.Created(
            $"/api/projects/{projectId}/subcontract-measurements/{measurement.Id}",
            new Result(account.Id, item.Id, opened, view!));
    }

    /// <summary>The entry already made with this key: 200 when it is this company's on this project, 409 otherwise.</summary>
    private static async Task<Results<Created<Result>, Ok<Result>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        SubcontractorsDbContext db, ContractDetails details, int projectId, int subcontractorId, Guid key, SubCaller caller, CancellationToken cancellationToken)
    {
        var existing = await db.ProgressMeasurements.AsNoTracking()
            .Where(measurement => measurement.IdempotencyKey == key)
            .Select(measurement => new
            {
                measurement.Id,
                measurement.ContractItemId,
                measurement.ContractItem.ContractId,
                measurement.ContractItem.Contract.ProjectId,
                measurement.ContractItem.Contract.SubcontractorId,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (existing.ProjectId != projectId || existing.SubcontractorId != subcontractorId)
        {
            return SubcontractorsProblems.KeyUsedElsewhere();
        }

        var view = await details.MeasurementAsync(projectId, existing.Id, caller.SeesMoney, cancellationToken);
        return TypedResults.Ok(new Result(existing.ContractId, existing.ContractItemId, false, view!));
    }
}

/// <summary>Reads a work entry's pricing: every method becomes a unit, a quantity and a rate, so the amount is always quantity × rate.</summary>
internal static class Pricing
{
    public static (string Method, string Unit, decimal? Quantity, decimal? Rate, string? RateUnit) Read(RecordWorkEntry.Request request, ValidationErrors errors, CodeListSnapshot lists)
    {
        var method = PricingMethods.Quantity;
        if (Input.Clean(request.PricingMethod) is not null && !PricingMethods.TryParse(request.PricingMethod, out method))
        {
            errors.Add("pricingMethod", $"pricingMethod must be one of: {string.Join(", ", PricingMethods.All)}.");
            return (PricingMethods.Quantity, "", null, null, null);
        }

        if (method != PricingMethods.FixedAmount && request.AgreedAmount is not null)
        {
            errors.Add("agreedAmount", "agreedAmount is only for a fixed amount; this total is computed from the quantity and the rate.");
        }

        switch (method)
        {
            case PricingMethods.FixedAmount:
                if (request.Quantity is not null || request.UnitPrice is not null)
                {
                    errors.Add("agreedAmount", "A fixed amount takes only the agreed total: send agreedAmount without a quantity or a unit price.");
                }

                var agreed = NumberInput.RequiredMoney(request.AgreedAmount, errors, "agreedAmount", "The agreed amount");
                return (method, PricingMethods.UnitOf(method)!, agreed is null ? null : 1m, agreed, null);

            case PricingMethods.Quantity:
                if (!lists.TryUnit(request.Unit, out var unit))
                {
                    errors.Add("unit", lists.UnitError);
                }

                return (method, unit,
                    NumberInput.RequiredQuantity(request.Quantity, errors, "quantity", "The quantity"),
                    NumberInput.RequiredMoney(request.UnitPrice, errors, "unitPrice", "The unit price"),
                    null);

            default:
                var (count, rate) = method switch
                {
                    PricingMethods.Hourly => ("The hours", "The hourly rate"),
                    PricingMethods.Daily => ("The days", "The daily rate"),
                    PricingMethods.PerTrip => ("The trips", "The price per trip"),
                    _ => ("The quantity", "The rate"),
                };
                var quantity = NumberInput.RequiredQuantity(request.Quantity, errors, "quantity", count);
                if (method == PricingMethods.PerTrip && quantity is { } trips && trips != decimal.Truncate(trips))
                {
                    errors.Add("quantity", "The trips must be a whole number.");
                }

                var rateUnit = method == PricingMethods.Custom
                    ? Input.RequiredText(request.RateUnit, ContractItemConfiguration.RateUnitMaxLength, errors, "rateUnit", "The unit name")
                    : null;
                return (method, PricingMethods.UnitOf(method)!, quantity, NumberInput.RequiredMoney(request.UnitPrice, errors, "unitPrice", rate), rateUnit);
        }
    }
}
