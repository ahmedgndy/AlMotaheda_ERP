# Backend engineering review (production readiness)

Date: 2026-11-01. Base: local `development` at `8d156ca` (nothing pushed; `main` unchanged).
Reviewed in worktree `.claude/worktrees/eng-review` (branch `review/backend-engineering-review`). Another session was
working in `.claude/worktrees/development` (branch `feat/payment-evidence`) at the same time; it was not touched.

How it was done: the code of all 12 modules was read (four read-only area reviews plus my own checks of every finding
that led to a change), the demo API was measured and probed with the demo accounts, and each fix got its own branch
and test. Findings marked **VERIFIED** were confirmed by reading the code path (and, for the fixed ones, by a test);
**SUSPECTED** ones still need a test or runtime check. Nothing here touched production.

---

## A. Summary

The backend is in good shape for a single-server production system. Module boundaries are enforced by tests, every
endpoint requires sign-in, project scope denies by default, money movements are append-only and computed from source
rows (no drifting balance columns), approvals block self-approval, and every approve/pay path takes an application
lock and checks the row version. Live probes with four demo roles found no ID-manipulation leak.

The real risks are concentrated in a few places:

| Sev | Count | Where |
|---|---|---|
| CRITICAL | 0 | — |
| HIGH | 9 | treasury race (**fixed**), invoice price-hold race (**fixed**), subcontract void 500 (**fixed**), duplicate supplier-invoice path (**fixed**), rental custody double payment, labor Price Control only at registration, engineer advance bypass, two N+1-heavy endpoints |
| MEDIUM | ~20 | N+1/unbounded reads on custody and supplier screens, missing ledger unique index, worker-payment scope, Archive money documents, outbox poison message, reports without limits |
| LOW | ~15 | 500s instead of 503/409 on rare lock timeouts, retention, headers, push-token takeover |

Three fixes were made, each on its own branch with a test (section I). Everything that needs a business decision is
listed in section J, not changed.

---

## B. Architecture and module status

**Shape.** .NET 10 modular monolith: one host (`src/Host/AlMotaheda.Api`), 12 modules, each `Module` +
`Module.Contracts`, one SQL Server database with one schema per module, EF Core 10, minimal APIs.

**Boundaries (VERIFIED clean).**
- Modules reference other modules only through `*.Contracts` projects (checked in every `.csproj`); the architecture
  tests in `tests/AlMotaheda.Api.Tests/Architecture` enforce it from compiled assembly references.
- `InternalsVisibleTo` targets only test assemblies.
- The only raw SQL into another schema is the one-time `Finance/.../LegacyPaymentImport.cs` migration.
- No circular dependencies: Contracts projects reference nothing; Access/Projects/Finance contracts are the hubs.
- Cross-module writes that must be atomic use `SharedTransaction` (Finance pays → source module writes its payment in
  the same transaction); this is deliberate and documented in the class.
- Gap: `EndpointAuthorizationTests` can't catch a missing per-endpoint permission because the group-level
  `RequireAuthorization` satisfies it (LOW).

Module size (non-migration C# lines): Projects 30k, Fleet 19k, Workforce 10k, Finance 9k, Subcontractors 9k,
Office 7k, HR 5k, Access 4k, Procurement 4k, Platform 3k, Archive 3k, Reports 1k.

| Module / feature | Status | Notes |
|---|---|---|
| Access (users, roles, permissions, login, refresh, lockout) | implemented | Strong: rotating refresh tokens with replay detection, HttpOnly/SameSite=Strict cookie, lockout race-safe, HS256 only. Access token valid ≤ 15 min after disable (by design). |
| Projects – projects, members, items, budgets | implemented | Item delete ignores procurement lines pointing to it (partial, M) |
| Projects – Price Control | implemented | Duplicated concept with the per-project catalog |
| Projects – expenses, supplies, supplier registration/account | implemented | Manual supply and Procurement invoice are two paths to the same debt (H) |
| Projects – overview, cost reports | implemented | Heavy queries; cost cache (section F) |
| Procurement – PR, RFQ, PO, GRN, invoices | implemented | Price control optional per requisition line; no receipt/invoice reversal (missing) |
| Subcontractors – contracts, variations, amendments, measurements | implemented | |
| Subcontractors – payments | implemented, **duplicated** entry points (`RecordSubPayment`, `SubPaymentRequests`) | Void of cash-from-custody payment returned 500 → **fixed** |
| Subcontractor account | implemented | Ledger built and paged in memory |
| Fleet – vehicles, drivers, GPS, fuel claims | implemented | GPS internals not re-reviewed |
| Fleet – equipment rental requests, agreements, costs | implemented / partial | Custody-funded rentals incomplete (H); direct agreement bypasses request approval (M) |
| Workforce – workers, trades, rates | implemented / partial | Wage Price Control only at registration (H) |
| Workforce – sheets, corrections, weekly statement, settlements, payments | implemented | Worker payment has no project scope (M) |
| Finance – treasury, deposits | implemented | Race on "never below zero" → **fixed** |
| Finance – payment requests | implemented | Bank provider is a mock (incomplete) |
| Finance – custody accounts, transfers, monitor, payroll batches | implemented | N+1 heavy (measured, section E) |
| Office – petty cash, funding, spend requests, expenses, cash counts | implemented | Two funding paths (accepted gap, spec 12 §9) |
| HR | implemented | |
| Archive | implemented | Money-linked documents visible to anyone with `projects:View` on the project (M, needs owner decision) |
| Platform – notifications, devices, audit, outbox, backups | implemented | Outbox poison message can stall delivery (M, SUSPECTED); no retention |
| Reports | implemented | No date-range/row cap, paged in memory (M) |
| Company dashboard | missing | Only a cache/live-update tag name exists |

---

## C. Module-integration matrix

Contracts and who uses them (implementer → consumers), from the `*.Contracts` interfaces:

| Contract (owner) | Implemented by | Used by |
|---|---|---|
| `IUserDirectory`, `IExecutiveCheck`, `IPermissionCheck` (Access) | Access | all modules |
| `IPaymentRequests` (Finance) | Finance | Projects, Subcontractors, Workforce, Fleet, HR, Office |
| `IPaymentSource` (Finance) | Projects, Subcontractors, Workforce, Fleet, HR, Office | Finance (settle/reverse in shared transaction) |
| `ICustodyLedgerSource` (Finance) | Projects, Fleet, Office | Finance (one door to every custody ledger) |
| `IPayrollEntitlementSource` (Finance) | Workforce | Finance, HR |
| `ICustodyLedger` (Projects) | Projects | Subcontractors, Workforce, Fleet |
| `IPriceControl`, `IPriceExceptionSource` (Projects) | Projects / Procurement, Workforce, Office, Fleet | price decisions call back the source module |
| `IProjectAccess`, `IVisibleProjects`, `IProjectDirectory` (Projects) | Projects | all project-scoped modules |
| `IProjectCostSource`, `ILaborItemCosts`, `ISubcontractItemCosts`, `IEquipmentItemCosts` (Projects) | Procurement, Workforce, Subcontractors, Fleet | Projects cost loader and item ledger |
| `IInvoicePosting`, `ISupplierOrders` (Procurement) | Projects / Procurement | Procurement posts invoices into project cost |
| `IRecordDocuments`, `IProjectRecordOwnership` | Archive / record owners | Archive, Projects |
| `IReportSource`, `IWorkInboxSource`, `IPersonalOverviewSource` | each module | Reports, inbox, `/me/overview` |
| `IEmployeeDirectory`, `IHrReferrals` (HR) | HR | Fleet (drivers) |

End-to-end workflows:

| Workflow | Path (key code) | State |
|---|---|---|
| Project cost and items | `ProjectCostLoader` combines project expenses (manual supplies, custody purchases, posted invoices) with `IProjectCostSource` from Labor, Subcontractors, Fleet; items via `ItemsLedgerSource` + `I*ItemCosts`; Procurement adds committed cost | **PARTIAL**: invoices in Mismatch/PriceHold drop out of both committed and actual (M) |
| Supplier → price control → PO → receipt → invoice → payment → cost | `OrderEndpoints` → `ReceiptEndpoints` → `InvoiceEndpoints` / `InvoicePriceControl` → `IInvoicePosting` → Finance `PaymentRequestWorkflow` → `SupplierPaymentSource` | **OK on the happy path**; concurrent price approvals stuck the invoice (**fixed**); same invoice could also be entered as a manual supply (**fixed**, G4) |
| Subcontract → work → payment → remaining | `MeasurementReview` → `ContractSettlement.ApplyAsync` → `IPaymentRequests` or custody cash → `SubcontractPaymentSource` → `ContractAccount.Compute` | **PARTIAL**: void of cash payments 500 (**fixed** to 409); engineer can request an advance via `RecordSubPayment` (H) |
| Equipment rental → costs → provider payment → project cost | `DecideEquipmentRequest` → `CreateRentalAgreement` → `EquipmentCost` + `RentalInvoiceCheck` → `EquipmentCostPaymentSource` → `IEquipmentItemCosts` | **PARTIAL**: custody-funded leg can pay the lessor twice (H); Custody-channel costs never write a custody movement (M) |
| Worker → trade price → wage → attendance → weekly pay → labor cost | `CreateWorker` price case → `WorkerRatePriceExceptionSource` → `SheetReview` → `SettlementEndpoints` / `RecordWorkerPayment` → `WorkerPaymentSource` → `LaborLedgerSource` | **PARTIAL**: range check only at registration (H); payment request not project-scoped (M). No double weekly pay; no attendance edits after approval (VERIFIED) |
| Custody funding → expense → reservation → approval/rejection → balance | `CustodyTransferWorkflow` (request/approve/disburse/receive) → `CustodyLedgers` → module ledger sources; reservations derived from statuses | **OK**: posted once (unique source indexes), holds released once by construction (never stored). Treasury race **fixed**; reversal into Accountant/PayrollBatch custody skips the Block check (M) |

---

## D. Database and EF Core

**Good (VERIFIED):** append-only ledgers; balances derived from rows; unique indexes on posting sources for custody
(`UX_CustodyMovement_Account_Source`, `UX_CustodyEntry_Source`), Office (`UX_OfficeLedgerEntry_Source`), paid payment
requests and idempotency keys; filtered unique index for one outstanding fuel claim; rowversion on every decided
record; `sp_getapplock` (transaction-owned, 10 s) around every check-then-save; READ_COMMITTED_SNAPSHOT on (all local
databases checked); hot predicates indexed; main lists paged (max 100); AsNoTracking used on most read paths
(Subcontractors lowest, ~55 %).

**Problems:**

| # | Sev | Finding | Evidence |
|---|---|---|---|
| D1 | M | `finance.LedgerEntry` has no unique index on its source (payment request / transfer): exactly-once relies on locks + status + rowversion only | `Finance/.../Data/Configurations/FinanceConfigurations.cs:138-149` |
| D2 | M | Treasury and custody figures load every ledger/movement row and sum in memory — on every pay/approve/disburse while the lock is held | `Finance/.../Features/Custody/CustodyLedger.cs:70-89,147-178` |
| D3 | H(perf) | Custody monitor: per account ~9 queries, full history loaded twice, filter and page in memory | `CustodyMonitorEndpoints.cs:150-177,266-280` |
| D4 | M | N+1 on custody transfer list, custody account list, payroll batches | `CustodyTransferEndpoints.cs:149-152`, `CustodyAccountEndpoints.cs:96-100`, `PayrollBatchEndpoints.cs:169-174` |
| D5 | M | Supplier account loads every project's records then filters/pages in memory, 3 queries per project | `Projects/.../SupplierAccounts.cs:249-254,296-299,332` |
| D6 | H(perf) | `SUP-ACCOUNT` report: one query per visible project, every expense, filtered in memory | `Projects/.../ProjectReports.cs:126-145` |
| D7 | H(perf) | Vehicle expense report: one GPS query per vehicle, up to 62 days of raw points, on every page/print/export | `Fleet/.../VehicleReports.cs:223-229` |
| D8 | M | Expense list rebuilds its summary from the whole project history on every page | `Projects/.../ListExpenses.cs:140-144` |
| D9 | M | Subcontract list unpaged with correlated SUM per row; subcontractor account ledger built in memory | `Subcontractors/.../ListSubcontracts.cs:72-86`, `GetSubcontractorAccount.cs:184-311` |
| D10 | M | Reports compute all rows per request and page in memory; no date-range or row cap | `Reports/.../ReportEndpoints.cs:84-88` |
| D11 | L | No transient retry, no command timeout, no context pooling (retry would need the explicit transactions wrapped in an execution strategy) | `BuildingBlocks.Data/ModuleDatabase.cs:47-56` |
| D12 | L | No retention for handled `OutboxMessage` / `Notification`; no `AuditEntry` archiving plan | Platform |
| D13 | L | Two collection Includes without split query (HR requests); leading-wildcard LIKE on audit `statusAfter`; PO revise/cancel joins lines and revisions in one query | `HrRequestEndpoints.cs:728`, `ListAuditEntries.cs:158-165` |

Connection handling: one pooled ADO.NET connection per context; `SharedTransaction` reuses the owner's connection for
the joining module (no distributed transaction). No leaks found.

---

## E. Performance (real measurements)

**Environment:** dev demo API `https://localhost:7400` (Development build, started from `.claude/worktrees/development`
with `tools/dev/run-demo-api.sh`), database `AlMotahedaErp_Five2_Demo` on SQL Server 2022 CU26 Developer in Docker
container `almotaheda-sql`, MacBook with 8 GB RAM. **The machine was under heavy load** (load average 13–18) because
another session's full test run was executing; absolute times are therefore inflated and noisy. **SQL statement counts
are not affected by load** and are the reliable metric.

**Data size:** 170 tables, 3,562 rows in total (largest: `platform.AuditEntry` 1,140, `OutboxMessage` 464,
`Notification` 275; 4 projects, 5 custody accounts, 15 custody transfers, 12 workers, 10 suppliers, 5 subcontractors).
This is tiny, so timings say little about production scale; statement counts per row show how it will scale.

**Method:** caller `demo.executive` (sees everything); one cold call, then 5 sequential warm calls; SQL statements
counted with an Extended Events session (`rpc_completed` + `sql_batch_completed`, filtered to the demo database,
`event_counter` target), minus the measured idle background rate (8 statements / 3 s). Script and raw output kept
outside the repo.

| Endpoint | Items | Cold ms | Warm median ms | Warm max ms | SQL stmts / request |
|---|---|---|---|---|---|
| `GET /api/custody-monitor` | 5 accounts | 1533 | 356 | 461 | **87.4** |
| `GET /api/custody-transfers` | 15 | 2935 | 513 | 659 | **76.1** |
| `GET /api/inbox` | 21 | 2525 | 559 | 1784 | **64.5** |
| `GET /api/custody-accounts` | 5 | 657 | 197 | 304 | **57.8** |
| `GET /api/office/home` | — | 2650 | 138 | 184 | 36.6 |
| `GET /api/subcontractors/1/account` | — | 1179 | 170 | 624 | 20.6 |
| `GET /api/projects/1/overview` | — | 6262 | 246 | 519 | 19.6 |
| `GET /api/suppliers/3/account` | — | 1635 | 208 | 317 | 18.8 |
| `GET /api/custody-accounts/2` | — | 264 | 68 | 127 | 16.8 |
| `GET /api/me/overview` | — | 817 | 101 | 325 | 13.0 |
| `GET /api/vehicles` | 2 | 1373 | 211 | 216 | 12.9 |
| `GET /api/projects/1/labor/summary` | — | 231 | 172 | 288 | 12.5 |
| `GET /api/payment-requests` | 4 | 577 | 179 | 243 | 12.0 |
| `GET /api/fleet/monitor` | 2 | 1165 | 110 | 137 | 10.1 |
| `GET /api/workers/2/account` | — | 967 | 124 | 206 | 10.0 |
| `GET /api/treasury` | — | 440 | 218 | 288 | 8.9 |
| `GET /api/projects/1/custody` | 2 | 411 | 89 | 244 | 8.3 |
| `GET /api/projects/1/labor/weekly-statement` | 0 | 1451 | 142 | 286 | 7.9 |
| `GET /api/suppliers` | 10 | 273 | 58 | 123 | 7.2 |
| `GET /api/price-items` | 16 | 539 | 88 | 185 | 7.1 |
| `GET /api/projects` | 4 | 249 | 181 | 278 | 6.5 |
| `GET /api/projects/1/equipment-summary` | — | 506 | 54 | 119 | 6.2 |
| `GET /api/notifications` | 25 | 284 | 102 | 143 | 5.7 |
| `GET /api/audit-entries` | 25 | 464 | 104 | 333 | 5.6 |
| `GET /api/equipment-requests` | 0 | 427 | 91 | 177 | 4.7 |
| `GET /api/me` | — | 1022 | 120 | 162 | 4.1 |
| `GET /api/procurement/purchase-orders` | 0 | 506 | 142 | 174 | 3.7 |
| `GET /api/price-exceptions/summary` | — | 1314 | 75 | 148 | 3.2 |
| `GET /api/ledger` | 9 | 693 | 130 | 367 | 3.0 |
| `GET /api/subcontractors` | 5 | 418 | 57 | 222 | 2.7 |
| `GET /api/workers` | 12 | 261 | 65 | 302 | 2.7 |
| `GET /api/projects/1/reports/cost-summary` | — | 229 | 118 | 259 | 2.1 (cache hit) |
| `GET /api/notifications/unread-count` | — | 132 | 80 | 109 | 1.8 |
| `GET /api/reports` | catalog | 315 | 132 | 284 | 0 |

**Reading it:** the custody endpoints issue roughly 5–17 statements **per row** (custody monitor ≈ 17 per account,
custody accounts ≈ 11 per account, transfers ≈ 5 per transfer) — consistent with the N+1 code paths in D3/D4. With
50 custody accounts the monitor would issue ~850 statements per request. The inbox (64.5 for 21 items) fans out to every
module's `IWorkInboxSource`. Everything else is flat (≤ 20 statements) at this data size; D5–D10 are row-proportional
in-memory loads that will show up only with real volume. Cold first calls of 1–6 s are JIT/first-query costs in a
Development build under load, not steady state.

---

## F. Caching

Inventory (all `HybridCache`, in-memory only, registered in `BuildingBlocks.Data/Caching.cs`; removal by tag through
`IChangeObserver` → `Platform/Live/CacheInvalidation.cs`):

| What | Key | Lifetime | Verdict |
|---|---|---|---|
| Roles list | `access:roles:all:v1` | 5 min / 1 min local | correct candidate (stable lookup) |
| Trades list | Workforce `ListTrades` | 30 min / 10 min local | correct candidate |
| Project cost data (overview/cost reports) | `projects:costs:{project}:{from}:{to}:v1` | backstop expiry, tag `agg:ProjectOverview:{id}` | read-only display data, never used for an approval or payment decision. Issues (M): key includes caller's date range, each entry holds every expense row (8 MB payload cap, no size limit), and some changes (subcontract cash payments, contract amendments/versions/items, equipment rentals) don't remove it → up to the expiry stale |

No balance, ledger, reservation, approval or payment state is cached (VERIFIED). **Recommendation:** no Redis — the
system runs on one server and nothing proves a multi-instance need. Do not add caching for custody/treasury figures;
fix D2–D4 with SQL aggregates instead. Candidate stable lookups if needed later: price units/categories, permission
catalog, fuel types.

---

## G. Financial integrity and security

**Verified sound:** each payment request step re-checks permission in the database, checks project visibility, takes
a per-request lock, checks rowversion, and saves in one transaction; paid exactly once (status + unique source index +
idempotency key passed to the source module); a source-module refusal rolls back Finance too (shared transaction);
holds released exactly once (derived from statuses, never stored); correct source account (Bank for transfers/cheques,
Custody when paid from custody, otherwise Cash); self-approval blocked everywhere except the documented Executive
exemption; over-receipt/over-invoice/over-payment checked in SQL under the project lock; no double weekly pay.

**Live probes** (demo API, 25 calls, engineer/accountant/manager tokens; write probes sent with a stale rowversion so
nothing could commit even if authorization failed): all refused as expected — other projects' overview/cost (403),
custody/labor of an unassigned project (404), other people's custody accounts and vehicle transfers (404), treasury,
ledger, monitor, audit, users, backups, treasury report (403), approving own payment request (403), approving a custody
transfer without the right (403), setting the treasury opening balance (403). Archive cross-project access could not
be exercised live (the demo has 3 documents, all on one project). Full list: 496 endpoints, all require sign-in;
anonymous only for login/refresh/logout/app-updates/health.

| # | Sev | State | Finding | Evidence |
|---|---|---|---|---|
| G1 | HIGH | **FIXED** | No treasury lock: two payments/transfer requests/approvals/disbursements from Cash or Bank could both pass "never below zero" | `PaymentRequestWorkflow.cs:150-158`, `CustodyTransferWorkflow.cs:204,249`, `CustodyTransferEndpoints.cs:453` |
| G2 | HIGH | **FIXED** | Two held invoice lines approved at once: each saw the other pending (RCSI), invoice stuck in PriceHold forever, no path to re-check | `Procurement/.../Integration/InvoicePriceControl.cs:138-143`, lock per case only `PriceExceptionEndpoints.cs:352` |
| G3 | HIGH | **FIXED** (409) | Void of a subcontract payment paid in cash from custody always 500 (Finance reversal throws: no request) | `RecordSubPayment.cs:329`, `PaymentRequestsContract.cs:140-144` |
| G4 | HIGH | **FIXED** (2026-12-04) | Same supplier invoice can become cost and debt twice: manual credit supply (Projects) and Procurement invoice, no cross-check of supplier + invoice number. Now refused 409 `invoice_exists` from both paths under a supplier lock; old duplicates listed by `GET /api/suppliers/invoice-conflicts` | `Projects/.../ExpenseFields.cs:121,190-192`, `ProcurementConfigurations.cs:271` |
| G5 | HIGH | open – decision | Custody-funded rental holds and posts `EstimatedAmount` on return, while the agreement's invoices can also be paid through Finance → lessor paid twice; custody never reconciles with invoices | `RentalCustodyHold.cs:27-32`, `ReturnRentedEquipment.cs:157-162`, `EquipmentCostChecks.cs:24-92` |
| G6 | HIGH | open – decision | Labor Price Control only at registration; rate edits, new rates (incl. back-dated), project rate on assignment, sheet `RateOverride` (≤ 100k), corrections are unchecked | `CreateWorker.cs:107` vs `UpdateWorker.cs:105-119`, `WorkerRates.cs:146-226`, `AssignWorker.cs:111-121`, `SheetForm.cs:53,229-238` |
| G7 | HIGH | open – decision | Engineer (`payments:C`) can `RecordSubPayment` with `Purpose=Advance` up to contract value, bypassing the engineer path's "≤ due now, no advance" rule (Executive approval still required in Finance) | `RecordSubPayment.cs:48-49,160`, `PermissionCatalog.cs:67` |
| G8 | HIGH (latent) | open | Bank order sent before rowversion check and commit: a stale version or failed save after the bank accepted → a retry sends a second order. Harmless with today's mock provider; must be fixed before a real bank provider | `PaymentRequestWorkflow.cs:82-99,121-134` |
| G9 | MEDIUM | open – decision | `RecordWorkerPayment` has no project scope: FIFO can allocate pay on projects the caller can't see (void path does check). Fixing it changes FIFO for project-limited payers | `RecordWorkerPayment.cs:99,118` |
| G10 | MEDIUM | open – decision | Archive: anyone with `projects:View` lists/downloads documents linked to supplier/sub payments, custody entries, payroll settlements, budgets, equipment costs, invoices | `Archive/.../DocumentQueries.cs:59-66` |
| G11 | MEDIUM | **DONE** (owner: allowed) | Manager can create a rental agreement directly (`POST /equipment-rentals`), is allowed by owner decision; it now notifies the Executives for visibility (no approval gate) | `CreateRentalAgreement.cs:78,245-262` |
| G12 | MEDIUM | open | Custody-channel equipment costs count as paid at approval but write no custody movement → custody drifts from "paid" | `EquipmentCostRules.cs:91` |
| G13 | MEDIUM | open | Reversal of a received transfer into an Accountant/PayrollBatch custody skips the Block-policy check its own doc promises | `CustodyTransferWorkflow.cs:353-356 vs 385-390` |
| G14 | MEDIUM | open | `OfficeCustodyAdvance` not in `IsInternalTransfer`: office funding via funding request shows as "Payment", via transfer as "Internal transfer" (double count in reports SUSPECTED) | `PaymentCodes.cs:49-53,64` |
| G15 | MEDIUM | open | Invoices in Mismatch/PriceHold drop out of both committed and actual project cost | `ProcurementRules.cs:52-58`, `CommittedCostSource.cs:29-31` |
| G16 | MEDIUM | open | Deleting a project item ignores PR/PO lines pointing to it; later posting refuses, and in the price-decision path that refusal is a 500 | `DeleteProjectItem.cs:73-77`, `PriceExceptionEndpoints.cs:418-428` |
| G17 | MEDIUM | open | Positive adjustment of a rental invoice not checked against the agreement commitment (spec 16 §3) | `AdjustEquipmentCost.cs:271-293` |
| G18 | MEDIUM | SUSPECTED | Outbox: an unexpected exception type rolls back the batch without counting the attempt → same batch retried forever, notifications/push stop | `Platform/.../OutboxDispatcher.cs:111-134` |
| G19 | MEDIUM (deploy) | open | Only single proxy IPs can be trusted (no ranges), default empty: behind a remote proxy all users share one sign-in rate budget (10/min) | `Host/.../SecuritySetup.cs:31-37` |
| G20 | LOW-M | open | Payroll over-distribution checked only at request, not approve/disburse | `CustodyTransferEndpoints.cs:434-441` |
| G21 | LOW | open | Lock timeouts answered 500 instead of 503 in payment reversal, rental return, goods receipt after concurrent cancel | `PaymentRequestsContract.cs:160-163`, `ReturnRentedEquipment.cs:161`, `ReceiptEndpoints.cs:85/109` |
| G22 | LOW | open | Office money actions trust token permissions with no DB re-check; treasury disburse checks finance Edit from the token only | `OfficeCaller.cs:37-40`, `CustodyTransferWorkflow.cs:243` |
| G23 | LOW | open | Custodian can confirm receiving less than Finance paid out; only an alert, no reconciling entry | `Office/.../FundingEndpoints.cs:582-616` |
| G24 | LOW | open | Office "available" rule implemented twice and diverges if `ReservePendingExpenses` is turned off | `OfficeCustodyLedgerSource.cs:52` vs `Office/.../CustodyEndpoints.cs:466` |
| G25 | LOW | open | `POST /devices` moves an existing push token to the caller | `Platform/.../DeviceEndpoints.cs:60-70` |
| G26 | LOW | open | No HSTS/HTTPS redirect/security headers, `AllowedHosts: "*"` (fine only if the TLS proxy adds them); Swagger on in production per handover R7 | `Host` |
| G27 | INFO | accepted | Executive can create, approve and pay their own request (documented owner decision) | `PaymentRequestRules.cs:45-62` |

---

## H. Tests

**Rules followed:** one test project at a time (8 GB machine); SQL Server tests use Testcontainers-style disposable
databases; nothing ran against production or a non-disposable database.

All runs were on 2026-11-01, one after another, on branches cut from `development` @ `8d156ca`. Logs were kept
outside the repo. Every result below was actually executed; nothing here is assumed.

| Run | Branch @ commit | Command | Result |
|---|---|---|---|
| Finance (regression and new test) | `fix/treasury-outflow-lock` @ `f9c287d` | `dotnet test tests/Modules/AlMotaheda.Modules.Finance.Tests` | 195 passed, **4 failed**, 199 total (5 m 17 s); the 4 failures are pre-existing, see below |
| Procurement (regression and new test) | `fix/invoice-price-hold-race` @ `5562055` | `dotnet test tests/Modules/AlMotaheda.Modules.Procurement.Tests` | **97 / 97 passed** (2 m 30 s) |
| Subcontractors (regression and extended test) | `fix/subcontract-void-cash-payment` @ `84ff4e7` | `dotnet test tests/Modules/AlMotaheda.Modules.Subcontractors.Tests` | 323 passed, **1 failed**, 324 total (11 m 24 s); the failure is pre-existing, see below |
| Api.Tests (baseline) | `review/backend-engineering-review` @ `291d4eb` (`8d156ca` plus this doc) | `dotnet test tests/AlMotaheda.Api.Tests` | **34 / 34 passed** (14 s) |

**The 5 failures are pre-existing and unrelated to the fixes.**
- **The failing tests:**
  - `PaymentRequestFlowTests` ×4 in Finance.
  - `ProjectReconciliationTests.Suppliers_subcontracts_and_labor_reconcile…` in Subcontractors.
- **The cause:** all five fail in setup. Recording a supply returns 400 `priceItemId`, "Choose the material from the price list".
  - `appsettings.json` ships `Projects:SupplyNeedsCatalogItem: true` (commit `06d2138`).
  - At `8d156ca` the test host did not turn it off for older tests.
- **Already fixed on `development`:** `e81006d` adds `["Projects:SupplyNeedsCatalogItem"] = "false"` to `tests/AlMotaheda.Api.Tests/TestApplication.cs`.
- **Verified both ways:**
  - The same four `PaymentRequestFlowTests` **pass 4/4 on clean `development` @ `e81006d`**.
  - Re-run on the fix branches with the same setting supplied as `Projects__SupplyNeedsCatalogItem=false`:
    - Finance, `PaymentRequestFlowTests` plus the new treasury race test: **5/5 passed**.
    - Subcontractors, `ProjectReconciliationTests` plus the extended custody-cash test: **2/2 passed**.

**The new or extended tests pass:**
- `TreasuryCustodyTests.Requests_racing_for_the_same_cash_box_never_hold_more_than_it_has` (Finance).
- `ProcurementFlowTests.Two_held_lines_approved_at_the_same_moment_post_the_invoice` (Procurement).
- `EngineerWorkspaceTests.Cash_paid_from_the_engineers_custody_is_held_then_posted_once_by_someone_else` (Subcontractors).

**The full suite, reported by the coordinating session** (not re-run here): 3,376 of 3,379 pass on `development`.
- The 2 remaining failures fail on clean `development` too, and also at `4cea5ef` before that session's work:
  - `WorkforceControlTests.Outsiders_and_engineers_cant_approve_pay…`
  - `WeeklyStatementTests.A_worker_approved_120_and_paid_100…`
- In both, an engineer is able to pay a worker. This is an open authorization gap for the owner to decide.
- The Workforce module was not changed by this review.

**Not run here:**
- The other module test projects and `AlMotaheda.Integration.Tests`. The fixes don't touch those modules, and the coordinating session's full run covers them on `development`.
- The fix branches have not been run as one merged build.

---

## I. Repairs performed

Each fix is a separate local branch cut from `development` (`8d156ca`), with one commit and a test. Nothing is
merged or pushed.

| Branch | Finding | Change | Test |
|---|---|---|---|
| `fix/treasury-outflow-lock` | G1 HIGH | `TreasuryQueries.TryLockAsync` (`AlMotaheda.Finance.Treasury.{Bank|Cash}`), taken before the availability check in `PaymentRequestWorkflow.PayAsync`, `CustodyTransferWorkflow.ShortOnSourceAsync` (request + approve) and the disburse step. Lock order: request/transfer → custody → treasury; no path takes treasury then custody. A timeout answers 503 `busy`. | `TreasuryCustodyTests.Requests_racing_for_the_same_cash_box_never_hold_more_than_it_has`: six concurrent 30,000 requests on a 100,000 cash box → exactly 3 accepted, 3 refused 409, reserved 90,000 |
| `fix/invoice-price-hold-race` | G2 HIGH | `InvoicePriceExceptionSource.OnDecidedAsync` takes the project's procurement lock (`AppLock.Project`) before reading the other lines' states, so the later decision sees the earlier one committed and posts | `ProcurementFlowTests.Two_held_lines_approved_at_the_same_moment_post_the_invoice` |
| `fix/subcontract-void-cash-payment` | G3 HIGH | `VoidSubPayment` refuses a payment backed by a confirmed `SubCashPayment` with 409 `payment_paid_from_custody` (same approach as Workforce's settlement-paid payments) instead of letting Finance throw | `EngineerWorkspaceTests.Cash_paid_from_the_engineers_custody_is_held_then_posted_once_by_someone_else` (extended: void → 409, payment not voided, custody entry still Posted) |
| `development` (direct) | G4 HIGH | One normalized supplier invoice number (`SupplierInvoiceNumbers.Normalize`: case, punctuation, Arabic/Persian/full-width digits) is one obligation. Manual credit supplies (`CreateExpense`/`UpdateExpense`) and Procurement `InvoiceEndpoints.RecordAsync` both check it under the supplier applock `AlMotaheda.Projects.SupplierInvoice.{id}` (`ISupplierInvoiceRegister`, `SupplierInvoiceDuplicates`) and refuse 409 `invoice_exists`; same-project manual lines stay allowed. Existing duplicates are never changed: read-only `GET /api/suppliers/invoice-conflicts` (SeeMoney, project-scoped). `RecordSupplierPayment` takes optional `source` (`ProjectCustody`/`FinanceCustody` + `custodyAccountId`, Cash only) for records without order funding; order funding still wins (409 `funding_source_mismatch`). No migration. | `SupplierInvoiceDuplicateTests` (both directions, spellings, concurrency, legacy report); `SupplierInvoiceNumberTests`; `TreasuryChainTests.One_supplier_invoice_is_paid_in_parts_…` (project custody + finance custody + bank, retry, overpay 409, concurrent over-allocation, rejection restores custody, ledger once per source) |

Note on the two concurrency tests: they pass deterministically with the fix; without it they fail only when the two
requests actually overlap (likely in-process, not guaranteed).

---

## J. Prioritised next steps

**Before production (needs an owner decision, then a small change each):**
1. ~~G4~~ — fixed 2026-12-04 (section I). Owner confirmed 2026-12-04: the same number on two projects stays
   refused. Existing duplicates listed by `/api/suppliers/invoice-conflicts` are resolved by hand (reject/void/return).
2. G5/G12 — decide how custody-funded rentals settle: the hold should become the actual invoices (or block Credit
   channel for custody-funded agreements); Custody-channel equipment costs should write the custody movement.
3. G6 — decide whether every wage-setting path goes through the labor price range (likely yes: rate edit, new rate,
   assignment rate, sheet override, corrections).
4. G7/G11 — decide whether engineers may request advances via `RecordSubPayment`, and whether managers may create
   rental agreements directly.
5. G9/G10 — decide FIFO scope for project-limited payers, and which roles see money-linked Archive documents.

**Engineering, no business decision:**
6. G8 — check rowversion before the bank call and pass the request's idempotency key to the bank provider, before any
   real bank integration.
7. D1 — unique filtered indexes on `LedgerEntry` (payment request + kind, transfer + kind); check existing data first
   (additive migration, not breaking).
8. D2–D4 — replace in-memory ledger sums with SQL aggregates and batch the custody list/monitor figures (one grouped
   query per list instead of per row). Highest measured payoff (58–87 statements → a handful).
9. D5–D10 — page and filter in SQL for supplier/subcontractor accounts, expense summary, `SUP-ACCOUNT` and vehicle
   reports; add a date-range/row cap to reports.
10. G18 — count the attempt on any exception in the outbox dispatcher and park poison messages.
11. G13, G16, G17, G20, G21 — small rule/consistency fixes, each with a test.
12. D11/D12, G19, G25, G26 — operational hardening: retention jobs, proxy network ranges, security headers at the
    proxy, Swagger off in production, push-token ownership.
13. Close the authorization-test gap: assert a permission policy per endpoint, not only the group's
    `RequireAuthorization`.
