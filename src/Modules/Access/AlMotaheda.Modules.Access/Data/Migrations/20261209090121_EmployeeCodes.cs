using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Access.Data.Migrations
{
    /// <summary>
    /// S14: every sign-in account gets its permanent company code (<c>EMP-001</c>), computed from the id: existing users
    /// get theirs at once, unique by construction, and it never changes with a project, role or job.
    /// </summary>
    internal partial class EmployeeCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EmployeeCode",
                schema: "access",
                table: "User",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: false,
                computedColumnSql: "CONCAT('EMP-', REPLICATE('0', 3 - LEN([Id])), [Id])",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "UX_User_EmployeeCode",
                schema: "access",
                table: "User",
                column: "EmployeeCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_User_EmployeeCode",
                schema: "access",
                table: "User");

            migrationBuilder.DropColumn(
                name: "EmployeeCode",
                schema: "access",
                table: "User");
        }
    }
}
