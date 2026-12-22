# ADR 0004 — Claim the Idempotency-Key first, inside the booking transaction

- **Status:** accepted
- **Date:** recorded 2026-12-22 (decided at design time, refined in spec 005)
- **Related:** HLD §5.1 step 3 and §6.2, spec 005

## Context
The exclusion constraints stop two different requests from taking the same slot. They do not stop one request sent twice (retry, double click) from booking two different technicians. Looking the key up before the transaction and storing it after the insert leaves a race: both duplicates miss the lookup.

## Decision
When the header is present, the first write of the transaction is `INSERT INTO idempotency_keys ... ON CONFLICT (customer_id, key) DO NOTHING`; the response is stored in that row before `COMMIT`, so key and appointment appear together or not at all.
- A duplicate waits on the primary key until the first transaction ends, inserts 0 rows, then replays the stored `201` (same request hash) or answers `422` (different hash).
- Only `201` is stored. A failed request rolls back and leaves the key free.
- Keys are scoped by customer and live for 24 hours.

## Alternatives
| Option | Why not |
|---|---|
| Lookup before the transaction | The race above. |
| Catch `23505` on the claim (first design) | Aborts the transaction; `ON CONFLICT DO NOTHING` gives the same guarantee without that. |
| Commit an "in progress" claim first | Needs a way to clear claims left by crashed requests. |

## Consequences
- (+) No extra store and no background job is needed for correctness.
- (−) A duplicate holds a connection while it waits for the first request.
- (−) Validation runs before the claim, so a retry sent after the appointment's start time gets `400 start_in_past` instead of the replay (accepted limitation).
- (−) No periodic cleanup: an expired row is removed only when its key is used again.
