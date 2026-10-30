# 22. Supplier registration by a site engineer

A site engineer (projects View + Create) can register a new supplier from a project's suppliers tab. The supplier
is company-wide like every other one, but it waits for review before anyone can use it.

## Who adds what

| Caller | `POST /api/suppliers` |
|---|---|
| projects Approve (Executive, Accountant), projects Edit (Manager), procurement Edit (Purchasing) | Added **Active**, as before (`SupplierRegistered` to the Executives and Accountants) |
| Anyone else with projects Create (a site engineer) | Registered **PendingReview**; `suppliedItems` is required; `projectId` optional, only a project the caller sees; any `status` sent is ignored |

Duplicates are refused as before: the same Arabic or English name (`supplier_exists`) or tax number
(`supplier_tax_number_exists`), whatever the existing supplier's status.

## Statuses

`Active`, `Inactive`, `PendingReview`, `Rejected`. Only **Active** may be chosen for new records: supplies and expenses,
price items, catalog items, supply agreements, quotations and purchase orders already refuse any other status
(`ISupplierDirectory.IsActive` for Procurement). Pending and rejected suppliers stay in every list with their status.
An edit (`PUT /api/suppliers/{id}`) can't change a pending or rejected supplier (409 `invalid_status`); a form status
is only Active or Inactive.

## Review

`POST /api/suppliers/{id}/review` `{ decision: approve|reject, note, rowVersion }`, projects **Approve** (the Executive
and the Accountant by default; a Manager once allowed). One decision settles it:

- the registrar can't decide it (409 `own_record`), even if later allowed to approve;
- a supplier not PendingReview is refused (409 `invalid_status`), and a stale `rowVersion` too (409), so two reviewers
  never decide it two ways;
- a rejection needs a reason (400 `note`); the rejected supplier is kept with `reviewNote`, `reviewedBy`, `reviewedAt`.

Approved, it becomes Active and usable everywhere, under the usual permissions.

## Reading

- `GET /api/suppliers?status=PendingReview|Rejected|…&projectId=` — the list adds `suppliedItems`, `projectId`,
  `projectCode`, `createdByName*`, `reviewedBy*`, `reviewedAt`, `reviewNote`, `usable`.
- `GET /api/suppliers/{id}` — one supplier, any status (opened from its notifications).

## Notifications (BusinessNotices)

| Event | To | Type | Arabic text |
|---|---|---|---|
| Registered | Executives, Accountants, the project's managers | `SupplierSubmitted` | سجّل المهندس {الاسم} المورد «…» (يورّد: …) لمشروع … — بانتظار المراجعة. |
| Approved | the registrar | `SupplierApproved` | اعتمد {المراجع} المورد «…» (يورّد: …) الذي سجّله المهندس … — أصبح متاحًا للاستخدام. |
| Rejected | the registrar | `SupplierRejected` | رفض {المراجع} المورد «…» (يورّد: …) الذي سجّله المهندس … — السبب: … |

Nobody is told of their own action. Migration `SupplierRegistrationReview` adds the columns and widens
`CK_Supplier_Status`; existing suppliers are unchanged (Active or Inactive).

Not covered: supporting documents. Suppliers have no attachments in the data model, and none were added.
