using System;
using AlMotaheda.Modules.Workforce.Data.Configurations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Workforce.Data.Migrations
{
    /// <summary>
    /// Workforce control (docs/project-workspace/03-workforce.md §8): the agreed-rate history of workers (insert-only,
    /// effective from a day), a comparable phone key for duplicate checks, a rate agreed for one day with its reason,
    /// corrections of approved lines (decided by someone else, the figures before and after kept), and the alert rows
    /// for a new worker, a submitted sheet and a correction. Only adds: no line, payment or settlement changes.
    /// </summary>
    /// <remarks>
    /// The history is filled from today's rates: every worker gets its own rate (or, without one, its trade's default
    /// rate) from 2000-01-01, every assignment with a project rate gets it from its start day, so the rate of every
    /// past day stays what it was and a later change of a trade's default no longer moves a worker's days.
    /// Down drops the new tables and columns; corrections already applied stay on their lines.
    /// </remarks>
    internal partial class WorkerRatesAndCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PhoneKey",
                schema: "workforce",
                table: "Worker",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RateOverride",
                schema: "workforce",
                table: "AttendanceLine",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RateOverrideReason",
                schema: "workforce",
                table: "AttendanceLine",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LineCorrection",
                schema: "workforce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    LineId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    BeforeDays = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BeforeOvertimeHours = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BeforeDailyRate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BeforeAllowances = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BeforeDeductions = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BeforeNet = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Days = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    OvertimeHours = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DailyRate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BaseAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    OvertimeAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Allowances = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Deductions = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Net = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ReviewedBy = table.Column<int>(type: "int", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReviewNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LineCorrection", x => x.Id);
                    table.CheckConstraint("CK_LineCorrection_Amounts", "[OvertimeHours] >= 0 AND [OvertimeHours] <= 12 AND [DailyRate] > 0 AND [Allowances] >= 0 AND [Deductions] >= 0 AND [Net] >= 0");
                    table.CheckConstraint("CK_LineCorrection_Days", "[Days] IN (0.5, 1)");
                    table.CheckConstraint("CK_LineCorrection_Net", "[Net] = [BaseAmount] + [OvertimeAmount] + [Allowances] - [Deductions]");
                    table.CheckConstraint("CK_LineCorrection_Review", "([Status] = 'Pending' AND [ReviewedBy] IS NULL AND [ReviewedAt] IS NULL) OR ([Status] <> 'Pending' AND [ReviewedBy] IS NOT NULL AND [ReviewedAt] IS NOT NULL)");
                    table.CheckConstraint("CK_LineCorrection_Status", "[Status] IN ('Pending', 'Approved', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_LineCorrection_AttendanceLine_LineId",
                        column: x => x.LineId,
                        principalSchema: "workforce",
                        principalTable: "AttendanceLine",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SheetAlert",
                schema: "workforce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SheetId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    RecipientUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SheetAlert", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SheetAlert_DailySheet_SheetId",
                        column: x => x.SheetId,
                        principalSchema: "workforce",
                        principalTable: "DailySheet",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "WorkerAlert",
                schema: "workforce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WorkerId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: true),
                    RecipientUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerAlert", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkerAlert_Worker_WorkerId",
                        column: x => x.WorkerId,
                        principalSchema: "workforce",
                        principalTable: "Worker",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "WorkerRate",
                schema: "workforce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WorkerId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: true),
                    DailyRate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerRate", x => x.Id);
                    table.CheckConstraint("CK_WorkerRate_DailyRate", "[DailyRate] > 0");
                    table.ForeignKey(
                        name: "FK_WorkerRate_Worker_WorkerId",
                        column: x => x.WorkerId,
                        principalSchema: "workforce",
                        principalTable: "Worker",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CorrectionAlert",
                schema: "workforce",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CorrectionId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    RecipientUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorrectionAlert", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CorrectionAlert_LineCorrection_CorrectionId",
                        column: x => x.CorrectionId,
                        principalSchema: "workforce",
                        principalTable: "LineCorrection",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Worker_PhoneKey",
                schema: "workforce",
                table: "Worker",
                column: "PhoneKey",
                filter: "[PhoneKey] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AttendanceLine_RateOverride",
                schema: "workforce",
                table: "AttendanceLine",
                sql: "([RateOverride] IS NULL AND [RateOverrideReason] IS NULL) OR ([RateOverride] > 0 AND [RateOverrideReason] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "UX_CorrectionAlert_Correction_Recipient",
                schema: "workforce",
                table: "CorrectionAlert",
                columns: new[] { "CorrectionId", "RecipientUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LineCorrection_Project_Status",
                schema: "workforce",
                table: "LineCorrection",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_LineCorrection_Line_Pending",
                schema: "workforce",
                table: "LineCorrection",
                column: "LineId",
                unique: true,
                filter: "[Status] = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_SheetAlert_Project_CreatedAt",
                schema: "workforce",
                table: "SheetAlert",
                columns: new[] { "ProjectId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SheetAlert_Sheet_Recipient",
                schema: "workforce",
                table: "SheetAlert",
                columns: new[] { "SheetId", "RecipientUserId" });

            migrationBuilder.CreateIndex(
                name: "UX_WorkerAlert_Worker_Recipient",
                schema: "workforce",
                table: "WorkerAlert",
                columns: new[] { "WorkerId", "RecipientUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkerRate_Worker_Project_From",
                schema: "workforce",
                table: "WorkerRate",
                columns: new[] { "WorkerId", "ProjectId", "EffectiveFrom" });

            // The history starts with the rates in force today, so no past day changes.
            migrationBuilder.Sql("""
                EXEC(N'INSERT INTO [workforce].[WorkerRate] ([WorkerId], [ProjectId], [DailyRate], [EffectiveFrom], [Reason], [CreatedAt], [CreatedBy])
                SELECT [Id], NULL, [DailyRate], ''2000-01-01'', N''Rate before the history'', [CreatedAt], [CreatedBy]
                FROM [workforce].[Worker] WHERE [DailyRate] IS NOT NULL;
                INSERT INTO [workforce].[WorkerRate] ([WorkerId], [ProjectId], [DailyRate], [EffectiveFrom], [Reason], [CreatedAt], [CreatedBy])
                SELECT w.[Id], NULL, t.[DefaultDailyRate], ''2000-01-01'', N''Trade default before the history'', w.[CreatedAt], w.[CreatedBy]
                FROM [workforce].[Worker] w JOIN [workforce].[Trade] t ON t.[Id] = w.[TradeId] WHERE w.[DailyRate] IS NULL;
                INSERT INTO [workforce].[WorkerRate] ([WorkerId], [ProjectId], [DailyRate], [EffectiveFrom], [Reason], [CreatedAt], [CreatedBy])
                SELECT [WorkerId], [ProjectId], [DailyRate], [StartDate], N''Project rate before the history'', [AssignedAt], [AssignedBy]
                FROM [workforce].[WorkerAssignment] WHERE [DailyRate] IS NOT NULL;')
                """);

            // The phone key of existing workers: digits only, +20 / 0020 written as the national 0 (PhoneKeys.Of).
            migrationBuilder.Sql("""
                EXEC(N'UPDATE w SET [PhoneKey] = LEFT(CASE
                        WHEN d.Digits LIKE ''0020%'' THEN ''0'' + SUBSTRING(d.Digits, 5, 40)
                        WHEN d.Digits LIKE ''20%'' AND LEN(d.Digits) = 12 THEN ''0'' + SUBSTRING(d.Digits, 3, 40)
                        ELSE d.Digits END, 20)
                FROM [workforce].[Worker] w
                CROSS APPLY (SELECT REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(w.[Phone], N'' '', N''''), N''-'', N''''), N''+'', N''''), N''('', N''''), N'')'', N''''), N''.'', N'''') AS Digits) d
                WHERE w.[Phone] IS NOT NULL AND d.Digits <> N'''' AND d.Digits NOT LIKE N''%[^0-9]%'';')
                """);

            // Projects and users are other modules' tables: these keys are added by hand.
            migrationBuilder.AddForeignKey(
                name: WorkerRateConfiguration.ProjectForeignKey,
                schema: "workforce",
                table: "WorkerRate",
                column: "ProjectId",
                principalSchema: "projects",
                principalTable: "Project",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            foreach (var (table, key) in new[]
                     {
                         ("WorkerAlert", WorkerAlertConfiguration.RecipientForeignKey),
                         ("SheetAlert", SheetAlertConfiguration.RecipientForeignKey),
                         ("CorrectionAlert", CorrectionAlertConfiguration.RecipientForeignKey),
                     })
            {
                migrationBuilder.AddForeignKey(
                    name: key,
                    schema: "workforce",
                    table: table,
                    column: "RecipientUserId",
                    principalSchema: "access",
                    principalTable: "User",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.NoAction);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: WorkerRateConfiguration.ProjectForeignKey, schema: "workforce", table: "WorkerRate");
            migrationBuilder.DropForeignKey(name: WorkerAlertConfiguration.RecipientForeignKey, schema: "workforce", table: "WorkerAlert");
            migrationBuilder.DropForeignKey(name: SheetAlertConfiguration.RecipientForeignKey, schema: "workforce", table: "SheetAlert");
            migrationBuilder.DropForeignKey(name: CorrectionAlertConfiguration.RecipientForeignKey, schema: "workforce", table: "CorrectionAlert");

            migrationBuilder.DropTable(
                name: "CorrectionAlert",
                schema: "workforce");

            migrationBuilder.DropTable(
                name: "SheetAlert",
                schema: "workforce");

            migrationBuilder.DropTable(
                name: "WorkerAlert",
                schema: "workforce");

            migrationBuilder.DropTable(
                name: "WorkerRate",
                schema: "workforce");

            migrationBuilder.DropTable(
                name: "LineCorrection",
                schema: "workforce");

            migrationBuilder.DropIndex(
                name: "IX_Worker_PhoneKey",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AttendanceLine_RateOverride",
                schema: "workforce",
                table: "AttendanceLine");

            migrationBuilder.DropColumn(
                name: "PhoneKey",
                schema: "workforce",
                table: "Worker");

            migrationBuilder.DropColumn(
                name: "RateOverride",
                schema: "workforce",
                table: "AttendanceLine");

            migrationBuilder.DropColumn(
                name: "RateOverrideReason",
                schema: "workforce",
                table: "AttendanceLine");
        }
    }
}
