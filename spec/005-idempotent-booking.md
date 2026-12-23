# 005 — Idempotent booking (`Idempotency-Key`)

- **Status:** done (both stores; the PostgreSQL claim, expiry purge and replay ran against PostgreSQL 17)
- **Priority:** Should
- **HLD reference:** §5.1 steps 3 and 6, §6.2, §7 (`422`), §4 `IDEMPOTENCY_KEY`
- **Brief requirement:** a client that retries a booking (timeout, double click) must not end up with two appointments.

## Goal
Make `POST /v1/appointments` safe to retry. Exclusion constraints stop two *different* requests from taking one slot; they do not stop *one request sent twice* from booking two different free technicians or bays. A key does.

## Behaviour
- Optional header `Idempotency-Key`. Without it nothing changes (spec 001).
- Scope is `(customerId, key)`: two customers may use the same key text.
- First request with a key: books as usual. The response is stored with the appointment, in the **same transaction** (all or nothing).
- Same key + same payload: the stored `201` is replayed (same id, same body, same `Location`), nothing new is booked, even if the appointment was cancelled since (we replay what was answered).
- Same key + different payload: `422 idempotency_key_reused`.
- Payload = `dealershipId, customerId, vehicleId, serviceTypeId, startUtc` (as a UTC instant, so `…02:00:00Z` and `…09:00:00+07:00` are the same request). Compared by SHA-256 of that canonical text.
- **Claim first**: inside the attempt's transaction the key is claimed *before* the appointment is inserted. Two identical requests in flight serialize on the key: the second waits, then sees the stored row and replays. This is what makes the concurrent duplicate safe (HLD §6.2, and the "Rejected" row in the HLD change log).
- Only `201` is stored. `400/404/409` roll the transaction back, so the key stays free and a corrected retry is evaluated fresh.
- Rows expire after 24 hours (`expires_at`). An expired row is purged when the same key is used again (the next claim for `(customerId, key)`); **no periodic cleanup job is built**, so rows of keys that are never reused stay until someone removes them. HLD §6.2 says the same.
- Key format: 1 to 128 characters, not blank, no spaces at the ends, header sent once. Otherwise `400 invalid_idempotency_key`. (Real HTTP servers already trim the ends; the padding rule is enforced in the handler and unit-tested.)

## API / contract
`POST /v1/appointments` + header `Idempotency-Key: <text>`.

| Case | Status | Body |
|---|---|---|
| first use, books | `201` + `Location` | appointment |
| replay (same key, same payload) | `201` + same `Location` | the stored appointment: the same stored values written out by the same response code (tests compare the two bodies as text) |
| same key, different payload | `422` | ProblemDetails `code = idempotency_key_reused` |
| bad key text | `400` | ProblemDetails `code = invalid_idempotency_key` |
| booking itself fails (`409`, `400`, `404`) | as spec 001 | nothing stored; key stays free |

## Acceptance criteria
- [x] Given the same key and body sent twice, then both are `201` with the same appointment id and only one appointment exists.
- [x] Given a replay, the second response body equals the first and no extra technician/bay is used.
- [x] Given the same key and a different body (other time, vehicle, service, or dealership), then `422 idempotency_key_reused` and nothing new is booked.
- [x] Given the same body sent as `…Z` and as an equivalent `+07:00` offset, then it replays (same instant).
- [x] Given two customers using the same key text, then both book normally.
- [x] Given a request that failed with `409` (slot full), when it is retried with the same key after the slot is freed, then it books (`201`): failures are not cached.
- [x] Given a request that failed with `400`, then the key is not consumed.
- [x] Given 8 identical requests with one key sent in parallel, then all return `201` with the same id and exactly one appointment exists.
- [x] Given an expired key (older than 24 h), then it is treated as new.
- [x] Given a blank, too long, or padded key, then `400 invalid_idempotency_key`.
- [x] No key header: behaviour unchanged (existing tests still pass).
- [x] Build 0 warnings; `Domain`/`Application` still 0 NuGet packages.

## Edge cases
- Validation (`400/404`) runs *before* the key is claimed (HLD §5.1 order), so retrying a request whose start time has since passed gives `400 start_in_past`, not the old `201`. Known limit, accepted; replaying before validating would need a pre-lookup that HLD rejected as racy.
- Same key + a different payload returns `422` only when that other payload is itself valid. If it fails validation (off the grid, in the past, unknown vehicle, outside opening hours, ...) the answer is that `400` or `404`, not `422`, because validation runs before the claim and the key is never looked at.
- A replay does not re-check that the slot is still free; it returns what was answered.
- A failed commit (lost race) rolls the key back with the attempt; the next attempt claims it again.
- The replay carries no marker header in v1 (contract unchanged: same keys as the first response).
- **Duplicate commits between our claim and the vehicle check (in-memory only):** the in-memory claim only looks, so a duplicate running in parallel can commit after our claim; the vehicle then looks busy with *its* appointment. Before answering `409 vehicle_already_booked` the handler now asks `IBookingSession.RecheckIdempotencyKeyAsync` once more: a replay is answered with the stored `201`, a different payload with `422`. PostgreSQL always answers "still claimed" (this transaction holds the key row and a rival is blocked or has already replayed), so its behaviour is unchanged. Found by an independent review; before the fix the parallel test could in principle return a `409`.
- **Same window, later step (F1):** a duplicate can also commit after the vehicle check but before the technician and bay listing. The listing then finds the only qualified technician (or the only bay of that type) taken by the duplicate and the request would answer `409 no_resources_available` (or `409` instead of `422` for a different payload). The handler therefore calls the same recheck before it returns `no_resources_available` (only when a key is present). The seed has one technician for Brake, Alignment and EV, so those services are where this showed.
- **Replay marker for logs and metrics (F3):** `AppointmentDto.Replayed` (not serialized, not stored) is true when the answer is a replay. The response is unchanged (`201`, same `Location`, same body); the controller logs `BookingReplayed` (Information, appointment and dealership ids) instead of a second `BookingConfirmed`, matching the `replayed` metric label.
- **Expiry boundary (F5):** a key is live while `expires_at > now`: at exactly 24 h it is expired and a new request is treated as new; one tick earlier it still replays. Pinned by two handler tests.

## Tests
| Test | Level | Status |
|---|---|---|
| Request hash: same instant in two offsets equal, any field change differs | unit | done |
| Handler: no key unchanged; first use stores; replay returns stored; mismatch `422`; bad key `400`; failure leaves key free; expired key is new | unit (Application) | done |
| In-memory: key + appointment committed atomically, concurrent duplicates | integration (in-memory) | done |
| Deterministic race (session decorator): a duplicate commits between our claim and the vehicle check → replay `201`, different payload → `422`, no key → no recheck, fresh key on a busy vehicle → still `409` | unit (Application) | done |
| Deterministic race at the technician listing (one-technician service): duplicate commits after the vehicle check → replay, different payload → `422`; no free technician without a key or with an unused key → still `no_resources_available` with no recheck when there is no key | unit (Application) | done |
| Expiry boundary: exactly 24 h old = new, one tick younger = replay | unit (Application) | done |
| Replay flag (`Replayed`) set on every replay path; `BookingReplayed` logged once instead of a second `BookingConfirmed` | unit + API | done |
| API: replay, mismatch, equivalent offsets, two customers, failure then success, 8 parallel; 16 parallel duplicates of the one-technician Brake service all get the same `201` | API | done |
| PostgreSQL: replay from `jsonb`, 8 parallel identical requests, schema constraints of `idempotency_keys` (`PostgresBookingApiTests`, `PostgresSchemaTests`) | Testcontainers (needs Docker) | passing |
| PostgreSQL: `IdempotencyKey_BookingThatEndsIn409AfterTheClaim_LeavesNoKeyRowAndTheSameKeyBooksOnceTheSlotIsFree` (replaces the old test that sent a `400` and could not fail; mutation "commit on dispose" → red) | Testcontainers | passing |
| PostgreSQL: `IdempotencyKey_UsedAgainAfterItsTtl_ReplacesTheExpiredRow...` (fixed clock: 24 h minus 1 s → `422`, exactly 24 h → `201`, one key row; mutation `<=` → `<` → red) | Testcontainers | passing |
| PostgreSQL: `ClaimIdempotencyKeyAsync_ADuplicateWhileTheFirstIsInFlight_BlocksThenReplaysItsStoredAnswer`, `..._WhoseFirstRollsBack_GetsTheKey`, `..._ADeadlockBetweenTwoSessions_...`, `..._WaitingLongerThanTheLockTimeout_...`, `SaveIdempotentResponseAsync_ForAKeyThisSessionNeverClaimed_FailsLoudly` (`PostgresSessionLockingTests`) | Testcontainers | passing |

## Decisions and trade-offs
- **Claim and answer live inside `IBookingSession`**: it already is "one transaction", so the key and the appointment commit or roll back together. A separate store would need its own transaction and could leave a claimed key with no appointment.
- **`INSERT ... ON CONFLICT DO NOTHING` instead of catching `23505`**: PostgreSQL waits for an in-flight holder either way; this avoids a rollback just to read the winner. Same guarantee, less code than HLD §5.1's wording.
- **In-memory twin**: there is no waiting in memory, so the key and the appointment are checked and added under one lock; a duplicate that loses throws `BookingConflictException(pk_idempotency_keys)`, the handler's existing retry loop runs again and the next attempt replays.
- **`RecheckIdempotencyKeyAsync` on the session** (A1): the in-memory store cannot wait for a rival like PostgreSQL does, so the handler asks again before it turns a busy vehicle into `409`. Cheap (one dictionary lookup, only on the busy-vehicle path with a key) and keeps the handler identical for both stores.
- Stored body is the `AppointmentDto` as JSON (`jsonb` in PostgreSQL), replayed through the same response mapper.
- Rejected: look the key up before the transaction (race window, HLD change log); caching `409` (would freeze a transient state); a custom replay header (contract creep).

## AI notes
- **Order of work:** spec → tests (RED: missing `BookingRequestHash`, `IdempotencyKeyReused`, 6-argument command) → domain `Unprocessable` kind, session methods, hash, handler, in-memory twin, PostgreSQL SQL + migration, controller header, `422` mapping.
- **Corrected along the way (real, not staged):**
  - The agent's `sed` edit turned a test helper into `private static Guid Camry => Camry;`, a property calling itself; the test host died with a stack overflow and `dotnet test` still printed a "Passed" line with a lower count. Caught because the Api test count dropped from 191+ to 142; the agent read the abort reason instead of trusting the summary line.
  - The first version of the test helper disposed the `HttpRequestMessage` (`using var`) before the async send finished; 12 API tests failed with `ObjectDisposedException`. Made the helper `async`.
  - An empty `Idempotency-Key` value cannot be sent by `HttpClient` through TestServer (the header is dropped), so that case is tested in the handler and checked live with `curl -H 'Idempotency-Key;'`.
  - The booking-key claim goes **before** the vehicle-busy check; otherwise a replay would see the vehicle busy with its own appointment and answer `409`.
- **Verified:** build `-warnaserror` 0 warnings; 312 tests pass without Docker (85 Domain + 227 Api); live run on a spare port: first `201`, replay `201` with the same id, other body `422 application/problem+json`, empty header and 129-character key `400`, 8 parallel `curl`s with one key all `201` with exactly one id.
- **Real PostgreSQL run:** the claim (`ON CONFLICT DO NOTHING` waiting on an in-flight holder, `jsonb` round trip, migration 2) worked on the first real run; 30 parallel identical `curl` requests with one key against the API on `docker compose` gave 30 × `201`, one distinct body, one `Confirmed` row, one key row, and the same key with another body gave `422`. Found and fixed by the real run (finding 005-7): the claim translated no `40P01`/`55P03` (two sessions claiming each other's keys surfaced a raw `PostgresException`, which would be a `500`), it waited up to the 30 s command timeout (now `lock_timeout` 5 s → retry), and `SaveIdempotentResponseAsync` ignored the updated row count (now an `InvalidOperationException` unless exactly one row).
- **Found by an independent review after the first version (real):** the in-memory claim only looks, so a parallel duplicate could be answered `409 vehicle_already_booked` instead of the replay. Reproduced first with a deterministic test (a session decorator that commits the rival between claim and vehicle check, 2 tests red for that reason), then fixed with `RecheckIdempotencyKeyAsync`. The existing 16-parallel test stays; it was green before because the race window is small, which is why it never caught this.
- **Re-verified after the review fixes:** build `-warnaserror` 0 warnings; 382 tests pass without Docker (85 Domain + 297 Api); `Domain`/`Application` still 0 NuGet. The PostgreSQL `RecheckIdempotencyKeyAsync` is a constant (`Claimed`) and had not run at that time (it ran later, HLD §12).
- **Second independent audit (real):** the first recheck fix covered only the "vehicle busy" branch. A one-technician service (Brake) reproduces the same race one step later (technician listing). Two deterministic tests (rival commits at the technician listing: same payload must replay, other payload must be `422`) failed first; with the recheck call disabled again (mutation check) both failed and so did the 16-parallel Brake API test; with it enabled all pass. The exact-24 h test fails when `>` is changed to `>=` in the in-memory expiry check (mutation check), so the boundary is now pinned.
- **Existing tests that changed (deliberately):** the five handler tests that asserted `replay.Value.ShouldBe(first.Value)` now assert `first.Value with { Replayed = true }`, because a replay differs from the first answer only by the new `Replayed` flag; this also asserts that the flag is set.
- **Verified later on PostgreSQL:** the recheck there is a constant (the transaction holds the key row), the expiry purge and the key rollback after a `409` now have tests (table above).
