using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EngineerSubcontractRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Engineers write subcontracts and ask to pay them (subcontractors View 6 + Create 7, role engineer 3). Written
            // as "insert if missing": a role edited by hand already may hold one of them, and the script must not fail.
            foreach (var permissionId in new[] { 6, 7 })
            {
                migrationBuilder.Sql(
                    $"IF NOT EXISTS (SELECT 1 FROM [access].[RolePermission] WHERE [RoleId] = 3 AND [PermissionId] = {permissionId}) "
                    + $"INSERT INTO [access].[RolePermission] ([PermissionId], [RoleId], [CreatedAt], [CreatedBy]) VALUES ({permissionId}, 3, '2026-10-11T00:00:00', NULL);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 6, 3 });

            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 7, 3 });
        }
    }
}
