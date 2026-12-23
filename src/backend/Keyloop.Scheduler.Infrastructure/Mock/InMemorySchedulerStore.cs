using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Infrastructure.Mock;

/// <summary>Thread-safe singleton RAM store standing in for PostgreSQL when no connection string is configured.</summary>
public sealed class InMemorySchedulerStore
{
    private readonly Lock _lock = new();
    private readonly List<Dealership> _dealerships;
    private readonly List<ServiceType> _serviceTypes;
    private readonly List<Vehicle> _vehicles;
    private readonly List<Technician> _technicians;
    private readonly List<ServiceBay> _serviceBays;
    private readonly List<Appointment> _appointments;
    private readonly List<IdempotencyRecord> _idempotency = [];
    private readonly List<Customer> _customers;

    /// <summary>The deterministic demo seed (spec 008). No appointments are seeded: they arrive with booking (spec 001).</summary>
    public InMemorySchedulerStore()
        : this(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            MockSeedData.CreateVehicles(),
            MockSeedData.CreateTechnicians(),
            MockSeedData.CreateServiceBays(),
            customers: MockSeedData.CreateCustomers())
    {
    }

    /// <summary>Custom data for test isolation; anything not passed starts empty (never silently seeded).</summary>
    public InMemorySchedulerStore(
        IEnumerable<Dealership> dealerships,
        IEnumerable<ServiceType>? serviceTypes = null,
        IEnumerable<Vehicle>? vehicles = null,
        IEnumerable<Technician>? technicians = null,
        IEnumerable<ServiceBay>? serviceBays = null,
        IEnumerable<Appointment>? appointments = null,
        IEnumerable<Customer>? customers = null)
    {
        _dealerships = [.. dealerships];
        _serviceTypes = [.. serviceTypes ?? []];
        _vehicles = [.. vehicles ?? []];
        _technicians = [.. technicians ?? []];
        _serviceBays = [.. serviceBays ?? []];
        _appointments = [.. appointments ?? []];
        _customers = [.. customers ?? []];
    }

    public IReadOnlyList<Dealership> SnapshotDealerships() => Snapshot(_dealerships);

    public IReadOnlyList<ServiceType> SnapshotServiceTypes() => Snapshot(_serviceTypes);

    public IReadOnlyList<Vehicle> SnapshotVehicles() => Snapshot(_vehicles);

    public IReadOnlyList<Technician> SnapshotTechnicians() => Snapshot(_technicians);

    public IReadOnlyList<ServiceBay> SnapshotServiceBays() => Snapshot(_serviceBays);

    public IReadOnlyList<Appointment> SnapshotAppointments() => Snapshot(_appointments);

    public IReadOnlyList<Customer> SnapshotCustomers() => Snapshot(_customers);

    /// <summary>
    /// Adds the appointment unless a <c>Confirmed</c> one overlaps it for the same technician, bay or vehicle.
    /// This is the in-memory twin of the PostgreSQL exclusion constraints: check and insert happen under one lock,
    /// so two racing callers can never both succeed. <paramref name="violatedConstraint"/> uses the PostgreSQL names.
    /// </summary>
    public bool TryAddAppointment(Appointment appointment, out string? violatedConstraint) =>
        TryAddAppointment(appointment, null, default, out violatedConstraint);

    /// <summary>
    /// Same, and when <paramref name="idempotency"/> is given the key is committed in the same lock (HLD §6.2: appointment and
    /// key commit together). A key another request committed first is reported as <see cref="BookingConstraints.IdempotencyKey"/>.
    /// </summary>
    public bool TryAddAppointment(
        Appointment appointment,
        IdempotencyRecord? idempotency,
        DateTimeOffset nowUtc,
        out string? violatedConstraint)
    {
        lock (_lock)
        {
            if (idempotency is not null)
            {
                _idempotency.RemoveAll(r => r.CustomerId == idempotency.CustomerId && r.Key == idempotency.Key && r.ExpiresAtUtc <= nowUtc);
                if (_idempotency.Any(r => r.CustomerId == idempotency.CustomerId && r.Key == idempotency.Key))
                {
                    violatedConstraint = BookingConstraints.IdempotencyKey;
                    return false;
                }
            }

            if (appointment.Status == AppointmentStatus.Confirmed)
            {
                var overlapping = _appointments
                    .Where(a => a.Status == AppointmentStatus.Confirmed && a.Slot.Overlaps(appointment.Slot))
                    .ToList();

                violatedConstraint =
                    overlapping.Any(a => a.TechnicianId == appointment.TechnicianId) ? BookingConstraints.Technician
                    : overlapping.Any(a => a.ServiceBayId == appointment.ServiceBayId) ? BookingConstraints.Bay
                    : overlapping.Any(a => a.VehicleId == appointment.VehicleId) ? BookingConstraints.Vehicle
                    : null;

                if (violatedConstraint is not null)
                {
                    return false;
                }
            }

            _appointments.Add(appointment);
            if (idempotency is not null)
            {
                _idempotency.Add(idempotency);
            }

            violatedConstraint = null;
            return true;
        }
    }

    /// <summary>
    /// Replaces the stored appointment with the same id by <paramref name="cancelled"/>, but only while the stored one is
    /// still Confirmed (the in-memory twin of <c>UPDATE ... WHERE status = 'Confirmed'</c>). Returns whether a row changed.
    /// </summary>
    public bool TryCancelAppointment(Appointment cancelled)
    {
        lock (_lock)
        {
            var index = _appointments.FindIndex(a => a.Id == cancelled.Id && a.Status == AppointmentStatus.Confirmed);
            if (index < 0)
            {
                return false;
            }

            _appointments[index] = cancelled;
            return true;
        }
    }

    /// <summary>The unexpired record for <c>(customerId, key)</c>, or null.</summary>
    public IdempotencyRecord? FindIdempotencyRecord(Guid customerId, string key, DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            return _idempotency.FirstOrDefault(r => r.CustomerId == customerId && r.Key == key && r.ExpiresAtUtc > nowUtc);
        }
    }

    private List<T> Snapshot<T>(List<T> source)
    {
        lock (_lock)
        {
            return [.. source];
        }
    }
}
