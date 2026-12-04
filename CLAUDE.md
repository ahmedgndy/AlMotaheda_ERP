# AlMotaheda ERP backend: working rules

Full rules and project map: the `/al-motaheda-erp` skill (`.claude/skills/al-motaheda-erp/`). Load its references
only when the task needs them. Business docs: `docs/project-workspace/NN-*.md` for the area you touch.

Start-of-task docs (read instead of rediscovering): `docs/PROJECT_ARCHITECTURE.md` (actual module map),
`docs/PROJECT_WORK_PROGRESS.md` (checkpoint: current/pending work, last test results), `docs/PROJECT_KNOWN_ISSUES.md`.
Update them only when project knowledge changes. Flutter app: `~/StudioProjects/al_motaheda_erp_flutter`.

## Branches
- Both repos: `development` is the integration branch, `main` the stable one. Work on short-lived branches cut from
  `development`, merge back with `--no-ff`, delete the merged local branch. Never merge to `main` or push unasked.
- Git backup of the 2026-12-04 cleanup: `~/Desktop/AlMotaheda_Git_Backup_2026-12-04/` (bundles + worktree patches).

## Commands
- Build: `dotnet build AlMotahedaERP.slnx -v q > $TMPDIR/build.log 2>&1`
- Test (one project at a time, Docker running): `dotnet test tests/Modules/AlMotaheda.Modules.<Name>.Tests --no-build
  [--filter "FullyQualifiedName~<Class>"] > $TMPDIR/t.log 2>&1; grep -E 'Passed!|Failed!' $TMPDIR/t.log`
- Flutter: `flutter analyze` and `flutter test` in the Flutter repo; QA in Chrome/web, not the Android emulator.

## Context
- Read only what the task needs: `rg`/`git grep` scoped to `src/Modules/<Module>` and its tests, then line ranges.
  Skip `bin/`, `obj/`, `Migrations/*.Designer.cs`, snapshots and other modules unless the change reaches them.
- Reuse what this session already learned; don't reread unchanged files or redo repository-wide discovery.
- Several sessions share this repo: the main checkout and `.claude/worktrees/*` hold others' uncommitted work.

## Output
- Never dump whole files, trees, JSON or logs. Send long output to `$TMPDIR/<name>.log`, then grep the summary
  (`Passed!|Failed!`) and the first relevant error. Keep temp files out of the repo.
- No subagents or parallel searches unless clearly worth it.

## Changes
- Find the root cause first; make the smallest change that copies the neighbouring slice. No unrelated refactors,
  new dependencies or business-rule changes outside the request.
- Reuse the existing authorization, project scope, custody/ledger, approval, notification and audit mechanisms.
  Money and permission rules are enforced on the server.

## Tests
- Narrowest first (`--filter`), then the module, then Api/Integration tests when the change crosses modules or
  touches money or permissions. One test project at a time (8 GB machine; check `docker ps` for another session's SQL
  container). A load-induced timeout is rerun alone before it is called a failure.
- Database tests run only on Testcontainers/dev databases, never production. Report skipped tests as skipped; never
  claim an unexecuted test passed.

## Git and servers
- No `reset --hard`, `clean`, `restore`/`checkout --` on others' work, rebase, amend, force-push or force-delete.
- Follow the requested branch/merge target exactly. No push, deploy, tag, migration on a server or production data
  change without explicit approval for that action.

## Replies and long tasks
- Short: root cause, changes (`file:line`), tests run with results, what is unverified or blocked.
- On long tasks keep a compact checkpoint (goal, files, decisions, test results, next steps) and resume from it.
