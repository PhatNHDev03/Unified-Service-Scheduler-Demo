# 003 — Check availability (`GET /v1/availability`)

- **Status:** done (build 0 warnings / 0 errors; live run matches the examples; current test counts are at the end of "AI notes", the totals of the whole suite move with every spec)
- **Priority:** Should (read-only, lets a client pick a `startUtc` for `POST /v1/appointments`)
- **HLD reference:** `docs/HLD.md` §5.2, §7, A2, A4, A5, A7, A9, A10
- **Depends on:** `008` (entities and seed), `009` (service types)
- **Brief requirement:** real-time availability check for a bay **and** a qualified technician for the full duration

> [!IMPORTANT]
> **Scope:** one read-only endpoint. `200 OK` plus the minimum error handling the endpoint cannot work without (malformed or repeated query parameter → `400`, unknown dealership / service type → `404`). Error bodies are the shared `application/problem+json` of spec 010 (`validation_failed`, `dealership_not_found`, `service_type_not_found`). Nothing else: no `suggestedSlots` (belongs to booking `409`), no booking, no write, no caching.

## Goal
Given a dealership, a service type and a dealership-local date, list every start time at which **one qualified active technician and one matching active bay are both free for the whole service duration**.

## Behaviour
1. `date` is the **dealership-local calendar date** (A7). The opening window is `[date + openTime, date + closeTime]` interpreted in `dealership.timeZone` (IANA) and converted to UTC.
2. Candidate starts walk a **15-minute grid** (A5), local-clock aligned, from the opening time. A candidate is kept only if `start + durationMinutes <= closeTime` (the job must finish by closing).
3. Past and current slots are removed: keep only `start > nowUtc` (same rule as booking, `startUtc > nowUtc`). A date entirely in the past returns `slots: []`.
4. A candidate `[start, start + duration)` is **available** when
   - at least one **active** technician of that dealership holding `serviceType.requiredSkillId` has no overlapping `Confirmed` appointment, **and**
   - at least one **active** bay of that dealership with `bayType == serviceType.requiredBayType` has no overlapping `Confirmed` appointment.
5. Overlap is half-open: `a.Start < b.End && a.End > b.Start`. A job ending at 10:00 does not block one starting at 10:00 (`TimeSlot.Overlaps`).
6. `Cancelled` appointments are ignored (A10). There are no shifts or leave (A4): a technician is free for the whole opening window unless booked.
7. Results are **advisory** (A9); booking (spec 001) is the authority. **Availability is per dealership and service type only; the vehicle is not an input.** A listed start can therefore still be refused at booking with `409 vehicle_already_booked` when the customer's vehicle already has an overlapping appointment (at this or any dealership). A client that knows the vehicle should treat the list as "resources are free", not "this booking will succeed". Optionally adding a `vehicleId` parameter is not built. For technicians and bays the list and booking agree exactly (`AvailabilityBookingConsistencyTests`: every start of a mixed-busy day is listed iff booking it succeeds; an unlisted start inside the opening hours is refused as `no_resources_available`).
8. An **inactive dealership** returns `200` with `slots: []`.
9. **Booking horizon (QA-L5):** booking refuses a start at or after `2100-01-01T00:00:00Z` (`start_out_of_range`, spec 001), so availability never lists such a slot: slots are filtered with `start < BookingLimits.MaxStartUtc` (the constant booking uses), and a dealership-local date from `2100-01-02` on (which no time zone can book) answers `200` with `slots: []` without searching. `2099-12-31` still has its slots in Saigon and London; `2100-01-01` has none there (a dealership at UTC+9 or more still shows its early-morning slots, which booking accepts: Asia/Tokyo 08:00 local on 2100-01-01 is 2099-12-31T23:00Z, while UTC+8 08:00 is exactly 2100-01-01T00:00Z, the first refused instant, so Asia/Singapore has none; pinned by `HandleAsync_LastLocalDayBeforeTheBookingBound_*`). Dates before today are not an error either: `slots: []`.

## API / contract
`GET /v1/availability?dealershipId={uuid}&serviceTypeId={uuid}&date=YYYY-MM-DD` — all three parameters required.

`200 OK`, `application/json`, camelCase (HLD §7 example):
```json
{
  "dealershipId": "11111111-1111-1111-1111-111111111111",
  "serviceTypeId": "44444444-4444-4444-4444-444444444444",
  "date": "2027-01-12",
  "timeZone": "Asia/Ho_Chi_Minh",
  "durationMinutes": 30,
  "slots": [
    { "startUtc": "2027-01-12T01:00:00Z", "endUtc": "2027-01-12T01:30:00Z" },
    { "startUtc": "2027-01-12T01:15:00Z", "endUtc": "2027-01-12T01:45:00Z" }
  ]
}
```
Slots are ordered by `startUtc` ascending. `endUtc = startUtc + durationMinutes`.

| Status | When |
|---|---|
| `200` | valid query (possibly `slots: []`) |
| `400` `validation_failed` | parameter missing, repeated (`date=a&date=b`) or not parseable (guid / `YYYY-MM-DD`). `errors` names the parameter; a bad `date` always carries the `YYYY-MM-DD` hint (also for `date=`), and nothing the client sent is echoed (spec 010) |
| `404` `dealership_not_found` / `service_type_not_found` | dealership or service type does not exist (checked before the date horizon below) |

## Acceptance criteria
- [x] Seeded Saigon, Oil Change (30 min), `2027-01-12`, no bookings → `200`, 35 slots, first `01:00Z`, last `09:30Z` (08:00–16:30 local), all on the 15-minute grid.
- [x] A 90-minute service: last start is 15:30 local (`08:30Z`) — never a slot that ends after closing.
- [x] Booking the only technician with the required skill for a window removes every slot that overlaps it, and **keeps** the slots that merely touch it (adjacent).
- [x] Booking the only matching bay removes the same slots even though technicians are free (needs a technician **and** a bay).
- [x] Two technicians but one booked → slots stay available (any free resource is enough).
- [x] `Cancelled` appointments do not block.
- [x] Appointments of another dealership never block.
- [x] `now` in the middle of the day removes slots with `start <= now`; a past date → `slots: []`.
- [x] Inactive technician / bay are not counted.
- [x] Time-zone correctness: London dealership (`Europe/London`) in winter (UTC = local) and Saigon (UTC+7) give the right UTC window.
- [x] Missing, repeated or bad parameter / bad date → `400 validation_failed`; unknown dealership or service type → `404` (`dealership_not_found`, `service_type_not_found`).
- [x] (QA-L5) `2099-12-31` has slots, all before `2100-01-01Z`, and the last one books (`201`); `2100-01-01` (Saigon, London), `2100-01-02`, `2500-06-15`, `9999-12-31` → `200` `slots: []` (`AvailabilityHorizonContractTests`, `GetAvailabilityQueryHandlerTests`).
- [x] Route appears in `/swagger/v1/swagger.json`; `Domain` and `Application` keep 0 NuGet; build 0 warnings / 0 errors.

## Edge cases
- Opening time not on the grid (e.g. 08:10): first candidate is the next grid point (08:15).
- Service longer than the opening window → `slots: []`.
- Opening hours are converted with the offset in force at each clock time (`DealershipCalendar`, spec 001). A time inside a spring-forward gap is moved one hour forward; when that makes the window empty or backwards (open 01:30, close 02:00 or 02:30 on 2027-03-28 in London) the dealership is **closed that date**: `200` with `slots: []`, never a `500`. A window across a change is measured in real time (London 00:30-04:00 on 2027-10-31, a 25-hour day, is 4 h 30 min = 17 starts of 30 min); the seeded London hours 08:30-17:30 are 07:30Z-16:30Z on 2027-03-28 and 08:30Z-17:30Z on 2027-10-31 (35 starts each). An opening time inside the repeated hour of a fall-back night uses the second occurrence (standard time). The `Dealership` constructor rejects an unknown IANA zone, so a bad zone cannot reach this code.
- Assumes every IANA offset is a multiple of 15 minutes (true for all current zones), so the local grid equals a 15-minute UTC grid. Asia/Kathmandu (UTC+05:45) is the test for it: 08:00 local is 02:15Z, 35 starts, all on the local quarter hour.

## Tests
| Test | Level | Status |
|---|---|---|
| `AvailabilityCalculatorTests` (grid, closing, overlap, adjacent, tech vs bay, cancelled, past, any-free-resource) | unit (Domain) | done |
| `GetAvailabilityQueryHandlerTests` (window conversion per time zone, filters by skill / bay type / dealership / active, 404 cases, inactive dealership) | unit (in-memory store + fake clock) | done |
| `InMemoryAvailabilityRepositoriesTests` (technicians, bays, appointments filters, default seed) | infrastructure | done |
| `GetAvailabilityContractTests` (shape, seeded numbers, bookings removing slots, 400, 404, swagger route) | API (`WebApplicationFactory`, fake clock) | done |
| `AvailabilityHorizonContractTests` + two horizon cases in `GetAvailabilityQueryHandlerTests` (UTC+14 dealership on the bound day, local dates no zone can book) | API + unit | done |
| `AvailabilityTimeZoneTests` (London 2027-03-28 and 2027-10-31, window across the fall-back change, Kathmandu, hours made impossible by the clock change, UTC+8 vs UTC+9 on the last bookable day) | unit (in-memory store + fake clock) | done |
| `ClockChangeContractTests` (gap hours: availability `200 []`, booking `400 outside_opening_hours`) | API | done |
| `AvailabilityBookingConsistencyTests` (listed start ⇔ booking `201`; unlisted ⇒ `409 no_resources_available`; HTTP sample) | unit + API | done |
| `SpecialistLastSelectionTests.GetAvailability_AfterTwoSimultaneousOilChanges_*` (technicians are the limit: Brake not offered while An is busy; General limited by bays) | API | done |

## Decisions and trade-offs
- **Pure calculator in `Domain/Services`.** The slot walk is the business rule, so it is a plain static function over `TimeSlot`s (no I/O, no clock): easy to test first and easy to review. The handler only loads data and converts time zones.
- **Linear scan, not binary search.** The cost is `O(slots × (T+B) × A)` (A = the dealership's confirmed appointments that day); with at most a handful of appointments per resource per day a plain `Any(overlaps)` is simpler and just as fast. HLD §5.2 and §10 now say so (three data queries plus a linear scan, no sorted interval lists). Revisit only if profiling says so.
- **`IClock`** (Application abstraction, `SystemClock` in Infrastructure): the only way to test "past slots are hidden" deterministically (testing rule: no `DateTime.UtcNow` in domain/application).
- **Minimal `404`/`400` now** instead of strictly "200 only" like 007/009: an availability call with an unknown id has no meaningful `200` (no time zone or duration to report) and would otherwise be a `500`. These first used the framework default `ProblemDetails`; spec 010 replaced it with the shared body (`code`, `traceId`, `errors`) and the same codes.
- **No `[Produces("application/json")]` on the controller** (also removed from `LookupsController`): it overrides the content type of every result, so a validation `400` came out as `application/json` instead of `application/problem+json` (QA-L1). Success responses are JSON by default anyway.
- **A repeated query parameter is a `400`** (`ProblemResults.RejectRepeatedQueryParameters`, also used by `GET /v1/dealerships`): the binder would silently use one of the values.
- **`date` is `[BindRequired]` text, parsed by hand**: a missing `date` is reported by the binder, an empty one (`date=`) binds as null and gets the format hint, and a value that merely contains letters of the hint (`a`, `MM`) is no longer mistaken for an echo of the input.
- **No seeded appointments.** Fixed future dates in a seed go stale; the bookings that create busy time arrive with spec 001. Tests insert appointments directly into an isolated store.

## AI notes
- **Order of work:** calculator tests (RED, missing type) → calculator; handler tests (RED, missing `Availability` namespace and `IClock`) → handler and repos; contract tests (RED, 12 of 14 failing) → controller.
- **Corrected along the way (real, not staged):**
  - One of the agent's own calculator tests was wrong (it expected a free slot while both technicians were booked); the code was right. Replaced by two clear tests (all technicians busy, all bays busy).
  - `DateTimeOffset` serialises as `+00:00`, but the HLD example shows `Z`; the response now carries UTC `DateTime` and a test asserts the raw string.
  - `DateOnly` model binding is lenient (`12-01-2027` parses as MM-dd-yyyy), so the date is bound as text and parsed strictly with `yyyy-MM-dd`.
- **Honest note:** the three in-memory repositories were written together with the handler, so their dedicated tests came after the code, not before.
- **Verified:** `dotnet build -warnaserror` 0 warnings, 160 tests pass (73 Domain + 87 Api), live run on Saigon (35 slots, `Z` timestamps), London summer (BST, 31 slots for 90 min), 400, 404, past date `slots: []`, swagger lists the route.
- **Audit round (agent D5, real):** 003-1 documented (availability ignores the vehicle, spec behaviour 7 and HLD A9/A11/§5.2); 003-3 DST days, quarter-hour zone and the UTC+8/UTC+9 horizon arithmetic pinned (`AvailabilityTimeZoneTests`, mutation "opening = local midnight + open_time" turned 18 tests red); 003-4 hours made impossible by a clock change close that date (`OpeningWindow` returns `null`) and `Dealership` rejects an unknown zone; 003-5 HLD says three queries and a linear scan; 003-6 the UTC+8 typo above is now UTC+9 (arithmetic: 08:00 at UTC+8 is exactly the bound, so no bookable slot; at UTC+9 it is 23:00Z the day before); 003-7 consistency test added. `FirstUnbookableLocalDate` stays an **equivalent mutant**: moving it later changes nothing observable because the `start < MaxStartUtc` filter yields the same empty list; it is only a short-circuit that keeps the maths away from `DateOnly` limits (a test for `9999-12-31` still needs it).
- **Verified now:** `dotnet build -warnaserror` 0 warnings; Domain 99 + Api 572 tests pass without Docker (the counts in the first AI note above are history).
