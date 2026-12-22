# Testing rules

- **Test-first** for domain logic: write the failing test, then the code, then refactor. Commit in that rhythm when practical.
- Frameworks: xUnit, Shouldly (not FluentAssertions), `WebApplicationFactory`, Testcontainers.PostgreSql.
- Naming: `Method_Scenario_ExpectedResult`, e.g. `Overlaps_AdjacentSlots_ReturnsFalse`.

## Where tests live
| Project | Scope | Needs DB? |
|---|---|---|
| `tests/Keyloop.Scheduler.Domain.Tests` | `TimeSlot`, rules, selection strategy | No |
| `tests/Keyloop.Scheduler.Api.Tests` | constraints, concurrency, API behaviour | Yes (Docker) |

## Must-have cases
- Overlap: partial, contained, identical, **adjacent (no conflict)**.
- Technician without the required skill is never chosen.
- No free technician **or** no free bay → `409`.
- Vehicle already booked at that time → `409`.
- Outside opening hours / in the past / off the 15-minute grid → `400`.
- **N parallel requests for one slot → exactly one `201`, the rest `409`.**
- Cancel frees technician, bay and vehicle.
- Idempotency: same key + same body replays; same key + different body → `422`.

## Rules
- Integration tests use a real PostgreSQL; do not replace it with an in-memory provider (it cannot enforce exclusion constraints).
- Tests must be deterministic: use a fake `IClock`, no `Thread.Sleep`, no dependence on test order.
- A bug fix starts with a test that reproduces it.
