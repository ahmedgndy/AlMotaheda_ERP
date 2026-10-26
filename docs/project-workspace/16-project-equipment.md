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
- Price items per hour or month need those units in the price catalog (`MeasurementUnits` has `Day` and `Liter`).
- Depreciation of owned machines is not modelled: the company has no policy (owner question).
- The Projects supplier account (`/api/suppliers/{id}/account`) does not list equipment costs owed to a lessor; they
  are owed and paid through Finance payment requests and shown on the agreement.
- Item-level commitment (the items screen) does not include rental commitments; the project's Equipment group does.
- Equipment photos are project documents linked to the machine (Archive type `Equipment`), so a photo belongs to the
  project it was taken on; there is no company-wide machine photo.
