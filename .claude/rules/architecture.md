# Architecture rules

## Layering (dependencies point inward)
```
Api  →  Application  →  Domain
Infrastructure  →  Application, Domain
```
- **Domain**: plain C#, no NuGet packages for frameworks, no EF Core, no ASP.NET types. Holds entities, `TimeSlot` and domain services (`ITechnicianSelectionStrategy`, availability calculator).
- **Application**: use cases (`BookAppointment`, `GetAvailability`, `CancelAppointment`) and interfaces (`IAppointmentRepository`, `IClock`, ...). Owns transaction boundary, the retry-on-conflict loop and the booking rules (opening hours, 15-minute grid, ownership).
- **Infrastructure**: EF Core `DbContext`, configurations, migrations, repositories, idempotency store. The **only** layer that knows PostgreSQL. Translates `PostgresException` (`23P01`, `40P01`, `55P03`) into domain/application errors.
- **Api**: controllers (thin), request/response contracts, request validation in controllers and parsers, `ProblemDetails` mapping. No business logic.

## Domain conventions
- Time is **UTC** in storage and domain (`DateTimeOffset`/`DateTime` Utc). The dealership's IANA time zone is used to interpret opening hours (`open_time < close_time`, no overnight windows) and define the **dealership-local day** for availability (`date`) and daily technician load counts.
- Intervals are **half-open `[start, end)`**: ending at 10:00 does not conflict with starting at 10:00. Domain overlap: `a.Start < b.End && a.End > b.Start`; Infrastructure SQL candidate queries use `tstzrange(start_utc, end_utc, '[)') && tstzrange(@startUtc, @endUtc, '[)') AND status = 'Confirmed'` so PostgreSQL uses the partial GiST indexes.
- Inject time through `IClock`; never call `DateTime.UtcNow` in domain/application code.
- `end_utc` is stored, never recomputed from the current duration.
- `BayType` is standardized (`General`, `Lift`, `Alignment`, `EV`); `ServiceType` is global across dealerships.
- Cross-dealership and cross-customer ownership (`technician.dealership_id == appointment.dealership_id`, `service_bay.dealership_id == appointment.dealership_id`, `vehicle.customer_id == appointment.customer_id`) is validated in Application (`400`) and enforced via composite FKs in PostgreSQL.

## Concurrency & Idempotency
- Constraints: `ex_technician_no_overlap`, `ex_bay_no_overlap`, `ex_vehicle_no_overlap`, applied `WHERE status = 'Confirmed'`.
- Before inserting, lock the vehicle, technician and bay rows in that fixed order (`FOR NO KEY UPDATE`) to avoid deadlocks; the constraints remain the guarantee.
- On `23P01` / `40P01` / `55P03` (lock timeout): `ROLLBACK`, clear EF Core `ChangeTracker`, start a fresh transaction, re-query candidates (+ local-day counts) and retry (max 3). Break early on `ex_vehicle_no_overlap` (`409`) or when zero candidates remain (`409` + `suggestedSlots`).
- Idempotency (`Idempotency-Key`, scoped by `(customer_id, key)` with `expires_at` TTL): claim/insert inside the transaction **before** `appointment`; the claim uses `INSERT … ON CONFLICT DO NOTHING`; if the key already exists, read the stored row and check `request_hash` (`422` on mismatch, replay `201` on match). Only `201` responses are cached.
- Conflicts are expected business outcomes → `409` + `ProblemDetails`, log at Information.

## API
- URL prefix `/v1` for all API endpoints (health probes remain `/health/live`, `/health/ready`). Errors are RFC 7807 `ProblemDetails`. `POST /v1/appointments` accepts `Idempotency-Key`.
- Include minimal read-only lookup endpoints (`GET /v1/dealerships`, `GET /v1/service-types`, `GET /v1/customers/{customerId}/vehicles`) + deterministic dev seed data for Swagger testability.
- Status codes: `201`, `204`, `400` (including vehicle-customer mismatch), `404`, `409` (including cancelling past/started appointments), `422` (idempotency payload mismatch).

## Not allowed
Generic repository frameworks, mediator libraries, AutoMapper-style mappers, domain events/outbox in code (design doc only), ABP.
