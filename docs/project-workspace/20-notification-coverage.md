# 20. Notification coverage (issue 3, 2026-10-28)

The list of business events, who is told and why, and how each is checked. Delivery is the same for every row:

- a stored in-app notification (`platform.Notification`, `GET /api/notifications`);
- a SignalR signal to the recipient after the commit;
- a Firebase push when `Platform:Push` is configured.

Push isn't configured on the development machines, so only the stored notification and the signal were checked.

## How an event becomes a notification

1. **The record names its people** (status rules, `Platform/Notifications/NotificationRules.cs`). A record that changes status tells a person named on it, such as `CreatedBy`, `RequestedBy` or `SubmittedBy`. Example: an expense approved tells its recorder.
2. **Alert rows** (`*Alert` entities written by the modules). One row per recipient, with a unique index per (record, recipient), for events that go to a role. Example: a fuel claim submitted goes to the Accountants and Executives.
3. **Business notices** (new: `BuildingBlocks.Data/BusinessNotices.cs`). Used for events whose recipients the record doesn't name and that had no alert table.
   - The module calls `db.Notify(recipients, actor, type, record, projectId, titleAr, titleEn)` before the save that makes the change.
   - The interceptor writes one `NoticesRequested` outbox message in that save's transaction, so a refused or rolled-back operation announces nothing.
   - The Platform dispatcher stores the notices after the commit. The actor is never told, and the `UX_Notification_Source` index makes a re-handled message harmless.

Recipients always come from the roles or the project membership, never "everyone". The actor is never told about their own action.

## Matrix

**Status values:**

- **Existing:** was already covered before issue 3.
- **Added:** added in issue 3.
- **Open:** not covered yet (see the follow-up list).

**Verification codes:**

- **T:** an automated database test in `tests/Modules/AlMotaheda.Modules.Platform.Tests/Database/BusinessNoticeTests.cs`.
- **E:** an existing automated test.
- **M:** checked by hand on the demo API.
- **C:** compiled and reviewed only, with no automated test yet.

| # | Business event | Trigger | Record | Recipients (why) | Status | Check |
|---|---|---|---|---|---|---|
| 1 | Site expense or supply recorded | `POST /projects/{id}/expenses` | ProjectExpense | Project managers; for cash from a custody, also the Executives and Accountants (review, fund) | Existing (CostRecordedAlert) | E |
| 2 | Expense approved, rejected or returned | review | ProjectExpense | The recorder | Existing (rule) | E |
| 3 | Returned expense sent again | `PUT …/expenses/{id}` (Returned→Recorded) | ProjectExpense | Whoever returned it, plus the usual reviewers | **Added** | C |
| 4 | Price above its reference range | expense, office, fleet or invoice | PriceException | Project managers, Executives, Accountants | Existing (PriceExceptionAlert) | E |
| 5 | Price exception decided | Executive | PriceException | The submitter | Existing (rule) | E |
| 6 | Reference price proposed | `POST /price-items/{id}/ranges` | PriceRange | Executives (approve) | **Added** | C |
| 7 | Reference price decided | Executive | PriceRange | The proposer | Existing (rule) | E |
| 8 | New supplier | `POST /suppliers` | Supplier | Executives and Accountants (review) | **Added** | T |
| 9 | New subcontractor | `POST /subcontractors` | Subcontractor | Executives and Accountants (review) | **Added** | T |
| 10 | Payment request submitted (any module) | `IPaymentRequests.SubmitAsync` | PaymentRequest | Executives (approve) | **Added** | T |
| 11 | Payment request approved | `POST /payment-requests/{id}/approve` | PaymentRequest | Accountants (pay out); the requester through the rule | **Added** + Existing | T |
| 12 | Payment request rejected, paid or failed | Finance | PaymentRequest | The requester | Existing (rule) | E |
| 13 | Custody transfer requested | `POST /custody-transfers` | CustodyTransfer | Executives (approve) | Existing (CustodyTransferAlert) | E |
| 14 | Custody transfer approved, rejected, reversed or received | Finance | CustodyTransfer | The requester and payer; the destination holder when paid out | Existing | E |
| 15 | Custody adjustment, dispute or decision | Finance | CustodyAdjustment | The holder or the reviewer | Existing (rule) | E |
| 16 | Daily labor sheet submitted | Workforce | SheetAlert | Project managers and Executives | Existing | E |
| 17 | Labor sheet decided | review | DailySheet | The recorder | Existing (rule) | E |
| 18 | Weekly settlement recorded or decided | Workforce | PayrollSettlement | Managers, Executives, Accountants; the recorder | Existing | E |
| 19 | New worker | Workforce | WorkerAlert | Executives | Existing | E |
| 20 | Daily site report submitted | `POST /projects/{id}/daily-reports` | DailyReport | Project managers (review) | **Added** | T |
| 21 | Daily report reviewed or returned | review | DailyReport | The author | Existing (rule) | E |
| 22 | User added to a project | `POST /projects/{id}/members` | ProjectMember | The member | **Added** | T |
| 23 | Budget waiting for approval | `POST /projects/{id}/budgets` | Budget | Executives | **Added** | C |
| 24 | Budget approved | Executive | Budget | Its author | Existing (rule) | E |
| 25 | Expense adjustment requested | `POST …/expenses/{id}/adjustments` | ExpenseAdjustment | Executives | **Added** | C |
| 26 | Subcontract submitted, approved or returned; amendment | Subcontractors | SubcontractAlert / SubContract | Managers and Executives; the author | Existing | E |
| 27 | Progress measurement recorded | `POST …/measurements` | ProgressMeasurement | Project managers (review) | **Added** | C |
| 28 | Manpower sheet recorded | `POST …/manpower` | ManpowerSheet | Project managers (review) | **Added** | C |
| 29 | Subcontractor cash paid | Subcontractors | SubcontractAlert | Managers, Executives, Accountants | Existing | E |
| 30 | Equipment cost recorded | `POST /projects/{id}/equipment-costs` | EquipmentCost | Project managers (review) | **Added** | C |
| 31 | Equipment cost decided | review | EquipmentCost | The recorder | Existing (rule) | E |
| 32 | Fuel or vehicle claim submitted | `POST /vehicles/{id}/expenses` | VehicleExpenseAlert | Accountants and Executives | Existing | E |
| 33 | Claim sent again with the evidence asked for | `POST /vehicle-expenses/{id}/resubmit` | VehicleExpense | Accountants and Executives | **Added** | C |
| 34 | Claim escalated | `POST …/escalate` | VehicleExpense | Executives (decide); the submitter through the rule | **Added** + Existing | C |
| 35 | Claim approved, rejected or evidence requested | review | VehicleExpense | The submitter | Existing (rule) | E |
| 36 | Vehicle stopped or resumed reporting GPS | Fleet | VehicleTrackingAlert | Executives | Existing | E |
| 37 | Engineer outside the site, back inside, location unavailable, low battery | Projects | *SiteAlert | Project managers and Executives | Existing | E |
| 38 | Purchase requisition submitted | `POST /procurement/requisitions` | Requisition | Project managers (step 1) | **Added** | C |
| 39 | Requisition approved by the manager | `…/approve` (→ManagerApproved) | Requisition | Accountants (step 2) | **Added** | C |
| 40 | Requisition decided | final step | Requisition | The creator | Existing (rule) | E |
| 41 | Salary sheet submitted | `POST /hr/salary-sheets/{id}/submit` | SalarySheet | Accountants and Executives (approve) | **Added** | C |
| 42 | Salary sheet approved or returned | review | SalarySheet | The submitter | Existing (rule) | E |
| 43 | HR request submitted or decided | HR | HrRequestAlert / HrRequest | HR and Executives; the employee | Existing | E |
| 44 | Case referred to HR (claim or violation) | `IHrReferrals.ReferAsync` | HrReferral | HR users | **Added** | C |
| 45 | Office expense, funding, spend request, cash count, low balance | Office | OfficeAlert / Office* | Accountants, Executives, the custodian | Existing | E |
| 46 | Report export or report request | Reports and Projects | ReportRun / ReportRequest | The requester or the recipient | Existing (rule) | E |
| 47 | Database backup failed | Platform | Notification | Executives | Existing | E |

## Open: not covered yet

These events still notify nobody. Each needs its owner to confirm who should hear of it, or a record field the current design doesn't have:

- quotations asked for or submitted for selection;
- purchase order created, revised or cancelled;
- goods received;
- supplier invoice recorded;
- contract change or extension requested and decided (Projects);
- supplier payment voided;
- custody transfer cancelled;
- worker assigned or rate changed;
- employee assigned to a project;
- equipment assigned to or removed from a project;
- driver assigned to a vehicle;
- vehicle violation recorded (the driver is an HR employee, and the module doesn't know their user account);
- HR answering an employee's request. This one sends the wrong type and text; it is a correctness bug handled under issue 4.

## Text and duplicates (issue 4)

### What a notification says

A notification names the actor, what happened, the record, its project, and, where the readers may see money, the amount. An example: "أرسل المهندس محمد أيمن توريد «حديد 12 مم» بقيمة 12,500 جنيه لمشروع NT-2026-01 – برج النيل — في انتظار المراجعة."

- **How the text is built:** the dispatcher composes it (`Platform/Notifications/NotificationTexts.cs`) just before storing the notification.
  - The actor's role and name come from the user directory.
  - The record's details come from the module that owns it, through `BuildingBlocks.Data/NoticeDetails.cs` (`INoticeDetails`).
- **Which modules describe their records:**

  | Module | Records |
  |---|---|
  | Projects | expenses and supplies, cost and price alerts, location alerts with the engineer's name, daily reports |
  | Fleet | fuel and vehicle claims, with the driver, the vehicle and the reviewer's reason |
  | Finance | payment requests, custody transfers with both ends |
  | Workforce | daily sheets, weekly settlements |
  | Subcontractors | subcontract reviews |

- **The actor in modules' own notices:** a module's own notice puts `{actor}` in its title, and the dispatcher fills it in.
- **Fallback:** a record nobody describes keeps the generic text.
- **Fixed once stored:** texts are stored when the notification is made. Notifications made before this change keep their old text.
- **What a text never contains:** a treasury or custody balance, a salary, or an identity number.
- **When an amount appears:** only on notices to people who approve, review or pay that amount. These are:
  - costs and supplies waiting for review;
  - price exceptions;
  - claims waiting for review;
  - payment requests;
  - custody transfers;
  - weekly settlements.

### Duplicates: what was wrong and what changed

- **One event, two notifications.** A record priced above its reference range told the same people twice, once as "new cost" and once as "price above range". This happened for project expenses, office expenses and vehicle claims. Now only the price-exception notice is sent, because its recipients include every reviewer of the generic one.
- **Wrong notice for an HR answer.** HR answering an employee added an "HR request waiting for you" alert row to the employee. A second answer broke that row's unique index (a 500). Now the employee gets one `HrRequestAnswered` notice per answer. The dead `HrRequestMessage` rule was removed, and a rule whose record has no noun no longer stops the outbox batch.
- **Retries.** A request repeated with its idempotency key returns the first record and saves nothing, so it never notifies again. The `UX_Notification_Source` index covers a re-handled outbox message.
- **Distinct events.** Two different records are two notifications.
- **Read state.** It is per recipient: one row per person.
