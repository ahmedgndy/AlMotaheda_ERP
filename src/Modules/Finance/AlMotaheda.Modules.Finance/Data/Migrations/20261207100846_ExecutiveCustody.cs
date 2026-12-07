using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Finance.Data.Migrations
{
    /// <inheritdoc />
    internal partial class ExecutiveCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyAccount_Kind",
                schema: "finance",
                table: "CustodyAccount");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_Kind",
                schema: "finance",
                table: "CustodyAccount",
                sql: "[Kind] IN ('Accountant', 'PayrollBatch', 'EngineerProject', 'Vehicle', 'Office', 'Executive')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount",
                sql: "([Kind] IN ('Accountant', 'Executive') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NULL) OR ([Kind] IN ('EngineerProject', 'PayrollBatch', 'Office') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NOT NULL) OR ([Kind] = 'Vehicle' AND [HolderUserId] IS NULL AND [ReferenceId] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyAccount_Kind",
                schema: "finance",
                table: "CustodyAccount");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_Kind",
                schema: "finance",
                table: "CustodyAccount",
                sql: "[Kind] IN ('Accountant', 'PayrollBatch', 'EngineerProject', 'Vehicle', 'Office')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount",
                sql: "([Kind] = 'Accountant' AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NULL) OR ([Kind] IN ('EngineerProject', 'PayrollBatch', 'Office') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NOT NULL) OR ([Kind] = 'Vehicle' AND [HolderUserId] IS NULL AND [ReferenceId] IS NOT NULL)");
        }
    }
}
