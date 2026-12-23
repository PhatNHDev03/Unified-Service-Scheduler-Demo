using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class Customer : Entity<Guid>
{
    public Customer(Guid id, string name, string email, string phone)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Name = Guard.NotBlank(name, nameof(name));
        Email = Guard.NotBlank(email, nameof(email));
        Phone = Guard.NotBlank(phone, nameof(phone));
    }

    public string Name { get; }

    public string Email { get; }

    public string Phone { get; }
}
