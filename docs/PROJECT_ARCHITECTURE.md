# Project architecture (actual, verified 2026-12-04 on `development`)

One-page map of what the code really is. Details live in the docs this page links to; don't copy them here.
Deeper references: `docs/architecture.md` (dependency rules, slice template, auth, DB conventions),
`docs/backend-engineering-review.md` (2026-11-01 audit: integration matrix, measured performance, findings),
`docs/project-workspace/NN-*.md` (business specs per area), each module's `README.md`.

## 1. Repositories

| Repo | Path | Integration branch |
|---|---|---|
| Backend (.NET) | `~/Desktop/dotnet /AlMotaheda_ERP` (note the space) | `development` |
| Flutter app | `~/StudioProjects/al_motaheda_erp_flutter` | `development` |
| Android updater (not covered) | `~/StudioProjects/almotaheda_erp_updater` | — |

`main` is the stable branch in both; nothing is merged to `main` or pushed without the owner's go.

## 2. Backend shape

- ASP.NET Core 10 **modular monolith**: one host `src/Host/AlMotaheda.Api`, 12 modules registered in
  `ModuleCatalog.cs`, minimal-API vertical slices (`Features/<Area>/<Action>.cs`), EF Core 10 on **SQL Server**
  (2022 in Docker locally), **one schema and one DbContext per module**, migrations per module, applied in catalog order.
- Shared code: `src/BuildingBlocks` (results/problems, auth helpers) and `BuildingBlocks.Data` (`ModuleDatabase`,
  `SharedTransaction`, `AppLock` = `sp_getapplock`, `Caching` = HybridCache in memory).
- Modules talk **only through `*.Contracts`** projects (interfaces + DTOs); everything else is `internal`.
  Enforced by `tests/AlMotaheda.Api.Tests/Architecture`. Contracts reference nothing, so there are no cycles.
- Cross-module money writes that must be atomic use `SharedTransaction` (one connection, no DTC).

### Module inventory (counted 2026-12-04)

| Module | Schema | Endpoints | C# lines* | Uses contracts of |
|---|---|---|---|---|
| Platform (notifications, devices, audit, outbox, backups, live updates) | `platform` | 12 | 3.3k | Access, Projects |
| Access (users, roles, permissions, login/refresh) | `access` | 17 | 4.3k | — (hub) |
| Projects (projects, members, items, budgets, Price Control, expenses, supplies, suppliers, project custody, cost) | `projects` | 133 | 30.8k | Access, Finance, Procurement, Reports |
| HR (employees, requests, referrals) | `hr` | 47 | 5.4k | Access, Finance, Projects, Reports |
| Workforce (workers, trades, rates, sheets, settlements, worker payments) | `workforce` | 44 | 10.5k | Access, Finance, Projects, Reports |
| Subcontractors (contracts, variations, measurements, payments, account) | `sub` | 37 | 9.1k | Access, Finance, Projects, Reports |
| Fleet (vehicles, drivers, GPS, fuel/expense claims, equipment, rentals) | `fleet` | 81 | 18.9k | Access, Finance, HR, Projects, Reports |
| Archive (documents linked to records) | `docs` | 7 | 3.1k | Access, Projects |
| Office (petty cash, funding, spend requests, cash counts) | `office` | 44 | 6.7k | Access, Finance, Projects |
| Procurement (PR, RFQ, PO, goods receipt + inspection, supplier invoices, supply requests) | `proc` | 35 | 6.2k | Access, Finance, Projects |
| Reports (catalog, report sources) | `rpt` | 6 | 1.2k | Access |
| Finance (treasury, ledger, payment requests, custody accounts/transfers, payroll batches) | `finance` | 42 | 9.4k | Access, Projects, Reports |

\* non-migration C#. 505 mapped endpoints in total; all require sign-in except login/refresh/logout/app-updates/health.

### Hub contracts (who depends on what)
- Access: `IUserDirectory`, `IPermissionCheck`, `IExecutiveCheck` — used by every module.
- Projects: `IProjectAccess`/`IVisibleProjects` (project scope, deny by default), `IPriceControl`
  (central price ranges + exception cases), `ICustodyLedger`, `I*ItemCosts`/`IProjectCostSource` (cost rollup).
- Finance: `IPaymentRequests` (every payable goes through one approval/pay workflow), `IPaymentSource`
  (source module settles/reverses inside the same transaction), `ICustodyLedgerSource`.
- Procurement: `IInvoicePosting`, `ISupplierOrders`. Reports: `IReportSource`; inbox: `IWorkInboxSource`.

## 3. Business workflows as implemented

| Workflow | Path in code | State |
|---|---|---|
| Supplier → Price Control → PO → receipt + inspection → invoice → payment → project cost | Procurement `OrderEndpoints` → `ReceiptEndpoints` (inspect) → `InvoiceEndpoints`/`InvoicePriceControl` → `IInvoicePosting` (Projects expense) → Finance `PaymentRequestWorkflow` → `SupplierPaymentSource` | Works; second entry path via Projects manual credit supply (known issue G4) |
| Supply request (engineer/accountant) → funding source (treasury or project custody) → inspected delivery | Procurement supply requests (`SupplyWorkflowTests`) | Merged 2026-12-02 |
| Subcontractor → contract → measurement → approved obligation → payment → remaining | Subcontractors `MeasurementReview` → `ContractSettlement` → `IPaymentRequests` or custody cash → `ContractAccount.Compute` | Works; G7 advance path open |
| Equipment request → rental agreement → costs → provider payment → project cost | Fleet `DecideEquipmentRequest` → `CreateRentalAgreement` → `EquipmentCost` → `EquipmentCostPaymentSource` → `IEquipmentItemCosts` | Partial: custody-funded rentals (G5/G12) |
| Worker → trade price range → wage → attendance sheet → weekly settlement → labor cost | Workforce `CreateWorker` (price case) → `SheetReview` → settlements / `RecordWorkerPayment` → `WorkerPaymentSource` → `LaborLedgerSource` | Works; range checked only at registration (G6) |
| Funding → custody → expense/payment → reservation → approval → posting/reversal → available | Finance `CustodyTransferWorkflow` → module `ICustodyLedgerSource`s; reservations derived from statuses, never stored | Works; posting exactly-once by unique source indexes |

Money rules that hold everywhere: append-only ledgers (corrections are reversal entries), balances computed from rows,
rowversion + `AppLock` around every check-then-save, `IdempotencyKey` on retryable writes, self-approval blocked
(documented Executive exemption), audit trail in `platform.AuditEntry` (update/delete refused by trigger).

## 4. Data, performance, caching (summary; evidence in the review §D–F)
- READ_COMMITTED_SNAPSHOT on; AsNoTracking on most reads; main lists paged (max 100); hot predicates indexed.
- Measured hot spots: custody monitor/accounts/transfers issue 5–17 SQL statements **per row** (N+1, in-memory sums);
  several account/report endpoints load whole histories and page in memory. See `PROJECT_KNOWN_ISSUES.md`.
- Caching: HybridCache in memory only — roles, trades, project cost aggregates (tag invalidation via
  `Platform/Live/CacheInvalidation.cs`). No balance, ledger, approval or payment state is cached, by rule.
  One server, so no Redis.

## 5. Flutter app
- Flutter (Dart ^3.13), Android first, Arabic RTL + English. Version `1.2.0+4` on `development`.
- `lib/app` (router `go_router`, `navigation/module_registry.dart`), `lib/core` (network = Dio `api_client.dart`
  with in-memory access token + refresh cookie in secure storage; `offline`; `capture` (camera, ML Kit OCR);
  `location`; `push`; `live` = SignalR), `lib/features/<area>` (37 feature folders mirroring backend modules).
- State: Riverpod only (`Notifier` for session/locale, `FutureProvider.family` per API call).
- Offline: one SQLCipher DB per device (`core/offline/local_database.dart`) with `http_cache`, `outbox`
  (only listed operation kinds, explicit refused/conflict states, never silently dropped), location/vehicle points;
  `features/sync` drives retries.
- The app shows server results; money rules and permissions are decided by the API (`ApiException` codes →
  `AppStrings`). Details: the Flutter repo's `.claude/skills/al-motaheda-erp/references/architecture.md`.

## 6. Tests
- Backend: `tests/Modules/AlMotaheda.Modules.<Name>.Tests` (Unit, Api, Database = Testcontainers SQL Server),
  `tests/AlMotaheda.Api.Tests` (architecture + endpoint authorization), `tests/AlMotaheda.Integration.Tests`
  (cross-module chains). ~3,380 tests; run one project at a time.
- Flutter: `test/` (unit + widget, in-memory SQLite for offline), `integration_test/fuel_ocr_test.dart`.
