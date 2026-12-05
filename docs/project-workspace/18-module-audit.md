# 18. Module audit against the 15-phase master task (2026-10-26)

Branch `feature/erp-module-audit`, cut from local `development` (backend `78e464f`, Flutter `4cde059`).
This file is the audit result and the record of what this round changed. Business rules stay in their area docs;
open questions are in `07-decisions.md` §2.

**How each status was established.** *Verified* means implemented, enforced on the server, **and** covered by a
test named here. *Partial* means part of the requirement exists. *Absent* means nothing in code. The audit read
the code of every module (not the docs alone); the tests this round ran are listed in §6, and anything not run is
marked as not run.

## 1. System map (phase 1)

| Module (schema) | Owns | Flutter entry |
|---|---|---|
| Access (`access`) | users, roles, permissions (19 modules × V/C/E/A/F) | `/users`, `/roles` |
| Projects (`projects`) | projects, members, BOQ items, budgets, expenses/supplies, suppliers, supplier payments, custody (project), Price Control, daily reports, **client contract and certificates (new)** | `/projects/:id/**` sections |
| HR (`hr`) | employees, requests, referrals, salary sheets | `/hr/**` |
| Workforce (`workforce`) | workers, trades, daily sheets (فريق اليوم), settlements, payments, corrections | project `workers` section, `/workers` |
| Subcontractors (`sub`) | subcontractors, contracts, items, measurements, manpower, variations, amendments, versions, payments | project `subcontractors` section |
| Fleet (`fleet`) | vehicles, drivers, GPS, claims, **equipment** register, assignments, costs, rentals | `/fleet/**`, project `equipment` section |
| Archive (`docs`) | project documents and links to records | project `documents` section |
| Office (`office`) | office petty cash | `/office/**` |
| Procurement (`proc`) | requisitions, RFQ, POs, receipts, supplier invoices | `/procurement/**` |
| Reports (`rpt`) | report engine | `/reports/**` |
| Finance (`finance`) | treasury, custody accounts and transfers, payment requests, payroll batches, ledger | `/finance/**` |
| Platform (`platform`) | audit trail, outbox, notifications, devices, backups | notifications/inbox tabs |

Flutter calls no endpoint that the backend lacks (all ~200 client paths checked against `Map*` routes). Backend
endpoints with no screen: `/audit-entries`, `/ledger`, `/period-closes`, custody adjustments, payroll batches,
HR payroll inputs, procurement policy, backups, expense/equipment-cost adjustments, subcontract versions.

## 2. Architecture decisions (phase 1)

| # | Decision | Why |
|---|---|---|
| M1 | **Equipment stays in Fleet** (its own asset module), not in Projects | One register for owned and rented machines that move between sites; costs name the project and the work item (F1). Moving it would duplicate the register and its custody/claims chain |
| M2 | The **client contract and client certificates live in Projects**, guarded by the existing `income` permission module | The contract belongs to the project (1:1). `income` was seeded (Executive VCEAF, Accountant VCEF, Manager V) but unused; using it gives "Accountant, Executive and explicitly permitted users" without a new role |
| M3 | Contract terms in their own table `projects.ProjectContract`, not on `Project` | `Project` keeps its "no money" invariant (D1/G1); the value is read only with income See money |
| M4 | **Change control stays per record type** (expense adjustments, price changes, labor corrections, subcontract amendments, rental changes), plus a new **contract change request** | A generic "edit anything" request can't re-run each record's own money checks on approval. Each slice already has the Executive decision, the no-self-approval rule and history |
| M5 | Extensions are records (`ProjectExtension`), never an edit of the duration | Audited history, and the planned completion = handover + duration + approved extensions |
| M6 | Certificate evidence = Archive documents linked to `ClientCertificate` | Reuses the archive (typed files, idempotent uploads); certificate documents get the same income See money gate |

## 3. Status per phase

### Phase 2: project metadata and client certificates
| Requirement | Before | Now | Evidence / test |
|---|---|---|---|
| Contract number | Verified | unchanged | `Project.ContractNo` |
| Funding source, supervising authority, assignment order no./date/value, contract date, duration, site handover | Absent | **Verified** | `Data/ProjectContract.cs`; `Features/Contract/ContractEndpoints.cs`; `ClientContractTests.The_manager_asks_an_executive_decides…` |
| Planned completion with extensions, audited history | Absent | **Verified** | `ContractSchedule.PlannedCompletion`; `ContractRulesTests`; `ClientContractTests.An_extension_moves_the_planned_completion…` |
| Client certificates (مستخلصات) with review history | Absent | **Verified** | `ClientCertificate`, `ClientCertificateEvent`; `ClientCertificateEndpoints.cs`; `ClientContractTests.Certificates_are_reviewed_by_someone_else…` |
| Cumulative certified vs remaining, overrun flagged never clamped | Absent | **Verified** | `CertificateFigures.Compute`; `ContractRulesTests.Certifying_past_the_contract_value…` |
| Evidence | Wrongly linked (category `PaymentCertificate` visible to every project viewer) | **Verified** | `LinkedEntityType.ClientCertificate`; `DocumentQueries.Live(…, seesIncome)`; `DocumentQueryTests.Without_income_see_money_certificate_documents_are_left_out…` |
| Only Accountant, Executive, explicitly permitted — on the server | Absent | **Verified** | every certificate endpoint: income View + See money; `ContractApiSecurityTests.Client_certificates_need_income_see_money…` |

### Phase 3: change control
- Verified per slice (see M4). Self-approval refused on ~25 approval endpoints (list in the audit notes); **budget
  approval by its author was the one gap: now refused** (`ApproveBudget.cs`, `BudgetWorkflowTests.An_executive_never_approves_a_budget_they_drafted`).
- Hard deletes: projects are soft-deleted to a 90-day Recycle Bin and removed only when nothing anywhere references them; documents soft-deleted; project items and contract items deleted only when
  nothing references them. **Open:** a Procurement quotation (a priced offer) is hard-deleted while the set is with
  Purchasing (`QuotationEndpoints.cs` `db.Quotations.Remove`), see question Q7.
- Project edits: the Executive **or the project manager** edits the project form directly (`ProjectRules.Edit`).
  The contract terms are now Executive or income Edit only, everyone else asks (question Q1 for the project form).

### Phase 4: BOQ
Verified: two-level items, recognized/paid/outstanding per item by source, budget per item, drill-down
(`/items/{id}/cost-breakdown`), roll-up without double counting (`ItemTreeTests…count_each_record_once`,
`ProjectReconciliationTests`). Partial: **committed** at item level adds contract lines (no variations, includes
unsigned drafts) while project level uses contract value − executed, so Σ items ≠ project committed; **pending**
is a count, not an amount; **remaining** = budget − actual ignores commitments. See Q3.

### Phase 5: subcontracts
Verified: link to BOQ items, freeze once signed with Executive-only amendments and version snapshots, partial
payments, company or custody source debited once (unique indexes), payments above value refused, self-approval
refused. Partial: a signed line's BOQ link can still be moved (`LinkContractItem`, by design: "changes no money",
Q4); a variation writes no version snapshot; two payment paths (`RecordSubPayment`, `SubPaymentRequests`) with
different caps.

### Phase 6: suppliers and purchases
Verified: one supplier identity (Procurement and Fleet use `projects.Supplier`), invoices post as supply cost once,
Price Control on invoices and on project supplies. **Fixed:** a purchase from a Fuel or Equipment supplier is now
refused at quotation and PO (`use_equipment_costs`) and at posting, as Projects already did (F3): otherwise the
cost counted in Fleet **and** as supply (`ProcurementFlowTests`). Partial: no price check at PO issue/revise (only
at invoice), purchase lines may skip the BOQ item, no cross-project material report.

### Phase 7: workers
Verified: daily team, weekly statement, partial payments (120 approved, 100 paid, 20 left:
`WorkforceControlTests…approved_120_and_paid_100…`). **Absent:** a wage range per trade and the range-change
request (rates are free within 0–100,000), weekly digest notification. See Q5, Q6.

### Phase 8: equipment
Verified: owned vs rented, extensions decided by someone else, operating costs with Price Control, expected vs
actual return. Double counting closed for Projects expenses (F3) and now for Procurement (phase 6 fix). Minor
duplication: register-level `EquipmentRental` terms and per-stay `EquipmentRentalAgreement`.

### Phase 9: assignment changes
Verified: ending a membership removes access at once (same token) and keeps the row
(`MembershipTests.Ending_a_membership_removes_access_at_once…`). No code moves custody on removal (verified by
reading `EndProjectMember`); **no test pins it yet**.

### Phase 10: monitoring and audit
`GET /api/audit-entries` exists (filters, paging, Executive only). Business audit (AuditEntry, same transaction),
operational observability (logs, health) and business alerts (per-module alert tables → outbox) are separate.
Gaps: the seeded `monitoring` permission is unused (Q8); no audit screen in the app; no metrics; filters on
`Module`/`Action` have no index and `statusAfter` is a `LIKE '%…%'` scan.

### Phase 11: notifications and performance
Notifications are written by the outbox after commit and deduplicated by `UX_Notification_Source`: verified.
Low-risk exceptions: `BackupRunner` uses a fresh key per failure; office low-balance alert check-then-set. A batch
that fails to save stalls the outbox without counting attempts (medium).

Performance, by reading (no load measured, so **nothing changed**): N+1 in payroll batch list/report
(`PayrollBatchEndpoints.cs:167`, `CustodyReports.cs:216`), one GPS query per vehicle in the vehicle report,
per-project loops in the supplier/subcontractor/fleet reports, the expense list loading every settlement row for
its summary, the office ledger paged in memory, audit COUNT and LIKE on an unbounded table. Fix when a real
project's data shows the cost.

## 4. End-to-end chains (phase 12)
| Chain | Test |
|---|---|
| Contract terms → change request → Executive → planned completion with extension | `ClientContractTests` (2 tests) |
| Certificate → return → correct → approve → cumulative and overrun | `ClientContractTests.Certificates_are_reviewed…` |
| Requisition → PO → receipt → invoice → supply cost counted once → paid | `ProcurementFlowTests`, `TreasuryChainTests` (existing) |
| Daily team → approval → weekly statement → partial pay | `WorkforceControlTests`, `WeeklyStatementTests` (existing) |
| Subcontract → sign → measurement → payment from custody posted once | `EngineerWorkspaceTests` (existing) |
| Equipment rental → extension → return → cost on its item once | Fleet rental tests, `ItemTreeTests…equipment cost once` (existing) |
| Member ended → access gone, history kept | `MembershipTests` (existing) |

## 5. What this round changed
Backend:
- New: `Projects/Data/ProjectContract.cs`, `Data/Configurations/ContractConfigurations.cs`,
  `Data/ProjectsDbContext.Contract.cs`, `Features/Contract/{ContractRules,ContractEndpoints,ClientCertificateEndpoints}.cs`,
  `Common/{ContractProblems,ProjectsLog.Contract}.cs`, migrations `ProjectContractAndClientCertificates` (Projects)
  and `ClientCertificateDocumentLinks` (Archive).
- Archive: certificate documents (category `PaymentCertificate` or linked to a `ClientCertificate`) are hidden
  from callers without income See money on every read and refused on every write.
- Procurement: Fuel/Equipment suppliers refused at quotation, PO and posting (`SupplierRef.CostsInSiteEquipment`).
- Budgets: an Executive can't approve a budget they drafted (`own_record`); the older demo seed drafts as the PM.

Flutter: `lib/features/contract/**` (contract terms, change request, extensions, certificates; certificates shown
only with income View + See money), section `contract` in the money group, strings in both languages.

## 6. Tests run this round (2026-10-27, Testcontainers SQL, one project at a time)
| Suite | Result |
|---|---|
| Projects (unit + API + database) | 875/875 passed |
| Archive (unit + API + database) | 218/219 first run; the failure was this round's test expecting category counts out of enum order, fixed; `DocumentArchiveTests` rerun 10/10 |
| Procurement (unit + API + database) | 96/96 passed |
| Api.Tests (architecture, authorization) | 34/34 passed (non-database) |
| Flutter `flutter test` / `flutter analyze` | 376/376 passed / clean |

**Not run:** Integration tests and the other module suites (unchanged modules). The parallel QA session reports
Finance (2) and Office (2) database tests failing identically on `development` and production `ef9b488`: pre-existing,
not touched here.
