using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Domain.Entities;

/// <summary>Global across dealerships (A2): one fixed duration, one required skill, one required bay type.</summary>
public sealed class ServiceType : Entity<Guid>
{
    public ServiceType(Guid id, string name, int durationMinutes, Guid requiredSkillId, BayType requiredBayType)
    {
        if (durationMinutes <= 0)
        {
            throw new ArgumentException("DurationMinutes must be greater than zero.", nameof(durationMinutes));
        }

        Id = Guard.NotEmpty(id, nameof(id));
        Name = Guard.NotBlank(name, nameof(name));
        DurationMinutes = durationMinutes;
        RequiredSkillId = Guard.NotEmpty(requiredSkillId, nameof(requiredSkillId));
        RequiredBayType = Guard.Defined(requiredBayType, nameof(requiredBayType));
    }

    public string Name { get; }

    public int DurationMinutes { get; }

    public Guid RequiredSkillId { get; }

    public BayType RequiredBayType { get; }
}
