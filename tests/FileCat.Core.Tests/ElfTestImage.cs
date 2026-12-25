using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace FileCat.Tests;

/// <summary>
/// Writes a tiny static Linux program for this machine's architecture that waits until it is killed. Its writable loaded
/// segment holds the data given, where a .NET apphost keeps the name of the assembly it starts; trailing bytes follow
/// every segment, where no loader maps them and where an AppImage keeps its payload.
/// </summary>
internal static class ElfTestImage
{
    private const int HeaderSize = 64, EntrySize = 56, Entries = 3, CodeOffset = HeaderSize + Entries * EntrySize;
    private const int DataOffset = 0x1000;
    private const ulong TextAddress = 0x400000, DataAddress = 0x601000;
    private const uint Load = 1, GnuStack = 0x6474E551, Executable = 1, Writable = 2, Readable = 4;

    // The program waits in a system call that only a signal ends, and waits again after one.
    private static (ushort Machine, byte[] Code)? WaitingCode => RuntimeInformation.ProcessArchitecture switch
    {
        // loop: mov eax, 34 (pause); syscall; jmp loop
        Architecture.X64 => ((ushort)62, new byte[] { 0xB8, 0x22, 0x00, 0x00, 0x00, 0x0F, 0x05, 0xEB, 0xF7 }),
        // loop: x0-x4 = 0; x8 = 73 (ppoll: no descriptors, no timeout, no mask); svc #0; b loop
        Architecture.Arm64 => ((ushort)183, Words(0xD2800000, 0xD2800001, 0xD2800002, 0xD2800003, 0xD2800004, 0xD2800928,
            0xD4000001, 0x17FFFFF9)),
        _ => null,
    };

    /// <summary>A published apphost's binding as its data holds it: the assembly's name in a buffer of NULs.</summary>
    public static byte[] AppHostData(string assembly)
    {
        byte[] data = new byte[16 + 1025];
        Encoding.UTF8.GetBytes(assembly).CopyTo(data, 16);
        return data;
    }

    public static void WriteSleeper(string path, ReadOnlySpan<byte> data, ReadOnlySpan<byte> trailing = default)
    {
        var (machine, code) = WaitingCode ?? throw new PlatformNotSupportedException(
            $"No waiting test program is written for {RuntimeInformation.ProcessArchitecture}.");
        byte[] image = new byte[DataOffset + data.Length + trailing.Length];
        Span<byte> span = image;
        "\u007fELF"u8.CopyTo(span);
        span[4] = 2; // 64-bit
        span[5] = 1; // little-endian
        span[6] = 1; // ELF version 1
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 2); // a static executable
        BinaryPrimitives.WriteUInt16LittleEndian(span[18..], machine);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(span[24..], TextAddress + CodeOffset); // entry point
        BinaryPrimitives.WriteUInt64LittleEndian(span[32..], HeaderSize); // program headers
        BinaryPrimitives.WriteUInt16LittleEndian(span[52..], HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(span[54..], EntrySize);
        BinaryPrimitives.WriteUInt16LittleEndian(span[56..], Entries);
        // The headers and the code, read and executed; the data, read and written, on pages of its own even where pages
        // are 64 KiB; a stack that is not executed.
        Segment(span, 0, Load, Readable | Executable, 0, TextAddress, CodeOffset + code.Length);
        Segment(span, 1, Load, Readable | Writable, DataOffset, DataAddress, data.Length);
        Segment(span, 2, GnuStack, Readable | Writable, 0, 0, 0);
        code.CopyTo(span[CodeOffset..]);
        data.CopyTo(span[DataOffset..]);
        trailing.CopyTo(span[(DataOffset + data.Length)..]);
        File.WriteAllBytes(path, image);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Segment(Span<byte> image, int index, uint type, uint flags, ulong offset, ulong address, int size)
    {
        Span<byte> entry = image.Slice(HeaderSize + index * EntrySize, EntrySize);
        BinaryPrimitives.WriteUInt32LittleEndian(entry, type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], offset);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], address); // virtual
        BinaryPrimitives.WriteUInt64LittleEndian(entry[24..], address); // physical
        BinaryPrimitives.WriteUInt64LittleEndian(entry[32..], (ulong)size); // in the file
        BinaryPrimitives.WriteUInt64LittleEndian(entry[40..], (ulong)size); // in memory
        BinaryPrimitives.WriteUInt64LittleEndian(entry[48..], type == Load ? 0x10000UL : 16);
    }

    private static byte[] Words(params uint[] words)
    {
        byte[] bytes = new byte[words.Length * 4];
        for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
        return bytes;
    }
}
