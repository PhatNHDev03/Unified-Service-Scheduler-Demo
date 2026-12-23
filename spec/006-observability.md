# 006 — Observability (logs, traces, metrics, health)

- **Status:** done (readiness checked against a real PostgreSQL: healthy, stopped, paused, non-routable)
- **Priority:** Should
- **HLD reference:** §9 (Observability), §8 (tech choices), §7 (`/health/*`)
- **Brief requirement:** "build for the future: ... observability".

## Goal
Someone running the service can tell, without reading code: is it alive and ready, how many bookings succeed or conflict and why, how slow they are, and which request a log line belongs to.

## Behaviour
**Health** (unversioned, no auth)
- `GET /health/live`: `200` while the process runs. Runs no dependency checks.
- `GET /health/ready`: `200` when the dependencies work, `503` when not. With PostgreSQL it checks the database can be reached; with the in-memory store it is always ready.
- Both are plain HTTP and are **exempt from the HTTPS redirect** (`UseHttpsRedirection` runs for every path except `/health`); an orchestrator probe must never get a `307`. A path that only starts with the same letters, such as `/healthcheck`, is still redirected.

**Metrics** (names from HLD §9; emitted with .NET `System.Diagnostics.Metrics`, so `Application` keeps 0 NuGet packages)
- `booking_attempts_total{result}`: one per `POST /v1/appointments` that reached the handler. `result` is `confirmed` (new booking), `replayed` (same `Idempotency-Key` answered again), `conflict` (`409`: slot taken, vehicle busy, retries used up), `invalid` (`400`, `404`, `422`), `error` (an unexpected exception left the handler: the request is still counted and timed, in a `finally`), `cancelled` (the caller went away, `OperationCanceledException` with a cancelled token; not a service fault).
- `booking_conflicts_total{constraint}`: one per lost race reported by the store, labelled with the constraint (`ex_technician_no_overlap`, `ex_bay_no_overlap`, `ex_vehicle_no_overlap`, `pk_idempotency_keys`), `deadlock` (`40P01`) or `lock_timeout` (`55P03`, waited too long for a row lock; review findings H-12/P-8).
- `booking_retries_total`: one per attempt that was repeated after a lost race.
- `booking_duration_seconds` (histogram, seconds): time spent **in the booking handler**, any result. A `400` produced by model binding (missing field, bad JSON) never reaches the handler, so it is **not** counted in `booking_attempts_total` or in this histogram; use the ASP.NET Core server metrics for those.
- `availability_duration_seconds` (histogram, seconds): handler time of `GET /v1/availability`.
- Both histograms carry **bucket advice** `0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5` seconds (`InstrumentAdvice<double>`, BCL only). Without it the OpenTelemetry default buckets (0, 5, 10, 25 ...) put every request under 5 s in one bucket and a p95 in seconds is meaningless. Advice is a hint: a Prometheus/OTLP view may still override it.
- Runtime and ASP.NET Core server metrics come from the OpenTelemetry instrumentation packages.

**Traces** (`ActivitySource` named `Keyloop.Scheduler`)
- A span `booking.attempt` around each booking transaction attempt with tags `attempt` (1..3) and, when the attempt lost a race, `constraint`; a lost attempt that will be retried also gets the span event `BookingRetried`. The **last** lost attempt (no retry left) carries `constraint` but no `BookingRetried` event. A lost race while claiming the `Idempotency-Key` is handled like one at commit (same counters, same retry).
- ASP.NET Core request spans and Npgsql database spans are included by the exporter setup.

**Logs**
- Structured **JSON to stdout** (built-in .NET JSON console formatter), UTC timestamps, scopes on so each line carries `TraceId` and `SpanId`.
- ASP.NET Core writes **two hosting lines per request** (request starting, request finished) at Information; `Microsoft.EntityFrameworkCore` is set to Warning so SQL commands do not bury the domain events. A lost race is not an error (finding C-11): in the `DbContext`s of booking attempts, and only there, EF Core's "Failed executing DbCommand" and "error while saving changes" are lowered to Debug. EF Core cannot filter them by error code, so a real database failure inside a booking is reported once, by `UnhandledException` (1900) or `StoreUnavailable` (1903, spec 010), with the exception attached.
- Startup: `StoreSelected` (2000: PostgreSQL host, port and database, never credentials; or in-memory) and, at Critical, `StoreUnreachableAtStartup` (2001, with what to do about it).
- Domain lines with named events and ids: `BookingConfirmed` (dealership, appointment, technician, bay), `BookingRejected` (code), `BookingReplayed` (appointment and dealership ids; a repeat of an `Idempotency-Key` request, logged instead of a second `BookingConfirmed`, matching the `replayed` metric label), `UnhandledException` (Error: method, path, trace id; spec 010), `AppointmentCancelled` (appointment and dealership ids), `CancelRejected` (appointment id and code; the dealership is unknown for an unknown appointment, so it is left out). `BookingRetried` is **not** a log line, it is a span event. Conflicts are expected outcomes so they log at **Information**, not Error.
- **No personal data in logs**: no names, emails, phone numbers or VINs. Only ids. This includes attached exceptions: `Include Error Detail` is forced off on the PostgreSQL connection string (finding 006-L5).
- **Lock contention** (finding R-2): a booking attempt the database gave up on (`lock_timeout` `55P03`, or deadlock `40P01`) writes one `BookingLockContention` **Warning** with the reason and SQLSTATE, without exception text. An ordinary lost race (`23P01`) writes none.
- **Rejected before the use case** (finding 006-L4): an `Idempotency-Key` header sent more than once goes to the handler as an invalid key, so it is logged as `BookingRejected` and counted as `invalid`. A `400` from model binding never reaches the handler: it is neither counted nor timed there.

**Export** (config `Telemetry:Exporter`): `console`, `otlp` (honours the standard `OTEL_EXPORTER_OTLP_*` variables), `none`. **Default when not set or blank/whitespace: `console` in the Development environment only, otherwise `none`**, so the exporter never writes into the JSON log stream on stdout in production. Case and surrounding spaces are ignored. Any other value **fails at startup** with `Telemetry:Exporter must be console, otlp or none, but was '...'`. The test host sets `none` unless a test asks for another exporter.

**Local viewer (Docker stack only):** the `app` profile runs `grafana/otel-lgtm` (OpenTelemetry Collector, Prometheus, Tempo, Loki and Grafana in one container, meant by its authors for development, demos and testing). The API sends traces and metrics to it over OTLP, and Grafana on `127.0.0.1:3000` shows a provisioned **Keyloop Scheduler** dashboard from `observability/grafana/`: booking attempts by result, conflict share, share of 5xx, readiness failures, p95 of booking and availability, lost races by constraint, retries, requests by route. The thresholds on the panels are starting suggestions, not measured limits, and no alert rule is created. The API does not depend on the container: without it, telemetry is dropped and requests are unaffected. Logs stay on stdout. No application code changes.

## API / contract
| Method & path | `200` | `503` |
|---|---|---|
| `GET /health/live` | process is up | never |
| `GET /health/ready` | dependencies reachable | a readiness check failed |

Body is plain text `Healthy` / `Unhealthy`. No change to any `/v1` contract.

## Acceptance criteria
- [x] `GET /health/live` is `200` and ignores failing readiness checks.
- [x] `GET /health/ready` is `200` in-memory and `503` when a readiness check reports Unhealthy.
- [x] A confirmed booking increments `booking_attempts_total{result=confirmed}` once and records one `booking_duration_seconds`.
- [x] A replay increments `result=replayed`; a `409` increments `result=conflict`; a `400/404/422` increments `result=invalid`.
- [x] A lost race increments `booking_conflicts_total{constraint=<name>}` and, when retried, `booking_retries_total`; a vehicle conflict does not increment retries.
- [x] Each attempt produces one `booking.attempt` span with the right `attempt` tag; a lost attempt carries `constraint` and a `BookingRetried` event.
- [x] `GET /v1/availability` records `availability_duration_seconds`.
- [x] Booking and cancel log lines contain the ids and contain no email, name or VIN.
- [x] A running API prints one JSON object per line with `TraceId` (checked live).
- [x] An unexpected exception in the store is still counted: `booking_attempts_total{result=error}` and one `booking_duration_seconds` (in a `finally`); a cancelled request is `cancelled`, not `error`.
- [x] A `BookingConflictException` thrown while claiming the idempotency key retries like one thrown at commit (`booking_conflicts_total{constraint=pk_idempotency_keys}`), and after 3 losses answers `409 booking_contention`.
- [x] `Telemetry:Exporter`: not set or blank means `console` in Development and `none` otherwise; explicit values (any case, padded) win; an unknown value throws a clear `InvalidOperationException`; `console`, `otlp`, `none` each build a working provider.
- [x] Both duration histograms carry the second-based bucket advice (`Histogram<double>.Advice` is checked).
- [x] Through the real host with the `console` exporter, a booking over HTTP shows up on the meter and activity source named `Keyloop.Scheduler` (meter instance isolated by its `Scope`).
- [x] `/health/live` and `/health/ready` over plain HTTP are not redirected while `/v1/...` and `/healthcheck` are (`307`).
- [x] `AppointmentCancelled` carries the dealership id; `CancelRejected` for an unknown appointment does not.
- [x] Build 0 warnings; `Domain`/`Application` still 0 NuGet packages; all earlier tests pass.

## Edge cases
- Metrics and spans never change a result: a missing listener or exporter costs nothing and cannot fail a request.
- `booking_conflicts_total` counts races lost in the store, not business `409`s with no free resource (those are `booking_attempts_total{result=conflict}`).
- Health checks must not take long: readiness uses a short timeout so a stuck database gives `503`, not a hung probe.
- `booking_duration_seconds` and `booking_attempts_total` only see requests that reach the handler. A `400` from model binding (missing field, malformed JSON, bad `startUtc`) is a server-metric `400`, not a booking attempt.
- Bucket advice is a hint to the SDK, not a guarantee for every backend; a custom view can still override it.

## Tests
| Test | Level | Status |
|---|---|---|
| Handler emits the right counters, labels, histogram and spans (isolated `Meter`/`ActivitySource` per test): confirmed, replayed, conflict, invalid, lost race + retry, vehicle conflict, deadlock, lock timeout, all attempts lost, no listener | unit (Application) | done |
| A real lost race writes nothing at Error; a trigger that raises still does (`PostgresBookingApiTests`); startup store log (`StartupStoreLogTests`) | Docker / API | done |
| Availability handler records its histogram, including a not-found call | unit (Application) | done |
| `/health/live` and `/health/ready` including `503`, not under `/v1` | API | done |
| Booking/cancel log lines carry ids (cancel also the dealership) at Information, conflicts not Warning, no names/emails/VINs | API | done |
| Exporter: default per environment, blank means default, unknown value fails clearly, each valid value builds (`TelemetryExporterTests`, 20 cases) | unit (Api) | done |
| Real DI wiring: a booking over HTTP is seen by a `MeterListener`/`ActivityListener` on `Keyloop.Scheduler`; providers exist for `console`, not for `none`; EF Core log level is Warning (`TelemetryWiringTests`). Mutation-checked: renaming the meter makes the wiring test fail | API | done |
| Bucket advice on both histograms (`SchedulerTelemetryTests`) | unit (Application) | done |
| Unexpected exception counted as `error` with its duration; cancelled request as `cancelled`; claim conflict retries and exhausts to `booking_contention`; `pk_idempotency_keys` label; last lost attempt has `constraint` and no `BookingRetried` (scripted session decorator) | unit (Application) | done |
| `/health/*` not redirected to HTTPS, `/v1/...` and `/healthcheck` are (`HealthEndpointTests`, `HTTPS_PORT` set in the test host) | API | done |
| Readiness: closed port, non-routable address `10.255.255.1` (driver timeout left at 15 s: only our 3 s limit can end it in time; mutation without the limit → 15.9 s, red) and a probe that ignores its token → Unhealthy within 3 s + margin (no Docker); reachable database → Healthy; **stopped** and **paused** container → Unhealthy, paused within 3 s + margin (Docker) | unit + Testcontainers | passing |
| Live run: JSON lines with `TraceId`, console exporter prints a span and metrics | manual | done |
| Commit `lock_timeout` and deadlock victim log one Warning, an ordinary lost race none (`PostgresLockContentionLogTests`) | Docker | done |
| Repeated `Idempotency-Key` header is logged and counted (`RejectedBeforeTheHandlerTests`) | API | done |
| No personal data in an attached exception, on a request and at startup, even with `Include Error Detail=true` configured (`PersonalDataInExceptionLogsTests`, `LoggingTests`) | Docker / API | done |

## Decisions and trade-offs
- **No Serilog** (HLD §8 named it): the built-in JSON console formatter already gives structured JSON with `TraceId`/`SpanId` scopes, so one less dependency to explain. HLD updated.
- **BCL for emitting, OpenTelemetry only at the edge**: `Meter` and `ActivitySource` are part of .NET, so `Application` stays free of NuGet (non-negotiable) and OpenTelemetry stays an `Api` wiring choice.
- **Metrics object takes its own `Meter`/`ActivitySource`**: production creates it from `IMeterFactory`; tests create private ones, so parallel tests cannot see each other's numbers.
- `replayed` is an extra `result` label beyond HLD's three; a replay is neither a new booking nor a failure and would distort the confirmed count.
- **Readiness reaches the database through `IDatabaseProbe`** (implemented in Infrastructure), so no health-check package, EF Core or PostgreSQL knowledge is in `Api` or `Application`.
- Rejected: `AspNetCore.HealthChecks.NpgSql` package (a ten-line `SELECT 1` probe does the job), Prometheus scrape endpoint (OTLP/console is enough for v1), a custom correlation-id header (`traceparent` and `TraceId` already correlate).

## AI notes
- **Order of work:** spec → tests (RED: missing `SchedulerTelemetry`, handler ctor, factory options) → telemetry type, handler wiring, controller events, OpenTelemetry + health + JSON logging at the edge.
- **Corrected along the way (real, not staged):**
  - Two mistakes in the agent's own tests: `ShouldHaveSingleItem` takes a message, not a predicate; and one test used a constant name that does not exist in that file. Fixed the tests, not the code.
  - The "conflict is not logged as Warning" test failed because TestServer has no https port, so ASP.NET Core logs its own redirect warning. The assertion is now limited to categories starting with `Keyloop.`, which is what it meant to check.
  - First live run printed no JSON: the agent started the DLL from the repo root, so `appsettings.json` was not found (content root = current folder). Not a code bug; the run now starts from the build folder.
  - The .NET JSON console formatter prints only the numeric `EventId`, not its name, so a grep for `BookingConfirmed` found nothing. The event name is now the first word of each message, so the name is visible in the line.
- **Deviations from HLD (recorded there):** built-in JSON console logger instead of Serilog; extra `replayed` result label; `booking_conflicts_total` counts races lost in the store only.
- **Verified:** build `-warnaserror` 0 warnings; 332 tests pass without Docker (85 Domain + 247 Api); `Domain`/`Application` still 0 NuGet. Live run on a spare port: `/health/live` and `/health/ready` `200 Healthy`; JSON log lines, event lines `BookingConfirmed`, `BookingRejected`, `AppointmentCancelled`, `CancelRejected` with ids; log `TraceId` equals the span trace id; no email or VIN in the output; console exporter printed `GET /health/live`, `booking.attempt` and `POST v1/appointments` spans and `booking_attempts_total`, `booking_duration_seconds`, `availability_duration_seconds`.
- **Not verified:** OTLP export to a real collector (only the console exporter was run), Npgsql database spans (not checked at that time; they are instrumented and were later seen by the agent in the console exporter output of the Docker stack, no automated test), and `booking_conflicts_total` / `booking_retries_total` in a live API run (telemetry was off there); the deadlock label was asserted in a test (`booking_conflicts_total{constraint="deadlock"}` = 0 for 16 parallel requests after the row-lock fix).
- **Later, with the local viewer:** OTLP export was run against the collector in `grafana/otel-lgtm` (manual, Docker stack): the `booking_*`, `availability_*` and HTTP server metrics arrived in Prometheus, and request, `booking.attempt` and Npgsql spans in Tempo. The trace list filled up with `/health/ready` probes, so the dashboard query leaves them out; the application still emits them.
- **Found by an independent audit after the first version (real), then fixed test-first unless noted:**
  - The default exporter was `console` everywhere, so in production the OpenTelemetry console output was written into the same stdout as the JSON log lines. Now `console` only in Development (the setting was removed from `appsettings.json`, otherwise it would override the default).
  - The histograms had no bucket advice, so a p95 in seconds would have been computed on buckets starting at 0, 5, 10. The advice is set and was checked live: the console exporter printed the buckets `(-Infinity,0.005] ... (2.5,5], (5,+Infinity]` for `booking_duration_seconds` (OpenTelemetry 1.22.0), and the production run (`ASPNETCORE_ENVIRONMENT=Production`, nothing configured) printed only JSON lines on stdout (10 lines, 0 non-JSON), with the booking `201`. Live runs used port 5317 only; both processes were stopped by PID.
  - A booking that threw an unexpected exception was neither counted nor timed (the metric was recorded after the call, not in a `finally`); a `BookingConflictException` from the idempotency claim became a `500` instead of a retry.
  - `UseHttpsRedirection` was global, so a plain-HTTP probe of `/health/*` would have got a `307`.
  - `Microsoft.EntityFrameworkCore` logged SQL at Information; now Warning.
  - HLD §9 listed log events and instrumentation that the code does not have (`BookingConflict`, `BookingRetried` as a log line, `HttpClient` and EF Core instrumentation); HLD §9 now matches the code.
  - The agent's first cancelled-request test threw a plain `OperationCanceledException` with a token that was never cancelled; that is correctly an `error`, so the test now cancels a real token.
- **Done at the end of the plan with Docker (findings 006-M5, 006-L2):** `DatabaseReadyHealthCheck` (Api) now depends only on `IDatabaseProbe` (Application); `PostgresDatabaseProbe` (Infrastructure) runs `SELECT 1` through a fresh `DbContext`, so a pooled-but-dead connection or a paused server (which still accepts TCP) is detected. The check applies its own 3 s limit both through the token and `Task.WaitAsync`. Live API on `docker compose`: database paused → `/health/ready` `503` in 3.04 s while `/health/live` stayed `200`; unpaused → `200`.
- **Re-verified after the review fixes:** build `-warnaserror` 0 warnings; 382 tests pass without Docker (85 Domain + 297 Api); `Domain`/`Application` still 0 NuGet.
