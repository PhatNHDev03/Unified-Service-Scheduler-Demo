using System.Buffers.Text;

namespace Keyloop.Scheduler.Application.Common.Pagination;

public static class DealershipCursor
{
    private const int GuidByteLength = 16;

    public static string Encode(Guid id)
    {
        Span<byte> bytes = stackalloc byte[GuidByteLength];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        return Base64Url.EncodeToString(bytes);
    }

    public static bool TryDecode(string? cursor, out Guid afterId)
    {
        afterId = Guid.Empty;
        // TryDecodeFromChars still throws FormatException on illegal characters, so validate first.
        if (string.IsNullOrWhiteSpace(cursor) || !Base64Url.IsValid(cursor))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[GuidByteLength];
        if (!Base64Url.TryDecodeFromChars(cursor, bytes, out var written) || written != GuidByteLength)
        {
            return false;
        }

        afterId = new Guid(bytes, bigEndian: true);
        return true;
    }
}
