# 19. Granular permissions and the engineer Home (2026-10-27)

Branch `feature/granular-permissions` (backend and Flutter), cut from local `development` (backend 78e464f, Flutter
4cde059). It extends the existing Access permissions and Projects membership. There is no second policy engine and
no new role. Overlaps with `18-module-audit.md` (branch `feature/erp-module-audit`, not merged) are noted in §6.

## 1. The model: one question, four layers

"May user U do action A on module M, for project P?" is answered on the server in this order:

| # | Layer | Where it lives | Changed by |
|---|---|---|---|
| 1 | **Deny by default.** No grant means no access | — | — |
| 2 | **Role grants**: module × action (V view/list, C create/submit, E edit/assign/amend request, A approve/reject, F see money) | `access.RolePermission` (seeded by `PermissionCatalog`) | Executive (`PUT /api/roles/{code}/permissions`) |
| 3 | **User override**: replaces the role for **one whole module**, granting or denying each action. The Executive role can't be overridden | `access.UserPermissionOverride` | Executive (`PUT /api/users/{id}/permissions/{module}`) |
| 4 | **Project scope**: company-wide roles (Executive, Accountant, Purchasing) see every project; everyone else needs an active membership. **New:** a membership can be limited to some module actions on that project (`ModulesLimited` + `ProjectMemberScope`). It only narrows: layers 2–3 must still grant the action | `projects.ProjectMember`, `projects.ProjectMemberScope` | Executive (`PUT /api/projects/{id}/members/{memberId}/scope`) |

**Precedence and escalation.**
- Layers 2–3 set the action for each module, read from the token claim `perm` and re-checked in the database for
  access changes.
- Layer 4 is read from the database on every request. An access change applies to the same token at once.
- A project scope can never add a permission.
- A user override can grant more than the role. That is allowed, but the permissions screen marks it as
  `UserGrantAboveRole` so it can't go unnoticed.
- An override row that is missing for an action denies it, because the override decides the whole module.
- Only an Executive changes layers 2–4, and changes to their own permissions are refused. Every change goes through
  the change tracker, so `platform.AuditEntry` keeps the actor, time, entity, and old and new values. Removed scope
  rows are audited as `Deleted`.

**Field sensitivity** is the F letter per module, applied on the server:
- contract and payment amounts: `subcontractors` F, `payments` F, `projects` F;
- worker money: `workers` F;
- salaries: `hr` F;
- custody balances and statements: `custody` View (P5, reversed for engineers by P5b);
- GPS history: fleet Edit for vehicles, and manager/Executive for site engineers.

**Pay, export, delete** use the existing letters (P3 asks whether to split them):
- **Pay:** recording a payment is `payments` C, approve-and-pay is `payments` A, and treasury operations are
  `finance` E/A.
- **Export:** report Excel and print use each report's own permission, usually that module's F.
- **Delete:** module E. Money is never deleted; it is reversed or voided under A.

## 2. Server enforcement of the project scope (how it can't be bypassed)

- `RequirePermission` and `RequireAnyPermission` (BuildingBlocks) now also store the requirement as endpoint
  metadata (`EndpointPermissions`).
- `ProjectAccess.VisibleProjects`, the one project-scope query behind `IProjectAccess.FindVisibleAsync`,
  `IVisibleProjects`, the workspace and every list, reads that metadata. A limited membership counts only when its
  scope holds every required `module:letter`, or one of the alternatives.
- This runs in SQL as `EXISTS` subqueries, so lists are filtered in the database.
- An endpoint with no permission metadata (role-only, reports with their own check, `/me/overview`, the inbox)
  ignores limited memberships. Deny by default.
- Only `GET /api/projects`, `GET /api/projects/{id}` and `GET /api/projects/memberships` are marked
  `ShowsProjectIdentity()`. A limited member sees that the project exists and what their scope is (`myScope`), and
  nothing else of it.
- **Result:** an altered project id or a nested route (`/projects/{A}/expenses`, documents, attachments, custody,
  Workforce, Subcontractors, Fleet costs) answers 404 like a project outside the scope. Test:
  `MemberScopeTests`.

## 3. Role matrix after this change (defaults; Executive = everything, monitoring VE)

| Module | Manager | Engineer | Accountant | Office admin | Staff (driver) | HR | Purchasing |
|---|---|---|---|---|---|---|---|
| projects (incl. suppliers, expenses, BOQ, documents) | VCEF | VC | VAF | — | V | — | — |
| subcontractors | VCEF | VC | VCEF | — | — | — | — |
| workers (workforce, daily team) | VCAF | VC | VCEAF | — | — | — | — |
| site (daily site reports, goods received on site) | VCAF | VC (tab hidden in the app) | VF | — | — | — | — |
| equipment | VEA | V | VAF | — | V | — | — |
| fleet / fuel | VCF / VAF | VC / VC | VAF / VAF | — | V / VC | — | — |
| custody | V | **C (was VC)** | VAF | VC | VC | — | — |
| payments / finance | V / — | — / — | VCF / VCEAF | V / — | — | — | — |
| reports | VCEA | VC | VCEA | VC | VC | — | — |
| procurement | VCAF | VC | VAF | — | — | — | VCEF |
| hr | — | — | VAF | — | — | VCEF | — |
| monitoring | V | — | — | — | — | — | — |

Monitoring stays read-only (V; the Executive VE) with no pay or approve power. Its real use is open (Q8 in
`07-decisions.md`).

## 4. Decisions taken here

| # | Decision | Why |
|---|---|---|
| P1 | Project scope stays on `ProjectMember` (Projects). Access keeps module × action. They are combined on every request | One source of truth for "who is on which project". Membership history and attribution already live there |
| P2 | A per-project module scope is a narrowing of a membership, not a separate grant table | It can't escalate. Ending the membership ends the scope, and both rows stay as history |
| P3 | No new action letters (Delete, Pay, Export). They map to the existing letters and modules (§1) | Adding letters re-keys tokens, seed ids and every client grid. Asked as P-Q3 |
| P4 | Endpoints without a module permission ignore limited memberships | Deny by default. A limited member's inbox and overview can't leak other modules |
| P5 | Engineer defaults: custody View removed (Create kept). `site` is kept because it also gates recording goods received on site (`POST /procurement/purchase-orders/{id}/receipts`); the app hides the Site Reports tab from engineers, and reviewing a report needs site Approve, which engineers don't have. Own custody transfers (list, one, disburse, receive, cancel) accept custody View **or** Create; handlers still show only the caller's own, and only the source's holder or a custody reviewer disburses | The brief: engineers submit funding and expenses and see each request's status, never the balance, statement or funding screens. A refused overdraft says "not enough funds" with the same code `custody_insufficient`, without the balance |
| P5b | Owner, 2026-10-29: engineers get custody View back (migration `EngineerSeesOwnCustody`, insert-if-missing). They see **their own** custody only (balance available now, amounts reserved for review, confirmed balance, statement, rejected expenses with the amount restored); another holder's custody still needs custody Approve or See money | The engineer must see the cash they hold, the amount reserved by pending expenses, and the restoration when one is rejected |
| P6 | The engineer Home is the project list. Engineers have no Projects tab, and `/projects` and `/projects/new` redirect them to Home | The brief: one list, no duplicate page. `/projects/{id}/…` deep links and notifications keep working |

## 5. Verified fixes in this round (beyond the model)

| Area | Before | After |
|---|---|---|
| Fleet attachment file (`GET /fleet/attachments/{id}/content`) | Any fleet or fuel View holder could read any claim's receipt, by id | A claim's evidence follows the claims list rule: its submitter or driver, a reviewer, or vehicle money |
| `GET /api/equipment` | Showed which project every machine is on | The current project is shown only for projects the caller may open (one query) |
| `GET /api/me/overview` | Every caller got custody balances. One ledger query ran per project | Custody figures need custody View. Without it the custody queries are skipped |
| Workforce worker, payments and rates screens, `ProjectVisibility` | One `FindVisibleAsync` per project (N+1) | `IProjectAccess.VisibleAmongAsync`: one query |
| Payroll batches | Reported by the audit as custody View only | Not a bug: they already require custody SeeMoney (no change) |

## 6. Owner questions (P-Q1 to P-Q7; not duplicating Q1–Q11 of the module audit)

- **P-Q1 Daily site reports.** The brief removes Site Reports from engineers. The `site` permission also records goods
  received on site, so engineers keep it on the server and only the app's Site Reports tab is hidden. Should engineers
  still write daily reports (today: yes, through the API), or should goods receipts get their own permission so `site`
  can be removed?
- **P-Q2 Engineer custody adjustments.** Without custody View an engineer can't see or dispute an adjustment or
  cash count on their custody (`/custody-accounts/{id}/adjustments`). Who disputes for them: the project manager,
  or should dispute accept custody Create?
- **P-Q3 Separate letters for Delete, Pay and Export.** Today they are mapped (§1). Should they become their own
  grantable actions (a migration and a client change)?
- **P-Q4 Company-wide roles.** Accountant and Purchasing always see every project. Should project scope become a
  per-user setting (all, selected or none) for them too?
- **P-Q5 Workers register.** `GET /api/workers` without a project lists every worker to anyone with workers View
  (engineers included). Should it list only workers on the caller's projects?
- **P-Q6 Notify on access change.** Should the person be notified when their permissions or project scope change?
  Today it is audited only.
- **P-Q7 Engineer `reports` VC.** No engineer performance or accomplishment report exists in the code. The engineer's
  `reports` VC is for report requests to the office. Keep it?

## 7. Not done or not verified here

- Database tests (`MemberScopeTests` and the rest of the Projects suite) need SQL Server. See the delivery report
  for what ran.
- Notifications for permission changes (P-Q6), and digest summaries: not built. Existing notifications are
  unchanged.
- The module audit branch (`feature/erp-module-audit`) adds migrations after `SubcontractCashCustody`, as this
  branch does (`MemberModuleScope`). Merging both needs the Projects model snapshot reconciled.
