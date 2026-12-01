using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.BuildingBlocks.Data;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.BuildingBlocks.Time;
using AlMotaheda.BuildingBlocks.Validation;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Procurement.Common;
using AlMotaheda.Modules.Procurement.Data;
using AlMotaheda.Modules.Procurement.Data.Configurations;
using AlMotaheda.Modules.Projects.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Procurement.Features.Receipts;

/// <summary>
/// <c>POST /api/procurement/purchase-orders/{id}/receipts</c> <c>{ receivedOn, deliveryNoteNo?, notes?, idempotencyKey?, lines: [{ orderLineId, quantity }] }</c>:
/// the goods receipt note, recorded on site by a member of the project's team with site Create (or an Executive).
/// Purchasing can't record receipts. Partial deliveries are normal; more than is still due (ordered − accepted −
/// waiting for inspection) is refused. A new receipt waits for inspection: nothing on it is owed yet.
/// <c>POST /api/procurement/goods-receipts/{id}/inspect</c> <c>{ lines: [{ orderLineId, acceptedQuantity }], note?, rowVersion }</c>:
/// someone else than the recorder (the project's manager, an Accountant or an Executive, with procurement Approve)
/// accepts all, part or none of each line; only accepted quantities can be invoiced and the rest may be delivered again.
/// <c>GET /api/procurement/goods-receipts/{id}</c> (procurement View).
/// </summary>
internal static class ReceiptEndpoints
{
    internal sealed record LineRequest(int? OrderLineId, decimal? Quantity);

    internal sealed record Request(string? ReceivedOn, string? DeliveryNoteNo, string? Notes, IReadOnlyList<LineRequest>? Lines, string? IdempotencyKey = null);

    internal sealed record InspectLineRequest(int? OrderLineId, decimal? AcceptedQuantity);

    internal sealed record InspectRequest(IReadOnlyList<InspectLineRequest>? Lines, string? Note, string? RowVersion);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/procurement/purchase-orders/{orderId:int}/receipts", RecordAsync)
            .RequirePermission(ProcurementPermissions.Site, PermissionAction.Create)
            .WithName("RecordGoodsReceipt")
            .WithSummary("Record goods received on site (site Create, project team); waits for inspection. 409 exceeds_ordered, receipt_exists, invalid_status");

        api.MapPost("/procurement/goods-receipts/{receiptId:int}/inspect", InspectAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.Approve)
            .WithName("InspectGoodsReceipt")
            .WithSummary("Accept all, part or none of a delivery (project manager, Accountant or Executive; never the recorder). 409 own_record, invalid_status");

        api.MapGet("/procurement/goods-receipts/{receiptId:int}", GetAsync)
            .RequirePermission(ProcurementPermissions.Module, PermissionAction.View)
            .WithName("GetGoodsReceipt")
            .WithSummary("Get one goods receipt note with its inspection");
    }

    internal static async Task<Results<Created<ReceiptView>, Ok<ReceiptView>, ValidationProblem, ProblemHttpResult>> RecordAsync(
        int orderId, Request request, HttpContext httpContext, ProcurementDbContext db, IProjectAccess access, IProjectDirectory directory,
        IUserDirectory users, ProcurementViews views, CompanyClock clock, ProcurementLog log, CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var receivedOn = Input.RequiredDate(request.ReceivedOn, errors, "receivedOn", "The receipt date");
        if (receivedOn > clock.Today)
        {
            errors.Add("receivedOn", "Goods can't be received in the future.");
        }

        var deliveryNote = Input.OptionalText(request.DeliveryNoteNo, ProcurementColumns.ReferenceMaxLength, errors, "deliveryNoteNo", "The delivery note number");
        var notes = Input.OptionalText(request.Notes, ProcurementColumns.NoteMaxLength, errors, "notes", "Notes");
        Guid? idempotencyKey = null;
        if (Input.Clean(request.IdempotencyKey) is { } keyText)
        {
            if (!Guid.TryParse(keyText, out var parsed) || parsed == Guid.Empty)
            {
                errors.Add("idempotencyKey", "idempotencyKey must be a GUID made by the client for this receipt.");
            }
            else
            {
                idempotencyKey = parsed;
            }
        }

        var lines = request.Lines ?? [];
        if (lines.Count == 0)
        {
            errors.Add("lines", "Receive at least one line.");
        }

        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].OrderLineId is not > 0)
            {
                errors.Add($"lines[{index}].orderLineId", "The order line is required.");
            }

            NumberInput.RequiredQuantity(lines[index].Quantity, errors, $"lines[{index}].quantity", "The quantity");
        }

        if (lines.Select(line => line.OrderLineId).Distinct().Count() != lines.Count)
        {
            errors.Add("lines", "Each order line appears once per receipt.");
        }

        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var order = await db.PurchaseOrders.Include(candidate => candidate.Lines).SingleOrDefaultAsync(candidate => candidate.Id == orderId, cancellationToken);
        var project = await DocumentScope.ProjectAsync(access, httpContext.User, order?.ProjectId, cancellationToken);
        if (order is null || project is null)
        {
            return ProcurementProblems.NotFound("purchase order");
        }

        // A retried form: the receipt it already made, never a second one.
        if (idempotencyKey is { } key && await RepeatAsync(db, views, key, order.Id, cancellationToken) is { } repeat)
        {
            return repeat;
        }

        // The receiving person is on the project's team (engineer or manager), never Purchasing or the office.
        if (project.CallerResponsibility is null && !project.CallerIsExecutive)
        {
            return ProcurementProblems.NotAMember();
        }

        if (project.WritesBlocked)
        {
            return ProcurementProblems.CompletedProject();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(project.ProjectId), cancellationToken))
        {
            return ProcurementProblems.TryAgainLater();
        }

        if (idempotencyKey is { } lockedKey && await RepeatAsync(db, views, lockedKey, order.Id, cancellationToken) is { } committed)
        {
            return committed;
        }

        if (!order.IsOpen)
        {
            return ProcurementProblems.WrongStatus($"Goods are received on an open order. This one is {order.Status}.");
        }

        // The same delivery note twice on one order is the same delivery recorded twice.
        if (deliveryNote is not null && await db.GoodsReceipts.AnyAsync(receipt => receipt.OrderId == order.Id && receipt.DeliveryNoteNo == deliveryNote, cancellationToken))
        {
            return ProcurementProblems.DuplicateReceipt(deliveryNote);
        }

        var totals = await ChainQuantities.ReceiptTotalsAsync(db, order.Lines.Select(line => line.Id).ToList(), cancellationToken);
        var receipt = new GoodsReceipt
        {
            OrderId = order.Id,
            ProjectId = order.ProjectId,
            ReceivedOn = receivedOn!.Value,
            DeliveryNoteNo = deliveryNote,
            Notes = notes,
            IdempotencyKey = idempotencyKey,
            CreatedAt = clock.UtcNow,
            CreatedBy = caller.UserId,
        };

        foreach (var line in lines)
        {
            var orderLine = order.Lines.SingleOrDefault(candidate => candidate.Id == line.OrderLineId);
            if (orderLine is null)
            {
                return ProcurementProblems.Validation("lines", $"Line {line.OrderLineId} isn't on this order.");
            }

            var counted = totals.GetValueOrDefault(orderLine.Id) ?? ReceiptTotals.None;
            if (line.Quantity > ProcurementRules.StillDue(orderLine.Quantity, counted.Counted))
            {
                return ProcurementProblems.MoreThanOrdered(orderLine.Description);
            }

            receipt.Lines.Add(new GoodsReceiptLine { OrderLineId = orderLine.Id, Quantity = line.Quantity!.Value });
            totals[orderLine.Id] = counted with { Delivered = counted.Delivered + line.Quantity.Value, Pending = counted.Pending + line.Quantity.Value };
        }

        db.GoodsReceipts.Add(receipt);
        var (anything, everything) = ProcurementRules.ReceiptState(order.Lines.Select(line => (line.Quantity, totals.GetValueOrDefault(line.Id) ?? ReceiptTotals.None)));
        order.Received(anything, everything);

        // The people who inspect it: the project's managers and the Accountants, and the supply request's author.
        var requester = await db.Requisitions.AsNoTracking().Where(requisition => requisition.Id == order.RequisitionId).Select(requisition => requisition.CreatedBy).SingleAsync(cancellationToken);
        var accountants = await users.ListActiveAsync([AccessRoles.Accountant], cancellationToken);
        var text = ReceiptNotices.Quantities(order, receipt.Lines, totals);
        db.Notify(
            (await directory.ManagerIdsAsync(order.ProjectId, cancellationToken)).Concat(accountants.Select(user => user.Id)).Append(requester),
            caller.UserId, NoticeTypes.DeliveryRecorded, receipt, order.ProjectId,
            $"سجّل {{actor}} توريد {text.Ar} لمشروع {project.NameAr} على أمر الشراء {order.Number} — في انتظار الفحص والاستلام.",
            $"{{actor}} recorded a delivery of {text.En} for project {project.NameEn} on {order.Number} — waiting for inspection.");

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        log.GoodsReceived(caller.UserId, order.Id, receipt.Id);
        return TypedResults.Created($"/api/procurement/goods-receipts/{receipt.Id}", (await views.ReceiptAsync(receipt.Id, cancellationToken))!);
    }

    internal static async Task<Results<Ok<ReceiptView>, ValidationProblem, ProblemHttpResult>> InspectAsync(
        int receiptId, InspectRequest request, HttpContext httpContext, ProcurementDbContext db, IProjectAccess access,
        IUserDirectory users, ProcurementViews views, CompanyClock clock, ProcurementLog log, CancellationToken cancellationToken)
    {
        if (ProcurementCaller.From(httpContext.User) is not { } caller)
        {
            return ApiProblem.ForbiddenResult();
        }

        var errors = new ValidationErrors();
        var note = Input.OptionalText(request.Note, ProcurementColumns.NoteMaxLength, errors, "note", "The note");
        var rowVersion = RowVersions.Parse(request.RowVersion, errors);
        var lines = request.Lines ?? [];
        if (lines.Count == 0)
        {
            errors.Add("lines", "Give the accepted quantity of every line.");
        }

        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].OrderLineId is not > 0)
            {
                errors.Add($"lines[{index}].orderLineId", "The order line is required.");
            }

            if (lines[index].AcceptedQuantity is not { } given || given < 0 || decimal.Round(given, 3) != given)
            {
                errors.Add($"lines[{index}].acceptedQuantity", "The accepted quantity is zero or more, with at most 3 decimals.");
            }
        }

        if (lines.Select(line => line.OrderLineId).Distinct().Count() != lines.Count)
        {
            errors.Add("lines", "Each order line appears once.");
        }

        if (errors.HasErrors)
        {
            return ProcurementProblems.Validation(errors);
        }

        var receipt = await db.GoodsReceipts.Include(candidate => candidate.Lines).SingleOrDefaultAsync(candidate => candidate.Id == receiptId, cancellationToken);
        var project = await DocumentScope.ProjectAsync(access, httpContext.User, receipt?.ProjectId, cancellationToken);
        if (receipt is null || project is null)
        {
            return ProcurementProblems.NotFound("goods receipt");
        }

        // The inspector: the project's manager, an Accountant or an Executive.
        if (!project.CallerIsManager && !caller.IsAccountant && !caller.IsExecutive)
        {
            return ProcurementProblems.NotAnInspector();
        }

        if (receipt.CreatedBy == caller.UserId)
        {
            return ProcurementProblems.OwnReceipt();
        }

        if (project.WritesBlocked)
        {
            return ProcurementProblems.CompletedProject();
        }

        if (receipt.Status != ReceiptStatus.PendingInspection)
        {
            return ProcurementProblems.WrongStatus($"This delivery was already inspected ({receipt.Status}).");
        }

        if (lines.Count != receipt.Lines.Count || receipt.Lines.Any(line => lines.All(given => given.OrderLineId != line.OrderLineId)))
        {
            return ProcurementProblems.Validation("lines", "Give the accepted quantity of every line of the delivery, and only those.");
        }

        foreach (var line in receipt.Lines)
        {
            var acceptedQuantity = lines.Single(given => given.OrderLineId == line.OrderLineId).AcceptedQuantity!.Value;
            if (acceptedQuantity > line.Quantity)
            {
                return ProcurementProblems.Validation("lines", $"More is accepted than was delivered on line {line.OrderLineId}.");
            }

            line.AcceptedQuantity = acceptedQuantity;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await AppLock.TryAcquireAsync(db, AppLock.Project(project.ProjectId), cancellationToken))
        {
            return ProcurementProblems.TryAgainLater();
        }

        receipt.Inspect(caller.UserId, clock.UtcNow, note);
        db.Entry(receipt).Property(candidate => candidate.RowVersion).OriginalValue = rowVersion!;

        var order = await db.PurchaseOrders.Include(candidate => candidate.Lines).SingleAsync(candidate => candidate.Id == receipt.OrderId, cancellationToken);
        var totals = await ChainQuantities.ReceiptTotalsAsync(db, order.Lines.Select(line => line.Id).ToList(), cancellationToken);
        foreach (var line in receipt.Lines)
        {
            // The totals were read from the database, where this receipt is still pending.
            var before = totals.GetValueOrDefault(line.OrderLineId) ?? ReceiptTotals.None;
            totals[line.OrderLineId] = before with { Accepted = before.Accepted + line.AcceptedQuantity!.Value, Pending = before.Pending - line.Quantity };
        }

        var (anything, everything) = ProcurementRules.ReceiptState(order.Lines.Select(line => (line.Quantity, totals.GetValueOrDefault(line.Id) ?? ReceiptTotals.None)));
        if (order.Status != PurchaseOrderStatus.Cancelled)
        {
            order.Received(anything, everything);
        }

        // Accepted (in full or in part) or rejected: the recorder, the supply request's author and the Accountants hear it.
        var requester = await db.Requisitions.AsNoTracking().Where(requisition => requisition.Id == order.RequisitionId).Select(requisition => requisition.CreatedBy).SingleAsync(cancellationToken);
        var accountants = await users.ListActiveAsync([AccessRoles.Accountant], cancellationToken);
        var recipients = accountants.Select(user => user.Id).Append(receipt.CreatedBy).Append(requester).ToList();
        var accepted = ReceiptNotices.Accepted(order, receipt.Lines, totals);
        var (type, titleAr, titleEn) = receipt.Status switch
        {
            ReceiptStatus.Rejected => (NoticeTypes.DeliveryRejected,
                $"رفض {{actor}} استلام التوريد {receipt.Number} لمشروع {project.NameAr} — {note ?? "بدون سبب"}.",
                $"{{actor}} rejected delivery {receipt.Number} for project {project.NameEn} — {note ?? "no reason given"}."),
            _ when everything => (NoticeTypes.DeliveryAccepted,
                $"تم استلام {accepted.Ar} للمشروع {project.NameAr} — اكتمل توريد أمر الشراء {order.Number}.",
                $"{accepted.En} accepted for project {project.NameEn} — order {order.Number} is fully delivered."),
            _ => (NoticeTypes.DeliveryPartiallyAccepted,
                $"تم استلام {accepted.Ar} للمشروع {project.NameAr} — {accepted.RemainingAr}.",
                $"{accepted.En} accepted for project {project.NameEn} — {accepted.RemainingEn}."),
        };
        db.Notify(recipients, caller.UserId, type, receipt, order.ProjectId, titleAr, titleEn);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.ConcurrencyConflictResult();
        }

        await transaction.CommitAsync(cancellationToken);
        log.GoodsInspected(caller.UserId, receipt.Id, receipt.Status.ToString());
        return TypedResults.Ok((await views.ReceiptAsync(receipt.Id, cancellationToken))!);
    }

    internal static async Task<Results<Ok<ReceiptView>, ProblemHttpResult>> GetAsync(
        int receiptId, HttpContext httpContext, ProcurementDbContext db, IProjectAccess access, ProcurementViews views, CancellationToken cancellationToken)
    {
        var projectId = await db.GoodsReceipts.AsNoTracking().Where(receipt => receipt.Id == receiptId).Select(receipt => (int?)receipt.ProjectId).SingleOrDefaultAsync(cancellationToken);
        if (await DocumentScope.ProjectAsync(access, httpContext.User, projectId, cancellationToken) is null)
        {
            return ProcurementProblems.NotFound("goods receipt");
        }

        return TypedResults.Ok((await views.ReceiptAsync(receiptId, cancellationToken))!);
    }

    /// <summary>The receipt made with this key: 200 when it is on the same order, 409 when the key was used on another one.</summary>
    private static async Task<Results<Created<ReceiptView>, Ok<ReceiptView>, ValidationProblem, ProblemHttpResult>?> RepeatAsync(
        ProcurementDbContext db, ProcurementViews views, Guid key, int orderId, CancellationToken cancellationToken)
    {
        var existing = await db.GoodsReceipts.AsNoTracking().Where(receipt => receipt.IdempotencyKey == key)
            .Select(receipt => new { receipt.Id, receipt.OrderId }).SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.OrderId == orderId
            ? TypedResults.Ok((await views.ReceiptAsync(existing.Id, cancellationToken))!)
            : ProcurementProblems.KeyUsedElsewhere();
    }
}

/// <summary>The quantity wording of the delivery notices, Arabic and English: "20 Ton of 50 Ton Reinforcing steel".</summary>
internal static class ReceiptNotices
{
    internal sealed record Text(string Ar, string En, string RemainingAr, string RemainingEn);

    public static Text Quantities(PurchaseOrder order, IEnumerable<GoodsReceiptLine> lines, IReadOnlyDictionary<int, ReceiptTotals> totals) =>
        Build(order, lines.Select(line => (line.OrderLineId, line.Quantity)), totals);

    public static Text Accepted(PurchaseOrder order, IEnumerable<GoodsReceiptLine> lines, IReadOnlyDictionary<int, ReceiptTotals> totals) =>
        Build(order, lines.Select(line => (line.OrderLineId, line.AcceptedQuantity ?? 0)), totals);

    private static Text Build(PurchaseOrder order, IEnumerable<(int OrderLineId, decimal Quantity)> lines, IReadOnlyDictionary<int, ReceiptTotals> totals)
    {
        var parts = lines.Select(line =>
        {
            var orderLine = order.Lines.Single(candidate => candidate.Id == line.OrderLineId);
            var accepted = totals.GetValueOrDefault(orderLine.Id)?.Accepted ?? 0;
            var remaining = Math.Max(0, orderLine.Quantity - accepted);
            return (
                Ar: $"{Format(line.Quantity)} {orderLine.Unit} من أصل {Format(orderLine.Quantity)} {orderLine.Unit} {orderLine.Description}",
                En: $"{Format(line.Quantity)} {orderLine.Unit} of {Format(orderLine.Quantity)} {orderLine.Unit} {orderLine.Description}",
                RemainingAr: $"المتبقي {Format(remaining)} {orderLine.Unit}",
                RemainingEn: $"{Format(remaining)} {orderLine.Unit} remaining");
        }).ToList();
        return new Text(
            string.Join("، ", parts.Select(part => part.Ar)), string.Join(", ", parts.Select(part => part.En)),
            string.Join("، ", parts.Select(part => part.RemainingAr)), string.Join(", ", parts.Select(part => part.RemainingEn)));
    }

    /// <summary>50, 20.5, 40,000: no trailing zeros, thousands separated.</summary>
    public static string Format(decimal value) => value.ToString("#,0.###", System.Globalization.CultureInfo.InvariantCulture);
}
