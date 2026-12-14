# Project equipment: rental agreements, extensions, operating costs and BOQ allocation

Read `05-fleet.md` (the equipment register, assignments and costs this builds on) and `00-overview.md` §3 first.
Decided 2026-10-26.

## 1. Architecture decision record

**Decision.** Project equipment stays in the existing **Fleet module** (schema `fleet`, permission module
`equipment`). It is extended with a project rental agreement (`EquipmentRentalAgreement`) and its approved changes
(`EquipmentRentalChange`), a work item on each project stay (`EquipmentAssignment.ProjectItemId`), a link from a
rental cost to its agreement (`EquipmentCost.RentalAgreementId`) and Price Control on equipment costs. No new module
and no equipment entity in Projects.

**Evidence in the code.**
- The three responsibilities the task separates already have one owner each, all in Fleet:
  - A. company-wide identity: `fleet.Equipment` is "one row per machine for its whole life", unique `AssetNo`,
    `Owned`/`Rented`, never copied per project (`Data/Equipment.cs`).
  - B/C. project usage over time: `fleet.EquipmentAssignment`, one open stay per machine
    (`UX_EquipmentAssignment_Open`), stays never overlap (`AssignmentRules`), history kept.
  - Cost: `fleet.EquipmentCost` with approval (`Recorded → Approved/Returned/Rejected`, recorder can't review), a
    single work item per cost (`ProjectItemId`, composite FK to `projects.ProjectItem (ProjectId, Id)`, decision F1),
    corrections (`EquipmentCostAdjustment`), payments through Finance payment requests
    (`EquipmentCostPaymentSource : IPaymentSource`, `PaymentSourceTypes.EquipmentCostPayment`).
- Projects already reads equipment cost through contracts only: `EquipmentCostSource : IProjectCostSource`
  (group `Equipment`), `EquipmentItemCosts : IEquipmentItemCosts` (the items screen's "Machinery" column). The
  arithmetic is one pure class, `EquipmentCostSettlement` (decision G5), so the summary, the item view and the
  project totals can't disagree.
- Suppliers and lessors are `projects.Supplier`, read through `ISupplierDirectory`; rentals already name the lessor
  that way (`EquipmentRental.SupplierId`). Price Control is `IPriceControl` in Projects.Contracts, already used by
  Fleet for vehicle fuel (`VehicleExpenseEndpoints`).
- Vehicles are already a register category (`EquipmentCategory.Vehicle`) with their own tables and workflows
  (`fleet.Vehicle`, `VehicleExpense`, driver custody). Construction machinery does not use the vehicle-claim
  workflow (driver, odometer, vehicle custody): it uses the equipment cost workflow above.

**Who owns what.**

| Entity | Module | Notes |
|---|---|---|
| Equipment identity, photo/evidence links | Fleet (`Equipment`), Archive (`DocumentLink` type `Equipment`) | One row per machine; photos are project documents linked to it |
| Project assignment, its BOQ item | Fleet (`EquipmentAssignment.ProjectItemId`) | The item is a `projects.ProjectItem` of the same project (composite FK) |
| Rental agreement, extensions, extra charges, return | Fleet (`EquipmentRentalAgreement`, `EquipmentRentalChange`) | Lessor = `projects.Supplier`; documents via Archive type `EquipmentRental` |
| Rental invoices and operating costs (fuel, oil, maintenance, spare parts, transport, other) | Fleet (`EquipmentCost`) | The only place they are recorded; a rental cost under an agreement names it |
| Payments | Finance payment requests (`IPaymentRequests`), settled back into `EquipmentCost` | Unchanged |
| Reference prices and price cases | Projects Price Control (`IPriceControl`, source `EquipmentCost`) | No equipment price list |
| BOQ items and their cost views | Projects (`IEquipmentItemCosts` from Fleet) | Unchanged contract |

**How equipment links to BOQ items and costs.** The stay names the item the machine works for; the app copies it
onto each new cost as the default, and the cost keeps its own one item (F1). Only approved costs are recognized,
and each cost row is counted once by `EquipmentCostSettlement`, whichever agreement, machine or item it names. An
agreement is a commitment, never a cost: its commitment is reported as the Equipment group's `Committed` (what is
agreed and not yet recognized), next to cost and never added to it.

**Alternatives rejected.**
- *Equipment as a Projects entity.* A machine used on three projects would be three rows, so its history,
  maintenance and availability would split, and Projects would grow a second cost workflow beside Fleet's. Fleet's
  cost sources and the Finance payment source would have to move or be duplicated.
- *A new Equipment/Assets module.* Fleet is already that module: the register, assignments, costs, payments and
  the Projects cost contracts live in it and share one transaction and its locks (`AppLock.Equipment`,
  `AppLock.Project`). A new module would mean moving production tables across schemas, splitting one
  transaction into a cross-module one, and a second `IProjectCostSource` for the same machines. The gain would
  be the name only.
- *Changing `EquipmentRental` (machine-level terms) into the contract.* Those terms have no project, no expected
  end and no history of approvals, and are closed when new terms start. They are kept as the register's reference
  rate; an agreement also opens matching terms so the register shows the current rate.

**Future expansion.** Hours and meter readings, partial payments and allocation of one cost over several items
can be added to `EquipmentCost`/`EquipmentAssignment` without new modules. Another module that needs equipment
(maintenance planning, procurement of spare parts) reads it through a Fleet contract, as Projects does now.

## 2. Tables (schema `fleet`, added)

`EquipmentAssignment.ProjectItemId` int null: the work item the machine works for on this stay. Composite FK
`(ProjectId, ProjectItemId)` → `projects.ProjectItem (ProjectId, Id)`. Changing it never moves a recorded cost.

`EquipmentRentalAgreement`: `Number` (`RA-000123`, computed), `EquipmentId`, `ProjectId`, `AssignmentId`, `SupplierId`
(the lessor), `ContractNo` null, `RateBasis` (`Hour`, `Day`, `Month`), `Rate` > 0, `StartDate`, `ExpectedEndDate`
(the original agreed end), `AgreedQuantity` > 0 (billable hours, days or months, typed: never derived from the
calendar), `OriginalAmount` = round(`AgreedQuantity` × `Rate`) (CHECK), `PriceItemId`/`PriceCheck`/`ReferenceMaxPrice`
null, `Status` (`Active`, `Returned`), `ActualReturnDate`, `ActualReturnTime` null, `ReturnCondition` (`Good`,
`Damaged`), `ReturnNotes`, `ReturnedAt`/`ReturnedBy`, `Notes`, `IdempotencyKey` (unique), `RowVersion`. One `Active`
agreement per machine (filtered unique index).

`EquipmentRentalChange` (insert, then decided once): `AgreementId`, `Kind` (`Extension`, `Charge`),
`PreviousExpectedEnd`, `NewExpectedEnd`, `Quantity`, `Rate` (extension only; the rate defaults to the agreement's and
may be a revised one), `Amount` (extension: round(`Quantity` × `Rate`), CHECK; charge: typed), `Reason`, `Status`
(`Requested`, `Approved`, `Rejected`), requested/decided by and at, `DecisionNote`, `IdempotencyKey` (unique),
`RowVersion`. One `Requested` extension per agreement at a time (filtered unique index).

`EquipmentCost` adds `RentalAgreementId` null (FK; only on `Rental` costs), `PriceItemId`, `PriceCheck`,
`ReferenceMaxPrice`, `PriceJustification`, `PriceExceptionId` (all null).

## 3. Rules

- **Billable duration.** The user picks the basis (hour, day, month) and types the billable quantity. The app
  proposes the calendar days for a day basis but the server never assumes it. A rate is never converted between bases.
- **Extension.** Requested with the new expected end, the additional billable quantity, a reason and optionally a
  revised rate; the amount is computed by the server. It counts only once approved by someone else with equipment
  Approve (409 `own_record`). Approval re-checks that the agreement's current expected end is still the one the
  request started from (409 `extension_stale`). The original terms are never edited: the current expected end is the
  newest approved extension's end, or the original one.
- **Extra charge.** A typed amount with a reason (transport, damage, ...); same approval.
- **Commitment.** `OriginalAmount` + approved changes. Pending changes are shown apart and never counted.
- **Rental cost under an agreement.** `Type = Rental`, the same machine, project and lessor, the agreement's basis at
  the agreement rate or an approved extension's rate (or a lump invoice total). Recorded + approved rental costs of
  the agreement can't exceed its commitment (409 `exceeds_commitment`): an extension or charge is approved first.
  A rental cost of a machine that has an agreement on the project must name it (400 on `rentalAgreementId`).
- **Figures of an agreement** (pure class `RentalAgreementFigures`): commitment; awaiting review (recorded costs);
  recognized (approved costs, adjusted); paid (`EquipmentCostSettlement.Paid`); payable outstanding = recognized −
  paid; remaining commitment = max(0, commitment − recognized). The same cost rows feed the project totals, the
  item view and the supplier's payments, so nothing is counted twice.
- **Return.** Records the actual return date (and time), the condition and notes; ends the stay on that date if it is
  still open; the agreement becomes `Returned` and keeps all its history. Refused while an extension waits for a
  decision (409 `extension_pending`). Charges (damage) may still be requested after the return. The expected end
  passing never returns a machine.
- **Price Control.** A cost may name a price item. Fuel is compared per litre, a day basis per day; other bases need
  a price item in the same unit (otherwise 400 on `priceItemId`). Above range: `Block` → 409 `price_above_range`;
  otherwise a justification is required, and under `ExecutiveApproval` a case (`EquipmentCost`) is opened and the cost
  can't be approved until the Executive approves it (409 `price_exception_pending` / `price_exception_rejected`).
  A resubmitted cost withdraws its open case and is compared again. An agreement's price item is copied onto its
  rental costs when they name none; the agreement's own comparison is information only.
- **Committed.** The Equipment group's `Committed` is the remaining commitment of the project's active agreements.

## 4. States shown on a project stay (derived, never stored)

`Archived` (machine lost or retired), `UnderMaintenance`, `Returned` (agreement returned), `Ended` (owned stay ended),
`ExtensionPending`, `AwaitingReturn` (active agreement past its current expected end), `RentalActive`, `Assigned`.

## 5. Endpoints (added)

| Endpoint | Needs |
|---|---|
| `PUT /api/projects/{pid}/equipment/{assignmentId}/item` | equipment Edit. `{ projectItemId?, rowVersion }` |
| `POST /api/projects/{pid}/equipment-rentals` | equipment Edit (and Create when `newEquipment` registers the machine). Agreement + stay (+ machine) in one transaction; `idempotencyKey` |
| `GET /api/projects/{pid}/equipment-rentals` | equipment View. `includeReturned` |
| `GET /api/projects/{pid}/equipment-rentals/{id}` | equipment View; money with See money |
| `POST …/equipment-rentals/{id}/extensions` | equipment Edit. `{ newExpectedEndDate, additionalQuantity, rate?, reason, idempotencyKey }` |
| `POST …/equipment-rentals/{id}/charges` | equipment Edit. `{ amount, reason, idempotencyKey }` |
| `POST …/equipment-rentals/{id}/changes/{changeId}/approve`, `/reject` | equipment Approve, not the requester. `{ note?, rowVersion }` |
| `POST …/equipment-rentals/{id}/return` | equipment Edit. `{ actualReturnDate, actualReturnTime?, condition, notes?, rowVersion }` |
| `PUT /api/projects/{pid}/equipment-costs/{id}/item` | equipment Approve. `{ projectItemId?, rowVersion }`. Moves an approved cost to another item (or none); the amount, payment and history are untouched; the audit trail keeps the old and new item |

Cost create/update add `rentalAgreementId`, `priceItemId`, `priceJustification`. The project equipment list adds
`projectItemId`, `projectItem`, `state` and a `rental` summary (money only with See money). `POST
/api/projects/{pid}/equipment` takes `projectItemId`. Ending the stay of a machine with an active agreement answers
409 `rental_active`: the return ends it. Pending rental changes appear in the work inbox (`EquipmentRental`) for
equipment Approve holders other than the requester.

New error codes: `rental_active`, `extension_pending`, `extension_stale`, `exceeds_commitment`; Price Control codes
as elsewhere (`price_above_range`, `price_exception_pending`, `price_exception_rejected`).

## 6. Tests

Unit `RentalAgreementRulesTests`, `RentalQueryTests`; Api `FleetApiSecurityTests` (every new endpoint: 401, 403,
404, empty forms, completed project); Database `ProjectEquipmentRentalTests` (rental, extension, invoices, payment,
reconciliation, move, return; owned machine across projects; Price Control gate and Block policy; idempotency).

## 7. Not built (gaps)

- No allocation of one cost over several items (F1 stands); no hours/meter readings; one payment per credit cost (F2).
- Rental agreements can't be edited after creation (contract number, notes); correct by a charge or a new agreement.
- (Closed) Price items per hour and month: the price units `Hour` and `Month` are seeded (`PriceControlSeed`), so an hourly or monthly rate is compared with a price of the same unit.
- Depreciation of owned machines is not modelled: the company has no policy (owner question).
- The Projects supplier account (`/api/suppliers/{id}/account`) does not list equipment costs owed to a lessor; they
  are owed and paid through Finance payment requests and shown on the agreement.
- Item-level commitment (the items screen) does not include rental commitments; the project's Equipment group does.
- Equipment photos are project documents linked to the machine (Archive type `Equipment`), so a photo belongs to the
  project it was taken on; there is no company-wide machine photo.

## 8. Equipment requests (engineer asks, manager decides)

**Why.** The engineer role had equipment View only, and sending or renting a machine were direct actions (equipment
Edit), so a site engineer could not ask for a machine at all. A request records what is needed; nothing is on site and
nothing is cost until a manager approves it. It reuses the register, the stay (`EquipmentAssignment`) and the rental
agreement: approving runs `AssignEquipment` / `CreateRentalAgreement` inside the request's transaction (`OwnedTransaction`),
so the request and what it creates are saved together or not at all. There is no second equipment register.

**Table.** `fleet.EquipmentRequest` (`ER-000001`): project, required work item (composite FK to `projects.ProjectItem`),
`Kind`, the machine (`EquipmentId`) or the new machine's names/category/type/serial, start date and optional time,
expected end date and time, responsible person, operator, and for a rental the lessor, contract no., `RateBasis`
(Hour/Day/Month), `Rate`, `AgreedQuantity` (typed in the basis, never derived from dates), `EstimatedAmount`
(= quantity × rate, CHECKed), Price Control columns, `EstimatedFuelCost`, notes, status, round, decision, result ids,
`IdempotencyKey` (unique), `RowVersion`. `CK_EquipmentRequest_KindColumns` enforces which columns each kind needs.

**Kinds.**
- `CompanyEquipment`: an owned register machine, in service, on no project, not a vehicle.
- `NewCompanyEquipment`: a machine not yet in the register; the approver gives its asset number and the approval
  registers it once (owned, good, in service). A serial number already in the register is refused (`serial_no_taken`).
- `Rental`: a rented register machine without an active agreement, or a new rented machine (registered on approval).

**Flow.** Submitted → Approved (start later) → Started; Submitted → Returned → Submitted (same request, next round);
Submitted → Rejected (final; nothing created); Submitted/Returned/Approved → Cancelled (by the requester).
- A start in the future (up to any day; not more than 30 days back) is approved and waits; `POST …/start` (requester,
  or Edit/Approve) creates the stay on or after the day (`request_starts_later` before).
- The machine must still be free at approval/start; the same machine can't be asked for twice over overlapping days
  (`equipment_requested`).
- The approver is never the requester (`own_record`); stale `rowVersion` → 409.

**Permissions.** Engineer default `equipment` = `VC` (was `V`); migration `EngineerEquipmentRequests` adds it only if
absent. Submit/resubmit/cancel/start: equipment Create (project scope). Approve/return/reject: equipment Approve.
Direct register entry (`POST /api/equipment`) now needs Create **and** Approve: adding a company asset is a decision.
Non-approvers without See money see only their own requests; money (rate, estimate, reference, fuel estimate) is shown
with See money or to the requester.

**Price Control.** Only a rental with a price item is compared, in the same unit (`EquipmentPricing.UnitOf`); a unit
mismatch is a field error, never a conversion. Above the range: a justification is required; under ExecutiveApproval a
case opens (source `EquipmentRequest`, added to `CK_PriceException_SourceType`) and the request can't be approved while it
is pending or rejected (`price_exception_pending` / `price_exception_rejected`); under Block it is refused (`price_above_range`),
checked again at approval. No price item: stored as `NoReference` and shown to the approver, never "within range". The
approved rate is the requested one; approval never changes it. No second price catalog.

**Cost.** A request is never cost. The agreement it opens is the commitment (as in §3); invoices remain equipment costs
with their own approval. Pending, returned, rejected and cancelled requests count nowhere.

**Fuel.** The request may carry a fuel estimate (EGP), copied to the stay (`EquipmentAssignment.EstimatedFuelCost`).
The project's equipment list returns `fuel` per stay: `estimated`, `approved` and `pending` sums of the machine's Fuel
equipment costs on the project within the stay, and their counts. With none recorded the sums are `null` ("not recorded
yet"), never 0. Actual fuel is recorded only through equipment costs (or the fleet fuel claims for vehicles); nothing new
is posted.

**Times.** Rental agreements keep optional `StartTime` / `ExpectedEndTime` (from the request or the direct form); on the
same day the end must be after the start.

**Inbox and notices.** Waiting requests go to equipment approvers of the project (never the requester); returned ones to
their requester. Managers are notified on submit; the requester on approval, return and rejection (Platform rules).

**Endpoints.** `GET /api/equipment-requests` (company queue, default Submitted), `GET|POST /api/projects/{pid}/equipment-requests`,
`GET|PUT …/{id}`, `POST …/{id}/approve|return|reject|cancel|start`.

**Tests.** `ProjectEquipmentRequestTests` (DB) and the security matrix in `FleetApiSecurityTests`.


## 9. Equipment owners and usage-billed rentals (2026-12-12)

Owner decisions of 2026-12-12 ("Approve all 6"):

1. **Owners are their own list** (`fleet.EquipmentOwner`, ملاك ومؤجرو المعدات), never suppliers. The migration copies
   every supplier already used as a lessor (agreements, rental terms, equipment requests) once, keeping
   `LegacySupplierId`; a request that still names a supplier is mapped to its owner the same way (`OwnerMapping`).
2. **The Executive's entries count at once.** Anyone else's work, owner-billed fuel and deductions stay `Recorded`
   until an equipment approver who did not record them approves them.
3. **Deductions** follow the same rule; only the Executive may deduct more than is owed (409
   `deduction_exceeds_owed` otherwise; the Executive's is marked `OverAuthorized`).
4. **Payments.** The Executive pays at once from the treasury (approve-and-pay); anyone else raises a Finance payment
   request, or pays cash from their own project custody (held at once, posted when Finance pays).
5. **Fuel.** Fuel the company bought is a project equipment cost (an `EquipmentCost` of type Fuel), never on the owner's
   statement. Fuel the owner billed goes on the owner's statement. Fuel included in the rate, or paid by another party,
   is litres only.
6. **Month** stays on older agreements only; new rentals choose Day, HalfDay, Hour (hours + minutes), Trip, Fixed or
   Custom (a named unit).

**Two kinds of rental.** An agreement with `PricingMethod` is *usage-billed*: the owner is owed its approved work entries
at the frozen agreement rate, plus approved extra charges and owner-billed fuel, less approved deductions. An agreement
without one (all older agreements, and a new one that still names `supplierId` + `rateBasis`) stays *invoice-billed*
exactly as before (sections 1–8). Usage, fuel and deduction endpoints refuse an invoice-billed agreement (409).

**Registry.** `fleet.Equipment` rows with `Ownership = Rented` and an `OwnerId` form the rented-equipment registry. A
**generic** machine (`IsGeneric`, e.g. "tractor") can be on several projects at once; any other rented machine is on one
active rental at a time (`rental_active`). Codes are `RNT-000123` when none is given. Vehicles are refused.

**Tables added:** `EquipmentOwner`, `EquipmentUsage`, `EquipmentFuelRecord`, `EquipmentDeduction`,
`EquipmentOwnerPayment`, `EquipmentOwnerPaymentAllocation`. Columns added: `Equipment.OwnerId/IsGeneric/Default*`,
`EquipmentRentalAgreement.OwnerId/PricingMethod/CustomUnit/FuelIncluded`, `EquipmentRentalChange.ChargeType`.
Migrations: Fleet `20261212101535_EquipmentOwnerAccounts` (with the owner backfill), Finance
`20261212101647_EquipmentOwnerPayments` (new payee, purpose and source codes in the CHECKs).

**Project cost.** A usage-billed rental's approved work and charges are the project's rental cost (equipment group of the
project overview and the item totals), split into paid and unpaid by its owner payments; records awaiting review are
shown apart. Its commitment is the agreed estimate less what is already recognised.

**Endpoints.**
- `GET|POST /api/equipment-owners`, `GET|PUT …/{id}`, `GET …/{id}/statement` (See money; filters projectId,
  equipmentId, agreementId, from, to, kind, paymentStatus).
- `GET …/{id}/payable`, `GET …/{id}/payments`, `POST …/{id}/payment-requests` (payments Create; 409 `exceeds_owed`),
  `POST …/{id}/payments/{paymentId}/void` (payments Approve).
- `GET|POST /api/rented-equipment`, `GET|PUT …/{id}`, `GET …/{id}/statement`.
- `GET /api/projects/{pid}/equipment-rentals/{id}/account`; `POST …/usage|fuel|deductions`;
  `POST …/{usage|fuel|deductions}/{recordId}/approve|reject|reverse` (equipment Approve; a reversal that would leave
  payments uncovered is refused with 409 `would_overpay`).

**Tests.** `EquipmentOwnerAccountTests` (DB: the owner's examples — tractor 13 days × 250 = 3,250; loader 3 h 20 min ×
1,000 = 3,333.33; excavator 3,500 fixed + 2,000 transport; tanker trips — plus parallel generic rentals, review rules,
fuel postings, deductions, reversals, statements, payments, voids and an older supplier rental) and `UsagePricingTests`.

## 10. Three-stage review of rented equipment (owner requests 2026-12-14)

The site engineer (equipment View + Create) adds a rented machine, its owner, the rental and each day's work, and
approves nothing. Three reviews, separate and in order; nothing counts or is paid before its approval. The second
request of the same day replaced the rental-level rate review with a Price Control price per operation (below).

| Stage | Subject | Who decides | Statuses |
|---|---|---|---|
| 1 Registration | `Equipment.RegistrationStatus` (rented machines only) | equipment Approve, not the registrar | Approved, Pending, Rejected, CorrectionRequested |
| 2 Price | each `EquipmentUsage`'s rate against its Price Control item (doc 10) | the Executive in the Price Control Center, for a rate outside the approved price; a rate within it needs no decision | Approved, Pending, Rejected (`priceStatus`) |
| 3 Usage | each `EquipmentUsage` (also fuel and deductions) | an Accountant or an active Executive, with equipment Approve, not the recorder | Recorded, Approved, Rejected, CorrectionRequested, Reversed |

**Financial rule (final).** Stage 3 needs EITHER the Accountant OR the Executive: the first decision is final; a second
reviewer gets 409 `already_decided` naming who decided, in which role and when. A Manager has equipment Approve but is
not a financial reviewer (403 `financial_reviewer_required`). Approval is not payment: the owner is paid through Finance
as before (§9).

**Order.** A day's work can't be approved before its machine's registration nor while its price waits or was rejected
(409 `earlier_stage_pending`). The agreement carries `registrationStatus` and `waitingFor` (`Registration` or null);
each day carries `priceStatus` and its own `waitingFor` (`Registration`, `Price` or null).

**Registration.** A machine registered by anyone but an active Executive starts Pending (from the registry or with a
rental's `newEquipment`). A pending machine is not `available`, is listed only to its registrar and to reviewers, and
can't be rented by anyone else (409 `registration_pending`). The registrar may correct it while it is in review
(`PUT /api/rented-equipment/{id}` with Create): a returned or rejected one goes back to Pending. A material change of an
approved machine (identity or owner) by anyone but the Executive reopens stage 1 (history `Reopened`). Once approved,
the machine and its rental are shared by every engineer of the project (no copy per engineer): any user who can record
on the project records days on it, and every one of them sees the whole history with each day's engineer, rate and
amount.

**Price (stage 2).** The daily rate is a Price Control item of category `EquipmentRental` in the rental's unit (Day,
Hour, Trip, Month; Fixed → Lot; Custom → its unit), e.g. "Excavator daily rate" per Day in EGP — not a rate stored on
the rental or the machine. `GET /api/equipment-rate-items?date=` lists the items with their approved price on that day.
Each day is recorded with `priceItemId` (default: the rental's), `rate` and, outside the approved price, `priceReason`:
- within the approved range (or below it): `WithinRange`/`BelowRange`, price Approved, the day goes to stage 3;
- above it, or no approved price yet: a proposal for that day only. The reason is required (400 `priceReason`); a
  `PriceException` (source `EquipmentUsage`, the usage id) opens in the same transaction, even under the `Warn` policy;
  under `Block` the day is refused (409). The Executive approves it once (that day only), approves it with a new
  approved price (a new range from its date; days before keep their rates), or rejects it. A rejected day is corrected
  by its engineer (`PUT …/usage/{id}`): the old case is withdrawn and the new rate checked again.
- a unit that does not match the rental's (400), an inactive item (400).
History never changes: an approved price is never edited (doc 10), each day keeps the item, rate, check and reason it
was recorded with, and the Price Control Center keeps every case with its decision.

**Usage.** Amount = billable quantity × the day's rate. `POST …/usage/{id}/return` (note required) sends it back; the
recorder corrects it with `PUT …/usage/{id}` (also a rejected one, or one whose price was rejected), which re-prices
and resubmits it. A resend with the same `idempotencyKey` returns the saved account and creates nothing. Approval posts
exactly once: the owner ledger and the project's Equipment cost (Rental, on the rental's work item) are derived from
approved records, under the owner lock, the status check and the row version.

**Executive at once.** An active Executive's own machine and work are approved with them (owner decision 2026-12-12,
history `ApprovedAtOnce`) — only when the registration is approved and the rate is within the approved price; the
Executive's own proposal waits for the Price Control decision like anyone's.

**History and queues.** `EquipmentReviewEntry` is the append-only history of every stage (who, role, when, comment;
a comment is required to reject or return). `GET /api/equipment-reviews?scope=review|mine&stage=` lists what waits for
the caller (with `canDecide`, `canApprove`, `waitingFor`, `priceStatus`, `priceExceptionId`, last decision) or what
they submitted; the `Price` stage lists days whose price case is open (decided in the Price Control Center, not there).
`GET /api/equipment-reviews/history?stage=&subjectId=`. Notices `EquipmentReviewWaiting` (to project managers,
accountants and Executives; also when a registration approval releases days waiting) and `EquipmentReviewDecided` (to
the submitter); a price case notifies the Executive through Price Control.

**Endpoints added.** `POST /api/equipment/{id}/registration/approve|reject|return`; `GET /api/equipment-rate-items`
(equipment View or Create); `POST …/usage/{id}/return`; `PUT …/usage/{id}`; usage bodies gain `priceItemId`, `rate`,
`priceReason`; usage views gain `priceItemId`, `priceItemNameAr/En`, `priceUnit`, `priceCheck`, `priceStatus`,
`priceExceptionId`, `priceReason`, `waitingFor`. Permission changes: renting from an owner and adding a charge need
equipment Create or Edit (checked in the handler; the older supplier path still needs Edit).

**Database.** Fleet migration `20261214123710_EquipmentThreeStageReview`: `Equipment.RegistrationStatus` (default
`Approved`, so every existing machine stays approved), `EquipmentUsage.PriceItemId`, `PriceCheck`, `PriceExceptionId`,
`PriceReason` (null on existing rows, which count as before), table `EquipmentReviewEntry`, and `CorrectionRequested`
added to the usage, fuel and deduction status CHECKs. Projects migration `20261214123716_EquipmentUsagePriceCases`
adds `EquipmentUsage` to `CK_PriceException_SourceType`. Before rollout the Executive adds the equipment-rental price
items (e.g. "Excavator daily rate") in the Price Control Center; without one an engineer can't record a day.

**Tests.** `EquipmentThreeStageReviewTests` (DB): two engineers share one approved excavator (registration first and
final, no duplicate machine, each day keeps its engineer and item, a resend counted once, engineers and a manager can't
approve money, an engineer of another project can't record, Accountant OR Executive once, owner balance and project
cost 2,800); a rate above the approved price waits for the Price Control Center (reason required, can't be approved
first, an engineer can't decide it, rejected → corrected → case withdrawn, approved once for one day only, a new
approved price from its date while earlier days keep their rates, cost 6,400 with the open proposal excluded, the
Executive's own day at once only within the price). `EquipmentOwnerAccountTests` and the daily chain record with a
price item. Flutter: `review_models_test`, `usage_price_form_test` (the amount before submitting, the reason for a
proposal).
