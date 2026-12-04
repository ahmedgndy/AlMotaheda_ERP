# Known issues (verified, unresolved)

Source: `docs/backend-engineering-review.md` (code-verified 2026-11-01, IDs kept). Re-checked on `development`
2026-12-04 where marked ✔. Remove an entry when it is fixed and tested. "Decision" = needs the owner before code changes.

## Financial / authorization

| ID | Sev | Module | Issue | Reproduce / evidence | Status |
|---|---|---|---|---|---|
| G4 | High | Projects + Procurement | Same supplier invoice can become cost and debt twice (manual credit supply and Procurement invoice; no supplier + invoice-no cross-check) | `Projects/.../ExpenseFields.cs`, `ProcurementConfigurations.cs` | Decision |
| G5 | High | Fleet | Custody-funded rental posts `EstimatedAmount` on return while its invoices can also be paid through Finance → lessor paid twice | `RentalCustodyHold.cs`, `ReturnRentedEquipment.cs` | Decision |
| G6 | High | Workforce | Labor price range checked only at worker registration (rate edits, new rates, assignment rate, sheet override unchecked) | `UpdateWorker.cs`, `WorkerRates.cs`, `SheetForm.cs` | Decision |
| G7 | High | Subcontractors | Engineer with `payments:C` can record an Advance up to contract value via `RecordSubPayment` | `RecordSubPayment.cs` | Decision |
| G8 | High (latent) | Finance | Bank order sent before rowversion check/commit; retry could send twice. Harmless with today's mock bank | `PaymentRequestWorkflow.cs` | Fix before a real bank provider |
| — | High | Workforce | An engineer can pay a worker; 2 tests fail because of it (`WorkforceControlTests.Outsiders_and_engineers_cant_approve_pay…`, `WeeklyStatementTests.A_worker_approved_120_and_paid_100…`) | Reported failing on `development` 2026-11-01 | Decision |
| G9 | Med | Workforce | `RecordWorkerPayment` FIFO not project-scoped | `RecordWorkerPayment.cs` | Decision |
| G10 | Med | Archive | Anyone with `projects:View` can download money-linked documents | `DocumentQueries.cs` | Decision |
| G11 | Med | Fleet | Manager can create a rental agreement directly, bypassing Executive request approval | `CreateRentalAgreement.cs` | Decision |
| G12 | Med | Fleet | Custody-channel equipment costs count as paid but write no custody movement | `EquipmentCostRules.cs` | Open |
| G13 | Med | Finance | Reversal into Accountant/PayrollBatch custody skips the Block-policy check | `CustodyTransferWorkflow.cs` | Open |
| G14 | Med | Finance | `OfficeCustodyAdvance` not treated as internal transfer (possible double count in reports, suspected) | `PaymentCodes.cs` | Open |
| G15 | Med | Procurement | Invoices in Mismatch/PriceHold drop out of committed and actual cost | `CommittedCostSource.cs` | Open |
| G16 | Med | Projects | Deleting a project item ignores PR/PO lines pointing to it (later 500 in price decision) | `DeleteProjectItem.cs` | Open |
| G17 | Med | Fleet | Positive rental invoice adjustment not checked against the agreement commitment | `AdjustEquipmentCost.cs` | Open |
| G18 | Med | Platform | Outbox: unexpected exception never counts an attempt → poison batch retried forever (suspected) | `OutboxDispatcher.cs` | Open |
| G19–G27 | Low | Host/Office/Platform | Proxy ranges, office token-only permission checks, lock timeouts → 500, push-token takeover, security headers/Swagger in production | review §G | Open |

## Database / performance (measured on demo data, statement counts)

| ID | Sev | Issue | Evidence | Status |
|---|---|---|---|---|
| D3 | High | `GET /api/custody-monitor`: ~17 SQL statements per custody account (87 for 5) | `CustodyMonitorEndpoints.cs:150-154` loop ✔ | Open |
| D4 | Med | Custody transfers (76 stmts / 15 rows), custody accounts (58 / 5), payroll batches: N+1 | ✔ code unchanged since review | Open |
| D2 | Med | Treasury/custody balances load every row and sum in memory, inside the lock | `CustodyLedger.cs:81-98,157` ✔ | Open |
| D1 | Med | `finance.LedgerEntry` has no unique index on its posting source | `FinanceConfigurations.cs:145-152` ✔ (non-unique only) | Open |
| D5–D10 | Med | Supplier/subcontractor accounts, expense summary, `SUP-ACCOUNT` and vehicle reports, report engine load whole histories and page in memory | review §D | Open |
| D11–D12 | Low | No transient retry/command timeout; no retention for outbox/notifications | review §D | Open |

## Operational
- GitHub `main` (both repos) is behind what production runs; local `main` is 41 commits ahead of `origin/main`
  (backend). Nothing pushed without approval.
- Production has `SWAGGER_ENABLED=true` (handover R7).
