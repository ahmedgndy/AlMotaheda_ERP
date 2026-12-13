using System.Text.RegularExpressions;
using AlMotaheda.BuildingBlocks.Validation;

namespace AlMotaheda.Modules.Projects.Features.PriceControl;

/// <summary>
/// How category names are compared and read from a picker. Two names are the same when they match after trimming,
/// collapsing repeated spaces and ignoring case; Arabic letter variants (ه/ة, أ/ا) are not folded.
/// </summary>
internal static partial class CategoryNames
{
    /// <summary>The comparison key of a name: trimmed, single-spaced, upper case.</summary>
    public static string Key(string? name) => Spaces().Replace(name ?? "", " ").Trim().ToUpperInvariant();

    /// <summary>
    /// The Arabic and English names of what was typed. "معدات ثقيلة / Heavy equipment" gives one name in each
    /// language; any other text is used for both names, to be renamed in Price Control if needed.
    /// </summary>
    public static (string? NameAr, string? NameEn) FromTyped(string? typed, int maxLength, ValidationErrors errors)
    {
        var name = Input.RequiredText(Spaces().Replace(typed ?? "", " ").Trim(), maxLength * 2 + 3, errors, "name", "The name");
        if (name is null)
        {
            return (null, null);
        }

        var parts = name.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var (nameAr, nameEn) = parts.Length == 2 && HasArabic(parts[0]) != HasArabic(parts[1])
            ? (HasArabic(parts[0]) ? (parts[0], parts[1]) : (parts[1], parts[0]))
            : (name, name);
        if (nameAr.Length > maxLength || nameEn.Length > maxLength)
        {
            errors.Add("name", $"The name may be at most {maxLength} characters.");
            return (null, null);
        }

        return (nameAr, nameEn);
    }

    private static bool HasArabic(string text) => text.Any(letter => letter is >= '؀' and <= 'ۿ');

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
