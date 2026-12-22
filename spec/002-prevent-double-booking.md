# 002 — PostgreSQL persistence and double-booking prevention

- **Status:** done. Run against PostgreSQL 17 (Testcontainers and `docker compose`); all acceptance criteria below passed on a real server (see AI notes for what the first real run found)
- **Priority:** Must
- **HLD reference:** `docs/HLD.md` §4 (data model), §5.1 step 7, §6 (concurrency)
- **Depends on:** `001` (booking session port), `008` (entities, seed)
- **Brief requirement:** store appointments in a database and make double-booking impossible under parallel requests.

> [!IMPORTANT]
> **Scope:** real PostgreSQL storage behind the existing ports + the three exclusion constraints + composite foreign keys + Testcontainers integration tests. No new endpoint. The in-memory provider stays (fast unit/contract tests, and the run mode with no database). Idempotency table is `005`, not created here.

## Goal
Make "no two `Confirmed` appointments share a technician, a bay or a vehicle at overlapping times" a property of the **database**, not of application code, and prove it with tests that fire real parallel requests at a real PostgreSQL.

## Behaviour
- **Provider choice:** if the setting `ConnectionStrings:Scheduler` is present the API uses PostgreSQL, otherwise the in-memory store. The default launch profiles (`http`, `https`) set it to the `docker compose` database, so a plain `dotnet run` keeps its bookings; `--launch-profile http-inmemory` runs without Docker. The tests that need no Docker choose the in-memory store themselves. The startup log says which store is in use (`StoreSelected`, event 2000; `StoreUnreachableAtStartup`, 2001, when the database does not answer). Review finding H-5.
- **Several instances** may start at once: an advisory lock serialises "create the database if missing, migrate, seed" (finding P-10, `DatabaseInitializerTests`).
- **Schema** (hand-written SQL in versioned EF Core migrations, applied on startup in **every** environment that has a connection string, and by tests; only the demo seed is limited to Development):
  - tables `dealerships, skills, service_types, technicians, technician_skills, service_bays, customers, vehicles, appointments`;
  - `CHECK` constraints for `bay_type` / `required_bay_type` (`General|Lift|Alignment|EV`), `status` (`Confirmed|Cancelled`), `end_utc > start_utc`, `duration_minutes > 0`, `close_time > open_time`, and `(status = 'Cancelled') = (cancelled_at IS NOT NULL)`;
  - **composite keys**: `technicians UNIQUE(dealership_id,id)`, `service_bays UNIQUE(dealership_id,id)`, `vehicles UNIQUE(customer_id,id)` referenced by `appointments (dealership_id, technician_id)`, `(dealership_id, service_bay_id)`, `(customer_id, vehicle_id)`;
  - **exclusion constraints** `ex_technician_no_overlap`, `ex_bay_no_overlap`, `ex_vehicle_no_overlap` (`btree_gist`, `tstzrange(start_utc, end_utc, '[)') WITH &&`, `WHERE status = 'Confirmed'`);
  - partial B-tree index `appointments (dealership_id, start_utc) WHERE status = 'Confirmed'`, used by the technician load count (not by the availability day query, which a GiST exclusion index answers; HLD §6.3).
- **Candidate queries** use `tstzrange(start_utc, end_utc, '[)') && tstzrange(@start, @end, '[)') AND status = 'Confirmed'` so the partial GiST indexes serve them.
- **Error translation (Infrastructure only, `PostgresConflicts.AsConflict`, applied to every statement of a booking session, not only the commit):** `PostgresException` `23P01` → `BookingConflictException(constraintName)`; `40P01` (deadlock) and `55P03` (`lock_timeout`, 5 s per booking transaction) → `BookingConflictException` with no constraint (retry). Anything else (for example `23505`) propagates (→ `500`). A rollback that itself fails does not hide the conflict.
- **Row locks before the insert:** the session runs `SELECT ... FOR NO KEY UPDATE` on the vehicle, technician and bay rows (that order) right before inserting. They are not the guarantee; they make contenders queue instead of deadlocking on each other's in-progress exclusion-index entries (a `deadlock_timeout` of 1 s each; found by the first real run, HLD §6.3).
- Each booking attempt uses a **fresh `DbContext` and transaction**; `ChangeTracker.Clear()` after a failure (HLD §5.1 step 7).
- **Dev seed:** on startup with PostgreSQL in Development, insert the `MockSeedData` rows that are missing, **per id** (same ids as in-memory), so Swagger works identically, a database seeded by an older release gains rows added later (the General-only technicians of spec 011), and a second start changes nothing. Existing rows are never overwritten.
- `docker-compose.yml` runs PostgreSQL 17 for local use: `docker compose up -d --wait` (the healthcheck probes over TCP, so `--wait` returns when connections really work); host port `KEYLOOP_PG_PORT` (default 5432), bound to `127.0.0.1` only (the password is a public development one); connection strings say `127.0.0.1`, because `localhost` also tries `::1`, which on Windows costs about 2 s per new connection.

## API / contract
No change. Same endpoints and status codes as `001`.

## Acceptance criteria
- [x] Migration applies to an empty database and is idempotent on a second start (`DatabaseInitializerTests`; the API restarted on the same `docker compose` database: same row counts, two migrations, no error).
- [x] Inserting two overlapping `Confirmed` appointments for the same technician → `23P01` / `ex_technician_no_overlap`; same for bay and vehicle (raw SQL level, `PostgresSchemaTests`).
- [x] Adjacent appointments (end = next start) are accepted; a `Cancelled` row does not block; re-confirming over an active one is rejected.
- [x] Composite FKs: technician or bay of another dealership, vehicle of another customer → FK violation.
- [x] CHECK constraints reject invalid status / bay type / reversed interval.
- [x] Booking through the API against PostgreSQL: `201`, `GET` reads it back, availability shows the slot gone.
- [x] **16 parallel `POST`s for the same slot with one qualified technician and one bay → exactly one `201`, fifteen `409`.** Also 40 parallel `curl` requests with 40 different customers/vehicles against the API on `docker compose`: 1 `201` / 39 `409` for the lift bay, 2 `201` / 38 `409` for Oil Change, slowest 0.25 s; a SQL self-join found 0 overlapping `Confirmed` pairs per technician, bay and vehicle; no `5xx`.
- [x] 16 parallel `POST`s with 4 free General-capable technicians (3 specialists + the General-only one since spec 011; 2 General bays) → exactly 2 `201` (bays are the limit) and 14 `409`, no duplicate technician/bay in the stored rows; **no deadlock victim** (`booking_conflicts_total{constraint="deadlock"}` is 0) and done in well under 10 s (the first real run: 201x1, 409x15 after 49 s).
- [x] Lost race is retried: the handler half is covered (`001` unit test, scripted conflict); PostgreSQL reporting a real `23P01`, `40P01` or `55P03` as `BookingConflictException` is covered (`PostgresBookingSessionTests`, `PostgresSessionLockingTests`, `PostgresSessionFailureTests`).
- [x] `Domain`/`Application` keep 0 NuGet packages; build 0 warnings / 0 errors.

## Edge cases
- `ex_vehicle_no_overlap` breaks the loop at once (`409`) even if technicians and bays are free.
- A transaction that deadlocks (`40P01`) or waits longer than `lock_timeout` (`55P03`) is retried like a technician/bay conflict, wherever in the attempt it happens (tested with two sessions that claim each other's idempotency keys).
- Constraint names are asserted from `PostgresException.ConstraintName`, never by parsing messages.
- Data seeded with **no appointments**; tests create their own rows in an isolated database per test class.

## Tests
| Test | Level | Status |
|---|---|---|
| `PostgresSchemaTests` (migration, constraints, composite FKs, CHECKs, adjacency, cancelled) | integration (Testcontainers) | passing |
| `PostgresBookingSessionTests` (free candidates + day counts, `23P01` → `BookingConflictException`, vehicle overlap across dealerships) | integration | passing |
| `PostgresBookingApiTests` (book, read back, availability, 16 parallel requests incl. one-slot-no-deadlock, overlapping times, cancel, idempotency) | integration (`WebApplicationFactory` + Testcontainers) | passing |
| `PostgresSessionLockingTests` (claim deadlock, lock timeout, duplicate blocks then replays, expiry, update row count) | integration | passing |
| `PostgresSessionFailureTests` (rollback failure, `BeginAsync` disposal, translation helper) | unit, no Docker | passing |
| `DatabaseInitializerTests`, `PostgresPagingTests`, `PostgresFixtureTests`, `DatabaseReadyHealthCheckTests` | integration / no Docker | passing |

## Decisions and trade-offs
- **Exclusion constraint, not locks** (HLD §6.1): the database is the single point that sees every writer, so correctness does not depend on how many API instances run.
- **Persistence rows, not the domain entities, are mapped by EF.** Entities keep rich constructors and read-only collections (e.g. `Technician.SkillIds`); mapping them directly would force private parameterless constructors and EF-shaped properties into Domain. Row classes + explicit mappers cost ~150 lines and keep Domain persistence-ignorant. Alternative rejected: attributes/EF config on the entities.
- **Schema in plain SQL inside an EF migration** (not generated from the model): exclusion constraints and composite keys are the heart of the design and EF's model cannot express them; reading one SQL file is easier to review than a generated diff. HLD "migrations" is still true (versioned, `__EFMigrationsHistory`).
- **Provider switch by connection string** keeps both stores alive; the in-memory store re-checks overlap at commit so its behaviour matches the constraints (tested in `001`).
- **Raw SQL for the candidate queries**, LINQ for the rest: only the overlap predicate needs `tstzrange &&` to hit the GiST index.

## AI notes
- **What exists:** `Persistence/Schema/001_initial.sql` (tables, CHECKs, composite FKs, three exclusion constraints, partial index), hand-written EF migration, row classes + mappers, `SchedulerDbContext`, `DatabaseInitializer` (migrate + per-id seed), `PostgresBookingSession` (row locks, conflict translation on every statement, `lock_timeout`), `PostgresDatabaseProbe`, seven Postgres repositories, `docker-compose.yml`, launch profile `http-postgres` (since replaced: `http`/`https` use PostgreSQL, `http-inmemory` does not), and 65 `Category=Docker` tests.
- **First real run (this was written blind for the whole project, then executed once Docker worked):** 48 of 50 tests passed unchanged. **No SQL syntax error, no mapping error, no constraint surprise**: the schema, the three exclusion constraints, the composite FKs, `ON CONFLICT DO NOTHING`, the `tstzrange &&` queries, `Guid.CompareTo` in the keyset query and the migrations all behaved as designed. The two failures were test infrastructure (`53300 too many clients`: one Npgsql pool per test database against `max_connections = 100`, the review prediction C-1).
- **Real corrections the real database forced (items 1, 2, 3 and 5 have a test that fails without them; item 4 does not, no test asserts a query plan):**
  1. *Deadlock chains.* After the pool fix, the "exactly 2 of 16" test failed in one run of 20 (`201x1, 409x15`) and one test took 47 s. The server log showed `deadlock detected`: contenders for the same technician/bay wait for each other's in-progress exclusion-index entries and PostgreSQL breaks the cycle only after `deadlock_timeout` = 1 s. A deadlock victim also spent one of the 3 attempts. Reproduced in 3 of 3 runs by a test that fires the 16 requests at one slot on a cold start (49-50 s, `201x1 409x15`). Fix: row locks (`FOR NO KEY UPDATE`, vehicle → technician → bay) before the insert; same test 2 s, 0 deadlocks; 0 `deadlock detected` lines in 15 further runs of the class (123 in the 20 runs of the class before the fix, 141 more in the three reproduction runs).
  2. *Only the commit translated conflicts.* The idempotency claim can wait on another request's key row, so a deadlock or lock timeout there would have been a `500`. Now every statement translates `23P01`/`40P01`/`55P03`; a test with two sessions claiming each other's keys proves the victim gets a retryable conflict (it was a raw `PostgresException`), and `lock_timeout` turned a 30 s wait into 0.5 s in the test.
  3. *`BeginAsync` leaked the `DbContext`* if the transaction could not start, and a failing rollback could replace the conflict that caused it. Both fixed, tested without Docker.
  4. *A query that could not scale.* `EXPLAIN (ANALYZE, BUFFERS)` on 20,000 appointments: the technician load count scanned each technician's whole history (3,167 index entries, 883 buffers) because the subquery did not name `dealership_id`; one added predicate lets the partial B-tree do a day range scan (about 46 entries per technician). The availability day query, feared to scan history, was fine (GiST exclusion index, 0.7 ms).
  5. *`DatabaseInitializer`* ignored a database that already had a dealership, so an older volume never got the General-only technicians; now per-id.
- **Corrections to the agent's own tests:** the first draft of the vehicle-overlap repository test tried to commit two overlapping `Confirmed` bookings of one vehicle; PostgreSQL refused it (`ex_vehicle_no_overlap`), correctly. A "real clock round trip" test written for finding C-7 could not fail (the API already rounds every instant to milliseconds, QA-L9), so it was deleted instead of kept as decoration; C-7 is covered by a unit test of `SystemClock`.
- **Not done / not observed:** the healthcheck now probes over TCP (`pg_isready -h 127.0.0.1`) because the temporary server of a first start only listens on a socket; this was a precaution, the race itself was not observed. EF Core logs a lost race (`23P01`) as `fail:` / `Update[10000]` at error level and the very first start on an empty database logs one `fail:` for the missing `__EFMigrationsHistory` table: both are noise, neither was changed (outside this spec; later the lost-race line was lowered to Debug, finding C-11, while the first-start line remains). No OTLP collector and no production-size data set were tried.
