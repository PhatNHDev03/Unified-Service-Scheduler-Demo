using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class ServiceBay : Entity<Guid>
{
    public ServiceBay(Guid id, Guid dealershipId, string name, BayType bayType, bool isActive = true)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        DealershipId = Guard.NotEmpty(dealershipId, nameof(dealershipId));
        Name = Guard.NotBlank(name, nameof(name));
        BayType = Guard.Defined(bayType, nameof(bayType));
        IsActive = isActive;
    }

    public Guid DealershipId { get; }

    public string Name { get; }

    public BayType BayType { get; }

    public bool IsActive { get; }
}
