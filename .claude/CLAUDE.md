# Keyloop Scheduler — project guide for Claude

Backend for **Scenario A: Unified Service Scheduler** (Keyloop technical assessment).
Stack: C# / .NET 10, ASP.NET Core Web API, EF Core + Npgsql, PostgreSQL, xUnit + Testcontainers.

## Read first
- `docs/HLD.md` — the system design (source of truth for architecture and assumptions A1–A10)
- `spec/` — one spec per feature; **write or update the spec before/while building the feature**
- `.claude/vibe-coding.log` — raw log of how the user works with AI and verifies output (append, never rewrite); source for presentation and demo
- `docs/ai-notes.md` — curated AI-collaboration notes for submission (built from the log)

## Commands
```powershell
dotnet build Keyloop.Scheduler.sln
dotnet test  Keyloop.Scheduler.sln
docker compose up -d        # PostgreSQL
```

## Non-negotiables
1. Backend first. Do not build a frontend unless the user asks.
2. Keep scope small. Won't build: microservices, message brokers/outbox, CQRS, real auth/JWT, mediator/mapper libraries, several technicians per service, advanced time-zone features, a full product UI.
   `docs/future-plan.md` holds **parked** ideas (booking lifecycle, payments, SSE...). Never implement, scaffold or prepare schema/enum values for them unless the user explicitly asks in the current conversation. v1 status is only `Confirmed` / `Cancelled`.
3. Double-booking is prevented **in PostgreSQL** (exclusion constraints). Application checks are a fast path, not the guarantee.
4. Test-first for domain rules. A feature is not done without tests.
5. Explain, don't just generate: the user must be able to explain every line in a review. Prefer simple code and say why.

Detailed rules live in `.claude/rules/`.
