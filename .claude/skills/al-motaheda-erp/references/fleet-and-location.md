# Fleet, vehicle GPS, site-engineer location, fuel claims (load only for this work)

The labels were checked on **2026-10-26**. Check them again with `git grep -l <symbol> origin/main -- src` and
`git log --oneline origin/main..<branch>`.

Source of truth:
- `docs/project-workspace/05-fleet.md`
- `12-treasury-custody.md` (vehicles, drivers, operating custody, claims, violations, HR referrals)
- `14-fleet-gps.md`
- `15-fuel-claims.md`

`docs/qa/location-and-notifications.md` is **out of date**. It says there is no tracking and no push, but both now
exist.

| Rule | Status | Where |
|---|---|---|
| Vehicles, drivers (HR employees, `IEmployeeDirectory`), assignments with hand-over between drivers, operating custody, expense claims with evidence, violations and HR referrals | VERIFIED IMPLEMENTED | Fleet `Features/{Vehicles,Assignments,Claims,Violations,Attachments}` |
| Vehicle GPS: the driver's company phone is the only source (`Fleet:Gps:Provider` = `DriverPhone`). Positions are ingested idempotently, unique on `(UserId, ClientPointId)`. Trips, stops and gaps are **computed on read** by `TripSegmenter` and never stored. Health comes from `TrackingHealth`, and a silence alerts the Executives | VERIFIED IMPLEMENTED (on `origin/main`; a few follow-up commits may still be on `feature/fleet-gps-monitoring`) | Fleet `Features/Gps`; doc 14 |
| Positions are visible only with **fleet Edit**. fleet View (drivers, the accountant) never returns a position. The vehicle a position belongs to comes from the caller's own assignment, never from the client | VERIFIED IMPLEMENTED | doc 14 §4 |
| Site-engineer location: the engineer opts in per project, positions are recorded, there is a team view and outside-site alerts | VERIFIED IMPLEMENTED | Projects `Features/SiteLocation` (`/api/projects/{id}/site-location…`) |
| Engineer site **attendance** as a record (check-in inside the radius, checked on the server) | UNKNOWN (not found; site-location monitoring is not attendance) | Ask before building |
| Site attendance and vehicle tracking are **separate workflows**: different tables, endpoints, permissions and consent notices. On Android they share one foreground service | VERIFIED IMPLEMENTED | doc 14 §1 |
| Background delivery is best effort, within platform limits: force-stop, a reboot without "all the time" permission, and OEM battery killers stop it. iOS, macOS and web don't track in the background. The server shows `Offline` with the real last time and never invents a cause | VERIFIED IMPLEMENTED | doc 14 §3 and §5 |
| Simplified fuel claim: the vehicle's fuel comes from `Vehicle.FuelPriceItemId` or the Fuel category item that matches the fuel type. Three camera photos are required (receipt, pump display close-up, vehicle at the pump). The total is read by on-device OCR (ML Kit Latin, bundled). The amount goes through the central Price Control check. A typed amount is `ManualCorrection` and gets flagged | VERIFIED IMPLEMENTED **on unmerged branch** `claude/fuel-claim-simplify-c3d9bc` only | Fleet `Features/Claims`; migration `CameraFuelClaims`; doc 15 |
| One outstanding fuel claim per vehicle (`Submitted`/`Escalated`/`EvidenceRequested`). Another is refused with 409 `fuel_claim_outstanding`, under the vehicle's application lock and the filtered unique index `UX_VehicleExpense_OutstandingFuel` | VERIFIED IMPLEMENTED **on the same unmerged branch** | doc 15 §6 |
| Releasing the fuel-claim change: the API then refuses the old fuel form, so ship it together with the app version that has the new form | VERIFIED (doc) | doc 15 §9 |
| Odometer and other vehicle expenses (maintenance, tolls) keep amount, receipt and optional odometer | VERIFIED IMPLEMENTED | doc 15 intro |
| Thresholds for claims and evidence: `Fleet:ClaimExecutiveApprovalAbove`, `MaxClaimAgeDays`, `Image/DocumentMaxMegabytes`, `Fleet:Gps:*` | VERIFIED IMPLEMENTED | README "Deployment notes"; doc 14 §3 |

## When changing this area
- Reuse what exists: `VehicleGpsPoint`, `TripSegmenter`, `TrackingHealth`, Fleet assignments and the HR employee
  directory. Don't add a second tracking pipeline or a second driver register.
- Distances are "estimated": great-circle and not map-matched. Gaps are reported apart (`unmeasuredKm`) and never
  added to the distance. Days follow `Projects:TimeZone` (Africa/Cairo), and stored times are UTC.
- Raw positions are personal data. They are not audited and are deleted after `RetentionDays`. Don't log them.
- Tests: `TripSegmenterTests`, `TrackingHealthTests`, `VehicleGpsTrackingTests` (database) and
  `VehicleApiSecurityTests` in `tests/Modules/AlMotaheda.Modules.Fleet.Tests`.
