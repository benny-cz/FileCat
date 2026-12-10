using System.Buffers.Binary;

namespace FileCat.Core.Archives.Cab;

internal static class CabChecksum
{
    internal static uint Compute(ReadOnlySpan<byte> afterCsum, ReadOnlySpan<byte> payload) // C-CAB-CSUM
        => Fold(afterCsum, Fold(payload, 0));

    private static uint Fold(ReadOnlySpan<byte> bytes, uint checksum)
    {
        while (bytes.Length >= sizeof(uint))
        {
            checksum ^= BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            bytes = bytes[sizeof(uint)..];
        }
        uint tail = 0;
        foreach (byte value in bytes) tail = (tail << 8) | value;
        return checksum ^ tail;
    }
}
