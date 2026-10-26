# Build, test and run locally

The authoritative versions are in `docs/project-workspace/13-architecture-audit.md` §2, `README.md` "Local setup"
and `docs/local-demo.md`.

## Commands
```bash
dotnet build AlMotahedaERP.slnx
```
```bash
dotnet test tests/Modules/AlMotaheda.Modules.<Name>.Tests --no-build --nologo --logger "console;verbosity=normal"
```
```bash
dotnet test tests/Modules/AlMotaheda.Modules.<Name>.Tests --no-build --nologo --filter "FullyQualifiedName~<Class>"
```
- Build once, then run **one test project at a time**: a module's tests, `tests/AlMotaheda.Api.Tests`
  (architecture, plus authorization on every endpoint) and `tests/AlMotaheda.Integration.Tests`. Each database test
  project starts its own SQL Server container through Testcontainers.
- Don't pass `-v q`, because it hides the failure messages.
- `SKIP_DATABASE_TESTS=1` skips every `[DatabaseFact]`. Without Docker they skip themselves. Report them as
  **skipped**, never as passed.
- Which tests to run first:
  - pure rule or arithmetic change: that module's `Unit` tests
  - endpoint change: the module's `Api` tests plus `AlMotaheda.Api.Tests`
  - persistence or race change: the module's `Database` tests
  - change across modules: the Integration tests
- A new endpoint is added to the module's "every endpoint needs a token" theory. A new migration has to pass the
  "migrations match the model" test.

## Limits of this Mac (checked October 2026; re-check with `df -h`, `docker ps`, `xcode-select -p`)
- 8 GB of RAM, with Docker Desktop at 4 GB. A SQL Server container needs about 2 GB.
- Before a database test run, `docker ps` shows whether another session's Testcontainers SQL Server is running. If
  it is, wait. Stop only containers you started.
- .NET SDKs 10.0.402 and 10.0.102 are installed, with no `global.json`.
- Full Xcode is not installed, only the Command Line Tools. iOS builds are not possible, and macOS app builds
  needed workarounds (see the Flutter repo skill).
- Other sessions often run an API at the same time. `https://localhost:7180` is the default. Pick a free port for
  yours (`--urls https://localhost:<port>`) and stop only your own process ID.

## Run the API
```bash
dotnet run --project src/Host/AlMotaheda.Api --launch-profile https
```
- Secrets come from user-secrets (`ConnectionStrings:Erp`, `Access:Tokens:SigningKey`, bootstrap Executive). See
  README "Local setup". Never print them.
- To reach it from the Android emulator, use `https://10.0.2.2:<port>`. A phone on the LAN needs
  `--urls https://0.0.0.0:<port>`.
- The demo environment, with seed data for every module and accounts per role, is in `docs/local-demo.md` and
  `tools/dev/` (`run-demo-api.sh`, `seed-demo.sh`, settings in `tools/dev/demo.env.example`). These are on the
  newer branches, so check that `tools/dev` exists. Sign-in is rate-limited.

## Workflow
- Worktrees: `.claude/worktrees/<name>` holds the backend worktrees. `git worktree list` shows them and their
  branches.
- Hand-written QA material (reports, registers, E2E scripts) has lived outside the repo, in
  `~/Desktop/AlMotaheda-E2E-QA/`. Check it exists before relying on it. Passwords there are never printed.
- CI (`.github/workflows/ci.yml`) builds in Release, then runs each test project in its own job, the same
  one-at-a-time discipline. Dependabot opens update PRs. Don't merge them unless asked.
