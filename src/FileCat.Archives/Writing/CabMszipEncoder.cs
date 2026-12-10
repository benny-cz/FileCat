using System.Buffers.Binary;
using System.IO.Compression;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

internal static class CabMszipEncoder
{
    /// <summary>The largest payload FileCat writes for one frame (C-CAB-BLOCK-MSZIP-W): a stored block of 32,768 bytes.</summary>
    internal const int MaxBlock = CabFormat.FrameBytes + 7;

    /// <summary>The deflate level of a profile's level (C-MSZIP-LEVELS): 1 Fastest, 2 Optimal, 3 SmallestSize.</summary>
    internal static CompressionLevel Level(int level) => level switch
    {
        1 => CompressionLevel.Fastest,
        2 => CompressionLevel.Optimal,
        3 => CompressionLevel.SmallestSize,
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    internal static int EncodeFrame(ReadOnlySpan<byte> frame, int level, Span<byte> payload)
    {
        if (frame.Length is < 1 or > CabFormat.FrameBytes || payload.Length < MaxBlock || level is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(frame));
        using var compressed = new MemoryStream();
        using (var deflater = new DeflateStream(compressed, Level(level), leaveOpen: true))
            deflater.Write(frame);
        "CK"u8.CopyTo(payload);
        if (compressed.Length >= frame.Length + 5)
        {
            payload[2] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(payload[3..], (ushort)frame.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(payload[5..], (ushort)~frame.Length);
            frame.CopyTo(payload[7..]);
            return frame.Length + 7;
        }
        int size = checked((int)compressed.Length);
        compressed.GetBuffer().AsSpan(0, size).CopyTo(payload[2..]);
        return size + 2;
    }
}
