using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Access.Data;
using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Access.Security;

/// <summary>
/// What one user may do, per module, after applying their overrides to their role's permissions.
/// </summary>
/// <remarks>
/// Resolution order (design, "Permissions"): if the user has an override for a module, the override decides
/// all five actions for that module; otherwise the role's current permissions decide. Executives always use
/// the Executive role's permissions.
/// </remarks>
internal sealed class EffectivePermissions
{
    private readonly Dictionary<string, SortedSet<PermissionAction>> _actionsByModule;

    private readonly HashSet<(string Module, PermissionAction Action)> _roleGrants;
    private readonly Dictionary<(string Module, PermissionAction Action), bool> _overrides;
    private readonly bool _executive;

    private EffectivePermissions(
        Dictionary<string, SortedSet<PermissionAction>> actionsByModule,
        HashSet<string> overriddenModules,
        HashSet<(string Module, PermissionAction Action)> roleGrants,
        Dictionary<(string Module, PermissionAction Action), bool> overrides,
        bool executive)
    {
        _actionsByModule = actionsByModule;
        OverriddenModules = overriddenModules;
        _roleGrants = roleGrants;
        _overrides = overrides;
        _executive = executive;
    }

    /// <summary>Modules where the user's override replaces the role's permissions ("Customised").</summary>
    public IReadOnlySet<string> OverriddenModules { get; }

    public static EffectivePermissions Combine(
        IEnumerable<(string Module, PermissionAction Action)> rolePermissions,
        IEnumerable<(string Module, PermissionAction Action, bool IsGranted)> userOverrides,
        bool ignoreOverrides)
    {
        var overrides = ignoreOverrides
            ? new List<(string Module, PermissionAction Action, bool IsGranted)>()
            : userOverrides.ToList();
        var overriddenModules = overrides.Select(entry => entry.Module).ToHashSet(StringComparer.Ordinal);
        var roleGrants = rolePermissions.ToHashSet();

        var actionsByModule = new Dictionary<string, SortedSet<PermissionAction>>(StringComparer.Ordinal);

        foreach (var (module, action) in roleGrants.Where(entry => !overriddenModules.Contains(entry.Module)))
        {
            Add(actionsByModule, module, action);
        }

        foreach (var (module, action, _) in overrides.Where(entry => entry.IsGranted))
        {
            Add(actionsByModule, module, action);
        }

        var overrideMap = new Dictionary<(string Module, PermissionAction Action), bool>();
        foreach (var (module, action, isGranted) in overrides)
        {
            overrideMap[(module, action)] = isGranted;
        }

        return new EffectivePermissions(actionsByModule, overriddenModules, roleGrants, overrideMap, ignoreOverrides);
    }

    /// <summary>
    /// Every module and action of the catalog with whether it is granted and why, for the permissions screen
    /// ("why can this person approve fuel?"). Project scope is separate: the Projects module explains memberships.
    /// </summary>
    public IReadOnlyList<PermissionReason> Explain() =>
        (from module in PermissionCatalog.Modules
         from action in PermissionActions.All
         select new PermissionReason(module, action.ToString(), Has(module, action), ReasonFor(module, action))).ToList();

    private string ReasonFor(string module, PermissionAction action)
    {
        var fromRole = _roleGrants.Contains((module, action));
        if (_executive)
        {
            return fromRole ? PermissionReasons.Executive : PermissionReasons.NotGranted;
        }

        if (!OverriddenModules.Contains(module))
        {
            return fromRole ? PermissionReasons.Role : PermissionReasons.NotGranted;
        }

        // An override decides all five actions of its module; an action without a row is denied.
        var granted = _overrides.TryGetValue((module, action), out var value) && value;
        return (granted, fromRole) switch
        {
            (true, true) => PermissionReasons.UserGrant,
            (true, false) => PermissionReasons.UserGrantAboveRole,
            (false, true) => PermissionReasons.UserDenyOfRole,
            _ => PermissionReasons.NotGranted,
        };
    }

    public bool Has(string module, PermissionAction action) =>
        _actionsByModule.TryGetValue(module, out var actions) && actions.Contains(action);

    public IReadOnlyCollection<PermissionAction> For(string module) =>
        _actionsByModule.TryGetValue(module, out var actions) ? actions : [];

    /// <summary>One access-token claim per module with at least one action, for example <c>projects:VCEF</c>.</summary>
    public List<string> ToClaimValues() =>
        OrderedModules().Select(module => AccessClaims.FormatPermission(module, _actionsByModule[module])).ToList();

    /// <summary>The API shape: module code to action names, only for modules with at least one action.</summary>
    public Dictionary<string, string[]> ToResponse() =>
        OrderedModules().ToDictionary(
            module => module,
            module => _actionsByModule[module].Select(action => action.ToString()).ToArray(),
            StringComparer.Ordinal);

    private IEnumerable<string> OrderedModules() =>
        PermissionCatalog.Modules.Where(module => _actionsByModule.TryGetValue(module, out var actions) && actions.Count > 0);

    private static void Add(Dictionary<string, SortedSet<PermissionAction>> actionsByModule, string module, PermissionAction action)
    {
        if (!actionsByModule.TryGetValue(module, out var actions))
        {
            actionsByModule[module] = actions = [];
        }

        actions.Add(action);
    }
}

/// <summary>One action of one module on the permissions screen: granted or not, and the rule that decided it.</summary>
/// <param name="Reason">One of <see cref="PermissionReasons"/>.</param>
internal sealed record PermissionReason(string Module, string Action, bool Granted, string Reason);

/// <summary>
/// Why an action is granted or denied, in the order the rules apply (19-permissions.md, precedence): deny by default;
/// the role grants; a user override replaces the role for its whole module, granting or denying each action.
/// </summary>
internal static class PermissionReasons
{
    /// <summary>The Executive role: always its role's permissions, never overridden.</summary>
    public const string Executive = "Executive";

    /// <summary>Granted by the role, and the module has no override.</summary>
    public const string Role = "Role";

    /// <summary>Neither the role nor an override grants it (deny by default).</summary>
    public const string NotGranted = "NotGranted";

    /// <summary>Granted by the user's override; the role grants it too.</summary>
    public const string UserGrant = "UserGrant";

    /// <summary>Granted by the user's override although the role doesn't: more than the role, shown as a warning.</summary>
    public const string UserGrantAboveRole = "UserGrantAboveRole";

    /// <summary>The role grants it, but the user's override removes it.</summary>
    public const string UserDenyOfRole = "UserDenyOfRole";
}

/// <summary>Loads a user's effective permissions from the database: two small indexed queries.</summary>
internal sealed class PermissionResolver(AccessDbContext db)
{
    public async Task<EffectivePermissions> ResolveAsync(int userId, int roleId, string roleCode, CancellationToken cancellationToken)
    {
        var rolePermissions = await db.RolePermissions
            .AsNoTracking()
            .Where(link => link.RoleId == roleId)
            .Select(link => new { link.Permission.Module, link.Permission.Action })
            .ToListAsync(cancellationToken);

        // Executives can't have overrides, so their query is skipped.
        var isExecutive = roleCode == RoleCodes.Executive;
        var overrides = new List<(string Module, PermissionAction Action, bool IsGranted)>();

        if (!isExecutive)
        {
            var rows = await db.UserPermissionOverrides
                .AsNoTracking()
                .Where(link => link.UserId == userId)
                .Select(link => new { link.Permission.Module, link.Permission.Action, link.IsGranted })
                .ToListAsync(cancellationToken);

            overrides.AddRange(rows.Select(row => (row.Module, row.Action, row.IsGranted)));
        }

        return EffectivePermissions.Combine(
            rolePermissions.Select(entry => (entry.Module, entry.Action)),
            overrides,
            ignoreOverrides: isExecutive);
    }
}
