using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Workforce.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ManagedWorkTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Trade_DefaultWorkType",
                schema: "workforce",
                table: "Trade");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AttendanceLine_WorkType",
                schema: "workforce",
                table: "AttendanceLine");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_Trade_DefaultWorkType",
                schema: "workforce",
                table: "Trade",
                sql: "[DefaultWorkType] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AttendanceLine_WorkType",
                schema: "workforce",
                table: "AttendanceLine",
                sql: "[WorkType] IN ('Concrete', 'SteelFixing', 'Formwork', 'Brickwork', 'Plastering', 'Tiling', 'Painting', 'Excavation', 'Waterproofing', 'Piling', 'Mep', 'Guarding', 'EquipmentOperation', 'General')");
        }
    }
}
