# 008 — Core domain entities and deterministic seed data

- **Status:** done (56 Domain tests + 8 seed tests green; build 0 warnings / 0 errors)
- **Priority:** Must (foundation for 001, 003; input of 009)
- **HLD reference:** `docs/HLD.md` §3 (A2, A4, A5, A7), §4 (data model), §7 ("Swagger & manual testability")
- **Brief requirement:** Scenario A core requirements 1–3 (resource-constrained booking, availability, confirmed appointment record) all need these entities.

> [!IMPORTANT]
> **Scope:** Domain entities + deterministic in-memory seed only. **No endpoint, no repository, no handler** in this spec. `009` exposes `service-types` and `vehicles`; `003`/`001` consume technicians, bays and appointments.

## Goal
Model the resources a booking is made of — skill, service type, technician, service bay, customer, vehicle, appointment — as plain C# in `Domain` (0 NuGet), with invariants enforced in constructors, plus a fixed seed so Swagger / `requests.http` / tests can use known UUIDs.

## Behaviour

### Entities (all `Domain`, all derive from `Entity<Guid>`)
| Entity | Fields | Invariants (constructor throws `ArgumentException` otherwise) |
|---|---|---|
| `Skill` | `Id`, `Name` | id not empty; name not blank |
| `ServiceType` | `Id`, `Name`, `DurationMinutes`, `RequiredSkillId`, `RequiredBayType` | id/skill not empty; name not blank; duration `> 0`; `RequiredBayType` is a defined `BayType` (A2) |
| `Technician` | `Id`, `DealershipId`, `Name`, `IsActive`, `SkillIds` | ids not empty; name not blank; `SkillIds` has no empty id; duplicates collapsed. `HasSkill(skillId)` |
| `ServiceBay` | `Id`, `DealershipId`, `Name`, `BayType`, `IsActive` | ids not empty; name not blank; `BayType` defined |
| `Customer` | `Id`, `Name`, `Email`, `Phone` | id not empty; all three not blank |
| `Vehicle` | `Id`, `CustomerId`, `Vin`, `Make`, `Model`, `Year` | ids not empty; VIN is exactly 17 chars (stored upper-case); make/model not blank; `Year >= 1900` |
| `Appointment` | `Id`, `DealershipId`, `CustomerId`, `VehicleId`, `ServiceTypeId`, `TechnicianId`, `ServiceBayId`, `Slot`, `Status`, `CreatedAtUtc`, `CancelledAtUtc` | all ids not empty; `Cancelled` ⇔ `CancelledAtUtc` has a value; `CancelledAtUtc >= CreatedAtUtc` |

Value objects / enums:
- `BayType { General, Lift, Alignment, EV }` — shared by service types and bays (HLD §4 "bay_type standardization").
- `AppointmentStatus { Confirmed, Cancelled }` — v1 only (see `docs/future-plan.md`, nothing else is added).
- `TimeSlot(Start, End)` — UTC, **half-open `[Start, End)`** (A7). `End > Start`. `Overlaps(other)` ⇔ `Start < other.End && End > other.Start`.

### Seed (`Infrastructure/Mock/MockSeedData`)
Deterministic UUIDs (readable, repeat-digit pattern like the dealership seed). Two dealerships already exist (`…1111`, `…1112`).

| Kind | Count | Notes |
|---|---|---|
| Skills | 4 | General Service, Brake & Suspension, Wheel Alignment, EV Systems |
| Service types | 4 | Oil Change 30 min (General skill, `General` bay); Brake Service 90 min (Brake skill, `Lift`); Wheel Alignment 60 min (Alignment skill, `Alignment`); EV Battery Check 60 min (EV skill, `EV`) |
| Technicians | 4 per dealership (8) | Three specialists who hold General Service plus exactly one specialty (Brake, Alignment, EV), and, since spec 011, **one General-only technician** (one skill). So 4 General-capable technicians per dealership, one per other skill. 14 `technician_skills` rows in total |
| Service bays | 5 per dealership (10) | 2 × `General`, 1 × `Lift`, 1 × `Alignment`, 1 × `EV` |
| Customers | 2 | |
| Vehicles | 3 | Customer 1 owns 2, customer 2 owns 1; unique VINs |

**Seed integrity rule (tested):** every service type has at least one technician and one bay at *each* seeded dealership able to serve it; every foreign key (dealership, skill, customer) points to a seeded row; all ids unique.

**Fixed ids (the same ones `009`, `src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http` and the tests rely on):**

| Kind | Ids |
|---|---|
| Dealerships | `11111111-1111-1111-1111-111111111111` Saigon, `…1112` London |
| Customers | `22222222-2222-2222-2222-222222222222` Tran Thi Mai, `…2223` Le Van Hung |
| Vehicles | `33333333-3333-3333-3333-333333333333` Toyota Camry and `…3334` Honda CR-V (customer `…2222`); `…3335` VinFast VF 8 (customer `…2223`) |
| Service types | `44444444-4444-4444-4444-444444444444` Oil Change, `…4445` Brake Service, `…4446` Wheel Alignment, `…4447` EV Battery Check |
| Skills | `55555555-5555-5555-5555-555555555555` General Service, `…5556` Brake & Suspension, `…5557` Wheel Alignment, `…5558` EV Systems |
| Technicians | `66666666-6666-6666-6666-66666666666{1..3}` Saigon specialists, `…{4..6}` London specialists, `…6667` Saigon General-only, `…6668` London General-only (spec 011) |
| Service bays | `77777777-7777-7777-7777-7777777777{01..05}` Saigon, `…7777777778{01..05}` London |

The customer, vehicle and service-type ids in the HLD §7 example request (`2222…`, `3333…`, `4444…`) are real seeded rows, so that example can be pasted into Swagger as is.

Not seeded here: appointments (003 decides its own sample data).

## API / contract
None. This spec adds no HTTP surface.

## Acceptance criteria
- [ ] `TimeSlot`: partial overlap, contained, identical → `Overlaps` true; **adjacent (`a.End == b.Start`) → false**; non-positive length throws.
- [ ] Each entity rejects every invalid input in the table above, and trims names.
- [ ] `Technician.HasSkill` true only for held skills.
- [ ] `Appointment` cannot be `Cancelled` without `CancelledAtUtc` (and vice versa).
- [ ] Seed integrity rule holds; ids are exactly the documented constants.
- [ ] `Domain` and `Application` still have 0 `PackageReference`; build 0 warnings / 0 errors.

## Edge cases
- `SkillIds` passed as an empty set → technician exists but is never qualified (valid; selection simply never picks them).
- `Vehicle.Vin` lower-case input is normalised to upper-case so uniqueness (Phase 2 unique index) is case-insensitive.
- Domain stores `DateTimeOffset`; `TimeSlot` normalises to UTC so offsets can't leak into overlap maths.

## Tests
| Test | Level | Status |
|---|---|---|
| `TimeSlotTests` (overlap matrix, adjacent, invalid length, offsets) | unit (Domain.Tests) | done |
| `CatalogEntityTests` (Skill, ServiceType, Technician, ServiceBay, Customer, Vehicle) | unit | done |
| `AppointmentTests` (status ⇔ cancelledAt) | unit | done |
| `MockSeedDataTests` (integrity, ids, counts, servable everywhere) | unit over seed (Api.Tests/Infrastructure) | done |

## Decisions and trade-offs
- **`Entity<Guid>`, not `AuditableEntity`, for the new entities.** HLD §4 ER has no audit columns for them; adding `createdBy/updatedBy` everywhere is boilerplate nobody reads. `Dealership` keeps its audit fields (already shipped, spec 007). `Appointment` has `CreatedAtUtc` / `CancelledAtUtc` as the ER says.
- **`Appointment` + `TimeSlot` are domain-only in this slice.** Requested as part of the foundation; nothing calls them until 003/001. They are small and fully tested; the repository/store for appointments is *not* added until a use case needs it.
- **No `Appointment.Cancel()` yet.** The "cannot cancel past/started" rule belongs to 004 and needs `IClock`; adding a half-version now would be guessing.
- **`Customer` and `Vehicle` are included** although the first list did not name them: `GET /v1/customers/{id}/vehicles` (009) cannot exist without them.
- **Duration is not forced onto the 15-min grid.** A5 is about *start* times; keeping the entity permissive avoids a rule HLD does not state.

## AI notes
_(filled after implementation: what AI generated, what was corrected, how verified)_
