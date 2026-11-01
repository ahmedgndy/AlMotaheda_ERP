# End-to-end account QA report (2026-11-02)

Cross-account QA of the AlMotaheda ERP on the local development stack, run from the task in
`~/Desktop/AlMotaheda_E2E_QA_Prompt_2026-11-01.md`. Detailed per-step evidence is in `docs/end-to-end-qa-progress.md`.

**Environment.** Backend `development` (start 8360a0f, end 502a25d), demo API https://localhost:7400 on the development
database `AlMotahedaErp_Five2_Demo` (Docker `almotaheda-sql`); Flutter `development` (start 8daacb1, end 57e54a1), web
build served by `tools/dev/WebDemo` on http://localhost:8200. Built-in browser, one origin per account
(a1 engineer … a8 purchasing). Nothing was pushed or deployed; `main` untouched; no data deleted or edited directly.
All QA records carry the `QA-E2E-` prefix.

**Sign-in.** a1–a3 (engineer, executive, accountant) were already signed in from an earlier session. Driver, manager,
office, HR and purchasing were signed in through the app's login page: email typed; the password was filled into the
focused password field by page script from the WebDemo's local accounts page (started temporarily with `--accounts`),
so it never appeared in a command, log or message. The WebDemo was restarted afterwards with its original arguments.

## 1. Roles tested

| Role (server role) | Account | UI used | Workflows | Screen sweep |
|---|---|---|---|---|
| Engineer (engineer) | demo.engineer | yes (a1) | W1–W5, W6, W8, W12 | 19 destinations, clean |
| Accountant (accountant) | demo.accountant | yes (a3) | W2, W3, W5, W6, W7, W10 | 17, clean |
| Driver (staff) | demo.driver | yes (a4) | W7, W11 | 12, clean (Finance/Reports → No access) |
| Project Manager (manager) | demo.manager | yes (a5) | W8, W12 | 19, clean |
| Executive Manager (executive) | demo.executive | yes (a2) | W1, W3, W4, W5, W6, W9, W10, W11, W12 | 24, clean |
| Office Manager (office_admin) | demo.office | yes (a6) | W10 | 9, clean (Finance/Reports → No access) |
| HR (hr) | demo.hr | yes (a7) | W11 | 9, clean (after E2E-10) |
| Purchasing (purchasing) | demo.purchasing | yes (a8) | W12 | 10, clean |

The sweep opens each main destination (and key detail pages) with the tab in front, records where it lands and flags
any error panel ("Can't reach the server", "Something went wrong", Retry). It found E2E-08. It is not a click on every
button of every screen: see §13.

## 2–3. Screens, buttons and cross-account workflows (all VERIFIED unless noted)

| # | Workflow | Accounts | Key checks |
|---|---|---|---|
| W1 | Rented machine request (per day 900 × 5, custody-funded, child item) → Executive approves → on site | engineer UI, executive UI, accountant/manager API | auto total 4,500; one request; asset no. given; equipment + assignment + agreement created on Foundation concrete; second approve 409 (executive) / 403 (accountant, manager); custody hold 4,500 once; engineer and PM notified; audit rows |
| W2 | Petty expense → accountant reject / approve | engineer UI, accountant UI | reserve on send, release once on reject, post once on approve; duplicate decisions 409; self-approve 403; idempotency key → one record |
| W3 | Engineer supplier → Executive approve → credit supply from Price Control → partial payment → proof → paid | engineer, executive UI, accountant | pending supplier unusable; wrong unit refused; over-allocation 409; proof required (409 without); repeat confirm 409; supplier outstanding 2,400 → 1,400 → 1,000 |
| W4 | Worker above Labor Price Control range → Executive approves once | engineer, executive UI | justification required; worker joins only after approval; rate 450 |
| W5 | Subcontract → approve → measurement → payment with retention → proof | engineer, executive UI, accountant, manager | measurement approval Executive-only; payment capped at owed 4,750 (5% retention); pre-existing PAY-001005 paid with proof |
| W6 | Custody transfer accountant → engineer | accountant, executive, engineer UI | pulling from another holder's custody 403; self-approve 403; disburse by holder only; receipt in UI; reversal by a participant refused |
| W7 | Driver fuel claim → accountant approves | driver, accountant UI | photos required; one open claim per vehicle (409); other vehicle 403; vehicle custody posted once |
| W8 | Labor sheet → manager approves | engineer, manager UI | worker payable 450 once; repeat 409 |
| W9 | Executive-initiated operations | executive | own payment request finalized by the Executive directly; own expense still goes to another reviewer (segregation) |
| W10 | Office funding → payment request → paid → office confirms → office expense → review | office UI, accountant UI, executive | balance grows only on confirmed receipt; double-tap approval posts nothing |
| W11 | Driver HR leave request → HR review → Executive decision | driver, HR UI, executive UI | HR has no Approve (Executive decides); repeat 409; driver notified |
| W12 | Requisition → Manager → Accountant → Executive quotations → Purchasing → Executive selection → PO | all five | role per step enforced; reason required for a dearer quotation; PO always follows the selected quotation |

Also verified: all 25 reports run for the Accountant (required filters answer 400, none 500); custody reconciliation
difference 0; engineer and driver blocked from treasury reports (403).

## 4–6. Problems found, root causes, repairs

| ID | Problem | Root cause | Repair | Status |
|---|---|---|---|---|
| E2E-01 | Executive inbox showed raw `inbox.type.EquipmentRequest`; tapping opened the project, not the request (also notifications) | Flutter never mapped record type `EquipmentRequest`; the label test listed an old subset | Flutter 4f2282b: label EN/AR, inbox + notification routes, kind order/icon; test lists every server type | VERIFIED (UI) |
| E2E-03 | Approved request whose day had come still said "starts on its start date" (machine stayed off site) | status text ignored canStart; start is manual by design | Flutter fdf0d0b: `stateKey` → "press Start now" | FIXED (unit test; text seen before fix) |
| E2E-04 | Uncaught `Platform._version` error on every reachability check on web; "try again" never finished | `probeServer` built a dart:io HttpClient (throws on web) outside its try | Flutter 316c67b: web probe via Dio; throwing probe = no answer | VERIFIED (error gone) |
| E2E-05 | Browser refresh / opened link always landed on Home | session-restore redirect to `/splash` dropped the location | Flutter 7ea0243: splash remembers safe app locations | VERIFIED (UI) |
| E2E-06 | Notification "Engineer Engineer Mohamed … registered the supplier" | text hard-coded the role before `{actor}` | Backend b5f8f68 + test assertion | VERIFIED (live) |
| E2E-07 | Engineer could create a subcontract draft without its main work item that could never be submitted nor edited (stuck) | create accepted it under review; only editors can add the item later | Backend a68c2bc + DB test | VERIFIED (live 400) |
| E2E-08 | Subcontract page versions card always "Can't reach the server" | app read `{items:[…]}` as a bare list | Flutter a4374cd + test on server shape | VERIFIED (UI) |
| E2E-09 | English lists joined with the Arabic comma "،" (fuel claim and 5 others) | hard-coded separator | Flutter 9eebd33: `AppStrings.listSeparator`; corrected a test that asserted the bug | FIXED |
| E2E-10 | HR got "No access" on Reports though the server offers HR-SALARIES | module visibility ignored hr See money | Flutter 558943b: visible with See money on any report module | VERIFIED (UI) |
| E2E-11 | Reports heading showed raw "HumanResources" (Parties, Labor unlabeled) | app category names differed from the server's | Flutter 7932941 + test | VERIFIED (UI) |
| E2E-12 | Purchasing home / orders list "PO-000001 · ." (no supplier) | list rows had only supplierId | Backend dc1c45c: list names the supplier; test | VERIFIED (UI) |
| E2E-02 | Asset-number dialog shows placeholder "Write the reason (required)" | reason dialog reused | — | OPEN (minor UX) |
| E2E-13 | Server inbox summaries use enum names in Arabic ("Rental · ER-…"); "A Approved request can't be Approved." | server texts | — | OPEN (cosmetic) |
| ENV-01 | Live updates (SignalR) never connect on the demo | WebDemo proxies HTTP only, not WebSockets | — (demo tool) | BLOCKED (environment) |

Checked and found to be by design (no change): negative engineer custody (`CustodyBalanceCheck=Warn`); new worker
assignments start 7 days back (`SheetForm.DaysBack`); engineer sees no wage amounts (no workers See money); manager can't
approve measured work or custody transfers; requisition second approval is the Accountant's; quotations are asked by
the Executive only.

## 7. Tests executed

| Suite | Result |
|---|---|
| Flutter targeted tests per fix (inbox, push routes, equipment request, reachability, refresh, contract versions, list separator + fleet/users/items/engineer/tracking folders, navigation, report labels) | all passed |
| Flutter full suite after merges | 573 passed (after first merge); 575 passed (after the report-label strings) |
| Backend Platform `An_engineers_supplier_registration_is_announced…` | 1 passed |
| Backend Subcontractors `EngineerWorkspaceTests` | 10 passed |
| Backend Procurement project (full) | 96 passed |
| Backend Subcontractors project (full) | 326 passed |
| Backend Platform project (full) | 153 passed |
| `flutter analyze` on changed folders | no issues |

## 8. Financial verification (persisted state, read through the API)

- Custody CA-000002 (engineer NT): 83,684 → hold 4,500 (W1) → petty 75 reserved/released → 120 posted → +1,000 transfer; final posted 84,597, pending 4,533, available 80,064. Every step moved once.
- Accountant custody CA-000001: 113,532 → 112,532 (transfer). Vehicle CA-000005: 1,755 → 1,155 (fuel claim).
- Office custody: 0 → 5,000 (confirmed receipt) → 4,250 (approved expense).
- Treasury Bank: 794,000 → 793,000 (W3) → 787,750 (W5: 4,750 + 500) → 787,350 (W9). Cash 887,000 (reserved 20,000 pre-existing).
- Supplier 11: recognized 2,400, paid 1,400 (1,000 + 400), outstanding 1,000. Delta Insulation: paid 16,000 → 21,250, due now 28,650 → 23,400, retention 2,350.
- Worker 1012: approved pay 450, outstanding 450. Custody reconciliation report difference 0.
- No duplicate postings: every repeated approve/confirm/receive answered 409 (or, for office double taps, the same state with no new ledger row).

## 9. Authorization verification

- Engineer: unrelated projects (MV-2025-07, OB-2026-03) and foreign custody → 404 on reads and writes; cannot review own supplier/expense/sheet/claim (403).
- Accountant: cannot draw on another holder's custody (403); cannot approve own transfer (403); posted expense edit 403/409, no delete route.
- Driver: own vehicle's claims only (13 of 14); other vehicle 403; treasury/payment requests/HR employees 403.
- Manager: treasury 403, custody transfer approve 403, equipment request approve 403.
- Office, HR, Purchasing: no project, treasury or (purchasing) payment access; attachments of project documents 403/404 outside the project; office/HR/purchasing can't approve their own steps.
- Approval roles enforced server-side throughout; hidden buttons were never relied on.

## 10. Duplicate prevention

Idempotency keys on expenses and supplier payments returned the first record (201 then 200). One open fuel claim per
vehicle (409). Over-allocation of an invoice (409). Second approvals/decisions on every terminal state (409). A second PO
for an ordered requisition (409). No duplicate endpoints, services or calculations were added: every fix reused the
existing route, view, helper or label table.

## 11. Regressions

None. Flutter full suite 575 passed; backend Procurement 96, Subcontractors 326 and Platform 153 passed (run one project
at a time on Testcontainers). Api/Integration test projects were not run (the backend changes stay inside Projects/Suppliers
text, Subcontractors create validation and a Procurement list view).

## 12. Remaining blockers

- Physical camera, flash, OCR on device, GPS/trips and offline capture on a phone: not testable here (web build, no device). BLOCKED.
- File pickers (proof of payment, receipts) can't be driven in the built-in browser: uploads were done through the same API the app calls. BLOCKED for UI.
- Live updates over WebSocket on the demo proxy (ENV-01). BLOCKED (environment).

## 13. Not tested

- Not every button on every screen: the sweep covers loading of each main destination; actions were tested through the 12 workflows above. Not exercised: price list editing, price change/range proposals, budgets, daily reports, report requests, document archive editing, users/roles administration, payroll batches and settlements payment, equipment return/rental closing (posting the W1 hold), subcontract amendments/variations, cash counts, vehicle violations, HR payroll inputs, goods receipts and supplier invoices on the PO, Excel/print exports.
- Notifications were checked by API for the workflows above, not as push messages.

## 14. Git summary (local only, nothing pushed)

Backend `development`: 8360a0f → 502a25d. Merged and deleted issue branches: `fix/qa-e2e-supplier-notice-actor` (b5f8f68),
`fix/qa-e2e-subcontract-needs-main-item` (a68c2bc), `fix/qa-e2e-po-list-supplier` (dc1c45c); plus QA progress/report commits.

Flutter `development`: 8daacb1 → 57e54a1. Merged and deleted: `fix/qa-e2e-equipment-request-inbox` (4f2282b, fdf0d0b),
`fix/qa-e2e-web-reachability-probe` (316c67b), `fix/qa-e2e-refresh-keeps-page` (7ea0243), `fix/qa-e2e-contract-versions`
(a4374cd), `fix/qa-e2e-list-separator` (9eebd33), `fix/qa-e2e-hr-reports` (558943b), `fix/qa-e2e-report-categories` (7932941).
The web demo serves a build of 57e54a1; the demo API runs from backend 502a25d.

## 15. Final status

- **Implemented and verified across accounts:** the 12 workflows above, with balances checked after each step.
- **Fixed:** 11 defects (4 backend-facing, 7 Flutter), 10 of them re-verified in the running app.
- **Partially verified:** fuel claims and payments (UI decisions verified; photos/proofs uploaded by API).
- **Blocked:** device camera/GPS/offline, UI file pickers, live updates on the demo proxy.
- **Not tested:** the modules listed in §13.
