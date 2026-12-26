using System.Buffers.Binary;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// Whether a process image is a FileCat apphost, for ELF images: the binding counts only in a writable loaded segment.
/// A FileCat AppImage's runtime process has the whole AppImage as its image, and zstd left FileCat's own "FileCat.dll\0"
/// literal readable in the squashfs of the CI build of 1.2.0-dev.119: every start of that AppImage was refused as an
/// older FileCat outside the launch guard.
/// </summary>
public sealed class FileCatProcessImageTests
{
    private const uint Load = 1, Execute = 1, Write = 2, Read = 4;

    [Fact]
    public void An_ELF_image_counts_the_binding_only_in_a_writable_loaded_segment()
    {
        // Read-only code at 0x1000, writable data at 0x2000, and room after the loaded image, where an AppImage's runtime
        // carries its squashfs.
        byte[] image = Elf(0x4000, (Load, Read | Execute, 0x1000, 0x800), (Load, Read | Write, 0x2000, 0x400));
        Assert.False(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(image)));
        Assert.False(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(image)));

        foreach (byte[] binding in new[] { "\0FileCat.dll\0"u8.ToArray(), "/filecat-tui.dll\0"u8.ToArray() })
        {
            byte[] apphost = (byte[])image.Clone();
            binding.CopyTo(apphost, 0x2100);
            Assert.True(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(apphost)));
            Assert.True(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(apphost)));
        }

        // In read-only code, and in the payload after the loaded image.
        foreach (int outside in new[] { 0x1100, 0x3000 })
        {
            byte[] other = (byte[])image.Clone();
            "\0\0FileCat.dll\0"u8.CopyTo(other.AsSpan(outside));
            Assert.False(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(other)));
            Assert.False(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(other)));
            // The whole-file scan, which still judges anything that is not an ELF image, finds it there.
            other[0] = 0;
            Assert.True(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(other)));
        }
    }

    [Fact]
    public void A_malformed_ELF_image_or_another_format_is_left_to_the_whole_file_scan()
    {
        Assert.Null(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream("#!/bin/sh\n"u8.ToArray())));
        // A writable segment past the end of the file.
        byte[] cut = Elf(0x3000, (Load, Read | Write, 0x2000, 0x2000));
        "\0FileCat.dll\0"u8.CopyTo(cut.AsSpan(0x2800));
        Assert.Null(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(cut)));
        Assert.True(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(cut)));
        // A program header table past the end of the file.
        byte[] table = Elf(0x1000, (Load, Read | Write, 0x800, 0x100));
        BinaryPrimitives.WriteInt64LittleEndian(table.AsSpan(0x20), 0x2000);
        Assert.Null(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(table)));
        // A 32-bit image: no FileCat platform.
        byte[] narrow = Elf(0x1000, (Load, Read | Write, 0x800, 0x100));
        narrow[4] = 1;
        Assert.Null(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(narrow)));
    }

    [Fact]
    public void A_real_ELF_apphost_bound_to_FileCat_is_FileCat_and_a_payload_after_it_is_not()
    {
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
        byte[] original = File.Exists(harness) ? File.ReadAllBytes(harness) : [];
        if (!original.AsSpan().StartsWith("\u007fELF"u8)) { Assert.Skip("An ELF apphost (the crash harness on Linux) is required."); return; }
        byte[] own = "FileCat.CoreCrashHarness.dll\0"u8.ToArray();
        int binding = original.AsSpan().IndexOf(own);
        Assert.True(binding > 0, "The harness apphost binds its own entry assembly.");
        Assert.False(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(original)));
        Assert.False(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(original)));

        // The same apphost bound to FileCat.dll, as a renamed FileCat launcher is.
        byte[] renamed = (byte[])original.Clone();
        renamed.AsSpan(binding, own.Length).Clear();
        "FileCat.dll\0"u8.CopyTo(renamed.AsSpan(binding));
        Assert.True(FileCatProcessImage.IsFileCatElfAppHost(new MemoryStream(renamed)));
        Assert.True(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(renamed)));

        // The unbound apphost with a payload after it holding the bytes the dev.119 AppImage's squashfs held.
        byte[] appImage = [.. original, .. "vids\0MSCF\0EXFAT   \0\0FileCat.dll\0\0\0"u8.ToArray()];
        Assert.False(FileCatProcessImage.IsFileCatAppHost(new MemoryStream(appImage)));
    }

    [Fact]
    public void An_ELF_image_past_the_whole_file_limit_is_still_judged_by_its_writable_segments()
    {
        // A program or AppImage larger than the whole-file scan reads: its writable data answers in a few kilobytes. Unknown,
        // it refused Linux disk recovery while it ran. Anything else that large stays unknown.
        byte[] head = Elf(0x4000, (Load, Read | Execute, 0x1000, 0x800), (Load, Read | Write, 0x2000, 0x400));
        long large = FileCatProcessImage.ReadLimit + 1L;
        Assert.False(FileCatProcessImage.IsFileCatAppHost(new LargeImage(head, large)));
        byte[] apphost = (byte[])head.Clone();
        "\0FileCat.dll\0"u8.CopyTo(apphost.AsSpan(0x2100));
        Assert.True(FileCatProcessImage.IsFileCatAppHost(new LargeImage(apphost, large)));
        head[0] = 0;
        Assert.Null(FileCatProcessImage.IsFileCatAppHost(new LargeImage(head, large)));
    }

    [Fact]
    public void Writable_segments_past_the_budget_together_are_unknown_before_any_is_read()
    {
        // Two writable segments over the same bytes, each within the budget and together past it: a crafted image could
        // repeat one region hundreds of times. Nothing past the headers is read.
        long half = FileCatProcessImage.ElfDataSegmentLimit / 2 + 1;
        byte[] twice = Elf(0x1000, (Load, Read | Write, 0x1000, half), (Load, Read | Write, 0x1000, half));
        Assert.Null(FileCatProcessImage.IsFileCatElfAppHost(new LargeImage(twice, 0x1000 + half, readable: 0x1000)));
        // One of them alone is read.
        byte[] once = Elf(0x1000, (Load, Read | Write, 0x1000, half));
        Assert.False(FileCatProcessImage.IsFileCatElfAppHost(new LargeImage(once, 0x1000 + half)));
    }

    /// <summary>
    /// A read-only image of <paramref name="length"/> bytes: <paramref name="start"/>, then zeros. Reading at or past
    /// <paramref name="readable"/> fails the test.
    /// </summary>
    private sealed class LargeImage(byte[] start, long length, long readable = long.MaxValue) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (Position + buffer.Length > readable) throw new InvalidOperationException($"Read at {Position} past {readable}.");
            int count = (int)Math.Min(buffer.Length, Math.Max(0, length - Position));
            buffer[..count].Clear();
            if (Position < start.Length)
                start.AsSpan((int)Position, (int)Math.Min(count, start.Length - Position)).CopyTo(buffer);
            Position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A 64-bit little-endian ELF image of <paramref name="size"/> bytes with these program headers.</summary>
    private static byte[] Elf(int size, params (uint Type, uint Flags, long Offset, long Length)[] segments)
    {
        byte[] image = new byte[size];
        "\u007fELF"u8.CopyTo(image);
        image[4] = 2;
        image[5] = 1;
        image[6] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(0x20), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x36), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x38), (ushort)segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            var entry = image.AsSpan(64 + i * 56, 56);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, segments[i].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], segments[i].Flags);
            BinaryPrimitives.WriteInt64LittleEndian(entry[8..], segments[i].Offset);
            BinaryPrimitives.WriteInt64LittleEndian(entry[32..], segments[i].Length);
            BinaryPrimitives.WriteInt64LittleEndian(entry[40..], segments[i].Length);
        }
        return image;
    }
}
