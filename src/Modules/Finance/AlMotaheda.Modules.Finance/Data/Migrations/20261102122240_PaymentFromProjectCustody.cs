using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Finance.Data.Migrations
{
    /// <inheritdoc />
    internal partial class PaymentFromProjectCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FromProjectCustody",
                schema: "finance",
                table: "PaymentRequest",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentRequest_ProjectCustody",
                schema: "finance",
                table: "PaymentRequest",
                sql: "[FromProjectCustody] = 0 OR ([Method] = 'Cash' AND [ProjectId] IS NOT NULL AND [SourceCustodyAccountId] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentRequest_ProjectCustody",
                schema: "finance",
                table: "PaymentRequest");

            migrationBuilder.DropColumn(
                name: "FromProjectCustody",
                schema: "finance",
                table: "PaymentRequest");
        }
    }
}
