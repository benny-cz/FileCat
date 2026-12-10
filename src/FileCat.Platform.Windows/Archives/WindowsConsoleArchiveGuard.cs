using System.Buffers.Binary;

namespace FileCat.Platform.Windows.Archives;

/// <summary>Refuse a missing or console apphost as an AppContainer archive worker before staging.</summary>
internal static class WindowsConsoleArchiveGuard
{
    private const string Refusal = "Windows archive writing needs its paired windowless worker apphost. " +
        "The worker image is missing, unreadable, or is a console executable.";

    internal static string? Problem(string image)
    {
        try
        {
            using var file = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> dos = stackalloc byte[64];
            file.ReadExactly(dos);
            if (dos[0] != 'M' || dos[1] != 'Z') return Refusal;
            int peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3c..]);
            if (peOffset < 64 || peOffset > 1 << 20 || file.Length - peOffset < 24 + 70) return Refusal;
            file.Position = peOffset;
            Span<byte> pe = stackalloc byte[24 + 70];
            file.ReadExactly(pe);
            if (pe[0] != 'P' || pe[1] != 'E' || pe[2] != 0 || pe[3] != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(pe[20..]) < 70 ||
                BinaryPrimitives.ReadUInt16LittleEndian(pe[24..]) is not (0x10b or 0x20b)) return Refusal;
            // IMAGE_OPTIONAL_HEADER.Subsystem is at offset 68 for both PE32 and PE32+.
            return BinaryPrimitives.ReadUInt16LittleEndian(pe[(24 + 68)..]) == 2 ? null : Refusal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return Refusal; }
    }
}
