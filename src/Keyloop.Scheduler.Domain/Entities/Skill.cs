using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class Skill : Entity<Guid>
{
    public Skill(Guid id, string name)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Name = Guard.NotBlank(name, nameof(name));
    }

    public string Name { get; }
}
