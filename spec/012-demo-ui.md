# 012 — Demo UI (thin React client to show the backend to reviewers)

- **Status:** done
- **Priority:** Could: Swagger alone does not show a race or a replay well
- **HLD reference:** §3 (the client layer is a test harness; the backend is the focus of this work)
- **Reference:** https://servicebay.io/features/online-booking (read once for flow and tone only; the page gives no CSS, colours or mockups, so the visual style is our own; no Servicebay branding or assets are used)
- **Rule change:** `.claude/CLAUDE.md` says "backend first, no frontend unless the user asks". The user asked for a React demo UI on 2026-12-23. A full product UI stays out of scope.

## Goal
A reviewer runs one Docker command, opens one URL, books a service in under a minute and, with one click each, sees the guarantees the brief cares about: no double-booking under concurrency, idempotent retries, cancel frees the slot, errors are consistent. Times in the booking flow are dealership-local. Every value on screen comes from the real API; the UI contains no business rules.

## Non-goals
Auth, payments, a design system or UI library, a router or state library, i18n, a list-all-appointments endpoint (does not exist), reschedule, offline mode, server-side rendering.

## Stack and hosting
- React + TypeScript + Vite in `src/frontend`. The .NET projects live in `src/backend`.
- `npm run build` writes into `src/backend/Keyloop.Scheduler.Api/wwwroot` (git-ignored); the API serves it (`UseDefaultFiles` + `UseStaticFiles`): one URL, one port, no CORS.
- Served only when `Demo:Ui` is on (default: on in Development, off elsewhere). No SPA fallback route: screens are tabs inside one page, so unknown URLs keep the problem+json 404 (spec 010).
- `dotnet build` and `dotnet test` do not need Node. The Docker image builds the UI in its own Node stage, so `docker compose --profile app up -d --build --wait` needs no Node on the host.
- While developing: `npm run dev` proxies `/v1`, `/health` and `/swagger` to `http://localhost:5251`.

## Screens
1. **Book a service** (stepper, back allowed)
   1. Dealership: cards from `GET /v1/dealerships` (name, time zone).
   2. Service: cards from `GET /v1/service-types` with duration.
   3. Customer and vehicle: one of the two seeded demo customers (no endpoint lists customers), vehicles from `GET /v1/customers/{id}/vehicles`.
   4. Date and time: date input and slot buttons from `GET /v1/availability`, labelled in **dealership-local time** with UTC in the tooltip, empty state when there is no free time.
   5. Review and confirm: summary, **Confirm** sends `POST /v1/appointments` with one `Idempotency-Key` per reviewed booking (pressing Confirm again replays it).
   6. Result: appointment id, local start and end, technician and bay ids, status.
2. **Errors** are driven by `code`, never by parsing text. `suggestedSlots` are shown as buttons that pick that time. Unknown codes show the API `detail`; 5xx shows the `traceId`.
3. **My bookings (this browser):** kept in `localStorage`; each row can refresh (`GET`) and cancel (`DELETE`).
4. **Demo lab:** one card per guarantee with a Run button and a live result.
   - **Double-book:** same slot twice for two vehicles: `201`, then `409` with suggested slots; then the first vehicle asks for another service at that time: `409 vehicle_already_booked`. The lab shows outcomes; each database constraint is tested on its own by the integration tests.
   - **Race:** N parallel requests (default 20, max 50) for one slot; counts of `201`, `409`, `5xx` and other.
   - **Idempotent retry:** same key and body twice gives the same id; same key with a different body gives `422`.
   - **Cancel frees the slot:** book, cancel, check availability, book again.
   - **Error format:** malformed body, unknown route, bad date; each passes only with the expected status, `application/problem+json` and `code`.
5. **Request log** (every screen): method, URL, `Idempotency-Key`, status, `Location`, body, latency, `traceId`, copy as cURL. Readiness state, and a link to Swagger where it is mapped.

## Visual design
Short, plain microcopy; off-white background, navy text, one accent colour; status colours only for results and always with text; works at 375 px; keyboard operable with visible focus; system fonts.

## Backend impact
Static files behind `Demo:Ui`. No endpoint, contract or schema change.

## Acceptance criteria
- [x] `docker compose --profile app up -d --build --wait` serves the UI at `http://127.0.0.1:8080/` with PostgreSQL; no Node needed on the host.
- [x] After `npm run build`, `dotnet run` serves the UI at `/`; without the build, the API and Swagger work as before.
- [x] A booking made in the UI is returned by `GET /v1/appointments/{id}` and availability no longer counts the bay and technician it uses (the slot stays offered while another pair is free).
- [x] Race card: exactly one `201`, the rest `409`, zero `5xx` on PostgreSQL.
- [x] Replay shows the same appointment id; a changed body gives `422`.
- [x] Cancel frees the slot.
- [x] Slot labels are dealership-local.
- [ ] Works at 375 px width and by keyboard; no script errors during the flows (the browser itself logs each expected `4xx`). Width checked; keyboard not checked by hand.
- [x] `Demo:Ui=false` removes the UI (problem+json 404 at `/`).
- [x] No business rule is duplicated in TypeScript.

## Tests
| Test | Level | Status |
|---|---|---|
| `/` serves the page when `Demo:Ui` is on, problem+json 404 when off, unknown routes stay 404 | API (xUnit) | done |
| Pure helpers: time labels, error messages, error contract check, race count and summary, API client | Vitest | done |
| Booking, race, replay, cancel, errors in a real browser against Docker | manual run by the agent | done |

## Trade-offs
- A second toolchain (Node) in the repo; it is only needed to change the UI or to serve it outside Docker.
- Build output is not committed, so a plain `dotnet run` on a fresh clone has no UI until `npm run build`.
- The UI never retries by itself and always shows the raw response, so it cannot hide a backend defect.

## AI notes
- The first browser run failed one lab check: the AI's scenario changed the customer when it meant to change the body, and keys are scoped per customer. The scenario was fixed, not the API.
- The .NET static web assets manifest served the real `wwwroot` over the test web root once the UI had been built; it is switched off in the API project.
- The reference page was fetched once; the fetch returned text without CSS, so no pixel-level match is claimed.
