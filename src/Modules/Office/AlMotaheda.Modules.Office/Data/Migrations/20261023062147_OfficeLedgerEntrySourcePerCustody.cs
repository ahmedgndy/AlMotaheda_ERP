using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Office.Data.Migrations
{
    /// <summary>
    /// An office ledger entry's source is unique per custody: a Finance transfer between two office custodies writes
    /// a return in one and a funding in the other, both naming the transfer, and receiving it failed on the old index
    /// (a 500). Same rows, a narrower key; Down fails once such a pair exists.
    /// </summary>
    internal partial class OfficeLedgerEntrySourcePerCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_OfficeLedgerEntry_Source",
                schema: "office",
                table: "OfficeLedgerEntry");

            migrationBuilder.CreateIndex(
                name: "UX_OfficeLedgerEntry_Source",
                schema: "office",
                table: "OfficeLedgerEntry",
                columns: new[] { "CustodyId", "SourceType", "SourceId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_OfficeLedgerEntry_Source",
                schema: "office",
                table: "OfficeLedgerEntry");

            migrationBuilder.CreateIndex(
                name: "UX_OfficeLedgerEntry_Source",
                schema: "office",
                table: "OfficeLedgerEntry",
                columns: new[] { "SourceType", "SourceId" },
                unique: true);
        }
    }
}
