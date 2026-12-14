using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EquipmentThreeStageReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentUsage_Status",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentFuelRecord_Status",
                schema: "fleet",
                table: "EquipmentFuelRecord");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentDeduction_Status",
                schema: "fleet",
                table: "EquipmentDeduction");

            migrationBuilder.AddColumn<string>(
                name: "PriceCheck",
                schema: "fleet",
                table: "EquipmentUsage",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceExceptionId",
                schema: "fleet",
                table: "EquipmentUsage",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceItemId",
                schema: "fleet",
                table: "EquipmentUsage",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceReason",
                schema: "fleet",
                table: "EquipmentUsage",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegistrationStatus",
                schema: "fleet",
                table: "Equipment",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: false,
                defaultValue: "Approved");

            migrationBuilder.CreateTable(
                name: "EquipmentReviewEntry",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Stage = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    SubjectId = table.Column<int>(type: "int", nullable: false),
                    EquipmentId = table.Column<int>(type: "int", nullable: false),
                    AgreementId = table.Column<int>(type: "int", nullable: true),
                    ProjectId = table.Column<int>(type: "int", nullable: true),
                    Action = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Role = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    At = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentReviewEntry", x => x.Id);
                    table.CheckConstraint("CK_EquipmentReviewEntry_Action", "[Action] IN ('Submitted', 'Resubmitted', 'Approved', 'ApprovedAtOnce', 'Rejected', 'CorrectionRequested', 'Reopened', 'Reversed')");
                    table.CheckConstraint("CK_EquipmentReviewEntry_Comment", "[Action] NOT IN ('Rejected', 'CorrectionRequested') OR LEN([Comment]) > 0");
                    table.CheckConstraint("CK_EquipmentReviewEntry_Stage", "[Stage] IN ('Registration', 'Price', 'Usage', 'Fuel', 'Deduction', 'Charge')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentUsage_Status",
                schema: "fleet",
                table: "EquipmentUsage",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed', 'CorrectionRequested')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentFuelRecord_Status",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed', 'CorrectionRequested')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentDeduction_Status",
                schema: "fleet",
                table: "EquipmentDeduction",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed', 'CorrectionRequested')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Equipment_RegistrationStatus",
                schema: "fleet",
                table: "Equipment",
                sql: "[RegistrationStatus] IN ('Approved', 'Pending', 'Rejected', 'CorrectionRequested') AND ([RegistrationStatus] = 'Approved' OR [Ownership] = 'Rented')");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentReviewEntry_Agreement",
                schema: "fleet",
                table: "EquipmentReviewEntry",
                columns: new[] { "AgreementId", "Id" },
                filter: "[AgreementId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentReviewEntry_Equipment",
                schema: "fleet",
                table: "EquipmentReviewEntry",
                columns: new[] { "EquipmentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentReviewEntry_Subject",
                schema: "fleet",
                table: "EquipmentReviewEntry",
                columns: new[] { "Stage", "SubjectId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EquipmentReviewEntry",
                schema: "fleet");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentUsage_Status",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentFuelRecord_Status",
                schema: "fleet",
                table: "EquipmentFuelRecord");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentDeduction_Status",
                schema: "fleet",
                table: "EquipmentDeduction");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Equipment_RegistrationStatus",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "PriceCheck",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropColumn(
                name: "PriceExceptionId",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropColumn(
                name: "PriceItemId",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropColumn(
                name: "PriceReason",
                schema: "fleet",
                table: "EquipmentUsage");

            migrationBuilder.DropColumn(
                name: "RegistrationStatus",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentUsage_Status",
                schema: "fleet",
                table: "EquipmentUsage",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentFuelRecord_Status",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentDeduction_Status",
                schema: "fleet",
                table: "EquipmentDeduction",
                sql: "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");
        }
    }
}
