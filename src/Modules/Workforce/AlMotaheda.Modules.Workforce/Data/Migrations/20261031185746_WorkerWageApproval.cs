using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Workforce.Data.Migrations
{
    /// <inheritdoc />
    internal partial class WorkerWageApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Worker_Status",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.AddColumn<int>(
                name: "PriceExceptionId",
                schema: "workforce",
                table: "Worker",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ProposedDailyRate",
                schema: "workforce",
                table: "Worker",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceItemId",
                schema: "workforce",
                table: "Trade",
                type: "int",
                nullable: true);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 1,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 2,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 3,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 4,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 5,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 6,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 7,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 8,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 9,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 10,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 11,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 12,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 13,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 14,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 15,
                column: "PriceItemId",
                value: null);

            migrationBuilder.UpdateData(
                schema: "workforce",
                table: "Trade",
                keyColumn: "Id",
                keyValue: 16,
                column: "PriceItemId",
                value: null);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Worker_ProposedDailyRate",
                schema: "workforce",
                table: "Worker",
                sql: "[ProposedDailyRate] IS NULL OR [ProposedDailyRate] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Worker_Status",
                schema: "workforce",
                table: "Worker",
                sql: "[Status] IN ('Active', 'Inactive', 'PendingApproval', 'Rejected')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Worker_ProposedDailyRate",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Worker_Status",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropColumn(
                name: "PriceExceptionId",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropColumn(
                name: "ProposedDailyRate",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropColumn(
                name: "PriceItemId",
                schema: "workforce",
                table: "Trade");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Worker_Status",
                schema: "workforce",
                table: "Worker",
                sql: "[Status] IN ('Active', 'Inactive')");
        }
    }
}
