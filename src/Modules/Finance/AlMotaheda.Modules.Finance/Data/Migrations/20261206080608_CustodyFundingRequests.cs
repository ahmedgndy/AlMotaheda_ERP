using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Finance.Data.Migrations
{
    /// <inheritdoc />
    internal partial class CustodyFundingRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsFundingRequest",
                schema: "finance",
                table: "CustodyTransfer",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "NeededBy",
                schema: "finance",
                table: "CustodyTransfer",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                schema: "finance",
                table: "CustodyTransfer",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyTransfer_Funding",
                schema: "finance",
                table: "CustodyTransfer",
                sql: "[IsFundingRequest] = 0 OR ([SourceKind] = 'Custody' AND [DestinationKind] = 'Custody' AND [Reason] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyTransfer_Funding",
                schema: "finance",
                table: "CustodyTransfer");

            migrationBuilder.DropColumn(
                name: "IsFundingRequest",
                schema: "finance",
                table: "CustodyTransfer");

            migrationBuilder.DropColumn(
                name: "NeededBy",
                schema: "finance",
                table: "CustodyTransfer");

            migrationBuilder.DropColumn(
                name: "Reason",
                schema: "finance",
                table: "CustodyTransfer");
        }
    }
}
