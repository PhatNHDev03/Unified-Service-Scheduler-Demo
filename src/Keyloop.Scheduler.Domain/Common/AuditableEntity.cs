namespace Keyloop.Scheduler.Domain.Common;

public abstract class AuditableEntity<TId> : Entity<TId> where TId : notnull
{
    protected AuditableEntity(
        TId id,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? updatedAtUtc,
        string? createdBy,
        string? updatedBy)
    {
        var created = createdAtUtc.ToUniversalTime();
        var updated = (updatedAtUtc ?? createdAtUtc).ToUniversalTime();
        if (updated < created)
        {
            throw new ArgumentException("UpdatedAtUtc must not be earlier than CreatedAtUtc.", nameof(updatedAtUtc));
        }

        Id = id;
        CreatedAtUtc = created;
        UpdatedAtUtc = updated;
        CreatedBy = createdBy?.Trim();
        UpdatedBy = updatedBy?.Trim();
    }

    public DateTimeOffset CreatedAtUtc { get; protected set; }

    public DateTimeOffset UpdatedAtUtc { get; protected set; }

    public string? CreatedBy { get; protected set; }

    public string? UpdatedBy { get; protected set; }
}
