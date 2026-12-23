using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Infrastructure.Persistence;

/// <summary>Explicit row ↔ domain conversions. Boring on purpose: nothing is hidden in a mapping library.</summary>
internal static class Mappers
{
    public static Dealership ToDomain(this DealershipRow r) =>
        new(r.Id, r.Name, r.Address, r.TimeZone, r.OpenTime, r.CloseTime, r.CreatedAtUtc, r.IsActive,
            r.UpdatedAtUtc, r.CreatedBy, r.UpdatedBy);

    public static DealershipRow ToRow(this Dealership d) => new()
    {
        Id = d.Id,
        Name = d.Name,
        Address = d.Address,
        TimeZone = d.TimeZone,
        OpenTime = d.OpenTime,
        CloseTime = d.CloseTime,
        IsActive = d.IsActive,
        CreatedAtUtc = d.CreatedAtUtc,
        UpdatedAtUtc = d.UpdatedAtUtc,
        CreatedBy = d.CreatedBy,
        UpdatedBy = d.UpdatedBy,
    };

    public static Skill ToDomain(this SkillRow r) => new(r.Id, r.Name);

    public static SkillRow ToRow(this Skill s) => new() { Id = s.Id, Name = s.Name };

    public static ServiceType ToDomain(this ServiceTypeRow r) =>
        new(r.Id, r.Name, r.DurationMinutes, r.RequiredSkillId, Enum.Parse<BayType>(r.RequiredBayType));

    public static ServiceTypeRow ToRow(this ServiceType s) => new()
    {
        Id = s.Id,
        Name = s.Name,
        DurationMinutes = s.DurationMinutes,
        RequiredSkillId = s.RequiredSkillId,
        RequiredBayType = s.RequiredBayType.ToString(),
    };

    public static Technician ToDomain(this TechnicianRow r) =>
        new(r.Id, r.DealershipId, r.Name, r.Skills.Select(s => s.SkillId), r.IsActive);

    public static TechnicianRow ToRow(this Technician t) => new()
    {
        Id = t.Id,
        DealershipId = t.DealershipId,
        Name = t.Name,
        IsActive = t.IsActive,
        Skills = t.SkillIds.Select(skillId => new TechnicianSkillRow { TechnicianId = t.Id, SkillId = skillId }).ToList(),
    };

    public static ServiceBay ToDomain(this ServiceBayRow r) =>
        new(r.Id, r.DealershipId, r.Name, Enum.Parse<BayType>(r.BayType), r.IsActive);

    public static ServiceBayRow ToRow(this ServiceBay b) => new()
    {
        Id = b.Id,
        DealershipId = b.DealershipId,
        Name = b.Name,
        BayType = b.BayType.ToString(),
        IsActive = b.IsActive,
    };

    public static Customer ToDomain(this CustomerRow r) => new(r.Id, r.Name, r.Email, r.Phone);

    public static CustomerRow ToRow(this Customer c) => new() { Id = c.Id, Name = c.Name, Email = c.Email, Phone = c.Phone };

    public static Vehicle ToDomain(this VehicleRow r) => new(r.Id, r.CustomerId, r.Vin, r.Make, r.Model, r.Year);

    public static VehicleRow ToRow(this Vehicle v) => new()
    {
        Id = v.Id,
        CustomerId = v.CustomerId,
        Vin = v.Vin,
        Make = v.Make,
        Model = v.Model,
        Year = v.Year,
    };

    public static Appointment ToDomain(this AppointmentRow r) =>
        new(r.Id, r.DealershipId, r.CustomerId, r.VehicleId, r.ServiceTypeId, r.TechnicianId, r.ServiceBayId,
            new TimeSlot(r.StartUtc, r.EndUtc), Enum.Parse<AppointmentStatus>(r.Status), r.CreatedAt, r.CancelledAt);

    public static AppointmentRow ToRow(this Appointment a) => new()
    {
        Id = a.Id,
        DealershipId = a.DealershipId,
        CustomerId = a.CustomerId,
        VehicleId = a.VehicleId,
        ServiceTypeId = a.ServiceTypeId,
        TechnicianId = a.TechnicianId,
        ServiceBayId = a.ServiceBayId,
        StartUtc = a.Slot.Start,
        EndUtc = a.Slot.End,
        Status = a.Status.ToString(),
        CreatedAt = a.CreatedAtUtc,
        CancelledAt = a.CancelledAtUtc,
    };
}
