using Microsoft.Extensions.Logging;

namespace AlMotaheda.Modules.Projects.Common;

/// <summary>Audit events of the client contract and client certificates (event ids 2901 to 2949). Ids only: never amounts.</summary>
internal sealed partial class ProjectsLog
{
    [LoggerMessage(EventId = 2901, Level = LogLevel.Information, Message = "User {ActorId} saved the contract terms of project {ProjectId}")]
    public partial void ContractSaved(int actorId, int projectId);

    [LoggerMessage(EventId = 2902, Level = LogLevel.Information, Message = "User {ActorId} asked to change the contract of project {ProjectId}: request {RequestId}")]
    public partial void ContractChangeRequested(int actorId, int projectId, int requestId);

    [LoggerMessage(EventId = 2903, Level = LogLevel.Information, Message = "User {ActorId} decided contract change request {RequestId} of project {ProjectId}: {Outcome}")]
    public partial void ContractChangeDecided(int actorId, int projectId, int requestId, string outcome);

    [LoggerMessage(EventId = 2911, Level = LogLevel.Information, Message = "User {ActorId} asked for extension {ExtensionId} of project {ProjectId}")]
    public partial void ExtensionRequested(int actorId, int projectId, int extensionId);

    [LoggerMessage(EventId = 2912, Level = LogLevel.Information, Message = "User {ActorId} decided extension {ExtensionId} of project {ProjectId}: {Outcome}")]
    public partial void ExtensionDecided(int actorId, int projectId, int extensionId, string outcome);

    [LoggerMessage(EventId = 2921, Level = LogLevel.Information, Message = "User {ActorId} recorded client certificate {CertificateId} on project {ProjectId}")]
    public partial void CertificateRecorded(int actorId, int projectId, int certificateId);

    [LoggerMessage(EventId = 2922, Level = LogLevel.Information, Message = "User {ActorId} moved client certificate {CertificateId} on project {ProjectId} to {Status}")]
    public partial void CertificateMoved(int actorId, int projectId, int certificateId, string status);
}
