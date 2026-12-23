using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class Technician : Entity<Guid>
{
    private readonly HashSet<Guid> _skillIds;

    public Technician(Guid id, Guid dealershipId, string name, IEnumerable<Guid> skillIds, bool isActive = true)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        DealershipId = Guard.NotEmpty(dealershipId, nameof(dealershipId));
        Name = Guard.NotBlank(name, nameof(name));
        _skillIds = [.. skillIds.Select(skillId => Guard.NotEmpty(skillId, nameof(skillIds)))];
        IsActive = isActive;
    }

    public Guid DealershipId { get; }

    public string Name { get; }

    public bool IsActive { get; }

    public IReadOnlySet<Guid> SkillIds => _skillIds;

    public bool HasSkill(Guid skillId) => _skillIds.Contains(skillId);
}
