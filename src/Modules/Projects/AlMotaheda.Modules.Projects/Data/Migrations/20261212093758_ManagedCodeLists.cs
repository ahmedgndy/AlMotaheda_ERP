using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ManagedCodeLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectItem_Category",
                schema: "projects",
                table: "ProjectItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectItem_Unit",
                schema: "projects",
                table: "ProjectItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectExpense_Unit",
                schema: "projects",
                table: "ProjectExpense");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportMaterial_Unit",
                schema: "projects",
                table: "DailyReportMaterial");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportLine_Unit",
                schema: "projects",
                table: "DailyReportLine");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportLine_WorkType",
                schema: "projects",
                table: "DailyReportLine");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CatalogItem_Unit",
                schema: "projects",
                table: "CatalogItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BudgetLine_Unit",
                schema: "projects",
                table: "BudgetLine");

            migrationBuilder.CreateTable(
                name: "WorkCategory",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkCategory", x => x.Id);
                });

            migrationBuilder.InsertData(
                schema: "projects",
                table: "WorkCategory",
                columns: new[] { "Id", "Code", "IsActive", "NameAr", "NameEn", "SortOrder", "UpdatedAt", "UpdatedBy" },
                values: new object[,]
                {
                    { 1, "Concrete", true, "خرسانة", "Concrete", 1, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 2, "SteelFixing", true, "حدادة مسلح", "Steel fixing", 2, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 3, "Formwork", true, "نجارة مسلح", "Formwork", 3, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 4, "Brickwork", true, "مباني", "Brickwork", 4, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 5, "Plastering", true, "محارة", "Plastering", 5, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 6, "Tiling", true, "بلاط وسيراميك", "Tiling", 6, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 7, "Painting", true, "دهانات", "Painting", 7, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 8, "Excavation", true, "حفر", "Excavation", 8, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 9, "Waterproofing", true, "عزل", "Waterproofing", 9, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 10, "Piling", true, "خوازيق", "Piling", 10, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 11, "Mep", true, "كهروميكانيك", "MEP", 11, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 12, "Guarding", true, "حراسة", "Guarding", 12, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 13, "EquipmentOperation", true, "تشغيل معدات", "Equipment operation", 13, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { 14, "General", true, "أعمال عامة", "General works", 14, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null }
                });

            migrationBuilder.CreateIndex(
                name: "UX_WorkCategory_Code",
                schema: "projects",
                table: "WorkCategory",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkCategory",
                schema: "projects");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectItem_Category",
                schema: "projects",
                table: "ProjectItem",
                sql: "[Category] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectItem_Unit",
                schema: "projects",
                table: "ProjectItem",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectExpense_Unit",
                schema: "projects",
                table: "ProjectExpense",
                sql: "[Unit] IS NULL OR [Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailyReportMaterial_Unit",
                schema: "projects",
                table: "DailyReportMaterial",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailyReportLine_Unit",
                schema: "projects",
                table: "DailyReportLine",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailyReportLine_WorkType",
                schema: "projects",
                table: "DailyReportLine",
                sql: "[WorkType] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CatalogItem_Unit",
                schema: "projects",
                table: "CatalogItem",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BudgetLine_Unit",
                schema: "projects",
                table: "BudgetLine",
                sql: "[Unit] IS NULL OR [Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");
        }
    }
}
