# ADR 0002 — PostgreSQL exclusion constraints prevent double-booking

- **Status:** accepted
- **Date:** recorded 2026-12-22 (decided at design time, HLD §6)
- **Related:** HLD §6 and §6.1, spec 002, `Infrastructure/Persistence/Schema/001_initial.sql`

## Context
Two requests can ask for the same technician, bay or vehicle at overlapping times at the same instant. "Check, then insert" in application code has a race window: both checks pass and both inserts succeed. The API is meant to run as more than one instance, so a lock inside one process does not help.

## Decision
The database is the guarantee: three `EXCLUDE USING gist` constraints (technician, bay, vehicle) over `tstzrange(start_utc, end_utc, '[)')`, only for rows with `status = 'Confirmed'`. The application's own checks only pick candidates and give friendly errors. A lost race (`23P01`) is rolled back and retried, at most 3 attempts, then answered `409`.

## Alternatives
| Option | Why not |
|---|---|
| Application check only | Race window. |
| `UNIQUE (technician_id, start_utc)` | Catches identical start times only, not 09:00–11:00 against 10:00–12:00. |
| `SELECT ... FOR UPDATE` alone | Every writer must remember to take the same locks; a missed one silently double-books. |
| `SERIALIZABLE` + retry | Correct and more portable, but more aborts and harder to explain. |
| Advisory lock per dealership-day | Unrelated bookings queue behind each other. |

## Consequences
- (+) The rule holds for every writer, including a second instance or a manual `INSERT`. Cancelling frees the slot with no extra code.
- (−) The guarantee is tied to PostgreSQL (`btree_gist`). Changing store means `SERIALIZABLE` + retry in Infrastructure.
- (−) It can only be tested on a real PostgreSQL (`Category=Docker` tests). The in-memory store imitates it for tests and no-Docker runs and proves nothing about concurrency in production.
- (−) Concurrent conflicting inserts can deadlock while waiting on each other's index entries; see ADR 0003.
