using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class MemberModuleScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProjectMember_UserId_Active",
                schema: "projects",
                table: "ProjectMember");

            migrationBuilder.AddColumn<bool>(
                name: "ModulesLimited",
                schema: "projects",
                table: "ProjectMember",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ScopeChangedAt",
                schema: "projects",
                table: "ProjectMember",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScopeChangedBy",
                schema: "projects",
                table: "ProjectMember",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProjectMemberScope",
                schema: "projects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    Permission = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CreatedBy = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectMemberScope", x => x.Id);
                    table.CheckConstraint("CK_ProjectMemberScope_Permission", "[Permission] LIKE '%_:[VCEAF]'");
                    table.ForeignKey(
                        name: "FK_ProjectMemberScope_ProjectMember_MemberId",
                        column: x => x.MemberId,
                        principalSchema: "projects",
                        principalTable: "ProjectMember",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMember_UserId_Active",
                schema: "projects",
                table: "ProjectMember",
                column: "UserId",
                filter: "[EndDate] IS NULL")
                .Annotation("SqlServer:Include", new[] { "ProjectId", "Responsibility", "ModulesLimited" });

            migrationBuilder.CreateIndex(
                name: "UX_ProjectMemberScope_Member_Permission",
                schema: "projects",
                table: "ProjectMemberScope",
                columns: new[] { "MemberId", "Permission" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectMemberScope",
                schema: "projects");

            migrationBuilder.DropIndex(
                name: "IX_ProjectMember_UserId_Active",
                schema: "projects",
                table: "ProjectMember");

            migrationBuilder.DropColumn(
                name: "ModulesLimited",
                schema: "projects",
                table: "ProjectMember");

            migrationBuilder.DropColumn(
                name: "ScopeChangedAt",
                schema: "projects",
                table: "ProjectMember");

            migrationBuilder.DropColumn(
                name: "ScopeChangedBy",
                schema: "projects",
                table: "ProjectMember");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMember_UserId_Active",
                schema: "projects",
                table: "ProjectMember",
                column: "UserId",
                filter: "[EndDate] IS NULL")
                .Annotation("SqlServer:Include", new[] { "ProjectId", "Responsibility" });
        }
    }
}
