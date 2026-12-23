using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class Dealership : AuditableEntity<Guid>
{
    public Dealership(
        Guid id,
        string name,
        string address,
        string timeZone,
        TimeOnly openTime,
        TimeOnly closeTime,
        DateTimeOffset createdAtUtc,
        bool isActive = true,
        DateTimeOffset? updatedAtUtc = null,
        string? createdBy = null,
        string? updatedBy = null)
        : base(id, createdAtUtc, updatedAtUtc, createdBy, updatedBy)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Id must not be empty.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZone);

        if (closeTime <= openTime)
        {
            throw new ArgumentException("CloseTime must be later than OpenTime.", nameof(closeTime));
        }

        // Every local-time calculation (opening window, local day, grid) looks the zone up; fail here, once, with a clear
        // message, instead of a TimeZoneNotFoundException deep inside a request later (audit 003-4).
        RequireKnownTimeZone(timeZone.Trim());

        Name = name.Trim();
        Address = address.Trim();
        TimeZone = timeZone.Trim();
        OpenTime = openTime;
        CloseTime = closeTime;
        IsActive = isActive;
    }

    public string Name { get; }

    public string Address { get; }

    public string TimeZone { get; }

    public TimeOnly OpenTime { get; }

    public TimeOnly CloseTime { get; }

    public bool IsActive { get; }

    public static Dealership CreateNew(
        string name,
        string address,
        string timeZone,
        TimeOnly openTime,
        TimeOnly closeTime,
        DateTimeOffset createdAtUtc,
        bool isActive = true,
        string? createdBy = null)
    {
        // The caller passes "now" (from IClock): the Domain never reads the system clock (audit 001-9).
        var timestampUtc = createdAtUtc.ToUniversalTime();
        var id = Guid.CreateVersion7(timestampUtc);
        return new Dealership(
            id,
            name,
            address,
            timeZone,
            openTime,
            closeTime,
            timestampUtc,
            isActive,
            updatedAtUtc: timestampUtc,
            createdBy: createdBy,
            updatedBy: createdBy);
    }

    private static void RequireKnownTimeZone(string timeZone)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            throw new ArgumentException($"'{timeZone}' is not a known IANA time zone (for example Europe/London).", nameof(timeZone), ex);
        }
    }
}
