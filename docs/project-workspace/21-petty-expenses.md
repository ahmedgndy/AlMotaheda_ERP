# Project petty expenses (مصاريف النثريات)

Builds on `00-overview.md` (money rules), `01-projects-core.md` (expenses and their review), `12-treasury-custody.md`
and `17-engineer-workspace.md` (the engineer's project custody), and `20-notification-coverage.md`. Nothing there
changes unless this file says so.

## 1. What it is

Small cash expenses an engineer pays on site for an assigned project: food and meals, drinking water and drinks,
hospitality for the team, minor consumables, and other legitimate petty items. Each one is reviewed, **whatever the
amount** (EGP 1 too), and only an approval deducts it from the engineer's project custody.

## 2. What was reused (no new ledger, no new approval system)

A petty expense **is** a `ProjectExpense`: kind `Expense`, channel `Custody`, one of the petty categories. So it has:

| Need | Existing mechanism |
|---|---|
| Saved as pending | `Status = Recorded` on create; the request has no status field, nothing in the API sets another one |
| One authorized review | `POST …/expenses/{id}/approve \| return \| reject`: projects **Approve**, project in scope, never the recorder (`own_record`), only from `Recorded` |
| No conflicting decisions | the review runs under the project lock (`ProjectLock`) with the row version: the second reviewer gets 409 (`invalid_status` or `concurrency_conflict`) or 503 (`try_again_later`) |
| Custody of the right engineer | the holder is the recorder (`CreatedBy`): no custody id is sent by the client, so none can be swapped |
| Custody arithmetic | `CustodyQueries` / `CustodyBalance`: the expense row is the custody movement. Pending (Recorded or Returned) → `SpentPending`; Approved → `SpentApproved` (the finalized deduction); Rejected → counted nowhere |
| Posting once | the approval *is* the posting (one status change in one transaction); approving again is refused (`invalid_status`) |
| Project cost once | recognized only while Approved (`ExpenseSettlement`), in the `Other` cost group with `PettyCash` |
| Insufficient custody | `Projects:CustodyBalanceCheck` (`Warn`, the default: saved, the balance may go negative and the workspace explains it; `Block`: 409 `custody_insufficient`) |
| Retries | `idempotencyKey` (unique index): the same save twice returns the first record |
| Evidence | Archive documents linked to the record (`entityType = Expense`) |
| Notifications | `CostRecordedAlert` rows (project managers, Executives, accountants; never the actor; unique per expense and recipient) and the `ProjectExpense` status rules (the recorder hears approve, return, reject); the outbox stores each once |
| Audit | `platform.AuditEntry` (trigger-protected) records every insert and status change with its actor; the record keeps `ReviewedBy`, `ReviewedAt`, `ReviewNote` |
| Corrections | a returned record is fixed by its recorder (`PUT`, back to `Recorded`, review cleared); an approved one is frozen and corrected only by an `ExpenseAdjustment` reviewed by someone else |

The owner chose (2026-10-29) to keep the custody rule as it is: a pending expense already shows as "spent, waiting for
review" (the cash is gone), and it is not a finalized deduction. `CustodyFigures` now also returns
`confirmedBalance` = received − returned − approved + adjustments, the balance with nothing pending in it.

## 3. What was added

| Piece | Where |
|---|---|
| Categories `Meals`, `DrinkingWater`, `Hospitality` (appended; `Consumables` and `PettyCash` reused, `PettyCash` = "other petty") | `ExpenseCategory`; migration `PettyExpenseCategories` widens `CK_ProjectExpense_Category` (no data change) |
| Form rules: a petty-only category needs a description of at least 5 characters; food, water and hospitality must be channel `Custody` | `ExpenseFields`, `PettyExpenseRules` |
| `GET /api/petty-expenses` | `Features/Expenses/PettyExpenses.cs` |
| `confirmedBalance` on the custody figures | `CustodyFigures` |
| Notification texts that name a petty expense and say "deducted from the custody" only on approval | `ProjectNoticeDetails`, `NoticeDetail.PaidFromCustody`, `NotificationTexts` |

## 4. `GET /api/petty-expenses`

projects **View**. The petty expenses of every project the caller may open (`ProjectAccess.VisibleProjects`, so a
membership limited to some modules narrows it too). Without projects See money, only the caller's own records (the same
rule as `GET …/expenses`).

| Parameter | Meaning |
|---|---|
| `scope` | `mine` (own records), `review` (waiting for the caller's decision: `Recorded`, not their own, on a project where they may approve and that is not completed; 403 without projects Approve), `all` (default) |
| `projectId`, `status`, `category` (petty categories only), `recordedBy`, `from`, `to`, `page`, `pageSize` | filters; bad values answer 400 before any query |

Answer: `items[]` (`expense` = the usual `ExpenseView`, `projectCode`, `projectNameAr`, `projectNameEn`,
`custodyDeducted` = the adjusted amount once approved else 0, `canReview`, `canResubmit`), paging, `mine` (the
caller's own: `pendingCount`, `returnedCount`, `approvedCount`, `rejectedCount`, `pendingAmount`, `deductedAmount`),
`canReview`, `categories`. The review queue is oldest first; the other lists newest first.

Recording, fixing and deciding use the expense endpoints (§2); there is no second write path.

## 5. Who reviews

One approval by anyone holding **projects Approve** on the project, never the recorder: by default the Executive and
the Accountant (company-wide scope). A project manager reviews when the Executive grants them projects Approve; their
scope is then their own projects. No role or permission was added. The engineer role has projects View + Create.

## 6. Notifications

| Event | Who | Arabic text (example) |
|---|---|---|
| Recorded | the project's managers, the Executives, the accountants (not the actor) | أرسل المهندس محمد أيمن مصروف نثريات «مياه شرب» بقيمة 50 جنيه لمشروع NT-2026-01 – برج النيل — في انتظار المراجعة. |
| Approved | the recorder | اعتمد المحاسب سارة محمود مصروف نثريات «مياه شرب» بقيمة 50 جنيه لمشروع …، وأصبح خصمه من العهدة نهائيًا. |
| Returned | the recorder | أعاد … للتعديل — السبب: … — المبلغ ما زال محجوزًا من رصيد عهدتك. |
| Rejected | the recorder | رفض … — السبب: … — وأُعيد مبلغ 50 جنيه إلى رصيد عهدتك. |

These decision texts apply to every expense paid from the recorder's custody (decision P5b, 2026-10-29): the amount
was reserved out of the available balance when it was recorded. No text carries a custody balance. A repeated
approval changes nothing, so it notifies nobody.

Since P5b the engineer sees their own custody on `GET /api/me/overview`: `balance` (available now, pending reserved
out of it), `spentPending` (reserved), `confirmedBalance`, `recentMovements`, `pendingExpenses` and
`rejectedExpenses` (with `restoredAmount` and the reviewer's note). Tests: `EngineerCustodyBalanceTests`.

## 7. Tests

- `Projects.Tests/Database/Workspace/PettyExpenseTests.cs`: EGP 1 and EGP 5,000 both pending; reject, return,
  approve and their custody figures; approve twice; project cost once; who may review (engineer, manager without and
  with Approve, own record); an engineer off the project; form checks and the idempotent resend; two reviewers at once;
  the Block policy; notification texts end to end.
- `Projects.Tests/Api/Workspace/PettyExpenseApiSecurityTests.cs`, `Unit/Workspace/PettyExpenseRulesTests.cs`,
  Platform `Unit/NotificationTextsTests.cs`.
