# 25 — Engineering audit and performance pass (2026-12-13)

Scope: the whole backend (11 modules), the Flutter app and web build, the production server (read-only). Every number
below was measured; nothing here is estimated. Production was only read (no data, config or deploy change).

## 1. How it was measured

- **Production (read-only):** database 400 MB, largest table `fleet.VehicleGpsPoint` with 653 rows, 84 cached plans:
  no real workload yet, so a volume dataset was needed. Server-local `/health` p50 6.8 ms. From the office Mac: TCP
  ~110 ms, TLS ~120 ms, a full API call p50 435–730 ms, p95 up to 1.7 s. The network, not the server, dominates.
- **Perf copy:** `AlMotahedaErp_Perf_Demo`, restored from the demo database (never production), Release build on the
  Mac, EF command logging to count SQL per request.
- **Volume dataset, seeded through the API** (every business rule applies): 1,200 treasury→custody fundings (400
  returned), 6,000 supplier expenses on one project (4,800 approved). 0 errors.
- **Benchmark:** every GET route of the OpenAPI document (119 answered 200), 15 calls each, p50/p95/p99, bytes, median SQL
  commands per request. Two before/after pairs on the same dataset, because routes nobody changed drifted 39→47 ms
  between runs on this laptop: only differences larger than that drift are claimed.

## 2. Financial findings (P0) — fixed, each with a test that fails on the old code

| # | Finding | Fix | Test (old code → new) |
|---|---------|-----|------------------------|
| 1 | A treasury payment or transfer dated before the opening date was accepted; the balance starts at the opening date, so the money left the books silently. Only deposits were checked. | `TreasuryQueries.BeforeOpeningAsync`, 409 `before_opening_date` on pay, disburse and receive. | `TreasuryGuardTests` (3 failed → 3 pass) |
| 2 | Reversing a transfer received into the treasury took the money back out with no lock and no balance check. | Lock + `treasury_insufficient` check before the reversal. | same |
| 3 | Reversing a transfer received into a Finance-ledgered custody ignored policy Block. | Block check under the account lock. | same |
| 4 | Fixed-value subcontract: custody cash waiting for review was not counted when Finance was asked to pay, or when Finance paid, so the contract could be paid past its value. | One `SubPaymentRequests.PendingCashAsync`, used by the request check, the payout check and the figures. | `EngineerWorkspaceTests.Cash_waiting_for_review_…` (201 → 409 `exceeds_contract_value`) |
| 5 | A retry sent while the first save was still running waited for the custody lock, then answered 409 `custody_insufficient` instead of the first record; the daily hub marked it for correction and re-entry recorded it twice. | The idempotency key is checked again under the lock (custody expense, custody return). | `PettyExpenseTests.A_retry_sent_while_…` (409 → 3×2xx, one record) |
| 6 | A weekly labour settlement was planned before it took the worker locks; a Finance pay request could take the same day in between. Confirmation re-checked, so the books never paid twice, but the cash on site was accepted and later refused. | Planned again under the worker locks; the Finance payout also counts days held by pending settlements. | Workforce suite 349/349 |

Downgraded after checking: the daily hub records the client's "refused" (P2): an entry keeps its idempotency key for
life, so an edited and resent entry can never post twice.

## 3. Open decisions and follow-ups (not changed here)

- **One-sided custody returns (owner decision, P0):** `POST /api/office/custodies/{id}/returns` and
  `POST /api/projects/{id}/custody/returns` lower a custody but credit nothing (no treasury entry, no accountant
  custody). Doc 12 says a return is a two-sided `CustodyTransfer(CustodyReturn)`. Recommendation: route both through
  the custody transfer, as the Finance custody screen already does.
- **Missing idempotency keys (P1, needs migrations + app):** equipment cost create (also no invoice-number dedupe),
  payroll input, DailyLabor batch create, PO create; the app's `attachProof` re-attaches on retry. A retry today makes
  a duplicate record waiting for review (caught at review, no money moves).
- **Fleet rental (unverified):** a custody-funded rental hold plus invoices may pay the lessor twice; usage for the
  same agreement and day may be recorded twice. Needs its own check on the new equipment-rental module.
- **Security (P1):** Finance and Procurement self-decision checks trust the role in the token (15-minute window).
- **Treasury figures** load every ledger row while holding the treasury lock (P1).

## 4. Performance: measured bottlenecks and what changed

Volume dataset, Release build, same database for before and after:

| Route | SQL per request | p50 pair 1 | p50 pair 2 | p95 pair 2 | Response |
|-------|-----------------|-----------|-----------|-----------|----------|
| `/api/custody-transfers` | 53 → **5** | 65.6 → 50.4 ms | 76.8 → 56.8 ms | 114.0 → 68.4 ms | byte-identical |
| `/api/custody-accounts` | 89 → **33** | 101.2 → 68.6 ms | 81.3 → 80.6 ms | 159.5 → 103.8 ms | byte-identical |
| `/api/custody-monitor` | 126 → **61** | 128.2 → 123.2 ms | 146.4 → 127.7 ms | 268.4 → 215.7 ms | byte-identical |
| `/api/custody-funding/providers` | 61 → **28** | 90.5 → 105.4 ms | 121.1 → 84.7 ms | 157.0 → 107.9 ms | byte-identical |

- What changed: `CustodyLedgers.FiguresAsync` sums in SQL (`GROUP BY` account and status) instead of loading every
  movement row, and takes many accounts at once (one query per figure instead of five per account); the last period
  close, the open-transfer counts and the transfer views (`CustodyTransferWorkflow.ViewsAsync`) are read once per page.
- Honest reading: the SQL count falls reliably and grows with the number of accounts, no longer with their history.
  Latency gains on this laptop (database on the same machine, sub-millisecond round trips) are consistent only for
  custody-transfers; the rest is within the run-to-run drift.
- Responses: a first version answered `0` where SQL Server answered `0.00`; caught by diffing the responses (Dart reads
  `0` as `int`), fixed, and the five routes now return byte-identical JSON.

**Measured, not changed (P1):**
- `/api/projects/{id}/items/unallocated` returns **3.0 MB**, p50 245 ms, on 6,000 expenses: every unlinked line,
  unpaged. Totals come from the ledger, so paging the lines changes no figure, but the app needs "load more".
- `/api/custody-monitor` still reads each account's history for the period activity (`ActivityAsync`): the remaining
  61 commands.

## 5. Web delivery (measured, proposal only)

- Cold load: `main.dart.js` 8,200,417 bytes + `canvaskit.wasm` 7,284,602 bytes; about 5 s at the office's 1.1 MB/s.
- Caddy compresses on the fly (2.37 MB for `main.dart.js`); a precompressed `gzip -9` file is 2,195,545 bytes (−7 %).
  Brotli was not measured (no tool on the Mac), so no number is claimed.
- nginx serves `Cache-Control: no-cache` + ETag on every file: correct while `main.dart.js` has no content hash.
- The nginx config lives only on the server (`/opt/almotaheda/web/nginx.conf`): any change is a deploy step for the
  owner to approve.

## 6. Monitoring added

- **Slow requests:** a warning `Slow request: {Method} {Route} answered {Status} in {ElapsedMs} ms` above
  `Monitoring:SlowRequestMs` (default 1000). The route is the template (`/api/users/{id}`), never ids or the query string.
- **Slow SQL:** a warning `Slow SQL command: {ElapsedMs} ms in {Context}: {CommandText}` above
  `Database:SlowCommandMs` (default 500), on every module's context. EF sends values as parameters, so the text holds
  no values; they are never logged.
- Test: `SecurityLoggingTests.Slow_requests_and_slow_sql_are_warnings_with_the_route_template_and_no_values`.

## 7. Tests run

Finance 217/217, Workforce 349/349, Subcontractors 345/345, Projects (workspace, expenses, custody, daily) 158/158,
Integration money chains 11/11, Api architecture 9/9, Access logging 2/2. Each new P0 test was also run against the old
code and failed there.
