# 23. Supplier account, supplied items and supplier payments

Most of the supplier domain already existed; this delivery connects it on one account and closes the payment-rule
gaps. Nothing here is a second purchasing, pricing or accounting system.

## What each piece is (existing, reused)

| Need | Where it lives |
|---|---|
| What a supplier supplies, per project work item (main › sub-item), unit, agreed quantity and price | Supply agreements (`/api/projects/{pid}/supply-agreements`) |
| The supplier's offered prices, history, units, review | Central price control: supplier-specific `PriceRange` rows on a `PriceItem` (its `PriceUnit`), Pending → Approved/Rejected, every range kept |
| Ordered (commitment) | Procurement purchase-order lines (`ISupplierOrders`): `Committed`, never owed |
| Delivered and recognized | Supply records (`ProjectExpense` kind Supply): quantity × unit price stored on the record (the price snapshot), approved once; `PendingReview` until then |
| Invoiced / owed | Approved credit records: `CreditRecognized`, `Outstanding` = credit − posted payments |
| Paid | Supplier payments written only when Finance posts the payment request (`SupplierPaymentSource`) |

A supply is counted once: the record is the project cost, the supplier debt and the ledger line; Procurement's
receipts and invoices post into these same records.

## Supplier account (`GET /api/suppliers/{id}/account`, projects See money)

Adds to the existing totals, per-project figures and ledger:

- `pendingPayments` (total and per project): what open payment requests (Submitted, Approved, SentToBank, Failed)
  hold on the supplier's records. Shown apart; `outstanding` drops only when a payment is posted.
- `dealing` per project: `Current` while an active agreement, an order not invoiced, a record to review, money owed or
  a payment on its way exists there; `Settled` otherwise. Each project on its own; nothing is hidden or deleted.
- `prices`: the supplier's price ranges (item, unit, min/max/reference, validity, status), newest first.
- `agreements`: its supply agreements on every project the caller sees.
- `workItems`: the project items it deals on, with their main item.

## Payments (who asks, who decides)

| Who asks | Permission | Then |
|---|---|---|
| Accountant | payments Create (default) | Submitted → an Executive approves/rejects → posted once when paid |
| Project manager | payments Create (**new default**) | same |
| Engineer | payments Create (**new default**, View not included) | same; asks only from the records they can list (their own), whose outstanding they now see |
| Executive | payments Create + Approve | creates and decides it **themselves** (approve or approve-and-pay); no second Executive, nobody else notified to approve |

- Nobody but an Executive decides their own request (409 `own_record`); approving needs payments Approve (403).
- A request can't exceed what is unpaid and not already held by another open request; the same `idempotencyKey`
  returns the first request; a decided request can't be decided again (409 `invalid_status`).
- Rejection frees the held amount and changes nothing posted.
- Payment proof: the existing rule (an optional reference on payment) is unchanged; no new mandatory evidence.
- Access migration `EngineersAndManagersRequestPayments` grants payments Create (67) to roles 2 and 3, insert-if-missing.
  `payments Create` also allows asking to pay equipment costs (Fleet); the Executive still approves.
- `ListExpenses`/`GetExpense`: a caller with payments Create sees `paid`/`outstanding` on the records they list
  (narrows QA P9-02 for them only).

## Notifications

The approvers' notice and the decision notices name the supplier: "أرسل المحاسب … طلب الصرف PAY-… للمورد … بقيمة
100,000 جنيه على مشروع … — في انتظار اعتمادك"; a rejection carries its reason. An Executive's own request notifies
no other Executive.

## Not done

Supplier documents/attachments (no attachment model for suppliers), a generic units-conversion service (price checks
only compare in the price item's own unit, as before), and quotation/delivery approvals beyond Procurement's existing
flow.
