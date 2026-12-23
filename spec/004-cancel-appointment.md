# 004 — Cancel appointment

- **Status:** done (both stores; the PostgreSQL conditional `UPDATE` ran against PostgreSQL 17)
- **Priority:** Should
- **HLD reference:** §5.3 (Cancel), A10, §7 (API table)
- **Brief requirement:** a booking can be cancelled, and cancelling frees the technician, the bay and the vehicle immediately.

## Goal
Let a customer or dealership cancel an upcoming appointment so the slot becomes bookable again.

## Behaviour
- `DELETE /v1/appointments/{id}` on a **Confirmed** appointment that has **not started** sets `status = Cancelled` and `cancelledAtUtc = now` (`IClock`). The row is kept, not deleted (history, audit).
- Cancelling an already **Cancelled** appointment is a no-op that still returns `204` (idempotent). This check comes first, so an old cancelled appointment never turns into a `409`.
- A **Confirmed** appointment with `start <= now` (started or in the past) cannot be cancelled: `409 appointment_already_started`.
- Unknown id → `404 appointment_not_found`.
- Availability and booking only look at `Confirmed` rows (A10, exclusion constraints are `WHERE status = 'Confirmed'`), so the technician, bay and vehicle are free at once. Nothing else needs to run.
- Two concurrent cancels of the same appointment both end in `204`: the write is conditional (`WHERE status = 'Confirmed'`), the second one changes nothing.
- No authentication in v1 (out of scope, HLD assumption A8), so anyone who knows the id can cancel. Documented trade-off.

## API / contract
`DELETE /v1/appointments/{id}`, no body.

| Status | When | Body |
|---|---|---|
| `204` | cancelled now, or was already cancelled | none |
| `404` | no such appointment | ProblemDetails, `code = appointment_not_found` |
| `409` | Confirmed and start is now or earlier | ProblemDetails, `code = appointment_already_started` |

`GET /v1/appointments/{id}` afterwards returns the same body with `"status": "Cancelled"` (no new field in v1).

## Acceptance criteria
- [x] Given a Confirmed future appointment, when I `DELETE` it, then `204` and `GET` shows `Cancelled`.
- [x] Given a cancelled appointment, when I `DELETE` it again, then `204` (idempotent).
- [x] Given an unknown id, then `404 appointment_not_found`.
- [x] Given a Confirmed appointment whose start is `<= now`, then `409 appointment_already_started` and it stays Confirmed.
- [x] Given a cancelled appointment whose start is in the past, then `204` (the cancelled check wins).
- [x] Given the only Lift bay is booked, when it is cancelled, then another customer can book the same slot (`201`) and availability lists the slot again.
- [x] Given a vehicle with a booking, when it is cancelled, then the same vehicle can book an overlapping time.
- [x] Given 8 parallel `DELETE`s of one appointment, then all return `204` and exactly one cancel is stored.
- [x] `Appointment.Cancel(now)` returns a Cancelled copy, never changes the original; build 0 warnings; `Domain`/`Application` still 0 NuGet packages.

## Edge cases
- Start exactly equal to `now` counts as started (`<=`), same rule as booking in the past.
- Cancelling never touches other appointments, even adjacent ones.
- Cancel does not re-run any booking rule (opening hours, grid): they were checked when booked.
- Clock skew: if `now` is earlier than the appointment's `CreatedAtUtc` (two servers with different clocks), `cancelled_at` is clamped to `CreatedAtUtc` and the answer is still `204`.

## Tests
| Test | Level | Status |
|---|---|---|
| `Appointment.Cancel` returns Cancelled copy, keeps the rest, idempotent, original unchanged | unit (Domain) | done |
| Handler: cancel, already cancelled, past cancelled, not found, already started, start equal to now | unit (Application) | done |
| `InMemoryAppointmentWriterTests`: cancel replaces a Confirmed row; a second cancel with a later timestamp returns `false` and `cancelled_at` stays the first value; an already Cancelled row is never replaced; unknown id changes nothing; only the row with that id changes. Mutation-checked: without the `Status == Confirmed` condition 3 of the 6 tests fail | integration (in-memory) | done |
| Handler: clock behind `CreatedAtUtc` still cancels and stores `CreatedAtUtc` | unit (Application) | done |
| API: 204 / 204 again / 404 / 409, `GET` shows Cancelled, content type of errors | API | done |
| API: cancel frees bay, technician, vehicle; availability lists the slot again | API | done |
| API: 8 parallel `DELETE`s all `204` | API | done |
| PostgreSQL: conditional `UPDATE` frees the exclusion constraints (`Cancel_FreesTheSlotInTheDatabaseAndIsIdempotent`, `Cancel_EightParallelRequests_AllReturn204AndStoreOneCancellation`) | Testcontainers (needs Docker) | passing; also by hand on `docker compose`: `DELETE` twice → `204` `204`, the row `Cancelled` |

## Decisions and trade-offs
- `Appointment` stays immutable; `Cancel(now)` returns a new instance and the repository replaces/updates the stored one. Simple, and keeps the "cancelled_at iff Cancelled" rule in one constructor.
- New write port `IAppointmentWriter.CancelAsync` instead of widening `IAppointmentRepository` (read side) or reusing `IBookingSession` (which is a booking transaction). One conditional `UPDATE`, so no transaction or retry loop is needed.
- **`Appointment.Cancel` clamps `cancelled_at` to `max(now, CreatedAtUtc)`** so clock skew gives `204`, not a `500` from the constructor rule "cancelled not before created". The rule stays in the constructor; the clamp lives in `Cancel`, the only place that picks the timestamp.
- The handler reads first (for `404`/`409` and idempotent `204`), then writes conditionally. A race between two cancels is harmless; a race between "cancel" and "start time arrives" is not a concern at 15-minute granularity.
- Rejected: hard delete (loses history, breaks audit); `PATCH status` (needs a status model that v1 does not have, see `docs/future-plan.md`).

## AI notes
- **Order of work:** spec → domain/handler/API tests (RED: missing `Cancel`, `HasStarted`, handler) → domain, handler, writer port, in-memory writer, PostgreSQL writer, controller → all green first run.
- **Verified:** build `-warnaserror` 0 warnings; 276 tests pass without Docker (85 Domain + 191 Api); live run against the in-memory API on a spare port: book `201`, other vehicle same slot `409`, `DELETE` `204` twice, `GET` shows `Cancelled`, unknown id `404`, rebook the freed slot `201`.
- **Not verified at that point (history):** the PostgreSQL `ExecuteUpdate` and the two Docker tests (`Cancel_FreesTheSlotInTheDatabaseAndIsIdempotent`, parallel cancels) had not run, because Docker was not available yet. They have run since: see "Real PostgreSQL run" below.
- **Corrections:** none this time; nothing went wrong in the first run. (Not claiming a staged one.)
- **Found by an independent audit after the first version (real):** the audit found no test that would fail if a second cancel overwrote `cancelled_at`, and the "In-memory writer" row of the Tests table described a test that did not exist. Added `InMemoryAppointmentWriterTests` and proved they can fail by temporarily removing the `Status == Confirmed` condition in `InMemorySchedulerStore.TryCancelAppointment` (3 tests red), then restoring it. The audit also found that `Cancel(now)` threw `ArgumentException` when `now < CreatedAtUtc`; fixed test-first with the clamp above.
- **Re-verified after the review fixes:** build `-warnaserror` 0 warnings; 382 tests pass without Docker (85 Domain + 297 Api).
- **Real PostgreSQL run:** the conditional `ExecuteUpdate` and both Docker tests passed on the first real run; nothing in the cancel path needed a change. The slot is rebookable at once because the exclusion constraints only cover `Confirmed` rows (checked: cancel, then book the same lift bay → `201`).
- **Reported by the audit and closed later by spec 010:** a malformed id such as `/v1/appointments/not-a-guid` returned an empty `404`; it is now a `404 not_found` `ProblemDetails` (finding 004-6).
