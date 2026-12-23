using System.Security.Cryptography;
using System.Text;

namespace Keyloop.Scheduler.Application.Appointments;

/// <summary>
/// SHA-256 of the canonical booking payload (HLD §6.2). The start is a UTC instant, so <c>…02:00:00Z</c> and
/// <c>…09:00:00+07:00</c> are the same request. The key itself is not part of the payload.
/// </summary>
public static class BookingRequestHash
{
    public static string Compute(BookAppointmentCommand command)
    {
        var canonical = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{command.DealershipId:D}|{command.CustomerId:D}|{command.VehicleId:D}|{command.ServiceTypeId:D}|{command.StartUtc.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
