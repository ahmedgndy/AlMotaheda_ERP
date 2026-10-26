using System;
using AlMotaheda.Modules.Fleet.Data.Configurations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <summary>
    /// Project equipment (docs/project-workspace/16-project-equipment.md): rental agreements of machines on projects with
    /// their extensions and charges, the work item of a stay, the agreement and Price Control columns of a cost. Only
    /// adds: existing stays and costs keep NULL in every new column and stay exactly as they were.
    /// </summary>
    /// <remarks>Down drops the agreements and the new columns; costs and stays stay.</remarks>
    internal partial class ProjectEquipmentRentals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PriceCheck",
                schema: "fleet",
                table: "EquipmentCost",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceExceptionId",
                schema: "fleet",
                table: "EquipmentCost",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceItemId",
                schema: "fleet",
                table: "EquipmentCost",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceJustification",
                schema: "fleet",
                table: "EquipmentCost",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReferenceMaxPrice",
                schema: "fleet",
                table: "EquipmentCost",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProjectItemId",
                schema: "fleet",
                table: "EquipmentAssignment",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EquipmentRentalAgreement",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, computedColumnSql: "CONCAT('RA-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true),
                    EquipmentId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    AssignmentId = table.Column<int>(type: "int", nullable: false),
                    SupplierId = table.Column<int>(type: "int", nullable: false),
                    ContractNo = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    RateBasis = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Rate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ExpectedEndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    AgreedQuantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    OriginalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PriceItemId = table.Column<int>(type: "int", nullable: true),
                    PriceCheck = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ReferenceMaxPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ActualReturnDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ActualReturnTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    ReturnCondition = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ReturnNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ReturnedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReturnedBy = table.Column<int>(type: "int", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentRentalAgreement", x => x.Id);
                    table.CheckConstraint("CK_EquipmentRentalAgreement_Amount", "[Rate] > 0 AND [AgreedQuantity] > 0 AND [OriginalAmount] > 0 AND ABS([OriginalAmount] - ROUND([AgreedQuantity] * [Rate], 2)) < 0.01");
                    table.CheckConstraint("CK_EquipmentRentalAgreement_Dates", "[ExpectedEndDate] >= [StartDate]");
                    table.CheckConstraint("CK_EquipmentRentalAgreement_RateBasis", "[RateBasis] IN ('Day', 'Month', 'Hour')");
                    table.CheckConstraint("CK_EquipmentRentalAgreement_Return", "([Status] = 'Active' AND [ActualReturnDate] IS NULL AND [ActualReturnTime] IS NULL AND [ReturnCondition] IS NULL AND [ReturnedAt] IS NULL AND [ReturnedBy] IS NULL) OR ([Status] = 'Returned' AND [ActualReturnDate] IS NOT NULL AND [ReturnCondition] IS NOT NULL AND [ReturnedAt] IS NOT NULL AND [ReturnedBy] IS NOT NULL AND [ActualReturnDate] >= [StartDate])");
                    table.CheckConstraint("CK_EquipmentRentalAgreement_ReturnCondition", "[ReturnCondition] IS NULL OR [ReturnCondition] IN ('Good', 'Damaged')");
                    table.CheckConstraint("CK_EquipmentRentalAgreement_Status", "[Status] IN ('Active', 'Returned')");
                    table.ForeignKey(
                        name: "FK_EquipmentRentalAgreement_EquipmentAssignment_AssignmentId",
                        column: x => x.AssignmentId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentAssignment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentRentalAgreement_Equipment_EquipmentId",
                        column: x => x.EquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EquipmentRentalChange",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AgreementId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    PreviousExpectedEnd = table.Column<DateOnly>(type: "date", nullable: true),
                    NewExpectedEnd = table.Column<DateOnly>(type: "date", nullable: true),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Rate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentRentalChange", x => x.Id);
                    table.CheckConstraint("CK_EquipmentRentalChange_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_EquipmentRentalChange_Decision", "([Status] = 'Requested' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) OR ([Status] <> 'Requested' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)");
                    table.CheckConstraint("CK_EquipmentRentalChange_Kind", "[Kind] IN ('Extension', 'Charge')");
                    table.CheckConstraint("CK_EquipmentRentalChange_KindColumns", "([Kind] = 'Extension' AND [PreviousExpectedEnd] IS NOT NULL AND [NewExpectedEnd] IS NOT NULL AND [Quantity] IS NOT NULL AND [Rate] IS NOT NULL AND [NewExpectedEnd] > [PreviousExpectedEnd] AND [Quantity] > 0 AND [Rate] > 0 AND ABS([Amount] - ROUND([Quantity] * [Rate], 2)) < 0.01) OR ([Kind] = 'Charge' AND [PreviousExpectedEnd] IS NULL AND [NewExpectedEnd] IS NULL AND [Quantity] IS NULL AND [Rate] IS NULL)");
                    table.CheckConstraint("CK_EquipmentRentalChange_Status", "[Status] IN ('Requested', 'Approved', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_EquipmentRentalChange_EquipmentRentalAgreement_AgreementId",
                        column: x => x.AgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentCost_RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost",
                column: "RentalAgreementId",
                filter: "[RentalAgreementId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentCost_RentalAgreement",
                schema: "fleet",
                table: "EquipmentCost",
                sql: "[RentalAgreementId] IS NULL OR [Type] = 'Rental'");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentAssignment_Project_Item",
                schema: "fleet",
                table: "EquipmentAssignment",
                columns: new[] { "ProjectId", "ProjectItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRentalAgreement_AssignmentId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRentalAgreement_Project_Status",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRentalAgreement_SupplierId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalAgreement_Active",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "EquipmentId",
                unique: true,
                filter: "[Status] = 'Active'");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalAgreement_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalAgreement_Number",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRentalChange_Agreement",
                schema: "fleet",
                table: "EquipmentRentalChange",
                columns: new[] { "AgreementId", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalChange_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentRentalChange",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalChange_OpenExtension",
                schema: "fleet",
                table: "EquipmentRentalChange",
                column: "AgreementId",
                unique: true,
                filter: "[Kind] = 'Extension' AND [Status] = 'Requested'");

            migrationBuilder.AddForeignKey(
                name: "FK_EquipmentCost_EquipmentRentalAgreement_RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost",
                column: "RentalAgreementId",
                principalSchema: "fleet",
                principalTable: "EquipmentRentalAgreement",
                principalColumn: "Id");

            // Projects owns these tables, so the keys are added by hand. The stay's work item is composite, on the
            // item's (ProjectId, Id) key, so the database refuses a work item of another project.
            migrationBuilder.AddForeignKey(
                name: EquipmentAssignmentConfiguration.ProjectItemForeignKey,
                schema: "fleet",
                table: "EquipmentAssignment",
                columns: new[] { "ProjectId", "ProjectItemId" },
                principalSchema: "projects",
                principalTable: "ProjectItem",
                principalColumns: new[] { "ProjectId", "Id" },
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: EquipmentRentalAgreementConfiguration.ProjectForeignKey,
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "ProjectId",
                principalSchema: "projects",
                principalTable: "Project",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: EquipmentRentalAgreementConfiguration.SupplierForeignKey,
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "SupplierId",
                principalSchema: "projects",
                principalTable: "Supplier",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: EquipmentAssignmentConfiguration.ProjectItemForeignKey,
                schema: "fleet",
                table: "EquipmentAssignment");

            migrationBuilder.DropForeignKey(
                name: EquipmentRentalAgreementConfiguration.ProjectForeignKey,
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropForeignKey(
                name: EquipmentRentalAgreementConfiguration.SupplierForeignKey,
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropForeignKey(
                name: "FK_EquipmentCost_EquipmentRentalAgreement_RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropTable(
                name: "EquipmentRentalChange",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentRentalAgreement",
                schema: "fleet");

            migrationBuilder.DropIndex(
                name: "IX_EquipmentCost_RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentCost_RentalAgreement",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropIndex(
                name: "IX_EquipmentAssignment_Project_Item",
                schema: "fleet",
                table: "EquipmentAssignment");

            migrationBuilder.DropColumn(
                name: "PriceCheck",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "PriceExceptionId",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "PriceItemId",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "PriceJustification",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "ReferenceMaxPrice",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "RentalAgreementId",
                schema: "fleet",
                table: "EquipmentCost");

            migrationBuilder.DropColumn(
                name: "ProjectItemId",
                schema: "fleet",
                table: "EquipmentAssignment");
        }
    }
}
