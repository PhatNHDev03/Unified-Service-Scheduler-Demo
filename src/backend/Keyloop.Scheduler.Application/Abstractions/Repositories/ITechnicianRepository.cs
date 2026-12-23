using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface ITechnicianRepository : IReadRepository<Technician, Guid>
{
    /// <summary>Active technicians of one dealership who hold the given skill, ordered by id.</summary>
    Task<IReadOnlyList<Technician>> ListActiveBySkillAsync(
        Guid dealershipId,
        Guid skillId,
        CancellationToken ct = default);
}
