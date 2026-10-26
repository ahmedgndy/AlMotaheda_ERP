---
name: al-motaheda-erp
description: Working rules, safety rules and project map for the AlMotaheda / El Motahedah (المتحدة) construction ERP backend, an ASP.NET Core 10 modular monolith (Projects, Finance/treasury/custody, Price Control, Workforce, Fleet and vehicle GPS, Office petty cash, HR, Procurement). Use it for any code, test, migration, review, QA or release task in this repository.
---

# AlMotaheda ERP: backend

The Flutter client lives in a separate repo, `~/StudioProjects/al_motaheda_erp_flutter`, which has its own
`/al-motaheda-erp` skill. A third repo, `~/StudioProjects/almotaheda_erp_updater` (the Android updater app), is not
covered here.

## How to work
1. **The code is the truth.** Conversation history, memory and these notes are hints. Confirm a feature in the
   current branch before calling it implemented. Some features exist only on unmerged branches.
2. **Search narrowly.** Use `git grep -n <Symbol> -- src/Modules/<Module>`, the module README, and the design doc
   for the area. Don't audit the whole repository unless the task asks for it.
3. **Make the smallest change**, and copy the pattern of the slice next to it. Run the smallest meaningful test
   first, then the module's tests, and the wider suite only when the change crosses modules.
4. **Report briefly:** what changed (`file:line`), which tests ran and their results, and what was not verified.
   Don't repeat the architecture.
5. **Don't settle business-rule questions yourself.** If the code and the docs don't answer one, ask the owner.
   Open questions are kept in `docs/project-workspace/07-decisions.md`.

## First, find out where you are
```bash
git status -sb && git worktree list
```
```bash
git fetch --quiet origin && git log --oneline -1 origin/main && git log --oneline -1 HEAD
```
```bash
git for-each-ref --sort=-committerdate --format='%(refname:short) %(committerdate:short) %(subject)' refs/heads | head
```
- The main checkout often sits on an older branch that holds another session's uncommitted work. Newer work
  usually lives in worktrees under `.claude/worktrees/`, which is excluded in `.git/info/exclude`. If it isn't
  clear which branch or worktree a task belongs to, ask.
- To check whether a feature exists on a branch: `git grep -l <Symbol> <branch> -- src`. In zsh, quote
  `"<branch>:path"`, because zsh reads `$B:t…` as a modifier.

## Git and server safety (always)
- Run `git status` before editing. Leave every unrelated modified or untracked file alone, because parallel
  sessions share these checkouts.
- Never run `reset --hard`, `clean`, `restore` or `checkout --` on changes that aren't yours. Never rebase,
  `--amend` or force-push. Never delete branches, worktrees or containers that aren't yours.
- Commit, push, merge, tag, GitHub releases and server or database changes all need explicit permission in the
  current task. A `v*` tag triggers the release workflow.
- Never read, print or commit `.env` or `deploy/.env`, user-secrets, signing keys, certificates, QA passwords or
  production data. Use placeholders.

## Project map (confirm against `src/Host/AlMotaheda.Api/ModuleCatalog.cs`)
- `AlMotahedaERP.slnx` is the solution. The host is `src/Host/AlMotaheda.Api`. Modules are in
  `src/Modules/<Name>/AlMotaheda.Modules.<Name>`, plus `.Contracts` where other modules need them. Shared code is
  in `src/BuildingBlocks`.
- Modules in catalog order, which is also the migration order, with their schemas: Platform `platform`, Access
  `access`, Projects `projects`, HR `hr`, Workforce `workforce`, Subcontractors `sub`, Fleet `fleet`, Archive
  `docs`, Office `office`, Procurement `proc`, Reports `rpt`, Finance `finance`.
- Tests:
  - `tests/Modules/AlMotaheda.Modules.<Name>.Tests`, split into Unit, Api and Database tests
  - `tests/AlMotaheda.Api.Tests` for architecture and authorization
  - `tests/AlMotaheda.Integration.Tests` for chains that cross modules

## Maintained docs (each is the one place for its facts; read it instead of copying it)
- `docs/architecture.md`: dependency rules, the slice template, auth, database conventions.
- `docs/project-workspace/00-overview.md`: §3 shared money rules, §6 code conventions with the example files, §7
  test kinds, §8 the CHECK-constraint trap.
- `docs/project-workspace/13-architecture-audit.md`: module inventory, the contract/dependency table, build and
  test commands that work.
- Area design docs in `docs/project-workspace/`:
  - `08` cost
  - `09` project finances
  - `10` Price Control
  - `12` treasury and custody
  - `14` fleet GPS
  - `15` fuel claims, which may exist only on some branches
- Each module has a README at `src/Modules/<Name>/AlMotaheda.Modules.<Name>/README.md`.
- `README.md` covers setup and deployment settings, `deploy/README.md` covers Docker, CI, releases and app updates,
  and `docs/local-demo.md` covers the demo API and seed data.

## Load a reference only when the task needs it
- [references/architecture.md](references/architecture.md): endpoints, slices, contracts, authorization,
  migrations, finding existing code.
- [references/business-rules.md](references/business-rules.md): money work, meaning Price Control, custody
  (project, office, finance), treasury, payroll, worker payments, approvals and procurement.
- [references/fleet-and-location.md](references/fleet-and-location.md): vehicles, drivers and assignments,
  vehicle GPS, site-engineer location, fuel and vehicle claims.
- [references/testing-and-workflow.md](references/testing-and-workflow.md): build, tests, running the API or the
  demo locally, this Mac's limits.
- [references/release-and-deployment.md](references/release-and-deployment.md): only for tags, releases,
  migration scripts, the server and app-update files.

## Rules that hold everywhere
- **The server is the authority.** Validation, permissions, project scope and money rules are enforced in the
  API. A control that Flutter hides is never the control.
- Modules talk only through `*.Contracts`. Everything inside a module is `internal`, migrations included.
  `ModuleBoundaryTests` enforces this.
- Money history is append-only. Correct posted ledger or custody movements with reversal or adjustment entries,
  never by editing or deleting rows. An approved price range is never edited. `platform.AuditEntry` has a trigger
  that refuses updates and deletes.
- Writes that can be retried carry an `IdempotencyKey`. A resend must not create a second record.
