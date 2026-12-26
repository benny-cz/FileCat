// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace FileCat.Core.Localization;

/// <summary>
/// One compiled catalog, read where it lies in memory (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10). It is checked
/// once, when it is opened. The localization tool compiles this file too, so it uses nothing outside the base class library.
/// </summary>
internal sealed unsafe class CatalogReader
{
    private const int IntLength = sizeof(int);

    private readonly object _memory; // keeps the bytes where they are
    private readonly byte* _firstSlots;
    private readonly byte* _states;
    private readonly byte* _offsets;
    private readonly byte* _texts;

    private CatalogReader(object memory, byte* start, in Header header)
    {
        _memory = memory;
        (Language, Flags, Messages, Slots) = (header.Language, header.Flags, header.Messages, header.Slots);
        _firstSlots = start + header.FirstSlots;
        _states = start + header.States;
        _offsets = start + header.Offsets;
        _texts = start + header.Texts;
    }

    /// <summary>The ID of the language that the catalog says it is in.</summary>
    public string Language { get; }

    public CatalogFlags Flags { get; }
    public int Messages { get; }
    public int Slots { get; }

    /// <summary>Opens a manifest resource without copying it.</summary>
    /// <inheritdoc cref="TryOpen(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte}, int, out CatalogReader?, out string?)"/>
    public static bool TryOpen(Stream resource, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> layouts, int categories,
        [NotNullWhen(true)] out CatalogReader? catalog, [NotNullWhen(false)] out string? problem)
    {
        if (resource is UnmanagedMemoryStream memory)
            return TryOpen(memory, memory.PositionPointer, memory.Length - memory.Position, shapeHash, layouts, categories, out catalog, out problem);
        (catalog, problem) = (null, "it does not lie in memory");
        return false;
    }

    /// <summary>Opens a copy of the bytes. It never throws.</summary>
    /// <param name="shapeHash">The hash of the messages that the caller was built with.</param>
    /// <param name="layouts">The <see cref="MessageLayout"/> of each of them.</param>
    /// <param name="categories">The number of the language's plural categories.</param>
    /// <param name="problem">Why the catalog cannot be used.</param>
    public static bool TryOpen(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> layouts, int categories,
        [NotNullWhen(true)] out CatalogReader? catalog, [NotNullWhen(false)] out string? problem)
    {
        byte[] copy = GC.AllocateUninitializedArray<byte>(bytes.Length, pinned: true);
        bytes.CopyTo(copy);
        var start = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(copy));
        return TryOpen(copy, start, copy.Length, shapeHash, layouts, categories, out catalog, out problem);
    }

    /// <summary>The first of a message's slots; for the number of messages, the number of slots.</summary>
    public int FirstSlot(int message)
    {
        int slot = Int(_firstSlots, message);
        GC.KeepAlive(_memory);
        return slot;
    }

    public SlotState State(int slot)
    {
        var state = (SlotState)_states[slot];
        GC.KeepAlive(_memory);
        return state;
    }

    /// <summary>A slot's text in the compiled form (<see cref="CompiledText"/>).</summary>
    public string Text(int slot)
    {
        int start = Int(_offsets, slot);
        string text = Encoding.UTF8.GetString(_texts + start, Int(_offsets, slot + 1) - start);
        GC.KeepAlive(_memory);
        return text;
    }

    private static int Int(byte* table, int index) => BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>(table + (nint)index * IntLength, IntLength));

    private static bool TryOpen(object memory, byte* start, long length, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> layouts, int categories,
        [NotNullWhen(true)] out CatalogReader? catalog, [NotNullWhen(false)] out string? problem)
    {
        catalog = null;
        if (length > CatalogFormat.LargestCatalog)
        {
            problem = "it is larger than a catalog can be";
            return false;
        }
        var bytes = new ReadOnlySpan<byte>(start, (int)length);
        problem = Header.Read(bytes, shapeHash, out var header) ?? CheckSlots(bytes, header, layouts, categories) ?? CheckTexts(bytes, header);
        if (problem is null) catalog = new CatalogReader(memory, start, header);
        return problem is null;
    }

    private static string? CheckSlots(ReadOnlySpan<byte> bytes, in Header header, ReadOnlySpan<byte> layouts, int categories)
    {
        if (header.Messages != layouts.Length / MessageLayout.Length) return $"it has {header.Messages} messages, not {layouts.Length / MessageLayout.Length}";
        var firstSlots = bytes[header.FirstSlots..];
        int expected = 0;
        for (int message = 0; message <= header.Messages; message++)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(firstSlots[(message * IntLength)..]) != expected) return $"message {message} does not begin at slot {expected}";
            if (message < header.Messages) expected += MessageLayout.At(layouts, message).Slots(categories);
        }
        return header.Slots == expected ? null : $"it has {header.Slots} slots, not {expected}";
    }

    private static string? CheckTexts(ReadOnlySpan<byte> bytes, in Header header)
    {
        var offsets = bytes[header.Offsets..];
        int before = 0;
        for (int slot = 0; slot <= header.Slots; slot++)
        {
            int offset = BinaryPrimitives.ReadInt32LittleEndian(offsets[(slot * IntLength)..]);
            if (slot == 0 ? offset != 0 : offset < before || offset - before > CatalogFormat.LargestText) return $"the offset of slot {slot} is wrong";
            before = offset;
        }
        return before == bytes.Length - header.Texts ? null : "its texts do not end where the file does";
    }

    /// <summary>What the header says, and where the tables after it begin.</summary>
    private readonly struct Header
    {
        public string Language { get; private init; }
        public CatalogFlags Flags { get; private init; }
        public int Messages { get; private init; }
        public int Slots { get; private init; }
        public int FirstSlots { get; private init; }
        public int States { get; private init; }
        public int Offsets { get; private init; }
        public int Texts { get; private init; }

        /// <summary>Returns what is wrong, or null when every table lies inside the bytes.</summary>
        public static string? Read(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> shapeHash, out Header header)
        {
            header = default;
            if (!bytes.StartsWith(CatalogFormat.Magic)) return "it is no catalog";
            if (bytes.Length < CatalogFormat.HeaderLength) return "it is cut off";
            int version = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
            if (version != CatalogFormat.Version) return $"its format has the version {version}, not {CatalogFormat.Version}";
            if (!bytes.Slice(8, CatalogFormat.ShapeHashLength).SequenceEqual(shapeHash)) return "it was compiled for other messages";

            int messages = BinaryPrimitives.ReadInt32LittleEndian(bytes[40..]), slots = BinaryPrimitives.ReadInt32LittleEndian(bytes[44..]);
            int language = BinaryPrimitives.ReadUInt16LittleEndian(bytes[48..]);
            if (messages < 0 || slots < 0) return "its counts are wrong";
            long firstSlots = Aligned(CatalogFormat.HeaderLength + language);
            long states = firstSlots + ((long)messages + 1) * IntLength;
            long offsets = Aligned(states + slots);
            long texts = offsets + ((long)slots + 1) * IntLength;
            if (texts > bytes.Length) return "it is cut off";
            header = new Header
            {
                Language = Encoding.UTF8.GetString(bytes.Slice(CatalogFormat.HeaderLength, language)),
                Flags = (CatalogFlags)BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]),
                Messages = messages,
                Slots = slots,
                FirstSlots = (int)firstSlots,
                States = (int)states,
                Offsets = (int)offsets,
                Texts = (int)texts,
            };
            return null;
        }

        private static long Aligned(long offset) => (offset + IntLength - 1) / IntLength * IntLength;
    }
}
