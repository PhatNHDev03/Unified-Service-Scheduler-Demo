# ADR 0001 — `IReadRepository<TEntity, TId>` and `InMemoryRepositoryBase` are not a "generic repository framework"

- **Status:** accepted
- **Date:** 2026-12-22
- **Origin:** independent audit of spec 001, finding 001-11 (`docs/review-findings.md`): "borders on a generic repository"
- **Related rules:** `.claude/rules/architecture.md` ("Not allowed: generic repository frameworks, mediator libraries, AutoMapper-style mappers"), HLD §3.2

## Context
The architecture rules forbid generic repository *frameworks*. The code has one small generic interface and one small generic base class, so the question "is this the thing we said we would not build?" is fair and deserves a short, direct answer.

## What exists (all of it)
```csharp
// Application/Abstractions/Repositories/IReadRepository.cs
public interface IReadRepository<TEntity, in TId> where TEntity : class
{
    Task<TEntity?> GetByIdAsync(TId id, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> ListAllAsync(CancellationToken ct = default);
}

// Infrastructure/Mock/InMemoryRepositoryBase.cs  (in-memory store only)
public abstract class InMemoryRepositoryBase<TEntity, TId> : IReadRepository<TEntity, TId> { /* 2 methods + abstract Snapshot() */ }
```
- Exactly **two read methods**. No `Add`, `Update`, `Remove`, no `IQueryable`, no `Expression<Func<...>>` parameters, no specifications, no unit of work, no paging abstraction.
- Every use-case need that is not "by id" or "all" is a **named, purposeful method on a specific interface**: `ITechnicianRepository.ListActiveBySkillAsync`, `IServiceBayRepository.ListActiveByTypeAsync`, `IAppointmentRepository.ListConfirmedOverlappingAsync` / `ListConfirmedForVehicleOverlappingAsync`, `IVehicleRepository.ListByCustomerAsync`, `IDealershipRepository.ListPageAsync`. These carry the business meaning (and the SQL shape) that a generic `Find(predicate)` would hide.
- Writes do **not** go through it. Booking has its own transaction port (`IBookingSession`, one attempt = one transaction) and cancel has `IAppointmentWriter`.
- `InMemoryRepositoryBase` exists only to avoid copying the same two one-line methods into seven in-memory classes. PostgreSQL repositories implement their interfaces directly (`PostgresServiceTypeRepository : IReadRepository<ServiceType, Guid>`, ...) and share no base class: the generic part is *not* part of the persistence design, only of the test/demo store.
- The generic interface is what lets the use-case handlers depend on "something that can load a dealership/customer/service type by id" without a one-method interface per entity (`IReadRepository<Dealership, Guid>`, `<Customer, Guid>`, `<ServiceType, Guid>` are injected as-is).

## Decision
Keep `IReadRepository` and `InMemoryRepositoryBase` as they are. They are a **two-method convenience for reference data**, not a repository framework.

## What would turn it into a framework (and would then be rejected)
Any one of these changes the answer; if one is proposed, this ADR must be superseded or the change refused:
1. Write methods on the generic interface (`Add`, `Update`, `Delete`, `SaveChanges`) or a generic unit of work.
2. Query composition through the abstraction: `IQueryable<T>`, `Expression<Func<T, bool>>`, specification objects, generic `Find`/`Where`/`Include`.
3. A generic base class in `Infrastructure` that the PostgreSQL repositories also have to derive from, or reflection/convention-based registration of repositories.
4. Replacing a named method (`ListActiveBySkillAsync`) with a generic call plus a predicate, so business meaning leaves the interface.
5. Generic paging/sorting/filtering helpers shared by all entities.

## Consequences
- (+) Handlers stay small and explicit; each data access the use case needs has a name that can be explained and tested.
- (+) No new package, no mapper, no mediator; Domain and Application keep 0 NuGet references.
- (−) A reader who sees `IReadRepository<,>` may assume more than it offers; this ADR is the answer.
- (−) A new entity that needs only "by id" reuses the interface; one that needs anything else gets its own named interface (the current pattern).
