using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <summary>
    /// S13: custody belongs to the employee. A custody line may have no project (a funding or a return of the person's
    /// own custody). SQL Server can't change the nullability of a column that an index or a foreign key uses, so both
    /// are dropped and recreated as they were. No row is changed.
    /// </summary>
    internal partial class PersonCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            DropDependents(migrationBuilder);
            migrationBuilder.AlterColumn<int>(
                name: "ProjectId",
                schema: "projects",
                table: "CustodyEntry",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");
            CreateDependents(migrationBuilder);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            DropDependents(migrationBuilder);
            migrationBuilder.AlterColumn<int>(
                name: "ProjectId",
                schema: "projects",
                table: "CustodyEntry",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
            CreateDependents(migrationBuilder);
        }

        private static void DropDependents(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_CustodyEntry_Project_ProjectId", schema: "projects", table: "CustodyEntry");
            migrationBuilder.DropIndex(name: "UX_CustodyEntry_Source", schema: "projects", table: "CustodyEntry");
            migrationBuilder.DropIndex(name: "IX_CustodyEntry_Project_Holder", schema: "projects", table: "CustodyEntry");
        }

        private static void CreateDependents(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_CustodyEntry_Project_Holder",
                schema: "projects",
                table: "CustodyEntry",
                columns: new[] { "ProjectId", "HolderUserId" });
            migrationBuilder.CreateIndex(
                name: "UX_CustodyEntry_Source",
                schema: "projects",
                table: "CustodyEntry",
                columns: new[] { "ProjectId", "HolderUserId", "SourceType", "SourceId" },
                unique: true,
                filter: "[SourceType] IS NOT NULL");
            migrationBuilder.AddForeignKey(
                name: "FK_CustodyEntry_Project_ProjectId",
                schema: "projects",
                table: "CustodyEntry",
                column: "ProjectId",
                principalSchema: "projects",
                principalTable: "Project",
                principalColumn: "Id");
        }
    }
}
