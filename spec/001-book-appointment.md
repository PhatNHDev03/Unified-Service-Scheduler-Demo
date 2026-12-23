# 001 — Book appointment (`POST /v1/appointments`, `GET /v1/appointments/{id}`)

- **Status:** done (in-memory store; the PostgreSQL run of the same flows is spec 002)
- **Priority:** Must
- **HLD reference:** `docs/HLD.md` §5.1, §7, A1–A10
- **Depends on:** `003` (slot rules, `AvailabilityCalculator`), `008`, `009`; storage guarantee comes from `002`
- **Brief requirement:** book an appointment for vehicle + service type + dealership + time; check that a bay **and** a skilled technician are free for the full duration; store customer, vehicle, technician and bay.

> [!IMPORTANT]
> **Scope:** `POST /v1/appointments` (no `Idempotency-Key`, that is `005`) and `GET /v1/appointments/{id}` (needed so `Location` is a real URL). No cancel (`004`). The double-booking *guarantee* is PostgreSQL's (`002`); this spec defines the use case, the fast-path checks and the retry loop, and runs the same logic against the in-memory store and PostgreSQL.

## Goal
Create a `Confirmed` appointment, choosing a technician and a bay automatically, so that no technician, bay or vehicle is ever double-booked, even under parallel requests.

## Behaviour
Order of checks (HLD §5.1 step 1, then the transaction):
1. **Shape** — missing/invalid body fields → `400` (model binding).
2. **References** — dealership, customer, vehicle, service type must exist → `404`.
3. **Rules** (`400`), checked **in this order, the first failing one is the only answer** (see "Precedence" below):
   - `startUtc` before `2100-01-01T00:00:00Z` (`start_out_of_range`; a technical bound, checked first so the local-day maths below can never overflow);
   - `startUtc > now` (strictly in the future);
   - `startUtc` on the **15-minute grid in the dealership's time zone** (A5), no seconds;
   - `[startUtc, endUtc)` inside the dealership-local opening window of that local day (A7); `endUtc = startUtc + serviceType.durationMinutes`;
   - `vehicle.customerId == customerId` (ownership);
   - dealership is active.
4. **Attempt loop, max 3** — each attempt is one transaction:
   1. vehicle already has an overlapping `Confirmed` appointment → `409` immediately (no retry);
   2. load free qualified active technicians (with their number of `Confirmed` appointments on that dealership-local day) and free active bays of the required type;
   3. none free → `409` + up to 3 `suggestedSlots`;
   4. `ITechnicianSelectionStrategy` picks the technician (**fewest confirmed appointments that local day, then fewest skills held, then lowest id**, spec 011); the first free bay by id is used;
   5. insert and commit. If the store rejects it as an overlap on the technician or bay (`ex_technician_no_overlap` / `ex_bay_no_overlap`, or a deadlock) another request won the race: roll back and **retry with fresh data**. `ex_vehicle_no_overlap` → `409` at once.
5. After 3 lost attempts → `409` + `suggestedSlots`.

**Precedence (audit 001-5; pinned by `BookAppointmentValidationPrecedenceTests`, one fault pair per test).** A request with several faults gets exactly one answer, from the first failing check in this order: invalid `Idempotency-Key` → unknown dealership → unknown customer → unknown vehicle → unknown service type (each `404`) → `start_out_of_range` → `start_in_past` → `start_off_grid` → `outside_opening_hours` → `vehicle_not_owned` → `dealership_inactive` (all `400`) → inside the attempt loop: `vehicle_already_booked` before `no_resources_available`. Consequences worth knowing: an unknown vehicle plus a past start is a `404`; an off-grid start that is also outside the hours is `start_off_grid`; a vehicle of another customer at a closed hour is `outside_opening_hours`; a busy vehicle wins over "no free technician".

`suggestedSlots`: up to 3 free starts for the same service on the same local day, **nearest to the requested time first** (from `AvailabilityCalculator`), **skipping any time that overlaps the requesting vehicle's own `Confirmed` appointments** (its exclusion constraint is global across dealerships, so such a suggestion would be refused as `vehicle_already_booked`). Conflicts are normal outcomes (log at Information, not Error).

`suggestedSlots` are computed **now**, after the lost races, not at the time of the request. Accepted consequence (audit 001-3): if the lost races left the requested slot free again (a deadlock victim, a rival that rolled back or was cancelled), the requested start is itself the nearest free slot and is suggested first; it is free at that moment, so it is a correct suggestion. If the rivals really took everything, it is not suggested. Both are pinned (`BookAppointmentSuggestionsAfterContentionTests`, `BookingContentionContractTests`). `vehicle_already_booked` carries no `suggestedSlots`.

**Bounded-retry limit (audit 001-7, known and accepted).** The loop has 3 rounds and contenders that read the same state choose the same technician and bay, so at most 3 of N simultaneous contenders for one slot are guaranteed a `201`: a request that lost all 3 rounds gets `booking_contention` even if more technicians and bays are free. Hidden today because each bay type has at most 2 bays. The test with 16 parallel Oil Changes and 4 free technicians therefore asserts "3 or 4 `201`", never exactly 4 (`SpecialistLastSelectionTests.Post_SixteenParallelOilChangesWithPlentyOfBays_*`). Not built: a retry that excludes the resource just lost.

## API / contract
`POST /v1/appointments`, `application/json`:
```json
{
  "dealershipId": "11111111-1111-1111-1111-111111111111",
  "customerId": "22222222-2222-2222-2222-222222222222",
  "vehicleId": "33333333-3333-3333-3333-333333333333",
  "serviceTypeId": "44444444-4444-4444-4444-444444444444",
  "startUtc": "2027-01-12T02:00:00Z"
}
```
`201 Created`, header `Location: /v1/appointments/{id}`, body:
```json
{
  "id": "…", "dealershipId": "…", "customerId": "…", "vehicleId": "…", "serviceTypeId": "…",
  "technicianId": "…", "serviceBayId": "…",
  "startUtc": "2027-01-12T02:00:00Z", "endUtc": "2027-01-12T02:30:00Z",
  "status": "Confirmed", "createdAtUtc": "…"
}
```
`GET /v1/appointments/{id}` → `200` same body, `404` if unknown.

| Status | When |
|---|---|
| `201` | booked |
| `400` | missing/invalid field; `start_out_of_range` (on or after 2100-01-01Z); in the past; off the grid; outside opening hours (including a date on which a clock change closes the dealership); vehicle not owned by customer; inactive dealership |
| `404` | unknown dealership / customer / vehicle / service type (and unknown appointment on `GET`) |
| `409` | `no_resources_available`: no free technician or bay (+ `suggestedSlots`); `vehicle_already_booked` at that time (**no** `suggestedSlots`; possible even for a start that `GET /v1/availability` listed, because availability does not know the vehicle: HLD A9); `booking_contention`: lost the race 3 times (+ `suggestedSlots`) |

Errors are RFC 7807 `ProblemDetails` with a stable `code` extension; `409` slot conflicts (`no_resources_available`, `booking_contention`, not `vehicle_already_booked`) add `suggestedSlots: [{startUtc,endUtc}]`.

## Acceptance criteria
- [x] Valid request on the seeded data → `201`, `Location`, body fields above; `GET` of that location → `200` with the same body.
- [x] `endUtc = startUtc + duration`, `status = Confirmed`, technician holds the required skill, bay has the required type, both belong to the dealership.
- [x] After booking, `GET /v1/availability` no longer lists the overlapping starts for that technician/bay but lists adjacent ones (end-to-end flow).
- [x] Past start, off-grid start (`02:10`), start before opening, end after closing → `400`.
- [x] Vehicle of another customer → `400`; unknown dealership / customer / vehicle / service type → `404`.
- [x] All qualified technicians busy **or** all matching bays busy → `409` with ≤ 3 `suggestedSlots`, nearest first, none overlapping the busy time.
- [x] Same vehicle at an overlapping time (even with free technician and bay) → `409`.
- [x] Suggested slots never overlap the requesting vehicle's own `Confirmed` appointments (in-memory repository query + handler test; the PostgreSQL query `ListConfirmedForVehicleOverlappingAsync` is tested on PostgreSQL 17 too).
- [x] Two bookings of the same service at the same time use **different** technicians when two are free (fewest-load rule), the second is rejected only when all are busy.
- [x] Technician without the required skill is never chosen; selection is deterministic (fewest appointments that day, then fewest skills, then lowest id; spec 011).
- [x] **N parallel requests for one slot with a single technician/bay → exactly one `201`, all others `409`** (in-memory here, PostgreSQL in `002`).
- [x] Lost race (store reports overlap) is retried with fresh candidates and succeeds on another free technician; after 3 failures → `409`.
- [x] Read-only flow test: dealerships → service types → vehicles → availability returns a full day for every seeded service type.

## Edge cases
- Back-to-back bookings (`10:00–10:30`, `10:30–11:00`) never conflict (half-open intervals).
- Start exactly at opening is allowed; end exactly at closing is allowed.
- The daily load count uses the **dealership-local** day (a booking at 23:30 UTC may be the next local day).
- Cancelled appointments do not block and do not count (`004` creates them; the rules already ignore them).
- **Clock-change days (audit 003-4 / 001-8, fixed).** `DealershipCalendar.OpeningWindow` converts the open and the close time each with the offset in force at that clock time. A local time inside a spring-forward gap is moved one hour forward. If the two converted times are equal or reversed (for example opening 01:30 and closing 02:00, or closing 02:30, on 2027-03-28 in London, where 01:00–02:00 does not exist) the dealership is **closed that date**: booking answers `400 outside_opening_hours`, availability `200 slots: []`, never a `500` (it used to throw from `TimeSlot`; tests `OpeningWindow_*Null*`, `BookAppointmentTimeZoneTests`, `ClockChangeContractTests`). An opening time inside the repeated hour of a fall-back night (01:30 on 2027-10-31 in London) uses the second occurrence (standard time, 01:30Z), pinned by `OpeningWindow_OpeningTimeInTheRepeatedHour_UsesTheSecondOccurrence`; the seeded dealerships never open then. A window that spans the change (00:30–04:00 on 2027-10-31) is 4 h 30 min in real time. Seed hours (London 08:30–17:30) never touch a change: on 2027-03-28 they are 07:30Z–16:30Z, on 2027-10-31 08:30Z–17:30Z.
- **Time zone must exist (audit 003-4).** `Dealership` refuses an unknown IANA zone when it is built (`ArgumentException`), so seed, mapper and tests fail at construction instead of in a request. A bad zone stored in PostgreSQL would now fail when the row is loaded (not run: no Docker).

## Tests
| Test | Level | Status |
|---|---|---|
| `TechnicianSelectionStrategyTests` (fewest load, fewest skills, lowest id tie-break, single, empty) | unit (Domain) | done |
| `DealershipCalendarTests` (local date, opening window, grid check, local-day range, DST) | unit (Application) | done |
| `BookAppointmentCommandHandlerTests` (validation order, 400/404/409, selection, suggestions incl. skipping the vehicle's own appointments, retry loop with a scripted session) | unit/in-memory | done |
| `InMemoryAvailabilityRepositoriesTests.ListConfirmedForVehicleOverlappingAsync...` (only that vehicle, Confirmed, any dealership, adjacent excluded, ordered) | infrastructure | done |
| `InMemoryBookingSessionTests` (overlap rejected like the DB constraint, adjacent allowed, parallel commits) | infrastructure | done |
| `BookAppointmentContractTests` (201/Location/GET, 400s, 404s, 409s, ProblemDetails + suggestedSlots, parallel requests) | API (`WebApplicationFactory`) | done |
| `LookupToAvailabilityFlowTests` (read-only flow, full day for every service type) | API | done |
| `BookAppointmentValidationPrecedenceTests` (14 fault pairs: the first failing check wins, audit 001-5) | unit/in-memory | done |
| `BookAppointmentSuggestionsAfterContentionTests` + `BookingContentionContractTests` (`booking_contention` carries up to 3 free suggestions; requested start may come first when the slot is free again; HTTP via a losing-race session factory, audit 001-3) | unit + API | done |
| `InMemoryBookingSessionFilterTests` + `BookAppointmentResourceChoiceTests` (dealership, active, skill, bay type and `Confirmed` filters; decoys with lower ids never chosen, audit 001-4) | infrastructure + unit | done |
| `BookAppointmentTimeZoneTests`, `ClockChangeContractTests`, `DealershipCalendarTests` (London 2027-03-28 and 2027-10-31, window across the change, hours inside the gap close the day, Kathmandu; audit 001-8 / 003-4) | unit + API | done |
| `AvailabilityBookingConsistencyTests` (every start of a mixed-busy day: listed ⇔ `201`, unlisted ⇒ `409 no_resources_available`, outside hours ⇒ `400`; HTTP sample; audit 003-7) | unit + API | done |
| `DealershipTests` (unknown IANA zone rejected, `CreateNew` has no hidden clock; audit 003-4 / 001-9) | unit (Domain) | done |
| `BookThenAvailabilityFlowTests` (book, slot disappears, adjacent stays, second customer gets another technician) | API | done |

## Decisions and trade-offs
- **One port, two stores.** `IBookingSessionFactory`/`IBookingSession` model "one attempt = one transaction": query candidates, add, commit. PostgreSQL implements it with a real transaction and exclusion constraints (`002`); the in-memory store implements the same contract by re-checking overlap under its lock at commit, so the retry loop, the handler and the API tests are the same code for both.
- **Retry loop in Application** (HLD: Application owns the transaction boundary); **translating `23P01`/`40P01` is Infrastructure's job** and surfaces as `BookingConflictException(constraint)`.
- **Strategy in Domain** (`ITechnicianSelectionStrategy`): swapping the rule never touches I/O code. Deterministic tie-break means concurrent requests contend for the same technician; the bounded retry absorbs it (HLD §5.1).
- **Selection rule is deliberate, with a known limit (spec 011; user decision: load first).** A technician can hold several skills (HLD §2 "Skill model and technician selection"). The original rule "fewest appointments that day, then lowest id" let an Oil Change take the only Brake technician (QA-M3). Spec 011 adds one General-only technician per dealership to the seed and a fewest-skills tie-break after the daily count. Because load comes first, the General-only technician protects the specialists only while it is no busier that day than they are. Example on the Saigon seed: Oil Change 09:00 -> Bao (load 1); Oil Change 11:00 -> An (load 0, lowest id, the only Brake technician); Brake 11:00 -> `409` although Bao is idle. Chosen deliberately to keep the HLD fairness rule; "fewest skills first" is the documented alternative (not built). Pinned by `SpecialistLastSelectionTests.Post_SecondOilChangeLaterThatDay_*`. **It also protects Brake against ONE concurrent General job per slot only** (audit 011 G1): a second simultaneous Oil Change (the seed has 2 General bays, so this is normal) takes An, the lowest-id idle specialist and the only Brake technician, and a Brake at that time gets `409`; among equal idle specialists the lowest id is used up first (Brake, then Alignment, then EV). Pinned by `Post_TwoOilChangesAtTheSameTime_*` and `Post_ThirdConcurrentGeneralJob_*`. Availability is unchanged: it only checks that some qualified technician and bay are free (it does not know the vehicle either: a listed slot can still be `409 vehicle_already_booked`, HLD A9).
- **Errors as data.** `DomainError` gains an `ErrorKind` (`Validation`, `NotFound`, `Conflict`); the API maps kind → status in one place. `409` slot conflicts carry `suggestedSlots` through a small `DomainError` subtype.
- **`GET /v1/appointments/{id}` included** so `Location` is not a dead link and tests can read back what was stored.

## AI notes
- **Order of work:** strategy tests (RED, missing type) → strategy; `DealershipCalendar` tests (RED) → calendar; handler tests (RED, missing handler) → handler, in-memory session and store; API tests (RED, 57 failing on DI and routes) → controllers.
- **Corrected along the way (real, not staged):**
  - `[Required]` written as `[property: Required]` on the request record made MVC throw at runtime ("validation metadata on property... will be ignored"); it must sit on the constructor parameter.
  - `[Produces("application/json")]` on the controller forced errors to `application/json`; removed so `ProblemDetails` is `application/problem+json`.
  - `GetAvailabilityQueryHandler` and booking first duplicated the "load the day and run the calculator" code; extracted `AvailabilitySearcher`, and `DealershipCalendar` for all local-day conversions (also fixes spring-forward gaps instead of throwing).
  - `startUtc` without `Z`/offset would be read in the server's own time zone by default JSON parsing, so it is parsed as text and rejected when it has no designator.
  - A sub-agent black-box run against the live API found `POST` with `startUtc` `9999-12-31T02:00:00Z` returned a `500` with a stack trace (`DateOnly.AddDays` overflow in `DealershipCalendar.LocalDayRange`). Fixed test-first: new `start_out_of_range` `400` for starts on or after 2100-01-01 UTC (a technical bound, not a business rule), checked before any local-day maths. Not fixed yet (reported, design call): body/query validation `400`s carry `errors` but no `code`, with mixed key casing; unknown routes and `405` have empty bodies. (Both were fixed later by spec 010.)
- **Verified:** `dotnet build -warnaserror` 0 warnings; 251 tests pass without Docker (78 Domain + 173 Api); a sub-agent ran 10 black-box scenarios against the running API (9 passed, 1 found the bug above), including 16 parallel `POST`s for one slot (exactly 1 `201`, 15 `409`) on the in-memory store and the lookup-to-availability and book-then-availability flows.
- **Not verified here:** the same behaviour on PostgreSQL (spec 002).
- **Found by an independent review after the first version (real):** (1) suggested slots ignored the requesting vehicle's own appointments, so a suggestion could be refused later with `vehicle_already_booked`; fixed test-first (new repository query, in-memory twin and a handler test that was red first; the PostgreSQL version of the query is written, not run). (2) `DealershipCalendar.OpeningWindow` can throw for unusual opening hours that sit in a DST gap; recorded under Edge cases, not fixed. (3) The idempotency race of spec 005 and the unmeasured throwing booking of spec 006 were found in the same review.
- **Re-verified after the review fixes:** build `-warnaserror` 0 warnings; 382 tests pass without Docker (85 Domain + 297 Api).
- **Audit round after the independent review (agent D5, real):** findings 001-3/4/5/7/8/9 and 003-3/4/7 (see `docs/review-findings.md`). Behaviour changes, test first: `Dealership` rejects an unknown IANA zone (4 tests red), `CreateNew` takes the creation time (1 red), `OpeningWindow` returns `null` for a clock-change-closed date (4 red + 4 red at handler/API level, all were exceptions). Pure test additions (precedence, session filters, contention suggestions, DST days, consistency) were mutation-checked instead: each swapped check, dropped filter, skipped `SuggestAsync`, "midnight + open_time" window and calculator that ignores bays or overruns closing turned the matching tests red.
- **Verified:** `dotnet build -warnaserror` 0 warnings; Domain 99 + Api 572 tests pass without Docker = 671 (before this round 90 + 495 = 585).
- **Verified later on PostgreSQL 17:** the same behaviour through the Docker tests of spec 002 (booking, read back, 409 cases, parallel bookings) and in manual runs by the agent on `docker compose`. Not verified: the `Dealership` zone check on a PostgreSQL row with an invalid zone (the seed rows load fine).
