using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Postgres;

// Read side on PostgreSQL. Each class mirrors its in-memory twin (same ordering by id) so both stores behave alike.
// Concrete classes on purpose: no generic repository framework (architecture rules).

public sealed class PostgresDealershipRepository : IDealershipRepository
{
    private readonly SchedulerDbContext _db;

    public PostgresDealershipRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<Dealership?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.Dealerships.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<Dealership>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.Dealerships.AsNoTracking().OrderBy(d => d.Id).ToListAsync(ct)).Select(d => d.ToDomain()).ToList();

    public async Task<IReadOnlyList<Dealership>> ListPageAsync(
        int take,
        Guid? afterId,
        bool? isActive,
        CancellationToken ct = default)
    {
        var query = _db.Dealerships.AsNoTracking().AsQueryable();

        if (isActive.HasValue)
        {
            query = query.Where(d => d.IsActive == isActive.Value);
        }

        if (afterId.HasValue)
        {
            query = query.Where(d => d.Id.CompareTo(afterId.Value) > 0);
        }

        var rows = await query.OrderBy(d => d.Id).Take(take).ToListAsync(ct);
        return rows.Select(d => d.ToDomain()).ToList();
    }
}

public sealed class PostgresServiceTypeRepository : IReadRepository<ServiceType, Guid>
{
    private readonly SchedulerDbContext _db;

    public PostgresServiceTypeRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<ServiceType?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.ServiceTypes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<ServiceType>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.ServiceTypes.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct)).Select(s => s.ToDomain()).ToList();
}

public sealed class PostgresCustomerRepository : IReadRepository<Customer, Guid>
{
    private readonly SchedulerDbContext _db;

    public PostgresCustomerRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<Customer?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<Customer>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.Customers.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct)).Select(c => c.ToDomain()).ToList();
}

public sealed class PostgresVehicleRepository : IVehicleRepository
{
    private readonly SchedulerDbContext _db;

    public PostgresVehicleRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<Vehicle?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<Vehicle>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.Vehicles.AsNoTracking().OrderBy(v => v.Id).ToListAsync(ct)).Select(v => v.ToDomain()).ToList();

    public async Task<IReadOnlyList<Vehicle>> ListByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        (await _db.Vehicles.AsNoTracking().Where(v => v.CustomerId == customerId).OrderBy(v => v.Id).ToListAsync(ct))
        .Select(v => v.ToDomain())
        .ToList();
}

public sealed class PostgresTechnicianRepository : ITechnicianRepository
{
    private readonly SchedulerDbContext _db;

    public PostgresTechnicianRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<Technician?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.Technicians.AsNoTracking().Include(t => t.Skills).FirstOrDefaultAsync(t => t.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<Technician>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.Technicians.AsNoTracking().Include(t => t.Skills).OrderBy(t => t.Id).ToListAsync(ct))
        .Select(t => t.ToDomain())
        .ToList();

    public async Task<IReadOnlyList<Technician>> ListActiveBySkillAsync(
        Guid dealershipId,
        Guid skillId,
        CancellationToken ct = default) =>
        (await _db.Technicians.AsNoTracking()
            .Include(t => t.Skills)
            .Where(t => t.DealershipId == dealershipId && t.IsActive && t.Skills.Any(s => s.SkillId == skillId))
            .OrderBy(t => t.Id)
            .ToListAsync(ct))
        .Select(t => t.ToDomain())
        .ToList();
}

public sealed class PostgresServiceBayRepository : IServiceBayRepository
{
    private readonly SchedulerDbContext _db;

    public PostgresServiceBayRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<ServiceBay?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.ServiceBays.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<ServiceBay>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.ServiceBays.AsNoTracking().OrderBy(b => b.Id).ToListAsync(ct)).Select(b => b.ToDomain()).ToList();

    public async Task<IReadOnlyList<ServiceBay>> ListActiveByTypeAsync(
        Guid dealershipId,
        BayType bayType,
        CancellationToken ct = default)
    {
        var type = bayType.ToString();
        var rows = await _db.ServiceBays.AsNoTracking()
            .Where(b => b.DealershipId == dealershipId && b.IsActive && b.BayType == type)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);
        return rows.Select(b => b.ToDomain()).ToList();
    }
}

public sealed class PostgresAppointmentRepository : IAppointmentRepository
{
    private readonly SchedulerDbContext _db;

    public PostgresAppointmentRepository(SchedulerDbContext db)
    {
        _db = db;
    }

    public async Task<Appointment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await _db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct))?.ToDomain();

    public async Task<IReadOnlyList<Appointment>> ListAllAsync(CancellationToken ct = default) =>
        (await _db.Appointments.AsNoTracking().OrderBy(a => a.StartUtc).ToListAsync(ct)).Select(a => a.ToDomain()).ToList();

    // The overlap predicate is written as tstzrange && so PostgreSQL can use the partial GiST indexes (HLD §4, §5.1).
    public async Task<IReadOnlyList<Appointment>> ListConfirmedOverlappingAsync(
        Guid dealershipId,
        TimeSlot window,
        CancellationToken ct = default)
    {
        var rows = await _db.Appointments
            .FromSql($"""
                SELECT * FROM appointments
                WHERE dealership_id = {dealershipId}
                  AND status = 'Confirmed'
                  AND tstzrange(start_utc, end_utc, '[)') && tstzrange({window.Start}, {window.End}, '[)')
                ORDER BY start_utc
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        return rows.Select(a => a.ToDomain()).ToList();
    }

    // Same predicate for one vehicle across all dealerships (the vehicle exclusion constraint is global).
    public async Task<IReadOnlyList<Appointment>> ListConfirmedForVehicleOverlappingAsync(
        Guid vehicleId,
        TimeSlot window,
        CancellationToken ct = default)
    {
        var rows = await _db.Appointments
            .FromSql($"""
                SELECT * FROM appointments
                WHERE vehicle_id = {vehicleId}
                  AND status = 'Confirmed'
                  AND tstzrange(start_utc, end_utc, '[)') && tstzrange({window.Start}, {window.End}, '[)')
                ORDER BY start_utc
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        return rows.Select(a => a.ToDomain()).ToList();
    }
}

public sealed class PostgresAppointmentWriter : IAppointmentWriter
{
    private readonly SchedulerDbContext _db;

    public PostgresAppointmentWriter(SchedulerDbContext db)
    {
        _db = db;
    }

    // One conditional UPDATE: no transaction, no retry. A second cancel finds no Confirmed row and changes nothing.
    // The exclusion constraints only cover Confirmed rows, so the technician, bay and vehicle are free at commit.
    public async Task CancelAsync(Appointment cancelled, CancellationToken ct = default)
    {
        var cancelledAt = cancelled.CancelledAtUtc!.Value;
        await _db.Appointments
            .Where(a => a.Id == cancelled.Id && a.Status == nameof(AppointmentStatus.Confirmed))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.Status, nameof(AppointmentStatus.Cancelled))
                    .SetProperty(a => a.CancelledAt, cancelledAt),
                ct);
    }
}
