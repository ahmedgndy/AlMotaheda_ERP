using Microsoft.Extensions.Logging;

namespace AlMotaheda.Modules.Projects.Common;

/// <summary>Events of the daily transactions hub (event ids 2951 to 2969). Ids only: never amounts or names.</summary>
internal sealed partial class ProjectsLog
{
    [LoggerMessage(EventId = 2951, Level = LogLevel.Information, Message = "User {UserId} started daily batch {BatchId} on project {ProjectId}")]
    public partial void DailyBatchStarted(int userId, int batchId, int projectId);

    [LoggerMessage(EventId = 2952, Level = LogLevel.Information, Message = "User {UserId} sent daily entry {EntryId} ({Capability}) to its module, attempt {Attempt}")]
    public partial void DailyEntrySent(int userId, int entryId, string capability, int attempt);

    [LoggerMessage(EventId = 2953, Level = LogLevel.Information, Message = "Daily entry {EntryId} ({Capability}) is {State}: record {RecordType} {RecordId}")]
    public partial void DailyEntryPosted(int entryId, string capability, string state, string? recordType, int? recordId);

    [LoggerMessage(EventId = 2954, Level = LogLevel.Warning, Message = "Daily entry {EntryId} ({Capability}) was not posted: {State}, HTTP {HttpStatus}, code {Code}")]
    public partial void DailyEntryNotPosted(int entryId, string capability, string state, int? httpStatus, string? code);

    [LoggerMessage(EventId = 2955, Level = LogLevel.Warning, Message = "User {UserId} was refused daily entry {EntryId} ({Capability}): {Reason}")]
    public partial void DailyEntryRefused(int userId, int entryId, string capability, string reason);

    [LoggerMessage(EventId = 2956, Level = LogLevel.Information, Message = "User {UserId} closed daily batch {BatchId}")]
    public partial void DailyBatchClosed(int userId, int batchId);
}
