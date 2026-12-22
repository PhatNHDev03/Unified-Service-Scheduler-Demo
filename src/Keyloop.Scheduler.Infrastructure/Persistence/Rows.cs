namespace Keyloop.Scheduler.Infrastructure.Persistence;

// Persistence models: plain data holders shaped like the tables. EF maps these, never the domain entities, so Domain
// keeps its rich constructors and read-only collections. Mappers.cs converts both ways.

public sealed class DealershipRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public string Address { get; set; } = null!;

    public string TimeZone { get; set; } = null!;

    public TimeOnly OpenTime { get; set; }

    public TimeOnly CloseTime { get; set; }

    public bool IsActive { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
}

public sealed class SkillRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = null!;
}

public sealed class ServiceTypeRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public int DurationMinutes { get; set; }

    public Guid RequiredSkillId { get; set; }

    public string RequiredBayType { get; set; } = null!;
}

public sealed class TechnicianRow
{
    public Guid Id { get; set; }

    public Guid DealershipId { get; set; }

    public string Name { get; set; } = null!;

    public bool IsActive { get; set; }

    public List<TechnicianSkillRow> Skills { get; set; } = [];
}

public sealed class TechnicianSkillRow
{
    public Guid TechnicianId { get; set; }

    public Guid SkillId { get; set; }
}

public sealed class ServiceBayRow
{
    public Guid Id { get; set; }

    public Guid DealershipId { get; set; }

    public string Name { get; set; } = null!;

    public string BayType { get; set; } = null!;

    public bool IsActive { get; set; }
}

public sealed class CustomerRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string Phone { get; set; } = null!;
}

public sealed class VehicleRow
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public string Vin { get; set; } = null!;

    public string Make { get; set; } = null!;

    public string Model { get; set; } = null!;

    public int Year { get; set; }
}

public sealed class AppointmentRow
{
    public Guid Id { get; set; }

    public Guid DealershipId { get; set; }

    public Guid CustomerId { get; set; }

    public Guid VehicleId { get; set; }

    public Guid ServiceTypeId { get; set; }

    public Guid TechnicianId { get; set; }

    public Guid ServiceBayId { get; set; }

    public DateTimeOffset StartUtc { get; set; }

    public DateTimeOffset EndUtc { get; set; }

    public string Status { get; set; } = null!;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }
}

/// <summary>Result row of the "free technicians with their daily load" query.</summary>
public sealed class TechnicianLoadRow
{
    public Guid TechnicianId { get; set; }

    public int ConfirmedCount { get; set; }

    public int SkillCount { get; set; }
}

/// <summary>Result row of the "who holds this idempotency key" query.</summary>
public sealed class IdempotencyRow
{
    public string RequestHash { get; set; } = null!;

    public string? ResponseBody { get; set; }
}
