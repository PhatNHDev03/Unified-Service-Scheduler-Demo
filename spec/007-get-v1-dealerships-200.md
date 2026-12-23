# 007 — Lookup Dealerships: `GET /v1/dealerships` (HTTP `200 OK` Only — Big Tech Best Practices)

- **Status:** done (the endpoint `GET /v1/dealerships` is built; `GetDealershipsContractTests` and the in-memory repository tests pass, 27 tests; the body below is the original plan and was not rewritten)
- **Priority:** Should (Phase 1 Read-Only Catalog Lookup)
- **HLD reference:** `docs/HLD.md` (§3, §4, §7)
- **Brief requirement:** Supports Scenario A Core Requirement 1 (*"Allow a user to request a service appointment for a specific vehicle, service type, and dealership at a desired time"* — `Keyloop Coding Challange.pdf`, Page 1) and Part 2 Backend (*"Expose a RESTful API... simple test harness, cURL examples, or a basic API contract (e.g., OpenAPI spec)"* — Page 3)

> [!IMPORTANT]
> **Strict Document Scope:** This specification and implementation plan covers **exclusively** the `GET /v1/dealerships` endpoint and **exclusively** its successful HTTP `200 OK` response path within **Scenario A: The Unified Service Scheduler**, applying **`unslop`** (zero redundant wrappers, pass-through layers, or unused columns) and **`prove-it-works`** (every contract guarantee maps 1-to-1 to an executable automated assertion). All `4xx`/`5xx` error status codes and all other endpoints are strictly out of scope of this document.

> [!NOTE]
> **Update with spec 010 (audit 010-7, QA-L4):** the "`4xx` specification" this document defers to is spec 010. For this endpoint it decided: `limit` outside `1..100` → `400 validation_failed` with `errors.limit` (`"limit must be between 1 and 100."`); a `cursor` that is not a Base64Url-encoded 16-byte id → `400` with `errors.cursor` (`"cursor is not valid; send the nextCursor of a previous page."`); a blank `cursor=` still means "first page"; a repeated `limit`, `cursor` or `isActive` → `400` (`"<name> must be given only once."`); `limit=abc` / `isActive=maybe` → `400` from model binding. Nothing the client sent is echoed. Before this, `limit` was clamped and a bad `cursor` silently returned page 1 (a paging client could loop forever). The query handler still clamps as a second line of defence; the API never lets an out-of-range value reach it. The controller no longer carries `[Produces("application/json")]` (it forced validation errors to `application/json`). Tests: `LookupValidationContractTests`. The valid-input behaviour below is unchanged.

---

## 0. Technical Keyword Glossary

| Technical Keyword | Concise Explanation & Rationale in `GET /v1/dealerships` |
|---|---|
| **`AuditableEntity<TId>` vs `Public DTO Projection (OWASP API3)`** | In the `Domain`/DB layer, `AuditableEntity<Guid>` tracks all 4 audit properties (`CreatedAtUtc`, `UpdatedAtUtc`, `CreatedBy`, `UpdatedBy`) for internal compliance. At the `Api` boundary, `DealershipResponse` projects only customer-relevant fields (`createdAtUtc`, `updatedAtUtc`) and **intentionally strips `createdBy` / `updatedBy`** per **OWASP API3 (Broken Object Property Level Authorization / Excessive Data Exposure)** so internal staff identifiers/emails are never leaked on a public endpoint. |
| **`Collection Envelope ({ items, nextCursor, hasMore })` vs `Double-Status Envelope Anti-pattern ({ status, message, data })`** | Following Google (AIP-158), Stripe, and Microsoft REST API Guidelines, collection responses wrap items in `{ items, nextCursor, hasMore }` so pagination metadata can evolve without breaking changes (unlike a bare top-level array `[...]`). Conversely, we **never** wrap responses in `{ status: 200, message: "OK", data: ... }`, which duplicates HTTP protocol status codes, risks HTTP `200` + `"status": 500` split-brain observability blindness at API Gateways (Nginx/Envoy/ALB), adds double-nesting (`res.data.data.items`), and conflicts with RFC 7807 `ProblemDetails`. |
| **`ISO 8601 Local Wall-Clock Time ("HH:mm")`** | Reduced-precision 24-hour ISO 8601 local wall-clock time string (e.g., `"08:00"`, `"17:30"`), paired with an explicit IANA `timeZone` (`"Asia/Ho_Chi_Minh"`, `"Europe/London"`). Adopted by Google Places, Square, and Shopify for recurring store opening hours because it matches minute/15-minute domain precision and prevents frontend clients from misinterpreting local hours as fixed UTC timestamps across DST transitions. |
| **`UUIDv7 (RFC 9562 / Guid.CreateVersion7(timestampUtc))` & `RFC Big-Endian Byte Ordering (TryWriteBytes(..., bigEndian: true))`** | `UUIDv7` (built into `.NET 10` via `Guid.CreateVersion7(DateTimeOffset timestamp)`) embeds a 48-bit Unix millisecond timestamp in the most significant bits followed by random bits: preventing sequential ID enumeration (`id + 1`) while sorting monotonically on PostgreSQL B-tree indexes. Because `.NET`'s default `Guid.CompareTo` uses Windows mixed-endian signed integer comparison whereas PostgreSQL `uuid` compares 16 unsigned bytes in **RFC Big-Endian** order, `RfcUuidComparer` uses `TryWriteBytes(span, bigEndian: true, out _)` + `SequenceCompareTo` so in-memory sorting matches PostgreSQL byte-for-byte. |
| **`Keyset / Seek Cursor Pagination (WHERE id > @afterId)` vs `OFFSET Pagination` vs `Snowflake ID`** | `OFFSET N` forces the database to scan and discard `N` rows (`O(N)`), degrading on deep pages and drifting when concurrent rows are inserted. **Keyset / Seek Pagination** jumps directly on the B-tree index (`WHERE id > @afterId ORDER BY id ASC LIMIT @take`) in **`O(log N)`** time. Because `UUIDv7` is already k-sortable on the primary key `id`, we achieve `O(log N)` keyset pagination **without an extra `BIGSERIAL` column** and **without `Snowflake ID` worker-coordination complexity**. |
| **`Opaque Base64Url Cursor` & `Limit + 1 Lookahead Pattern`** | **Opaque Base64Url Cursor:** 2-way encodes the 16 big-endian bytes of the last item's UUID into a 22-character paddingless Base64Url token so clients treat cursors as opaque tokens. **`Limit + 1` Lookahead:** When a client requests `limit` items, the repository fetches `limit + 1` rows; returning `> limit` rows proves `hasMore = true` (slicing back to `limit` items) **without executing a second `SELECT COUNT(*)` query**. |
| **`Lightweight CQS` & `Test Isolation`** | **Lightweight CQS:** Strictly separates the Read path (`IQueryHandler` depending solely on Read Repositories, never touching `IUnitOfWork`) from the Write path with **0 third-party NuGet packages** in `Domain` and `Application` (no `MediatR`). **Test Isolation:** `SchedulerApiFactory` provisions an isolated `InMemorySchedulerStore` (`includeSampleAppointments: false` or custom `IEnumerable<Dealership>`) per test scenario so Swagger demo data never couples to automated tests. |

---

## 1. Goal and Scope

### 1.1. Goal
Deliver a production-grade **read-only dealership catalog lookup** via `GET /v1/dealerships` returning HTTP `200 OK`:
- Uses a **Collection Envelope** (`{ items, nextCursor, hasMore }`) with **Keyset / Seek Cursor Pagination** (`limit`, `cursor`) and active-state filtering (`isActive`).
- Models `Dealership : AuditableEntity<Guid>` in `Domain` using `UUIDv7` + RFC Big-Endian byte ordering, while projecting to `DealershipResponse` in strict compliance with **OWASP API3** (hiding `CreatedBy`/`UpdatedBy`).
- Enables the `.http` / cURL test harness, OpenAPI spec (`/openapi/v1.json` + Swagger UI `/swagger`), and automated test suites to look up dealership identifiers (`id`), names (`name`), physical addresses (`address`), IANA time zones (`timeZone`), and local operating hours (`openTime`, `closeTime`) for Scenario A appointment booking.

### 1.2. Direct Traceability to the Source-of-Truth PDF (`Keyloop Coding Challange.pdf` — 4 Pages Total)
To maintain 100% specification integrity, below is the exact boundary between what **is stated in the PDF** and what **is not stated in the PDF**:

1. **Existence of the `dealership` domain concept in `Scenario A`:**
   - **PDF Page 1** (*`Scenario A: The Unified Service Scheduler` → `Core Requirements` → `1. Resource Constrained Booking`*):
     > *"Allow a user to request a service appointment for a specific vehicle, service type, and dealership at a desired time."*
   - *(Full-PDF cross-check note: The remainder of `Scenario A` on **PDF Page 2** — items `2. Real-Time Availability Check` and `3. Confirmed Appointment Record` — specifies no additional properties or endpoints for `dealership`. Other occurrences of the word "dealership" on **PDF Page 2** belong to `Scenario B`, `Scenario C`, and `Scenario D`, which are separate scenarios outside scope per **PDF Page 1** — "Please select one of the following four scenarios to design and build" — and **PDF Page 3** — "Your work should be based on the single scenario you chose".)*
2. **Existence of `GET /v1/dealerships`, query parameters, and HTTP `200` JSON schema:**
   - **Not specified in PDF (`PDF does not state / unspecified`).** The PDF defines no URI path `/v1/dealerships`, no HTTP method, no query parameters (`limit`, `cursor`, `isActive`), no `{ items, nextCursor, hasMore }` envelope, and none of the 9 `DealershipResponse` fields.
   - **PDF Page 3** (*`Part 2: Service Implementation (Your Choice)` → `If you choose Backend`*) specifies only the high-level architectural requirement:
     > *"Expose a RESTful API and use a persistent database. Mock or stub the client-side layer with a simple test harness, cURL examples, or a basic API contract (e.g., OpenAPI spec)."*
   - *(Persistence staging transparency: **PDF Page 3** requires the full Backend solution to use a `"persistent database"`. Implementing `IDealershipRepository` against the **In-Memory Mock Store** in Phase 1 before swapping in PostgreSQL in Phase 2 is a **project phased-delivery design assumption**, not a PDF rule.)*
3. **Rule governing ambiguities and missing details in the PDF:**
   - **PDF Page 1** (*`A Note on Ambiguity`*):
     > *"These scenarios are designed to mimic real-world requirements, which can be ambiguous. If a requirement is unclear, please make a reasonable assumption and document it in your System Design Document."*
   - Every API contract element, cursor pagination envelope, `UUIDv7` keyset ordering rule, and `Dealership` attribute in this specification is formally established as a **Design Assumption** under this rule and the quality attributes on **PDF Page 3**.
4. **Related non-functional and testing requirements in the PDF:**
   - **PDF Page 3** (*`Build For the Future`*): *"Whichever layer you choose, your design and implementation should consider scalability, performance, reliability, maintainability, and observability."*
   - **PDF Page 4** (*`Deliverables & Submission` → `2. Working Code`*): *"A suite of tests that validate the core business logic."*

### 1.3. Strict Scope Boundary
- **In Scope:** Exclusively the HTTP `200 OK` happy path of `GET /v1/dealerships` over valid domains of `limit`, `cursor`, and `isActive` across all 4 layers (`Domain` → `Application` → `Infrastructure (In-Memory Mock)` → `Api`), DI registration, OpenAPI `/openapi/v1.json` + Swagger UI `/swagger`, `.http` harness requests, and Unit / Integration / HTTP Contract Tests for `200 OK`.
- **Out of Scope:** All `4xx`/`5xx` error status codes (including `400 Bad Request` validation for malformed `limit`/`cursor` or `401`/`403` Auth responses — handled in a separate `4xx` error specification), `ProblemDetails` / `FluentValidation` / exception middleware, all other endpoints, all write operations (`IUnitOfWork`), and Phase 2 physical PostgreSQL persistence.

---

## 2. API Contract (`GET /v1/dealerships` — HTTP `200`)

> [!IMPORTANT]
> **Specification Source Transparency:** The original PDF (`Keyloop Coding Challange.pdf`, Pages 1–4) **does not specify** `/v1/dealerships`, query parameters (`limit`, `cursor`, `isActive`), the `{ items, nextCursor, hasMore }` envelope, or any `Dealership` fields. Every contract detail below has source status **`Not specified in PDF (unspecified)`** and is locked as a **Big Tech Best Practice Design Assumption per *A Note on Ambiguity* — PDF Page 1**.

### 2.1. Request Specification (Valid Input Domain for `200 OK`)

| Request Element | Applied Value (Design Assumption per Big Tech Best Practice & *A Note on Ambiguity* — PDF Page 1) | Source Status in Original PDF |
|---|---|---|
| **HTTP Method** | `GET` (safe, idempotent read-only catalog lookup) | **Not specified in PDF** (unspecified) |
| **Route / Path** | `/v1/dealerships` (locked URL path versioning `/v1` + plural resource noun `dealerships` — aligns with *"Expose a RESTful API"* on PDF Page 3) | **Not specified in PDF** (unspecified) |
| **Path Parameters** | None | **Not specified in PDF** (unspecified) |
| **Query Param `limit`** | `integer`, `optional`, default `20`, valid domain `1 <= limit <= 100` (maximum items returned in one page) | **Not specified in PDF** (unspecified) |
| **Query Param `cursor`** | `string`, `optional`, default `null` (22-character paddingless opaque Base64Url string issued by the prior page's `nextCursor`, encoding the 16 RFC big-endian bytes of the prior page's last UUID) | **Not specified in PDF** (unspecified) |
| **Query Param `isActive`** | `boolean`, `optional`, default `null` (`true`: active dealerships only; `false`: inactive dealerships only; omitted/`null`: all dealerships) | **Not specified in PDF** (unspecified) |
| **Request Headers** | No required custom headers; accepts standard `Accept: application/json` | **Not specified in PDF** (unspecified) |
| **Request Body** | None | **Not specified in PDF** (unspecified) |
| **Authentication / Authorization** | `[AllowAnonymous]` — Public anonymous access in v1 (customers browse dealerships prior to login; enables Swagger UI / `.http` harness without generating `401`/`403`) | **Not specified in PDF** (unspecified) |

*(Scope note: The table above defines the valid input domain for the `200 OK` flow. Rejecting malformed query inputs with `400 Bad Request` belongs to a separate `4xx` specification — see Section 6.4.)*

### 2.2. Response `200 OK` Specification

- **HTTP Status Code:** `200 OK` — **Not specified in PDF**; standard HTTP/REST assumption.
- **Response `Content-Type`:** `application/json; charset=utf-8` — **Not specified in PDF**; ASP.NET Core JSON default assumption.
- **Top-level JSON Structure:** **Collection Envelope** object `CursorPagedResponse<DealershipResponse>` containing exactly 3 root properties: `items`, `nextCursor`, `hasMore` (Google AIP-158 / Stripe / Microsoft REST Guidelines). Never uses a bare top-level array `[...]` and never uses `{ status: 200, message: "OK", data: ... }` — **Not specified in PDF**; locked design assumption.
- **JSON Property Naming & Null Serialization:** `camelCase`, retaining `"nextCursor": null` explicitly when no further page exists (`JsonIgnoreCondition.Never`) — **Not specified in PDF**; locked design assumption.
- **Enums in Response Schema:** **None** — **Not specified in PDF**.

#### Response `200` Field Specification Table (Top-level Envelope & `items[]` Element)

| Field Name | Type | Required | Nullable | Notes (Assumption Rationale / Invariants) | PDF Page |
|---|---|---|---|---|---|
| `items` | `array<object>` (`DealershipResponse[]`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Page slice of dealerships (at most `limit` elements); returns empty array `[]` when zero records match. | Not specified in PDF |
| `nextCursor` | `string \| null` (Opaque Base64Url) | `true` | `true` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Paddingless Base64Url token encoding the last returned item's `id` when `hasMore == true`; `null` when `hasMore == false` or `items` is empty. | Not specified in PDF |
| `hasMore` | `boolean` | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: `true` if additional matching records exist after the current page (computed via `limit + 1` lookahead with zero `COUNT(*)` query); otherwise `false`. | Not specified in PDF |
| `items[].id` | `string` (`uuid` format; C# `Guid`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Unique 36-char lowercase UUID (`xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`), non-empty (`!= Guid.Empty`). Runtime-created entities use `UUIDv7` (`Guid.CreateVersion7(timestampUtc)`); seeded catalog items keep deterministic UUIDs for booking test harness compatibility. | Not specified in PDF |
| `items[].name` | `string` | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Display name of the dealership branch; trimmed non-empty UTF-8 string. | Not specified in PDF |
| `items[].address` | `string` | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Physical street address of the dealership branch; trimmed non-empty UTF-8 string. | Not specified in PDF |
| `items[].timeZone` | `string` (IANA Time Zone ID) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Non-empty IANA time zone identifier (e.g., `"Asia/Ho_Chi_Minh"`, `"Europe/London"`). | Not specified in PDF |
| `items[].openTime` | `string` (ISO 8601 local time `"HH:mm"`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Daily local opening time in `timeZone` formatted explicitly as 24-hour `"HH:mm"` (e.g., `"08:00"`, `"08:30"`) from Domain `TimeOnly`. | Not specified in PDF |
| `items[].closeTime` | `string` (ISO 8601 local time `"HH:mm"`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Daily local closing time in `timeZone` formatted explicitly as 24-hour `"HH:mm"` (e.g., `"17:00"`, `"17:30"`), satisfying `closeTime > openTime` within the same local day. | Not specified in PDF |
| `items[].isActive` | `boolean` | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Operational status flag (`true` = accepting bookings, `false` = inactive). | Not specified in PDF |
| `items[].createdAtUtc` | `string` (ISO-8601 UTC `date-time`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Record creation UTC timestamp formatted per RFC 3339 / ISO-8601 with trailing `Z` (`"yyyy-MM-ddTHH:mm:ssZ"`, e.g., `"2026-12-01T00:00:00Z"`). | Not specified in PDF |
| `items[].updatedAtUtc` | `string` (ISO-8601 UTC `date-time`) | `true` | `false` | **[Design Assumption — Big Tech Best Practice & *A Note on Ambiguity*, PDF Page 1]**: Last modification UTC timestamp formatted with trailing `Z` (`"yyyy-MM-ddTHH:mm:ssZ"`, `updatedAtUtc >= createdAtUtc`). *(Internal `createdBy` / `updatedBy` audit fields are omitted per OWASP API3).* | Not specified in PDF |

#### Example JSON Responses (`200 OK`)
*(Note: All JSON schemas and sample records below are **Design Assumptions** — **Not specified in PDF**.)*

**Example 1 — Default call `GET /v1/dealerships` (returns all 2 seeded dealerships; `hasMore: false`, `nextCursor: null`):**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
```
```json
{
  "items": [
    {
      "id": "11111111-1111-1111-1111-111111111111",
      "name": "Saigon Central Motors",
      "address": "123 Le Loi, District 1, Ho Chi Minh City, Vietnam",
      "timeZone": "Asia/Ho_Chi_Minh",
      "openTime": "08:00",
      "closeTime": "17:00",
      "isActive": true,
      "createdAtUtc": "2026-12-01T00:00:00Z",
      "updatedAtUtc": "2026-12-01T00:00:00Z"
    },
    {
      "id": "11111111-1111-1111-1111-111111111112",
      "name": "London West Auto",
      "address": "45 Chiswick High Road, London W4 2EF, United Kingdom",
      "timeZone": "Europe/London",
      "openTime": "08:30",
      "closeTime": "17:30",
      "isActive": true,
      "createdAtUtc": "2026-12-01T00:00:00Z",
      "updatedAtUtc": "2026-12-01T00:00:00Z"
    }
  ],
  "nextCursor": null,
  "hasMore": false
}
```

**Example 2 — Paginated call `GET /v1/dealerships?limit=1` (page 1 has more items, so `hasMore: true` and `nextCursor` encodes the 16 `0x11` big-endian bytes of `11111111-1111-1111-1111-111111111111` as `"EREREREREREREREREREREQ"`):**
```json
{
  "items": [
    {
      "id": "11111111-1111-1111-1111-111111111111",
      "name": "Saigon Central Motors",
      "address": "123 Le Loi, District 1, Ho Chi Minh City, Vietnam",
      "timeZone": "Asia/Ho_Chi_Minh",
      "openTime": "08:00",
      "closeTime": "17:00",
      "isActive": true,
      "createdAtUtc": "2026-12-01T00:00:00Z",
      "updatedAtUtc": "2026-12-01T00:00:00Z"
    }
  ],
  "nextCursor": "EREREREREREREREREREREQ",
  "hasMore": true
}
```

---

## 3. Layer-by-Layer Implementation Steps

Follows 4-layer Clean Architecture on `.NET 10` (`net10.0`) with inward-pointing dependencies:
`Keyloop.Scheduler.Api` → `Keyloop.Scheduler.Application` → `Keyloop.Scheduler.Domain` ← `Keyloop.Scheduler.Infrastructure`.

```mermaid
flowchart LR
    Client["Client / Swagger UI / .http"] -->|"GET /v1/dealerships?limit&cursor&isActive"| Ctrl["LookupsController<br/>(Keyloop.Scheduler.Api)"]
    Ctrl -->|"ListDealershipsQuery"| Handler["ListDealershipsQueryHandler<br/>(Keyloop.Scheduler.Application)"]
    Handler -->|"IDealershipRepository.ListPageAsync<br/>(take = limit + 1)"| Repo["InMemoryDealershipRepository<br/>(Keyloop.Scheduler.Infrastructure)"]
    Repo -->|"Thread-safe snapshot + RfcUuidComparer"| Store["InMemorySchedulerStore + MockSeedData<br/>(Singleton, Lock)"]
    Handler -.->|"Projects to DealershipDto<br/>(hides CreatedBy/UpdatedBy)"| Entity["Dealership : AuditableEntity&lt;Guid&gt;<br/>(Keyloop.Scheduler.Domain)"]
```

### 3.1. Domain Layer (`src/backend/Keyloop.Scheduler.Domain` — 0 NuGet Dependencies)

1. **`src/backend/Keyloop.Scheduler.Domain/Common/Entity.cs`** (namespace `Keyloop.Scheduler.Domain.Common`):
   - Define `public abstract class Entity<TId> where TId : notnull` holding `public TId Id { get; protected init; }`.
2. **`src/backend/Keyloop.Scheduler.Domain/Common/AuditableEntity.cs`** (namespace `Keyloop.Scheduler.Domain.Common`):
   - Define `public abstract class AuditableEntity<TId> : Entity<TId> where TId : notnull`:
     - `public DateTimeOffset CreatedAtUtc { get; protected set; }`
     - `public DateTimeOffset UpdatedAtUtc { get; protected set; }`
     - `public string? CreatedBy { get; protected set; }`
     - `public string? UpdatedBy { get; protected set; }`
   - Normalize `CreatedAtUtc` and `UpdatedAtUtc` to UTC (`.ToUniversalTime()`), enforce `UpdatedAtUtc >= CreatedAtUtc`, and trim non-null `CreatedBy`/`UpdatedBy` strings (ready for future `ICurrentUserContext` write-auditing without leaking onto public DTOs).
3. **`src/backend/Keyloop.Scheduler.Domain/Common/RfcUuidComparer.cs`** (namespace `Keyloop.Scheduler.Domain.Common`):
   - Implement zero-heap-allocation 16-byte unsigned RFC Big-Endian UUID comparison matching PostgreSQL `uuid` B-tree ordering:
     ```csharp
     namespace Keyloop.Scheduler.Domain.Common;

     public sealed class RfcUuidComparer : IComparer<Guid>
     {
         public static readonly RfcUuidComparer Instance = new();

         public int Compare(Guid x, Guid y)
         {
             Span<byte> xBytes = stackalloc byte[16];
             Span<byte> yBytes = stackalloc byte[16];
             x.TryWriteBytes(xBytes, bigEndian: true, out _);
             y.TryWriteBytes(yBytes, bigEndian: true, out _);
             return xBytes.SequenceCompareTo(yBytes);
         }
     }
     ```
4. **`src/backend/Keyloop.Scheduler.Domain/Entities/Dealership.cs`** (namespace `Keyloop.Scheduler.Domain.Entities`):
   - Define `public sealed class Dealership : AuditableEntity<Guid>` with read-only properties:
     - `public string Name { get; }`
     - `public string Address { get; }`
     - `public string TimeZone { get; }`
     - `public TimeOnly OpenTime { get; }`
     - `public TimeOnly CloseTime { get; }`
     - `public bool IsActive { get; }`
   - Constructor `public Dealership(Guid id, string name, string address, string timeZone, TimeOnly openTime, TimeOnly closeTime, DateTimeOffset createdAtUtc, bool isActive = true, DateTimeOffset? updatedAtUtc = null, string? createdBy = null, string? updatedBy = null)` enforces invariants:
     - `id != Guid.Empty`
     - `!string.IsNullOrWhiteSpace(name)`, `!string.IsNullOrWhiteSpace(address)`, `!string.IsNullOrWhiteSpace(timeZone)` (stored `.Trim()`ed)
     - `closeTime > openTime`
   - Factory method `CreateNew` calls the timestamp-accepting `.NET 10` overload **`Guid.CreateVersion7(DateTimeOffset timestamp)`** so runtime-created entities embed the exact 48-bit Unix millisecond timestamp of `timestampUtc` and support deterministic unit testing:
     ```csharp
     public static Dealership CreateNew(
         string name,
         string address,
         string timeZone,
         TimeOnly openTime,
         TimeOnly closeTime,
         DateTimeOffset? createdAtUtc = null,
         bool isActive = true,
         string? createdBy = null)
     {
         var timestampUtc = (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
         var id = Guid.CreateVersion7(timestampUtc);
         return new Dealership(
             id,
             name,
             address,
             timeZone,
             openTime,
             closeTime,
             timestampUtc,
             isActive,
             updatedAtUtc: timestampUtc,
             createdBy: createdBy,
             updatedBy: createdBy);
     }
     ```
5. **`src/backend/Keyloop.Scheduler.Domain/Errors/DomainError.cs` & `src/backend/Keyloop.Scheduler.Domain/Errors/Result.cs`** (namespace `Keyloop.Scheduler.Domain.Errors`):
   - Define `Result<T>` (`IsSuccess`, `Error`, `Result.Success<T>(T value)`) with a non-nullable getter `public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Cannot access Value of a failed Result.");` (`private readonly T? _value;`) and minimal `DomainError` so `result.Value.Items` compiles with **0 `CS8602` nullable warnings** under `<Nullable>enable</Nullable>`. *(Only `Result.Success(...)` is used in this `200 OK` plan).*

### 3.2. Application Layer — Query, Cursor & Handler (`src/backend/Keyloop.Scheduler.Application` — 0 NuGet Dependencies)

1. **`src/backend/Keyloop.Scheduler.Application/Abstractions/Messaging/IQueryHandler.cs`** (namespace `Keyloop.Scheduler.Application.Abstractions.Messaging`):
   - Pure C# CQS query contract `IQueryHandler<in TQuery, TResponse>` exposing `Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken ct = default);` (0 external NuGet dependencies; ready for Decorator Pattern caching).
2. **`src/backend/Keyloop.Scheduler.Application/Abstractions/Repositories/IReadRepository.cs` & `IDealershipRepository.cs`** (namespace `Keyloop.Scheduler.Application.Abstractions.Repositories`):
   - `IReadRepository<TEntity, in TId> where TEntity : class`: exposes `GetByIdAsync` and `ListAllAsync`, **never leaking `IQueryable<T>`**.
   - `IDealershipRepository : IReadRepository<Dealership, Guid>`: adds Keyset/Seek pagination query capability cleanly:
     ```csharp
     using Keyloop.Scheduler.Domain.Entities;

     namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

     public interface IDealershipRepository : IReadRepository<Dealership, Guid>
     {
         Task<IReadOnlyList<Dealership>> ListPageAsync(
             int take,
             Guid? afterId,
             bool? isActive,
             CancellationToken ct = default);
     }
     ```
3. **`src/backend/Keyloop.Scheduler.Application/Common/Pagination/CursorPagedResult.cs` & `DealershipCursor.cs`** (namespace `Keyloop.Scheduler.Application.Common.Pagination`):
   - `public sealed record CursorPagedResult<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);`
   - `public static class DealershipCursor` using built-in `.NET 10` `System.Buffers.Text.Base64Url`:
     - `Encode(Guid id)`: writes 16 big-endian bytes (`id.TryWriteBytes(bytes, bigEndian: true, out _)`) and calls `Base64Url.EncodeToString(bytes)` producing a 22-char URL-safe paddingless token.
     - `TryDecode(string? cursor, out Guid afterId)`: decodes exact 16 bytes via `Base64Url.TryDecodeFromChars` and reconstructs `new Guid(bytes, bigEndian: true)`.
4. **`src/backend/Keyloop.Scheduler.Application/Lookups/ListDealershipsQuery.cs`** (namespace `Keyloop.Scheduler.Application.Lookups`):
   - Define Query and Application DTO (omitting `CreatedBy`/`UpdatedBy`):
     ```csharp
     namespace Keyloop.Scheduler.Application.Lookups;

     public sealed record ListDealershipsQuery(
         int Limit = 20,
         string? Cursor = null,
         bool? IsActive = null)
     {
         public const int DefaultLimit = 20;
         public const int MaxLimit = 100;
     }

     public sealed record DealershipDto(
         Guid Id,
         string Name,
         string Address,
         string TimeZone,
         TimeOnly OpenTime,
         TimeOnly CloseTime,
         bool IsActive,
         DateTimeOffset CreatedAtUtc,
         DateTimeOffset UpdatedAtUtc);
     ```
5. **`src/backend/Keyloop.Scheduler.Application/Lookups/ListDealershipsQueryHandler.cs`** (namespace `Keyloop.Scheduler.Application.Lookups`):
   - Implement `public sealed class ListDealershipsQueryHandler : IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>`:
     - Constructor **injects only** `IDealershipRepository` (never touches `IUnitOfWork`).
     - Over the valid `200 OK` input domain:
       1. `int effectiveLimit = Math.Clamp(query.Limit, 1, ListDealershipsQuery.MaxLimit);`
       2. `Guid? afterId = !string.IsNullOrWhiteSpace(query.Cursor) && DealershipCursor.TryDecode(query.Cursor, out var parsedId) ? parsedId : null;`
       3. `var fetched = await _dealershipRepository.ListPageAsync(take: effectiveLimit + 1, afterId, query.IsActive, ct);` (**`Limit + 1` Lookahead**).
       4. `bool hasMore = fetched.Count > effectiveLimit;`
       5. `var pageEntities = hasMore ? fetched.Take(effectiveLimit).ToList() : fetched;`
       6. `string? nextCursor = hasMore ? DealershipCursor.Encode(pageEntities[^1].Id) : null;`
       7. Project each `Dealership` to `DealershipDto` (only the 9 public properties) and return `Result.Success(new CursorPagedResult<DealershipDto>(items, nextCursor, hasMore))`.

### 3.3. Infrastructure Layer — Mock Store & Keyset Read Repository (`src/backend/Keyloop.Scheduler.Infrastructure`)

1. **`src/backend/Keyloop.Scheduler.Infrastructure/Keyloop.Scheduler.Infrastructure.csproj`**:
   - Currently has `0` `PackageReference`s. Add `<PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="10.0.11" />` (aligned with `Keyloop.Scheduler.Api.csproj`) so `IServiceCollection`, `TryAddSingleton`, `AddScoped`, and `GetRequiredService` compile cleanly while `Domain` and `Application` maintain **0 NuGet dependencies**.
2. **`src/backend/Keyloop.Scheduler.Infrastructure/Mock/MockSeedData.cs`** (namespace `Keyloop.Scheduler.Infrastructure.Mock`):
   - Fixed seed timestamp: `public static readonly DateTimeOffset SeedTimestampUtc = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);`
   - `CreateDealerships()` seeds 2 deterministic dealerships including physical address and internal audit fields (`createdBy: "system-seed"`, `updatedBy: "system-seed"`):
     - `11111111-1111-1111-1111-111111111111`: `"Saigon Central Motors"`, `"123 Le Loi, District 1, Ho Chi Minh City, Vietnam"`, `"Asia/Ho_Chi_Minh"`, `08:00`–`17:00`, `isActive: true`, `SeedTimestampUtc`.
     - `11111111-1111-1111-1111-111111111112`: `"London West Auto"`, `"45 Chiswick High Road, London W4 2EF, United Kingdom"`, `"Europe/London"`, `08:30`–`17:30`, `isActive: true`, `SeedTimestampUtc`.
3. **`src/backend/Keyloop.Scheduler.Infrastructure/Mock/InMemorySchedulerStore.cs`** (namespace `Keyloop.Scheduler.Infrastructure.Mock`):
   - Thread-safe `Singleton` RAM store guarded by `System.Threading.Lock`.
   - Provides `InMemorySchedulerStore(bool includeSampleAppointments = true)` loading `MockSeedData.CreateDealerships()`, and `InMemorySchedulerStore(IEnumerable<Dealership> dealerships)` for custom test fixtures (empty store `[]`, mixed `isActive: true/false`, or `UUIDv7` ordering tests).
4. **`src/backend/Keyloop.Scheduler.Infrastructure/Mock/InMemoryRepositoryBase.cs` & `InMemoryDealershipRepository.cs`** (namespace `Keyloop.Scheduler.Infrastructure.Mock`):
   - `InMemoryRepositoryBase<TEntity, TId>`: implements `IReadRepository<TEntity, TId>` (`GetByIdAsync`, `ListAllAsync`) over thread-safe snapshots from `InMemorySchedulerStore`.
   - `InMemoryDealershipRepository : InMemoryRepositoryBase<Dealership, Guid>, IDealershipRepository`: implements `ListPageAsync(int take, Guid? afterId, bool? isActive, CancellationToken ct = default)`:
     - Captures snapshot under store `Lock`.
     - Filters `d.IsActive == isActive.Value` when `isActive.HasValue`.
     - Applies Keyset seek `RfcUuidComparer.Instance.Compare(d.Id, afterId.Value) > 0` when `afterId.HasValue`.
     - Orders ascending via `.OrderBy(d => d.Id, RfcUuidComparer.Instance)` and slices `.Take(take).ToList()`.
     - *(Maps 1-to-1 to Phase 2 PostgreSQL SQL: `WHERE (@isActive IS NULL OR is_active = @isActive) AND (@afterId IS NULL OR id > @afterId) ORDER BY id ASC LIMIT @take`).*
5. **`src/backend/Keyloop.Scheduler.Infrastructure/DependencyInjection.cs`** (namespace `Keyloop.Scheduler.Infrastructure`):
   - Implement `AddInfrastructure(this IServiceCollection services)` registering `TryAddSingleton<InMemorySchedulerStore>(_ => new InMemorySchedulerStore(includeSampleAppointments: true))`, `AddScoped<IDealershipRepository, InMemoryDealershipRepository>()`, and `AddScoped<IReadRepository<Dealership, Guid>>(sp => sp.GetRequiredService<IDealershipRepository>())`.

### 3.4. Api Layer — Envelope DTO / Serializer & Route / Controller (`src/backend/Keyloop.Scheduler.Api`)

1. **`src/backend/Keyloop.Scheduler.Api/Contracts/CursorPagedResponse.cs`** (namespace `Keyloop.Scheduler.Api.Contracts`):
   ```csharp
   namespace Keyloop.Scheduler.Api.Contracts;

   public sealed record CursorPagedResponse<T>(
       IReadOnlyList<T> Items,
       string? NextCursor,
       bool HasMore);
   ```
2. **`src/backend/Keyloop.Scheduler.Api/Contracts/DealershipResponse.cs`** (namespace `Keyloop.Scheduler.Api.Contracts`):
   - Exposes strictly the **9 public fields** (OWASP API3 compliant, omitting `CreatedBy`/`UpdatedBy`) and formats local hours and UTC timestamps explicitly:
     ```csharp
     using System.Globalization;
     using Keyloop.Scheduler.Application.Lookups;

     namespace Keyloop.Scheduler.Api.Contracts;

     public sealed record DealershipResponse(
         Guid Id,
         string Name,
         string Address,
         string TimeZone,
         string OpenTime,
         string CloseTime,
         bool IsActive,
         string CreatedAtUtc,
         string UpdatedAtUtc)
     {
         public static DealershipResponse FromDto(DealershipDto dto) =>
             new(
                 dto.Id,
                 dto.Name,
                 dto.Address,
                 dto.TimeZone,
                 dto.OpenTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                 dto.CloseTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                 dto.IsActive,
                 dto.CreatedAtUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                 dto.UpdatedAtUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
     }
     ```
   - **Serializer Pitfalls Prevented:**
     1. *`TimeOnly` Pitfall:* Default `System.Text.Json` outputs `"08:00:00"` (`"HH:mm:ss"`). Explicit `ToString("HH:mm", CultureInfo.InvariantCulture)` guarantees `"08:00"`.
     2. *`DateTimeOffset` Pitfall:* Default `System.Text.Json` outputs `"+00:00"` instead of `"Z"` with variable fractional-second precision. Explicit `UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)` guarantees `"2026-12-01T00:00:00Z"`.
     3. *Default `JsonIgnoreCondition.Never`:* Preserves `"nextCursor": null` in JSON when `hasMore == false`.
3. **`src/backend/Keyloop.Scheduler.Api/Controllers/LookupsController.cs`** (namespace `Keyloop.Scheduler.Api.Controllers`):
   - Thin controller annotated with `[AllowAnonymous]` and strictly `StatusCodes.Status200OK` metadata:
     ```csharp
     using Keyloop.Scheduler.Api.Contracts;
     using Keyloop.Scheduler.Application.Abstractions.Messaging;
     using Keyloop.Scheduler.Application.Common.Pagination;
     using Keyloop.Scheduler.Application.Lookups;
     using Microsoft.AspNetCore.Authorization;
     using Microsoft.AspNetCore.Mvc;

     namespace Keyloop.Scheduler.Api.Controllers;

     [ApiController]
     [Route("v1")]
     [Produces("application/json")]
     public sealed class LookupsController : ControllerBase
     {
         private readonly IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>> _listDealershipsHandler;

         public LookupsController(
             IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>> listDealershipsHandler)
         {
             _listDealershipsHandler = listDealershipsHandler;
         }

         [AllowAnonymous]
         [HttpGet("dealerships")]
         [ProducesResponseType(typeof(CursorPagedResponse<DealershipResponse>), StatusCodes.Status200OK)]
         public async Task<ActionResult<CursorPagedResponse<DealershipResponse>>> GetDealerships(
             [FromQuery] int limit = ListDealershipsQuery.DefaultLimit,
             [FromQuery] string? cursor = null,
             [FromQuery] bool? isActive = null,
             CancellationToken ct = default)
         {
             var query = new ListDealershipsQuery(limit, cursor, isActive);
             var result = await _listDealershipsHandler.HandleAsync(query, ct);

             var response = new CursorPagedResponse<DealershipResponse>(
                 result.Value.Items.Select(DealershipResponse.FromDto).ToList(),
                 result.Value.NextCursor,
                 result.Value.HasMore);

             return Ok(response);
         }
     }
     ```

### 3.5. Config / DI, OpenAPI / Swagger UI & `.http` Test Harness (`src/backend/Keyloop.Scheduler.Api`)

1. **`src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.csproj`**:
   - Retain `Microsoft.AspNetCore.OpenApi` and add `Swashbuckle.AspNetCore.SwaggerUI` (`.NET 10`-compatible static UI reader) to serve `/swagger` directly from `/openapi/v1.json`.
2. **`src/backend/Keyloop.Scheduler.Api/Extensions/ApplicationServiceCollectionExtensions.cs`** (namespace `Keyloop.Scheduler.Api.Extensions`):
   - Register `services.AddScoped<IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>, ListDealershipsQueryHandler>();` at the Composition Root so `Keyloop.Scheduler.Application.csproj` stays at **0 NuGet dependencies**.
3. **`src/backend/Keyloop.Scheduler.Api/Program.cs`**:
   - Call `builder.Services.AddApplicationServices();` and `builder.Services.AddInfrastructure();`.
   - In `if (app.Environment.IsDevelopment())`, keep `app.MapOpenApi();` and add `app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Keyloop Scheduler v1"));`.
   - Append `public partial class Program;` at the bottom for `WebApplicationFactory<Program>`.
4. **`src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http`**:
   - Populate ready-to-run HTTP harness calls for `GET /v1/dealerships`, `GET /v1/dealerships?limit=1`, `GET /v1/dealerships?limit=1&cursor=EREREREREREREREREREREQ`, and `GET /v1/dealerships?isActive=true`.

---

## 4. Data Rules

### 4.1. Property Mapping & Internal Field Protection (Entity → DTO → Public Contract → JSON `200`)

| Attribute | `Dealership : AuditableEntity<Guid>` (Domain) | `DealershipDto` (Application) | `DealershipResponse` (Api) | Serialized JSON (`camelCase`) | Transformation & Security Rule (OWASP API3) |
|---|---|---|---|---|---|
| Identifier | `Guid Id` | `Guid Id` | `Guid Id` | `"id": "11111111-..."` | `!= Guid.Empty`; runtime creation via `Guid.CreateVersion7(timestampUtc)`; 36-char lowercase UUID string. |
| Name | `string Name` | `string Name` | `string Name` | `"name": "Saigon Central Motors"` | Trimmed non-empty UTF-8 string. |
| Address | `string Address` | `string Address` | `string Address` | `"address": "123 Le Loi..."` | Trimmed non-empty UTF-8 string. |
| Time Zone | `string TimeZone` | `string TimeZone` | `string TimeZone` | `"timeZone": "Asia/Ho_Chi_Minh"` | Trimmed non-empty IANA time zone ID. |
| Open Time | `TimeOnly OpenTime` | `TimeOnly OpenTime` | `string OpenTime` | `"openTime": "08:00"` | Explicit `OpenTime.ToString("HH:mm", CultureInfo.InvariantCulture)` (ISO 8601 local wall-clock time). |
| Close Time | `TimeOnly CloseTime` | `TimeOnly CloseTime` | `string CloseTime` | `"closeTime": "17:00"` | `CloseTime > OpenTime`; explicit `CloseTime.ToString("HH:mm", CultureInfo.InvariantCulture)`. |
| Active Flag | `bool IsActive` | `bool IsActive` | `bool IsActive` | `"isActive": true` | JSON boolean (`true` / `false`), default `true`. |
| Created UTC | `DateTimeOffset CreatedAtUtc` | `DateTimeOffset CreatedAtUtc` | `string CreatedAtUtc` | `"createdAtUtc": "2026-12-01T00:00:00Z"` | Normalized UTC; explicit `UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", InvariantCulture)`. |
| Updated UTC | `DateTimeOffset UpdatedAtUtc` | `DateTimeOffset UpdatedAtUtc` | `string UpdatedAtUtc` | `"updatedAtUtc": "2026-12-01T00:00:00Z"` | `UpdatedAtUtc >= CreatedAtUtc`; explicit `UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", InvariantCulture)`. |
| Actor Audit | `string? CreatedBy`, `string? UpdatedBy` | *(Not projected)* | *(Not exposed)* | *(Absent from JSON)* | **Stripped at Application/API boundary per OWASP API3** to prevent leaking internal operator identities. |

### 4.2. `UUIDv7` Identity Strategy & RFC Big-Endian Sort Order (`Sort`)
- **PDF Status:** **Not specified in PDF.**
- **Applied Rule (Big Tech Design Assumption):**
  - **Default Sort Order:** Ascending by `Id` using **16-byte unsigned RFC Big-Endian comparison** (`RfcUuidComparer.Instance`).
  - **Exact RAM ↔ PostgreSQL Parity:** For entities generated with `Guid.CreateVersion7(timestampUtc)`, the leading 48 bits encode big-endian Unix milliseconds, so `RfcUuidComparer` orders chronologically by creation time (when timestamps differ by `>= 1 ms`) and matches PostgreSQL `ORDER BY id ASC` / `WHERE id > @afterId` byte-for-byte.
  - Across the 2 seeded dealerships (`...1111` trailing byte `0x11` and `...1112` trailing byte `0x12`), `Saigon Central Motors` (`...1111`) deterministically precedes `London West Auto` (`...1112`).

### 4.3. Keyset Cursor Pagination (`Pagination`) and Filtering (`Filter`)
- **PDF Status:** **Not specified in PDF.**
- **Pagination Rules (`limit` + `cursor`):**
  - Default `limit = 20` (clamped to `1..100` on the `200 OK` path).
  - When `cursor == null`: fetches first `limit + 1` records after filtering `isActive` and ordering by `RfcUuidComparer`.
  - When `cursor != null`: decodes Base64Url to `afterId` (16 big-endian bytes), filters `RfcUuidComparer.Compare(d.Id, afterId) > 0`, and fetches up to `limit + 1` records.
  - If fetched count `> limit`: `hasMore = true`, slices first `limit` items, sets `nextCursor = DealershipCursor.Encode(items[^1].Id)`.
  - If fetched count `<= limit`: `hasMore = false`, keeps all fetched items, sets `nextCursor = null`.
- **Filtering Rules (`isActive`):**
  - `isActive == null` (omitted): returns both `isActive == true` and `isActive == false` dealerships.
  - `isActive == true` or `false`: filters `Dealership.IsActive == isActive.Value` **before** applying `id > afterId` seek and `limit + 1` take.
- **Empty State:** Zero matching records always returns HTTP `200 OK` with `{ "items": [], "nextCursor": null, "hasMore": false }`.

---

## 5. Test Plan (`GET /v1/dealerships` `200` Only — `prove-it-works` Discipline)

> **Testing Basis:** **PDF Page 4** (*`Deliverables & Submission` → `2. Working Code`*) mandates *"A suite of tests that validate the core business logic"*. Every test below empirically verifies (**`prove-it-works`**) the locked contract assumptions in Sections 2 & 4 strictly for HTTP `200 OK`.

- **Frameworks:** `xUnit`, `Shouldly` (added to `Keyloop.Scheduler.Domain.Tests.csproj` and `Keyloop.Scheduler.Api.Tests.csproj`), and `Microsoft.AspNetCore.Mvc.Testing` (added to `Keyloop.Scheduler.Api.Tests.csproj`).
- **Naming Convention:** `Method_Scenario_ExpectedResult`.

### 5.1. Unit Tests (`Domain`, `RfcUuidComparer`, `DealershipCursor`, `ListDealershipsQueryHandler`)

1. **`tests/Keyloop.Scheduler.Domain.Tests/Entities/DealershipTests.cs`**:
   - `Constructor_WithValidArguments_InitializesPropertiesAndAuditMetadata`: verifies `Id`, `Name`, `Address`, `TimeZone`, `OpenTime`, `CloseTime`, `IsActive`, UTC-normalized `CreatedAtUtc`/`UpdatedAtUtc`, and Domain retention of `CreatedBy`/`UpdatedBy`.
   - `CreateNew_WithIncreasingTimestamps_GeneratesVersion7UuidsOrderedMonotonically`: passes strictly increasing `DateTimeOffset` values spaced `>= 1 ms` apart (`2026-12-01T00:00:00.000Z`, `.001Z`, `01.000Z`, and high-year `7000-01-01T00:00:00Z` producing leading byte `0x90`) into `Dealership.CreateNew(..., createdAtUtc: ts)`, asserting `Id.Version == 7` and monotonic ordering under `RfcUuidComparer.Instance`.
   - `RfcUuidComparer_WithHighBitUuids_OrdersUnsignedBigEndianBytesUnlikeDefaultGuidCompareTo`: tests boundary UUIDs `00000000-0000-7000-8000-000000000000`, `7fffffff-ffff-7fff-8000-000000000000`, `80000000-0000-7000-8000-000000000000`, `ffffffff-ffff-7fff-8000-000000000000` (where leading bytes `0x80..0xFF` flip signed `int32` comparison in default `.NET Guid.CompareTo`, whereas `RfcUuidComparer` preserves unsigned 16-byte big-endian PostgreSQL order).
2. **`tests/Keyloop.Scheduler.Api.Tests/Application/Lookups/ListDealershipsQueryHandlerTests.cs`**:
   - `DealershipCursor_EncodeAndTryDecode_RoundTripsExactGuidWithoutPadding`: verifies 22-char Base64Url encoding without `=`, `+`, `/` and exact `Guid` round-trip decoding (including `"EREREREREREREREREREREQ"` for `11111111-1111-1111-1111-111111111111`).
   - `HandleAsync_WithLimitOne_AppliesLookaheadAndReturnsNextCursorThenFinalPage`: verifies `limit + 1` lookahead produces `hasMore: true` + non-null `nextCursor` on page 1 and `hasMore: false` + `nextCursor: null` on the last page.
   - `HandleAsync_WhenRepositoryIsEmpty_ReturnsEmptyItemsNullCursorAndHasMoreFalse`: verifies empty catalog returns `IsSuccess == true`, `Items.Count == 0`, `NextCursor == null`, `HasMore == false`.

### 5.2. Integration Tests (DI Container + `InMemoryDealershipRepository` + `MockSeedData`)

1. **`tests/Keyloop.Scheduler.Api.Tests/Infrastructure/InMemoryDealershipRepositoryTests.cs`**:
   - `ServiceContainer_ResolvesDealershipRepositoryAndQueryHandler_ReturnsSeededCatalogInBigEndianOrder`: builds `ServiceCollection` via `AddInfrastructure()` + `AddApplicationServices()`, resolves `IDealershipRepository`, `IReadRepository<Dealership, Guid>`, and `IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>`, and verifies `isActive` filtering and `afterId` keyset seeking.

### 5.3. HTTP Contract Tests (`WebApplicationFactory<Program>` — `200 OK` Only)

1. **`tests/Keyloop.Scheduler.Api.Tests/Fixtures/SchedulerApiFactory.cs`**:
   - Subclasses `WebApplicationFactory<Program>` with isolated `InMemorySchedulerStore` (`includeSampleAppointments: false` by default, plus constructor overload accepting custom `IEnumerable<Dealership>`).
2. **`tests/Keyloop.Scheduler.Api.Tests/Api/GetDealershipsContractTests.cs`**:
   - `GetDealerships_WithoutQueryParams_Returns200OkWithEnvelopeAll9FieldsAndHidesInternalAuditColumns`:
     - Calls `GET /v1/dealerships` against default seeded dealerships (`CreatedBy = "system-seed"`, `UpdatedBy = "system-seed"`).
     - Asserts:
       1. `200 OK` and `application/json` media type.
       2. Root JSON `JsonValueKind.Object` with exactly 3 keys: `"items"` (`Array`, length `2`), `"nextCursor"` (`JsonValueKind.Null` explicitly present), `"hasMore"` (`false`).
       3. Each element in `items` has **exclusively the 9 `camelCase` keys**: `id`, `name`, `address`, `timeZone`, `openTime`, `closeTime`, `isActive`, `createdAtUtc`, `updatedAtUtc`.
       4. **OWASP API3 Security Assertion:** Asserts `item.TryGetProperty("createdBy", out _) == false` and `item.TryGetProperty("updatedBy", out _) == false` on the raw JSON document.
       5. Exact formatted values: `"08:00"`/`"17:00"` and `"08:30"`/`"17:30"` (never `"08:00:00"`), `"2026-12-01T00:00:00Z"` (trailing `"Z"`, never `"+00:00"`), `[0]` = `...1111` and `[1]` = `...1112`.
   - `GetDealerships_WithLimitOneAndCursor_TraversesPagesDeterministicallyWith200Ok`:
     - Page 1: `GET /v1/dealerships?limit=1` → `200 OK`, `items.Count == 1` (`...1111`), `hasMore == true`, `nextCursor == "EREREREREREREREREREREQ"`.
     - Page 2: `GET /v1/dealerships?limit=1&cursor=EREREREREREREREREREREQ` → `200 OK`, `items.Count == 1` (`...1112`), `hasMore == false`, `nextCursor == null`.
   - `GetDealerships_WithIsActiveFilter_Returns200OkWithMatchingDealershipsOnly`:
     - Seeds 2 active dealerships + 1 inactive dealership; verifies `?isActive=true` returns 2 items and `?isActive=false` returns 1 item (`200 OK`).
   - `GetDealerships_WhenStoreIsEmpty_Returns200OkWithEmptyEnvelope`:
     - Seeds `Array.Empty<Dealership>()`; verifies `200 OK` with `{ "items": [], "nextCursor": null, "hasMore": false }`.

---

## 6. Assumptions, Unspecified PDF Decisions, Risks, and Out of Scope

### 6.1. Locked Decisions for Items Unspecified in PDF

| Unspecified Item in PDF | Locked Design Decision | Big Tech Engineering Rationale |
|---|---|---|
| **Route & Versioning** | `GET /v1/dealerships` (URL path versioning) | Explicit routing at API Gateways, cURL, `.http`, and OpenAPI. |
| **Entity vs Public DTO Schema** | `Dealership : AuditableEntity<Guid>` in Domain; 9-field `DealershipResponse` in API | Supplies complete customer-facing dealership info while stripping `createdBy`/`updatedBy` per **OWASP API3**. |
| **Opening Hours Format** | ISO 8601 local wall-clock `"HH:mm"` + IANA `timeZone` | Matches 15-minute domain precision and avoids UTC timestamp misinterpretation across DST transitions. |
| **Top-level JSON Structure** | Collection Envelope `{ items, nextCursor, hasMore }` | Evolvable pagination metadata without breaking changes; avoids HTTP status duplication anti-pattern. |
| **ID & Sort Strategy** | `UUIDv7` (`Guid.CreateVersion7(timestampUtc)`) + `RfcUuidComparer` (16-byte Big-Endian) | Non-enumerable IDs that sort monotonically on PostgreSQL B-tree indexes without `BIGSERIAL` or Snowflake. |
| **Pagination & Filtering** | Keyset Cursor (`limit`, `cursor` via `limit + 1` lookahead) + `isActive` filter | `O(log N)` seek complexity, zero `COUNT(*)` query, zero page drift on concurrent inserts. |
| **Authentication** | `[AllowAnonymous]` in v1 | Supports pre-login dealership browsing and Swagger/`.http` evaluation within `200 OK` scope. |

### 6.2. Technical Risks & Mitigations
1. **`.NET Guid.CompareTo` (Mixed-Endian) vs PostgreSQL `uuid` (RFC Big-Endian) mismatch:** Mitigated by `RfcUuidComparer` (`TryWriteBytes(..., bigEndian: true)`) + high-bit `0x80..0xFF` unit tests.
2. **`System.Text.Json` default formatting of `TimeOnly` (`"08:00:00"`) and `DateTimeOffset` (`"+00:00"`):** Mitigated by explicit `InvariantCulture` string formatting in `DealershipResponse.FromDto` + raw `JsonDocument` assertions.
3. **Internal audit data leakage (`CreatedBy` / `UpdatedBy`):** Mitigated by omitting both fields from `DealershipDto` and `DealershipResponse` + explicit negative assertions in `GetDealershipsContractTests`.
4. **Concurrent reads on `Singleton` RAM store:** Mitigated by `System.Threading.Lock` snapshot copying inside `InMemorySchedulerStore`.

### 6.3. Out of Scope
Strictly excluded from this implementation unit:
- All HTTP `4xx` / `5xx` error scenarios (including `400 Bad Request` when `limit` is outside `1..100` or `cursor` fails Base64Url decoding, `401`/`403`, `500`), `ProblemDetails`, `GlobalExceptionHandler`, and `FluentValidation`.
- All endpoints other than `GET /v1/dealerships`.
- All write operations (`POST`/`PUT`/`PATCH`/`DELETE`), `ICurrentUserContext`, and `IUnitOfWork`.
- Phase 2 PostgreSQL / EF Core migrations.

---

## 7. Acceptance Criteria / Definition of Done

- [ ] `Keyloop.Scheduler.Domain.csproj` and `Keyloop.Scheduler.Application.csproj` contain **0 third-party NuGet `PackageReference`s**; `Keyloop.Scheduler.Infrastructure.csproj` adds `Microsoft.Extensions.DependencyInjection.Abstractions` (`10.0.11`).
- [ ] `Entity<TId>`, `AuditableEntity<TId>`, `RfcUuidComparer`, `Result<T>` (non-nullable `Value` getter with 0 `CS8602` warnings), and `Dealership : AuditableEntity<Guid>` (`CreateNew` using `Guid.CreateVersion7(timestampUtc)` + constructor accepting deterministic UUIDs) are implemented in `Domain`.
- [ ] `IReadRepository<TEntity, TId>`, `IDealershipRepository`, `IQueryHandler<TQuery, TResponse>`, `CursorPagedResult<T>`, `DealershipCursor` (16-byte big-endian Base64Url), `ListDealershipsQuery`, `DealershipDto` (excluding `CreatedBy`/`UpdatedBy`), and `ListDealershipsQueryHandler` (`limit + 1` lookahead) are implemented in `Application` without leaking `IQueryable<T>` or referencing `IUnitOfWork`.
- [ ] `MockSeedData`, `InMemorySchedulerStore` (`Lock`), `InMemoryRepositoryBase`, `InMemoryDealershipRepository` (`isActive` filter + `afterId` seek + `RfcUuidComparer` sort), and `DependencyInjection.AddInfrastructure()` seed the 2 deterministic dealerships (`...1111` and `...1112`) with full address and internal audit fields.
- [ ] `LookupsController` (`[AllowAnonymous]`) exposes `GET /v1/dealerships` accepting `limit`, `cursor`, `isActive` with `[ProducesResponseType(typeof(CursorPagedResponse<DealershipResponse>), StatusCodes.Status200OK)]`, returning `200 OK` + `{ items, nextCursor, hasMore }` with exact 9 `camelCase` fields (`"HH:mm"` times, `"yyyy-MM-ddTHH:mm:ssZ"` timestamps, zero `createdBy`/`updatedBy` leakage).
- [ ] OpenAPI `/openapi/v1.json`, `/swagger` UI (`Development`), and `src/backend/Keyloop.Scheduler.Api/Keyloop.Scheduler.Api.http` work end-to-end for `GET /v1/dealerships`.
- [ ] All Unit, Integration, and `WebApplicationFactory<Program>` Contract Tests pass via `dotnet test Keyloop.Scheduler.sln` with **0 errors, 0 warnings**.
- [ ] Zero code, routes, DTOs, validators, error handlers, or tests exist outside the `GET /v1/dealerships` (`200 OK`) scope.
