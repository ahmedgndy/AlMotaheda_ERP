using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <summary>
    /// A vehicle custody entry's source is unique per vehicle, not fleet-wide: a Finance transfer between two vehicles
    /// writes a return in one and a funding in the other, both naming the transfer, and receiving it failed on the old
    /// index (a 500). Same rows, a narrower key; Down fails once such a pair exists.
    /// </summary>
    internal partial class VehicleCustodyEntrySourcePerVehicle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_VehicleCustodyEntry_Source",
                schema: "fleet",
                table: "VehicleCustodyEntry");

            migrationBuilder.CreateIndex(
                name: "UX_VehicleCustodyEntry_Source",
                schema: "fleet",
                table: "VehicleCustodyEntry",
                columns: new[] { "VehicleId", "SourceType", "SourceId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_VehicleCustodyEntry_Source",
                schema: "fleet",
                table: "VehicleCustodyEntry");

            migrationBuilder.CreateIndex(
                name: "UX_VehicleCustodyEntry_Source",
                schema: "fleet",
                table: "VehicleCustodyEntry",
                columns: new[] { "SourceType", "SourceId" },
                unique: true);
        }
    }
}
