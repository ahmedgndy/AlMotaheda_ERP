using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Procurement.Data.Migrations
{
    /// <inheritdoc />
    internal partial class SupplyRequestsFundingInspection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RequisitionLine_Unit",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceiptLine_OrderLineId",
                schema: "proc",
                table: "GoodsReceiptLine");

            migrationBuilder.AddColumn<string>(
                name: "PriceCheck",
                schema: "proc",
                table: "RequisitionLine",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceExceptionId",
                schema: "proc",
                table: "RequisitionLine",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriceRangeId",
                schema: "proc",
                table: "RequisitionLine",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PriceVariancePercent",
                schema: "proc",
                table: "RequisitionLine",
                type: "decimal(9,2)",
                precision: 9,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ProposedUnitPrice",
                schema: "proc",
                table: "RequisitionLine",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReferenceMaxPrice",
                schema: "proc",
                table: "RequisitionLine",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReferenceMinPrice",
                schema: "proc",
                table: "RequisitionLine",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReferencePrice",
                schema: "proc",
                table: "RequisitionLine",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IdempotencyKey",
                schema: "proc",
                table: "Requisition",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                schema: "proc",
                table: "Requisition",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Purchase");

            migrationBuilder.AddColumn<int>(
                name: "SupplierId",
                schema: "proc",
                table: "Requisition",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FundingCustodyAccountId",
                schema: "proc",
                table: "PurchaseOrder",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FundingHolderUserId",
                schema: "proc",
                table: "PurchaseOrder",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FundingKind",
                schema: "proc",
                table: "PurchaseOrder",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FundingSetAt",
                schema: "proc",
                table: "PurchaseOrder",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FundingSetBy",
                schema: "proc",
                table: "PurchaseOrder",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AcceptedQuantity",
                schema: "proc",
                table: "GoodsReceiptLine",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IdempotencyKey",
                schema: "proc",
                table: "GoodsReceipt",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InspectedAt",
                schema: "proc",
                table: "GoodsReceipt",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InspectedBy",
                schema: "proc",
                table: "GoodsReceipt",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionNote",
                schema: "proc",
                table: "GoodsReceipt",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                schema: "proc",
                table: "GoodsReceipt",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                schema: "proc",
                table: "GoodsReceipt",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "PendingInspection");

            migrationBuilder.CreateTable(
                name: "PurchaseOrderFundingChange",
                schema: "proc",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    HolderUserId = table.Column<int>(type: "int", nullable: true),
                    CustodyAccountId = table.Column<int>(type: "int", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ChangedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ChangedBy = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseOrderFundingChange", x => x.Id);
                    table.CheckConstraint("CK_PurchaseOrderFundingChange_Kind", "[Kind] IN ('ProjectCustody', 'FinanceCustody', 'Treasury')");
                    table.ForeignKey(
                        name: "FK_PurchaseOrderFundingChange_PurchaseOrder_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "proc",
                        principalTable: "PurchaseOrder",
                        principalColumn: "Id");
                });

            // Receipts recorded before inspection existed counted as received in full: they become Accepted in full, inspected
            // by their recorder when recorded, so every figure built on them (invoices, committed cost) stays the same.
            // EXEC: the columns were added in this batch of the idempotent script.
            migrationBuilder.Sql("EXEC(N'UPDATE [proc].[GoodsReceipt] SET [Status] = ''Accepted'', [InspectedAt] = [CreatedAt], [InspectedBy] = [CreatedBy] WHERE [InspectedAt] IS NULL')");
            migrationBuilder.Sql("EXEC(N'UPDATE [proc].[GoodsReceiptLine] SET [AcceptedQuantity] = [Quantity] WHERE [AcceptedQuantity] IS NULL')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RequisitionLine_Unit",
                schema: "proc",
                table: "RequisitionLine",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.CreateIndex(
                name: "IX_Requisition_Supplier",
                schema: "proc",
                table: "Requisition",
                columns: new[] { "SupplierId", "Id" },
                filter: "[SupplierId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Requisition_IdempotencyKey",
                schema: "proc",
                table: "Requisition",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Requisition_Kind",
                schema: "proc",
                table: "Requisition",
                sql: "[Kind] IN ('Purchase', 'Supply')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Requisition_Supplier",
                schema: "proc",
                table: "Requisition",
                sql: "([Kind] = 'Supply' AND [SupplierId] IS NOT NULL) OR ([Kind] = 'Purchase' AND [SupplierId] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrder_Funding",
                schema: "proc",
                table: "PurchaseOrder",
                sql: "[FundingKind] IS NULL OR ([FundingKind] = 'ProjectCustody' AND [FundingHolderUserId] IS NOT NULL AND [FundingCustodyAccountId] IS NULL) OR ([FundingKind] = 'FinanceCustody' AND [FundingHolderUserId] IS NOT NULL AND [FundingCustodyAccountId] IS NOT NULL) OR ([FundingKind] = 'Treasury' AND [FundingHolderUserId] IS NULL AND [FundingCustodyAccountId] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLine_OrderLineId",
                schema: "proc",
                table: "GoodsReceiptLine",
                column: "OrderLineId")
                .Annotation("SqlServer:Include", new[] { "Quantity", "AcceptedQuantity" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceiptLine_Accepted",
                schema: "proc",
                table: "GoodsReceiptLine",
                sql: "[AcceptedQuantity] IS NULL OR ([AcceptedQuantity] >= 0 AND [AcceptedQuantity] <= [Quantity])");

            migrationBuilder.CreateIndex(
                name: "UX_GoodsReceipt_IdempotencyKey",
                schema: "proc",
                table: "GoodsReceipt",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipt_Inspected",
                schema: "proc",
                table: "GoodsReceipt",
                sql: "[Status] = 'PendingInspection' OR ([InspectedAt] IS NOT NULL AND [InspectedBy] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GoodsReceipt_Status",
                schema: "proc",
                table: "GoodsReceipt",
                sql: "[Status] IN ('PendingInspection', 'Accepted', 'PartiallyAccepted', 'Rejected')");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrderFundingChange_OrderId",
                schema: "proc",
                table: "PurchaseOrderFundingChange",
                column: "OrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PurchaseOrderFundingChange",
                schema: "proc");

            migrationBuilder.DropCheckConstraint(
                name: "CK_RequisitionLine_Unit",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropIndex(
                name: "IX_Requisition_Supplier",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropIndex(
                name: "UX_Requisition_IdempotencyKey",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Requisition_Kind",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Requisition_Supplier",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrder_Funding",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceiptLine_OrderLineId",
                schema: "proc",
                table: "GoodsReceiptLine");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceiptLine_Accepted",
                schema: "proc",
                table: "GoodsReceiptLine");

            migrationBuilder.DropIndex(
                name: "UX_GoodsReceipt_IdempotencyKey",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipt_Inspected",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GoodsReceipt_Status",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "PriceCheck",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "PriceExceptionId",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "PriceRangeId",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "PriceVariancePercent",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "ProposedUnitPrice",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "ReferenceMaxPrice",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "ReferenceMinPrice",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "ReferencePrice",
                schema: "proc",
                table: "RequisitionLine");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropColumn(
                name: "Kind",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropColumn(
                name: "SupplierId",
                schema: "proc",
                table: "Requisition");

            migrationBuilder.DropColumn(
                name: "FundingCustodyAccountId",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropColumn(
                name: "FundingHolderUserId",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropColumn(
                name: "FundingKind",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropColumn(
                name: "FundingSetAt",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropColumn(
                name: "FundingSetBy",
                schema: "proc",
                table: "PurchaseOrder");

            migrationBuilder.DropColumn(
                name: "AcceptedQuantity",
                schema: "proc",
                table: "GoodsReceiptLine");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "InspectedAt",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "InspectedBy",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "InspectionNote",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.DropColumn(
                name: "Status",
                schema: "proc",
                table: "GoodsReceipt");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RequisitionLine_Unit",
                schema: "proc",
                table: "RequisitionLine",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other')");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLine_OrderLineId",
                schema: "proc",
                table: "GoodsReceiptLine",
                column: "OrderLineId")
                .Annotation("SqlServer:Include", new[] { "Quantity" });
        }
    }
}
