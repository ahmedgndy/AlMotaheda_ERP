using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EngineersAndManagersRequestPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Managers (role 2) and engineers (role 3) may ask to pay a supplier: payments Create (67); an Executive
            // approves every request (owner, 2026-10-30). Written as "insert if missing": a role edited by hand already
            // may hold it, and the script must not fail.
            foreach (var roleId in new[] { 2, 3 })
            {
                migrationBuilder.Sql(
                    $"IF NOT EXISTS (SELECT 1 FROM [access].[RolePermission] WHERE [RoleId] = {roleId} AND [PermissionId] = 67) "
                    + $"INSERT INTO [access].[RolePermission] ([PermissionId], [RoleId], [CreatedAt], [CreatedBy]) VALUES (67, {roleId}, '2026-10-11T00:00:00', NULL);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 67, 2 });

            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 67, 3 });
        }
    }
}
