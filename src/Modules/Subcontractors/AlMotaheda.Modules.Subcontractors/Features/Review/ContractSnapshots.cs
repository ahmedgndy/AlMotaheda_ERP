using System.Text.Json;
using AlMotaheda.Modules.Access.Contracts;
using AlMotaheda.Modules.Projects.Contracts;
using AlMotaheda.Modules.Subcontractors.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Subcontractors.Features.Review;

/// <summary>What a <see cref="ContractVersion"/> keeps: the contract's terms and lines as they were.</summary>
internal sealed record ContractSnapshot(
    string Model,
    decimal Value,
    decimal ApprovedVariations,
    decimal EffectiveValue,
    decimal? DailyRate,
    decimal RetentionPercent,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? Scope,
    string? ContractNo,
    int? ProjectItemId,
    IReadOnlyList<ContractSnapshotLine> Lines);

internal sealed record ContractSnapshotLine(int Id, string Name, string WorkType, string Unit, decimal Quantity, decimal UnitPrice, int? ProjectItemId);

/// <summary>Writes the insert-only versions of a contract (v1 = the approved original, then one per approved amendment).</summary>
internal static class ContractSnapshots
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adds the next version of the contract, read from the tracked and saved rows, in the caller's transaction.</summary>
    public static async Task<ContractVersion> AddAsync(
        SubcontractorsDbContext db, SubContract contract, int? amendmentId, int actorId, DateTime now, CancellationToken cancellationToken)
    {
        var lines = await db.ContractItems.AsNoTracking()
            .Where(item => item.ContractId == contract.Id)
            .OrderBy(item => item.Id)
            .Select(item => new ContractSnapshotLine(item.Id, item.Name, item.WorkType, item.Unit, item.Quantity, item.UnitPrice, item.ProjectItemId))
            .ToListAsync(cancellationToken);
        var variations = await ContractValues.ApprovedVariations(db, contract.Id).SumAsync(cancellationToken);
        var last = await db.ContractVersions.Where(version => version.ContractId == contract.Id)
            .MaxAsync(version => (int?)version.VersionNo, cancellationToken) ?? 0;

        var snapshot = new ContractSnapshot(
            contract.Model.ToString(), contract.Value, variations, contract.Value + variations, contract.DailyRate, contract.RetentionPercent,
            contract.StartDate, contract.EndDate, contract.Scope, contract.ContractNo, contract.ProjectItemId, lines);

        var version = new ContractVersion
        {
            ContractId = contract.Id,
            ProjectId = contract.ProjectId,
            VersionNo = last + 1,
            AmendmentId = amendmentId,
            EffectiveValue = snapshot.EffectiveValue,
            Snapshot = JsonSerializer.Serialize(snapshot, Json),
            CreatedAt = now,
            CreatedBy = actorId,
        };
        db.ContractVersions.Add(version);
        return version;
    }

    public static ContractSnapshot Read(string snapshot) =>
        JsonSerializer.Deserialize<ContractSnapshot>(snapshot, Json) ?? throw new InvalidOperationException("An empty contract version.");
}

/// <summary>Who hears that something of a project's subcontracts waits for them, and the alert rows that tell them.</summary>
internal static class SubcontractAlerts
{
    /// <summary>The project's active managers and the active Executives (and accountants when asked); never the actor.</summary>
    public static async Task<IReadOnlyList<int>> RecipientsAsync(
        IProjectDirectory directory, IUserDirectory users, int projectId, int actorUserId, bool withAccountants, CancellationToken cancellationToken)
    {
        var managers = await directory.ManagerIdsAsync(projectId, cancellationToken);
        IReadOnlyCollection<string> roles = withAccountants ? [AccessRoles.Executive, AccessRoles.Accountant] : [AccessRoles.Executive];
        var company = await users.ListActiveAsync(roles, cancellationToken);
        return managers.Concat(company.Select(user => user.Id)).Where(id => id != actorUserId).Distinct().Order().ToList();
    }

    /// <summary>Adds one alert per recipient for this record and stage, in the next round (a resubmission tells them again).</summary>
    public static async Task<int> AddAsync(
        SubcontractorsDbContext db, int projectId, int contractId, int recordId, string stage, IReadOnlyList<int> recipients, DateTime now,
        CancellationToken cancellationToken)
    {
        var round = (await db.SubcontractAlerts.Where(alert => alert.RecordId == recordId && alert.Stage == stage)
            .MaxAsync(alert => (int?)alert.Round, cancellationToken) ?? 0) + 1;
        db.SubcontractAlerts.AddRange(recipients.Select(recipient => new SubcontractAlert
        {
            ProjectId = projectId, ContractId = contractId, RecordId = recordId, RecipientUserId = recipient, Stage = stage, Round = round, CreatedAt = now,
        }));
        return recipients.Count;
    }
}
