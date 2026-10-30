using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class SupplierRegistrationReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Supplier_Status",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.AddColumn<int>(
                name: "ProjectId",
                schema: "projects",
                table: "Supplier",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewNote",
                schema: "projects",
                table: "Supplier",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                schema: "projects",
                table: "Supplier",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewedBy",
                schema: "projects",
                table: "Supplier",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuppliedItems",
                schema: "projects",
                table: "Supplier",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Supplier_ProjectId",
                schema: "projects",
                table: "Supplier",
                column: "ProjectId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Supplier_Status",
                schema: "projects",
                table: "Supplier",
                sql: "[Status] IN ('Active', 'Inactive', 'PendingReview', 'Rejected')");

            migrationBuilder.AddForeignKey(
                name: "FK_Supplier_Project_ProjectId",
                schema: "projects",
                table: "Supplier",
                column: "ProjectId",
                principalSchema: "projects",
                principalTable: "Project",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Supplier_Project_ProjectId",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropIndex(
                name: "IX_Supplier_ProjectId",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Supplier_Status",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropColumn(
                name: "ReviewNote",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.DropColumn(
                name: "SuppliedItems",
                schema: "projects",
                table: "Supplier");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Supplier_Status",
                schema: "projects",
                table: "Supplier",
                sql: "[Status] IN ('Active', 'Inactive')");
        }
    }
}
