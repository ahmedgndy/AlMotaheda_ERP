namespace AlMotaheda.Modules.Access.Contracts;

/// <summary>
/// The permission modules, in catalog order (the Access module's <c>PermissionCatalog</c> seeds them). Other modules
/// read the list to validate a module code, for example in a project membership's module scope. A new module is
/// appended here, then seeded by an Access migration; existing codes never change.
/// </summary>
public static class PermissionModules
{
    public const string Hr = "hr";
    public const string Procurement = "procurement";
    public const string Accounts = "accounts";

    /// <summary>The 19 modules: the prototype's 17 in its order, then <c>hr</c> and <c>procurement</c>.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "projects", "subcontractors", "workers", "site", "fuel", "fleet", "equipment", "office", "custody",
        "income", "catalog", "reports", "monitoring", "payments", "finance", Accounts, "settings",
        Hr, Procurement,
    ];

    public static bool IsKnown(string? module) => module is not null && All.Contains(module);
}
