using System.Buffers.Binary;

namespace FileCat.Core.Archives.Cab;

internal sealed record CabSignatureArea(long Offset, int Length);

internal static class CabSignatureLocator
{
    internal const int MaxBytes = 4 * 1024 * 1024; // C-SIG-MAX

    internal static CabSignatureArea? Find(CabHeader header, long fileLength, out bool unreadable)
    {
        unreadable = false;
        ReadOnlySpan<byte> reserve = header.HeaderReserve.Span;
        if ((header.Flags & CabFormat.HasReserve) == 0 || reserve.Length < 20 ||
            !reserve[..4].SequenceEqual("\0\0\u0010\0"u8)) return null;
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(reserve[4..]);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(reserve[8..]);
        unreadable = offset != header.CbCabinet || length is < 2 or > MaxBytes || offset + length != fileLength;
        return unreadable ? null : new(offset, (int)length);
    }
}
