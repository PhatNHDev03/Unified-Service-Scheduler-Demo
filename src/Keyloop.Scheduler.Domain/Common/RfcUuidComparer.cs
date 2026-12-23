namespace Keyloop.Scheduler.Domain.Common;

/// <summary>
/// Orders UUIDs by their 16 unsigned RFC 9562 big-endian bytes, matching PostgreSQL <c>uuid</c> B-tree order.
/// </summary>
public sealed class RfcUuidComparer : IComparer<Guid>
{
    public static readonly RfcUuidComparer Instance = new();

    public int Compare(Guid x, Guid y)
    {
        Span<byte> xBytes = stackalloc byte[16];
        Span<byte> yBytes = stackalloc byte[16];
        x.TryWriteBytes(xBytes, bigEndian: true, out _);
        y.TryWriteBytes(yBytes, bigEndian: true, out _);
        return xBytes.SequenceCompareTo(yBytes);
    }
}
