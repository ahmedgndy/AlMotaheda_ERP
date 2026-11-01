# End-to-end account QA: progress (2026-11-02)

Checkpoint for resuming. Statuses: NOT TESTED, IN PROGRESS, FAILED, FIXING, FIXED, VERIFIED, BLOCKED.

## Environment
- Backend `development` worktree `.claude/worktrees/development` @ 8360a0f; demo API https://localhost:7400 (restarted by this session from that worktree, `.local/demo-five.env`), DB `AlMotahedaErp_Five2_Demo` in Docker `almotaheda-sql`.
- Flutter `.worktrees/development` @ 8daacb1; web demo http://localhost:8200 (WebDemo serving `build/web`).
- Browser: built-in browser, one origin per account: a1=engineer, a2=executive, a3=accountant, a4=driver, a5=manager, a6=office, a7=hr, a8=purchasing.
  a1 and a2 were already signed in from an earlier session (persistent profile); the rest sign in through the app's login page.
- API checks: a scratch script signs in through `POST /api/auth/login` per account (password read from the local accounts file, never printed).
- QA records are prefixed `QA-E2E-`.

## Issues
| ID | Account / screen | Problem | Root cause | Fix (files) | Tests | Status |
|---|---|---|---|---|---|---|
| E2E-01 | Executive / Home "waiting for you", Work inbox, notifications | Equipment request rows showed the raw key `inbox.type.EquipmentRequest`; tapping opened the project page, not the request | Flutter never mapped record type `EquipmentRequest` (label, route, kind order/icon, notification route); the label test listed an old subset of server types | Flutter 4f2282b: inbox_models.dart, home_page.dart, notification_models.dart, workspace_strings.dart; tests inbox_item_test.dart (full server type list), push_route_test.dart | 8 passed; full suite 573 passed | FIXED, merged (Flutter development 81100ac); UI recheck with a new pending request pending |
| E2E-02 | Executive / equipment request approve dialog (new machine) | Asset-number dialog shows placeholder "write the reason (required)" | Reused reason dialog | — | — | open (minor UX) |
| E2E-03 | Engineer / equipment request ER-000001 | Approved request whose start date passed still said "It starts on its start date"; only Start now puts it on site (design: manual start) | Status text ignored canStart | Flutter fdf0d0b: equipment_request_models.dart (stateKey), equipment_request_pages.dart, equipment_strings.dart; test equipment_request_test.dart | 8 passed | FIXED, merged |
| E2E-04 | All / web build console | Uncaught `Unsupported operation: Platform._version` on every reachability check; "try again"/resume never completed on web | `probeServer` built a dart:io `HttpClient` (throws on web) outside its try | Flutter 316c67b: reachability.dart (web probe through Dio; a throwing probe = no answer); test reachability_probe_test.dart | 8 passed | VERIFIED (error gone after rebuild) |
| E2E-05 | All / browser refresh, opened links | Refreshing any page (e.g. a payment request) landed on Home | Restore redirect went to `/splash` without the location | Flutter 7ea0243: app_router.dart (splashFor/restoreTarget); test refresh_keeps_page_test.dart | 12 passed | VERIFIED (refresh on /finance/payments/1006 came back to it) |
| E2E-06 | Executive, Accountant, PM / notification "supplier registered" | Title "Engineer Engineer Mohamed Abdelhamid registered the supplier…" | Text hard-coded the role before `{actor}`, which already reads "role name" | Backend `fix/qa-e2e-supplier-notice-actor` b5f8f68: CreateSupplier.cs; test BusinessNoticeTests (asserts no doubled role) | Platform filter: 1 passed | FIXED (API restart + recheck pending) |
| ENV-01 | All / live updates | SignalR hub never connects on the demo; library logs "stopConnection … while connecting" | `tools/dev/WebDemo` proxies HTTP only, not WebSockets | — (demo tool, not product) | — | BLOCKED (environment) |

## Workflows
| # | Workflow | Accounts | Result | Financial check | Status |
|---|---|---|---|---|---|
| W1 | Engineer requests rented machine (per day 900 × 5, custody-funded, child item Foundation concrete) → Executive approves → machine on site | engineer (UI a1), executive (UI a2), accountant/manager (API) | ER-001002 created Submitted (one row); auto total 4,500 shown; Executive saw all details, approved with asset no. QA-E2E-EX01 → Started; equipment 5, assignment 4 (Foundation concrete, parent Concrete works), agreement 2. Second approve: executive 409 request_not_open; accountant and manager 403 | CA-000002 available 83,684 → 79,184, pending 33 → 4,533 (hold once); engineer home available 69,967 → 65,467, pending review 3,033 → 7,533. Engineer notified (approved + custody), PM notified on submit; audit: request modified, agreement/rental/assignment/equipment added by user 1 | VERIFIED |
| W2 | Engineer petty expense (UI) → Accountant reject (UI) / approve | engineer a1, accountant a3, executive (API) | QA-E2E-02 (75) sent → reserved; accountant rejected with reason in UI → "reserved amount returned"; second approve/reject by accountant and executive 409; engineer self-approve 403. QA-E2E-03 (120) via API with the same idempotency key twice → one record (201 then 200); approved → posted | CA-000002 available 79,184 → 79,109 → 79,184 (released once); 79,184 → 79,064 on QA-E2E-03, posted 83,717 → 83,597 on approval, pending back to 4,533. Engineer notified (rejected with reason, approved) | VERIFIED |
| W3 | Engineer registers supplier → Executive approves (UI) → credit supply from Price Control → Accountant approves → partial payment request → Executive approves (UI) → Accountant sends to bank, proof, paid | engineer, executive a2, accountant | Supplier 11 PendingReview; supply with it refused (inactive); engineer review 403; Executive approved in UI. Supply 1025: 10 Bag × 240 (range 220–250, WithinRange), child item Foundation concrete; wrong unit refused. Payment PAY-001006 1,000 (idempotent); a second 1,500 request 409 over_allocation. Executive approve (UI); duplicate approve 409; engineer send-to-bank 403; confirm without proof 409 payment_evidence_required; proof uploaded (document 5, linked to the request) → Paid; repeat confirm 409 | Supplier account: recognized 2,400, paid 1,000, outstanding 1,400. Bank 794,000 → 793,000. Engineer notified approved + paid | VERIFIED (proof upload through the UI file picker: BLOCKED, done via the same API) |
| W4 | Engineer registers worker above Labor Price Control range → Executive approves once (UI) | engineer, executive a2 | 450 vs Labourer 250–400: without justification 400; with it worker 1012 PendingApproval, case 1004, not on the project. Executive "A · Approve this once" with reason (UI) → assignment created, rate history 450 | Effective rate 450 (Executive view; engineer has no workers SeeMoney, sees none). Assignment start = today − 7 (SheetForm.DaysBack, by design) | VERIFIED |

## Isolation (Phase 15, engineer)
- Engineer GET/POST on MV-2025-07 (3) and OB-2026-03 (4) project routes and on custody account 1 → 404 (6 reads, 1 write). VERIFIED.

## Next
- Restart API (backend fix E2E-06), recheck notification, merge backend branch, run Platform tests.
- Continue engineer: subcontractor contract submit, custody transfer, documents, reports, GPS (blocked). Then Accountant (a3), Driver (a4), Manager, Executive, Office, HR, Purchasing.
