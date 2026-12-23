# AI collaboration notes

Curated from a private working log, which is not part of this repository, and from [review-findings.md](review-findings.md). Tags such as `FIRST-REAL-POSTGRES-RUN` are entry names in that log and can be shown on request; ids such as `C-9` or `P-1` are rows in the findings file. Only things that happened are listed.

**Who did what.** Claude Code agents wrote the implementation, the tests and the drafts of the documents, and ran the builds, tests, load checks, mutations, audits and the one-off measurements quoted in the HLD, on instruction. My part was the direction: what to build and what not, the rules the agents work under, and the trade-offs listed in section 4.

## 1. How the AI was directed

| Practice | What it looks like here |
|---|---|
| Rules in the repository, not in chat | [`.claude/CLAUDE.md`](../.claude/CLAUDE.md) and `.claude/rules/`: layering, testing, git and AI-collaboration rules, a list of things not to build. |
| Design before code | [HLD](HLD.md) with numbered assumptions; one spec per feature in `spec/`, written or updated before or while the feature is built. |
| Standing rules | Ask which branch before implementing. Never commit unless asked. Explain choices so they can be defended. |
| Context hygiene | Ideas I decided not to build (booking lifecycle, payments) were moved out of the HLD into [future-plan.md](future-plan.md), marked "parked", with a rule that agents must not implement them. Otherwise a later session would read them as work to do. |
| Roles | A coordinator agent collects findings and hands out work; in the later passes one writer agent at a time edits the code; auditors start with fresh context, read only the HLD and a spec, and only report; a QA agent does not read the source and only speaks HTTP. |
| Tool choices | I asked about ABP, spec-kit and a token-saving add-on; after the agent looked into them (for the last two, by reading their documentation) I kept plain ASP.NET Core and installed neither add-on. |
| Second opinion | The v1.0 revision of the HLD and an executable mock of it (not in this repository) came from another AI tool; I had Claude Code review both against the text. |

## 2. How the output was verified

1. **Read the source, not memory.** The brief (PDF) and each tool's own documentation were read before deciding.
2. **Make the AI act out the spec.** The other tool's executable mock marked four places where the design was vague. Reading it against the HLD confirmed them and found further problems, for example the mock computed the next local day as +24 h, which is wrong across a daylight-saving change.
3. **Red before green.** In the later passes, behaviour changes started with a test that was seen failing.
4. **Break the code on purpose.** Tests added to guard existing behaviour were checked by mutation: the agent removed a filter, a lock or a constraint itself and confirmed that the right test went red. No mutation-testing tool was used.
5. **A real database.** Exclusion constraints cannot be checked with an in-memory provider; the `Category=Docker` tests run on PostgreSQL 17 through Testcontainers.
6. **Load, then ask the database.** One-off runs by the agent against PostgreSQL: 40 parallel requests for one slot (exactly 2 `201` for Oil Change, 1 for Brake), 30 identical requests with one key (one row), and a SQL self-join showing no overlapping confirmed pairs.
7. **Independent audits** by fresh agents: specs 001, 003, 004, 005, 006, 010 and 011, then the whole system (HLD against code, and the PostgreSQL layer), then a third pass over the deliverable and the latest fixes.
8. **Black-box QA** over HTTP: 68 scenarios, including 400 random parallel bookings with no `5xx` and no overlap. This run was on the **in-memory** store, before the PostgreSQL layer had ever run; the PostgreSQL load checks are point 6.

Findings are recorded as rows with a status: fixed with a test or document, accepted and written down, decided by me, partly done, or open. Some rows are still partly done or open.

## 3. Where the AI was wrong, and how it was caught

| What was wrong | How it was caught | What changed |
|---|---|---|
| The design assumed exclusion constraints alone would cope with contention. They never allowed a double booking, but on a real server contenders deadlocked: in one run of 20, only one of 16 requests got `201` although two bays were free, and one test took 47 s. | First run against real PostgreSQL, then the **server** log (123 `deadlock detected` lines in 20 runs) (`FIRST-REAL-POSTGRES-RUN`, C-9). An earlier review had expected flakiness, and the plan was to loosen the assertion. | Kept the strict assertion and fixed the cause: row locks in a fixed order ([ADR 0003](adr/0003-row-locks-in-fixed-order.md)). |
| An AI-written race test for one vehicle stayed green with the vehicle constraint **deleted**: the requests never really overlapped. | Mutation check (`FIX-SECOND-AUDIT`). | A gate holds all requests just before commit; without the constraint it now shows four `201`. |
| Other tests could not fail either: the health-check timeout, "a failed booking leaves no idempotency key", parallel cancel. | Independent audits (006-M5, 005-2, 004-1, P-2). | Rewritten and shown to fail when the guard is removed. |
| Looking for alternative slots inside an open session needed a second connection; with a small pool, a full slot answered `500`. | A read-only auditor reasoned it out (P-1); reproduced first: 24 of 24 requests `500` with a pool of 5. | Suggestions are computed after the session is released: 24 × `409`. |
| The daily technician-load query scanned each technician's whole history. The query suspected of this was fine. | `EXPLAIN (ANALYZE, BUFFERS)` on 20,000 appointments (C-10). | One added predicate. |
| Oil Change could take the only brake technician although others were idle. No test or spec was violated. | Black-box QA (QA-M3). | Seed and selection rule changed (spec 011); the remaining limit is documented and pinned by tests. |
| Client faults (body over 30 MB, a wrong charset) came back as `500`. | Black-box QA (QA-M1, QA-M2) and an audit (010-1). | Proper `4xx` with `problem+json`. |
| The documents said the **third** simultaneous general job blocks a brake booking; the **second** already does. | An audit, confirmed by the writer agent reading the code and running the test before changing it (`AUDIT-FIX-001-003-011`, 011-1). | Documents and assertion corrected. |
| A finding was marked done while part of it was not. | Running the application and reading its output (`FIX-SECOND-AUDIT`, C-11). | Status lowered to "partly done". |
| The documents did not match the code: rules "in Domain" that live in Application and "every critical claim has a test" (both overstated), database spans "not instrumented" although they were. | System-wide audit against the HLD (H-6, H-7, H-14) and checks on the running stack. | Documents corrected; one-off measurements are labelled as such. |

A finding from the second-tool review that is **still** true: the "not in the past" check runs before the idempotency lookup, so a retry after the start time gets `400` instead of the replay. It is accepted and listed as a known limitation.

## 4. What I decided

- **Backend only**, client stubbed. React was first demoted to "only if time is left".
- **Scope held** to confirmed and cancelled appointments. I had proposed a lifecycle with dealer confirmation, payment and refunds; checking it against the four assessment criteria showed it would earn nothing extra, take time away from tests and verification, and contradict the "confirmed appointment record" in the brief.
- **No ABP and no token-saving add-on**: more to explain than to gain.
- **PostgreSQL late, not never**: Docker work was deferred to the end of the plan. The price was a persistence layer written without being run; it was then run and audited separately.
- **Fairness before specialist protection** in technician selection: least loaded first is kept, although ordering by fewest skills would protect specialists better (spec 011, 001-2).

Something I had wrong myself: I first thought the client-generated idempotency key was what prevents two customers from taking the same slot. It is not; two different requests have two different keys. That is why the design has two separate mechanisms (HLD §6 and §6.2).

## 5. Keeping the quality up, and what is still open

Build with warnings as errors; Domain and Application without package references; one spec and tests per feature; short ADRs for the decisions that matter; a CI workflow that runs both test groups.

Open or unverified: OTLP export was only run by the agent against the local demo collector, never a production one; no load test and no data set above 20,000 appointments; the last rounds of fixes were not audited again. Items still open in the findings file are marked there.
