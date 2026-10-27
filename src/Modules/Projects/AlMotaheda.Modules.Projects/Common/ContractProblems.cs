using AlMotaheda.BuildingBlocks.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Projects.Common;

/// <summary>Error responses of the client contract: terms, extensions, change requests and client certificates.</summary>
internal static class ContractProblems
{
    public const string ExtensionOpen = "extension_open";
    public const string ChangeRequestOpen = "change_request_open";
    public const string ContractEditNotAllowed = "contract_edit_not_allowed";
    public const string CertificatesNotAllowed = "certificates_not_allowed";
    public const string NumberTaken = "certificate_number_taken";

    public static ProblemHttpResult ExtensionNotFound() => WorkspaceProblems.NotFound("extension");

    public static ProblemHttpResult ChangeRequestNotFound() => WorkspaceProblems.NotFound("change request");

    public static ProblemHttpResult CertificateNotFound() => WorkspaceProblems.NotFound("certificate");

    public static ProblemHttpResult ExtensionAlreadyOpen() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ExtensionOpen, "An extension of this project is already waiting for a decision.");

    public static ProblemHttpResult ChangeRequestAlreadyOpen() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ChangeRequestOpen, "A change of this contract is already waiting for a decision.");

    /// <summary>Only an Executive or a holder of income Edit writes the terms; others ask through a change request.</summary>
    public static ProblemHttpResult EditNotAllowed() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, ContractEditNotAllowed,
            "Only an Executive or someone allowed to edit income may change the contract. Send a change request instead.");

    /// <summary>Client certificates are for income View and See money (by default the Executive and the Accountant).</summary>
    public static ProblemHttpResult CertificatesHidden() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, CertificatesNotAllowed, "You don't have access to client certificates.");

    /// <summary>Two certificates were numbered at the same moment; the client sends it again.</summary>
    public static ProblemHttpResult CertificateNumberTaken() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, NumberTaken, "Another certificate took this number at the same moment. Send it again.");
}
