using AlMotaheda.BuildingBlocks.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AlMotaheda.Modules.Projects.Common;

/// <summary>The Projects module's error responses. Shared codes come from <see cref="ApiProblem"/>.</summary>
internal static class ProjectProblems
{
    public const string ProjectCodeTaken = "project_code_taken";
    public const string ProjectCompleted = "project_completed";
    public const string UserNotAssignable = "user_not_assignable";
    public const string AlreadyMember = "already_member";
    public const string ManagerRequired = "manager_required";
    public const string MembershipEnded = "membership_already_ended";
    public const string Busy = "busy";
    public const string ProjectDeleted = "project_deleted";
    public const string ProjectNotDeleted = "project_not_deleted";
    public const string RetentionEnded = "retention_ended";
    public const string LocationSharingOff = "location_sharing_off";
    public const string TrackingPolicyNotAccepted = "tracking_policy_not_accepted";
    public const string TrackingFollowsPolicyCode = "tracking_follows_policy";

    public static ValidationProblem Validation(ValidationErrors errors) => ApiProblem.Validation(errors.ToDictionary());

    /// <summary>
    /// The project doesn't exist, or the caller may not see it. Both get the same answer, so a guessed id
    /// reveals nothing.
    /// </summary>
    public static ProblemHttpResult ProjectNotFound() => ApiProblem.NotFoundResult("The project was not found.");

    public static ProblemHttpResult MembershipNotFound() => ApiProblem.NotFoundResult("The membership was not found.");

    public static ProblemHttpResult ExecutiveOnly() =>
        ApiProblem.ForbiddenResult("Only an Executive can do this.");

    public static ProblemHttpResult EditNotAllowed() =>
        ApiProblem.ForbiddenResult("Only an Executive or this project's manager can edit it.");

    public static ProblemHttpResult CodeChangeNotAllowed() =>
        ApiProblem.ForbiddenResult("Only an Executive can change the project code.");

    public static ProblemHttpResult CompletedProject() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectCompleted, "A completed project can only be changed by an Executive.");

    public static ProblemHttpResult CodeTaken() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectCodeTaken, "A project with this code already exists.");

    public static ProblemHttpResult AlreadyDeleted() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectDeleted, "This project is already in the Recycle Bin.");

    public static ProblemHttpResult NotDeleted() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectNotDeleted, "This project is not in the Recycle Bin. It may have been restored already.");

    public static ProblemHttpResult RetentionOver() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, RetentionEnded,
            "The 90 days to restore this project have ended. Its records are kept, but it can no longer be restored.");

    /// <summary>A project in use took the deleted project's code; neither project is changed.</summary>
    public static ProblemHttpResult CodeTakenOnRestore(string code) =>
        ApiProblem.Create(StatusCodes.Status409Conflict, ProjectCodeTaken,
            $"Another project now uses the code {code}. Change that project's code first, then restore this one. Nothing was changed.");

    public static ProblemHttpResult AlreadyOnProject() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, AlreadyMember, "This person is already on the project.");

    /// <summary>The project manager's rules assume the whole project, so their membership can't be limited.</summary>
    public static ProblemHttpResult ManagerScopeFixed() =>
        ApiProblem.Create(
            StatusCodes.Status409Conflict,
            ManagerRequired,
            "The project manager's membership covers the whole project and can't be limited to some modules.");

    public static ProblemHttpResult ManagerCannotBeEnded() =>
        ApiProblem.Create(
            StatusCodes.Status409Conflict,
            ManagerRequired,
            "A project always has a manager. Assign a new project manager instead.");

    public static ProblemHttpResult AlreadyEnded() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, MembershipEnded, "This membership has already ended.");

    /// <summary>Another change to the same project held its lock for too long; safe to retry.</summary>
    public static ProblemHttpResult TryAgainLater() =>
        ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, Busy, "Another change to this project is still running. Try again in a moment.");

    /// <summary>The user is unknown, disabled, or their role doesn't fit the responsibility.</summary>
    public static ProblemHttpResult NotAssignable(string title) =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, UserNotAssignable, title);

    public static ProblemHttpResult NotSiteEngineer() =>
        ApiProblem.ForbiddenResult("Only this project's site engineers share their location.");

    public static ProblemHttpResult LocationsNotAllowed() =>
        ApiProblem.ForbiddenResult("Only this project's manager and Executives see where the engineers are.");

    /// <summary>A position arrived while sharing is off (turned off on another phone, or by the monitor).</summary>
    public static ProblemHttpResult PolicyNotAccepted() =>
        ApiProblem.Create(
            StatusCodes.Status409Conflict,
            TrackingPolicyNotAccepted,
            "The current location tracking policy was not accepted on this phone. Open the app and accept it first.");

    /// <summary>
    /// The engineer accepted the automatic tracking policy on a phone: tracking follows the policy (it stops when they
    /// sign out on that phone or stop being a site engineer), not a per-project switch that the next upload would undo.
    /// </summary>
    public static ProblemHttpResult TrackingFollowsPolicy() =>
        ApiProblem.Create(
            StatusCodes.Status409Conflict,
            TrackingFollowsPolicyCode,
            "Location tracking follows the company tracking policy accepted on your phone; it can't be turned off per project.");

    public static ProblemHttpResult SharingOff() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, LocationSharingOff, "Location sharing is off. Turn it on to send your position.");
}
