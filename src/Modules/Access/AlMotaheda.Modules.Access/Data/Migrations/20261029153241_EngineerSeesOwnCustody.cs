using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EngineerSeesOwnCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Engineers see their own custody again (custody View 41, role engineer 3; owner 2026-10-29, replaces P5).
            // Written as "insert if missing": a role edited by hand already may hold it, and the script must not fail.
            migrationBuilder.Sql(
                "IF NOT EXISTS (SELECT 1 FROM [access].[RolePermission] WHERE [RoleId] = 3 AND [PermissionId] = 41) "
                + "INSERT INTO [access].[RolePermission] ([PermissionId], [RoleId], [CreatedAt], [CreatedBy]) VALUES (41, 3, '2026-10-11T00:00:00', NULL);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 41, 3 });
        }
    }
}
