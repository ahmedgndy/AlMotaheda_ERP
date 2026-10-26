using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Subcontractors.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EngineerSubcontractReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Review",
                schema: "sub",
                table: "SubContract",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ReviewNote",
                schema: "sub",
                table: "SubContract",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                schema: "sub",
                table: "SubContract",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewedBy",
                schema: "sub",
                table: "SubContract",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                schema: "sub",
                table: "SubContract",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SubmittedBy",
                schema: "sub",
                table: "SubContract",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ContractAmendment",
                schema: "sub",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ContractId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    ValueChange = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    NewEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    NewScope = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    VariationId = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractAmendment", x => x.Id);
                    table.CheckConstraint("CK_ContractAmendment_Decision", "([Status] = 'Pending' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) OR ([Status] <> 'Pending' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)");
                    table.CheckConstraint("CK_ContractAmendment_Status", "[Status] IN ('Pending', 'Approved', 'Rejected')");
                    table.CheckConstraint("CK_ContractAmendment_ValueChange", "[ValueChange] IS NULL OR [ValueChange] <> 0");
                    table.ForeignKey(
                        name: "FK_ContractAmendment_SubContract_ContractId",
                        column: x => x.ContractId,
                        principalSchema: "sub",
                        principalTable: "SubContract",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SubCashPayment",
                schema: "sub",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ContractId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    HolderUserId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RecordedBy = table.Column<int>(type: "int", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReviewedBy = table.Column<int>(type: "int", nullable: true),
                    ReviewNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    PaymentId = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubCashPayment", x => x.Id);
                    table.CheckConstraint("CK_SubCashPayment_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_SubCashPayment_Review", "([Status] = 'Pending' AND [ReviewedAt] IS NULL AND [ReviewedBy] IS NULL AND [PaymentId] IS NULL) OR ([Status] = 'Confirmed' AND [ReviewedAt] IS NOT NULL AND [ReviewedBy] IS NOT NULL AND [PaymentId] IS NOT NULL) OR ([Status] = 'Rejected' AND [ReviewedAt] IS NOT NULL AND [ReviewedBy] IS NOT NULL AND [ReviewNote] IS NOT NULL AND [PaymentId] IS NULL)");
                    table.CheckConstraint("CK_SubCashPayment_Status", "[Status] IN ('Pending', 'Confirmed', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_SubCashPayment_SubContract_ContractId",
                        column: x => x.ContractId,
                        principalSchema: "sub",
                        principalTable: "SubContract",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_SubCashPayment_SubPayment_PaymentId",
                        column: x => x.PaymentId,
                        principalSchema: "sub",
                        principalTable: "SubPayment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SubcontractAlert",
                schema: "sub",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    ContractId = table.Column<int>(type: "int", nullable: false),
                    RecordId = table.Column<int>(type: "int", nullable: false),
                    RecipientUserId = table.Column<int>(type: "int", nullable: false),
                    Stage = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Round = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubcontractAlert", x => x.Id);
                    table.CheckConstraint("CK_SubcontractAlert_Stage", "[Stage] IN ('ContractSubmitted', 'AmendmentRequested', 'CashPaymentRecorded', 'ContractApproved', 'ContractReturned')");
                });

            migrationBuilder.CreateTable(
                name: "ContractAmendmentLine",
                schema: "sub",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AmendmentId = table.Column<int>(type: "int", nullable: false),
                    ContractItemId = table.Column<int>(type: "int", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    WorkType = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    Unit = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    ProjectItemId = table.Column<int>(type: "int", nullable: true),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ResultItemId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractAmendmentLine", x => x.Id);
                    table.CheckConstraint("CK_ContractAmendmentLine_Kind", "([ContractItemId] IS NOT NULL) OR ([ContractItemId] IS NULL AND [Name] IS NOT NULL AND [WorkType] IS NOT NULL AND [Unit] IS NOT NULL)");
                    table.CheckConstraint("CK_ContractAmendmentLine_Quantity", "[Quantity] > 0");
                    table.CheckConstraint("CK_ContractAmendmentLine_UnitPrice", "[UnitPrice] > 0");
                    table.ForeignKey(
                        name: "FK_ContractAmendmentLine_ContractAmendment_AmendmentId",
                        column: x => x.AmendmentId,
                        principalSchema: "sub",
                        principalTable: "ContractAmendment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ContractAmendmentLine_ContractItem_ContractItemId",
                        column: x => x.ContractItemId,
                        principalSchema: "sub",
                        principalTable: "ContractItem",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ContractVersion",
                schema: "sub",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ContractId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    VersionNo = table.Column<int>(type: "int", nullable: false),
                    AmendmentId = table.Column<int>(type: "int", nullable: true),
                    EffectiveValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractVersion", x => x.Id);
                    table.CheckConstraint("CK_ContractVersion_No", "[VersionNo] >= 1");
                    table.ForeignKey(
                        name: "FK_ContractVersion_ContractAmendment_AmendmentId",
                        column: x => x.AmendmentId,
                        principalSchema: "sub",
                        principalTable: "ContractAmendment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ContractVersion_SubContract_ContractId",
                        column: x => x.ContractId,
                        principalSchema: "sub",
                        principalTable: "SubContract",
                        principalColumn: "Id");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Review",
                schema: "sub",
                table: "SubContract",
                sql: "[Review] IN ('NotRequired', 'Draft', 'Submitted', 'Returned', 'Approved')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubContract_Reviewed",
                schema: "sub",
                table: "SubContract",
                sql: "([Review] IN ('Approved', 'Returned') AND [ReviewedAt] IS NOT NULL AND [ReviewedBy] IS NOT NULL) OR ([Review] NOT IN ('Approved', 'Returned'))");

            migrationBuilder.CreateIndex(
                name: "IX_ContractAmendment_Contract_Status",
                schema: "sub",
                table: "ContractAmendment",
                columns: new[] { "ContractId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ContractAmendment_Pending",
                schema: "sub",
                table: "ContractAmendment",
                column: "ContractId",
                unique: true,
                filter: "[Status] = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_ContractAmendmentLine_AmendmentId",
                schema: "sub",
                table: "ContractAmendmentLine",
                column: "AmendmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ContractAmendmentLine_ContractItemId",
                schema: "sub",
                table: "ContractAmendmentLine",
                column: "ContractItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ContractVersion_AmendmentId",
                schema: "sub",
                table: "ContractVersion",
                column: "AmendmentId");

            migrationBuilder.CreateIndex(
                name: "UX_ContractVersion_Contract_VersionNo",
                schema: "sub",
                table: "ContractVersion",
                columns: new[] { "ContractId", "VersionNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SubCashPayment_Contract_Status",
                schema: "sub",
                table: "SubCashPayment",
                columns: new[] { "ContractId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SubCashPayment_Project_Holder_Status",
                schema: "sub",
                table: "SubCashPayment",
                columns: new[] { "ProjectId", "HolderUserId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_SubCashPayment_IdempotencyKey",
                schema: "sub",
                table: "SubCashPayment",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_SubCashPayment_PaymentId",
                schema: "sub",
                table: "SubCashPayment",
                column: "PaymentId",
                unique: true,
                filter: "[PaymentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SubcontractAlert_Project_CreatedAt",
                schema: "sub",
                table: "SubcontractAlert",
                columns: new[] { "ProjectId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_SubcontractAlert_Record_Stage_Round_Recipient",
                schema: "sub",
                table: "SubcontractAlert",
                columns: new[] { "RecordId", "Stage", "Round", "RecipientUserId" },
                unique: true);
            // Projects and Access own these tables: the keys to them are added by hand, as in every module.
            migrationBuilder.AddForeignKey(
                name: "FK_ContractAmendment_Project_ProjectId", schema: "sub", table: "ContractAmendment", column: "ProjectId",
                principalSchema: "projects", principalTable: "Project", principalColumn: "Id", onDelete: ReferentialAction.NoAction);
            migrationBuilder.AddForeignKey(
                name: "FK_ContractAmendmentLine_ProjectItem_ProjectItemId", schema: "sub", table: "ContractAmendmentLine", column: "ProjectItemId",
                principalSchema: "projects", principalTable: "ProjectItem", principalColumn: "Id", onDelete: ReferentialAction.NoAction);
            migrationBuilder.AddForeignKey(
                name: "FK_SubCashPayment_Project_ProjectId", schema: "sub", table: "SubCashPayment", column: "ProjectId",
                principalSchema: "projects", principalTable: "Project", principalColumn: "Id", onDelete: ReferentialAction.NoAction);
            migrationBuilder.AddForeignKey(
                name: "FK_SubCashPayment_User_HolderUserId", schema: "sub", table: "SubCashPayment", column: "HolderUserId",
                principalSchema: "access", principalTable: "User", principalColumn: "Id", onDelete: ReferentialAction.NoAction);
            migrationBuilder.AddForeignKey(
                name: "FK_SubcontractAlert_User_RecipientUserId", schema: "sub", table: "SubcontractAlert", column: "RecipientUserId",
                principalSchema: "access", principalTable: "User", principalColumn: "Id", onDelete: ReferentialAction.NoAction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (table, key) in new[]
                     {
                         ("ContractAmendment", "FK_ContractAmendment_Project_ProjectId"),
                         ("ContractAmendmentLine", "FK_ContractAmendmentLine_ProjectItem_ProjectItemId"),
                         ("SubCashPayment", "FK_SubCashPayment_Project_ProjectId"),
                         ("SubCashPayment", "FK_SubCashPayment_User_HolderUserId"),
                         ("SubcontractAlert", "FK_SubcontractAlert_User_RecipientUserId"),
                     })
            {
                migrationBuilder.DropForeignKey(name: key, schema: "sub", table: table);
            }
            migrationBuilder.DropTable(
                name: "ContractAmendmentLine",
                schema: "sub");

            migrationBuilder.DropTable(
                name: "ContractVersion",
                schema: "sub");

            migrationBuilder.DropTable(
                name: "SubCashPayment",
                schema: "sub");

            migrationBuilder.DropTable(
                name: "SubcontractAlert",
                schema: "sub");

            migrationBuilder.DropTable(
                name: "ContractAmendment",
                schema: "sub");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Review",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SubContract_Reviewed",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "Review",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "ReviewNote",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                schema: "sub",
                table: "SubContract");

            migrationBuilder.DropColumn(
                name: "SubmittedBy",
                schema: "sub",
                table: "SubContract");
        }
    }
}
