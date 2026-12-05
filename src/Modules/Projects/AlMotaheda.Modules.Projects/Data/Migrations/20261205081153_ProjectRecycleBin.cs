using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ProjectRecycleBin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Project_Code",
                schema: "projects",
                table: "Project");

            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAt",
                schema: "projects",
                table: "Project",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                schema: "projects",
                table: "Project",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeletedBy",
                schema: "projects",
                table: "Project",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletionReason",
                schema: "projects",
                table: "Project",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RestoredAt",
                schema: "projects",
                table: "Project",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RestoredBy",
                schema: "projects",
                table: "Project",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetainUntil",
                schema: "projects",
                table: "Project",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Project_DeletedAt",
                schema: "projects",
                table: "Project",
                column: "DeletedAt",
                filter: "[DeletedAt] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Project_Code",
                schema: "projects",
                table: "Project",
                column: "Code",
                unique: true,
                filter: "[DeletedAt] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Project_Deleted",
                schema: "projects",
                table: "Project",
                sql: "([DeletedAt] IS NULL AND [DeletedBy] IS NULL AND [DeletionReason] IS NULL AND [RetainUntil] IS NULL AND [ArchivedAt] IS NULL) OR ([DeletedAt] IS NOT NULL AND [DeletedBy] IS NOT NULL AND [RetainUntil] > [DeletedAt] AND ([ArchivedAt] IS NULL OR [ArchivedAt] >= [RetainUntil]))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Project_Restored",
                schema: "projects",
                table: "Project",
                sql: "([RestoredAt] IS NULL AND [RestoredBy] IS NULL) OR ([RestoredAt] IS NOT NULL AND [RestoredBy] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Project_DeletedAt",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropIndex(
                name: "UX_Project_Code",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Project_Deleted",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Project_Restored",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "DeletionReason",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "RestoredAt",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "RestoredBy",
                schema: "projects",
                table: "Project");

            migrationBuilder.DropColumn(
                name: "RetainUntil",
                schema: "projects",
                table: "Project");

            migrationBuilder.CreateIndex(
                name: "UX_Project_Code",
                schema: "projects",
                table: "Project",
                column: "Code",
                unique: true);
        }
    }
}
