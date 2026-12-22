# 011 — Keep specialists free: prefer the technician with the fewest skills

- **Status:** done (both stores; the PostgreSQL candidate SQL ran against PostgreSQL 17)
- **Priority:** Could (improves how many bookings fit; not required by the brief)
- **HLD reference:** §5.1 step 5 (technician selection), A2 (service type needs one skill), §12
- **Origin:** black-box QA finding QA-M3 in `docs/review-findings.md`. User approved the idea ("prefer the General technician for General work so specialists stay free for specialist work").

## Problem
Today the choice among free, qualified technicians is "fewest Confirmed appointments on the dealership-local day, then lowest id". In the seed every technician holds General Service plus one specialty, so an Oil Change (General) can take the only Brake technician. A Brake booking at the same time then gets `409 no_resources_available` although other technicians are idle.

## Behaviour
1. Seed: each dealership gets one **extra** technician who holds **only** General Service (4 technicians per dealership: 3 as today, plus one General-only). Deterministic ids continue the existing pattern (`…6667` Saigon, `…6668` London, or the next free ids; keep them documented in the seed header).
2. Selection order among free qualified technicians: (a) fewest Confirmed appointments on the dealership-local day (unchanged), then (b) **fewest skills held**, then (c) lowest id.
   - Keeping the daily load first preserves the fairness rule from the HLD; the skill count only breaks load ties. Consequence to state in the HLD: once the General-only technician has more appointments that day than a specialist, the next General job goes to a specialist.
3. `TechnicianCandidate` carries the number of skills held; the booking candidate queries (in-memory and PostgreSQL) supply it. The Domain strategy stays pure (no I/O).
4. Availability (`GET /v1/availability`) is unchanged: a slot is offered when at least one qualified technician and one bay are free. It does not predict which technician booking will pick.
5. Idempotency, cancel, retry loop, constraints: unchanged.

## Acceptance criteria
- [x] Strategy unit tests (Domain): load beats skill count; equal load -> fewer skills wins; equal load and skills -> lowest id (RFC UUID order); single candidate; empty list throws (existing).
- [x] With the new seed, two Oil Changes at the same time go to the General-only technician first and then to a specialist; a Brake booking at the same time as **one** Oil Change still succeeds (the QA-M3 scenario: Oil Change 09:00, then Brake 09:00 -> both `201`).
- [x] The protection covers **one** concurrent General job per slot only: a *second* simultaneous General job (the seed has 2 General bays, so this is normal) takes An, the lowest-id idle specialist and the only Brake technician, and a Brake at that time gets `409`; a third takes Khoa (Alignment), then Ha (EV): among equal idle specialists the lowest id is used up first (Brake, then Alignment, then EV). Documented limit: specialists are protected only while a General-only technician is free (audit 011 G1).
- [x] Parallel tests: N parallel Oil Change requests for one slot -> never a double booking. With bays as the limit (2 General bays) exactly 2 `201`. With technicians as the limit (4 technicians, 6 bays) **3 or 4 `201`, not exactly 4**: the retry is bounded to 3 rounds (`MaxAttempts`), and contenders that read the same state choose the same technician, so a request can lose all 3 rounds although a technician is free (HLD §5.1 step 7, audit 001-7 / 011 G2; the test asserts 3..4, distinct technicians and bays, every other response `409`).
- [x] Existing tests that counted technicians or assumed which technician is chosen are updated, each listed in the AI notes with the reason. Seed counts are updated (technicians 6 -> 8, skills held 12 -> 14).
- [x] Availability slot counts for services other than General are unchanged; General availability is unchanged unless a bay (not technician) limits it.
- [x] Build 0 warnings; `Domain` and `Application` still 0 NuGet; specs 001/008, HLD §5.1/§12 and `docs/review-findings.md` (QA-M3) updated.

## Edge cases
- Technician skill count is the number of skills held, not the number of service types.
- PostgreSQL candidate query must return the same count; run for real (`ListFreeTechniciansAsync_ReturnsQualifiedFreeTechniciansWithTheirDailyLoad`, passing). Its day-count subquery also says `dealership_id = t.dealership_id` (EXPLAIN: HLD §6.3).
- The seeder / `technician_skills` rows: the General-only technician has exactly one `technician_skills` row.

## Tests
| Test | Level | Status |
|---|---|---|
| `TechnicianSelectionStrategyTests`: load beats skill count, equal load -> fewer skills, equal load and skills -> lowest id (RFC order), input-order independence, single candidate, empty throws | unit (Domain) | done (3 were red first) |
| `SpecialistLastSelectionTests.Post_OilChangeThenBrakeAtTheSameTime_*` and `Post_BrakeThenOilChangeAtTheSameTime_*` (QA-M3 on a fresh day, both orders), `Post_OilChangeAtLondon_*` | API | done |
| `SpecialistLastSelectionTests.Post_TwoOilChangesAtTheSameTime_*`, `Post_ThirdConcurrentGeneralJob_*`: the second job takes the Brake technician and a Brake then gets `409` (asserted in the Two test); the third takes the next specialist in id order (Alignment) | API | done |
| `SpecialistLastSelectionTests.Post_SecondOilChangeLaterThatDay_GoesToASpecialistAndALaterBrakeGets409` (pins the count-first limit: Oil Change 09:00 -> Bao, 11:00 -> An, Brake 11:00 -> `409`) | API | done |
| `SpecialistLastSelectionTests.Post_SixteenParallelOilChangesWithPlentyOfBays_*` (4 technicians, 6 bays: exactly 4 `201`, distinct technicians and bays); existing `Post_SixteenParallelRequestsWithTwoBays_*` (bay limit: 2 `201`) | API | done |
| `SpecialistLastSelectionTests.GetAvailability_AfterOneOilChange_*` (availability unchanged in meaning: Brake still offered, Oil Change limited only by bays) | API | done |
| `SpecialistLastSelectionTests.GetAvailability_AfterTwoSimultaneousOilChanges_*` (availability agrees with booking when technicians are the limit: Brake not offered while An is busy, Alignment still offered, General limited by bays; audit 011 G4) | API | done |
| `MockSeedDataTests`: counts 8 technicians, exactly one General-only technician per dealership, specialists keep their ids and two skills, 14 skill rows | unit (seed) | done |
| `InMemoryBookingSessionTests.ListFreeTechniciansAsync_ReportsHowManySkillsEachTechnicianHolds` | infrastructure | done |
| `PostgresBookingSessionTests.ListFreeTechniciansAsync_ReturnsQualifiedFreeTechniciansWithTheirDailyLoad` (expects `SkillCount`) and `PostgresSchemaTests` counts (8 / 14) | Docker | passing (first real run) |

## Decisions and trade-offs
- **User decision (final): load first, skills second; do not change the order.** Keeps the HLD fairness rule and avoids piling every General job on one person. The price, stated plainly in HLD A11 / §5.1 step 5 / §12 and in spec 001: the General-only technician protects the specialists only while it is no busier that day than they are. Example on the Saigon seed: Oil Change 09:00 -> Bao (load 1); Oil Change 11:00 -> An (load 0, lowest id, the only Brake technician); Brake 11:00 -> `409` although Bao is idle. A test pins this (`Post_SecondOilChangeLaterThatDay_GoesToASpecialistAndALaterBrakeGets409`) so it is not mistaken for a bug.
- **Documented alternative, not built:** order by fewest skills first, then load, then id. It protects specialists all day but ignores fairness (all General work goes to Bao until he has no free slot). It is a one-pair swap in `SpecialistLastTechnicianSelectionStrategy` if specialist protection ever matters more.
- Seed change rather than a smarter algorithm: with every technician holding exactly two skills, no ordering rule can protect specialists; the data has to contain someone who is not one.
- Selection still happens only at booking time; availability stays a simple "any qualified technician and bay free" check.
- **An already-seeded PostgreSQL volume never gets the General-only technicians** (audit 011 G3): `DatabaseInitializer` seeds only when no dealership exists and no migration adds them, so an old volume keeps 6 technicians and the QA-M3 scenario still fails there. Recreate the volume (`docker compose down -v`) before the first Docker run. Doc only; the Docker work stays at the end of the plan.

## AI notes
- Origin: the QA agent found the scenario by running it; an earlier suggestion by the agent ("fewest skills" alone) was wrong for the old seed because all technicians held two skills; caught by reading `MockSeedData.cs` before building anything.
- Built by agent D4, test-first. RED: the three new ordering cases in `TechnicianSelectionStrategyTests` failed against the old strategy (3 failed, 87 passed) before any ordering code changed; after adding the seed technicians, 10 new tests were red (7 API, 3 seed) before the seed edit.
- Mutation checks: removing `.ThenBy(c => c.SkillCount)` turned 3 Domain and 7 API tests red (including the contract test for the booked technician id); swapping load and skills (skills first) turned exactly two tests red (`Choose_LoadBeatsSkillCount_*` and `Post_SecondOilChangeLaterThatDay_*`), which is why the pinning test exists. Both mutations were reverted and the suite is green again.
- Rename: `FewestAppointmentsTechnicianSelectionStrategy` -> `SpecialistLastTechnicianSelectionStrategy` (the old name no longer described the rule); the `ITechnicianSelectionStrategy` interface and its DI registration are otherwise unchanged. `TechnicianCandidate` gained a required `SkillCount` (no default, so a producer cannot forget it).
- Existing tests changed, with the reason:
  - `TechnicianSelectionStrategyTests` (5 existing cases): `TechnicianCandidate` now takes a third argument (skill count 2 for all, so the old expectations still hold); renamed class under test.
  - `BookAppointmentContractTests.Post_ValidRequest_Returns201WithLocationAndTheDocumentedBody`: the first Oil Change of the day now goes to the General-only technician `…6667`, not `…6661`.
  - `InMemoryAvailabilityRepositoriesTests.DefaultSeed_*` (renamed `…FourGeneralServiceTechnicians…`): Saigon has 4 General-capable technicians now.
  - `MockSeedDataTests.Seed_HasDocumentedCounts`: technicians 6 -> 8.
  - `InMemoryBookingSessionTests.ListFreeTechniciansAsync_ReportsTheDailyCountAndSkipsBusyTechnicians`: the candidate carries `SkillCount` (1 for the single-skill test technicians).
  - Docker tests, updated and later run green on PostgreSQL 17: `PostgresSchemaTests` counts 6 -> 8 and 12 -> 14; `PostgresBookingSessionTests.ListFreeTechniciansAsync_ReturnsQualifiedFreeTechniciansWithTheirDailyLoad` now also expects the General-only technician `…6667` and the skill counts.
  - Other test edits that landed in the same files but belong to other specs (audit 011 G5): `GetCustomerVehiclesContractTests` and `ListCustomerVehiclesQueryHandlerTests` (unknown customer -> `404 customer_not_found`, spec 010 / 010-7), `InMemoryAvailabilityRepositoriesTests` (the vehicle-overlap query `ListConfirmedForVehicleOverlappingAsync`, spec 001 review B-4), `GetAvailabilityQueryHandlerTests` (availability duration metric, spec 006; booking horizon, QA-L5), `AppointmentTests` (cancel clamp, B-2, and `HasStarted`, spec 004), `SchedulerApiFactory` (test hooks for specs 005/006/010).
  - Unchanged on purpose: `BookAppointmentCommandHandlerTests`, `BookAppointmentIdempotencyTests`, `BookingWorld` (own small worlds; only the strategy class name changed), `GetAvailabilityContractTests` (a Brake appointment on the Brake technician), the existing 16-parallel test (still 2 `201`, bays are the limit).
- PostgreSQL: the candidate SQL gets `SkillCount` through a correlated subquery on `technician_skills`; the Docker seed path (`DatabaseInitializer`) reads `MockSeedData`, so the two new technicians and their skill rows arrive with no hand-written SQL (no seed copy exists in `Schema/001_initial.sql`). It ran: the seed arrives through `DatabaseInitializer`, which now inserts seed rows **per id**, so a database seeded before this spec also receives the two new technicians (finding 001-10, `DatabaseInitializerTests`).
- Real observation, not a defect: with the count-first order the protection is narrower than the sentence "prefer the General technician for General work" suggests (see the user decision above).
