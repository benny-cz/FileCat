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
        if (input.CanSeek && input.Length > ReadLimit) return null;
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
