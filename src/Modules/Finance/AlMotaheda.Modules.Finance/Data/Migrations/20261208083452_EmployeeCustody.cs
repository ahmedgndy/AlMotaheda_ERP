using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Finance.Data.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// S13: custody belongs to the employee. Allows kind Employee, then gives every holder of an engineer's project
    /// custody one custody of their own: the oldest becomes their Employee (or Executive) custody, keeping its number
    /// and history; the others are closed as merged, and their open transfers and child accounts move to it. The
    /// Executive's Finance movements (S12) are carried to the person ledger. No money line is changed or deleted, so
    /// each person's balance is the sum of their old project balances. Safe to run twice.
    /// </summary>
    internal partial class EmployeeCustody : Migration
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
                sql: "[Kind] IN ('Accountant', 'PayrollBatch', 'EngineerProject', 'Vehicle', 'Office', 'Executive', 'Employee')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount",
                sql: "([Kind] IN ('Accountant', 'Executive', 'Employee') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NULL) OR ([Kind] IN ('EngineerProject', 'PayrollBatch', 'Office') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NOT NULL) OR ([Kind] = 'Vehicle' AND [HolderUserId] IS NULL AND [ReferenceId] IS NOT NULL)");

            migrationBuilder.Sql(MergeSql);
        }

        /// <summary>One batch; every step only touches rows that still need it, so a second run changes nothing.</summary>
        internal const string MergeSql = """
            DECLARE @now datetime2 = SYSUTCDATETIME();
            DECLARE @merge TABLE (Id int PRIMARY KEY, HolderUserId int NOT NULL, KeepId int NULL);

            -- Every holder's active project custodies.
            INSERT INTO @merge (Id, HolderUserId)
            SELECT Id, HolderUserId FROM finance.CustodyAccount
            WHERE Kind = 'EngineerProject' AND Status = 'Active' AND HolderUserId IS NOT NULL;

            -- A holder who already has their own custody keeps it.
            UPDATE m SET KeepId = own.Id
            FROM @merge m
            CROSS APPLY (SELECT TOP 1 a.Id FROM finance.CustodyAccount a
                         WHERE a.HolderUserId = m.HolderUserId AND a.Status = 'Active' AND a.Kind IN ('Employee', 'Executive') ORDER BY a.Id) own;

            -- Anyone else: the oldest project custody becomes their own custody (Executive for an Executive).
            UPDATE a SET
                Kind = CASE WHEN r.Code = 'executive' THEN 'Executive' ELSE 'Employee' END,
                ReferenceId = NULL,
                NameAr = LEFT(CASE WHEN r.Code = 'executive' THEN N'عهدة المدير التنفيذي – ' ELSE N'عهدة ' END + COALESCE(u.NameAr, a.NameAr), 200),
                NameEn = LEFT(CASE WHEN r.Code = 'executive' THEN N'Executive custody – ' + COALESCE(u.NameEn, a.NameEn) ELSE COALESCE(u.NameEn, a.NameEn) + N' custody' END, 200)
            FROM finance.CustodyAccount a
            JOIN (SELECT HolderUserId, MIN(Id) AS FirstId FROM @merge WHERE KeepId IS NULL GROUP BY HolderUserId) f ON f.FirstId = a.Id
            LEFT JOIN access.[User] u ON u.Id = a.HolderUserId
            LEFT JOIN access.Role r ON r.Id = u.RoleId;

            UPDATE m SET KeepId = f.FirstId
            FROM @merge m JOIN (SELECT HolderUserId, MIN(Id) AS FirstId FROM @merge WHERE KeepId IS NULL GROUP BY HolderUserId) f ON f.HolderUserId = m.HolderUserId
            WHERE m.KeepId IS NULL;

            -- Open transfers and child accounts of the merged custodies move to the person's custody.
            UPDATE t SET SourceAccountId = m.KeepId FROM finance.CustodyTransfer t JOIN @merge m ON m.Id = t.SourceAccountId
            WHERE m.Id <> m.KeepId AND t.Status IN ('Requested', 'Approved', 'Disbursed');
            UPDATE t SET DestinationAccountId = m.KeepId FROM finance.CustodyTransfer t JOIN @merge m ON m.Id = t.DestinationAccountId
            WHERE m.Id <> m.KeepId AND t.Status IN ('Requested', 'Approved', 'Disbursed');
            UPDATE c SET ParentAccountId = m.KeepId FROM finance.CustodyAccount c JOIN @merge m ON m.Id = c.ParentAccountId
            WHERE m.Id <> m.KeepId AND c.Status = 'Active' AND c.Id <> m.KeepId;
            UPDATE k SET ParentAccountId = NULL FROM finance.CustodyAccount k WHERE k.ParentAccountId = k.Id;

            -- The other project custodies are closed as merged; their lines stay and count in the person's balance.
            UPDATE a SET Status = 'Closed', ClosedAt = @now, ClosedBy = a.OpenedBy,
                CloseReason = LEFT(N'Merged into ' + keep.Number + N' (S13: custody belongs to the employee)', 500)
            FROM finance.CustodyAccount a JOIN @merge m ON m.Id = a.Id JOIN finance.CustodyAccount keep ON keep.Id = m.KeepId
            WHERE m.Id <> m.KeepId;

            -- The Executive's posted Finance movements (S12) are carried to the person ledger once.
            INSERT INTO projects.CustodyEntry (ProjectId, HolderUserId, Kind, Amount, EntryDate, Method, Reference, Notes, Status, SourceType, SourceId, CreatedAt, CreatedBy)
            SELECT NULL, a.HolderUserId, CASE WHEN mv.Amount > 0 THEN 'Funding' ELSE 'Return' END, ABS(mv.Amount), mv.EntryDate, 'Cash',
                   LEFT(mv.Reference, 100), LEFT(mv.Reason, 500), 'Posted', LEFT(mv.SourceType, 30), mv.SourceId, mv.CreatedAt, mv.CreatedBy
            FROM finance.CustodyMovement mv JOIN finance.CustodyAccount a ON a.Id = mv.AccountId
            WHERE a.Kind = 'Executive' AND a.HolderUserId IS NOT NULL AND mv.Status = 'Posted' AND mv.Amount <> 0
              AND NOT EXISTS (SELECT 1 FROM projects.CustodyEntry e WHERE e.ProjectId IS NULL AND e.HolderUserId = a.HolderUserId
                              AND e.SourceType = LEFT(mv.SourceType, 30) AND e.SourceId = mv.SourceId);
            """;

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
                sql: "[Kind] IN ('Accountant', 'PayrollBatch', 'EngineerProject', 'Vehicle', 'Office', 'Executive')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustodyAccount_KindFields",
                schema: "finance",
                table: "CustodyAccount",
                sql: "([Kind] IN ('Accountant', 'Executive') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NULL) OR ([Kind] IN ('EngineerProject', 'PayrollBatch', 'Office') AND [HolderUserId] IS NOT NULL AND [ReferenceId] IS NOT NULL) OR ([Kind] = 'Vehicle' AND [HolderUserId] IS NULL AND [ReferenceId] IS NOT NULL)");
        }
    }
}
