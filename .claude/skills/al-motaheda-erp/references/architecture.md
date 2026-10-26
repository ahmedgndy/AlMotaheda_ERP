# Backend architecture: what to know before changing code

The full rules are in `docs/architecture.md` §4–§9 and `docs/project-workspace/00-overview.md` §6–§8. This page is
the short version plus where to look things up.

## A use case (vertical slice)
- One use case is one `internal static class` in `Features/<Area>/<UseCase>.cs`, with `Map…`/`HandleAsync` and
  its request and response records next to it. There is no MediatR, no generic repository, no AutoMapper, and no
  new NuGet package without a concrete need.
- Order inside a handler:
  1. Validate and return every failing field at once (`ValidationErrors`, `Input.*`).
  2. Check scope (404).
  3. Check rules (403/409).
  4. Save.
  - Dates arrive as `yyyy-MM-dd`. Enums arrive and leave by name, case-insensitive.
- Errors go through `ApiProblem` with a machine `code`, from `Common/<Module>Problems.cs`. Flutter maps these codes
  to messages, so keep them stable.
- Lists use `page` (from 1), `pageSize` (default 25, at most 100) and return `{ items, page, pageSize, totalCount }`.
  Filtering and paging run in SQL. Reads use `AsNoTracking()` and project columns. Never query inside a loop.
- Non-trivial reads live in `…Queries` methods that return `IQueryable`, and tests call `ToQueryString()` on them.
  Money arithmetic lives in pure static classes, so the summary and the detail view can't disagree.
- Every endpoint gets `.WithName()` (unique across the API) and `.WithSummary()`. Logs record ids only, never
  names, notes or amounts, through `Common/<Module>Log.cs` with its event-id range.
- Pattern files are listed in `00-overview.md` §6, for example
  `src/Modules/Projects/AlMotaheda.Modules.Projects/Features/Projects/UpdateProject.cs`.

## Authorization
- The JWT lasts 15 minutes and carries `sub`, `role`, `sid` and one `perm` claim per module, for example
  `projects:VCEF`. The letters mean View, Create, Edit, Approve, F = see money.
- On endpoints, use `.RequirePermission("<module>", PermissionAction.X)`. In handlers, use `User.HasPermission(...)`
  and `User.GetUserId()`. A custom policy must start from `PermissionAuthorization.SignedInPolicy()`, and a test
  checks every `/api` endpoint for this.
- Anything that grants or removes access re-checks the caller in the database, through `IExecutiveCheck` and
  `IPermissionCheck`, because token permissions can be 15 minutes old.
- Project scope: Executive and Accountant see every project. Everyone else needs an active `ProjectMember` row,
  read from the database on every request. A project outside the caller's scope answers **404**, not 403.
- Role codes are in `AccessRoles` (Access.Contracts): executive, manager, engineer, office_admin, accountant,
  staff, hr, purchasing. Check that file for the current list. "Financial Manager" is not a separate role; see
  `07-decisions.md`.
- Recording and approving are done by different people: reviewers can't approve their own records.

## Between modules
- A module references only other modules' `*.Contracts` (interfaces and records, no EF types). The table of who
  implements and who calls each contract is in `13-architecture-audit.md` §4. Projects.Contracts also acts as the
  shared kernel: inbox, overview, evidence, record ownership, cost sources.
- Operations that span modules share one transaction: the first module passes a `SharedTransaction`, and the
  second joins it on the same connection. Each module still writes only its own tables.
- Every save writes `platform.AuditEntry` and `platform.OutboxMessage` through `AuditTrailInterceptor` in the same
  transaction. Notifications come from Platform rules over the audit and outbox data.
- Shared helpers live in BuildingBlocks: `StatusFlow`, `SqlAppLock` (per-record application locks), `CompanyClock`,
  and the storage conventions.

## Migrations
```bash
dotnet tool restore
```
```bash
dotnet ef migrations add <Name> --project src/Modules/<Module>/AlMotaheda.Modules.<Module> --output-dir Data/Migrations
```
- Make the generated classes `internal`, or the boundary test fails.
- Raw SQL in a migration must work as an **idempotent script**, which is how production applies it. Wrap
  `CREATE TRIGGER`, or statements that use a column added in the same batch, in `EXEC(N'...')`.
- In a SQL `CHECK`, test nullable columns with `IS NULL` / `IS NOT NULL` first, because a NULL passes a CHECK.
- Apply in `ModuleCatalog` order. HR comes before Fleet, because Fleet has foreign keys to `hr.Employee`. Finance
  comes last.
- Never edit a migration that has already been applied. Add a new one.

## Finding existing code
- To find an endpoint by route: `git grep -n '"/api/<segment>' -- src`. Features are grouped by area in
  `src/Modules/<M>/AlMotaheda.Modules.<M>/Features/`.
- Settings are in `src/Host/AlMotaheda.Api/appsettings*.json` and the `…Options` classes in each module's
  `Common/`. The README "Deployment notes" explains each production setting.
- Before writing a new module or concept, look for an existing contract or source in `*.Contracts`
  (`IReportSource`, `IWorkInboxSource`, `IPersonalOverviewSource`, `ICustodyLedgerSource`, `IPaymentSource`,
  `IPriceExceptionSource`).
