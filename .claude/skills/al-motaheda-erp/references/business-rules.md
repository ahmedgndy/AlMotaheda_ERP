# Money and workforce rules (load for financial, custody, price, payroll or workforce work)

**What the labels mean.** The labels below were checked on **2026-10-26** against `origin/main` and the unmerged
branches.
- VERIFIED IMPLEMENTED: found in code.
- VERIFIED PARTIAL: some of it is in code.
- REQUESTED/PLANNED: the owner asked for it, but no code exists.
- UNKNOWN: not checked or not found.

Before relying on a label, check it again with `git grep -l <symbol> origin/main -- src`. Labels go stale.

The design docs are the source of truth. Read the one for the area before changing it:
- `docs/project-workspace/00-overview.md` §3: the four money facts that are never mixed, approval, payment
  channel, visibility.
- `08-cost-management.md`, `09-project-financial-workspace.md`, `10-price-control.md`, `12-treasury-custody.md`.
- `docs/modernization/07-finance-design.md`: payment requests and the Executive's decision.
- `07-decisions.md`: the owner's decisions (T1–T10 and others) and open questions.

| Rule | Status | Where |
|---|---|---|
| Central Price Control is **company-wide**. There is one price list (`PriceItem` and insert-only `PriceRange`), not one per project. The backend check decides; Flutter's offline catalog snapshot only gives a provisional label | VERIFIED IMPLEMENTED | Projects `IPriceControl`, `PriceCheck`, `PriceException`; doc 10 |
| A record above its range opens one `PriceException`. Until the Executive decides it, nobody approves or pays the record. The policy is set by `Projects:PriceCheckPolicy` = `ExecutiveApproval` / `Warn` / `Block` | VERIFIED IMPLEMENTED | doc 10; README "Deployment notes" |
| Price comparisons are per unit, never on totals. A record keeps the comparison it was made with, and later ranges don't rewrite it | VERIFIED IMPLEMENTED | doc 08/10 |
| A record becomes a cost only once **someone else** approves it. Reviewers can't approve their own records | VERIFIED IMPLEMENTED | doc 00 §3.2, doc 10 |
| Treasury (bank and cash), custody accounts and transfers, payroll batches: Finance holds the registry, and Projects, Fleet and Office keep their own custody ledgers behind `ICustodyLedgerSource` | VERIFIED IMPLEMENTED | Finance `Features/{Treasury,Custody,Payroll,Ledger}`; doc 12 |
| Ledger and custody movements are append-only. A reversal writes opposite movements that point at the originals. Status runs Pending → Posted / Released | VERIFIED IMPLEMENTED | doc 12 §2–3 |
| A payment out of a cash custody that exceeds its balance follows `Projects:CustodyBalanceCheck` (`Warn` is the default, or `Block`). Closing a period follows `Finance:CustodyPeriodCarryForward` | VERIFIED IMPLEMENTED | README "Deployment notes" |
| Office petty cash (عهدة المكتب): custodies, camera-receipt expenses, funding, repairs, cash counts. It is registered as a Finance custody source | VERIFIED IMPLEMENTED | Office module, `Integration/OfficeCustodyLedgerSource.cs` |
| Supplier, subcontractor and worker payments go through Finance payment requests that the Executive decides | VERIFIED IMPLEMENTED | `IPaymentRequests`, `IPaymentSource`; modernization doc 07 |
| Workforce: workers, daily labor sheets (`AttendanceLine`, one per worker per shift), allocation to items, weekly settlements, worker payments, a worker ledger | VERIFIED IMPLEMENTED | Workforce `Features/{Sheets,Assignments,Settlements,Payments,Ledger}`; doc 03/09 |
| Worker payables with **partial** payments (several payments against one balance) | UNKNOWN | Read Workforce `Features/Payments` and `Ledger` before assuming either way |
| Project **handovers** that move open balances or records to another manager or engineer while keeping history | UNKNOWN (no feature found; only a "hand-over note" reference on custody receipts) | Treat as REQUESTED/PLANNED until the owner confirms the scope |

## Rules for any money change
- Never edit or delete posted money, ledger or audit rows. Add reversing or adjusting entries that carry a reason
  and an actor.
- Keep the stored comparison and status history. Reports must reproduce what was decided at the time.
- Check permissions and project scope on the server, and check the `F` (see money) permission before returning
  any amount. Hiding a control in Flutter doesn't count as a check.
- Make writes idempotent with `IdempotencyKey` and unique indexes. Concurrency uses row versions, and a conflict
  returns 409 `concurrency_conflict`.
- Do arithmetic in pure static classes with real-number tests that check every total. Use `decimal`, never
  `double`.
- A new money path needs a Database test (`[DatabaseFact]`) and, if it crosses modules, a chain test in
  `tests/AlMotaheda.Integration.Tests`. This is where the coverage is thinnest: HR, Procurement and Finance
  (`13-architecture-audit.md` §1).
