using AlMotaheda.BuildingBlocks.Authorization;
using AlMotaheda.Modules.Access.Data;

namespace AlMotaheda.Modules.Access.Tests.Unit;

/// <summary>The seed data must match the prototype's role definitions exactly (design, "Role defaults"), plus the HR role and module.</summary>
public sealed class PermissionCatalogTests
{
    [Fact]
    public void Catalog_has_19_modules_and_95_permissions_with_unique_ids()
    {
        var permissions = PermissionCatalog.SeedPermissions().ToList();

        Assert.Equal(19, PermissionCatalog.Modules.Count);
        Assert.Equal(95, permissions.Count);
        Assert.Equal(95, permissions.Select(permission => permission.Id).Distinct().Count());
        Assert.Equal(95, permissions.Select(permission => (permission.Module, permission.Action)).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 95), permissions.Select(permission => permission.Id).Order());

        // Appended, so the prototype's 85 permissions keep their ids.
        Assert.Equal(86, PermissionCatalog.PermissionId("hr", PermissionAction.View));
        Assert.Equal(91, PermissionCatalog.PermissionId("procurement", PermissionAction.View));
    }

    [Fact]
    public void Eight_roles_are_seeded_with_237_role_permissions()
    {
        var roles = PermissionCatalog.SeedRoles().ToList();
        var links = PermissionCatalog.SeedRolePermissions().ToList();

        Assert.Equal(["executive", "manager", "engineer", "office_admin", "accountant", "staff", "hr", "purchasing"], roles.Select(role => role.Code));
        Assert.Equal(238, links.Count);
        Assert.Equal(238, links.Select(link => (link.RoleId, link.PermissionId)).Distinct().Count());

        var countsByRole = links.GroupBy(link => link.RoleId).ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(92, countsByRole[PermissionCatalog.RoleId("executive")]);
        Assert.Equal(42, countsByRole[PermissionCatalog.RoleId("manager")]);
        Assert.Equal(22, countsByRole[PermissionCatalog.RoleId("engineer")]);
        Assert.Equal(8, countsByRole[PermissionCatalog.RoleId("office_admin")]);
        Assert.Equal(57, countsByRole[PermissionCatalog.RoleId("accountant")]);
        Assert.Equal(9, countsByRole[PermissionCatalog.RoleId("staff")]);
        Assert.Equal(4, countsByRole[PermissionCatalog.RoleId("hr")]);
        Assert.Equal(4, countsByRole[PermissionCatalog.RoleId("purchasing")]);
    }

    [Theory]
    [InlineData("executive", "monitoring", "VE")]
    [InlineData("executive", "accounts", "VCEAF")]
    [InlineData("manager", "equipment", "VEA")]
    [InlineData("manager", "accounts", "")]
    [InlineData("accountant", "accounts", "V")]
    [InlineData("accountant", "finance", "VCEAF")]
    [InlineData("office_admin", "office", "VCE")]
    [InlineData("staff", "fuel", "VC")]
    [InlineData("engineer", "payments", "C")]
    [InlineData("manager", "payments", "VC")]
    // Engineer workspace (decision E2): writes subcontracts and asks to pay them; never approves or sees their money.
    [InlineData("engineer", "subcontractors", "VC")]
    [InlineData("engineer", "catalog", "V")]
    // Owner 2026-10-29 (replaces P5): sees their own custody balance and statement, asks for funding, confirms receipt.
    [InlineData("engineer", "custody", "VC")]
    // Site stays: daily reports and goods received on site (P-Q1); reviewing a report needs site Approve.
    [InlineData("engineer", "site", "VC")]
    [InlineData("hr", "hr", "VCEF")]
    [InlineData("hr", "payments", "")]
    [InlineData("accountant", "hr", "VAF")]
    [InlineData("executive", "hr", "VCEAF")]
    [InlineData("manager", "hr", "")]
    [InlineData("purchasing", "procurement", "VCEF")]
    [InlineData("purchasing", "site", "")]
    [InlineData("purchasing", "payments", "")]
    [InlineData("manager", "procurement", "VCAF")]
    [InlineData("engineer", "procurement", "VC")]
    [InlineData("accountant", "procurement", "VCAF")]
    public void Role_defaults_match_the_prototype(string role, string module, string expectedLetters)
    {
        var actions = PermissionCatalog.SeedRolePermissions()
            .Where(link => link.RoleId == PermissionCatalog.RoleId(role))
            .Select(link => PermissionCatalog.SeedPermissions().Single(permission => permission.Id == link.PermissionId))
            .Where(permission => permission.Module == module)
            .Select(permission => permission.Action);

        Assert.Equal(expectedLetters, string.Concat(actions.Order().Select(PermissionActions.ToLetter)));
    }

    [Fact]
    public void Only_the_executive_can_create_or_edit_accounts_by_default()
    {
        var accountWriters = PermissionCatalog.RoleDefaults
            .Where(role => role.Value.TryGetValue("accounts", out var letters) && (letters.Contains('C') || letters.Contains('E')))
            .Select(role => role.Key);

        Assert.Equal(["executive"], accountWriters);
    }
}
