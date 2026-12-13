using System;
using AlMotaheda.Modules.Projects.Data.Configurations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class DailyTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailyBatch",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    BatchDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyBatch", x => x.Id);
                    table.CheckConstraint("CK_DailyBatch_Closed", "[Status] <> 'Closed' OR [ClosedAt] IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_DailyBatch_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "DailyEntry",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BatchId = table.Column<int>(type: "int", nullable: false),
                    Capability = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    EntryDate = table.Column<DateOnly>(type: "date", nullable: false),
                    State = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Payload = table.Column<string>(type: "varchar(max)", unicode: false, maxLength: 32000, nullable: false),
                    AmountKind = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    EntityLabel = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    Description = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Unit = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    DocumentIds = table.Column<string>(type: "varchar(1000)", unicode: false, maxLength: 1000, nullable: true),
                    DocumentsLinked = table.Column<bool>(type: "bit", nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastAttemptAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    PostedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    PostedBy = table.Column<int>(type: "int", nullable: true),
                    PostedRecordType = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PostedRecordId = table.Column<int>(type: "int", nullable: true),
                    PostedRoute = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: true),
                    ModuleStatus = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PostedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    ErrorCode = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    ErrorMessage = table.Column<string>(type: "varchar(1000)", unicode: false, maxLength: 1000, nullable: true),
                    ErrorFields = table.Column<string>(type: "varchar(4000)", unicode: false, maxLength: 4000, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyEntry", x => x.Id);
                    table.CheckConstraint("CK_DailyEntry_Attempts", "[Attempts] >= 0");
                    table.CheckConstraint("CK_DailyEntry_Posted", "[State] NOT IN ('Posted', 'PendingApproval') OR ([PostedAt] IS NOT NULL AND [PostedBy] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_DailyEntry_DailyBatch_BatchId",
                        column: x => x.BatchId,
                        principalSchema: "projects",
                        principalTable: "DailyBatch",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_DailyEntry_Project_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "projects",
                        principalTable: "Project",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_DailyBatch_ProjectId",
                schema: "projects",
                table: "DailyBatch",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_DailyBatch_User_Status_Date",
                schema: "projects",
                table: "DailyBatch",
                columns: new[] { "UserId", "Status", "BatchDate" });

            migrationBuilder.CreateIndex(
                name: "IX_DailyEntry_Batch_Order",
                schema: "projects",
                table: "DailyEntry",
                columns: new[] { "BatchId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_DailyEntry_ProjectId",
                schema: "projects",
                table: "DailyEntry",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "UX_DailyEntry_IdempotencyKey",
                schema: "projects",
                table: "DailyEntry",
                column: "IdempotencyKey",
                unique: true);

            // The users are Access records: these keys are added by hand (Access owns the table).
            migrationBuilder.AddForeignKey(
                name: DailyBatchConfiguration.UserForeignKey,
                schema: "projects",
                table: "DailyBatch",
                column: "UserId",
                principalSchema: "access",
                principalTable: "User",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyEntry",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "DailyBatch",
                schema: "projects");
        }
    }
}
