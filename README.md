# Unified-Service-Scheduler-Demo

Backend for the Keyloop technical assessment, **Scenario A: the Unified Service Scheduler**. A customer asks for a service on a vehicle, at a dealership, at a given time. The API confirms it only if a **service bay** and a **qualified technician** are both free for the **whole duration**, stores a confirmed appointment, and never double-books under parallel requests. Stack: C# / .NET 10, ASP.NET Core, EF Core + Npgsql, PostgreSQL 17, xUnit + Testcontainers. There is no production UI: a small [demo UI](#demo-ui) (React), Swagger UI, a [request file](src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http) and the cURL walkthrough below are the clients.

## Architecture in brief

The full design (diagram, components, data model, data flow, technology choices, observability, how GenAI was used) is in **[docs/HLD.md](docs/HLD.md)**; decisions are recorded in [docs/adr/](docs/adr/).

```
Api            HTTP only: /v1 controllers, validation, ProblemDetails, dependency wiring
  -> Application   use cases, booking rules, transaction and retry loop, interfaces
       -> Domain       entities, TimeSlot, availability calculator, technician selection (no packages)
Infrastructure     implements the Application interfaces: PostgreSQL (and an in-memory twin)
```

- **No double booking is enforced by PostgreSQL**: three exclusion constraints (technician, bay, vehicle) on the time range of confirmed appointments. Application checks only choose candidates and give friendly errors ([ADR 0002](docs/adr/0002-exclusion-constraints-prevent-double-booking.md)).
- Row locks in a fixed order keep contenders queuing instead of deadlocking ([ADR 0003](docs/adr/0003-row-locks-in-fixed-order.md)).
- `Idempotency-Key` is claimed inside the booking transaction, so a retried request cannot book twice ([ADR 0004](docs/adr/0004-claim-first-idempotency.md)).

| Method and path | Purpose |
|---|---|
| `GET /v1/dealerships`, `GET /v1/service-types`, `GET /v1/customers/{id}/vehicles` | Read-only lookups |
| `GET /v1/availability?dealershipId&serviceTypeId&date` | Free start times on a dealership-local date |
| `POST /v1/appointments` (optional `Idempotency-Key`) | Book: `201`, or `409` with `suggestedSlots` |
| `GET /v1/appointments/{id}`, `DELETE /v1/appointments/{id}` | Read, cancel |
| `GET /health/live`, `GET /health/ready` | Liveness and readiness |

## Prerequisites

| For | Needed |
|---|---|
| Everything in Docker | Docker with Compose v2 (Docker Desktop on Windows/macOS) |
| Running and testing with the SDK | .NET SDK 10, plus Docker for PostgreSQL and for the `Category=Docker` tests |
| Trying it without Docker | .NET SDK 10 only (in-memory store) |

Run all commands from the repository root.

## Run

### Option 1: everything in Docker (one command)

```bash
docker compose --profile app up -d --build --wait
```

Demo UI on `http://127.0.0.1:8080`, Swagger UI on `http://127.0.0.1:8080/swagger`, a Grafana dashboard on `http://127.0.0.1:3000/d/keyloop-scheduler`. The command returns once `/health/ready` answers 200; the first run downloads the .NET, Node and Grafana images (Grafana alone is about 1 GB) and takes a few minutes. The UI is built inside Docker, so Node is not needed on your machine. The API runs in the `Development` environment on purpose: that is what creates the demo data and turns Swagger on. It is a local demo stack (public password, no authentication, bound to the loopback address), not a deployment.

```bash
docker compose --profile app down       # stop, keep the data
docker compose --profile app down -v    # stop and delete the data
```

Port 8080 taken? Set `KEYLOOP_API_PORT` (bash: `KEYLOOP_API_PORT=8081 docker compose --profile app up -d --build --wait`; PowerShell: `$env:KEYLOOP_API_PORT = '8081'` first). Port 5432 taken? The stack also publishes PostgreSQL on the host: set `KEYLOOP_PG_PORT` to a free port in the same way, and `KEYLOOP_GRAFANA_PORT` if 3000 is taken.

### Option 2: PostgreSQL in Docker, API with the SDK

```bash
docker compose up -d --wait                      # PostgreSQL only
dotnet run --project src/backend/Keyloop.Scheduler.Api   # keeps running; Ctrl+C stops it
```

API on `http://localhost:5251`, Swagger UI on `http://localhost:5251/swagger`. The schema is migrated and the demo data is seeded at startup.

Port 5432 taken (bash):

```bash
KEYLOOP_PG_PORT=5433 docker compose up -d --wait
dotnet run --project src/backend/Keyloop.Scheduler.Api -- --ConnectionStrings:Scheduler="Host=127.0.0.1;Port=5433;Database=keyloop_scheduler;Username=keyloop;Password=keyloop_dev_only"
```

The same in PowerShell:

```powershell
$env:KEYLOOP_PG_PORT = '5433'
docker compose up -d --wait
dotnet run --project src/backend/Keyloop.Scheduler.Api -- --ConnectionStrings:Scheduler="Host=127.0.0.1;Port=5433;Database=keyloop_scheduler;Username=keyloop;Password=keyloop_dev_only"
```

Stop PostgreSQL with `docker compose down` (`-v` also deletes the data).

### Option 3: no Docker (in memory)

```bash
dotnet run --project src/backend/Keyloop.Scheduler.Api --launch-profile http-inmemory
```

Same API and demo data on port 5251. Nothing survives a restart, and the database guarantees (exclusion constraints) are only imitated: use it to try the API, not to judge concurrency.

## Demo UI

A thin React client ([spec 012](spec/012-demo-ui.md)) with three tabs: **Book a service** (dealership, service, vehicle, free times in dealership-local time, confirm), **My bookings** (kept in the browser; refresh and cancel) and **Demo lab**, where one click shows double-booking being refused, many requests racing for one slot, a retry with the same `Idempotency-Key`, cancel freeing the slot and the error format. Every request is listed in a log with "Copy as cURL". It has no business rules of its own.

With Docker (option 1) it is already there. With options 2 and 3, build it once (Node 24) and the API serves it at `http://localhost:5251/`:

```bash
npm --prefix src/frontend ci
npm --prefix src/frontend run build     # writes src/backend/Keyloop.Scheduler.Api/wwwroot (not committed)
```

While changing the UI, keep the API running on port 5251 and use `npm --prefix src/frontend run dev`. Tests: `npm --prefix src/frontend test`. The UI is served only in Development unless `Demo:Ui` is `true`.

## Build and test

```bash
dotnet build Keyloop.Scheduler.sln -warnaserror
dotnet test Keyloop.Scheduler.sln --filter "Category!=Docker"   # no Docker needed: domain, use cases, API in memory
dotnet test Keyloop.Scheduler.sln --filter "Category=Docker"    # real PostgreSQL through Testcontainers (Docker running)
dotnet test Keyloop.Scheduler.sln                               # both
```

At the time of writing: 99 domain and 629 API/use-case tests without Docker, 99 against PostgreSQL, and 27 UI tests (Vitest). What they cover includes overlap rules, skill matching, time zones and daylight saving, parallel booking of one slot, idempotent replay, cancellation and the database constraints themselves.

To reuse a PostgreSQL that is already running (faster than a new container; the user must be a superuser, each test creates its own database):

```bash
docker compose up -d --wait
KEYLOOP_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Database=postgres;Username=keyloop;Password=keyloop_dev_only" \
  dotnet test Keyloop.Scheduler.sln --filter "Category=Docker"
```

Windows, one script that starts PostgreSQL, builds, tests, starts the API and checks it:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-test-run.ps1 -NoWait
powershell -ExecutionPolicy Bypass -File .\scripts\build-test-run.ps1 -NoWait -InMemory   # without Docker
```

Without `-NoWait` the script leaves the API running until you press Enter. It stops early if port 5251 is already in use, so it never reports another API as its own.

**CI:** [.github/workflows/ci.yml](.github/workflows/ci.yml) restores, builds with warnings as errors and runs both test groups on every push and pull request; a second job tests and builds the UI. It first ran on GitHub on 2026-12-22 and [passed](https://github.com/PhatNHDev03/Unified-Service-Scheduler-Demo/actions/runs/51094795974).

## Walkthrough (cURL)

Uses the seed data: Saigon dealership, two customers, and a **Brake Service**, for which Saigon has exactly one qualified technician and one lift bay, so a second booking at the same time must be refused. It assumes nothing is booked on the chosen date yet.

Bash (Linux, Git Bash; on macOS use `DATE=$(date -v+30d +%F)`):

```bash
API=http://localhost:5251            # Docker option 1: http://127.0.0.1:8080
DATE=$(date -d '+30 days' +%F)       # any future date
SAIGON=11111111-1111-1111-1111-111111111111
BRAKE=44444444-4444-4444-4444-444444444445
MAI=22222222-2222-2222-2222-222222222222
MAI_CAR=33333333-3333-3333-3333-333333333333
HUNG=22222222-2222-2222-2222-222222222223
HUNG_CAR=33333333-3333-3333-3333-333333333335

# 1. Look around
curl -sS "$API/v1/dealerships"; echo
curl -sS "$API/v1/service-types"; echo
curl -sS "$API/v1/customers/$MAI/vehicles"; echo
curl -sS "$API/v1/availability?dealershipId=$SAIGON&serviceTypeId=$BRAKE&date=$DATE"; echo

# 2. Book 09:00 Saigon time (02:00Z). The server picks the technician and the bay.
MINE='{"dealershipId":"'$SAIGON'","customerId":"'$MAI'","vehicleId":"'$MAI_CAR'","serviceTypeId":"'$BRAKE'","startUtc":"'$DATE'T02:00:00Z"}'
THEIRS='{"dealershipId":"'$SAIGON'","customerId":"'$HUNG'","vehicleId":"'$HUNG_CAR'","serviceTypeId":"'$BRAKE'","startUtc":"'$DATE'T02:00:00Z"}'
KEY=walkthrough-$(date +%s)
book() { curl -sS -X POST "$API/v1/appointments" -H 'Content-Type: application/json' -w '\nHTTP %{http_code}\n' "$@"; }

BOOKED=$(book -H "Idempotency-Key: $KEY" -d "$MINE"); echo "$BOOKED"          # 201
ID=$(echo "$BOOKED" | sed -n 's/^{"id":"\([^"]*\)".*/\1/p')

# 3. Retry the same request with the same key: 201 again, same id, nothing new booked
book -H "Idempotency-Key: $KEY" -d "$MINE"

# 4. Another customer wants the same time: 409 no_resources_available, with suggestedSlots
book -d "$THEIRS"

# 5. Cancel (204, also when repeated), then the other customer can have the slot (201)
curl -sS -X DELETE "$API/v1/appointments/$ID" -w 'HTTP %{http_code}\n'
book -d "$THEIRS"
```

Windows PowerShell differs in two ways: `curl` is an alias for `Invoke-WebRequest`, so call **`curl.exe`**; and quotes inside a JSON argument get lost, so pipe the body in with `--data-binary "@-"`:

```powershell
$API = 'http://localhost:5251'       # Docker option 1: http://127.0.0.1:8080
$date = (Get-Date).AddDays(30).ToString('yyyy-MM-dd')
$mine = @{ dealershipId = '11111111-1111-1111-1111-111111111111'; serviceTypeId = '44444444-4444-4444-4444-444444444445'
  customerId = '22222222-2222-2222-2222-222222222222'; vehicleId = '33333333-3333-3333-3333-333333333333'
  startUtc = "${date}T02:00:00Z" } | ConvertTo-Json -Compress
$theirs = @{ dealershipId = '11111111-1111-1111-1111-111111111111'; serviceTypeId = '44444444-4444-4444-4444-444444444445'
  customerId = '22222222-2222-2222-2222-222222222223'; vehicleId = '33333333-3333-3333-3333-333333333335'
  startUtc = "${date}T02:00:00Z" } | ConvertTo-Json -Compress
$key = "walkthrough-$([guid]::NewGuid())"

curl.exe -sS -w "\n" "$API/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444445&date=$date"
$booked = $mine | curl.exe -sS -w "\n" -X POST "$API/v1/appointments" -H "Content-Type: application/json" -H "Idempotency-Key: $key" --data-binary "@-"   # 201
$booked
$id = ($booked | ConvertFrom-Json).id
$mine | curl.exe -sS -w "\n" -i -X POST "$API/v1/appointments" -H "Content-Type: application/json" -H "Idempotency-Key: $key" --data-binary "@-"    # 201, same id
$theirs | curl.exe -sS -w "\n" -i -X POST "$API/v1/appointments" -H "Content-Type: application/json" --data-binary "@-"                              # 409
curl.exe -sS -w "\n" -i -X DELETE "$API/v1/appointments/$id"                                                                                           # 204
$theirs | curl.exe -sS -w "\n" -i -X POST "$API/v1/appointments" -H "Content-Type: application/json" --data-binary "@-"                              # 201
```

## Observability

- **Logs:** one JSON object per line on stdout, with `TraceId`/`SpanId` (in `Development` the console exporter also prints spans and metrics there as plain text; `Telemetry__Exporter=none` turns that off). Domain events such as `BookingConfirmed`, `BookingRejected`, `BookingReplayed`, `AppointmentCancelled`, and a `BookingLockContention` warning when the database gives up on a booking attempt; ids only, no names, emails or VINs.
- **Metrics:** `booking_attempts_total{result}`, `booking_conflicts_total{constraint}` (lost races), `booking_retries_total`, `booking_duration_seconds`, `availability_duration_seconds`, plus ASP.NET Core and runtime metrics.
- **Traces:** request spans, one `booking.attempt` span per transaction attempt, and Npgsql database spans.
- **Health:** `/health/live` (process), `/health/ready` (runs `SELECT 1` with a 3 s limit).
- **Exporter:** `Telemetry:Exporter` = `console`, `otlp` (standard `OTEL_EXPORTER_OTLP_*` variables) or `none`; default `console` in `Development`, otherwise `none`. The Docker stack sets `otlp` and sends to Grafana. To read spans and metrics as text instead:

```bash
KEYLOOP_TELEMETRY_EXPORTER=console docker compose --profile app up -d --wait
docker compose --profile app logs api
```

- **Dashboard (Docker stack):** `grafana/otel-lgtm` runs the OpenTelemetry Collector, Prometheus, Tempo and Grafana in one container; it is meant for development and demos. The **Keyloop Scheduler** dashboard ([observability/grafana](observability/grafana)) shows booking results, conflict and 5xx share, readiness failures, p95 latency, lost races, retries and recent request traces; open a trace ID to see the database calls. Its limits (p95 booking 1 s, availability 0.5 s, 5xx 1%, conflicts 30%) are starting suggestions that no load test backs, and no alert rule exists. Nothing is kept after `docker compose down`, and logs are not sent there.

Suggested alerts are in HLD §9.

## Project layout

```
src/backend/Keyloop.Scheduler.Domain/           entities and pure rules (no packages)
src/backend/Keyloop.Scheduler.Application/      use cases and interfaces (no packages)
src/backend/Keyloop.Scheduler.Infrastructure/   PostgreSQL (SQL migrations, repositories), in-memory store, seed data
src/backend/Keyloop.Scheduler.Api/              controllers, contracts, errors, telemetry, health
src/frontend/                                   React demo UI (Vite), built into the API's wwwroot
tests/Keyloop.Scheduler.Domain.Tests/   unit tests
tests/Keyloop.Scheduler.Api.Tests/      use-case, API and PostgreSQL tests
observability/                          the Grafana dashboard used by the Docker stack
docs/  spec/  scripts/                  design, one spec per feature, the Windows script
```

## Known limitations

- **No authentication or authorisation.** The caller states the customer id; anyone who knows an appointment id can read or cancel it (assumption A8).
- **Availability is advisory** and ignores the vehicle: a listed slot can still be refused, for example `409 vehicle_already_booked`.
- **Simple resource model:** one technician and one bay per service, the same opening hours every day, no shifts, leave, holidays or overnight windows. Reference data is read-only.
- **Retry is bounded to 3 attempts.** Under a burst for one slot, a request can get `409 booking_contention` although capacity remains (with 4 free technicians, 16 parallel requests give 3 or 4 bookings). It never causes a double booking.
- **Specialists are only partly protected:** the least-loaded technician is chosen first, so two simultaneous general jobs can take the only brake specialist (HLD §2, A11).
- **Idempotency:** a retry sent after the appointment's start time gets `400 start_in_past` instead of the replay; only `201` is stored; expired keys are not cleaned up periodically.
- A database that hangs (rather than refuses) can take about 60 s before a request gets `503`.
- The first start on an empty database logs one EF Core error line while it looks for the migration history table.
- Schema migrations run at application startup; a production setup would run them as a separate step.
- **Not verified:** OTLP export to a production backend, load testing, data sets above 20,000 appointments. Performance figures in the HLD are one-off measurements that the AI agent ran on one machine; no test repeats them.

## AI Collaboration Narrative

Details, with the evidence for each point: **[docs/ai-notes.md](docs/ai-notes.md)**.

**How I guided the AI.** I used Claude Code. I put the direction into files instead of chat: project rules in [`.claude/`](.claude/CLAUDE.md) (layering, testing, what is out of scope), a design document with numbered assumptions, and one spec per feature. The standing rules tell the agent to ask which branch to use before it implements and never to commit unless asked.

**What the agents did.** Claude Code agents wrote the code, the tests and the drafts of the documents. They ran the builds, the tests, the load checks, the code mutations and the one-off measurements. Larger work was split: a coordinator agent collected findings and handed out tasks, one writer agent at a time edited the code in the later passes, read-only auditors started fresh with only the design and a spec, and a QA agent tested over HTTP without reading the source. A second AI tool revised the design and built a mock of it; I had Claude Code review both against the text.

**What I decided or challenged.**

- I kept the work to the backend.
- I proposed a booking lifecycle with payments, asked whether the extra scope would score, and dropped it after the agent checked it against the assessment criteria.
- I saw that a "planned extension" in the design document could lead a later AI session to build it, and had it moved to a separate file marked as parked.
- I asked about ABP, spec-kit and a token-saving add-on, and kept plain ASP.NET Core without the add-ons.
- I kept "least loaded technician first", although "fewest skills first" would protect specialists better.

**How the output was verified.** A green test was not accepted on its own. Behaviour changes in the later passes started with a failing test, and the agents broke the guarded code to see the guard tests fail. The concurrency guarantee was tested on a real PostgreSQL, with parallel requests and a SQL self-join looking for overlaps. Findings are tracked with a status in [docs/review-findings.md](docs/review-findings.md). Some of what this caught:

- The design assumed exclusion constraints were enough. On a real server, parallel requests deadlocked and in some runs fewer bookings succeeded than there was room for. The agent fixed it with row locks instead of loosening the test.
- An AI-written race test still passed with the constraint removed. The agent rewrote it to force the race.
- A full slot plus a small connection pool returned `500`s. An auditor agent found it by reading the code, a failing test reproduced it, and then it was fixed.

**How quality was kept.** The build treats warnings as errors, Domain and Application reference no packages, the database is the final arbiter, the scope is held to what the brief asks, decisions are written as ADRs, and documents that did not match the code were corrected.
