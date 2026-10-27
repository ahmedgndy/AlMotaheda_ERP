using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ProjectContractAndClientCertificates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ClientCertificate",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    PeriodFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    PeriodTo = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ClientReference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    SubmittedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientCertificate", x => x.Id);
                    table.CheckConstraint("CK_ClientCertificate_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_ClientCertificate_Number", "[Number] >= 1");
                    table.CheckConstraint("CK_ClientCertificate_Period", "[PeriodTo] >= [PeriodFrom]");
                    table.CheckConstraint("CK_ClientCertificate_Status", "[Status] IN ('Submitted', 'Approved', 'Returned', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_ClientCertificate_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ContractChangeRequest",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    FundingSource = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SupervisingAuthority = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AwardOrderNo = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    AwardOrderDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AwardOrderValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    ContractDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DurationDays = table.Column<int>(type: "int", nullable: true),
                    SiteHandoverDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractChangeRequest", x => x.Id);
                    table.CheckConstraint("CK_ContractChangeRequest_Duration", "[DurationDays] IS NULL OR [DurationDays] BETWEEN 1 AND 3650");
                    table.CheckConstraint("CK_ContractChangeRequest_Status", "[Status] IN ('Requested', 'Approved', 'Rejected')");
                    table.CheckConstraint("CK_ContractChangeRequest_Value", "[AwardOrderValue] IS NULL OR [AwardOrderValue] > 0");
                    table.ForeignKey(
                        name: "FK_ContractChangeRequest_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ProjectContract",
                schema: "projects",
                columns: table => new
                {
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    FundingSource = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SupervisingAuthority = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AwardOrderNo = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    AwardOrderDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AwardOrderValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    ContractDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DurationDays = table.Column<int>(type: "int", nullable: true),
                    SiteHandoverDate = table.Column<DateOnly>(type: "date", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedBy = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectContract", x => x.ProjectId);
                    table.CheckConstraint("CK_ProjectContract_Duration", "[DurationDays] IS NULL OR [DurationDays] BETWEEN 1 AND 3650");
                    table.CheckConstraint("CK_ProjectContract_Value", "[AwardOrderValue] IS NULL OR [AwardOrderValue] > 0");
                    table.ForeignKey(
                        name: "FK_ProjectContract_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ProjectExtension",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    Days = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectExtension", x => x.Id);
                    table.CheckConstraint("CK_ProjectExtension_Days", "[Days] BETWEEN 1 AND 3650");
                    table.CheckConstraint("CK_ProjectExtension_Status", "[Status] IN ('Requested', 'Approved', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_ProjectExtension_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ClientCertificateEvent",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CertificateId = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    At = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    By = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientCertificateEvent", x => x.Id);
                    table.CheckConstraint("CK_ClientCertificateEvent_Action", "[Action] IN ('Submitted', 'Resubmitted', 'Approved', 'Returned', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_ClientCertificateEvent_ClientCertificate_CertificateId",
                        column: x => x.CertificateId,
                        principalSchema: "projects",
                        principalTable: "ClientCertificate",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClientCertificate_Project_Status",
                schema: "projects",
                table: "ClientCertificate",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ClientCertificate_IdempotencyKey",
                schema: "projects",
                table: "ClientCertificate",
                columns: new[] { "SubmittedBy", "IdempotencyKey" },
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ClientCertificate_Number",
                schema: "projects",
                table: "ClientCertificate",
                columns: new[] { "ProjectId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClientCertificateEvent_Certificate",
                schema: "projects",
                table: "ClientCertificateEvent",
                column: "CertificateId");

            migrationBuilder.CreateIndex(
                name: "IX_ContractChangeRequest_Project_Status",
                schema: "projects",
                table: "ContractChangeRequest",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ContractChangeRequest_OneOpen",
                schema: "projects",
                table: "ContractChangeRequest",
                column: "ProjectId",
                unique: true,
                filter: "[Status] = 'Requested'");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectExtension_Project_Status",
                schema: "projects",
                table: "ProjectExtension",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ProjectExtension_OneOpen",
                schema: "projects",
                table: "ProjectExtension",
                column: "ProjectId",
                unique: true,
                filter: "[Status] = 'Requested'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClientCertificateEvent",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "ContractChangeRequest",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "ProjectContract",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "ProjectExtension",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "ClientCertificate",
                schema: "projects");
        }
    }
}
