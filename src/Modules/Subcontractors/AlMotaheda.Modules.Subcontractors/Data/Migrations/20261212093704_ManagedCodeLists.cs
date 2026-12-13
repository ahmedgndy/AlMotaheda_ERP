using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Subcontractors.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ManagedCodeLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ManpowerSheet_WorkType",
                schema: "sub",
                table: "ManpowerSheet");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContractItem_Unit",
                schema: "sub",
                table: "ContractItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContractItem_WorkType",
                schema: "sub",
                table: "ContractItem");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_ManpowerSheet_WorkType",
                schema: "sub",
                table: "ManpowerSheet",
                sql: "[WorkType] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContractItem_Unit",
                schema: "sub",
                table: "ContractItem",
                sql: "[Unit] IN ('Bag', 'Ton', 'M3', 'M2', 'M', 'Piece', 'Trip', 'Roll', 'Lot', 'Job', 'Day', 'Visit', 'Brick', 'Liter', 'Kg', 'Other', 'Carton', 'Bucket')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContractItem_WorkType",
                schema: "sub",
                table: "ContractItem",
                sql: "[WorkType] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");
        }
    }
}
