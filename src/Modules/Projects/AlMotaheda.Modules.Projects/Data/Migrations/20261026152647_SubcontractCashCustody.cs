using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    /// <remarks>Down fails while a Payment entry exists (cash paid to a subcontractor from a custody).</remarks>
    internal partial class SubcontractCashCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyEntry_Kind",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyEntry_Pending",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyEntry_Kind",
                schema: "projects",
                table: "CustodyEntry",
                sql: "[Kind] IN ('Funding', 'Return', 'Payroll', 'AdjustmentIn', 'AdjustmentOut', 'Payment')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyEntry_Pending",
                schema: "projects",
                table: "CustodyEntry",
                sql: "[Status] = 'Posted' OR [Kind] IN ('Payroll', 'Payment')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyEntry_Kind",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyEntry_Pending",
                schema: "projects",
                table: "CustodyEntry");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyEntry_Kind",
                schema: "projects",
                table: "CustodyEntry",
                sql: "[Kind] IN ('Funding', 'Return', 'Payroll', 'AdjustmentIn', 'AdjustmentOut')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyEntry_Pending",
                schema: "projects",
                table: "CustodyEntry",
                sql: "[Status] = 'Posted' OR [Kind] = 'Payroll'");
        }
    }
}
