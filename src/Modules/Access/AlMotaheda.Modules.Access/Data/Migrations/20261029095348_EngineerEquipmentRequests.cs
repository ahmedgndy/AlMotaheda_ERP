using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EngineerEquipmentRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Engineers may ask for equipment (equipment Create): requests wait for a manager's approval. Guarded,
            // because an administrator may already have given the role this permission by hand.
            migrationBuilder.Sql("""
                EXEC(N'IF NOT EXISTS (SELECT 1 FROM [access].[RolePermission] WHERE [PermissionId] = 32 AND [RoleId] = 3)
                    INSERT INTO [access].[RolePermission] ([PermissionId], [RoleId], [CreatedAt], [CreatedBy])
                    VALUES (32, 3, ''2026-10-11T00:00:00'', NULL)');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "access",
                table: "RolePermission",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 32, 3 });
        }
    }
}
