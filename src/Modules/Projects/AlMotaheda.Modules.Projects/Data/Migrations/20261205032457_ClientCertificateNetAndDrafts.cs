using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ClientCertificateNetAndDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientCertificateEvent_Action",
                schema: "projects",
                table: "ClientCertificateEvent");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientCertificate_Status",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.AddColumn<DateOnly>(
                name: "CertificateDate",
                schema: "projects",
                table: "ClientCertificate",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Deductions",
                schema: "projects",
                table: "ClientCertificate",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                schema: "projects",
                table: "ClientCertificate",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientCertificateEvent_Action",
                schema: "projects",
                table: "ClientCertificateEvent",
                sql: "[Action] IN ('Submitted', 'Drafted', 'Edited', 'Resubmitted', 'Approved', 'Returned', 'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientCertificate_Deductions",
                schema: "projects",
                table: "ClientCertificate",
                sql: "[Deductions] >= 0 AND [Deductions] <= [Amount]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientCertificate_Status",
                schema: "projects",
                table: "ClientCertificate",
                sql: "[Status] IN ('Submitted', 'Draft', 'Approved', 'Returned', 'Rejected')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientCertificateEvent_Action",
                schema: "projects",
                table: "ClientCertificateEvent");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientCertificate_Deductions",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientCertificate_Status",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.DropColumn(
                name: "CertificateDate",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.DropColumn(
                name: "Deductions",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.DropColumn(
                name: "Description",
                schema: "projects",
                table: "ClientCertificate");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientCertificateEvent_Action",
                schema: "projects",
                table: "ClientCertificateEvent",
                sql: "[Action] IN ('Submitted', 'Resubmitted', 'Approved', 'Returned', 'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientCertificate_Status",
                schema: "projects",
                table: "ClientCertificate",
                sql: "[Status] IN ('Submitted', 'Approved', 'Returned', 'Rejected')");
        }
    }
}
