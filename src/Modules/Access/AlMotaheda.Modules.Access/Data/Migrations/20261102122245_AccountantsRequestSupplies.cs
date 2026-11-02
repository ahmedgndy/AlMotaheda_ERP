using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <inheritdoc />
    internal partial class AccountantsRequestSupplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Accountants (role 5) ask for supplies to a named supplier: procurement Create (92), like engineers (owner's
            // supplier procurement brief, 2026-11-02). Written as "insert if missing": a role edited by hand may hold it already.
            migrationBuilder.Sql(
                "IF NOT EXISTS (SELECT 1 FROM [access].[RolePermission] WHERE [RoleId] = 5 AND [PermissionId] = 92) "
                + "INSERT INTO [access].[RolePermission] ([PermissionId], [RoleId], [CreatedAt], [CreatedBy]) VALUES (92, 5, '2026-10-11T00:00:00', NULL);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 92, 5 });
        }
    }
}
