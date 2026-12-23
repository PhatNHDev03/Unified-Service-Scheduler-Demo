# High-Level Design — Unified Service Scheduler

**Scenario:** A — The Unified Service Scheduler (Domain: Ownership)
**Layer implemented:** Backend (ASP.NET Core + PostgreSQL). The client layer is a test harness, not a product: Swagger UI, a request file (`src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http`) and cURL (README). A thin React demo UI (spec 012) is served by the API.
**Status:** v1.0 — System Design Document. The backend is implemented; Section 12 tracks what is built and what is not.

---

## 1. Purpose and scope

Replace manual service-booking with an API that lets a customer request a service appointment for **a vehicle**, **a service type**, at **a dealership**, at a **desired time**. Before confirming, the system must verify that **both a service bay and a qualified technician** are free for the **entire service duration**, then persist a confirmed `Appointment`.

### 1.1 Traceability to the brief

| Brief requirement | Where it is addressed |
|---|---|
| 1. Resource-constrained booking | `POST /v1/appointments` (§7), booking flow (§5.1) |
| 2. Real-time availability check for bay **and** qualified technician for the full duration | Candidate search + interval check (§5.1), `GET /v1/availability` (§5.2), DB exclusion constraints (§6) |
| 3. Persistent appointment record linking customer, vehicle, technician, bay | `appointments` table (§4) |
| Build for the future: scalability, performance, reliability, maintainability, observability | §6, §8, §9, §10, §13 |

### 1.2 Non-goals (explicitly out of scope)

Authentication and authorization, payments, notifications (email/SMS), multi-technician or multi-bay services, technician shift calendars and leave, recurring appointments, full CRUD for reference entities, and a production-grade UI. These appear as future work in §13.

---

## 2. Assumptions

The brief is intentionally open-ended; these are the explicit design assumptions.

| # | Assumption | Consequence |
|---|---|---|
| A1 | One service uses **exactly one technician and one bay** for its whole duration. | Simple resource model; two resource constraints (technician, bay). |
| A2 | `ServiceType` is **global across dealerships**; each has a fixed `duration_minutes`, one required `Skill`, and one required `bay_type` (`BayType`: `General`, `Lift`, `Alignment`, `EV`). | All dealerships share the same service catalog; "qualified technician" = has the required skill. If a dealership lacks matching technicians or bays, availability is empty and booking returns `409`. |
| A3 | A dealership has one same-day opening window (`open_time < close_time`, **no overnight windows**) in its local IANA time zone, same every day. | An appointment must fit completely inside a single dealership-local day's opening window. |
| A4 | Technicians are available for the whole opening window (no shifts or leave in v1). | Availability depends only on active flags and existing `Confirmed` appointments. |
| A5 | Start times are aligned to a **15-minute grid** (relative to the dealership-local day/hour). | Keeps availability search bounded and predictable. |
| A6 | A vehicle cannot be in two appointments at the same time. | Third exclusion constraint on `vehicle_id`. |
| A7 | Time is stored in **UTC**; the dealership's IANA time zone is used to interpret opening hours and define the **dealership-local day** for availability and daily load counts. | Avoids DST ambiguities in storage and scheduling intervals. |
| A8 | The caller is trusted and identifies the customer in the request. | AuthN/AuthZ is future work. |
| A9 | Availability results are **advisory**; only the booking call is authoritative. Availability is computed **per dealership and service type only**: it knows nothing about a vehicle, so a listed slot can still be refused with `409 vehicle_already_booked` when that vehicle already has an overlapping appointment (the vehicle is checked at booking, §5.1). | Stale reads are acceptable; correctness lives in the write path. A client that knows the vehicle should expect this `409` (it carries no `suggestedSlots`). |
| A10 | Cancelled appointments free their resources immediately. | Exclusion constraints and availability queries filter to `status = 'Confirmed'`. |
| A11 | **Skill model and technician selection are defined, not left open** (see the paragraph below; spec 011 builds the mitigation). | Load comes first (deliberate, fairness): the General-only technician protects specialists only while no busier that day than they are, so a later General job of the day can still take the only specialist and a Brake then gets `409`. It protects Brake against **one** concurrent General job per slot only: a *second* General job at the same time takes the only Brake technician (among equal idle specialists the lowest id is used up first: Brake, then Alignment, then EV), and the seed has two General bays, so two simultaneous Oil Changes are the normal case. Known, accepted limit; "fewest skills first" is the documented alternative, not built. |

**Skill model and technician selection (defined; not an open question).**
- *Skill model:* a technician can hold several skills (`TECHNICIAN_SKILL` is many-to-many); a service type requires exactly one skill (A2). *Seed (spec 008 + spec 011):* each dealership has **4 technicians**: three specialists who each hold **General Service plus exactly one specialty** (Saigon: An = General + Brake, Khoa = General + Alignment, Ha = General + EV; London: James, Olivia, Daniel the same) and **one General-only technician** (Saigon: Bao, London: Emma) who holds **only** General Service (one `technician_skills` row). So each dealership has exactly **one** Brake, **one** Alignment and **one** EV technician and **four** General-capable technicians. Totals: 8 technicians, 14 skill rows. A "one technician, one skill" reading of the whole seed is wrong; it is true only for the General-only technicians.
- *Selection rule (§5.1 step 5, spec 011):* among the technicians that hold the skill and are free, take the one with the **fewest `Confirmed` appointments on the dealership-local day, then the fewest skills held, then the lowest `id`** (RFC UUID order). Simple, deterministic, explainable in one sentence: "least loaded first; among equals, the least specialised first, so a specialist stays free for specialist work". Availability does not apply the rule: it only asks whether some qualified technician and bay are free (§5.2).
- *Known limit, stated plainly (chosen deliberately: load first, so the fairness rule of this HLD is kept):* because the daily load is the first key, the General-only technician protects the specialists **only while it is no busier that day than they are**. Example on the Saigon seed (Bao = General-only, An = General + Brake): Oil Change at 09:00 → Bao (load becomes 1); Oil Change at 11:00 → **An** (load 0 beats Bao's load 1; An has the lowest id of the idle specialists, and he is the only Brake technician); a Brake Service at 11:00 then gets `409 no_resources_available` although Bao is idle (he cannot do Brake). The case the mitigation does cover is the one it was built for, **simultaneous** demand, but only for **one** General job per slot (QA-M3: Oil Change 09:00, then Brake 09:00 → both `201`). A **second** Oil Change at the same time already uses up the Brake technician: Oil Change 02:00Z → Bao; a second Oil Change 02:00Z → An (Bao is busy; among the equal idle specialists the lowest id wins, and An is the only Brake technician); a Brake at 02:00Z → `409`. The seed has two General bays, so two simultaneous Oil Changes are normal, not exotic. Among equal idle specialists the lowest id is sacrificed first: Brake, then Alignment, then EV. These behaviours are pinned by tests (`SpecialistLastSelectionTests.Post_TwoOilChangesAtTheSameTime_*`, `Post_ThirdConcurrentGeneralJob_*`, `Post_SecondOilChangeLaterThatDay_GoesToASpecialistAndALaterBrakeGets409`) so nobody mistakes them for bugs. *Documented alternative, not built:* order by **fewest skills first**, then load, then `id`. It would keep specialists free all day, but it would send every General job to the General-only technician until that person has no free slot, ignoring the fairness rule; it can be adopted by changing one `OrderBy`/`ThenBy` pair in `SpecialistLastTechnicianSelectionStrategy` if specialist protection matters more than fairness. The fix needed both a seed change (with every technician holding exactly two skills no ordering rule can help) and the rule change.
- *Availability and booking agree on technicians and bays, not on vehicles:* both read the same `Confirmed` appointments and run the same slot rule (`AvailabilitySearcher`, `AvailabilityCalculator`), so a listed start always has a free qualified technician and a free matching bay at that moment (a test books every listed start of a mixed day and refuses every unlisted one: `AvailabilityBookingConsistencyTests`). Availability does not choose or predict *which* technician a later booking will take, and it does not know the vehicle: the vehicle is only checked at booking, so a listed slot can still return `409 vehicle_already_booked` (A9).

---

## 3. Architecture

### 3.1 Architecture diagram

```mermaid
flowchart LR
    subgraph Client["Client layer (test harness)"]
        UI["React demo UI / Swagger UI / .http file / cURL"]
    end

    subgraph API["Scheduler API - ASP.NET Core, stateless"]
        CTRL["Api: Controllers, validation, ProblemDetails, DI root"]
        APP["Application: Booking, Availability, Cancellation use cases, booking rules & interfaces"]
        DOM["Domain: entities, TimeSlot, availability calculator, technician selection strategy"]
        INF["Infrastructure: EF Core repositories, idempotency store"]
        CTRL --> APP
        APP --> DOM
        INF --> APP
        INF --> DOM
    end

    DB[("PostgreSQL: data + exclusion constraints")]
    OTEL["OpenTelemetry Collector"]
    LOG["Container runtime / Log collector (e.g., Fluent Bit / Promtail)"]
    OBS["Observability stack (Jaeger / Prometheus / Loki / Grafana - optional)"]

    UI -->|"HTTPS, JSON"| CTRL
    INF -->|"SQL over Npgsql"| DB
    API -.->|"OTLP traces + metrics"| OTEL -.-> OBS
    API -.->|"structured JSON logs to stdout"| LOG -.-> OBS
```

### 3.2 Components and responsibilities

| Component | Responsibility | Notes |
|---|---|---|
| **Api (Controllers & Composition Root)** | HTTP concerns only: routing (`/v1/...`), model validation (DataAnnotations attributes plus explicit checks in the controllers; FluentValidation was considered and deliberately not added: a handful of rules did not justify a new package), mapping domain errors to RFC 7807 `ProblemDetails`, reading `Idempotency-Key`, and DI wiring in `Program.cs`. | No business logic. |
| **Application** | Orchestrates use cases (`BookAppointment`, `GetAvailability`, `CancelAppointment`, read-only lookups). Holds the **booking rules** (15-minute grid, dealership-local opening window in `DealershipCalendar`, vehicle ownership, active dealership, not in the past, cancel not after start) and their order. Defines repository/store interfaces and owns transaction boundaries and the retry-on-conflict loop. | Depends only on Domain and its own abstractions. |
| **Domain** | Pure C#, no framework dependencies: entities and their invariants, `TimeSlot` (half-open interval, overlap logic), `BayType`, `AvailabilityCalculator`, `ITechnicianSelectionStrategy`. | Fully unit-testable without a database. |
| **Infrastructure** | EF Core `DbContext`, row classes and mappers, migrations (including raw SQL for exclusion constraints and composite FKs), repositories, idempotency store, translation of `PostgresException` (`23P01`, `40P01`, `55P03`) into application outcomes and of "the database cannot be used right now" into `503` (spec 010) (the idempotency claim uses `ON CONFLICT DO NOTHING`, so `23505` is never expected). | Implements Application interfaces; only layer that knows PostgreSQL. |
| **PostgreSQL** | System of record. **Final arbiter of overlap and uniqueness** via exclusion constraints, composite FKs, and scoped idempotency keys. | See §6. |
| **OpenTelemetry Collector** *(optional)* | Receives traces and metrics via OTLP and forwards them to an observability backend. | Console exporter is the default so the project runs standalone; the Docker demo stack runs a collector inside `grafana/otel-lgtm`. |
| **Container / Log collector** *(optional)* | Tails structured JSON logs written to container `stdout` (e.g., Docker logging driver + Fluent Bit / Promtail) and ships them to the log store. | Keeps logging non-blocking and decoupled from the API process. |

**Where the booking rules live.** The first design put them in Domain; they were built in Application (`BookAppointmentCommandHandler`, `DealershipCalendar`), and this document now says so instead of the code being moved. Each rule is a precondition that needs several loaded objects (dealership, vehicle, service type, the clock) and must fail in a fixed order with a specific error code, which is what the handler does; they are tested without a database through the handler and `DealershipCalendar` (`tests/Keyloop.Scheduler.Api.Tests/Application`). Moving the pure ones (grid, opening window) into Domain is a reasonable refactor that would change no behaviour.

Layering follows Clean Architecture / Dependency Inversion: four projects with compile-time dependencies pointing inward (`Api → Application → Domain`; `Infrastructure → Application`, `Infrastructure → Domain`), and `Program.cs` in `Api` wiring `Infrastructure` implementations at startup. No generic repository framework or mediator library is used — the use cases are few, and extra indirection would cost more than it saves.

---

## 4. Data model

```mermaid
erDiagram
    DEALERSHIP ||--o{ TECHNICIAN : employs
    DEALERSHIP ||--o{ SERVICE_BAY : has
    DEALERSHIP ||--o{ APPOINTMENT : hosts
    SKILL ||--o{ TECHNICIAN_SKILL : "granted via"
    TECHNICIAN ||--o{ TECHNICIAN_SKILL : holds
    SKILL ||--o{ SERVICE_TYPE : "required by"
    SERVICE_TYPE ||--o{ APPOINTMENT : "booked as"
    CUSTOMER ||--o{ VEHICLE : owns
    CUSTOMER ||--o{ APPOINTMENT : books
    CUSTOMER ||--o{ IDEMPOTENCY_KEY : scopes
    VEHICLE ||--o{ APPOINTMENT : "serviced in"
    TECHNICIAN ||--o{ APPOINTMENT : performs
    SERVICE_BAY ||--o{ APPOINTMENT : "occupied by"

    DEALERSHIP {
        uuid id PK
        text name
        text address
        text time_zone "IANA, e.g. Asia/Ho_Chi_Minh"
        time open_time
        time close_time
        bool is_active
        timestamptz created_at_utc
        timestamptz updated_at_utc
        text created_by "nullable"
        text updated_by "nullable"
    }
    SERVICE_TYPE {
        uuid id PK
        text name
        int duration_minutes
        uuid required_skill_id FK
        text required_bay_type "General | Lift | Alignment | EV"
    }
    SKILL {
        uuid id PK
        text name
    }
    TECHNICIAN {
        uuid id PK
        uuid dealership_id FK
        text name
        bool is_active
    }
    TECHNICIAN_SKILL {
        uuid technician_id PK,FK
        uuid skill_id PK,FK
    }
    SERVICE_BAY {
        uuid id PK
        uuid dealership_id FK
        text name
        text bay_type "General | Lift | Alignment | EV"
        bool is_active
    }
    CUSTOMER {
        uuid id PK
        text name
        text email
        text phone
    }
    VEHICLE {
        uuid id PK
        uuid customer_id FK
        text vin "unique"
        text make
        text model
        int year
    }
    APPOINTMENT {
        uuid id PK
        uuid dealership_id FK
        uuid customer_id FK
        uuid vehicle_id FK
        uuid service_type_id FK
        uuid technician_id FK
        uuid service_bay_id FK
        timestamptz start_utc
        timestamptz end_utc
        text status "Confirmed or Cancelled"
        timestamptz created_at
        timestamptz cancelled_at
    }
    IDEMPOTENCY_KEY {
        uuid customer_id PK,FK
        text key PK
        text request_hash
        int status_code "nullable while in-progress"
        jsonb response_body "nullable while in-progress"
        timestamptz created_at
        timestamptz expires_at
    }
```

Key points:

- `end_utc` is **stored**, not recomputed, so a later change to a service type's duration does not rewrite history.
- Intervals are **half-open `[start, end)`**: an appointment ending at 10:00 does not conflict with one starting at 10:00.
- **`bay_type` standardization:** Both `service_types.required_bay_type` and `service_bays.bay_type` use the same `BayType` vocabulary (`General`, `Lift`, `Alignment`, `EV`), enforced in Domain and by a PostgreSQL `CHECK` constraint.
- **Cross-dealership and cross-customer integrity:** In addition to fast-path application validation (`400`), PostgreSQL enforces relational ownership via composite unique keys and composite foreign keys:
  - `technicians`: `UNIQUE (dealership_id, id)` ← `appointments (dealership_id, technician_id)`
  - `service_bays`: `UNIQUE (dealership_id, id)` ← `appointments (dealership_id, service_bay_id)`
  - `vehicles`: `UNIQUE (customer_id, id)` ← `appointments (customer_id, vehicle_id)`
- **Index strategy:**
  - Partial GiST indexes backing the three exclusion constraints (`WHERE status = 'Confirmed'`) double as overlap-query indexes when queried with `tstzrange(start_utc, end_utc, '[)') && tstzrange(@startUtc, @endUtc, '[)') AND status = 'Confirmed'`.
  - A partial B-tree index on `appointments (dealership_id, start_utc) WHERE (status = 'Confirmed')` serves the **daily technician load counts** of the booking query (the subquery must also say `dealership_id = t.dealership_id`, otherwise the index cannot be entered by its first column and PostgreSQL falls back to scanning the technician's whole history through the technician GiST index; measured, §6.3). The dealership-local **day overlap query** of availability is not served by it: on a real PostgreSQL the planner answers `tstzrange(...) &&` with a bitmap scan of one of the GiST exclusion indexes (§6.3).
  - A B-tree index on `idempotency_keys (expires_at)` supports TTL cleanup (a periodic cleanup job is **not built**; expired rows are purged when the same key is used again, see §6.2).

---

## 5. Data flow

### 5.1 Book an appointment

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as API controller
    participant S as Booking handler (Application)
    participant D as PostgreSQL

    C->>A: POST /v1/appointments (Idempotency-Key, body)
    A->>A: Validate request shape
    A->>S: BookAsync(command)
    S->>D: Load dealership, customer, vehicle, service type
    S->>S: Validate rules (start in range, future, 15m grid, local opening window, vehicle owner, dealership active), compute end
    loop up to 3 attempts
        S->>D: BEGIN transaction
        opt Idempotency-Key header present
            S->>D: Purge if expired, then INSERT idempotency_keys (customer_id, key, request_hash) ON CONFLICT DO NOTHING
            alt 0 rows inserted (another request holds or has committed the key)
                Note over S,D: the INSERT first waited for the holder to commit or roll back
                S->>D: Read stored idempotency row (same transaction)
                alt request_hash mismatch
                    S-->>C: 422 ProblemDetails (attempt rolled back)
                else request_hash match
                    S-->>C: Replay stored 201 response (attempt rolled back)
                end
            end
        end
        S->>D: Is this vehicle already in an overlapping Confirmed appointment? (any dealership, tstzrange &&)
        alt vehicle busy
            S->>D: ROLLBACK (break early)
            S-->>C: 409 ProblemDetails vehicle_already_booked (no suggestedSlots)
        end
        S->>D: Query free qualified technicians (+ local-day counts) & free bays via tstzrange &&
        alt zero free technicians or zero free bays
            S->>D: ROLLBACK (break early)
            S-->>C: 409 ProblemDetails + suggestedSlots
        else candidates exist
            S->>S: Pick technician (strategy) & first free bay
            opt Idempotency-Key header present
                S->>D: UPDATE idempotency_keys (201, body)
            end
            S->>D: SELECT vehicle, technician, bay rows FOR NO KEY UPDATE (always in this order)
            S->>D: INSERT appointment
            alt 23P01, 40P01 or 55P03 (lock timeout)
                D-->>S: SQLSTATE + constraint name
                S->>D: ROLLBACK & clear EF ChangeTracker
                alt ex_vehicle_no_overlap
                    S-->>C: 409 ProblemDetails (vehicle already booked, break early)
                else ex_technician_no_overlap / ex_bay_no_overlap / 40P01 / 55P03
                    Note over S: Retry next attempt with fresh transaction
                end
            else insert succeeds
                S->>D: COMMIT (appointment and key row together)
                S-->>C: 201 Created + Location
            end
        end
    end
    S-->>C: 409 ProblemDetails + suggestedSlots (if all 3 attempts exhausted)
```

Step-by-step:

1. **Validate request and references.** Check request shape (`400`). Load dealership, customer, vehicle, and service type (`404` if any is unknown). Verify, **first failing check wins** (this exact order; spec 001 "Precedence"): `startUtc` before `2100-01-01T00:00:00Z` (`start_out_of_range`, a technical bound that keeps the local-day arithmetic inside `DateOnly`), `startUtc > nowUtc`, `startUtc` is aligned to the 15-minute grid in the dealership's IANA time zone, `[startUtc, endUtc)` falls completely inside that dealership-local day's `[open_time, close_time]` converted to UTC, `vehicle.customer_id == customerId`, and the dealership is active (`400` on a rule or ownership mismatch, in that order). A dealership whose opening hours the clock change makes impossible on that date (open and close convert to an empty or backwards interval, for example 01:30-02:00 on the night 01:00-02:00 does not exist) is treated as **closed that day**: `400 outside_opening_hours`, never an exception. Compute `endUtc = startUtc + service_type.duration_minutes`.
2. **Start attempt transaction (up to 3 attempts).** Open a database transaction (`BEGIN`).
3. **Claim idempotency key first (when `Idempotency-Key` is provided).** Delete any expired row for `(customer_id, key)` where `expires_at <= nowUtc`, then `INSERT ... ON CONFLICT (customer_id, key) DO NOTHING` `(customer_id, key, request_hash, created_at, expires_at)` with `status_code = NULL`.
   - If a concurrent or prior request already holds `(customer_id, key)`, PostgreSQL makes the `INSERT` wait for that in-flight transaction. When it commits, the `INSERT` reports **0 rows** (no `23505` is raised, and no transaction is aborted); the service then reads the stored row and checks `request_hash`: mismatch → `422 Unprocessable Entity`; match → replay the stored `201` response (the attempt is rolled back). If the in-flight holder rolls back instead, the waiting `INSERT` succeeds and this request owns the key. (Spec 005 records why `ON CONFLICT DO NOTHING` replaced "catch `23505`": same guarantee, one rollback fewer.)
   - If the vehicle then looks busy (step 4) and a key was sent, the service asks once more whether a duplicate of *this* request committed in the meantime and replays it instead of answering `409` (the in-memory store needs this because it does not wait; with PostgreSQL the claim already blocks, so the answer is always "still claimed").
4. **Vehicle pre-check, then find candidates and daily counts in one query.** First ask whether the vehicle already has an overlapping `Confirmed` appointment at **any** dealership (the vehicle constraint is global); if so, `ROLLBACK` and return `409 vehicle_already_booked` at once (no retry, **no** `suggestedSlots`: another time of the same dealership would not fix a vehicle that is busy elsewhere, and the suggestions skip the vehicle's own appointments anyway). Then load active technicians at `dealershipId` who hold `required_skill_id`, **along with their count of `Confirmed` appointments on that dealership-local day** (`[localDayStartUtc, localDayEndUtc)`), excluding any technician with an overlapping `Confirmed` appointment. Load active bays at `dealershipId` of `required_bay_type` with no overlapping `Confirmed` appointment.
   - **SQL overlap predicate:** `tstzrange(start_utc, end_utc, '[)') && tstzrange(@startUtc, @endUtc, '[)') AND status = 'Confirmed'` so PostgreSQL uses the partial GiST indexes from §6 (while Domain interval logic expresses the same half-open semantics as `a.Start < b.End && a.End > b.Start`).
   - If zero qualified free technicians or zero free bays remain, **`ROLLBACK` and break early** → return `409 Conflict` with up to 3 `suggestedSlots`, computed only **after** the attempt's transaction and connection have been released (asking for a second connection while holding the first deadlocks a full pool; finding P-1). Suggested slots skip times that overlap the requesting vehicle's own `Confirmed` appointments (the vehicle exclusion constraint is global across dealerships), so a suggestion is not refused later as `vehicle_already_booked`.
5. **Choose.** `ITechnicianSelectionStrategy` (default `SpecialistLastTechnicianSelectionStrategy`, spec 011: fewest confirmed appointments on that **dealership-local day**, then fewest skills held, then lowest `id`; the candidate query returns the daily count and the skill count; deliberate: **count first, so the General-only technician protects specialists only while it is no busier that day than they are** (example: Oil Change 09:00 → Bao, Oil Change 11:00 → An, Brake 11:00 → `409` although Bao is idle; and it shields Brake against **one** concurrent General job per slot only: a second simultaneous Oil Change takes An, the lowest-id idle specialist, so among equal idle specialists Brake is used up first, then Alignment, then EV; "fewest skills first" is the documented alternative, not built): see "Skill model and technician selection" under §2) picks the technician; the first free bay of `required_bay_type` is chosen. Deterministic tie-breaking can focus concurrent requests onto the same technician; this contention is **gracefully absorbed by the bounded retry loop** in step 7.
6. **Record the answer, lock, insert and commit.** With a key, first update the claimed `idempotency_keys` row with `status_code = 201` and `response_body`. Then `SELECT ... FOR NO KEY UPDATE` the chosen **vehicle, technician and bay rows, always in that order**, `INSERT` the `appointment` row and `COMMIT`. All of it is one transaction, so key and appointment appear together or not at all. The locks are **not** the guarantee (the exclusion constraints are, §6); they make contenders for the same resources queue on a lock instead of waiting on each other's in-progress index entries, which PostgreSQL can only break as a deadlock after `deadlock_timeout` (1 s). The first real run showed that without them 16 parallel requests for one slot took 40-50 s and a deadlock victim wasted one of the 3 attempts (§6.3). The transaction sets `lock_timeout = 5 s`, so a request stuck behind a holder gives up (`55P03`) and retries instead of waiting for the 30 s command timeout.
7. **Lose a race gracefully.** If PostgreSQL raises `23P01` (exclusion violation), `40P01` (deadlock) or `55P03` (lock timeout), at **any** statement of the attempt (the idempotency claim included), not only at commit:
   - **`ROLLBACK`** the aborted transaction immediately and **clear the EF Core `ChangeTracker`** (`ChangeTracker.Clear()`) before starting a fresh transaction on the next attempt.
   - If the violated constraint is `ex_vehicle_no_overlap`, **break early** and return `409 Conflict` immediately.
   - If the violated constraint is `ex_technician_no_overlap` or `ex_bay_no_overlap`, or the error is `40P01` or `55P03`, retry up to 3 total attempts; if all attempts exhaust, return `409 booking_contention` with up to 3 nearest `suggestedSlots` (free at that moment; when the lost races left the slot free again, e.g. a deadlock victim, the requested start itself may be the first suggestion, which is correct: it is free now).
   - **Bounded-retry limit (known, accepted; audit 001-7):** the loop has only 3 rounds and contenders that read the same state choose the same technician and bay, so one winner per round is possible. At most 3 of N simultaneous contenders for one slot are therefore guaranteed to win, and a request that lost all 3 rounds gets `409 booking_contention` **even if more technicians and bays are free** (with 4 free technicians and 6 bays, 16 parallel requests give 3 or 4 `201`, never fewer; the rest `409`). It is hidden in practice because each bay type has at most 2 bays and a client may simply retry. The alternative (a retry that excludes the resource just lost) is not built.
8. **Respond.** `201 Created` with `Location` header and appointment payload, or `409 Conflict` `ProblemDetails`.

### 5.2 Check availability

`GET /v1/availability?dealershipId={uuid}&serviceTypeId={uuid}&date=YYYY-MM-DD`

1. Interpret `date` (`DateOnly`) as the **dealership-local calendar date** in `dealership.time_zone` (IANA).
2. Convert `[date + dealership.open_time, date + dealership.close_time]` in `dealership.time_zone` to `[windowStartUtc, windowEndUtc)`, each end with the offset in force at *that* clock time (so a window across a clock change is an hour shorter or longer in real time). If the two ends convert to an empty or backwards interval (opening hours that a clock change makes impossible, for example 01:30-02:00 on the night 01:00-02:00 does not exist) the dealership is **closed that date**: `200` with `slots: []`. An inactive dealership, a date on or after `2100-01-02`, and a past date also give `200` with `slots: []`; an unknown dealership or service type is `404`.
3. **Five SQL statements in three groups** (not one query), all read-only and independent of the vehicle: (a) the dealership and the service type, one statement each; (b) the qualified active technicians (`T`, with their skills) and the active bays of `required_bay_type` (`B`) of that dealership, one statement each; (c) the `Confirmed` appointments of `dealershipId` overlapping `[windowStartUtc, windowEndUtc)`, written as `tstzrange(start_utc, end_utc, '[)') && tstzrange(@start, @end, '[)')`. **Measured on a real PostgreSQL 17 (finding 003-2, §6.3):** with 19,000 `Confirmed` rows the planner does *not* use the partial B-tree for this predicate; it answers with a bitmap scan of a GiST exclusion index (`ex_vehicle_no_overlap`) in about 0.7 ms and 13 buffers, regardless of how much history the dealership has, so no extra `start_utc` bound was needed.
4. Walk the 15-minute grid inside `[windowStartUtc, windowEndUtc)` where `slot + duration <= windowEndUtc`, with a **linear scan** (`AvailabilityCalculator`: for every slot and every resource, "does any of the day's `Confirmed` appointments of that resource overlap?"); no sorted interval lists. **Filter out past/current slots (`slot <= nowUtc`)** (consistent with `startUtc > nowUtc` on booking; a past date returns an empty `slots` array) and any slot at or after the booking bound `2100-01-01T00:00:00Z`.
5. A slot is available if at least one qualified technician **and** one matching bay are free for `[slot, slot + duration)`. The **vehicle is not part of the question** (A9): availability is per dealership and service type, so a listed slot can still be refused at booking with `409 vehicle_already_booked`.

Cost is `O(slots × (T + B) × A)` for one dealership-day, where `slots` is the number of 15-minute start candidates in the opening window, `T` is qualified technicians, `B` is matching bays, and `A` is the dealership's confirmed appointments that day — small and bounded (a handful per resource), which is why a linear scan is used instead of binary search over sorted lists. Results are **advisory** (A9); a slot shown may still be lost to a concurrent booking, which §5.1 handles.

### 5.3 Cancel

`DELETE /v1/appointments/{id}`:

- If `id` does not exist → `404 Not Found`.
- If already `Cancelled` → `204 No Content` (idempotent by nature).
- If `Confirmed` and `start_utc <= now_utc` (already started or in the past) → `409 Conflict` (`appointment_already_started`).
- Otherwise sets `status = 'Cancelled'`, `cancelled_at = now_utc` and returns `204 No Content`. Because the exclusion constraints apply only `WHERE (status = 'Confirmed')`, the technician, bay, and vehicle are free immediately.

---

## 6. Concurrency and consistency strategy

**The core risk is double-booking.** Two customers can request the same technician for overlapping times at the same instant. A "check, then insert" in application code has a race window: both checks pass, both inserts succeed.

**Decision:** enforce the invariant in PostgreSQL with **exclusion constraints**, and keep the application-level check only as a fast path and for friendly error messages / candidate selection.

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;

ALTER TABLE appointments ADD CONSTRAINT ex_technician_no_overlap
  EXCLUDE USING gist (
    technician_id WITH =,
    tstzrange(start_utc, end_utc, '[)') WITH &&
  ) WHERE (status = 'Confirmed');

ALTER TABLE appointments ADD CONSTRAINT ex_bay_no_overlap
  EXCLUDE USING gist (
    service_bay_id WITH =,
    tstzrange(start_utc, end_utc, '[)') WITH &&
  ) WHERE (status = 'Confirmed');

ALTER TABLE appointments ADD CONSTRAINT ex_vehicle_no_overlap
  EXCLUDE USING gist (
    vehicle_id WITH =,
    tstzrange(start_utc, end_utc, '[)') WITH &&
  ) WHERE (status = 'Confirmed');
```

Meaning: no two `Confirmed` rows may have the same technician, bay, or vehicle **and** overlapping time ranges. When two inserts race, PostgreSQL makes the later one wait for the earlier transaction, then fails it with SQLSTATE `23P01`. The application rolls back, clears `ChangeTracker`, and maps the violated constraint name to a retry or `409`.

### 6.1 Alternatives considered

| Option | Verdict |
|---|---|
| Application-level check only | Rejected: race window under concurrent requests. |
| `UNIQUE (technician_id, start_utc)` | Rejected: only catches identical start times, not 09:00–11:00 vs 10:00–12:00. |
| `SELECT ... FOR UPDATE` on technician rows | As the only mechanism: works, but serialises all bookings for a technician across the whole day and requires strict lock ordering. **Used in a small way on top of the constraints** (§5.1 step 6, §6.3): only for the few milliseconds between choosing and committing, always in the order vehicle, technician, bay, so contenders queue instead of deadlocking. |
| `SERIALIZABLE` isolation + retry | Correct and portable, but produces more serialization aborts and is harder to reason about. |
| Advisory lock per dealership-day | Simple, but coarse: unrelated bookings at the same dealership queue behind each other. |
| **Exclusion constraint (chosen)** | Correctness enforced where the data lives, fine-grained per resource and interval. Needs no locking to be correct (the row locks of §5.1 step 6 only make contenders queue). |

**Trade-off:** this ties the correctness guarantee to PostgreSQL. If the store changed, the fallback is `SERIALIZABLE` + retry; the application's retry loop already exists, so the change is contained to Infrastructure.

### 6.2 Idempotency (a different problem)

Exclusion constraints stop **two different requests** from taking the same slot. They do not stop **one request sent twice** (client retry, double click) from creating two appointments on *different* free technicians or bays.

- **Key scoping:** `POST /v1/appointments` accepts an optional `Idempotency-Key` header, scoped by `(customer_id, key)` so different customers cannot collide on client-chosen keys.
- **Race-safe claim ordering:** Inside the booking transaction, the service **inserts into `idempotency_keys` before inserting `appointments`**. Concurrent duplicates serialize on the primary key: `INSERT ... ON CONFLICT DO NOTHING` waits for the first, and once it commits the second inserts 0 rows (no `23505`), reads the stored row, verifies `request_hash` (`SHA-256` of the canonical request payload), and either replays the stored response or returns `422` on payload mismatch.
- **Cached responses:** Only `201 Created` responses are persisted (committed atomically with the appointment). `400`, `404`, `409`, and `5xx` responses are **not** cached (the transaction rolls back, leaving the key unclaimed so fixed or retried requests are evaluated freshly).
- **A client that may retry must always send a key.** A `COMMIT` can succeed while the connection drops before the answer arrives, so the client sees `503` or `500` for a booking that exists. A retry with the same key replays the stored `201`; a retry without one is a new booking attempt and is refused as `vehicle_already_booked`, because of the client's own appointment. Nothing is booked twice either way.
- **TTL & cleanup:** Rows carry `expires_at = created_at + interval '24 hours'`; a key is live while `expires_at > now`, so at exactly 24 hours it is already expired. Expired rows are purged when the same `(customer_id, key)` is claimed again. **A periodic background cleanup job is not built** (the index on `expires_at` is there for one): rows of keys that are never reused stay until removed by hand.
- **Key rules:** 1 to 128 characters, no blank key, no leading or trailing spaces, header sent once. Anything else is `400` with `code = invalid_idempotency_key`; the key is checked before any lookup.
- **Same key, different request:** `422` only when the other payload is itself valid. If it fails validation (off the grid, in the past, unknown vehicle, ...) the answer is that `400` or `404`, because validation runs before the claim.
- **Replay vs new booking (observability):** a replay returns the same `201`, `Location` and body, but is logged as `BookingReplayed` (not `BookingConfirmed`) and counted as `booking_attempts_total{result=replayed}`.
- **In-memory twin only:** the in-memory claim cannot wait for a rival the way PostgreSQL does, so before answering `409` (vehicle busy, or no technician or bay free) the handler asks once more whether a duplicate committed the key meanwhile. PostgreSQL always answers "still mine" there.

### 6.3 What the first real PostgreSQL run showed

Everything above was written first and executed later (PostgreSQL 17 in Docker, Testcontainers and `docker compose`). The real database corrected the design in four places. Items 1, 2 and 4 have a test that fails without the fix; item 3 does not (no test asserts a query plan). **Timings, buffer counts and log-line counts in this section were measured by the AI agent in one-off runs** on one development machine and are not re-checked by any test.

1. **Contenders for one resource deadlock, they do not just queue.** Two transactions that insert overlapping rows for the same technician (or bay, or vehicle) both put their row into the exclusion index and then each waits for the *other's* in-progress entry: a cycle. PostgreSQL notices only after `deadlock_timeout` (1 s) and kills one of them (`40P01`). With 16 requests for one slot the server log showed about six deadlocks per run, a request took up to 47 s, and a deadlock victim spent one of its 3 attempts, so "exactly 2 of 16 succeed" failed (1 of 16 won). Fix (§5.1 step 6): lock the vehicle, technician and bay rows (`FOR NO KEY UPDATE`, always in that order) before inserting, so the requests queue on a lock. Afterwards the same test finishes in about 2 s with zero deadlocks (`Booking_SixteenParallelRequestsForOneSlot_AreSerialisedByRowLocks...`; 15 consecutive runs of the whole class produced no `deadlock detected` line in the server log, against 123 lines in the 20 runs of the class before the fix and 141 more in the three reproduction runs). The exclusion constraints stay the guarantee: the locks only decide the order of arrival. Row locks per resource are the "`SELECT ... FOR UPDATE` on technician rows" option of §6.1, used for a few milliseconds at the end of the transaction instead of for the whole booking, and on top of the constraints rather than instead of them.
2. **Every statement can lose, not just the commit.** The idempotency claim waits on another request's key row, and a wait can end as a deadlock (`40P01`) or, with `lock_timeout`, as `55P03`. All statements of the booking session now translate `23P01`, `40P01` and `55P03` into a retry (`PostgresConflicts.AsConflict`); before, only the commit did, and a claim deadlock would have been a `500`. A rollback that itself fails (dead connection) no longer hides the conflict.
3. **The `tstzrange &&` day query is fine.** On 19,000 `Confirmed` rows the planner answers it with a bitmap scan of `ex_vehicle_no_overlap` (0.7 ms, 13 buffers); no `start_utc` bound is needed. The partial B-tree `(dealership_id, start_utc)` is used by the *technician load count* subquery, and only once the subquery also names `dealership_id`: without it PostgreSQL scanned the technician's whole history (3,167 index entries per technician, 883 buffers per booking, growing with history); with it, only that day's rows (about 46 per technician, 420 buffers for three technicians). The query now says `d.dealership_id = t.dealership_id`.
4. **Test infrastructure.** One database per test means one Npgsql pool per test; the default `max_connections = 100` ran out (`53300`). The fixture starts PostgreSQL with `max_connections=500` and clears all pools before creating the next database.

---

## 7. API outline

Contract is published as OpenAPI (`/swagger/v1/swagger.json`, shown by Swagger UI at `/swagger`, in Development; the framework's `/openapi/v1.json` is also mapped there but does not carry the error schemas); errors use RFC 7807 `ProblemDetails`. All business endpoints use the `/v1` URL prefix from the start; infrastructure health probes remain unversioned at `/health/*`.

| Method & path | Purpose | Success | Notable errors |
|---|---|---|---|
| `POST /v1/appointments` | Book an appointment. Optional header `Idempotency-Key`. | `201` + `Location` | `400` invalid input / `start_out_of_range` (on or after `2100-01-01T00:00:00Z`) / past time / off 15m grid / outside opening hours (also a date the dealership is closed because of a clock change) / `vehicle.customer_id != customerId` / inactive dealership (checked in this order, first failure wins), `404` unknown dealership/customer/vehicle/service type, `409` `no_resources_available` or `booking_contention` (3 lost races), both **with** `suggestedSlots`, or `vehicle_already_booked` (**no** `suggestedSlots`; also possible for a slot that availability listed, A9), `422` idempotency key reused with different body |
| `GET /v1/availability?dealershipId&serviceTypeId&date` | List free start times for a dealership-local date (`YYYY-MM-DD`). Never lists a start that booking would refuse as `start_out_of_range` (on or after `2100-01-01T00:00:00Z`): such dates return `slots: []`. | `200` | `400` invalid, missing or repeated query parameter / date format, `404` unknown dealership/service type |
| `GET /v1/appointments/{id}` | Fetch one appointment. | `200` | `404` |
| `DELETE /v1/appointments/{id}` | Cancel an upcoming appointment (`204` if already cancelled). | `204` | `404` unknown appointment, `409` already started or in the past |
| `GET /v1/dealerships` | Read-only lookup of dealerships for Swagger/test harness. | `200` | `400` `limit` outside 1..100, malformed `cursor`, repeated `limit`/`cursor`/`isActive`, `isActive` not a boolean |
| `GET /v1/service-types` | Read-only lookup of service types for Swagger/test harness. | `200` | — (no parameters) |
| `GET /v1/customers/{customerId}/vehicles` | Read-only lookup of a customer's vehicles for Swagger/test harness. | `200` | `404` unknown customer |
| `GET /health/live`, `GET /health/ready` | Liveness / readiness (ready checks PostgreSQL). | `200` | `503` |

**Errors (spec 010):** every error **produced inside the ASP.NET Core pipeline, for a client that accepts JSON,** is `application/problem+json` with a stable `code` and a `traceId`: business errors keep their own codes (`no_resources_available`, `idempotency_key_reused`, ...); model-binding failures are `400 validation_failed` with an `errors` object (keys are only the camelCase names of the endpoint's own properties/parameters, or `body` for the body as a whole; one plain sentence per key; nothing the client sent is echoed); unknown route, wrong method and wrong media type are `404 not_found`, `405 method_not_allowed`, `415 unsupported_media_type`; the client's own faults inside the pipeline keep their status (`413 payload_too_large` above 64 KB, `408 request_timeout`, `400 bad_request`) and are logged at Information; an unexpected exception is `500 internal_error` with no exception text (logged at Error with the same trace id); a database that cannot be used right now (server down or starting, connection failure including a host name that does not resolve, `53300`, connection pool or command timeout) is `503 service_unavailable` with `Retry-After` (logged at Error; which errors count is decided in Infrastructure, behind `IStoreOutageDetector`). `startUtc` is ISO 8601 with `Z` or `±hh:mm` only. **Outside this contract:** Kestrel-level rejections before the pipeline (non-ASCII header values, `414`, `431`, malformed HTTP: empty body), errors after the response has started, `/health/ready` `503` (plain text), and a response with no body of its own (unknown route `404`, wrong method `405`) for a client whose `Accept` excludes JSON.

**Swagger & manual testability:** Development startup runs an idempotent seeder with deterministic, documented UUIDs (dealerships, skills, technicians, bays, service types, customers, vehicles) alongside the minimal read-only lookup endpoints above and a pre-populated request file (`src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http`), so evaluators can run end-to-end flows directly in Swagger UI without querying the database.

Example `POST /v1/appointments` request:

```http
POST /v1/appointments
Idempotency-Key: 7c9e6679-7425-40de-944b-e07fc1f90ae7
Content-Type: application/json

{
  "dealershipId": "11111111-1111-1111-1111-111111111111",
  "customerId": "22222222-2222-2222-2222-222222222222",
  "vehicleId": "33333333-3333-3333-3333-333333333333",
  "serviceTypeId": "44444444-4444-4444-4444-444444444444",
  "startUtc": "2027-01-12T02:00:00Z"
}
```

Example `GET /v1/availability` response (`200 OK`):

```json
{
  "dealershipId": "11111111-1111-1111-1111-111111111111",
  "serviceTypeId": "44444444-4444-4444-4444-444444444444",
  "date": "2027-01-12",
  "timeZone": "Asia/Ho_Chi_Minh",
  "durationMinutes": 30,
  "slots": [
    { "startUtc": "2027-01-12T01:00:00Z", "endUtc": "2027-01-12T01:30:00Z" },
    { "startUtc": "2027-01-12T01:15:00Z", "endUtc": "2027-01-12T01:45:00Z" }
  ]
}
```

Example `409 Conflict` `ProblemDetails` response:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "No qualified technician and matching bay are both free for the whole service duration.",
  "traceId": "00-4657151be5b695f13e22354fc5d08829-79d1b461a6e697ca-02",
  "code": "no_resources_available",
  "suggestedSlots": [
    { "startUtc": "2027-01-12T02:15:00Z", "endUtc": "2027-01-12T02:45:00Z" },
    { "startUtc": "2027-01-12T03:00:00Z", "endUtc": "2027-01-12T03:30:00Z" }
  ]
}
```

---

## 8. Technology choices and justification

| Concern | Choice | Why |
|---|---|---|
| Language / runtime | **C# on .NET 10 (LTS)** | Team-relevant stack, strong typing, mature ecosystem; SDK already available. |
| Web framework | ASP.NET Core Web API | Built-in DI, validation, health checks, OpenTelemetry integration. |
| Database | **PostgreSQL** | Range types (`tstzrange`) and exclusion constraints give database-level overlap protection (§6); open source, easy to run in Docker. |
| ORM / access | EF Core + Npgsql | Productivity and migrations; raw SQL migration for exclusion constraints and composite FKs. |
| Validation | DataAnnotations + explicit checks in controllers/handlers (FluentValidation was considered and **not** added: see §3.2 and §12) | A handful of rules did not justify a new package; the business rules live in the Application handlers and Domain, the controllers only bind and map errors. |
| Logging | Built-in .NET JSON console logger (JSON to stdout) | Structured logs with `TraceId`/`SpanId` scopes and no extra dependency; container log collector ships to store. (Serilog was the first choice; see spec 006.) |
| Tracing / metrics | OpenTelemetry (OTLP) | Vendor-neutral; works with Jaeger/Prometheus/Grafana or any APM. |
| Testing | xUnit, Shouldly, `WebApplicationFactory`, **Testcontainers (PostgreSQL)** | Integration tests run against a real PostgreSQL, essential because the key concurrency guarantee lives in the DB. |
| Packaging | Multi-stage `Dockerfile` (non-root) + Docker Compose | `docker compose --profile app up -d --build --wait` runs API + PostgreSQL on the loopback address; without the profile, `up` starts PostgreSQL only. The profile also runs `grafana/otel-lgtm` (collector, Prometheus, Tempo, Grafana; for development and demos only) on the loopback address. |
| CI | GitHub Actions (`.github/workflows/ci.yml`) | Restore, build with warnings as errors, tests without Docker, then tests on a real PostgreSQL, on every push and pull request. Rehearsed in a Linux container; see §12 for whether it has run on GitHub. |
| API docs | OpenAPI + Swagger UI | Doubles as the stub client / interactive contract. |

Deliberately **not** used: microservices, message broker, CQRS/event sourcing, mediator/mapper libraries — the problem does not justify their cost.

---

## 9. Observability

| Signal | Approach |
|---|---|
| **Logs** | Built-in .NET JSON console logger (not Serilog), structured JSON to `stdout` (collected by the container runtime / log collector). ASP.NET Core writes two hosting lines per request (request starting, request finished). The controllers add domain events with the ids in the line: `BookingConfirmed` (dealership, appointment, technician, bay), `BookingRejected` (code, dealership, start), `BookingReplayed` (appointment, dealership: a repeat of an `Idempotency-Key` request, logged instead of a second `BookingConfirmed`), `AppointmentCancelled` (appointment, dealership), `CancelRejected` (appointment, code; the dealership is unknown for an unknown appointment), and, at **Error**, `UnhandledException` (method, path, trace id, the exception; the client only gets the generic `500`). Scopes are on, so each line carries `TraceId` and `SpanId`. `BookingRetried` is **not** a log line: it is a span event (see Traces). At startup `StoreSelected` names the store (PostgreSQL host and database, or in-memory). A database that cannot be used is `StoreUnavailable` (Error). Lost races are not errors: EF Core's failed-command and failed-save messages are lowered to Debug for booking-attempt contexts only. A booking attempt that the database gave up on (`lock_timeout` or deadlock) is `BookingLockContention` (**Warning**: reason and SQLSTATE, no exception text, one line per attempt), because there the database itself was the bottleneck. An `Idempotency-Key` header sent twice is refused by the handler like any other invalid key, so it is logged as `BookingRejected` and counted as `invalid`. No personal data (no names, emails, VINs) in logs, on exception paths too: `Include Error Detail` is forced off on the connection string, because PostgreSQL's error detail can quote row values. |
| **Traces** | OpenTelemetry instrumentation for **ASP.NET Core** (request spans), the **Npgsql** `ActivitySource` (database spans, added by source name; no extra package), and the custom source `Keyloop.Scheduler` with one span `booking.attempt` per booking transaction attempt (tags `attempt`, and `constraint` when that attempt lost a race; the span event `BookingRetried` when it will be retried). There is no `HttpClient` instrumentation (the service makes no outgoing HTTP calls) and no EF Core instrumentation. Exporter chosen by `Telemetry:Exporter`: `otlp`, `console` or `none` (default: `console` in Development only, otherwise `none`, so production stdout stays clean JSON). |
| **Metrics** | `booking_attempts_total{result=confirmed\|replayed\|conflict\|invalid\|error\|cancelled}` (one per request that reached the booking handler; `replayed` = same `Idempotency-Key` answered again, `error` = unexpected exception, `cancelled` = the caller went away), `booking_conflicts_total{constraint}` (only **races lost in the store**, labelled with the constraint, `deadlock` or `lock_timeout`; a business `409` with no free resource is `booking_attempts_total{result=conflict}`, not counted here), `booking_retries_total`, `booking_duration_seconds` (histogram, handler time only: a `400` produced by model binding never reaches the handler and is not counted), `availability_duration_seconds` (histogram), with bucket advice `0.005 … 5` seconds so p95 works; plus runtime and HTTP server metrics. |
| **Health** | `/health/live` (process only), `/health/ready` (dependencies; with PostgreSQL it checks the database can be reached). Probes are plain HTTP and are exempt from the HTTPS redirect. |
| **Dashboard** | Docker demo stack only: a provisioned Grafana dashboard (`observability/grafana/`) over the metrics and traces above. Its thresholds are starting suggestions, not measurements, and no alert rule is defined. |
| **Suggested alerts** | Conflict rate spike (resource shortage or a client bug), p95 booking latency, readiness failures, 5xx rate. |

Conflicts are **expected business outcomes**, so they are logged at `Information`, not `Error`, and counted separately from 5xx failures. The one Warning is the lock contention line above.

---

## 10. Non-functional considerations

| Quality | Design response |
|---|---|
| **Scalability** | API is stateless → scale horizontally behind a load balancer. Contention is per technician/bay/vehicle, not global, so unrelated bookings do not block each other. Realistic sizing: 1,000 dealerships × ~50 bookings/day ≈ 50k/day, under 1 write/second on average — a single PostgreSQL instance is ample; correctness matters more than raw throughput. **Connections:** every instance keeps its own Npgsql pool (`Maximum Pool Size`, default 100) and PostgreSQL's default `max_connections` is 100, of which 3 are reserved for superusers. Keep `instances × Maximum Pool Size` at or below `max_connections − superuser_reserved_connections`, leaving room for migrations and tools (for example 3 instances with `Maximum Pool Size=30`), and set it in the connection string. A request that cannot get a connection (pool wait timed out, or `53300`) is answered `503` with `Retry-After` (spec 010). Growth path: partition `appointments` by `dealership_id` or month, add a read replica for availability queries, short-TTL cache for availability. |
| **Performance** | Availability is five small reads per request (dealership; service type; qualified technicians; matching bays; the dealership's `Confirmed` appointments for the day) plus an in-memory linear scan (§5.2). Booking is one short transaction. Partial GiST indexes serve overlap checks via `tstzrange &&`. *Measured once by the AI agent on one development machine, not by a test or a load test:* the day query took under a millisecond at 19,000 rows (§6.3, finding 003-2), and 40 parallel requests for one slot finished in about 0.25 s with the expected number of `201`. |
| **Reliability** | Correctness enforced in the database, so crashes or retries cannot create double bookings. Scoped idempotency with claim-first ordering makes client retries safe. Bounded retry (3 attempts) with `ROLLBACK` + `ChangeTracker.Clear()` on `23P01`/`40P01`/`55P03`. No booking attempt holds a connection while asking for a second one (finding P-1), so a small pool slows requests down instead of failing them all. |
| **Maintainability** | Business rules in a framework-free Domain layer; small, focused classes; strategy interface for technician selection (open for new policies); ADRs record decisions (`docs/adr/`); CI runs build + tests. |
| **Security** *(v1 scope)* | Parameterised queries via EF Core, input validation, no PII in logs. AuthN/AuthZ and per-dealership tenant isolation are future work (A8). |
| **Data integrity** | Composite foreign keys for dealership/customer ownership, `NOT NULL`, `CHECK (end_utc > start_utc)`, `CHECK` on `bay_type` and `status`, three GiST exclusion constraints, unique VIN, `expires_at` TTL on idempotency keys. |

---

## 11. Testing strategy

| Level | What is covered | Tooling |
|---|---|---|
| **Unit (Domain)** | `TimeSlot` overlap (partial, contained, adjacent, identical), entity invariants, availability calculator, technician selection strategy. Test-first is the project rule for domain logic (`.claude/rules/testing.md`). | `Domain.Tests`: xUnit, Shouldly, no DB |
| **Unit (Application)** | Booking rules and their precedence (grid, past, opening hours, ownership), dealership-local day and daylight-saving conversion, skill and bay-type filtering, idempotency, retry after a lost race, cancel. | `Api.Tests/Application` and `/Infrastructure`: fake `IClock`, in-memory store, no DB |
| **Integration (DB)** | Exclusion constraints reject overlapping inserts; **N parallel booking requests for one slot → exactly one `201`, others `409`**; retry (`ROLLBACK` + `ChangeTracker.Clear()`) picks another technician when one is lost to a race; concurrent identical `Idempotency-Key` requests serialize cleanly and replay `201`; composite FKs block cross-dealership/customer links; cancel frees the slot. | Testcontainers + real PostgreSQL |
| **API** | Status codes and `ProblemDetails` (`400` grid/hours/past/vehicle-owner mismatch, `404`, `409` with `suggestedSlots`, `409` cancelling past appointment, `204` idempotent cancel, `422` idempotency payload mismatch); `GET /v1/availability` past-slot filtering and local-day boundaries; lookup endpoints. | `WebApplicationFactory` |
| **CI** | All of the above on every push and pull request. | GitHub Actions (`.github/workflows/ci.yml`) |

---

## 12. Build status

| Item | Status |
|---|---|
| High-Level Design (`docs/HLD.md`) | Design complete (v1.0) |
| Domain model & unit tests | Done (specs 003, 008, 001 rules, 011): entities, `TimeSlot`, `AvailabilityCalculator`, technician selection strategy (load, then fewest skills, then id) |
| Specialists kept free (spec 011) | Done on the in-memory store: one General-only technician per dealership added to the seed (8 technicians, 14 skill rows), `TechnicianCandidate.SkillCount`, `SpecialistLastTechnicianSelectionStrategy`; QA-M3 scenario, the pinned count-first limit (second Oil Change of the day goes to the specialist, a later Brake gets `409`) and parallel capacity covered by API tests; user decision: keep count first; it protects Brake against **one** concurrent General job per slot only (a second simultaneous Oil Change takes An, the lowest-id idle specialist). The PostgreSQL candidate query returns the same `SkillCount` (subquery on `technician_skills`) and was run against PostgreSQL 17 (`PostgresBookingSessionTests`). `DatabaseInitializer` now inserts seed rows **per id**, so a volume seeded before spec 011 receives the two General-only technicians on the next Development start and a second start changes nothing (finding 001-10, `DatabaseInitializerTests`; a seeded row that was deleted on purpose comes back, it is demo data) |
| Audit fixes for 001 / 003 (in-memory) | `Dealership` rejects an unknown IANA time zone at construction (`Dealership.CreateNew` takes the creation time as a parameter, no `UtcNow` in the Domain); `DealershipCalendar.OpeningWindow` returns `null` when a clock change makes the opening hours empty or backwards, so that date is closed (availability `200 []`, booking `400 outside_opening_hours`) instead of a `500`; validation order, resource filters of the in-memory session, DST days (London 2027-03-28 and 2027-10-31, Kathmandu) and "listed start ⇔ booking succeeds" are pinned by tests. Documented, not changed: availability ignores the vehicle (A9), bounded retry limit (§5.1 step 7), several availability queries and a linear scan (§5.2), opening time inside a repeated fall-back hour uses the second occurrence |
| Persistence, migrations & exclusion constraints | **Executed against PostgreSQL 17** (spec 002): EF Core + Npgsql, hand-written SQL migrations (`__EFMigrationsHistory` holds both), three exclusion constraints, composite FKs; `PostgresSchemaTests` hits the constraints with plain SQL, the API tests run the whole stack on it. What running it changed: row locks before the insert, conflict translation for every statement and a lock timeout (§6.3) |
| Booking, availability, cancellation & lookup API (`/v1`) | Booking (`POST`/`GET /v1/appointments`), availability and the three lookups done; cancellation (`DELETE`) done; both stores are exercised by tests, and the PostgreSQL path also ran against a real server through the API (book, replay, cancel, 40 parallel requests for one slot, §6.3) |
| Concurrency & idempotency integration tests | Done on both stores. PostgreSQL (`Category=Docker`, Testcontainers): 16 parallel requests for the only lift bay → exactly one `201`; for two General bays → exactly two, on different technicians and bays, with no deadlock victim (about 2 s, timed by the agent, not asserted); staggered overlapping requests never double-book (checked by SQL); 8 parallel duplicates of one key book once; deadlock and lock-timeout between two sessions become retryable conflicts. The first real run failed two of these for infrastructure reasons (pool exhaustion) and revealed the deadlock behaviour of §6.3 |
| Observability (JSON logs, OpenTelemetry, health checks) | Done (spec 006): JSON logs, `booking_*` metrics (with bucket advice) and `booking.attempt` spans, exporter default `console` in Development only, `/health/live` + `/health/ready` (exempt from the HTTPS redirect); `/health/ready` runs a real `SELECT 1` through `IDatabaseProbe` (PostgreSQL knowledge lives in Infrastructure) with a 3 s limit: tested against a stopped container, a **paused** container and a non-routable address (503 in about 3 s); checked by the agent in a manual run: the live API answered `503` in 3.04 s with its database paused and `200` again after unpausing, `/health/live` stayed `200`. Npgsql database spans are on (`AddSource("Npgsql")`): seen by the agent in the console exporter output of the Docker stack (parameterised SQL, no parameter values); no automated test asserts them. EF Core is not instrumented. A lock timeout or deadlock leaves one `BookingLockContention` Warning, and personal data is kept out of exception logs (both tested on PostgreSQL, findings R-2 and 006-L5). OTLP export to the collector in `grafana/otel-lgtm` was checked by the agent in a manual run of the Docker stack (metrics in Prometheus, traces in Tempo, the dashboard in a browser); no automated test. **Not run:** a production collector or backend |
| Consistent errors (spec 010) | Done on the in-memory store: `problem+json` with `code` + `traceId` for validation, 404/405/415, client faults in the pipeline (413 above 64 KB, 408, undecodable charset → 400) and unhandled exceptions; `errors` keys never built from client text; strict `startUtc` parsing; OpenAPI declares every error as `problem+json` with its real schema. Validation uses DataAnnotations + manual checks, not FluentValidation (deliberate: no new package); the repeated-query-parameter `400` covers `/v1/availability` and `/v1/dealerships` (the other lookups have no query parameters). `GET /v1/customers/{unknown}/vehicles` is `404 customer_not_found`, `/v1/dealerships` rejects a bad `limit`/`cursor` with `400`, availability never lists a start past the booking bound (2100-01-01Z). Idempotency fixes after review (spec 005): recheck also before `no_resources_available`, `BookingReplayed` log, 24 h boundary pinned. On PostgreSQL, the expiry purge (exactly 24 h is expired, one second earlier still `422`), "`409` after the claim leaves zero key rows and the same key then books", replay from `jsonb`, and a duplicate that blocks on the first and replays its stored answer are tested (`PostgresBookingApiTests`, `PostgresSessionLockingTests`); no periodic cleanup job exists |
| Running it | The default launch profiles (`http`, `https`) and `scripts/build-test-run.ps1` use PostgreSQL from `docker compose` (port bound to `127.0.0.1`); `http-inmemory` / `-InMemory` run without Docker. Concurrent first starts are serialised with an advisory lock. The script stops before building if port 5251 is already in use |
| Packaging (`Dockerfile`, compose profile `app`) | Done, checked by the agent in a manual run on Docker Desktop: image builds, runs as non-root, reports ready, seeds the demo data and books. No automated test; CI does not build the image |
| CI (`.github/workflows/ci.yml`) | Written and rehearsed locally in `mcr.microsoft.com/dotnet/sdk:10.0` (Ubuntu 24.04) on a copy of the sources with LF line endings: build with 0 warnings, then the tests without Docker and the `Category=Docker` tests, all green. First run on GitHub: [passed](https://github.com/PhatNHDev03/Unified-Service-Scheduler-Demo/actions/runs/51094795974) (2026-12-22, commit `77509c1`) |
| Documentation & walkthrough | Done: `README.md` (build, run, test, cURL walkthrough), `docs/ai-notes.md`, ADRs in `docs/adr/`, request file `src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http` (the agent ran every request against the Docker stack). The demo UI has its own row |
| Demo UI (spec 012) | Built: React + Vite in `src/frontend`, served from the API's `wwwroot` when `Demo:Ui` is on; the Docker image builds it in a Node stage. API tests cover serving it and that unknown routes stay `404` problem+json; Vitest covers the helpers and the API client. Screens were driven by the agent in a browser against the Docker stack (no automated browser test) |

**Conventions in the code that this document follows:** error `code` values in `ProblemDetails` are lower snake case (`no_resources_available`, `vehicle_already_booked`, `appointment_already_started`, `idempotency_key_reused`, ...), not upper case. Both stores are tested: the in-memory store by the tests that need no Docker (`Category!=Docker`) and PostgreSQL 17 by the `Category=Docker` tests and by a manual run of the API on `docker compose` (§6.3). Statements about PostgreSQL behaviour in this document were checked on a real server unless §6.3 or this table says they were not (OTLP export to a production backend, a production-size data set: the largest measured was 20,000 appointments).

---

## 13. Risks, trade-offs and future work

| Item | Notes |
|---|---|
| Postgres-specific guarantee | Documented trade-off (§6.1). Fallback: `SERIALIZABLE` + retry. |
| Advisory availability | A slot may vanish between "shown" and "booked"; the `409` response includes `suggestedSlots` to soften this (not `vehicle_already_booked`, A9). |
| Simplified resource model | A1/A4 ignore multi-tech jobs, shifts, and leave; A2 assumes a global service catalog; A3 disallows overnight windows. |
| Time zones | Storage is UTC; opening hours use one dealership IANA zone; DST edge cases are tested explicitly around local-to-UTC conversion (availability and booking on 2027-03-28 and 2027-10-31 in London, hours inside the spring-forward gap, a quarter-hour zone). An unknown time zone is refused when the `Dealership` is built. |

**Future work:** authN/Z and tenant isolation; per-dealership service overrides; technician shifts and leave; multi-resource services; buffer time between jobs; notifications via the **transactional outbox** pattern; availability cache; partitioning and read replicas; rescheduling as an atomic cancel-and-rebook. Parked ideas (booking lifecycle and payments, real-time availability) are kept out of this document in `docs/future-plan.md` and are **not** part of v1.

---

## 14. How GenAI was used in the design phase

**Tools:** Claude Code (Anthropic) as the main collaborator, not an author of record. The v1.0 revision of this document, and a throwaway executable mock of it (not part of this repository), were produced with a second AI tool; Claude Code then reviewed both against the text (a cross-AI check). The wider AI narrative, including implementation and verification, is in `docs/ai-notes.md`.

**Process**
1. **Requirement analysis.** Provided the assessment brief and asked the assistant to enumerate use cases, ambiguities, and risks, and to separate core requirements from out-of-scope complexity so the architecture stays focused and deliverable. Outcome: scope narrowed to a modular monolith with PostgreSQL exclusion constraints, explicitly excluding microservices and message brokers.
2. **Option exploration.** Explored ways to prevent double-booking; compared application-level checks, unique indexes, `SELECT ... FOR UPDATE`, `SERIALIZABLE`, advisory locks, and PostgreSQL exclusion constraints (§6.1).
3. **Concept clarification.** Distinguished *overlap prevention* (two different requests contending for the same resource) from *idempotency* (one request retried by a client); this is why §6 separates exclusion constraints from `Idempotency-Key` handling.
4. **Drafting and critical review.** Used the assistant to produce the initial design draft and diagrams, then reviewed them across layers, SQL indexes, concurrency races, timezone boundaries, and API contracts.

**Verification and ownership**
- The core guarantee is backed by automated tests, not prose (the parallel booking tests in §11 exercise §6). Not everything is: performance figures, query plans and log-line counts come from one-off runs by the AI agent and are marked so (§6.3, §10, §12).
- Assumptions in §2 are explicit; rejected options are recorded with their reason (§6.1, `docs/adr/`).
- The design was not right on paper: the first run against a real PostgreSQL changed it (§6.3).

**Corrections made to AI drafts at design time**

| AI suggestion | What was wrong / changed | How it was caught |
|---|---|---|
| `APP --> INF` arrow and `API -.-> OBS` stdout arrow in §3.1 diagram | Violated Clean Architecture Dependency Inversion (`Infrastructure` must depend on `Application/Domain`, not vice versa) and omitted the container/log collector hop between `stdout` and the observability stack. | Cross-checked §3.1 Mermaid arrows against §3.2 layering rules and logging pipeline mechanics. |
| Pre-transaction `Idempotency-Key` lookup with post-insert storage in §5.1 | Left a race window where two concurrent identical requests both missed the lookup, could pick different technicians/bays, and double-book before the unique constraint caught the key. Changed to claim/insert `(customer_id, key)` *first* inside the transaction, check `request_hash`, restrict caching to `201`, and add `expires_at` TTL. (That draft handled a duplicate by catching `23505`; spec 005 later replaced it with `ON CONFLICT DO NOTHING`, so the error is no longer raised.) | Traced two concurrent `POST /v1/appointments` requests with the same `Idempotency-Key` when two technicians are free. |
| Scalar overlap predicate (`start < end AND end > start`) paired with `tstzrange` GiST exclusion index | PostgreSQL cannot match scalar `start_utc`/`end_utc` comparisons against an expression GiST partial index on `tstzrange(start_utc, end_utc, '[)')`. Aligned the SQL candidate query to `tstzrange(...) && tstzrange(...) AND status = 'Confirmed'` and made the availability B-tree index partial. | Reviewed §4 index strategy against §5.1 query predicates and §6 exclusion constraint DDL. |
| Retry loop on `23P01`/`40P01` without explicit transaction reset or early exit | Reusing an aborted PostgreSQL transaction fails and EF Core's `ChangeTracker` retains failed entities; also wasted retries when zero candidates remained. Added `ROLLBACK`, `ChangeTracker.Clear()`, fresh transaction per attempt, and early break on `ex_vehicle_no_overlap` or empty candidates. | Walked through Npgsql/EF Core failure behavior under `23P01` during a multi-attempt retry. |
| Unspecified "that day" timezone handling, missing past-slot filter, and missing cross-entity ownership constraints | Left `GET /v1/availability?date` and daily technician load ambiguous between UTC and dealership-local time, allowed advertising past slots on today's date, and relied only on separate FKs without enforcing `technician/bay.dealership_id == appointment.dealership_id` or `vehicle.customer_id == appointment.customer_id`. Standardized IANA local-day conversion, past-slot filtering, combined candidate+count queries, and composite FKs. | Audited §4 and §5 edge cases against DST/timezones, same-day queries, and multi-dealership data integrity. |
