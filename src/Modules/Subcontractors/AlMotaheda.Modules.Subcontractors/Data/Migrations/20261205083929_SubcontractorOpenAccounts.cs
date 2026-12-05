using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Subcontractors.Data.Migrations
{
    /// <inheritdoc />
    internal partial class SubcontractorOpenAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Model",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Value",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.AddColumn<string>(
                name: "Allocations",
                schema: "sub",
                table: "SubCashPayment",
                type: "varchar(max)",
                unicode: false,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IdempotencyKey",
                schema: "sub",
                table: "ProgressMeasurement",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Model",
                schema: "sub",
                table: "SubContract",
                sql: "[Model] IN ('UnitRate', 'LumpSum', 'DailyRate', 'OpenAccount')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Value",
                schema: "sub",
                table: "SubContract",
                sql: "[Value] > 0 OR ([Model] = 'OpenAccount' AND [Value] = 0)");

            migrationBuilder.CreateIndex(
                name: "UX_ProgressMeasurement_IdempotencyKey",
                schema: "sub",
                table: "ProgressMeasurement",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Model",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Value",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropIndex(
                name: "UX_ProgressMeasurement_IdempotencyKey",
                schema: "sub",
                table: "ProgressMeasurement");

            migrationBuilder.DropColumn(
                name: "Allocations",
                schema: "sub",
                table: "SubCashPayment");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                schema: "sub",
                table: "ProgressMeasurement");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Model",
                schema: "sub",
                table: "SubContract",
                sql: "[Model] IN ('UnitRate', 'LumpSum', 'DailyRate')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Value",
                schema: "sub",
                table: "SubContract",
                sql: "[Value] > 0");
        }
    }
}
