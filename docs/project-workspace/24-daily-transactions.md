# Daily Transactions hub (معاملات اليوم)

One screen where a site engineer records the day's operations step by step, keeps them in a persistent daily queue,
reviews them, and submits them. **It is an entry point only**: every entry is posted by the module that owns it,
through that module's existing endpoint, exactly as if it had been typed on the module's own screen. The hub has no
ledger, computes no money, and changes no approval chain. Builds on `00-overview.md` (money rules), `03`, `04`,
`12`, `16`, `17`.

## 1. Workflow matrix (investigated 2026-12-13, backend `development` 6331893)

Legend: **Kind** is how the hub totals the entry (never mixed): `Obligation` (the company now owes someone),
`Payment` (money paid or asked to be paid), `Expense` (a cost paid on site), `Transfer` (custody movement, never an
expense), `None` (no money). **Key** = the module endpoint is idempotent by `idempotencyKey` (a resend returns the
first record and creates nothing).

| Hub type / action | Module endpoint (unchanged) | Permission (server) | Required fields | Optional | Entity + inline create | Project link | Approval / posting | Kind | Key |
|---|---|---|---|---|---|---|---|---|---|
| Workers / attendance sheet | `POST /api/projects/{pid}/labor/sheets` | workers Create | workDate (today−7..today), shift (Day/Night), ≥1 line: workerId, days (0–1.5) | overtimeHours, tradeId, workType, allocations (item portions ≤ 1), notes, submit | worker search `GET /api/workers`; create `POST /api/workers` (national id unique; same phone/name needs confirmNotDuplicate) | per line: item portions | Draft, or Submitted for review; pay computed by the server, a cost only when someone else approves | Obligation (amount computed by server) | **added here** (§4) |
| Workers / worker payment | `POST /api/workers/{wid}/payments` | payments Create | paymentDate, amount, method | reference, notes | worker | — (FIFO over the worker's approved days) | Finance payment request; the Executive decides | Payment | yes |
| Subcontractor / work entry (no payment) | `POST /api/projects/{pid}/subcontractor-work` | subcontractors Create or Edit | subcontractorId, workDate, description, pricingMethod + its quantities, rate or agreedAmount | workType, projectItemId, notes, unit/rateUnit | subcontractor search `GET /api/subcontractors`; create `POST /api/subcontractors` | projectItemId (item or sub-item) | Executive's entry approved at once, others wait for review (S1); opens the open account on first use | Obligation | yes |
| Subcontractor / payment request | `POST /api/projects/{pid}/subcontracts/{cid}/payment-requests` | subcontractors Create | funding (Company/Custody), paymentDate, amount, method | reference, notes, allocations (work picks) | subcontractor → its contract/open account on the project | contract | Company → Finance request (Executive); Custody → cash already paid, confirmed by custody Approve; never above outstanding | Payment | yes |
| Equipment / usage (no payment) | `POST /api/projects/{pid}/equipment-rentals/{aid}/usage` | equipment Create or Edit (in handler) | workDate, the agreement method's quantity (days/half-days/hours+minutes/trips/units) | operatorName, meterStart/End, notes | rental agreement on the project (machine + owner) | the agreement's item | Executive's counts at once, others wait for an approver; rate frozen by the server | Obligation | yes |
| Equipment / fuel | `POST …/equipment-rentals/{aid}/fuel` | equipment Create or Edit | fuelDate, liters, paidBy, includedInRate | pricePerLiter (money unless included), suppliedBy, channel, supplierId, notes | agreement | agreement | as usage; company-paid → equipment cost, owner-billed → owner statement | Expense (Company) / Obligation (Owner) / None (included, Other) | yes |
| Equipment / owner payment | `POST /api/equipment-owners/{oid}/payment-requests` | payments Create | amount, paymentDate, funding (Treasury / ProjectCustody / CustodyAccount), method | projectId (ProjectCustody), sourceCustodyAccountId, reference, notes, allocations | owner search `GET /api/equipment-owners`; create `POST /api/equipment-owners` | allocations over agreements | Finance request (Executive pays at once from treasury) or custody | Payment | yes |
| Supplier / purchase (supply) | `POST /api/projects/{pid}/expenses` kind=Supply | projects Create | expenseDate, channel (Custody/Credit), itemName, unit, quantity, unitPrice; Credit needs supplierId + invoiceNo | supplierId or payeeName (custody only), projectItemId, priceItemId + priceJustification, deliveryNoteNo, notes | supplier search `GET /api/suppliers`; create `POST /api/suppliers` (needs review) | projectItemId | Recorded → reviewed by someone else; above Price Control range → PriceException | Credit → Obligation; Custody → Expense | yes |
| Site expense | `POST /api/projects/{pid}/expenses` kind=Expense | projects Create | expenseDate, channel, category, amount, description | projectItemId, payeeName (custody), notes | — | projectItemId | as above; food, water and hospitality are custody-only: the capability lists them (`custodyOnlyCategories`, from `PettyExpenseRules.IsCustodyOnly`) and the wizard does not offer them on credit; the module still refuses them | Expense (Custody) / Obligation (Credit) | yes |
| Supplier / payment | `POST /api/projects/{pid}/supplier-payments` | payments Create | supplierId, paymentDate, amount, method | source (Company/Custody), custodyAccountId, reference, notes, allocations | supplier | allocations over the supplier's credit records | Finance request / custody | Payment | yes |

Investigated but **not supported in the hub (v1)**, with the reason:

| Operation | Why not in v1 |
|---|---|
| Supply request, delivery (goods receipt), supplier invoice (`/api/procurement/...`) | A delivery and an invoice belong to an approved purchase order (purchasing/storekeeper flow, not a daily site entry); a supply request is a request with no money. Kept on the Procurement screens. |
| Equipment deductions, rental extensions and extra charges | Need the agreement's change review and owner-statement context; kept on the rental account screen. |
| Custody funding request / custody return / person→person transfer | Internal custody movements (Finance/Projects custody screens). They would only be shown as `Transfer`, never as expense; left out of v1 to keep the hub free of custody ownership changes. |
| Subcontract measurements on signed contracts, manpower sheets | Contract-line measurement needs the contract's line list and review gate; the open-account work entry covers the daily case. |
| Office petty cash, vehicle fuel claims, daily reports | Not project-site obligations of the engineer's day / have their own capture flows (camera, OCR). |

## 2. How it works

```
Flutter wizard ──draft──▶ POST /api/daily-transactions/batches/{id}/entries   (server queue, no balance changes)
Submit, per entry:
  POST …/entries/{eid}/send    → permission + scope re-checked in the database, state Processing; returns the
                                 module path, the entry's idempotency key and the body carrying it
  POST <module endpoint> with that key   (same endpoint, same permission and validation as the module screen)
  POST …/entries/{eid}/result  → Posted / PendingApproval / NeedsCorrection / Failed, with the posted record id
```

- **Exactly once**: the key is created by the server with the entry and never changes. A retry of a Processing or
  Failed entry resends the same key, so the module answers with the record it already made. Posted and
  PendingApproval entries are never sent again (the server refuses `send` on them, 409 `entry_posted`).
- **No cross-module transaction**: each entry is its own module call. A failure leaves the others as they are; only
  failed entries are retried.
- **Edits after a refusal** keep the key (the module saved nothing). An entry whose outcome is unknown (network loss:
  Failed with `unknown`) can be retried but not edited or removed, because the module may already hold it.
- **Traceability**: the entry stores the module, the posted record id and route, the module's status, who posted and
  when; the posted record carries the same idempotency key.
- **Drafts change no balance**: entries are rows in `projects.DailyEntry` only. The queue totals are sums of what was
  typed, by kind, labelled as draft; the module computes every real amount (rates, pay, frozen prices).
- **Display names**: the entry keeps `labels` (the names of the worker, item, supplier… the app picked) inside its
  payload, so a resumed draft shows them again. They are never sent to the module.
- **Attachments**: the entry holds up to 10 Archive document ids (`documentIds`) and `documents-linked` marks them
  linked after posting (`PUT …/documents/{id}/links`). The app does not offer attachments in the wizard yet (v1):
  photos are still attached from the module's own screen.

## 3. Extension point (adding a type)

Server: one row in `DailyCapabilities.All` (`Projects/Features/DailyTransactions/DailyCapabilities.cs`): key, module,
action, HTTP method + route template, the permission(s) that show it, how its kind is read. Test
`DailyCapabilityTests` fails when a capability's route is not a mapped endpoint or its declared permission disagrees
with the endpoint's `RequirePermission` metadata.

App: one `DailyAdapter` in the module's own feature folder (`lib/features/<module>/daily/<module>_daily.dart`), listed
in `lib/features/daily/daily_registry.dart`: the entity picker (the module's own picker, with its inline create), the
declarative fields (`DailyField`: the module request's field names), whether it asks for a project item, local
validation, the request `body()`/`route()`, the queue summary, and `parse()` of the module's answer. The shared
`DailySubmitter` sends what the server's `send` returns and reports the answer. `daily_registry_test` fails when a
server capability has no adapter or an adapter has no server capability. A capability the server doesn't list (retired, or not permitted) is
hidden; an adapter missing for a listed capability is hidden and logged. Changing a module's form does **not**
change its adapter automatically: the adapter must be updated with it (the parity tests in §5 catch field drift on the
server side only).

## 4. Changes to modules

- Workforce `CreateSheet` accepts an optional `idempotencyKey` (`DailySheet.IdempotencyKey`, filtered unique index):
  the only target endpoint that had none. Migration `Workforce …_LaborSheetIdempotency`.
- Projects: `DailyBatch`, `DailyEntry` tables (migrations `Projects …_DailyTransactions` and `…_DailyTransactionsText`, which makes the names, description, unit, payload and module messages `nvarchar`, because Arabic text was stored as `?`), endpoints under
  `/api/daily-transactions`.
- App (Flutter): `pickPriceItem` made public in the supply form (the hub's purchase uses the same price item list).

## 5. States

`Draft` (incomplete) → `Ready` → `Processing` → `Posted` | `PendingApproval` | `NeedsCorrection` (module refused:
4xx with a reason; editable) | `Failed` (network/server error or unknown outcome; retry only).

## 6. Not supported yet (v1)

- **Attachments.** The wizard does not attach photos or files; attach them from the module's own screen. The server
  already holds `documentIds` for when the app adds them.
- **Supply purchases.** A purchase is from a supplier only. A direct purchase by payee name (no supplier) stays in the
  supply screen.
- **Equipment owner payments.** Paid from the treasury or the project custody, not from a person's custody account.
- **Module messages are in English.** A module's refusal is shown as the module wrote it. Those messages are English
  on every screen.
