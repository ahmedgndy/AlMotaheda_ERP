using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EquipmentOwnerAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_EquipmentRentalAgreement_Active",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentRentalAgreement_RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropIndex(
                name: "UX_EquipmentAssignment_Open",
                schema: "fleet",
                table: "EquipmentAssignment");

            migrationBuilder.AddColumn<string>(
                name: "ChargeType",
                schema: "fleet",
                table: "EquipmentRentalChange",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "SupplierId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AlterColumn<string>(
                name: "RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(30)",
                oldUnicode: false,
                oldMaxLength: 30);

            migrationBuilder.AddColumn<string>(
                name: "CustomUnit",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FuelIncluded",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ParallelAllowed",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PricingMethod",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ParallelAllowed",
                schema: "fleet",
                table: "EquipmentAssignment",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DefaultPricingMethod",
                schema: "fleet",
                table: "Equipment",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DefaultRate",
                schema: "fleet",
                table: "Equipment",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                schema: "fleet",
                table: "Equipment",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FuelIncludedByDefault",
                schema: "fleet",
                table: "Equipment",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsGeneric",
                schema: "fleet",
                table: "Equipment",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "OwnerId",
                schema: "fleet",
                table: "Equipment",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EquipmentOwner",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, computedColumnSql: "CONCAT('EO-', REPLICATE('0', 6 - LEN([Id])), [Id])", stored: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ContactPerson = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Phone = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    LegacySupplierId = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentOwner", x => x.Id);
                });

            // Backfill (owner decision 1): each supplier already used as a lessor becomes one equipment owner, linked by
            // LegacySupplierId; supplier rows are untouched. Existing agreements and rented machines get their owner.
            // EXEC: the new columns are added earlier in this migration (the idempotent script compiles each batch whole).
            migrationBuilder.Sql(@"EXEC(N'
;WITH used AS (
    SELECT SupplierId, CreatedBy FROM [fleet].[EquipmentRentalAgreement] WHERE SupplierId IS NOT NULL
    UNION ALL SELECT SupplierId, CreatedBy FROM [fleet].[EquipmentRental]
    UNION ALL SELECT SupplierId, RequestedBy FROM [fleet].[EquipmentRequest] WHERE SupplierId IS NOT NULL
), firsts AS (
    SELECT SupplierId, MIN(CreatedBy) AS CreatedBy FROM used GROUP BY SupplierId
), named AS (
    SELECT f.SupplierId, f.CreatedBy, n.Name, ROW_NUMBER() OVER (PARTITION BY n.Name ORDER BY f.SupplierId) AS Dup
    FROM firsts f
    LEFT JOIN [projects].[Supplier] s ON s.Id = f.SupplierId
    CROSS APPLY (SELECT LEFT(COALESCE(CASE WHEN LEN(s.NameAr) > 0 THEN LTRIM(RTRIM(s.NameAr)) END, CASE WHEN LEN(s.NameEn) > 0 THEN LTRIM(RTRIM(s.NameEn)) END, CONCAT(N''Supplier '', f.SupplierId)), 180) AS Name) n
)
INSERT INTO [fleet].[EquipmentOwner] ([Name], [Notes], [IsActive], [LegacySupplierId], [CreatedAt], [CreatedBy])
SELECT CASE WHEN named.Dup = 1 AND NOT EXISTS (SELECT 1 FROM [fleet].[EquipmentOwner] o WHERE o.[Name] = named.Name)
            THEN named.Name ELSE CONCAT(named.Name, N'' ('', named.SupplierId, N'')'') END,
       N''Made from the supplier used as lessor before owners existed.'', 1, named.SupplierId, SYSUTCDATETIME(), named.CreatedBy
FROM named
WHERE NOT EXISTS (SELECT 1 FROM [fleet].[EquipmentOwner] o WHERE o.[LegacySupplierId] = named.SupplierId);

UPDATE a SET [OwnerId] = o.[Id]
FROM [fleet].[EquipmentRentalAgreement] a
JOIN [fleet].[EquipmentOwner] o ON o.[LegacySupplierId] = a.[SupplierId]
WHERE a.[OwnerId] = 0;

UPDATE e SET [OwnerId] = o.[Id]
FROM [fleet].[Equipment] e
CROSS APPLY (SELECT TOP (1) r.[SupplierId] FROM [fleet].[EquipmentRental] r WHERE r.[EquipmentId] = e.[Id]
             ORDER BY CASE WHEN r.[EndDate] IS NULL THEN 0 ELSE 1 END, r.[StartDate] DESC, r.[Id] DESC) t
JOIN [fleet].[EquipmentOwner] o ON o.[LegacySupplierId] = t.[SupplierId]
WHERE e.[Ownership] = ''Rented'' AND e.[OwnerId] IS NULL;

UPDATE e SET [OwnerId] = t.[OwnerId]
FROM [fleet].[Equipment] e
CROSS APPLY (SELECT TOP (1) a.[OwnerId] FROM [fleet].[EquipmentRentalAgreement] a WHERE a.[EquipmentId] = e.[Id] AND a.[OwnerId] <> 0
             ORDER BY a.[StartDate] DESC, a.[Id] DESC) t
WHERE e.[Ownership] = ''Rented'' AND e.[OwnerId] IS NULL;
')");

            migrationBuilder.CreateTable(
                name: "EquipmentDeduction",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AgreementId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    EquipmentId = table.Column<int>(type: "int", nullable: false),
                    OwnerId = table.Column<int>(type: "int", nullable: false),
                    DeductionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    OverAuthorized = table.Column<bool>(type: "bit", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RecordedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReversedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReversedBy = table.Column<int>(type: "int", nullable: true),
                    ReverseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentDeduction", x => x.Id);
                    table.CheckConstraint("CK_EquipmentDeduction_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_EquipmentDeduction_Review", "(([Status] = 'Recorded' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) OR ([Status] <> 'Recorded' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)) AND (([Status] = 'Reversed' AND [ReversedAt] IS NOT NULL AND [ReversedBy] IS NOT NULL AND [ReverseReason] IS NOT NULL) OR ([Status] <> 'Reversed' AND [ReversedAt] IS NULL AND [ReversedBy] IS NULL AND [ReverseReason] IS NULL))");
                    table.CheckConstraint("CK_EquipmentDeduction_Status", "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");
                    table.ForeignKey(
                        name: "FK_EquipmentDeduction_EquipmentOwner_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentOwner",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentDeduction_EquipmentRentalAgreement_AgreementId",
                        column: x => x.AgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentDeduction_Equipment_EquipmentId",
                        column: x => x.EquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EquipmentFuelRecord",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AgreementId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    EquipmentId = table.Column<int>(type: "int", nullable: false),
                    OwnerId = table.Column<int>(type: "int", nullable: false),
                    FuelDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Liters = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    PricePerLiter = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    SuppliedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PaidBy = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IncludedInRate = table.Column<bool>(type: "bit", nullable: false),
                    Posting = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    EquipmentCostId = table.Column<int>(type: "int", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RecordedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReversedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReversedBy = table.Column<int>(type: "int", nullable: true),
                    ReverseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentFuelRecord", x => x.Id);
                    table.CheckConstraint("CK_EquipmentFuelRecord_Money", "[Liters] > 0 AND ([PricePerLiter] IS NULL OR [PricePerLiter] > 0) AND (([PricePerLiter] IS NULL AND [Amount] IS NULL) OR ([PricePerLiter] IS NOT NULL AND [Amount] IS NOT NULL AND ABS([Amount] - ROUND([Liters] * [PricePerLiter], 2)) < 0.01)) AND (([IncludedInRate] = 1 AND [Posting] = 'ConsumptionOnly') OR ([IncludedInRate] = 0 AND [PaidBy] = 'Owner' AND [Posting] = 'OwnerStatement' AND [Amount] IS NOT NULL) OR ([IncludedInRate] = 0 AND [PaidBy] = 'Company' AND [Posting] = 'CompanyCost' AND [Amount] IS NOT NULL AND [EquipmentCostId] IS NOT NULL) OR ([IncludedInRate] = 0 AND [PaidBy] = 'Other' AND [Posting] = 'ConsumptionOnly')) AND ([EquipmentCostId] IS NULL OR [Posting] = 'CompanyCost')");
                    table.CheckConstraint("CK_EquipmentFuelRecord_PaidBy", "[PaidBy] IN ('Company', 'Owner', 'Other')");
                    table.CheckConstraint("CK_EquipmentFuelRecord_Posting", "[Posting] IN ('ConsumptionOnly', 'OwnerStatement', 'CompanyCost')");
                    table.CheckConstraint("CK_EquipmentFuelRecord_Review", "(([Status] = 'Recorded' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) OR ([Status] <> 'Recorded' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)) AND (([Status] = 'Reversed' AND [ReversedAt] IS NOT NULL AND [ReversedBy] IS NOT NULL AND [ReverseReason] IS NOT NULL) OR ([Status] <> 'Reversed' AND [ReversedAt] IS NULL AND [ReversedBy] IS NULL AND [ReverseReason] IS NULL))");
                    table.CheckConstraint("CK_EquipmentFuelRecord_Status", "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");
                    table.ForeignKey(
                        name: "FK_EquipmentFuelRecord_EquipmentCost_EquipmentCostId",
                        column: x => x.EquipmentCostId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentCost",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentFuelRecord_EquipmentOwner_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentOwner",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentFuelRecord_EquipmentRentalAgreement_AgreementId",
                        column: x => x.AgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentFuelRecord_Equipment_EquipmentId",
                        column: x => x.EquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EquipmentOwnerPayment",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OwnerId = table.Column<int>(type: "int", nullable: false),
                    PaymentRequestId = table.Column<int>(type: "int", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Method = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    RecordedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RequestedBy = table.Column<int>(type: "int", nullable: false),
                    ConfirmedBy = table.Column<int>(type: "int", nullable: false),
                    VoidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    VoidedBy = table.Column<int>(type: "int", nullable: true),
                    VoidReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentOwnerPayment", x => x.Id);
                    table.CheckConstraint("CK_EquipmentOwnerPayment_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_EquipmentOwnerPayment_Void", "([VoidedAt] IS NULL AND [VoidedBy] IS NULL AND [VoidReason] IS NULL) OR ([VoidedAt] IS NOT NULL AND [VoidedBy] IS NOT NULL AND [VoidReason] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_EquipmentOwnerPayment_EquipmentOwner_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentOwner",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EquipmentUsage",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AgreementId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    EquipmentId = table.Column<int>(type: "int", nullable: false),
                    OwnerId = table.Column<int>(type: "int", nullable: false),
                    WorkDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OperatorName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Method = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Hours = table.Column<int>(type: "int", nullable: true),
                    Minutes = table.Column<int>(type: "int", nullable: true),
                    MeterStart = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    MeterEnd = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Rate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IdempotencyKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RecordedBy = table.Column<int>(type: "int", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedBy = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReversedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ReversedBy = table.Column<int>(type: "int", nullable: true),
                    ReverseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentUsage", x => x.Id);
                    table.CheckConstraint("CK_EquipmentUsage_Measure", "[Rate] > 0 AND [Amount] > 0 AND (([Method] = 'Hour' AND [Quantity] IS NULL AND [Hours] IS NOT NULL AND [Minutes] IS NOT NULL AND [Hours] >= 0 AND [Minutes] BETWEEN 0 AND 59 AND [Hours] * 60 + [Minutes] > 0) OR ([Method] = 'Fixed' AND [Quantity] IS NULL AND [Hours] IS NULL AND [Minutes] IS NULL) OR ([Method] NOT IN ('Hour', 'Fixed') AND [Quantity] IS NOT NULL AND [Quantity] > 0 AND [Hours] IS NULL AND [Minutes] IS NULL))");
                    table.CheckConstraint("CK_EquipmentUsage_Meter", "[MeterStart] IS NULL OR [MeterEnd] IS NULL OR [MeterEnd] >= [MeterStart]");
                    table.CheckConstraint("CK_EquipmentUsage_Method", "[Method] IN ('Day', 'HalfDay', 'Hour', 'Trip', 'Fixed', 'Custom', 'Month')");
                    table.CheckConstraint("CK_EquipmentUsage_Review", "(([Status] = 'Recorded' AND [DecidedAt] IS NULL AND [DecidedBy] IS NULL) OR ([Status] <> 'Recorded' AND [DecidedAt] IS NOT NULL AND [DecidedBy] IS NOT NULL)) AND (([Status] = 'Reversed' AND [ReversedAt] IS NOT NULL AND [ReversedBy] IS NOT NULL AND [ReverseReason] IS NOT NULL) OR ([Status] <> 'Reversed' AND [ReversedAt] IS NULL AND [ReversedBy] IS NULL AND [ReverseReason] IS NULL))");
                    table.CheckConstraint("CK_EquipmentUsage_Status", "[Status] IN ('Recorded', 'Approved', 'Rejected', 'Reversed')");
                    table.ForeignKey(
                        name: "FK_EquipmentUsage_EquipmentOwner_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentOwner",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentUsage_EquipmentRentalAgreement_AgreementId",
                        column: x => x.AgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentUsage_Equipment_EquipmentId",
                        column: x => x.EquipmentId,
                        principalSchema: "fleet",
                        principalTable: "Equipment",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EquipmentOwnerPaymentAllocation",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PaymentId = table.Column<int>(type: "int", nullable: false),
                    AgreementId = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentOwnerPaymentAllocation", x => x.Id);
                    table.CheckConstraint("CK_EquipmentOwnerPaymentAllocation_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_EquipmentOwnerPaymentAllocation_EquipmentOwnerPayment_PaymentId",
                        column: x => x.PaymentId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentOwnerPayment",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EquipmentOwnerPaymentAllocation_EquipmentRentalAgreement_AgreementId",
                        column: x => x.AgreementId,
                        principalSchema: "fleet",
                        principalTable: "EquipmentRentalAgreement",
                        principalColumn: "Id");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentRentalChange_ChargeType",
                schema: "fleet",
                table: "EquipmentRentalChange",
                sql: "[ChargeType] IS NULL OR ([Kind] = 'Charge' AND [ChargeType] IN ('Transport', 'Mobilisation', 'Demobilisation', 'Damage', 'Other'))");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentRentalAgreement_OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalAgreement_Active",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "EquipmentId",
                unique: true,
                filter: "[Status] = 'Active' AND [ParallelAllowed] = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentRentalAgreement_CustomUnit",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                sql: "[CustomUnit] IS NULL OR [PricingMethod] = 'Custom'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentRentalAgreement_RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                sql: "([PricingMethod] IS NULL AND [RateBasis] IN ('Day', 'Month', 'Hour') AND [SupplierId] IS NOT NULL) OR ([PricingMethod] IN ('Day', 'HalfDay', 'Hour', 'Trip', 'Fixed', 'Custom', 'Month') AND [RateBasis] IS NULL AND [SupplierId] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentAssignment_Open",
                schema: "fleet",
                table: "EquipmentAssignment",
                column: "EquipmentId",
                unique: true,
                filter: "[EndDate] IS NULL AND [ParallelAllowed] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Equipment_OwnerId",
                schema: "fleet",
                table: "Equipment",
                column: "OwnerId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Equipment_DefaultPricing",
                schema: "fleet",
                table: "Equipment",
                sql: "([DefaultPricingMethod] IS NULL OR [DefaultPricingMethod] IN ('Day', 'HalfDay', 'Hour', 'Trip', 'Fixed', 'Custom', 'Month')) AND ([DefaultRate] IS NULL OR [DefaultRate] > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Equipment_Owner",
                schema: "fleet",
                table: "Equipment",
                sql: "[OwnerId] IS NULL OR [Ownership] = 'Rented'");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentDeduction_Agreement_Date",
                schema: "fleet",
                table: "EquipmentDeduction",
                columns: new[] { "AgreementId", "DeductionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentDeduction_EquipmentId",
                schema: "fleet",
                table: "EquipmentDeduction",
                column: "EquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentDeduction_Owner_Status",
                schema: "fleet",
                table: "EquipmentDeduction",
                columns: new[] { "OwnerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentDeduction_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentDeduction",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentFuelRecord_Agreement_Date",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                columns: new[] { "AgreementId", "FuelDate" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentFuelRecord_EquipmentId",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                column: "EquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentFuelRecord_Owner_Status",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                columns: new[] { "OwnerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentFuelRecord_Cost",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                column: "EquipmentCostId",
                unique: true,
                filter: "[EquipmentCostId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentFuelRecord_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentFuelRecord",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentOwner_LegacySupplierId",
                schema: "fleet",
                table: "EquipmentOwner",
                column: "LegacySupplierId",
                unique: true,
                filter: "[LegacySupplierId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentOwner_Name",
                schema: "fleet",
                table: "EquipmentOwner",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentOwnerPayment_Owner_PaidOn",
                schema: "fleet",
                table: "EquipmentOwnerPayment",
                columns: new[] { "OwnerId", "PaidOn" });

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentOwnerPayment_Request",
                schema: "fleet",
                table: "EquipmentOwnerPayment",
                column: "PaymentRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentOwnerPaymentAllocation_AgreementId",
                schema: "fleet",
                table: "EquipmentOwnerPaymentAllocation",
                column: "AgreementId");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentOwnerPaymentAllocation_Payment_Agreement",
                schema: "fleet",
                table: "EquipmentOwnerPaymentAllocation",
                columns: new[] { "PaymentId", "AgreementId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentUsage_Agreement_Date",
                schema: "fleet",
                table: "EquipmentUsage",
                columns: new[] { "AgreementId", "WorkDate" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentUsage_EquipmentId",
                schema: "fleet",
                table: "EquipmentUsage",
                column: "EquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentUsage_Owner_Status",
                schema: "fleet",
                table: "EquipmentUsage",
                columns: new[] { "OwnerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentUsage_Project_Status",
                schema: "fleet",
                table: "EquipmentUsage",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentUsage_IdempotencyKey",
                schema: "fleet",
                table: "EquipmentUsage",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Equipment_EquipmentOwner_OwnerId",
                schema: "fleet",
                table: "Equipment",
                column: "OwnerId",
                principalSchema: "fleet",
                principalTable: "EquipmentOwner",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_EquipmentRentalAgreement_EquipmentOwner_OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "OwnerId",
                principalSchema: "fleet",
                principalTable: "EquipmentOwner",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Equipment_EquipmentOwner_OwnerId",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropForeignKey(
                name: "FK_EquipmentRentalAgreement_EquipmentOwner_OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropTable(
                name: "EquipmentDeduction",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentFuelRecord",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentOwnerPaymentAllocation",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentUsage",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentOwnerPayment",
                schema: "fleet");

            migrationBuilder.DropTable(
                name: "EquipmentOwner",
                schema: "fleet");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentRentalChange_ChargeType",
                schema: "fleet",
                table: "EquipmentRentalChange");

            migrationBuilder.DropIndex(
                name: "IX_EquipmentRentalAgreement_OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropIndex(
                name: "UX_EquipmentRentalAgreement_Active",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentRentalAgreement_CustomUnit",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EquipmentRentalAgreement_RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropIndex(
                name: "UX_EquipmentAssignment_Open",
                schema: "fleet",
                table: "EquipmentAssignment");

            migrationBuilder.DropIndex(
                name: "IX_Equipment_OwnerId",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Equipment_DefaultPricing",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Equipment_Owner",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "ChargeType",
                schema: "fleet",
                table: "EquipmentRentalChange");

            migrationBuilder.DropColumn(
                name: "CustomUnit",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "FuelIncluded",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "ParallelAllowed",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "PricingMethod",
                schema: "fleet",
                table: "EquipmentRentalAgreement");

            migrationBuilder.DropColumn(
                name: "ParallelAllowed",
                schema: "fleet",
                table: "EquipmentAssignment");

            migrationBuilder.DropColumn(
                name: "DefaultPricingMethod",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "DefaultRate",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "Description",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "FuelIncludedByDefault",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "IsGeneric",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "fleet",
                table: "Equipment");

            migrationBuilder.AlterColumn<int>(
                name: "SupplierId",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "varchar(30)",
                oldUnicode: false,
                oldMaxLength: 30,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentRentalAgreement_Active",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                column: "EquipmentId",
                unique: true,
                filter: "[Status] = 'Active'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EquipmentRentalAgreement_RateBasis",
                schema: "fleet",
                table: "EquipmentRentalAgreement",
                sql: "[RateBasis] IN ('Day', 'Month', 'Hour')");

            migrationBuilder.CreateIndex(
                name: "UX_EquipmentAssignment_Open",
                schema: "fleet",
                table: "EquipmentAssignment",
                column: "EquipmentId",
                unique: true,
                filter: "[EndDate] IS NULL");
        }
    }
}
