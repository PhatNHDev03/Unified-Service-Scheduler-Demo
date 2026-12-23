# 009 — Lookup service types and a customer's vehicles (`200 OK` only)

- **Status:** done (16 new tests; build 0 warnings / 0 errors; live run matches the examples below). Updated with spec 010: `404 customer_not_found`.
- **Priority:** Should (inputs of `POST /v1/appointments`, needed to test 001 from Swagger)
- **HLD reference:** `docs/HLD.md` §7 (`GET /v1/service-types`, `GET /v1/customers/{customerId}/vehicles`), A2
- **Depends on:** `008` (entities and seed ids)

> [!IMPORTANT]
> **Scope:** exactly two read-only endpoints, no technicians or bays endpoint (not inputs of the booking call — the server picks them, HLD §5.1), no write operation. Built as `200 OK` only (like `007`); the one error HLD §7 asks for, `404 customer_not_found`, was added with spec 010 (audit 010-7).

## Goal
Let a client discover the ids `POST /v1/appointments` needs: which service types exist (and how long they take), and which vehicles a customer owns. Together with `GET /v1/dealerships` (007) this covers `dealershipId`, `vehicleId`, `serviceTypeId`; `customerId` comes from the seed (008).

## Behaviour
- Both lists are small and bounded (a global service catalog; one customer's cars), so they are **not paginated**. The response is still an object `{ "items": [...] }` (not a bare array) so a cursor can be added later without breaking clients (same reasoning as 007).
- Items are ordered by `id` in RFC big-endian UUID order (`RfcUuidComparer`), so the order is deterministic and equals PostgreSQL's `ORDER BY id` in Phase 2.
- Vehicles are filtered by `customerId` in the path. An existing customer with no vehicles returns `200` with `{ "items": [] }`; **an id that does not exist returns `404` `customer_not_found`** (`application/problem+json`, spec 010; HLD §7).
- Public contract strips what a booking client does not need: no `requiredSkillId` (internal), no `customerId` in vehicle items (already in the path).

## API / contract

### `GET /v1/service-types`
`200 OK`, `application/json`, camelCase:
```json
{
  "items": [
    { "id": "44444444-4444-4444-4444-444444444444", "name": "Oil Change", "durationMinutes": 30, "requiredBayType": "General" },
    { "id": "44444444-4444-4444-4444-444444444445", "name": "Brake Service", "durationMinutes": 90, "requiredBayType": "Lift" },
    { "id": "44444444-4444-4444-4444-444444444446", "name": "Wheel Alignment", "durationMinutes": 60, "requiredBayType": "Alignment" },
    { "id": "44444444-4444-4444-4444-444444444447", "name": "EV Battery Check", "durationMinutes": 60, "requiredBayType": "EV" }
  ]
}
```
Item fields (exactly 4): `id` (uuid), `name`, `durationMinutes` (int), `requiredBayType` (`General | Lift | Alignment | EV`, serialised as its name).

### `GET /v1/customers/{customerId}/vehicles`
`customerId` is a route `guid`. `200 OK`:
```json
{
  "items": [
    { "id": "33333333-3333-3333-3333-333333333333", "vin": "KLTEST00000000001", "make": "Toyota", "model": "Camry", "year": 2021 },
    { "id": "33333333-3333-3333-3333-333333333334", "vin": "KLTEST00000000002", "make": "Honda", "model": "CR-V", "year": 2019 }
  ]
}
```
Item fields (exactly 5): `id`, `vin`, `make`, `model`, `year`. Both endpoints are `[AllowAnonymous]` (v1 has no auth).

## Acceptance criteria
- [x] `GET /v1/service-types` → `200`, root has only `items`, 4 seeded items with exactly the 4 fields above, ordered by id.
- [x] `requiredBayType` is the enum name (`"Lift"`), not a number; no `requiredSkillId`.
- [x] `GET /v1/customers/2222…2222/vehicles` → `200`, the 2 vehicles of that customer only, exactly the 5 fields, no `customerId`.
- [x] `GET /v1/customers/2222…2223/vehicles` → only the VinFast; another customer's vehicles never leak.
- [x] Existing customer with no vehicles → `200 { "items": [] }`; unknown customer id → `404 customer_not_found` as problem+json (`LookupValidationContractTests`, `ListCustomerVehiclesUnknownCustomerTests`; was `200 []` before spec 010 follow-up, the old test `GetVehicles_ForUnknownCustomer_Returns200OkWithEmptyItems` was replaced).
- [x] Both routes appear in `/swagger/v1/swagger.json`.
- [x] Application handlers depend on repository abstractions only; `Domain` and `Application` keep 0 NuGet; build 0 warnings / 0 errors.

## Edge cases
- Empty catalog (isolated test store with no service types) → `{ "items": [] }`, not `null`, not `404`.
- Route `customerId` that is not a guid does not match the route: `404 not_found` ProblemDetails (spec 010).
- `GET /v1/service-types` and `GET /v1/customers/{id}/vehicles` define no query parameters, so a repeated query parameter on them (`?x=1&x=2`) is simply ignored; the repeated-parameter `400` applies to `GET /v1/dealerships` and `GET /v1/availability`.

## Tests
| Test | Level | Status |
|---|---|---|
| `ListServiceTypesQueryHandlerTests` (maps fields, orders by id, empty) | unit (stub repo) | done |
| `ListCustomerVehiclesQueryHandlerTests` (passes customer id, maps fields, empty) | unit (stub repo) | done |
| `ListCustomerVehiclesUnknownCustomerTests` (unknown customer → `customer_not_found`, existing customer without vehicles → empty) | unit (in-memory repos) | done |
| `LookupValidationContractTests` (unknown customer `404` problem+json, existing customer without vehicles `200 []`, unknown query parameters ignored) | API | done |
| `InMemoryVehicleRepositoryTests` (filter by customer, order, unknown customer, default seed, service-type repo) | infrastructure | done |
| `GetServiceTypesContractTests`, `GetCustomerVehiclesContractTests` (fields, order, no leak, empty, swagger route) | API (`WebApplicationFactory`) | done |

## Decisions and trade-offs
- **No pagination.** Bounded collections; pagination would be fake. Object envelope keeps the door open.
- **`404` for an unknown customer** (changed after audit 010-7): it was `200 []` while this spec was `200`-only; HLD §7 always said `404`, and `[]` made a typo in a customer id look like "no vehicles". The handler now also reads the customer (`IReadRepository<Customer, Guid>`).
- **Reuse `IReadRepository<ServiceType, Guid>`** for service types (nothing beyond "list all" is needed); a dedicated `IVehicleRepository` only because "by customer" is a real query.
- **Controllers stay in `LookupsController`**, next to `GET /v1/dealerships`.

## AI notes
_(filled after implementation)_
