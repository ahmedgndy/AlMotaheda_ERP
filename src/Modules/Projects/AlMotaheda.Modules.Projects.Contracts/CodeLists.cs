namespace AlMotaheda.Modules.Projects.Contracts;

/// <summary>
/// The built-in units of measurement, shared by every module so "م²" means the same thing on a project item, a
/// supply, a contract item and a daily report. Stored and returned by these codes. The list itself is managed data
/// (Price Control's units, see <see cref="ICodeLists"/>): these codes are seeded there, code refers to them, and they
/// can be deactivated but never deleted.
/// </summary>
public static class MeasurementUnits
{
    public const string Bag = "Bag";
    public const string Ton = "Ton";
    public const string M3 = "M3";
    public const string M2 = "M2";
    public const string M = "M";
    public const string Piece = "Piece";
    public const string Trip = "Trip";
    public const string Roll = "Roll";
    public const string Lot = "Lot";
    public const string Job = "Job";
    public const string Day = "Day";
    public const string Visit = "Visit";
    public const string Brick = "Brick";
    public const string Liter = "Liter";
    public const string Kg = "Kg";
    public const string Other = "Other";
    public const string Carton = "Carton";
    public const string Bucket = "Bucket";

    public static IReadOnlyList<string> All { get; } =
        [Bag, Ton, M3, M2, M, Piece, Trip, Roll, Lot, Job, Day, Visit, Brick, Liter, Kg, Other, Carton, Bucket];

    /// <summary>Units measured as a part of one whole (a lump sum), where progress is a percentage.</summary>
    public static bool IsLumpSum(string unit) => unit is Lot or Job;
}

/// <summary>
/// The built-in kinds of construction work. A project item's category, a labor line's work type and a contract
/// item's work type use the same list, so company labor and subcontract work on the same kind of work can be
/// compared. The list itself is managed data (see <see cref="ICodeLists"/>): these codes are seeded there and can be
/// deactivated but never deleted.
/// </summary>
public static class WorkTypes
{
    public const string Concrete = "Concrete";
    public const string SteelFixing = "SteelFixing";
    public const string Formwork = "Formwork";
    public const string Brickwork = "Brickwork";
    public const string Plastering = "Plastering";
    public const string Tiling = "Tiling";
    public const string Painting = "Painting";
    public const string Excavation = "Excavation";
    public const string Waterproofing = "Waterproofing";
    public const string Piling = "Piling";
    public const string Mep = "Mep";
    public const string Guarding = "Guarding";
    public const string EquipmentOperation = "EquipmentOperation";
    public const string General = "General";

    public static IReadOnlyList<string> All { get; } =
    [
        Concrete, SteelFixing, Formwork, Brickwork, Plastering, Tiling, Painting, Excavation, Waterproofing,
        Piling, Mep, Guarding, EquipmentOperation, General,
    ];
}

/// <summary>
/// The managed lists of units and kinds of work (item categories) as one request sees them. Any code in the list is
/// accepted, active or not, so a record keeps its value when an entry is deactivated; pickers offer active ones.
/// Built-in codes are never deleted, so they are accepted without reading the lists; the lists are read once, on the
/// first code that is not built in.
/// </summary>
public sealed class CodeListSnapshot
{
    private readonly Lazy<(IReadOnlyList<string> Units, IReadOnlyList<string> WorkTypes)> lists;

    public CodeListSnapshot(Func<(IReadOnlyList<string> Units, IReadOnlyList<string> WorkTypes)> load) => lists = new(load);

    public CodeListSnapshot(IReadOnlyList<string> units, IReadOnlyList<string> workTypes) : this(() => (units, workTypes))
    {
    }

    /// <summary>The built-in codes the lists are seeded with (unit tests validate against these).</summary>
    public static CodeListSnapshot BuiltIn { get; } = new(MeasurementUnits.All, Contracts.WorkTypes.All);

    public string UnitError => "unit must be one of the units list (GET /api/code-lists).";

    /// <summary>Finds a unit ignoring case and returns the list's spelling.</summary>
    public bool TryUnit(string? value, out string unit) =>
        CodeList.TryParse(MeasurementUnits.All, value, out unit)
        || (!string.IsNullOrWhiteSpace(value) && CodeList.TryParse(lists.Value.Units, value, out unit));

    /// <summary>Finds a kind of work ignoring case and returns the list's spelling.</summary>
    public bool TryWorkType(string? value, out string workType) =>
        CodeList.TryParse(Contracts.WorkTypes.All, value, out workType)
        || (!string.IsNullOrWhiteSpace(value) && CodeList.TryParse(lists.Value.WorkTypes, value, out workType));

    public string WorkTypeError(string field) => $"{field} must be one of the categories list (GET /api/code-lists).";
}

/// <summary>Reads the managed unit and work-type lists (owned by Projects). Every module validates against it.</summary>
public interface ICodeLists
{
    /// <summary>The lists for this request. Nothing is read until a code that is not built in is checked.</summary>
    Task<CodeListSnapshot> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Implemented by every module that stores unit or work-type codes: a used entry is deactivated instead of deleted,
/// so history keeps its label.
/// </summary>
public interface ICodeListUsage
{
    Task<bool> UsesUnitAsync(string code, CancellationToken cancellationToken);

    Task<bool> UsesWorkTypeAsync(string code, CancellationToken cancellationToken);
}

/// <summary>The cost groups of a project: budget lines and cost reports are broken down by these.</summary>
public static class CostGroups
{
    public const string Labor = "Labor";
    public const string Subcontractors = "Subcontractors";
    public const string Materials = "Materials";
    public const string Equipment = "Equipment";
    public const string SiteExpenses = "SiteExpenses";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Labor, Subcontractors, Materials, Equipment, SiteExpenses, Other];

    public static bool TryParse(string? value, out string group) => CodeList.TryParse(All, value, out group);
}

/// <summary>How much of a recognized amount has been paid. Always calculated, never stored.</summary>
public static class PaymentStates
{
    public const string Unpaid = "Unpaid";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string Paid = "Paid";

    public static IReadOnlyList<string> All { get; } = [Unpaid, PartiallyPaid, Paid];

    /// <summary>The state of a recognized <paramref name="amount"/> of which <paramref name="paid"/> is settled.</summary>
    public static string Of(decimal amount, decimal paid) =>
        paid <= 0 ? Unpaid
        : paid >= amount ? Paid
        : PartiallyPaid;

    public static bool TryParse(string? value, out string state) => CodeList.TryParse(All, value, out state);
}

/// <summary>The one rounding rule for money: two decimals, halves away from zero.</summary>
public static class Money
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

internal static class CodeList
{
    /// <summary>Finds <paramref name="value"/> in the list ignoring case and returns the list's spelling.</summary>
    public static bool TryParse(IReadOnlyList<string> all, string? value, out string code)
    {
        var text = value?.Trim();
        foreach (var candidate in all)
        {
            if (string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase))
            {
                code = candidate;
                return true;
            }
        }

        code = "";
        return false;
    }
}
