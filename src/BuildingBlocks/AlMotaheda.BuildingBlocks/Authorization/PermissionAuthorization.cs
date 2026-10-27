using AlMotaheda.BuildingBlocks.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AlMotaheda.BuildingBlocks.Authorization;

/// <summary>
/// Server-side permission checks for endpoints, based on the claims in the access token.
/// </summary>
/// <example>
/// <code>
/// group.MapGet("/", ListProjects.HandleAsync).RequirePermission("projects", PermissionAction.View);
/// </code>
/// </example>
public static class PermissionAuthorization
{
    /// <summary>
    /// Registers the permission checks and makes every authorized endpoint refuse users who still have to
    /// change their password. Call once, from the host.
    /// </summary>
    public static IServiceCollection AddPermissionAuthorization(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder().SetDefaultPolicy(SignedInPolicy().Build());

        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, CompletedPasswordChangeHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemDetailsAuthorizationResultHandler>();

        return services;
    }

    /// <summary>Only users whose token grants <paramref name="action"/> on <paramref name="module"/> may call the endpoint.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string module, PermissionAction action)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);

        // The requirement is also kept as endpoint metadata, so project scope can narrow by the same module and action
        // (EndpointPermissions): a membership limited to some modules opens a project only for those modules.
        return builder.RequireAuthorization(SignedInPolicy()
            .AddRequirements(new PermissionRequirement(module, action))
            .Build())
            .WithMetadata(new PermissionRequirement(module, action));
    }

    /// <summary>
    /// Users whose token grants at least one of <paramref name="alternatives"/> may call the endpoint, for records
    /// two modules both work on (suppliers: projects or procurement).
    /// </summary>
    public static TBuilder RequireAnyPermission<TBuilder>(this TBuilder builder, params (string Module, PermissionAction Action)[] alternatives)
        where TBuilder : IEndpointConventionBuilder
    {
        if (alternatives.Length == 0 || alternatives.Any(alternative => string.IsNullOrWhiteSpace(alternative.Module)))
        {
            throw new ArgumentException("Give at least one module and action.", nameof(alternatives));
        }

        return builder.RequireAuthorization(SignedInPolicy()
            .RequireAssertion(context => alternatives.Any(alternative => context.User.HasPermission(alternative.Module, alternative.Action)))
            .Build())
            .WithMetadata(new AnyPermissionRequirement(alternatives.Select(alternative => new PermissionRequirement(alternative.Module, alternative.Action)).ToArray()));
    }

    /// <summary>
    /// Marks an endpoint that only names projects (the project list, a project's header, a user's memberships): a
    /// member whose membership is limited to some modules still sees the project itself there, and nothing more.
    /// </summary>
    public static TBuilder ShowsProjectIdentity<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ProjectIdentityMetadata.Instance);

    /// <summary>
    /// Only users whose token carries the role <paramref name="roleCode"/> may call the endpoint. This is the fast
    /// first check; handlers that grant or remove access, or move money, re-check the caller in the database,
    /// because a token can be up to 15 minutes old.
    /// </summary>
    /// <remarks>
    /// A role check, not a grantable permission: used where no permission a user can be given should be enough
    /// (user management, project membership, company settings).
    /// </remarks>
    public static TBuilder RequireRole<TBuilder>(this TBuilder builder, string roleCode)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roleCode);

        return builder.RequireAuthorization(SignedInPolicy()
            .RequireClaim(AccessClaims.Role, roleCode)
            .Build());
    }

    /// <summary>
    /// The start of every endpoint-specific policy: a signed-in user with no pending password change.
    /// </summary>
    /// <remarks>
    /// An endpoint that has its own policy object doesn't get the default policy: ASP.NET Core applies the default
    /// policy only to endpoints without one. So every policy built for an endpoint must start here, or a user who
    /// still has to change their password could call it.
    /// </remarks>
    public static AuthorizationPolicyBuilder SignedInPolicy() =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new CompletedPasswordChangeRequirement());

    /// <summary>
    /// Lets a signed-in user call this endpoint even while they still have to change their password
    /// (changing the password, reading your own profile, signing out).
    /// </summary>
    public static TBuilder AllowDuringPasswordChange<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(AllowDuringPasswordChangeMetadata.Instance);
}

/// <summary>The caller's token must grant one action on one module.</summary>
public sealed record PermissionRequirement(string Module, PermissionAction Action) : IAuthorizationRequirement;

/// <summary>Endpoint metadata of <see cref="PermissionAuthorization.RequireAnyPermission{TBuilder}"/>: one of these suffices.</summary>
public sealed record AnyPermissionRequirement(IReadOnlyList<PermissionRequirement> Alternatives);

/// <summary>Endpoint metadata of <see cref="PermissionAuthorization.ShowsProjectIdentity{TBuilder}"/>.</summary>
public sealed class ProjectIdentityMetadata
{
    public static readonly ProjectIdentityMetadata Instance = new();
}

/// <summary>
/// What the endpoint being called asks for, read from its metadata: every <see cref="PermissionRequirement"/> must
/// hold, and one of each <see cref="AnyPermissionRequirement"/>. The project scope uses it to decide which modules a
/// limited membership must allow (see the Projects module's <c>ProjectAccess</c>).
/// </summary>
public sealed record EndpointPermissions(
    IReadOnlyList<PermissionRequirement> All,
    IReadOnlyList<IReadOnlyList<PermissionRequirement>> AnyOf,
    bool ShowsProjectIdentity)
{
    /// <summary>No endpoint, or an endpoint without a permission (a background job, a role-only endpoint).</summary>
    public static EndpointPermissions None { get; } = new([], [], false);

    public bool IsEmpty => All.Count == 0 && AnyOf.Count == 0;

    public static EndpointPermissions Of(HttpContext? httpContext)
    {
        var metadata = httpContext?.GetEndpoint()?.Metadata;
        if (metadata is null)
        {
            return None;
        }

        return new EndpointPermissions(
            metadata.GetOrderedMetadata<PermissionRequirement>().Distinct().ToList(),
            metadata.GetOrderedMetadata<AnyPermissionRequirement>().Select(any => any.Alternatives).ToList(),
            metadata.GetMetadata<ProjectIdentityMetadata>() is not null);
    }

    /// <summary>The key a limited membership stores for one module and action, for example <c>workers:V</c>.</summary>
    public static string Key(string module, PermissionAction action) => module + ":" + PermissionActions.ToLetter(action);
}

/// <summary>The caller must not have a pending forced password change, unless the endpoint allows it.</summary>
public sealed class CompletedPasswordChangeRequirement : IAuthorizationRequirement;

internal sealed class AllowDuringPasswordChangeMetadata
{
    public static readonly AllowDuringPasswordChangeMetadata Instance = new();
}

internal sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.HasPermission(requirement.Module, requirement.Action))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

internal sealed class CompletedPasswordChangeHandler : AuthorizationHandler<CompletedPasswordChangeRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CompletedPasswordChangeRequirement requirement)
    {
        var endpointAllowsIt = context.Resource is HttpContext httpContext
            && httpContext.GetEndpoint()?.Metadata.GetMetadata<AllowDuringPasswordChangeMetadata>() is not null;

        if (!context.User.IsPasswordChangeRequired() || endpointAllowsIt)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Writes 403 responses as ProblemDetails with a <c>code</c>, so the frontend can tell a missing permission
/// from a pending password change. 401 responses are written by the authentication scheme.
/// </summary>
internal sealed class ProblemDetailsAuthorizationResultHandler(IProblemDetailsService problemDetailsService)
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (!authorizeResult.Forbidden)
        {
            await _default.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var passwordChangePending = authorizeResult.AuthorizationFailure?.FailedRequirements
            .OfType<CompletedPasswordChangeRequirement>()
            .Any() == true;

        var (code, title) = passwordChangePending
            ? (ApiProblem.PasswordChangeRequired, "Change your password before continuing.")
            : (ApiProblem.Forbidden, "You don't have permission to do this.");

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = title,
                Extensions = { [ApiProblem.CodeKey] = code },
            },
        });
    }
}
