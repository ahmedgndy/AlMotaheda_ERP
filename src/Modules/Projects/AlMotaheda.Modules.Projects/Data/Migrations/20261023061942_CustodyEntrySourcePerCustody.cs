using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <summary>
    /// A custody entry's source is unique per custody (project and holder), not company-wide: a transfer between two
    /// project custodies writes a return in one and a funding in the other, both naming the transfer, and receiving it
    /// failed on the old index (a 500 on <c>/api/custody-transfers/{id}/receive</c>). Same rows, a narrower key; Down
    /// fails once such a pair exists.
    /// </summary>
    internal partial class CustodyEntrySourcePerCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CustodyEntry_Source",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.CreateIndex(
                name: "UX_CustodyEntry_Source",
                schema: "projects",
                table: "CustodyEntry",
                columns: new[] { "ProjectId", "HolderUserId", "SourceType", "SourceId" },
                unique: true,
                filter: "[SourceType] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CustodyEntry_Source",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.CreateIndex(
                name: "UX_CustodyEntry_Source",
                schema: "projects",
                table: "CustodyEntry",
                columns: new[] { "SourceType", "SourceId" },
                unique: true,
                filter: "[SourceType] IS NOT NULL");
        }
    }
}
