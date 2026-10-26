# Releases and deployment (load only for release or server work)

**Nothing on this page may be done without explicit permission in the current task.** That covers tags, pushes,
GitHub releases, applying SQL, copying files to the server and restarting services. Read `deploy/README.md` and
README "Deployment notes" first. They are maintained; this page only points to them.

## What exists
- `.github/workflows/release.yml`: a `v*` tag runs CI, then publishes:
  - the Docker image to `ghcr.io/<owner>/almotaheda-erp-api:<version>`
  - a `win-x64` zip (needs the ASP.NET Core 10 Hosting Bundle)
  - the migration scripts zip, attached to a GitHub Release
  Nothing is installed on a server automatically.
- `deploy/migration-scripts.sh <dir>` writes one idempotent script per module, numbered in catalog order.
  - Review them before applying.
  - Apply with `sqlcmd -I -b`, and strip the BOM when piping (`sed '1s/^\xEF\xBB\xBF//'`).
  - They are safe to run twice.
- `deploy/compose.yaml` (API plus SQL Server) is for trials or a small Linux server. Settings go in `deploy/.env`,
  copied from `.env.example`. Never read or print a real `.env`.
- App-update files: the API serves `GET /api/app-updates/{channel}/{file}` from `AppUpdates__RootPath`, a
  read-only mount. The `erp-android` channel holds `manifest.json`, `manifest.json.sig` and the APK. These files
  are produced and signed in the Flutter repo (`tools/release/`).
- Backups and restore: README "Database backup and restore". There is a built-in daily backup with
  `RESTORE VERIFYONLY`. An off-machine copy is **not** automated.

## Recommended order for a backend release (assembled from the docs; not a verified runbook)
1. Build, and run the test projects one at a time. CI must be green on the commit you release.
2. Read the design docs of the changes for a "Release order" or compatibility note. Example: `15-fuel-claims.md` §9
   says the API refuses the old fuel form, so the backend and the matching app version must ship together.
3. Generate the migration scripts and rehearse them on a **copy** of the database, twice, to prove idempotency.
   Raw SQL must be wrapped in `EXEC` (see architecture reference).
4. Back up the production database and the documents folder, and confirm the backup verified.
5. Stop the API, apply the scripts in numbered order, deploy the new build, start, check `/health/live` and
   `/health`.
6. Publish the matching app update, if any, after the API is live.

## Unknown, so ask or query, never assume
- How the production server is reached and run (host, compose override, IIS or a Windows service), and who may
  deploy. UNKNOWN.
- The deployed API that the Flutter app uses by default is `https://169-58-92-138.sslip.io`, from the Flutter repo's
  `lib/core/config/app_config.dart`. Its running version and migration state are UNKNOWN. A read-only check is
  `curl -s https://169-58-92-138.sslip.io/health/live`.
- Latest tag or release: `git tag --sort=-creatordate | head -3` and `gh release list --limit 3`.
- Firebase push: an `FcmPushSender` exists (Platform `Push/`). Whether server credentials are configured is
  UNKNOWN. Never add or print service-account keys.
