# 012 — Demo UI (thin client to show the backend to reviewers)

- **Status:** planned (plan only; nothing built)
- **Priority:** Could: Swagger alone does not show a race or a replay well
- **HLD reference:** §3 (the client layer is a stub/test harness; the backend is the focus of this work)
- **Reference:** https://servicebay.io/features/online-booking (read once for flow and tone only; the page gives no CSS, colours or mockups, so the visual style below is our own; no Servicebay branding or assets are used)
- **Rule change:** `.claude/CLAUDE.md` says "backend first, no frontend unless the user asks". The user asked on 2026-12-22 for a UI plan to demo the backend. A full UI stays out of scope: this is a **thin demo harness**, not a product UI.

## Goal
A reviewer opens one URL, books a service in under a minute, and, with one click each, sees the guarantees the brief cares about: no double-booking under concurrency, idempotent retries, cancel frees the slot, errors are consistent, time zones are right. Every number on screen comes from the real API; the UI contains no business rules.

## Non-goals
Auth, payments, a real design system, i18n, a list-all-appointments endpoint (does not exist; see "Session list"), reschedule, offline mode, a JS framework or a Node build.

## Stack and hosting (recommended: option A)
- **A (recommended):** static files in `src/Keyloop.Scheduler.Api/wwwroot` (HTML + CSS + vanilla ES modules), served by the API (`UseDefaultFiles` + `UseStaticFiles`). One `dotnet run`, one URL, no CORS, no Node, no new NuGet. The UI is enabled by config `Demo:Ui` (default on in Development, off elsewhere; when off `/` is the normal problem+json 404).
- B: separate React/Vite app. More polished tooling, but a second build, CORS, a second process, too much for a thin demo harness.

## Screens (flow taken from the reference page: pick service, pick a time, enter details, confirm; extended for our domain: dealership and vehicle)
1. **Book a service** (stepper, one screen per step, back allowed)
   1. Dealership: cards from `GET /v1/dealerships` (name, time zone).
   2. Service: cards from `GET /v1/service-types` with duration; short line "Pick a service. Pick a time. Booked."
   3. You and your vehicle: a **demo customer** picker (2 seeded customers; see "Open decisions") then vehicles from `GET /v1/customers/{id}/vehicles`.
   4. Date and time: date input (default next weekday) and a grid of slot buttons from `GET /v1/availability`, labelled in **dealership-local time** with UTC in the tooltip, empty state ("No free times that day, try another date"), a small note when the date is outside the horizon.
   5. Review and confirm: summary card, **Confirm** sends `POST /v1/appointments` with a fresh `Idempotency-Key`.
   6. Result: success card (appointment id, local start/end, technician and bay short ids, status, Location link), or the error panel below.
2. **Error handling in the UI (all driven by `code`, never by parsing text):** `no_resources_available` shows the `suggestedSlots` as clickable chips that rebook; `vehicle_already_booked`, `start_in_past`, `start_off_grid`, `outside_opening_hours`, `start_out_of_range`, `vehicle_not_owned`, `validation_failed` (field list from `errors`) each get one plain sentence; unknown codes show the API `detail`; 5xx shows the `traceId`.
3. **My bookings (this browser):** list kept in `localStorage` (there is no list endpoint); each row refreshes via `GET /v1/appointments/{id}` and has **Cancel** (`DELETE`) and a "show raw" toggle; a cancelled row shows status Cancelled.
4. **Demo lab** (the main reason for this UI). Each scenario is a card with a "Run" button and a live result:
   - **Double-book:** two vehicles, same slot: first `201`, second `409` + suggested slots.
   - **Race:** N parallel requests (default 20, max 50) at one slot with different vehicles/customers/keys: result bar `1 x 201, N-1 x 409, 0 x 5xx` and the list of responses. Headline guarantee of the HLD.
   - **Idempotent retry:** send, then send again with the same key: replay `201` with the same id; same key with a different body: `422`.
   - **Cancel frees the slot:** book, cancel, availability shows the slot again, rebook `201`.
   - **Time zones:** Saigon and London side by side for the same date (including 2027-03-28 and 2027-10-31), local and UTC.
   - **Error format:** buttons that send a malformed body, an unknown route and a bad date; each shows the `application/problem+json` body.
5. **Inspector drawer (every screen):** method, URL, request headers that matter (`Idempotency-Key`), status, response headers (`Location`), body, latency, `traceId`, and "Copy as cURL". Footer chip with `/health/ready` and links to Swagger.

## Wireframes
```
Book a service                                      [Demo lab] [My bookings]
 (1 Dealership)--(2 Service)--(3 You)--(4 Time)--(5 Confirm)
+---------------------------------------------------------------+
| Saigon Central  (Asia/Ho_Chi_Minh)        Date: [2027-01-12]  |
| Oil Change - 45 min                                           |
|  08:00  08:15  08:30  08:45  09:00  09:15  ...  (pill buttons)|
|  (taken slots are simply absent; hover = UTC time)            |
|                                         [Back]  [Review >]    |
+---------------------------------------------------------------+
Demo lab
+------------------+ +------------------+ +----------------------+
| Race             | | Idempotent retry | | Cancel frees slot    |
| N=[20] [Run]     | | [Run]            | | [Run]                |
| 201 x1  409 x19  | | 201 = 201 same id| | 204 -> slot back     |
| 5xx x0  [####  ] | | 422 on new body  | | 201 again            |
+------------------+ +------------------+ +----------------------+
```

## Visual design (own, not copied)
- Tone from the reference: short, confident, benefit-led microcopy; no jargon on the main flow (technical words live in the Demo lab and inspector).
- Calm automotive-service look: off-white background, deep navy text, **one** accent colour (teal/blue) for primary actions and selected slots; status colours only for results (green `2xx`, amber `409`, red `5xx`); 12 px rounded cards, pill slot buttons, system font stack (no web-font download), generous spacing.
- Responsive (works at 375 px), keyboard operable, visible focus, colour contrast at least AA, status never conveyed by colour alone (icon and text too).
- Neutral product name "Service Scheduler (demo)"; no Keyloop or Servicebay logos.

## Backend impact
None required. Needed only: `UseDefaultFiles`/`UseStaticFiles` behind `Demo:Ui`, and a test that `/` serves the page in Development and returns the normal problem+json 404 when disabled. The 64 KB body limit, error contract, `Idempotency-Key` and OpenAPI are used as they are. Out of scope (not built): a `GET /v1/customers` or `GET /v1/customers/{id}/appointments` endpoint.

## Open decisions
1. Hosting: option A (recommended) or B.
2. Customers are not discoverable through any endpoint (found by QA). Default: a small `demo-config.js` with the two seeded customer ids from spec 008, documented. Alternative: add a read-only demo lookup (a backend change, not in the HLD).

## Build order (about one working day)
1. Skeleton: `wwwroot`, `api.js` (fetch wrapper that records every call for the inspector), config flag, `/` test.
2. Booking flow steps 1 to 6 with error panel.
3. My bookings and cancel.
4. Demo lab scenarios (Race first, it is the strongest demo).
5. Inspector, copy-as-cURL, responsive and accessibility pass.
6. Independent black-box check in the built-in browser by a fresh agent (no source access) plus screenshots for the README.

## Acceptance criteria
- [ ] One `dotnet run` (in-memory) and one `docker compose up -d --wait` + `dotnet run` (PostgreSQL) both serve the UI at `/`; no Node needed.
- [ ] A new visitor books Saigon/Oil Change in at most 5 clicks after choosing a customer; the booking appears in the API (`GET`) and the slot disappears from the grid.
- [ ] Race card: 20 parallel requests show exactly one `201`, the rest `409`, zero `5xx`; on PostgreSQL too.
- [ ] Idempotent retry card shows the same appointment id on replay and `422` for a changed body.
- [ ] Cancel frees the slot visibly.
- [ ] Every error `code` the API can return for these flows has a friendly message; none shows a raw stack trace or a blank screen.
- [ ] Slot labels are dealership-local; London on 2027-03-28 shows the BST hours.
- [ ] Works at 375 px width and by keyboard only; no console errors during the flows.
- [ ] `Demo:Ui=false` removes the UI (404 problem+json at `/`).
- [ ] No business rule is duplicated in JS (no overlap or opening-hours logic client-side).

## Tests
| Test | Level | Status |
|---|---|---|
| `/` serves the page when `Demo:Ui` is on, normal 404 when off | API | planned |
| Booking flow, race, replay, cancel, time zones | black-box in the built-in browser (agent, no source), screenshots saved | planned |
| JS unit tests | none (no Node toolchain; the logic is thin and the API is the tested layer) | decision |

## Risks and trade-offs
- Time: cut order stays "UI polish first". The Demo lab is worth more than the booking wizard, so build the lab before polishing the wizard.
- A UI hides backend defects if it retries or "fixes" responses: it must never retry on its own and always shows the raw response.
- The reference page is for a different trade (field services), so vehicle, dealership and cancel screens have no reference; they are designed from the API.

## AI notes
- The reference page was fetched once; the fetch returned text without CSS, so no colours, fonts or layouts were taken from it. So no pixel-level match is claimed.
