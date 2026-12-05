# Work progress (checkpoint)

Update at the end of each task: what changed, tests actually run, what is pending. Keep it short.

## Current
- 2026-12-04 G4 fixed on `development` (duplicate supplier invoice across manual supply and Procurement).

## Done — 2026-12-05 subcontractor work entries and account statement
- Backend (Subcontractors): open accounts (S4), one-step work entry with server-computed total and Executive
  auto-approval (S5), payments that pick their work entries (S6) on both payment paths, open-work and description
  lookups, statement columns and filters. Migration `SubcontractorOpenAccounts` (additive: model and value CHECKs
  widened, `ProgressMeasurement.IdempotencyKey` + filtered unique index, `SubCashPayment.Allocations`).
- Flutter: "تسجيل مصروف لإيه؟" sheet (مورد / مقاول باطن / مصاريف موقع ونثريات); work form (company search and add,
  description suggestions, unit, quantity × price, date, work item, notes, "دفعت كام؟" for the Executive with the
  source); "تسجيل دفعة للمقاول" form picking entries; statement (كشف حساب) with filters on the company account page.

## Done — 2026-12-05 project delete and 90-day Recycle Bin
- Backend (Projects): `POST /api/projects/{id}/delete`, `POST /api/projects/{id}/restore`,
  `GET /api/projects/recycle-bin` (Executive only, ExecutiveGate, project lock, row version). Soft delete on the
  `Project` row; active lists and project screens (all modules, through `ProjectAccess`/`IProjectAccess`) hide it;
  history across projects keeps it. Restore keeps the id and every relationship; a code taken meanwhile is refused
  with 409 `project_code_taken`. `ProjectRetentionWorker`: after 90 days an empty project is removed, one with
  records is kept (`ArchivedAt`) and no longer restorable. Migration `ProjectRecycleBin` (additive: seven nullable
  columns, two CHECK constraints, `UX_Project_Code` filtered to projects in use, one filtered index).
- Flutter: "Delete project / حذف المشروع" on the project page and in the list row/card menu (Executive), confirm
  dialog with the project's name, the 90 days and an optional reason; Recycle Bin screen (search, deleted by/at,
  reason, days left, restore, empty state) at `/projects/recycle-bin`, button on the projects list.

## Done — 2026-12-05 customer certificates (مستخلصات العميل), spec §3
- Backend (Projects): gross, deductions, net, certificate date, description; drafts (Draft → Submitted, edited with
  PUT); list filters (status, search, period); net totals. Migration `ClientCertificateNetAndDrafts` (additive: three
  columns with defaults, two CHECK constraints widened, one added). Tests: Projects module.
- Flutter: certificate form (gross/deductions/live net, save draft or send), searchable and filterable list, a
  certificate page with figures, history and several photos/files at once; archive uploads, image previews and
  downloads now work in the web app.
- Not built: cash received against a certificate (a collection needs its own transaction, treasury account and
  ledger posting — owner decision on where collections land).

## Done — 2026-12-04 G4
- Duplicate check (normalized number, supplier applock) in manual create/edit and Procurement invoice record → 409
  `invoice_exists`; read-only `GET /api/suppliers/invoice-conflicts` for old duplicates; supplier payment `source`
  option (project custody / finance custody) for records without order funding. No migration.
- Tests (one project at a time, all executed, 0 skipped): Projects 927/927, Procurement 127/127, Finance 199/199,
  Integration 14/14, Api 34/34. Build 0 errors, 0 warnings.

## Done — 2026-12-04 onboarding
- Backup of every ref + uncommitted worktree state: `~/Desktop/AlMotaheda_Git_Backup_2026-12-04/`
  (`backend|flutter/all-refs.bundle`, `worktrees/<name>/{tracked-vs-HEAD.patch,untracked.tgz,status.txt}`);
  bundles verified, every patch `git apply --check`-ed against its HEAD in a scratch clone.
- Backend `development` = old `develop` (supplier procurement, CLAUDE.md) + `fix/treasury-outflow-lock` (G1)
  + `fix/subcontract-void-cash-payment` (G3) + `fix/invoice-price-hold-race` (G2; test conflict resolved, race test
  now inspects its receipt) + `docs/backend-engineering-review.md`.
- Flutter `development` += `feature/project-supplier-procurement` (supply screens) + skill commit (no content change).
- Added `docs/PROJECT_ARCHITECTURE.md`, `docs/PROJECT_KNOWN_ISSUES.md`, this file; CLAUDE.md start-of-task pointers.

## Test results (2026-12-04, backend `development` after merges, one project at a time)
- Build: 0 errors, 0 warnings.
- Api.Tests 34/34; Procurement 113/113; Finance 199/199; Subcontractors 326/326; Integration 13/13 (all executed,
  0 skipped). Not re-run this time: Projects, Fleet, Workforce, HR, Office, Access, Archive, Platform, Reports
  (unchanged by the merges; last full run 2026-11-01: 3,376/3,379, the 2 Workforce failures are listed in known issues).
- Flutter: see the Flutter repo; analyze/test results recorded there when run.

## Pending / next
1. Owner decisions G5–G7, G9–G11 and the engineer-pays-worker rule (see `PROJECT_KNOWN_ISSUES.md`).
2. Engineering without decisions, highest measured payoff first: D3/D4/D2 custody N+1 → SQL aggregates;
   D1 ledger unique index; G8 bank idempotency; G18 outbox poison message; D5–D10 paging in SQL.
3. Sync GitHub `main` with production (needs owner approval to push).

## Done — 2026-12-05 issue decisions
- G11: a manager creating a rental directly is allowed (confirmed owner decision); it now notifies the Executives
  (`NoticeTypes.EquipmentRentalCreated`, visibility only, never an approval gate). `CreateRentalAgreement.RentAsync`
  notifies only on the direct path (`transaction.Owns`), not inside an approved request. Test:
  `ProjectEquipmentRentalTests.A_rental_a_manager_creates_directly_tells_the_executives…` (Fleet rental classes 9/9).
