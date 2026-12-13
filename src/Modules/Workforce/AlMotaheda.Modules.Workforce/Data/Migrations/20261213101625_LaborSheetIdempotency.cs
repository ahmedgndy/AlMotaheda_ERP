using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Workforce.Data.Migrations
{
    /// <inheritdoc />
    internal partial class LaborSheetIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IdempotencyKey",
                schema: "workforce",
                table: "DailySheet",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_DailySheet_IdempotencyKey",
                schema: "workforce",
                table: "DailySheet",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_DailySheet_IdempotencyKey",
                schema: "workforce",
                table: "DailySheet");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                schema: "workforce",
                table: "DailySheet");
        }
    }
}
