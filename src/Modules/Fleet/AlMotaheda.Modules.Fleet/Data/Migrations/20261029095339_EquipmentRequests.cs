using System;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EquipmentRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "ExpectedEndTime",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "StartTime",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EstimatedFuelCost",
                schema: "fleet",
                table: "EquipmentAssignment",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EquipmentRequest",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, computedColumnSql: "CONCAT('ER-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    ProjectItemId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    EquipmentId = table.Column<int>(type: "int", nullable: true),
                    NameAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NameEn = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Category = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    TypeName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SerialNo = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    ExpectedEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ExpectedEndTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    ResponsibleUserId = table.Column<int>(type: "int", nullable: true),
                    OperatorName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SupplierId = table.Column<int>(type: "int", nullable: true),
                    ContractNo = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    RateBasis = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    Rate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    AgreedQuantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    EstimatedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    PriceItemId = table.Column<int>(type: "int", nullable: true),
                    PriceCheck = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ReferenceMaxPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    PriceJustification = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    PriceExceptionId = table.Column<int>(type: "int", nullable: true),
                    EstimatedFuelCost = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Round = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ApprovedAssetNo = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ResultEquipmentId = table.Column<int>(type: "int", nullable: true),
                    ResultAssignmentId = table.Column<int>(type: "int", nullable: true),
                    ResultAgreementId = table.Column<int>(type: "int", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    StartedBy = table.Column<int>(type: "int", nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentRequest", x => x.Id);
                    table.CheckConstraint("CK_EquipmentRequest_Category", "[Category] IS NULL OR [Category] IN ('Tools', 'Medium', 'Heavy', 'Survey', 'Safety', 'Vehicle')");
                    table.CheckConstraint("CK_EquipmentRequest_Dates", "[ExpectedEndDate] IS NULL OR [ExpectedEndDate] >= [StartDate]");
                    table.CheckConstraint("CK_EquipmentRequest_FuelEstimate", "[EstimatedFuelCost] IS NULL OR [EstimatedFuelCost] >= 0");
                    table.CheckConstraint("CK_EquipmentRequest_Kind", "[Kind] IN ('CompanyEquipment', 'NewCompanyEquipment', 'Rental')");
                    table.CheckConstraint("CK_EquipmentRequest_KindColumns", "([Kind] = 'CompanyEquipment' AND [EquipmentId] IS NOT NULL AND [NameAr] IS NULL AND [SupplierId] IS NULL AND [RateBasis] IS NULL AND [Rate] IS NULL AND [AgreedQuantity] IS NULL AND [EstimatedAmount] IS NULL) OR ([Kind] = 'NewCompanyEquipment' AND [EquipmentId] IS NULL AND [NameAr] IS NOT NULL AND [NameEn] IS NOT NULL AND [Category] IS NOT NULL AND [TypeName] IS NOT NULL AND [SupplierId] IS NULL AND [RateBasis] IS NULL AND [Rate] IS NULL) OR ([Kind] = 'Rental' AND ([EquipmentId] IS NOT NULL OR ([NameAr] IS NOT NULL AND [NameEn] IS NOT NULL AND [Category] IS NOT NULL AND [TypeName] IS NOT NULL)) AND [SupplierId] IS NOT NULL AND [RateBasis] IS NOT NULL AND [Rate] IS NOT NULL AND [Rate] > 0 AND [AgreedQuantity] IS NOT NULL AND [AgreedQuantity] > 0 AND [ExpectedEndDate] IS NOT NULL AND [EstimatedAmount] IS NOT NULL AND ABS([EstimatedAmount] - ROUND([AgreedQuantity] * [Rate], 2)) < 0.01)");
                    table.CheckConstraint("CK_EquipmentRequest_RateBasis", "[RateBasis] IS NULL OR [RateBasis] IN ('Day', 'Month', 'Hour')");
                    table.CheckConstraint("CK_EquipmentRequest_Result", "([Status] = 'Started' AND [ResultEquipmentId] IS NOT NULL AND [ResultAssignmentId] IS NOT NULL AND [StartedAt] IS NOT NULL) OR ([Status] <> 'Started' AND [ResultAssignmentId] IS NULL AND [ResultAgreementId] IS NULL AND [StartedAt] IS NULL)");
                    table.CheckConstraint("CK_EquipmentRequest_Status", "[Status] IN ('Submitted', 'Returned', 'Approved', 'Started', 'Rejected', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_EquipmentRequest_EquipmentAssignment_ResultAssignmentId",
                        column: x => x.ResultAssignmentId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentAssignment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentRequest_EquipmentRentalAgreement_ResultAgreementId",
                        column: x => x.ResultAgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentRequest_Equipment_EquipmentId",
                        column: x => x.EquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentRequest_Equipment_ResultEquipmentId",
                        column: x => x.ResultEquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_EquipmentId",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "EquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_Project_Status",
                schema: "fleet",
                table: "EquipmentRequest",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_ProjectItem",
                schema: "fleet",
                table: "EquipmentRequest",
                columns: new[] { "ProjectId", "ProjectItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_ResultAgreementId",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "ResultAgreementId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_ResultAssignmentId",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "ResultAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_ResultEquipmentId",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "ResultEquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_Status_RequestedAt",
                schema: "fleet",
                table: "EquipmentRequest",
                columns: new[] { "Status", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRequest_SupplierId",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRequest_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRequest_Number",
                schema: "fleet",
                table: "EquipmentRequest",
                column: "Number",
                unique: true);

            // Cross-schema references (EF does not model them): the project, the project's work item and the lessor.
            migrationBuilder.AddForeignKey(
                name: EquipmentRequestConfiguration.ProjectForeignKey,
                schema: "fleet",
                table: "EquipmentRequest",
                column: "ProjectId",
                principalSchema: "projects",
                principalTable: "Project",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: EquipmentRequestConfiguration.ProjectItemForeignKey,
                schema: "fleet",
                table: "EquipmentRequest",
                columns: new[] { "ProjectId", "ProjectItemId" },
                principalSchema: "projects",
                principalTable: "ProjectItem",
                principalColumns: new[] { "ProjectId", "Id" },
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: EquipmentRequestConfiguration.SupplierForeignKey,
                schema: "fleet",
                table: "EquipmentRequest",
                column: "SupplierId",
                principalSchema: "projects",
                principalTable: "Supplier",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EquipmentRequest",
                schema: "fleet");

            migrationBuilder.DropColumn(
                name: "ExpectedEndTime",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "StartTime",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "EstimatedFuelCost",
                schema: "fleet",
                table: "EquipmentAssignment");
        }
    }
}
