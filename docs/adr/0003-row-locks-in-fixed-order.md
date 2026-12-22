# ADR 0003 — Lock the vehicle, technician and bay rows in a fixed order before inserting

- **Status:** accepted
- **Date:** 2026-12-22 (after the first run against a real PostgreSQL)
- **Related:** ADR 0002, HLD §5.1 step 6 and §6.3, review finding C-9, `PostgresBookingSession.LockResourcesAsync`

## Context
The design relied on the exclusion constraints alone. On a real server, two transactions inserting conflicting rows each waited for the other's uncommitted index entry: a cycle that PostgreSQL breaks only after `deadlock_timeout` (1 s) by killing one of them. With 16 requests for one slot, requests took 40–50 s and a victim spent one of its 3 attempts, so fewer bookings succeeded than there was capacity for.

## Decision
Just before the insert, take `FOR NO KEY UPDATE` on the chosen vehicle, technician and bay rows, **always in that order**. Set `lock_timeout = 5 s` for the transaction; `55P03`, like `40P01` and `23P01`, makes the attempt retry.

## Consequences
- (+) Contenders queue on a lock instead of deadlocking. Measured once by the AI agent on the development machine: the 16-request test went from about 49 s to about 2 s.
- (+) `FOR NO KEY UPDATE` does not block the key-share locks that foreign-key checks take.
- (−) The locks are **not** the guarantee. Removing them leaves the data correct and only makes contention slow.
- (−) Bookings for the same technician, bay or vehicle are serialised for the last few milliseconds of the transaction.
- Tests: `PostgresSessionLockingTests` (`CommitAsync_WhileAnotherTransactionLocksTheRow_*`) and the 16-parallel-requests test in `PostgresBookingApiTests`.
