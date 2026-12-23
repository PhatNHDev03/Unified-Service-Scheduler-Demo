# Feature specs

One file per feature, named `NNN-short-name.md`. Copy `_template.md`.

**When to write:** before coding the feature (acceptance criteria first), then update it as decisions change.
**Why:** the spec feeds the tests, the README, the HLD "build status" and the walkthrough.

| # | Feature | Status | Priority |
|---|---|---|---|
| 001 | Book appointment | done | Must |
| 002 | Prevent double-booking (DB constraints) | done (run against PostgreSQL 17) | Must |
| 003 | Check availability | done | Should |
| 004 | Cancel appointment | done | Should |
| 005 | Idempotent booking | done | Should |
| 006 | Observability (logs, traces, metrics, health) | done | Should |
| 007 | Lookup dealerships (`GET /v1/dealerships` `200 OK`) | done | Should |
| 008 | Core domain entities and deterministic seed | done | Must |
| 009 | Lookup service types and a customer's vehicles (`200 OK`) | done | Should |
| 010 | Consistent error responses (`ProblemDetails` everywhere) | done | Should |
| 011 | Keep specialists free (General-only technician + fewest-skills tie-break) | done | Could |
| 012 | Demo UI: thin client to show the backend to reviewers (plan only) | planned | Could |

Status values: `planned` → `in progress` → `done` (tests green) → `cut`.

**Verification scope:** every feature is verified on **both** stores. PostgreSQL is what the application runs on by default (`docker compose up -d --wait`, then `dotnet run`); the in-memory (mock) store needs nothing installed and is one switch away (`--launch-profile http-inmemory`, `scripts/build-test-run.ps1 -InMemory`, and the tests outside `Category=Docker`); PostgreSQL 17 (spec 002 and the PostgreSQL parts of 001, 004, 005, 006) was built blind first and then run for real, which found the problems recorded in spec 002 "AI notes" and HLD §6.3. Not run: an OTLP collector, Npgsql/EF tracing, data sets above 20,000 appointments.

**Running the tests**
```powershell
dotnet test Keyloop.Scheduler.sln --filter "Category!=Docker"   # no Docker: Domain + in-memory + unit tests
dotnet test Keyloop.Scheduler.sln --filter "Category=Docker"    # real PostgreSQL via Testcontainers (Docker Desktop running); starts its own container
```
CI (`.github/workflows/ci.yml`) runs both groups on every push and pull request (first run on GitHub passed on 2026-12-22).
Tests that need a database carry `Category=Docker`. To reuse a PostgreSQL you already run (faster, no container start; the user must be a superuser because each test creates its own database): `docker compose up -d --wait`, then set `KEYLOOP_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Database=postgres;Username=keyloop;Password=keyloop_dev_only"` before `dotnet test`. Port 5432 taken? `KEYLOOP_PG_PORT=5433 docker compose up -d --wait` and use that port in the connection string. `docker compose down -v` throws the data away.
