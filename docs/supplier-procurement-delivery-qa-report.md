# Supplier procurement, supply tracking, delivery and payment — implementation and QA report

Date: 2026-11-02. Branch `feature/project-supplier-procurement` in both repositories, cut from local `development`
(backend `7874384`, Flutter `57e54a1`). Nothing merged, pushed or deployed.

Labels used below: **Implemented** (code written), **Tested** (an automated test exercises it and passed),
**Verified** (seen working end to end in the running app on a QA database), **Partially verified**, **Blocked**,
**Not tested**.

## 1. Existing architecture reused

Nothing here is a second purchasing, pricing, payment or accounting system. Each need maps onto what already existed:

| Need | Reused | What was added |
|---|---|---|
| Supply request | Procurement `Requisition` (PR) | `Kind` (`Purchase`/`Supply`), `SupplierId`, idempotency key; lines carry the Price Control item, the supplier's proposed price and a price snapshot (range id, min/max/reference, check result, variance %, price case) |
| Central Price Control | Projects `IPriceControl` (`CheckAsync`, `OpenExceptionAsync`, `StatesAsync`, `WithdrawExceptionsAsync`) and the `Projects:PriceCheckPolicy` | new case source `SupplyRequestLine` and its `IPriceExceptionSource` (writes the decision into the request history and tells the requester) |
| Approved order | Procurement `PurchaseOrder` (issued at approval, same numbering, revisions, cancel) | funding source columns + `PurchaseOrderFundingChange` history |
| Delivery | Procurement `GoodsReceipt` (GRN) | inspection: `Status` (PendingInspection/Accepted/PartiallyAccepted/Rejected), accepted quantity per line, inspector, note, row version, idempotency key |
| Invoice / obligation | Procurement `SupplierInvoice` 3-way match → `IInvoicePosting` → Projects `ProjectExpense` (approved credit record on the sub-item) | the match now uses **accepted** quantity instead of received |
| Payment | Projects `RecordSupplierPayment` → Finance `PaymentRequest` (Executive decides; evidence required at confirm; `SupplierPaymentSource` writes the payment once) | the request must follow the order's funding source; project-custody payments (`FromProjectCustody`) |
| Engineer custody | Projects `ICustodyLedger` (`CanHold`, `Balance`, `Hold`/`Post`/`Release`) | source type `SupplierPaymentRequest` |
| Accountant/Executive custody | Finance custody accounts, `CheckCustodySourceAsync`, `SourceCustodyAccountId` | — |
| Supplier account | `GET /api/suppliers/{id}/account` (projects See money), `ISupplierOrders` | supply totals, per-order-line supply history, supply requests |
| Supplier directory | supplier list, supply agreements, records, orders | `GET /api/suppliers/my-projects`, `GET /api/suppliers/{id}/project-profile` |
| Notifications | `BusinessNotices.Notify` (outbox, after commit, never the actor, recipients deduplicated) | 8 notice types |
| Units | `MeasurementUnits` + Price Control `PriceUnit` catalog | `Carton`, `Bucket` (both lists, every unit CHECK, insert-if-missing seed) |

## 2. Backend changes

Commits on `feature/project-supplier-procurement`: `8c7c92a` (feature + migrations + tests).

- `Procurement/Features/SupplyRequests/SupplyRequestEndpoints.cs` — create, list/get, approve (with funding, issues
  the order), reject, change funding (`FundingRules` validates every source on the server).
- `Procurement/Features/SupplyRequests/SupplyRequestViews.cs` — batch views; `SupplyStages` (pure) derives the stage.
- `Procurement/Features/Receipts/ReceiptEndpoints.cs` — idempotent receipts, duplicate delivery-note guard,
  inspection endpoint, delivery notices.
- `Procurement/Features/ProcurementRules.cs` — `ReceiptTotals` (delivered/accepted/pending summed in SQL), order
  receipt state from accepted quantities.
- `Procurement/Data/*` — entity and configuration changes; `Integration/SupplierOrders.cs` — contract additions.
- `Finance` — `PaymentRequest.FromProjectCustody` (+ CHECK), no treasury check and **no Finance ledger entry** for a
  project-custody payment, `IPaymentSource.OnClosedAsync` (default no-op) called once on Rejected/Cancelled.
- `Projects` — `SupplierDirectory.cs`, supply history in `SupplierAccounts.cs`, funding enforcement and custody
  hold in `RecordSupplierPayment.cs`, post on settle and release on close in `SupplierPaymentSource.cs`, release on
  void in `VoidSupplierPayment.cs`, problems `funding_source_mismatch`, `custody_insufficient`/`custody_busy`.
- `Access` — Accountant gets procurement **Create** (default `VCAF`).

Migrations (all generated, made `internal`, checked on a fresh SQL Server database):

| Module | Migration | Notes |
|---|---|---|
| Procurement | `SupplyRequestsFundingInspection` | existing receipts back-filled as Accepted in full (inspected by their recorder), so existing invoices and committed figures are unchanged |
| Finance | `PaymentFromProjectCustody` | column default `0`, CHECK |
| Projects | `CartonBucketAndSupplyPriceCases` | unit CHECKs widened, price-case source CHECK widened, price units inserted only if missing |
| Subcontractors | `CartonAndBucketUnits` | contract item unit CHECK widened |
| Access | `AccountantsRequestSupplies` | permission 92 to role 5, insert-if-missing |

New endpoints (all behind a permission, listed in the "every endpoint needs a token" theories):
`POST/GET /api/procurement/supply-requests`, `GET …/{id}`, `POST …/{id}/approve`, `POST …/{id}/reject`,
`POST /api/procurement/purchase-orders/{id}/funding`, `POST /api/procurement/goods-receipts/{id}/inspect`,
`GET /api/suppliers/my-projects`, `GET /api/suppliers/{id}/project-profile`.
Changed: receipts (idempotency, inspection), invoices (accepted only), supplier account (supply history), supplier
payments (funding source), payment requests (`fromProjectCustody`).

## 3. Flutter changes

Commits: `a3e4989` (screens), `970029d` (fixes found in live QA).

- `features/procurement/models/supply_models.dart`, supply methods and providers added to the existing
  `ProcurementApi` (no new API service).
- `features/procurement/presentation/supply_pages.dart` — supply requests list (tab "طلبات التوريد" in Purchasing and in
  the project's suppliers section), form (price-list material picker — no free text — sub-item picker, unit beside
  quantity, reference price and range, variance, above-range warning, estimated total), detail page (workflow
  steps, ordered/delivered/accepted/waiting/rejected/remaining with the unit, accepted and undelivered values, order,
  funding, receipts, invoices, paid, remaining payable, history) and actions shown only when the server's `can`
  allows: approve with funding, reject, record delivery, inspect, change funding, request payment.
- `features/procurement/presentation/supplier_directory_pages.dart` — "موردو مشروعاتي" and the supplier's project
  profile (no balances; the company account button only when the server says `canSeeAccount`).
- Supplier account: new "أوامر التوريد" section (supply totals, current vs historical dealings per order line).
- Notifications open the supply request, the receipt or the order; Arabic/English strings (`supply_strings.dart`);
  units Carton/Bucket.
- Nothing is added up on the phone: every figure is the server's; a null amount (no See money) is shown as absent,
  not zero.

## 4. Supply request workflow

1. **Create** (engineer or accountant; procurement Create; project in scope, not completed). Required: supplier
   (active, not a fuel/equipment supplier), Price Control item (active; unit must be a supply unit), main item and a
   sub-item of it on the same project, quantity > 0, supplier price > 0, client idempotency key. The unit is the
   price item's unit; the server computes every amount (`quantity × price`, to the piastre).
2. **Price check** against the supplier's or general range on the day: the result, range and variance are stored on
   the line (a later range never changes them). Above the range: policy `Block` refuses (409 `price_above_range`);
   `ExecutiveApproval` opens a price case (Executive alerted by Price Control); `Warn` only warns. The submit notice
   carries the warning.
3. **Review**: one decision by an Accountant or the Executive (procurement Approve), never the requester
   (409 `own_record`), only while Submitted (409 `invalid_status` — a second approval is refused), and only once any
   price case is approved (409 `price_exception_pending`/`price_exception_rejected`). Engineers and managers get 403
   (`supply_reviewer_required`); the project manager is notified for information. No multi-step approval: the
   existing PR policy (manager → accountant) stays for Purchasing's requisitions only.
4. **Approve** = choose the funding source (section 5) → the purchase order is issued in the same transaction at the
   approved quantity, unit and price, on the sub-item, with the funding source; the request becomes `Ordered`.
   Nothing is delivered, owed or paid.
5. **Reject** with a reason: kept with its history; open price cases withdrawn; requester notified with the reason.

Stages shown (derived, not stored twice): PendingReview, Rejected, Cancelled, Ordered, PartiallyDelivered,
FullyDelivered, Invoiced, PartiallyPaid, FullyPaid.

## 5. Funding source selection rules

| Kind | Must name | Server checks | Who may later ask to pay |
|---|---|---|---|
| `ProjectCustody` | holder user | active user; active member of this project (`ICustodyLedger.CanHoldAsync`) | only the holder, in cash; the amount is held on the custody when asked, posted when paid, released when rejected/cancelled/voided |
| `FinanceCustody` | custody account + holder | active Accountant/Executive; account exists, active, ledgered by Finance and held by that user (`CheckCustodySourceAsync`) | only the holder, in cash from that account |
| `Treasury` | nothing | — | anyone with payments Create; the Executive decides |

The client's ids are never trusted: each is re-checked at approval and again at payment. The source is stored on the
order with who/when, and every change is kept in `PurchaseOrderFundingChange`. A change needs an active Executive
(re-checked in the database) and a reason, and is refused once money is paid or held on the order
(409 `funding_locked`). Choosing a source is not a payment: nothing moves until a payment request is paid.

## 6. Delivery and partial receiving workflow

- Any number of receipts per order; each keeps date, delivery note, recorder, lines and its own status.
- Recorded by a member of the project team (site Create) or an Executive. Refused: zero/negative quantity, more than
  ordered − accepted − waiting (409 `exceeds_ordered`), a closed/cancelled order, the same delivery note twice on an
  order (409 `receipt_exists`); the same idempotency key returns the first receipt.
- **Inspection** by the project manager, an Accountant or the Executive, never the recorder: accepted ≤ delivered per
  line; status Accepted / PartiallyAccepted / Rejected; inspected once (409 `invalid_status`). Rejected quantity is
  due again.
- Remaining = ordered − accepted − waiting for inspection. The order is PartiallyReceived while anything is accepted
  or waiting, Received only when everything is **accepted**.
- Totals are always summed from the receipt lines; nothing is overwritten.
- A different quantity than ordered goes through the existing order revision (procurement Edit; quantities can't go
  below what is accepted or waiting).

## 7. Supplier account implementation

`GET /api/suppliers/{id}/account` (projects See money: Executive, Accountant, Manager) keeps its four headline
figures apart — approved obligations (`creditRecognized`/`recognized`), paid, outstanding, pending payment requests —
and adds:

- `supplyTotals`: ordered value (commitment), accepted value, undelivered value, approved invoices, paid, supply
  requests waiting for review (count/value), current/settled orders;
- `supplyOrders`: per order line — project, main › sub-item, material, unit, ordered, delivered, accepted, waiting,
  remaining, unit price, order value, accepted/remaining value, invoiced quantity/amount, paid, invoice status,
  payment status, order status, funding kind, dealing (`Current` until accepted in full, invoiced in full and paid;
  then `Settled`);
- `supplyRequests`.

Balances still come only from approved records and posted payments; pending requests and unaccepted deliveries never
enter them.

## 8. Payment and approval workflow

- Engineer, Accountant, Project manager: payments Create → request (Submitted) → an Executive approves/rejects →
  paid only with proof of payment attached (`payment_evidence_required`) → `SupplierPaymentSource` writes the payment
  once → supplier paid/outstanding move.
- Executive: creates and decides their own request (existing rule; no second Executive).
- Funding: the request must match the order's source (409 `funding_source_mismatch`; custody sources only in cash,
  only by the holder). Records from orders with different sources can't share a request.
- Project custody: `FromProjectCustody` request + Pending custody entry at submission; Posted on payment; Released on
  rejection/cancellation (`OnClosedAsync`) or void. Policy `Projects:CustodyBalanceCheck=Block` refuses a hold beyond
  the balance (409 `custody_insufficient`).
- No Finance ledger entry for a project-custody payment: the treasury already recorded the money when the custody was
  funded, so the same cash is never charged twice. Finance custody and treasury payments post to the ledger as before.
- Partial payments, idempotency (same key → same request), over-allocation (unpaid − held) and double posting are
  guarded by the existing rules, now exercised on supply orders.
- Advance payments before delivery: **not built** (no invoice → no payable record → nothing to allocate). See §13.

## 9. Project-cost integration

One business transaction, one cost row: the posted invoice line becomes the approved credit `ProjectExpense` on the
sub-item; the supplier account, the items ledger, the project summary and the payment all read that row. Before
invoicing, an open order shows only as **committed** (existing `CommittedCostSource`), never as cost or debt.
Example (live QA, §11.3): ordered 2,000,000 (commitment); accepted 800,000; undelivered 1,200,000; invoiced 800,000
(cost and payable); paid 500,000; outstanding 300,000.

## 10. Role visibility and authorization

| Role | Supply requests | Delivery | Review / funding | Supplier money |
|---|---|---|---|---|
| Engineer | create; list/see own project's; amounts on own requests | record (team member) | no (403) | directory/profile only; company account 403; own order's invoiced/paid/outstanding on own request |
| Accountant | create (new Create grant), review | inspect | approve/reject, funding | full account |
| Project manager | see (notified) | record, inspect (manager of the project) | no (403 `supply_reviewer_required`) | full account (projects See money) |
| Executive | all | record, inspect | approve/reject, funding, change funding | full account |

Project scope is enforced on every read and write (404 outside scope); an engineer opening a supplier with no dealing
on their projects gets 404.

## 11. Automated and manual test results

### 11.1 Backend automated (Testcontainers SQL Server, one project at a time)

RESULTS_TABLE

New tests: `Procurement.Tests/Database/SupplyWorkflowTests.cs` (2 SQL Server flows covering scenarios 1–6),
updated `ProcurementFlowTests` (inspection before invoicing), `ChainTests` (Integration), security theories (7 new
Procurement routes, 2 new supplier routes), schema/migration lists (5 modules), permission catalog counts.

### 11.2 Flutter automated

- `flutter analyze`: no issues.
- `flutter test -j 2` (whole suite, after the QA fixes): **581 passed, 0 failed** ("All tests passed!").
- New/updated: `test/features/procurement/supply_models_test.dart` (5 tests: quantities/funding parsing, hidden
  money is null not zero, funding choice payloads, engineer profile visibility, supplier account supply history) and
  `notification_route_test.dart` (supply notices route to `/procurement/supply/:id`).
- Widget/golden tests for the new screens: **not written**; the screens were checked live (11.3).

### 11.3 Manual (live app on an isolated QA database)

Environment: this branch's API on `https://localhost:7410` against a fresh `AlMotahedaErp_SupplierQA2_Demo`
(all migrations applied from scratch: Projects 23, Procurement 3, Finance 10, …), this branch's Flutter web build on
`http://localhost:8210`, QA-only accounts and records created in this session (`qa.supply.*@almotaheda.test`,
project `QA-SUP-01`). The shared demo database `AlMotahedaErp_Five2_Demo` was **not** touched.

| Step | Who | Result |
|---|---|---|
| Directory before any dealing | engineer | empty (server lists only associated suppliers) — **Verified** |
| New supply request: price-list picker, sub-item picker, unit (طن), reference 40,000 and range 38,000–42,000, variance, above-range warning (seen with a mistyped price), estimated 2,000,000 | engineer | **Verified** |
| PR-000001 submitted, PendingReview, no review buttons for the engineer | engineer | **Verified** |
| Directory now lists the supplier, project, material, "1 of your requests open", no balances | engineer | **Verified** |
| Approve with funding: project custody, holder from project members | accountant | PO-000001 issued; ordered value 2,000,000; accepted/owed/paid 0 — **Verified** |
| Over-delivery 51 t | engineer | refused by the server (`exceeds_ordered`) — **Verified** |
| Delivery 20 t | engineer | PartiallyDelivered; ordered 50 / delivered 20 / accepted 0 / waiting 20 / remaining 30; no inspect button for the recorder — **Verified** |
| Inspect, accept 20 | accountant | accepted 20, accepted value 800,000, undelivered 1,200,000, owed still 0 — **Verified** |
| Invoice 20 t × 40,000 | accountant | posted; commitment 1,200,000 — **Verified** |
| Payment request 500,000 (cash from custody shown, method locked) | engineer | PAY-000001; paid still 0 — **Verified** |
| Approve-and-pay without proof | executive (API) | 409 `payment_evidence_required` — **Verified** |
| Proof uploaded, approve-and-pay | engineer upload, executive (API) | Paid once; custody statement one Posted −500,000; Finance ledger empty — **Verified** |
| Second request 100,000; same key again; 200,001 | engineer (API) | 201; 200 same request; 409 `over_allocation` — **Verified** |
| Accountant asks on the custody-funded order | accountant (API) | 409 `funding_source_mismatch` — **Verified** |
| Executive rejects PAY-000002 | executive (API) | Rejected; hold released (no longer in the custody statement); nothing paid; ledger empty — **Verified** |
| Supplier account (UI) | accountant | 800,000 approved / 500,000 paid / 300,000 outstanding / 0 pending; supply section 2,000,000 / 800,000 / 1,200,000 / 800,000 / 500,000; order "current", partly invoiced, partly paid — **Verified** |
| Company account | engineer (API) | 403 — **Verified** |

Bugs found in live QA and fixed (`970029d`): server errors showed the English title (wrong string prefix), receipt
badge showed `status.Accepted`, funding options showed "…", the payment reference field reused the delivery-note
label. Observed, not changed: re-opening the same in-app route in an already open tab doesn't refetch (pull to
refresh does; same as the other procurement pages).

## 12. Financial reconciliation results

From the SQL Server test (`SupplyWorkflowTests`) and the live QA database, the same transaction read from every place:

| Place | Value |
|---|---|
| Supply request / order | ordered 50 t × 40,000 = 2,000,000 (commitment) |
| Receipts | 20 + 30 t delivered and accepted (test); 20 t (live) |
| Invoice → supply record (project cost on the steel sub-item) | 800,000, one record |
| Supplier account | credit 800,000, paid 500,000, outstanding 300,000, pending 0 |
| Supplier payments | one payment 500,000 |
| Payment requests | PAY-1 Paid 500,000; PAY-2 Rejected (100,000) |
| Engineer project custody | one Posted −500,000 (PAY-1); PAY-2 hold Released |
| Finance ledger | no entry for either (the custody was funded from the treasury earlier) |
| Projects ledger / items | 800,000 on the steel sub-item (approved, once) |

No amount is counted twice: the order value never enters cost or debt; the invoice is the cost and the debt (one row);
the payment reduces the debt once and the custody once.

## 13. Remaining blockers and untested scenarios

- **Advance payments / supplier credit before delivery: not built.** The existing model pays only approved records;
  an advance needs an owner decision on how it is booked (supplier credit vs. prepaid expense). Payment beyond
  eligible obligations is refused.
- Supporting documents on supply requests and receipts: no attachment model on procurement documents (existing
  limitation). Payment evidence works through the existing archive link.
- Units: only codes in the shared unit list can be supplied; a price unit created later in the catalog with a new
  code is refused for supplies (`unit_not_supplied` style validation) until it is added to the list.
- Unit conversion between different units is not offered (comparisons are only in the price item's unit, as before).
- Project manager endorsement before the Accountant/Executive decision: not added (single review by design).
- Executive's "approve with price change" on a supply price case is recorded but does not rewrite the proposed price.
- Delivery photos: not supported (no attachment model).
- Not tested: offline behaviour of the new screens (all actions are online-only), mobile devices, the FinanceCustody
  funding path end to end in the UI (server rules tested via the approval validation only), funding change in the UI.
- Concurrency: guarded by project app locks, row versions and unique keys; no dedicated race test was added.
- Interaction with unmerged branches `fix/treasury-outflow-lock`, `fix/invoice-price-hold-race`,
  `fix/subcontract-void-cash-payment` (they touch the same Finance/Procurement files): expect merge conflicts in
  `PaymentRequestWorkflow.cs` and `InvoiceEndpoints.cs`; not resolved here.
- QA databases left on the local SQL container: `AlMotahedaErp_SupplierQA_Demo` (abandoned half-seeded after a
  rate-limit stop) and `AlMotahedaErp_SupplierQA2_Demo` (the QA run). Both are local, QA-only; drop them when no
  longer needed.

## 14. Git branch and status

| Repo | Branch | Commits (on top of `development`) | Pushed / merged |
|---|---|---|---|
| Backend `AlMotaheda_ERP` (worktree `.claude/worktrees/supplier-procurement`) | `feature/project-supplier-procurement` | `8c7c92a` feature; follow-up commit with this report and the schema-test fix | **No / No** |
| Flutter `al_motaheda_erp_flutter` (worktree `.worktrees/supplier-procurement`) | `feature/project-supplier-procurement` | `a3e4989` feature, `970029d` live-QA fixes | **No / No** |

Nothing deployed. The unmerged branches `fix/treasury-outflow-lock`, `fix/invoice-price-hold-race`,
`fix/subcontract-void-cash-payment` and `review/backend-engineering-review` were not touched. No reset, clean or
branch deletion was used.
