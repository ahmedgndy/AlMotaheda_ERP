namespace AlMotaheda.Modules.Access.Contracts;

/// <summary>
/// Reads basic facts about user accounts for other modules: who someone is and whether they are active.
/// Always read from the database, never from a cache, so a disabled user shows as disabled at once.
/// </summary>
public interface IUserDirectory
{
    /// <summary>
    /// The users with these ids, in one query. Ids that don't exist are left out of the result.
    /// Users are never deleted, so a missing id was never a user.
    /// </summary>
    Task<IReadOnlyDictionary<int, UserSummary>> FindAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken);

    /// <summary>Active users whose role is one of <paramref name="roleCodes"/>, ordered by English name.</summary>
    Task<IReadOnlyList<UserSummary>> ListActiveAsync(IReadOnlyCollection<string> roleCodes, CancellationToken cancellationToken);

    /// <summary>
    /// The company's people, whatever their role or project: an exact employee code first (<c>EMP-007</c>, <c>emp7</c>
    /// or <c>7</c>), then code, name or job title containing <paramref name="text"/>; every user when it is empty.
    /// Disabled users are included only when <paramref name="includeDisabled"/> (shown, never a recipient).
    /// </summary>
    Task<IReadOnlyList<UserSummary>> SearchAsync(string? text, bool includeDisabled, int take, CancellationToken cancellationToken);
}

/// <summary>A user account as other modules see it. Never includes a password hash or sign-in details.</summary>
/// <param name="RoleCode">One of <see cref="AccessRoles"/>.</param>
/// <param name="IsActive">False when the account is disabled.</param>
/// <param name="EmployeeCode">The permanent company code (<c>EMP-001</c>); a search key, never a credential.</param>
public sealed record UserSummary(
    int Id,
    string NameAr,
    string NameEn,
    string? JobTitleAr,
    string? JobTitleEn,
    string Email,
    string? Phone,
    string RoleCode,
    bool IsActive,
    string EmployeeCode = "");

/// <summary>How a typed employee code is read: <c>EMP-007</c>, <c>emp 7</c>, <c>EMP7</c> and <c>7</c> are the same person.</summary>
public static class EmployeeCodes
{
    /// <summary>The stored form (<c>EMP-007</c>), or <c>null</c> when <paramref name="text"/> is not a code.</summary>
    public static string? Normalize(string? text)
    {
        var value = text?.Trim().ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.StartsWith("EMP", StringComparison.Ordinal))
        {
            value = value[3..];
        }

        return value.Length is > 0 and <= 9 && value.All(char.IsAsciiDigit) && int.TryParse(value, out var id) && id > 0
            ? $"EMP-{id:000}"
            : null;
    }
}
