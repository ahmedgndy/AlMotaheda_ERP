using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class CartonBucketAndSupplyPriceCases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectItem_Unit",
                schema: "projects",
                table: "ProjectItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectExpense_Unit",
                schema: "projects",
                table: "ProjectExpense");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportMaterial_Unit",
                schema: "projects",
                table: "DailyReportMaterial");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportLine_Unit",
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

            // Two more supply units (carton, bucket). Insert if missing: a unit with the same code or id may have been added by hand.
            foreach (var (id, code, nameAr) in new[] { (23, "Carton", "كرتونة"), (24, "Bucket", "جردل") })
            {
                migrationBuilder.Sql(
                    $"IF NOT EXISTS (SELECT 1 FROM [projects].[PriceUnit] WHERE [Id] = {id} OR [Code] = N'{code}') "
                    + "BEGIN SET IDENTITY_INSERT [projects].[PriceUnit] ON; "
                    + $"INSERT INTO [projects].[PriceUnit] ([Id], [Code], [IsActive], [NameAr], [NameEn], [SortOrder], [UpdatedAt], [UpdatedBy]) "
                    + $"VALUES ({id}, N'{code}', 1, N'{nameAr}', N'{code}', {id}, '2026-10-20T00:00:00', NULL); "
                    + "SET IDENTITY_INSERT [projects].[PriceUnit] OFF; END");
            }

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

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
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException",
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense', 'EquipmentCost', 'EquipmentRequest', 'WorkerRate', 'SupplyRequestLine')");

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectItem_Unit",
                schema: "projects",
                table: "ProjectItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectExpense_Unit",
                schema: "projects",
                table: "ProjectExpense");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportMaterial_Unit",
                schema: "projects",
                table: "DailyReportMaterial");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DailyReportLine_Unit",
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

            migrationBuilder.DeleteData(
                schema: "projects",
                table: "PriceUnit",
                keyColumn: "Id",
                keyValue: 23);

            migrationBuilder.DeleteData(
                schema: "projects",
                table: "PriceUnit",
                keyColumn: "Id",
                keyValue: 24);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplyAgreement_Unit",
                schema: "projects",
                table: "SupplyAgreement",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectItem_Unit",
                schema: "projects",
                table: "ProjectItem",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectExpense_Unit",
                schema: "projects",
                table: "ProjectExpense",
                sql: "[Unit] IS NULL OR [Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException",
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense', 'EquipmentCost', 'EquipmentRequest', 'WorkerRate')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailyReportMaterial_Unit",
                schema: "projects",
                table: "DailyReportMaterial",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DailyReportLine_Unit",
                schema: "projects",
                table: "DailyReportLine",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CatalogItem_Unit",
                schema: "projects",
                table: "CatalogItem",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BudgetLine_Unit",
                schema: "projects",
                table: "BudgetLine",
                sql: "[Unit] IS NULL OR [Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");
        }
    }
}
