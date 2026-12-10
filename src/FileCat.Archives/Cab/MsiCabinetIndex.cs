using System.Buffers.Binary;
using System.Text;

namespace FileCat.Archives.Cab;

internal static class MsiCabinetIndex
{
    internal const int MaxPoolBytes = 16_777_216;
    internal const int MaxTableStreamBytes = 1_048_576;
    internal const int MaxRows = 65_536;
    private const int MaxExternalNames = 64;
    private static readonly string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly record struct Slice(int Offset, int Length);
    private readonly record struct Column(int Number, string Name, int Width, bool IsString);

    internal static string DecodeStreamName(string rawName, out bool isTable)
    {
        ArgumentNullException.ThrowIfNull(rawName);
        isTable = rawName.Length != 0 && rawName[0] == '\u4840';
        var decoded = new StringBuilder(rawName.Length * 2);
        for (int i = isTable ? 1 : 0; i < rawName.Length; i++)
        {
            int value = rawName[i];
            if (value is >= 0x3800 and <= 0x47ff)
            {
                int pair = value - 0x3800;
                decoded.Append(Alphabet[pair & 63]);
                decoded.Append(Alphabet[pair >> 6]);
            }
            else if (value is >= 0x4800 and <= 0x483f)
                decoded.Append(Alphabet[value - 0x4800]);
            else decoded.Append((char)value);
        }
        return decoded.ToString();
    }

    internal static IReadOnlyList<string>? ExternalCabinets(CompoundFileReader file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        try { return Read(file, ct); }
        catch (Exception error) when (error is InvalidDataException or IOException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string>? Read(CompoundFileReader file, CancellationToken ct)
    {
        var entries = new Dictionary<string, CompoundStreamEntry>(StringComparer.Ordinal);
        foreach (var entry in file.RootStreams)
        {
            ct.ThrowIfCancellationRequested();
            string name = DecodeStreamName(entry.RawName, out bool table);
            if (!table || !entries.TryAdd(name, entry)) continue;
        }
        if (!entries.TryGetValue("_StringPool", out var poolEntry) ||
            !entries.TryGetValue("_StringData", out var dataEntry) ||
            !entries.TryGetValue("_Tables", out var tablesEntry) ||
            !entries.TryGetValue("_Columns", out var columnsEntry)) return null;
        // A table without rows has no stream: a database without a Media stream names no cabinet beside it (CABE-Q7).
        if (!entries.TryGetValue("Media", out var mediaEntry)) return [];
        if (poolEntry.Size < 4 || poolEntry.Size > MaxPoolBytes || dataEntry.Size < 0 ||
            dataEntry.Size > MaxPoolBytes - poolEntry.Size || tablesEntry.Size > MaxTableStreamBytes ||
            columnsEntry.Size > MaxTableStreamBytes)
            return null;

        byte[] pool = ReadStream(file, poolEntry, (int)poolEntry.Size, ct);
        byte[] data = ReadStream(file, dataEntry, (int)dataEntry.Size, ct);
        uint flags = U32(pool);
        int codepage = (int)(flags & 0x7fff_ffff);
        int refWidth = (flags & 0x8000_0000) != 0 ? 3 : 2;
        var slices = IndexPool(pool, data);
        if (slices is null) return null;

        byte[] tables = ReadStream(file, tablesEntry, (int)tablesEntry.Size, ct);
        if (tables.Length % refWidth != 0) return null;
        // Schema strings are only compared with the identifiers FileCat needs, byte for byte (every MSI code page
        // agrees with ASCII there); none is decoded, so a pool string referenced many times costs nothing extra.
        bool hasMedia = false;
        for (int at = 0; at < tables.Length; at += refWidth)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReference(tables.AsSpan(at, refWidth), data, slices, out var name)) return null;
            if (name.SequenceEqual("Media"u8)) hasMedia = true;
        }
        if (!hasMedia) return null;

        byte[] columns = ReadStream(file, columnsEntry, (int)columnsEntry.Size, ct);
        int columnRowWidth = refWidth * 2 + 4;
        if (columns.Length % columnRowWidth != 0) return null;
        int columnRows = columns.Length / columnRowWidth;
        int tableAt = 0, numberAt = columnRows * refWidth;
        int nameAt = numberAt + columnRows * 2, typeAt = nameAt + columnRows * refWidth;
        var schema = new List<Column>();
        for (int row = 0; row < columnRows; row++)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReference(columns.AsSpan(tableAt + row * refWidth, refWidth), data, slices, out var table))
                return null;
            if (!table.SequenceEqual("Media"u8)) continue;
            int? number = DecodeInteger16(columns.AsSpan(numberAt + row * 2, 2));
            bool named = TryReference(columns.AsSpan(nameAt + row * refWidth, refWidth), data, slices, out var nameBytes);
            int? type = DecodeInteger16(columns.AsSpan(typeAt + row * 2, 2));
            if (number is null || !named || type is null || !Width(type.Value, refWidth, out int width,
                    out bool isString)) return null;
            string name = nameBytes.SequenceEqual("DiskId"u8) ? "DiskId" :
                nameBytes.SequenceEqual("LastSequence"u8) ? "LastSequence" :
                nameBytes.SequenceEqual("Cabinet"u8) ? "Cabinet" : string.Empty;
            schema.Add(new(number.Value, name, width, isString));
        }
        if (schema.Count == 0 || schema.Count > 255) return null;
        schema.Sort((left, right) => left.Number.CompareTo(right.Number));
        for (int i = 0; i < schema.Count; i++)
            if (schema[i].Number != i + 1) return null;
        Column[] diskId = schema.Where(column => column.Name == "DiskId").ToArray();
        Column[] lastSequence = schema.Where(column => column.Name == "LastSequence").ToArray();
        Column[] cabinet = schema.Where(column => column.Name == "Cabinet").ToArray();
        if (diskId.Length != 1 || lastSequence.Length != 1 || cabinet.Length != 1 || diskId[0].IsString ||
            lastSequence[0].IsString || !cabinet[0].IsString || diskId[0].Width != 2 ||
            lastSequence[0].Width is not (2 or 4)) return null;

        long rowWidth = schema.Sum(column => column.Width);
        if (rowWidth == 0 || mediaEntry.Size % rowWidth != 0 || mediaEntry.Size / rowWidth > MaxRows)
            return null;
        int rows = (int)(mediaEntry.Size / rowWidth);
        int offset = rows * schema.TakeWhile(column => column.Name != "Cabinet").Sum(column => column.Width);
        byte[] cabinetColumn = new byte[rows * refWidth];
        using (Stream media = file.OpenStream(mediaEntry, ct))
        {
            media.Position = offset;
            for (int at = 0; at < cabinetColumn.Length;)
            {
                ct.ThrowIfCancellationRequested();
                int take = Math.Min(65_536, cabinetColumn.Length - at);
                media.ReadExactly(cabinetColumn.AsSpan(at, take));
                at += take;
            }
        }
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int row = 0; row < rows; row++)
        {
            ct.ThrowIfCancellationRequested();
            string? value = DecodeReference(cabinetColumn.AsSpan(row * refWidth, refWidth), data, slices,
                codepage, true);
            if (value is null || value.Length == 0 || value[0] == '#') continue;
            if (!seen.Add(value)) continue;
            result.Add(value);
            if (result.Count > MaxExternalNames) break;
        }
        return result;
    }

    private static List<Slice>? IndexPool(ReadOnlySpan<byte> pool, ReadOnlySpan<byte> data)
    {
        var slices = new List<Slice>(Math.Min((pool.Length - 4) / 4 + 1, 4096)) { default };
        int offset = 0;
        for (int at = 4; at < pool.Length;)
        {
            if (pool.Length - at < 4) return null;
            int length = U16(pool[at..]);
            int references = U16(pool[(at + 2)..]);
            at += 4;
            if (length == 0 && references != 0)
            {
                if (pool.Length - at < 4) return null;
                uint extended = U32(pool[at..]);
                if (extended > int.MaxValue) return null;
                length = (int)extended;
                at += 4;
            }
            if (length > data.Length - offset) return null;
            slices.Add(new(offset, length));
            offset += length;
        }
        return offset == data.Length ? slices : null;
    }

    private static bool TryReference(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> data, IReadOnlyList<Slice> slices,
        out ReadOnlySpan<byte> value)
    {
        int number = bytes.Length == 2 ? U16(bytes) : bytes[0] | bytes[1] << 8 | bytes[2] << 16;
        value = default;
        if (number == 0) return false;
        if (number >= slices.Count) throw new InvalidDataException("An MSI string reference is outside its pool.");
        Slice slice = slices[number];
        value = data.Slice(slice.Offset, slice.Length);
        return true;
    }

    private static string? DecodeReference(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> data,
        IReadOnlyList<Slice> slices, int codepage, bool bounded)
    {
        int number = bytes.Length == 2 ? U16(bytes) : bytes[0] | bytes[1] << 8 | bytes[2] << 16;
        if (number == 0) return null;
        if (number >= slices.Count) throw new InvalidDataException("An MSI string reference is outside its pool.");
        Slice slice = slices[number];
        ReadOnlySpan<byte> value = data.Slice(slice.Offset, slice.Length);
        if (bounded && value.Length > 1020) return Preview(value);
        string decoded;
        try
        {
            decoded = codepage is 0 or 65001 ? StrictUtf8.GetString(value) : DecodeAscii(value);
        }
        catch (DecoderFallbackException)
        {
            decoded = DecodeAscii(value);
        }
        if (bounded && decoded.Length > 255) return Preview(value);
        return decoded;
    }

    private static string DecodeAscii(ReadOnlySpan<byte> value)
    {
        var result = new StringBuilder(value.Length);
        foreach (byte item in value) result.Append(item < 128 ? (char)item : '\ufffd');
        return result.ToString();
    }

    private static string Preview(ReadOnlySpan<byte> value)
    {
        var result = new StringBuilder(255);
        foreach (byte item in value[..Math.Min(value.Length, 254)])
            result.Append(item is >= 32 and <= 126 ? (char)item : '\ufffd');
        result.Append('\ufffd');
        return result.ToString();
    }

    private static bool Width(int type, int refWidth, out int width, out bool isString)
    {
        isString = (type & 0x0800) != 0 && (type & ~0x1000) != 0x0900;
        if (isString) { width = refWidth; return true; }
        if ((type & ~0x1000) == 0x0900 || (type & 0x04ff) == 0x0404)
        { width = 2; return true; }
        if ((type & 0xff) is 0 or 1 or 2) { width = 2; return true; }
        if ((type & 0x04ff) == 4) { width = 4; return true; }
        width = 0;
        return false;
    }

    private static int? DecodeInteger16(ReadOnlySpan<byte> bytes)
    {
        ushort value = U16(bytes);
        return value == 0 ? null : unchecked((ushort)(value - 0x8000));
    }

    private static byte[] ReadStream(CompoundFileReader file, CompoundStreamEntry entry, int size,
        CancellationToken ct)
    {
        using Stream stream = file.OpenStream(entry, ct);
        byte[] bytes = new byte[size];
        for (int at = 0; at < bytes.Length;)
        {
            ct.ThrowIfCancellationRequested();
            int take = Math.Min(65_536, bytes.Length - at);
            stream.ReadExactly(bytes.AsSpan(at, take));
            at += take;
        }
        return bytes;
    }
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
