using System.Buffers.Binary;

namespace FileCat.Core.State;

/// <summary>Bounded apphost binding inspection shared by the desktop and terminal legacy census.</summary>
public static class FileCatProcessImage
{
    // Electron and native tooling apphosts commonly exceed 64 MiB. An incomplete inspection is unknown.
    public const int ReadLimit = 512 * 1024 * 1024;

    public static bool? IsFileCatAppHost(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        // Published apphosts bind this NUL-terminated relative assembly path even when renamed.
        ReadOnlySpan<byte> desktopBinding = "FileCat.dll\0"u8;
        ReadOnlySpan<byte> terminalBinding = "filecat-tui.dll\0"u8;
        // An ELF image is judged by its writable loaded segments alone (IsFileCatElfAppHost), whatever its size: a program or
        // AppImage past ReadLimit is answered in a few kilobytes instead of staying unknown, which refused Linux disk
        // recovery while one ran. Anything else, and an ELF image that cannot be read as one, by the whole file.
        if (input.CanSeek)
        {
            if (IsFileCatElfAppHost(input) is { } elf) return elf;
            if (input.Length > ReadLimit) return null;
            input.Seek(0, SeekOrigin.Begin);
        }
        byte[] buffer = new byte[8192 + terminalBinding.Length + 1];
        int carry = 0, total = 0;
        while (total < ReadLimit)
        {
            int count = input.Read(buffer, carry, Math.Min(8192, ReadLimit - total));
            if (count == 0) return false;
            total += count;
            var data = buffer.AsSpan(0, carry + count);
            if (ContainsAppHostBinding(data, desktopBinding, total == count) ||
                ContainsAppHostBinding(data, terminalBinding, total == count)) return true;
            carry = Math.Min(terminalBinding.Length + 1, data.Length);
            data[^carry..].CopyTo(buffer);
        }
        return input.ReadByte() < 0 ? false : null;
    }

    /// <summary>The largest writable data section read from one image; an apphost's is a few kilobytes.</summary>
    public const int PeDataSectionLimit = 64 * 1024 * 1024;

    /// <summary>
    /// A .NET apphost keeps its entry binding in a writable initialized-data section (the apphost template's static
    /// placeholder array, in .data). Reading only such sections classifies a large unrelated program (Electron apps exceed
    /// 100 MiB) without reading it whole. Null when the file is not a well-formed PE image or a section is out of bounds;
    /// the caller then falls back to <see cref="IsFileCatAppHost(Stream)"/>.
    /// </summary>
    public static bool? IsFileCatPeAppHost(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanSeek) return null;
        long length = input.Length;
        Span<byte> dos = stackalloc byte[64];
        if (length < 64 || !ReadAt(input, 0, dos) || dos[0] != (byte)'M' || dos[1] != (byte)'Z') return null;
        int peOffset = BitConverter.ToInt32(dos[0x3c..]);
        Span<byte> coff = stackalloc byte[24];
        if (peOffset < 64 || peOffset > 1 << 20 || !ReadAt(input, peOffset, coff) ||
            coff[0] != (byte)'P' || coff[1] != (byte)'E' || coff[2] != 0 || coff[3] != 0) return null;
        int sections = BitConverter.ToUInt16(coff[6..]);
        int optionalHeader = BitConverter.ToUInt16(coff[20..]);
        if (sections is 0 or > 96) return null;
        byte[] table = new byte[sections * 40];
        if (!ReadAt(input, peOffset + 24L + optionalHeader, table)) return null;
        ReadOnlySpan<byte> desktopBinding = "FileCat.dll\0"u8;
        ReadOnlySpan<byte> terminalBinding = "filecat-tui.dll\0"u8;
        for (int i = 0; i < sections; i++)
        {
            var entry = table.AsSpan(i * 40, 40);
            uint characteristics = BitConverter.ToUInt32(entry[36..]);
            // IMAGE_SCN_CNT_INITIALIZED_DATA and IMAGE_SCN_MEM_WRITE, without IMAGE_SCN_MEM_EXECUTE.
            if ((characteristics & 0x40) == 0 || (characteristics & 0x80000000) == 0 || (characteristics & 0x20000000) != 0)
                continue;
            uint rawSize = BitConverter.ToUInt32(entry[16..]);
            uint rawPointer = BitConverter.ToUInt32(entry[20..]);
            if (rawSize == 0) continue;
            if (rawSize > PeDataSectionLimit || rawPointer + (long)rawSize > length) return null;
            byte[] data = new byte[rawSize];
            if (!ReadAt(input, rawPointer, data)) return null;
            if (ContainsAppHostBinding(data, desktopBinding, firstRead: true) ||
                ContainsAppHostBinding(data, terminalBinding, firstRead: true)) return true;
        }
        return false;
    }

    /// <summary>
    /// The most bytes read from one ELF image's writable loaded segments together; an apphost's are a few kilobytes. The
    /// segments may overlap, so each one's bounds alone would let a crafted image make the census read gigabytes.
    /// </summary>
    public const int ElfDataSegmentLimit = 64 * 1024 * 1024;

    /// <summary>
    /// The ELF counterpart of <see cref="IsFileCatPeAppHost"/>: a Linux apphost keeps its entry binding in a writable
    /// loaded segment (the template's placeholder array, in .data), so only those segments are read. What follows the
    /// loaded image is not the program: an AppImage's runtime carries its squashfs there, and zstd can leave FileCat's own
    /// "FileCat.dll\0" literal readable in it. The whole-file scan then took the runtime, FileCat's parent for the whole
    /// session, for an older FileCat outside the launch guard and refused every start of that AppImage (the CI build of
    /// 1.2.0-dev.119). Null when the file is not a well-formed 64-bit little-endian ELF image, a segment lies outside it or
    /// the segments exceed <see cref="ElfDataSegmentLimit"/> together;
    /// <see cref="IsFileCatAppHost(Stream)"/> then scans the whole file.
    /// </summary>
    public static bool? IsFileCatElfAppHost(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanSeek) return null;
        long length = input.Length;
        Span<byte> header = stackalloc byte[64];
        // ELFCLASS64 and ELFDATA2LSB: every architecture FileCat ships (x86-64, AArch64).
        if (length < 64 || !ReadAt(input, 0, header) || !header[..4].SequenceEqual("\u007fELF"u8) || header[4] != 2 || header[5] != 1)
            return null;
        long table = BinaryPrimitives.ReadInt64LittleEndian(header[0x20..]);
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[0x36..]), entries = BinaryPrimitives.ReadUInt16LittleEndian(header[0x38..]);
        if (entrySize < 56 || entries is 0 or > 512 || table < 64 || table > length - (long)entrySize * entries) return null;
        byte[] headers = new byte[entrySize * entries];
        if (!ReadAt(input, table, headers)) return null;
        // Every writable loaded segment (PT_LOAD with PF_W) inside the file, and within the budget together, before any is read.
        var segments = new List<(long Offset, long Size)>();
        long total = 0;
        for (int i = 0; i < entries; i++)
        {
            var entry = headers.AsSpan(i * entrySize, 56);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != 1 || (BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) & 2) == 0)
                continue;
            long offset = BinaryPrimitives.ReadInt64LittleEndian(entry[8..]), size = BinaryPrimitives.ReadInt64LittleEndian(entry[32..]);
            if (size == 0) continue;
            if (offset < 0 || size < 0 || size > ElfDataSegmentLimit - total || offset > length - size) return null;
            total += size;
            segments.Add((offset, size));
        }
        ReadOnlySpan<byte> desktopBinding = "FileCat.dll\0"u8;
        ReadOnlySpan<byte> terminalBinding = "filecat-tui.dll\0"u8;
        foreach (var (offset, size) in segments)
        {
            byte[] data = new byte[size];
            if (!ReadAt(input, offset, data)) return null;
            if (ContainsAppHostBinding(data, desktopBinding, firstRead: true) ||
                ContainsAppHostBinding(data, terminalBinding, firstRead: true)) return true;
        }
        return false;
    }

    private static bool ReadAt(Stream input, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset + buffer.Length > input.Length) return false;
        input.Seek(offset, SeekOrigin.Begin);
        input.ReadExactly(buffer);
        return true;
    }

    private static bool ContainsAppHostBinding(ReadOnlySpan<byte> data, ReadOnlySpan<byte> binding, bool firstRead)
    {
        int start = 0, offset;
        while ((offset = data[start..].IndexOf(binding)) >= 0)
        {
            offset += start;
            if (offset == 0 && firstRead || offset > 0 && data[offset - 1] is 0 or (byte)'/' or (byte)'\\')
                return true;
            start = offset + 1;
        }
        return false;
    }
}
