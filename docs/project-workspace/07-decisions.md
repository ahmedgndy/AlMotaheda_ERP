# Decisions taken, open business questions, and what is not built

## 1. Decisions taken (with the reason)

| # | Decision | Why |
|---|---|---|
| G1 | The Project Domain Analysis decision D1 ("no money is stored in this version") is replaced for the workspace: cost records, budgets and payments are now stored. The `Project` table itself still has no money columns | The workspace requirement needs them. Budget is a versioned table, not a column |
| G2 | Only **approved** records are cost. The prototype also counts unreviewed supplies | The requirement says a requested expense is not an approved expense; the prototype's own labels say "reviewed and approved only" |
| G3 | The ERD's Finance spine (SourceDocument, Payable, PaymentRequest, bank attempts, ledger: 21 tables) is **not** built. Payments are recorded as facts next to the records they settle (`SupplierPayment`, `WorkerPayment`, `SubPayment`, each with an allocation table and real foreign keys) | The ERD lists six unconfirmed assumptions about exactly this area (payroll runs, cash or bank, retention, VAT, book of record). The interim tables keep the ERD's invariants (approved amounts never change, a payment is a separate row, allocations have foreign keys, outstanding is calculated, idempotency keys) and can be moved under Finance later |
| G4 | Recording a payment needs `payments` Create; voiding needs `payments` Approve. One rule for suppliers, workers and subcontractors | "Payments" is the permission module of Transaction Management. By default: Accountant and Executive record, only the Executive voids |
| G5 | Calculations run in pure classes over flat rows loaded per project, not in SQL aggregates | One rule shared by the table and the details; testable to the pound without a database. If a project grows very large, the next step is SQL aggregation for fully paid and unpaid rows, not a stored total |
| G6 | Supplies and site expenses are one table, `ProjectExpense`, replacing the ERD's `SiteExpense` | The ERD has no table for supplier deliveries; the prototype keeps both in one collection with one workflow |
| I1 | Project items have no automatic linking rules (the prototype's optional "auto link by material, trade or work type") | The requirement describes an explicit, authorized, saved link. A stored link can be audited; a rule evaluated at read time can't |
| I2 | A supplier record belongs to one item. Labor can be split across items | Same as the prototype |
| B1 | A budget is approved by an Executive only | No rule exists. Budget approval is a management decision; this is the narrowest safe default |
| B2 | The treasury's balances, opening balance, reserved and available figures and the Executive's deposits are shown to an Executive only (finance See money is not enough); others see the movements without the deposits (`12-treasury-custody.md` §3) | Owner bug report, issue 2 (2026-10-28): the Accountant could see how much the Executive holds. The role catalog is unchanged (no migration); the check is the Executive role, as for deposits and the opening balance |
| D2 | Reviewing a daily report does not create subcontract measurements (the prototype does) | The requirement forbids duplicating cost through reports. Measured work is recorded once, in Subcontractors, with its own approval |
| W1 | One labor sheet per engineer, project, day and shift (the ERD says one per project and day) | Two site engineers on one site each record their own crew. A worker can still be recorded only once per day and shift |
| W2 | A worker payment can't exceed the worker's approved unpaid pay (no worker advances) | The ERD has advances for salaried employees only |
| W3 | Daily wage only; days are 1 or 0.5 (ERD). Overtime = hours × rate ÷ 8 × 1.5, to the piastre | The prototype has hourly and weekly wages and rounds overtime to whole pounds; the ERD doesn't |
| S1 | Measured work is `Recorded` then `Approved` by someone else (the prototype saves it as approved at once) | Approved amounts become cost; the requirement separates recorded from approved |
| S2 | Retention is stored on the contract and shown on the contract account (`retentionHeld`, `dueNow`). It is not deducted from an item's outstanding amount | The ERD marks retention release as "confirm with the accountant" |
| S3 | Paying before work exists is allowed for subcontractors and kept as an unapplied advance | Advances are a payment purpose in the prototype. An advance is never a cost |
| F1 | Equipment costs are not split over project items. Since `EquipmentCostWorkItem` a cost may name one work item (or none: a cost of the whole site, in "other project costs") | No allocation rule exists for splitting one cost; naming the item the machine worked for is the user's choice, and the project total doesn't change |
| F2 | A `Credit` equipment cost is settled by one full payment. A void empties the payment and the cost can be paid again; every voided payment is first copied whole, with who voided it, when and why, to `fleet.VoidedEquipmentCostPayment` (insert only) | No partial payment in the prototype; avoids a fourth payment table before Finance exists. Refusing a new payment after a void was rejected: an approved cost can't be undone, so recording it again would count it twice, and the history table keeps "payments are never edited or deleted" |
| C1 | Another module's record is pointed to (archive document links, a daily report's subcontract and machine) only after the owning module confirms it is on the project, through `IProjectRecordOwnership`. A machine counts as on the project when it has ever been assigned there | The client's ids are never trusted; a machine moves between sites, so its history decides |
| F3 | A supply or site expense (Projects) from a supplier of kind `Fuel` or `Equipment` is refused with 409 `use_equipment_costs` | Equipment fuel, rental and maintenance are recorded only in Site equipment (Fleet); the same cost in both modules would be counted twice. Project expenses already have no equipment category |
| A1 | Archive permissions reuse the `projects` permission module | There is no documents permission module among the 17 seeded ones |
| T1 | One custody registry in Finance (`CustodyAccount`, `CustodyTransfer`), several ledgers: Finance ledgers Accountant and payroll-batch accounts; a project custody stays in `projects.CustodyEntry`; a vehicle custody is `fleet.VehicleCustodyEntry`. Finance writes the other module's side through `ICustodyLedgerSource` in the same transaction | Keeps the Projects custody and its screens, reports and tests as they are, keeps each module the owner of its money, and still gives one hierarchy, one transfer spine and one set of figures |
| T2 | A transfer is a linked pair of movements with purpose `CustodyAdvance` / `CustodyReturn`; balances move only on `Disbursed` (source) and `Received` (destination); requests and approvals reserve | The brief: a transfer is never an expense; cash in transit is in nobody's balance |
| T3 | The treasury balance is never stored: opening balance (set once by an Executive) + the ledger from the opening date | One rule for the ledger and the treasury; no stored total to drift |
| T4 | `Projects:CustodyBalanceCheck` is the one overdraft policy for the treasury, every custody account and the vehicle custody | The brief asks for reuse; two policies would disagree |
| T5 | A payroll batch never recalculates entitlements: Workforce (and HR) answer `IPayrollEntitlementSource`; only the Accountant's settlement confirmation marks wages paid | Separation of duties and no second source of truth for payroll |
| T6 | The `Office` custody kind is reserved and not wired; the Office module keeps its custody (superseded by T17 after the Office merge) | Out of this delivery's scope; registering it later is one `ICustodyLedgerSource` |
| T7 | A fuel claim gated by price control opens a `PriceException` only when the vehicle is on a project; off-project it is `Escalated` to an Executive | A price exception belongs to a project (table and inbox); the Executive still decides either way |
| T8 | Claim evidence is stored by a Fleet file store (`Fleet:Storage:RootPath`), typed from the bytes, served only through the API | The Archive module's documents are project-scoped with their own approval; a claim photo is a private attachment of the claim |
| T9 | An HR referral closes with `NoAction`, `Warning` or `DeductionApplied`; only the last raises a `PayrollInput` deduction, through HR's own rules, approved with the salary sheet | Nothing is deducted automatically; Fleet never writes payroll |
| T10 | "Financial Manager" in the brief is the existing Executive role (`executive`): it decides transfers, payment requests, price proposals and disputes, reads the audit trail and the central custody page. No new role | The owner's note: there is no Financial Manager role; the approver is the Executive, the Accountant initiates. One identity, no duplicate |
| T11 | One person's home page (`GET /api/me/overview`) is composed by Projects from each module's `IPersonalOverviewSource` section (Finance: fundings and transfers; Workforce: sheets and settlements; HR: requests and cases) | Modules keep their data and permissions; the app calls one endpoint; nothing of another person is shown |
| T12 | The daily labor cost record is the Workforce `DailySheet` (workers, days, overtime, rates copied, cost per project item, approval). No second "daily labor report"; the Projects daily site report stays the site narrative with no money | The brief: reuse, never duplicate; a sheet is work and cost, a settlement is the payment |
| T13 | The work inbox carries company-wide records (custody transfers, payment requests, price proposals, HR requests) with no project; every module answers for its own permissions | One approval queue (section 18) instead of one per module |
| T14 | Evidence is answered by the Archive (`IRecordDocuments`): a custody expense with no document linked is "unsupported" on the central custody page and in the statement; nothing is blocked, nothing is hidden | The brief: flag, route, never silently reconcile; the Archive already holds the documents |
| T15 | A reviewer's custody adjustment is a ledger transaction the holder is told of and may dispute; a reviewer resolves by keeping it or undoing it with an opposite adjustment. Never a payroll deduction | The brief: no balance overwrite, every change reconstructible, deductions only through HR |
| T16 | A new price item's first range is approved only when a database-checked Executive creates it; otherwise it is a pending proposal like any later change. Permission removals are audited through the change tracker; the audit table refuses updates and deletes by trigger | Section 14 and 17: no one's own number becomes the reference without the Executive; the trail is complete and immutable |
| T17 | The Office custody joins Finance's registry as kind `Office` through `OfficeCustodyLedgerSource` (supersedes T6's reservation): the Office ledger stays the one ledger; Finance writes transfers and adjustments into it in its transaction | The user chose option (a): merge the Office branch, then register its custody; one hierarchy, one central page |
| O1 | Office expenses: every expense is checked against the central Price Control. No item or no range in force is `NoReference` and needs the Executive's approval (two approvals); a price above its range is kept and held for the Executive's central decision whatever `Projects:PriceCheckPolicy` says (under `Block` it is rejected automatically, still kept); an Executive's price rejection rejects the expense. Only a posted expense reduces the balance | The Office Manager brief (2026-10-27): mandatory central price control, a missing rule is never a pass, nothing deducted before approvals and posting |
| O2 | The Office Manager (`office_admin`) app: Home is the office page (balance first), Home and More only; the treasury, payment requests, reports and Work (tasks and approvals) are hidden, and Finance transfers to them are confirmed from the office Home. Backend permissions (`custody` VC, `reports` VC, `payments` V) are unchanged | Same brief; the permission catalog belongs to the granular-permissions work (owner question below) |
| E1–E7 | Engineer workspace: contract review (`Subcontractors:ContractReview`), engineer subcontractors View + Create only, a worker's tasks are allocation portions, Executive-only amendments, payment requests capped at what is owed, no "earnings" shown, custody cash confirmed by a custody reviewer. Details and the open owner questions in `17-engineer-workspace.md` §2 | Least privilege where the brief left the policy open |
| M1–M6 | Module audit (2026-10-26): equipment stays in Fleet; the client contract and certificates live in Projects under the `income` permission (View + See money for certificates, Edit or Executive for the terms); contract terms in `ProjectContract`; change control stays per record type plus a contract change request; extensions are records; certificate evidence is archive documents, hidden without income See money. Budgets: no approval by their author (answers §2 question 11). Details in `18-module-audit.md` §2 | The owner's master task: server-enforced visibility, no self-approval, overruns flagged never clamped |
| B1 | A custody transfer is asked for only out of a custody the requester answers for (holder; a vehicle's driver); an Executive may name any. Treasury cash goes to someone else only on an Executive's request; anyone else asks for it only into their own custody. The balance rule also runs when the transfer is asked for (`12-treasury-custody.md` §3) | Owner bug report, issue 1 (2026-10-28): the Accountant could pick another person's custody, or the Executive's treasury, as the source. Reviewing custody is not spending it; four eyes stay (the Executive still approves the Accountant's own funding) |
| F4 | Which fuel photos a claim must carry (receipt, pump display, vehicle beside the pump) is one setting changed only by an active Executive (no permission letter grants it); seeded with all three, any combination applied as set, enforced by the server, and kept on each claim as sent (`15-fuel-claims.md` §8a) | Owner request, issue 7 (2026-10-28): the Executive controls the evidence; a later change must not invalidate claims already sent |
| Q1 | Equipment requests (`16-project-equipment.md` §8): the site engineer gets equipment `VC` and asks; an equipment approver (never the requester) approves, returns or rejects; only the approval creates the stay and, for a rental, the agreement, by running the existing assign/rent slices in one transaction. A direct register entry needs Create **and** Approve; duplicate serial numbers are refused. A rental without a reference price is stored `NoReference` (shown, never "within"); above the range follows `Projects:PriceCheckPolicy` with a new price-case source. A fuel estimate is kept on the stay; actual fuel stays the approved Fuel equipment costs, null (not 0) when none | Owner's equipment brief (2026-10-29): engineers could not request equipment at all; no parallel register, one price catalog, nothing counted before approval |
| S4 | Work for a subcontractor with no contract on the project goes on an **open account** (`ContractModel.OpenAccount`), opened by the first work entry: no value, no contract review, each entry its own description, unit, quantity × unit price | Owner, 2026-12-05: the expense flow "تسجيل مصروف ← مقاول باطن" works like the company's Excel ledger |
| S5 | Work recorded by an active Executive is approved at once; anyone else's waits for review (S1) | Owner, 2026-12-05 |
| S6 | A payment may name the work entries it pays (picks add up to the amount, each at most what is left on its entry); money beyond the chosen work is refused, not kept as an advance (narrows S3 for this path) | Owner, 2026-12-05 |
| S7 | A company payment the Executive records is approved and paid at once from the chosen cash box (a transfer or cheque goes to the bank); others' still wait for the Executive; custody cash is confirmed by the custody reviewer | Owner, 2026-12-05 |
| S8 | A subcontractor work entry is priced per entry, not by its description: quantity × unit price, a fixed agreed amount (no quantity or unit), hours, days, trips, or a rate in a unit the user names. The server computes every total; old entries stay quantity-based | Owner, 2026-12-05 |
| S9 | A **funding request** (طلب تمويل) between custody holders is a custody transfer flagged `IsFundingRequest`: the requester asks a named holder (accountant, engineer project, office custody); only that provider decides, and approving pays it at once — one transaction debits the provider's custody and credits the requester's by the same amount, both statements read تمويل صادر إلى / تمويل وارد من with the same transfer number. It reserves nothing while pending, is always checked strictly against the provider's available balance (whatever the custody balance policy), and is never an expense or project cost. Cancel (requester) and Reverse (custody reviewer) are unchanged; the treasury approve/disburse/receive steps refuse it | Owner spec, 2026-12-06 ("SUBCONTRACTOR QUICK ACCESS & INTER-USER CUSTODY FUNDING") |
| S10 | A subcontractor payment is one total amount ("المبلغ المراد دفعه"). With no picks it settles approved work oldest first (date, then measured work before manpower, then id), partially on the last entry and never above an entry's remainder; `payment-preview` shows that split before sending. Picking entries by hand stays optional (S6). Money in an open payment request or unconfirmed custody cash is shown as **pending** (قيد الصرف) beside paid, never as paid, and the server refuses more than `dueNow − pending` | Owner spec, 2026-12-06 ("SUBCONTRACTOR PAYMENT SIMPLIFICATION AND FINANCIAL BALANCE BUG FIX"): paid stayed 0 while a request waited, and the next payment was refused |
| S11 | Every pending (قيد الصرف) figure opens the requests behind it: `GET /api/payment-requests?pending=true` (Submitted, Approved, SentToBank, Failed) with the figure's payee/project/source, `recordType=SubContract&recordId=` for one contract, and `search` (number, reference, notes, `#id`); the response carries `totalAmount` of every matching request for whoever sees money. The Executive's own Submitted requests stay in their inbox (they decide them, S7); everyone else still never sees their own request to approve. Approving never pays; paying stays a separate step (or approve-and-pay with its proof) | Owner spec, 2026-12-07 ("TASK 1 — FIX PENDING PAYMENTS ACCESS, REVIEW AND APPROVAL"): 94,100 showed as pending on contract 11 with no way to open or approve it |
| S12 | The Executive Manager has a real custody of their own: kind `Executive` in `finance.CustodyAccount` (holder an active Executive, no reference, one per Executive), ledgered by Finance like an accountant's (`CustodyMovement`, the same figures, statement and transfer workflow; no second ledger). `POST /api/custody-accounts/executive` returns it or opens it at a zero balance (Executives only). It receives from the treasury, an engineer, the accountant or any custody, and sends to an engineer, the accountant or any eligible custody (`/api/custody-funding/providers` lists it). The Executive's own transfers are approved and paid out at once (no subordinate approval); into their own custody they are also received at once; others' transfers to or from it keep the usual request → approve → disburse → receive. The Executive custody is never overdrawn, whatever `Projects:CustodyBalanceCheck` says. A sender who is not an Executive or a custody reviewer may send only to a person's custody (Executive, Accountant, EngineerProject, Office) or a vehicle: never a payroll batch (403). Transfers stay internal: no expense, income or payment request. `GET /api/custody-accounts/{id}` adds `received` and `sent` (posted transfers in and out) for Finance-ledgered accounts | Owner spec, 2026-12-07 ("TASK 2 — IMPLEMENT A FULL EXECUTIVE MANAGER CUSTODY ACCOUNT"): the transfer form had no Executive custody to send to or from |
| S13 | **Custody belongs to the employee, not to a project.** Each person has one custody (`finance.CustodyAccount` kind `Employee`, holder set, no reference; the Executive keeps kind `Executive`). Its ledger is `projects.CustodyEntry` plus custody-paid project expenses read for the holder across all projects: fundings and returns carry no project (`CustodyEntry.ProjectId` is nullable), every spending line keeps its project. Balance, lock and overdraft check are per person; a person custody (Employee or Executive) is never overdrawn, whatever `Projects:CustodyBalanceCheck` says. The person spends on any project they may record on; deleting, archiving or leaving a project never closes the custody or hides its history. Transfers go to any eligible employee with no same-project rule; a transfer to the holder's own custody is `same_account`. A legacy `EngineerProject` destination resolves to the holder's person custody; `EngineerProject` accounts are no longer opened. Migration `EmployeeCustody`: per holder the oldest active project custody becomes the person custody (number and history kept), the others close as "Merged into CA-…", in-flight transfers and child accounts are re-pointed, and the Executive's posted Finance movements are copied to the person ledger. Accountant, Vehicle, Office and PayrollBatch custodies are unchanged | Owner spec, 2026-12-08 ("Redesign and Correct Employee Custody Ownership and Project Allocation"): Mohamed Ayman had two project custodies on deleted projects, still listed as transfer recipients |
| P1 | Deleting a project moves it to a 90-day Recycle Bin (soft delete, Executive only); its records stay and still count in history; after 90 days an empty project is removed and one with records is kept, no longer restorable | Request 2026-12-05 |

## 2. Open business questions (need an answer from the company)

1. **Payment approval chain.** The prototype sends bank payments through request → accountant review →
   executive approval → bank. Here a user with `payments` Create records a payment that already happened.
   Should a payment need a second person's approval before it counts?
2. **Custody funds.** Custody-paid records count as paid when approved. Fund balances, top-ups and the custody
   review queue are not built. Are they needed in this system?
3. **Undo of an approval.** An approved record can't be changed or reversed yet. Who may reverse one, and should
   it be a reversal row (ERD) or a status?
4. **Weekly payroll.** One run per week for the company (ERD) or payments per worker as now?
5. **Retention and advances for subcontractors.** When is retention released? How is an advance recovered on
   each certificate?
6. **Custody period closes.** Should a period close require the custody to be returned in full
   (`Finance__CustodyPeriodCarryForward` = `RequireZeroBalance`) or carry the balance forward (shipped)?
7. **Vehicle claims above an amount.** Should a claim above some amount need the Executive
   (`Fleet__ClaimExecutiveApprovalAbove`, shipped as 0: the accountant approves every claim)?
8. **Vehicle GPS.** Decided 2026-10-22: the assigned driver's company phone is the tracker (no external provider);
   positions visible to fleet Edit only. See `14-fleet-gps.md`.
9. **Evidence policy.** Which custody expenses must have a document before they count as reconciled (today: flagged
   as unsupported on the central custody page, never blocked)? Should an approval be refused without one?
10. **HR requests.** Which request types should HR act on automatically once approved (a leave approval is still a
    decision HR applies through payroll inputs by hand today)?
6. **Who approves subcontract work.** Only roles with `subcontractors` Approve can (by default the Executive).
   The prototype also lets the Accountant approve manpower lines. Grant the permission to the Accountant role?
7. **Who records equipment costs.** `equipment` Create or Edit (Executive, Manager by default). Should site
   engineers record equipment fuel?
8. **VAT and withholding tax** are not modelled anywhere.
9. **Contract value, client certificates and money in** are not built, so the overview has no "certified",
   "received" or "margin".
10. **Opening balances** ("before the system") are not built.
12. **Office Manager permissions on the server.** The app hides reports and the treasury from `office_admin`, but the
    seeded role still has `reports` VC, `custody` VC and `payments` V. Remove `reports` (and `payments` View)
    from the role? `custody` VC is needed to confirm Finance transfers and ask for top-ups.
13. **Executive funding the office directly.** Today the Accountant agrees an office funding request (Finance then
    asks the Executive to approve the payment), or asks a custody transfer the Executive approves. An Executive's own
    transfer request needs a second Executive (no one decides their own). Should an Executive be able to fund the
    office alone?
14. **Office expenses with no price item** (tea, sugar…) now always need the Executive. Should the company add
    catalog items for the everyday office categories so routine ones need one approval?
11. **Budget approval by its author.** An Executive may approve a budget they drafted (B1 has no "own record"
    rule, unlike every other approval). Fine with one Executive; should a second person be required?

### Raised by the module audit (2026-10-26, `18-module-audit.md`)

- **Q1 Project form edits.** The project manager edits the project form directly today. Should every edit by a
  non-Executive go through a change request (the master task's phase 3), or only the contract terms (built)?
- **Q2 Certificate deductions.** A certificate is stored as its gross certified value. Are retention, advance
  recovery and taxes deducted on it (net payable), and is "received from the client" recorded against it?
- **Q3 Committed per BOQ item.** Should unsigned (draft) subcontracts count as committed, should variations count,
  and should "remaining" subtract commitments (budget − actual − committed) instead of budget − actual?
- **Q4 Signed subcontract link.** May the BOQ item of a signed contract line be moved without an amendment
  (allowed today because it moves no money)?
- **Q5 Wage ranges.** What is the daily wage range per trade (per project or company-wide), who approves a
  one-off rate outside it, and who approves a change of the range?
- **Q6 Weekly digest.** Which day, to whom (Executive, Accountant, project managers), and what does it list?
- **Q7 Quotations.** A priced quotation is deleted outright while the set is with Purchasing. Keep, or mark it
  withdrawn with its history?
- **Q8 Audit view.** Executive only (today), or anyone with `monitoring` View (Manager by default)?
- **Q9 Contract dates.** Is the site handover day day 1 of the duration (built that way)? Should the project's
  expected end follow the contract's planned completion?
- **Q10 Contract value.** Is the assignment-order value the contract value, or do client variation orders change
  it (no client variation record exists)?
- **Q11 Single Executive.** An Executive's own extension, contract change, certificate or budget now waits for
  another Executive. If the company has only one, who decides those?

### Raised by the permissions round (2026-10-27, `19-permissions.md` §6)

P-Q1 engineers and daily site reports · P-Q2 who disputes an engineer's custody adjustment · P-Q3 separate Delete,
Pay and Export actions · P-Q4 project scope for Accountant and Purchasing · P-Q5 the company-wide workers register ·
P-Q6 notify on access change · P-Q7 the engineer's `reports` permission. Decisions P1–P6 are in `19-permissions.md` §4.

## 2a. Known technical limits found in the final review (accepted for now)

- Inline PDF preview is served with `Content-Security-Policy: sandbox`. Some browser PDF viewers refuse that.
  Test in the target browsers; if blocked, drop `sandbox` for PDFs only or preview with pdf.js in the client.
- The race "item deleted while a record is linked to it" answers 409 `item_removed`; it has no automated test
  (it needs two real SQL Server sessions).

## 3. Not built in this round

- The Flutter client (this round is backend only).
- Finance: payment requests, bank integration, ledger, reconciliation, client certificates and receipts.
- Custody funds, vehicles, fuel requests and reports, GPS tracking, staff salaries, office expenses.
- Staff (engineer) site attendance and the guard roster.
- Automatic item-linking rules; worker hourly and weekly wages; corrections of an approved labor sheet.
- Subcontract certificates (مستخلصات) and price versions of contract items.
- Notifications, the platform audit-log table (changes are in the structured log), exports.

## Equipment owners and usage-billed rentals (owner, 2026-12-12)

Approved as recommended ("Approve all 6"); details in `16-project-equipment.md` §9:
owners separate from suppliers (suppliers used as lessors copied once) · the Executive's entries count at once, others
wait for an approver who is not the recorder · deductions the same, only the Executive may deduct more than is owed ·
the Executive pays at once from treasury, others raise a payment request or pay from their own custody · company fuel is
a project equipment cost, owner-billed fuel is on the owner's statement, fuel included in the rate is litres only ·
month stays on older rentals only.

Later the same day: an owner's payment is paid without an attached proof (receipt, transfer or cheque photo), unlike
supplier and subcontractor payments; one payment may cover several projects, so there is no one project Archive to hold it.

Open: equipment requests (engineer asks) still name a supplier; it is mapped to an owner and the rental stays
invoice-billed. Moving requests to owners and pricing methods is a follow-up.

## Rented equipment: three-stage review (owner, 2026-12-14)

The site engineer registers rented equipment, owners and each day's operation, and approves nothing. Three separate
reviews in order — registration (equipment Approve), each day's price, and each day's work (financial: EITHER the
Accountant OR the Executive; the first decision is final) — each with approve, reject (reason) and return for
correction; nothing counts or is paid before approval. Details in `16-project-equipment.md` §10.

Second request the same day (supersedes the rental-level rate review): the daily rate is a Price Control item
(category EquipmentRental, e.g. "Excavator daily rate" per Day). The engineer picks it for each operation; a rate within
the approved price goes straight to the financial review, a higher one is a proposal for that day only, with its
reason, decided by the Executive in the Price Control Center (approve once, approve with a new price from a date, or
reject). An approved machine is shared by every engineer of the project; each operation keeps its own engineer, item,
rate and amount; history never changes.

Choices made in building it (confirm or change): a Manager reviews registrations but not prices or work (not a
financial reviewer); a price case is opened for an equipment day even when the company policy is `Warn` (the owner's
"must be approved first"), and `Block` refuses it; a rate below the approved range counts without a case (as for other
sources); the same Accountant may approve the registration (with equipment Approve) and the day's work — "one user must
not satisfy two roles" is applied as "never the submitter"; the equipment-rental price items must be added in the Price
Control Center before engineers can record days.

