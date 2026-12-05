using System.Text.Json;
using System.Text.Json.Serialization;
using AlMotaheda.BuildingBlocks.Http;
using AlMotaheda.Modules.Subcontractors.Common;
using AlMotaheda.Modules.Subcontractors.Data;
using AlMotaheda.Modules.Subcontractors.Features.Accounts;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Payments;

/// <summary>One piece of work a payment is for, as the payer chose it on the form.</summary>
/// <param name="Kind"><c>Measurement</c> or <c>Manpower</c>.</param>
internal sealed record WorkPickRequest(string? Kind, int? Id, decimal? Amount);

/// <summary>A checked pick: which approved work, and how much of it this payment pays.</summary>
internal sealed record WorkPick(
    [property: JsonPropertyName("k")] WorkKind Kind,
    [property: JsonPropertyName("i")] int Id,
    [property: JsonPropertyName("a")] decimal Amount);

/// <summary>
/// Payments that name the work they pay (owner decision, 2026-12-05): the form lists the unpaid approved entries, the
/// payer ticks some and splits the amount; the picks must add up to the payment, and none may pay more than is left on
/// its entry. The picks travel with the request (Finance payload or the custody cash row) and are applied once, when
/// the money actually leaves, under the project lock; whatever no longer fits then is settled oldest first, as every
/// payment was before.
/// </summary>
internal static class WorkAllocations
{
    /// <summary>Picks travel in the Finance request payload (1000 characters): about 20 fit.</summary>
    public const int MaxPicks = 20;

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>The picks of a form, checked on their own; <c>null</c> when none were sent (oldest first, as before).</summary>
    public static List<WorkPick>? Validate(IReadOnlyList<WorkPickRequest>? picks, decimal? amount, ValidationErrors errors)
    {
        if (picks is null || picks.Count == 0)
        {
            return null;
        }

        if (picks.Count > MaxPicks)
        {
            errors.Add("allocations", $"A payment can name at most {MaxPicks} work entries.");
            return null;
        }

        var result = new List<WorkPick>();
        foreach (var (pick, index) in picks.Select((pick, index) => (pick, index)))
        {
            if (!Enum.TryParse<WorkKind>(pick.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind) || pick.Id is null or < 1)
            {
                errors.Add($"allocations[{index}]", "Each entry needs kind (Measurement or Manpower) and id.");
                continue;
            }

            if (pick.Amount is not { } share || share <= 0 || decimal.Round(share, 2) != share)
            {
                errors.Add($"allocations[{index}].amount", "Each amount must be above 0, with at most two decimals.");
                continue;
            }

            result.Add(new WorkPick(kind, pick.Id.Value, share));
        }

        if (result.GroupBy(pick => (pick.Kind, pick.Id)).Any(group => group.Count() > 1))
        {
            errors.Add("allocations", "Each work entry can be named once.");
        }

        if (!errors.HasErrors && amount is { } total && result.Sum(pick => pick.Amount) != total)
        {
            errors.Add("allocations", "The amounts of the chosen entries must add up to the payment amount.");
        }

        return result;
    }

    /// <summary>
    /// <c>null</c> when every pick is approved work of this contract with at least its amount still unpaid (allocations
    /// of payments that are not voided). Read under the project lock.
    /// </summary>
    public static async Task<ProblemHttpResult?> CheckAsync(SubcontractorsDbContext db, int contractId, IReadOnlyList<WorkPick> picks, CancellationToken cancellationToken)
    {
        var left = await LeftAsync(db, contractId, picks, cancellationToken);
        foreach (var pick in picks)
        {
            if (!left.TryGetValue((pick.Kind, pick.Id), out var remaining))
            {
                return SubcontractorsProblems.Conflict(SubcontractorsProblems.WorkNotPayable,
                    "A chosen work entry is not approved work of this account. Refresh and choose again.");
            }

            if (pick.Amount > remaining)
            {
                return SubcontractorsProblems.Conflict(SubcontractorsProblems.WorkNotPayable,
                    $"A chosen work entry has only {remaining:0.00} left to pay.");
            }
        }

        return null;
    }

    /// <summary>
    /// Adds the payment's allocations for its picks, each capped at what is still unpaid on its entry now (another
    /// payment may have been confirmed meanwhile). The caller saves, then runs <see cref="ContractSettlement"/> for any
    /// rest. Returns how many were added.
    /// </summary>
    public static async Task<int> ApplyAsync(SubcontractorsDbContext db, SubPayment payment, IReadOnlyList<WorkPick> picks, DateTime now, CancellationToken cancellationToken)
    {
        var left = await LeftAsync(db, payment.ContractId, picks, cancellationToken);
        var free = payment.Amount - payment.Allocations.Sum(allocation => allocation.Amount);
        var added = 0;
        foreach (var pick in picks)
        {
            var share = Math.Min(Math.Min(pick.Amount, left.GetValueOrDefault((pick.Kind, pick.Id))), free);
            if (share <= 0)
            {
                continue;
            }

            payment.Allocations.Add(new SubPaymentAllocation
            {
                MeasurementId = pick.Kind == WorkKind.Measurement ? pick.Id : null,
                ManpowerSheetId = pick.Kind == WorkKind.Manpower ? pick.Id : null,
                Amount = share,
                CreatedAt = now,
            });
            free -= share;
            added++;
        }

        return added;
    }

    public static string? ToJson(IReadOnlyList<WorkPick>? picks) => picks is null || picks.Count == 0 ? null : JsonSerializer.Serialize(picks, Json);

    public static IReadOnlyList<WorkPick>? FromJson(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<List<WorkPick>>(json, Json);

    /// <summary>What is left to pay on each picked entry that is approved work of the contract.</summary>
    private static async Task<Dictionary<(WorkKind, int), decimal>> LeftAsync(
        SubcontractorsDbContext db, int contractId, IReadOnlyList<WorkPick> picks, CancellationToken cancellationToken)
    {
        var measurementIds = picks.Where(pick => pick.Kind == WorkKind.Measurement).Select(pick => pick.Id).ToArray();
        var sheetIds = picks.Where(pick => pick.Kind == WorkKind.Manpower).Select(pick => pick.Id).ToArray();

        var measurements = await db.ProgressMeasurements.AsNoTracking()
            .Where(measurement => measurementIds.Contains(measurement.Id) && measurement.ContractItem.ContractId == contractId && measurement.Status == WorkStatus.Approved)
            .Select(measurement => new
            {
                measurement.Id,
                Left = measurement.Amount - (db.SubPaymentAllocations
                    .Where(allocation => allocation.MeasurementId == measurement.Id && allocation.Payment.VoidedAt == null)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0),
            })
            .ToListAsync(cancellationToken);
        var sheets = await db.ManpowerSheets.AsNoTracking()
            .Where(sheet => sheetIds.Contains(sheet.Id) && sheet.ContractId == contractId && sheet.Status == WorkStatus.Approved)
            .Select(sheet => new
            {
                sheet.Id,
                Left = sheet.Amount - (db.SubPaymentAllocations
                    .Where(allocation => allocation.ManpowerSheetId == sheet.Id && allocation.Payment.VoidedAt == null)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0),
            })
            .ToListAsync(cancellationToken);

        return measurements.Select(row => ((WorkKind.Measurement, row.Id), row.Left))
            .Concat(sheets.Select(row => ((WorkKind.Manpower, row.Id), row.Left)))
            .ToDictionary(pair => pair.Item1, pair => pair.Left);
    }
}

/// <summary>The figures of an open account (<see cref="ContractModel.OpenAccount"/>), which has no contract value.</summary>
internal static class OpenAccounts
{
    /// <summary>Σ approved work on the account: what it may be paid in total (an open account never takes an advance).</summary>
    public static async Task<decimal> ApprovedWorkAsync(SubcontractorsDbContext db, int contractId, CancellationToken cancellationToken) =>
        (await db.ProgressMeasurements
            .Where(measurement => measurement.ContractItem.ContractId == contractId && measurement.Status == WorkStatus.Approved)
            .SumAsync(measurement => (decimal?)measurement.Amount, cancellationToken) ?? 0)
        + (await db.ManpowerSheets
            .Where(sheet => sheet.ContractId == contractId && sheet.Status == WorkStatus.Approved)
            .SumAsync(sheet => (decimal?)sheet.Amount, cancellationToken) ?? 0);
}
