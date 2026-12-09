using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Finance.Data.Migrations
{
    /// <summary>
    /// S14: one custody per person. A unique index keeps it to one Employee or Executive custody per holder, then every
    /// active user without a custody of their own (Executive, accountant or Employee) gets one: an Executive's
    /// Executive custody, anyone else's Employee custody, empty. Nothing existing changes: no balance, no movement,
    /// no account is closed or merged. Treasury deposits gain their evidence and the balance before and after.
    /// </summary>
    internal partial class CompanyEmployeeCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "BalanceAfter",
                schema: "finance",
                table: "TreasuryDeposit",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BalanceBefore",
                schema: "finance",
                table: "TreasuryDeposit",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EvidenceDocumentId",
                schema: "finance",
                table: "TreasuryDeposit",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EvidenceReference",
                schema: "finance",
                table: "TreasuryDeposit",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_CustodyAccount_Person",
                schema: "finance",
                table: "CustodyAccount",
                column: "HolderUserId",
                unique: true,
                filter: "[Status] = 'Active' AND [Kind] IN ('Employee', 'Executive')");

            migrationBuilder.Sql(OpenMissingPersonCustody);
        }

        /// <summary>Idempotent: a second run finds everyone already holding one and inserts nothing.</summary>
        internal const string OpenMissingPersonCustody = """
            INSERT INTO [finance].[CustodyAccount] ([Kind], [HolderUserId], [ReferenceId], [ParentAccountId], [NameAr], [NameEn], [Status], [Notes], [OpenedAt], [OpenedBy])
            SELECT CASE WHEN r.[Code] = 'executive' THEN 'Executive' ELSE 'Employee' END,
                   u.[Id], NULL, NULL,
                   CASE WHEN r.[Code] = 'executive' THEN CONCAT(N'عهدة المدير التنفيذي – ', u.[NameAr]) ELSE CONCAT(N'عهدة ', u.[NameAr]) END,
                   CASE WHEN r.[Code] = 'executive' THEN CONCAT(N'Executive custody – ', u.[NameEn]) ELSE CONCAT(u.[NameEn], N' custody') END,
                   'Active', N'Opened for the employee: one custody per person (S14).', SYSUTCDATETIME(), u.[Id]
            FROM [access].[User] u
            JOIN [access].[Role] r ON r.[Id] = u.[RoleId]
            WHERE u.[Status] = 'Active'
              AND NOT EXISTS (SELECT 1 FROM [finance].[CustodyAccount] a
                              WHERE a.[HolderUserId] = u.[Id] AND a.[Status] = 'Active' AND a.[Kind] IN ('Executive', 'Accountant', 'Employee'));
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The custodies opened by Up stay: they may hold money by now, and accounts are closed, never deleted.
            migrationBuilder.DropIndex(
                name: "UX_CustodyAccount_Person",
                schema: "finance",
                table: "CustodyAccount");

            migrationBuilder.DropColumn(
                name: "BalanceAfter",
                schema: "finance",
                table: "TreasuryDeposit");

            migrationBuilder.DropColumn(
                name: "BalanceBefore",
                schema: "finance",
                table: "TreasuryDeposit");

            migrationBuilder.DropColumn(
                name: "EvidenceDocumentId",
                schema: "finance",
                table: "TreasuryDeposit");

            migrationBuilder.DropColumn(
                name: "EvidenceReference",
                schema: "finance",
                table: "TreasuryDeposit");
        }
    }
}
