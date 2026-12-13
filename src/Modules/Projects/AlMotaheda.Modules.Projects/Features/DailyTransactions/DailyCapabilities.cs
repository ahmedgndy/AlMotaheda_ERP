using System.Text.Json;
using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Projects.Data;
using AlMotaheda.Modules.Projects.Features.Expenses;
using AlMotaheda.Modules.Projects.Security;

namespace AlMotaheda.Modules.Projects.Features.DailyTransactions;

/// <summary>
/// One kind of daily transaction the hub can queue, and the module endpoint that records it. The hub never records
/// anything itself: <see cref="Route"/> is an existing endpoint of the owning module, called with the entry's key.
/// </summary>
/// <param name="Key">Stable id shared with the app's adapter registry, <c>group.action</c>.</param>
/// <param name="Group">The module group the app shows it under: workers, subcontractors, equipment, suppliers, expenses.</param>
/// <param name="Route">The module endpoint's route pattern, exactly as mapped (checked by a test).</param>
/// <param name="AnyOf">The permissions that let a caller use it; the module endpoint checks them again.</param>
/// <param name="BodyKind">For two capabilities on one endpoint: the value of <c>body.kind</c> this one must send.</param>
/// <param name="Kind">How the entry is totalled, read from the request body.</param>
/// <param name="CustodyOnlyCategories">
/// Categories the module accepts only from custody (channel Custody), read from the module's own rule so the app can
/// leave them out of an entry on credit instead of keeping a second copy.
/// </param>
internal sealed record DailyCapability(
    string Key,
    string Group,
    string Route,
    IReadOnlyList<(string Module, PermissionAction Action)> AnyOf,
    Func<JsonElement, DailyAmountKind> Kind,
    string? BodyKind = null,
    IReadOnlyList<string>? CustodyOnlyCategories = null)
{
    /// <summary>The route values the entry must carry: every <c>{name:int}</c> of the route except <c>projectId</c>.</summary>
    public IReadOnlyList<string> RouteValues { get; } = DailyRoutes.Parameters(Route).Where(name => name != "projectId").ToList();

    public bool AllowedFor(System.Security.Claims.ClaimsPrincipal user) => AnyOf.Any(need => user.HasPermission(need.Module, need.Action));
}

/// <summary>
/// The registry of daily transaction types (the extension point, doc 24 §3). Adding a type is one entry here and one
/// adapter in the app; removing one here hides it in the app and refuses its queued entries at submit.
/// </summary>
internal static class DailyCapabilities
{
    private const string Workers = "workers";
    private const string Payments = "payments";
    private const string Subcontractors = "subcontractors";
    private const string Equipment = "equipment";
    private const string Projects = ProjectPermissions.Module;

    public static readonly IReadOnlyList<DailyCapability> All =
    [
        new("workforce.attendance", "workers", "/api/projects/{projectId:int}/labor/sheets",
            [(Workers, PermissionAction.Create)], _ => DailyAmountKind.Obligation),
        new("workforce.payment", "workers", "/api/workers/{workerId:int}/payments",
            [(Payments, PermissionAction.Create)], _ => DailyAmountKind.Payment),
        new("subcontractors.work", "subcontractors", "/api/projects/{projectId:int}/subcontractor-work",
            [(Subcontractors, PermissionAction.Create), (Subcontractors, PermissionAction.Edit)], _ => DailyAmountKind.Obligation),
        new("subcontractors.payment", "subcontractors", "/api/projects/{projectId:int}/subcontracts/{contractId:int}/payment-requests",
            [(Subcontractors, PermissionAction.Create)], _ => DailyAmountKind.Payment),
        new("equipment.usage", "equipment", "/api/projects/{projectId:int}/equipment-rentals/{agreementId:int}/usage",
            [(Equipment, PermissionAction.Create), (Equipment, PermissionAction.Edit)], _ => DailyAmountKind.Obligation),
        new("equipment.fuel", "equipment", "/api/projects/{projectId:int}/equipment-rentals/{agreementId:int}/fuel",
            [(Equipment, PermissionAction.Create), (Equipment, PermissionAction.Edit)], FuelKind),
        new("equipment.owner-payment", "equipment", "/api/equipment-owners/{ownerId:int}/payment-requests",
            [(Payments, PermissionAction.Create)], _ => DailyAmountKind.Payment),
        new("suppliers.purchase", "suppliers", "/api/projects/{projectId:int}/expenses",
            [(Projects, PermissionAction.Create)], ChannelKind, BodyKind: "Supply"),
        new("suppliers.payment", "suppliers", "/api/projects/{projectId:int}/supplier-payments",
            [(Payments, PermissionAction.Create)], _ => DailyAmountKind.Payment),
        new("expenses.site", "expenses", "/api/projects/{projectId:int}/expenses",
            [(Projects, PermissionAction.Create)], ChannelKind, BodyKind: "Expense",
            CustodyOnlyCategories: [.. Enum.GetValues<ExpenseCategory>().Where(PettyExpenseRules.IsCustodyOnly).Select(category => category.ToString())]),
    ];

    public static DailyCapability? Find(string? key) => All.FirstOrDefault(capability => capability.Key == key);

    /// <summary>On credit the company owes the supplier; from custody it is a cost already paid on site.</summary>
    internal static DailyAmountKind ChannelKind(JsonElement body) =>
        Text(body, "channel") is { } channel && channel.Equals("Credit", StringComparison.OrdinalIgnoreCase)
            ? DailyAmountKind.Obligation
            : DailyAmountKind.Expense;

    /// <summary>Doc 16 / owner decision 5: company-paid fuel is a cost, owner-billed fuel is owed to the owner, included or other is consumption only.</summary>
    internal static DailyAmountKind FuelKind(JsonElement body)
    {
        if (body.TryGetProperty("includedInRate", out var included) && included.ValueKind == JsonValueKind.True)
        {
            return DailyAmountKind.None;
        }

        return Text(body, "paidBy") switch
        {
            { } paid when paid.Equals("Company", StringComparison.OrdinalIgnoreCase) => DailyAmountKind.Expense,
            { } paid when paid.Equals("Owner", StringComparison.OrdinalIgnoreCase) => DailyAmountKind.Obligation,
            _ => DailyAmountKind.None,
        };
    }

    internal static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Route templates of the registry, read and filled without ASP.NET routing.</summary>
internal static class DailyRoutes
{
    /// <summary>The parameter names of a route, for example <c>projectId</c>, <c>contractId</c>.</summary>
    public static IEnumerable<string> Parameters(string route)
    {
        foreach (var segment in route.Split('/'))
        {
            if (segment.StartsWith('{') && segment.EndsWith('}'))
            {
                yield return segment[1..^1].Split(':')[0];
            }
        }
    }

    /// <summary>The route with its values filled in, for example <c>/api/projects/4/subcontracts/9/payment-requests</c>.</summary>
    public static string Fill(string route, IReadOnlyDictionary<string, int> values) =>
        string.Join('/', route.Split('/').Select(segment =>
            segment.StartsWith('{') && segment.EndsWith('}') ? values[segment[1..^1].Split(':')[0]].ToString(System.Globalization.CultureInfo.InvariantCulture) : segment));
}
