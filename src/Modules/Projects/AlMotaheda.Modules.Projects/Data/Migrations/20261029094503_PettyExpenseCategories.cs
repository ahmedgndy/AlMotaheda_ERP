using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class PettyExpenseCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectExpense_Category",
                schema: "projects",
                table: "ProjectExpense");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectExpense_Category",
                schema: "projects",
                table: "ProjectExpense",
                sql: "[Category] IS NULL OR [Category] IN ('FeesTransport', 'Lab', 'Survey', 'Consumables', 'PieceWork', 'Guards', 'Accommodation', 'PettyCash', 'Permits', 'Other', 'Meals', 'DrinkingWater', 'Hospitality')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ProjectExpense_Category",
                schema: "projects",
                table: "ProjectExpense");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProjectExpense_Category",
                schema: "projects",
                table: "ProjectExpense",
                sql: "[Category] IS NULL OR [Category] IN ('FeesTransport', 'Lab', 'Survey', 'Consumables', 'PieceWork', 'Guards', 'Accommodation', 'PettyCash', 'Permits', 'Other')");
        }
    }
}
