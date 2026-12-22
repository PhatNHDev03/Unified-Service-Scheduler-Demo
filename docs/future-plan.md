# Future plan (parked ideas)

> **STATUS: PARKED — NOT part of v1.**
> Nothing in this file is to be implemented, scaffolded or prepared for in code (no extra enum values, tables, columns, endpoints or background jobs) **unless the maintainer explicitly asks for it.**
> The source of truth for what v1 builds is `docs/HLD.md`. This file only records design thinking for later, and is the place to point to when asked "why didn't you build X?".

---

## 1. Booking lifecycle and payments

**Why it is not in v1.** The brief asks for a *Confirmed Appointment Record* created as soon as the bay and technician checks succeed. A second actor (the dealership confirming a booking), a payment step and four extra transitions would each need endpoints, authorization (HLD A8) and tests, and would dilute the core guarantee this project exists to prove: **no double-booking under concurrency**. v1 therefore keeps only `Confirmed` and `Cancelled`.

**Target lifecycle.**

```mermaid
stateDiagram-v2
    [*] --> Pending: customer books and pays
    Pending --> Confirmed: dealership confirms
    Pending --> Cancelled: customer or dealership cancels
    Confirmed --> Processing: service starts
    Confirmed --> Cancelled: customer or dealership cancels
    Processing --> Done: service completed
    Done --> [*]
    Cancelled --> [*]
```

- **Pending** exists because a dealership may need to confirm (for example, a technician can be pulled onto an urgent job). Cancelling is not allowed once `Processing` starts.
- **Payment** is taken at booking time. Cancellation policy: **customer cancels → 10% fee retained (90% refunded); dealership cancels → 100% refunded.** The refund rule is a pure function of `(price, cancelledBy)`, so it is trivial to unit test.
- Open policy question: should a customer cancelling a still-`Pending` booking pay the fee, since the dealership has not yet committed?

**What would change in the design when this is added.**

| Area | Change |
|---|---|
| Exclusion constraints and availability queries | Predicate changes from `status = 'Confirmed'` to the set of states that hold resources: `status IN ('Pending', 'Confirmed', 'Processing')`. `Done` and `Cancelled` release them. Keep that set in one constant so the migration and the queries cannot drift apart. |
| Domain | New transition methods (`Confirm`, `Start`, `Complete`) next to `Cancel`, each guarding the allowed source states and returning `409` otherwise. |
| Schema | Add `price` (snapshot at booking, like `end_utc`), `cancelled_by`, `refund_amount`; widen the `status` `CHECK` constraint. |
| Concurrency | Optimistic concurrency token (for example PostgreSQL `xmin`) so a dealership confirming while the customer cancels cannot produce an inconsistent refund. |
| Reliability | A background job to auto-cancel `Pending` bookings that are never confirmed (full refund). `Idempotency-Key` becomes mandatory for the payment step. |
| Security | Dealership-side endpoints need authentication and roles (A8 no longer holds). |
| API | Extra endpoints: confirm, start, complete, cancel with `cancelledBy`, and a list of `Pending` bookings for the dealership. |

---

## 2. Real-time availability

Customers could watch free slots update live. Two options:

| Option | Notes |
|---|---|
| **Polling (first choice)** | Stateless, trivial, scales horizontally; fits the fact that availability is advisory (HLD A9). |
| SSE | Needs long-lived connections and, with several API instances, a backplane (for example Redis) to fan out events. Hard to demo without a frontend. |

Decision: start with polling; revisit SSE only if a frontend exists and latency matters.

---

## 3. Other ideas

Technician shifts and leave; multi-technician or multi-bay services; buffer time between jobs; per-dealership service overrides; notifications via the transactional outbox pattern; availability cache; partitioning and read replicas; rescheduling as an atomic cancel-and-rebook. (Short versions live in `docs/HLD.md` §13.)
