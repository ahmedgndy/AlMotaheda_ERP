# Engineer Workspace (مساحة عمل المهندس)

Builds on `00-overview.md` (money rules), `04-subcontractors.md`, `03-workforce.md`, `09-project-financial-workspace.md`,
`10-price-control.md` and `12-treasury-custody.md`. Nothing there changes unless this file says so. Base: production
`ef9b488` (branch `feature/engineer-workspace`).

## 1. Gap analysis (audit of 2026-10-26)

| Asked | Found in code | Gap closed here |
|---|---|---|
| Engineer sees only assigned projects | `IProjectAccess`: an engineer sees only projects with an active `ProjectMember` row (404 otherwise). Executive, Accountant and Purchasing see all. `GET /api/me/overview` already lists only the caller's active memberships | The workspace is built on `/api/me/overview` (no second endpoint): new `pendingSettlements` list and a `Subcontracts` section. The app shows the workspace to the engineer role only |
| Subcontract linked to real BOQ items | `SubContract.ProjectItemId` (main item, same project) and `ContractItem.ProjectItemId` (that item or a sub-item), checked through `IProjectItems` | — |
| Contract submitted and independently reviewed | No contract review: `Status` (Pending/Active/Completed) is a free field | `SubContract.Review` Draft → Submitted → Approved / Returned; reviewer = subcontractors Approve, never the creator or the submitter |
| Approved contract immutable | `PUT` contract and items and `DELETE` item work at any time | Approved contract: terms and lines refuse edits (409 `contract_locked`) |
| Amendment only by Executive-approved change request, original kept | `ContractVariation` changes the value only, decided by subcontractors Approve, no version | `ContractAmendment` (value change, end date, scope, line changes) decided by an **active Executive** (never the requester); every approved state is an insert-only `ContractVersion` snapshot (v1 = the approved original). Under review, a value-only variation also needs an Executive |
| Payment request from engineer custody or company finance | Only `POST …/payments` (payments Create → Finance request). Cap = contract value (advances, S3). No custody path for subcontractors | `POST …/payment-requests` (subcontractors Create): `Company` → Finance request (Executive decides, never own); `Custody` → cash already paid from the engineer's custody, held Pending in the custody ledger, confirmed by custody Approve (never the requester), then posted once. Both capped at the **outstanding** amount (approved work − retention − paid − reserved − pending cash) |
| Supplier purchase under Price Control | `ProjectExpense` with `PriceItemId` and `PriceJustification`, `PriceException` decided by an active Executive, never the submitter; engineer has catalog View only | — (verified by tests) |
| Daily sheets, one line per worker and task, BOQ, independent approval | `DailySheet` / `AttendanceLine` (one line per worker and shift) + `LaborAllocation` (portions per BOQ item = the tasks), approval never by the recorder | — (a "task" is an allocation portion; see decision E3) |
| Weekly statement per worker on the company work-week | `GET …/labor/payable?from&to`; week hard-coded Saturday | `Workforce:WeekStartsOn` (default Saturday) and `GET …/labor/weekly-statement?weekOf=` with `canPay` |
| Partial payments (120 approved, 100 paid, 20 left) | `POST /workers/{id}/payments` (payments Create) → Finance request; `PaymentFifo` pays the oldest days first and partly | The statement shows approved / paid / held / remaining; «دفع الفلوس» in the app only with payments Create (server enforces) |
| Project equipment, owned vs rented, extensions, operating costs, no double count | Owned/Rented, rental rate terms, costs Rental/Fuel/Maintenance/Repair/Transport/Other, one item per cost, `use_equipment_costs` on Projects expenses | **Not built here.** Rental agreements and extensions are uncommitted work of another session in the main checkout (`Features/Rentals`, `EquipmentRentalAgreement`); building them again would be a parallel module. The workspace links to the existing equipment screens |
| Engineer custody: balance from ledger, requested ≠ received, pending settlements, replenishment | `CustodyEntry` + custody `ProjectExpense`; funding = Finance request (`POST …/custody/fundings`) | The workspace custody block reports funding requested (open Finance requests) apart from received (posted), spent approved apart from pending, and lists the pending settlements (weekly pay, subcontractor cash, custody purchases waiting for review) |
| Notifications, idempotent, reviewers in project scope | Outbox + `NotificationRules`, alert rows, `UX_Notification_Source` | `SubcontractAlert` rows (contract submitted → project managers + Executives; amendment → Executives; cash payment → project managers, Executives, accountants), never the actor; decisions tell the requester |

## 2. Decisions taken (least privilege; owner to confirm)

| # | Decision |
|---|---|
| E1 | `Subcontractors:ContractReview` = `Required` (shipped in `appsettings.json`) or `Off` (code default: older behaviour, used by the older tests). Contracts made before review existed are `NotRequired`; under `Required` they count as approved (locked, amendments only) |
| E2 | Engineer role gets subcontractors **View + Create** only (migration `EngineerSubcontractRequests`): no Edit, no Approve, no See money, no payments. Without See money the engineer sees no contract amounts; the server still enforces the outstanding cap. **Owner: should engineers see subcontract amounts (F)?** |
| E3 | A "task" of a worker's day is a `LaborAllocation` portion on a BOQ item (portions ≤ 1 per day), not a second attendance line: a worker is still recorded once per day and shift |
| E4 | Amendments and value variations of reviewed contracts are decided by an active Executive (database check), never by the requester |
| E5 | Subcontractor payment requests never exceed the outstanding amount (no advance through this path). Advances stay possible only through the accountant's existing `payments` path (decision S3) |
| E6 | "Earnings" of the engineer (salary, allowances) are **not shown**: no rule says an engineer's pay belongs in the custody view. Owner to confirm |
| E7 | Cash custody payments to subcontractors are confirmed by custody Approve (accountant, Executive), never the requester nor the custody holder, like the weekly settlement |

## 3. Endpoints added

| Endpoint | Needs |
|---|---|
| `POST /api/projects/{pid}/subcontracts/{cid}/submit` | its author, or subcontractors Edit; Draft or Returned; a unit-rate or lump-sum contract's lines may not exceed its value (409 `contract_value_mismatch`) |
| `POST /api/projects/{pid}/subcontracts/{cid}/approve`, `/return` | subcontractors Approve; not the creator or submitter; note on return; approve re-checks lines ≤ value |
| Contract lines (`POST /items`, `PUT /items/{id}`) | subcontractors Create or Edit; with Create only, the contract's author alone changes its lines (QA 2026-10-27 F-08/F-10) |
| `GET /api/projects/{pid}/subcontracts/{cid}/versions` | subcontractors View |
| `POST /api/projects/{pid}/subcontracts/{cid}/amendments` | subcontractors Create or Edit; approved contract; one pending |
| `GET /api/projects/{pid}/subcontracts/{cid}/amendments` | subcontractors View |
| `POST /api/projects/{pid}/subcontract-amendments/{id}/approve`, `/reject` | subcontractors Approve + active Executive; never the requester |
| `POST /api/projects/{pid}/subcontracts/{cid}/payment-requests` | subcontractors Create; approved contract; idempotent |
| `GET /api/projects/{pid}/subcontract-cash-payments` | subcontractors View (own) or custody Approve (all) |
| `POST /api/projects/{pid}/subcontract-cash-payments/{id}/confirm`, `/reject` | custody Approve; never the requester or holder |
| `GET /api/projects/{pid}/labor/weekly-statement?weekOf=` | as `labor/payable` |
| `GET /api/me/overview` (extended) | signed in; only the caller's active memberships; adds `pendingSettlements` and the `Subcontracts` section |

## 4. Error codes added

`contract_locked`, `contract_not_approved`, `contract_not_submitted`, `amendment_pending`, `amendment_below_measured`,
`exceeds_outstanding`, `custody_insufficient` (reused), `own_record` (reused), `executive_only`.

## 5. Where it lives

| Piece | Files |
|---|---|
| Contract review, versions, amendments | `Subcontractors/Data/ContractControl.cs`, `Features/Review/*` (`ContractGate` is asked by every write on a contract) |
| Payment requests and custody cash | `Subcontractors/Features/Payments/SubPaymentRequests.cs` (`SubPaymentRequestRules`), Projects `ICustodyLedger` (kind `Payment`, source `SubcontractCashPayment`) |
| Notifications and inbox | `SubcontractAlert` rows + Platform `NotificationRules`; `SubcontractorsInboxSource` (submitted contracts, amendments for Executives, cash for custody reviewers) |
| Weekly statement | `Workforce/Features/Settlements/WeeklyStatement.cs`, `WorkWeek`, `Workforce:WeekStartsOn` |
| Workspace data | Projects `PersonalOverview` (`pendingSettlements`), `Subcontractors/Integration/PersonalOverview.cs` |
| Migrations | Subcontractors `EngineerSubcontractReview`, Projects `SubcontractCashCustody`, Access `EngineerSubcontractRequests` (insert-if-missing) |
| Tests | `Subcontractors.Tests/Database/EngineerWorkspaceTests.cs`, `Unit/EngineerWorkspaceRulesTests.cs`, `Workforce.Tests/Database/WeeklyStatementTests.cs`, `Unit/WorkWeekTests.cs`, Projects `PriceControlTests` (engineer case), Platform `NotificationRulesTests`, API security theories |

The test host (`tests/AlMotaheda.Api.Tests/TestApplication.cs`) sets `Subcontractors:ContractReview = Off`, so the
older contract tests keep using a contract at once; the engineer workspace tests set `Required`.

## 6. Not built here

- **Equipment rental agreements and extensions** (check J): in progress, uncommitted, in another session's work on the
  main checkout (`Fleet/Features/Rentals`, `EquipmentRentalAgreement`, `16-project-equipment.md`). The workspace links
  to the existing equipment section; nothing parallel was added.
- Custody-channel equipment costs still don't reach the engineer's custody balance (Fleet writes nothing to
  `ICustodyLedger`): same in-progress area.
- Line changes in an amendment are supported by the API; the app's amendment form sends value, end date, scope and
  reason only.
- The default settlement period and the Workforce/Finance weekly reports still use the hard-coded Saturday week; only
  the weekly statement reads `Workforce:WeekStartsOn`.
