using System.Buffers.Binary;
using System.Text;

namespace FileCat.Tests;

internal static class MsiTestTableWriter
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";

    internal static byte[] Build(string[] cabinets, bool threeByteReferences = false,
        bool fourByteSequence = false, int codePage = 0, byte[]? replacementValue = null,
        bool extendedLength = false, bool badReference = false, bool badMediaRowWidth = false,
        int columnsPadding = 0, bool duplicateMediaColumnNumber = false, int oversizedTableReferences = 0,
        int oversizedLength = 0, bool shareRepeatedValues = false)
    {
        int width = threeByteReferences ? 3 : 2;
        var values = new List<byte[]>();
        int Add(string value) { values.Add(Encoding.UTF8.GetBytes(value)); return values.Count; }
        int mediaRef = Add("Media"), diskRef = Add("DiskId"), sequenceRef = Add("LastSequence"),
            cabinetRef = Add("Cabinet");
        // An optional long pool string that _Tables names many times before Media (schema decoding regression).
        int oversizedRef = oversizedTableReferences == 0 ? 0 : Add(new string('A', oversizedLength));
        int[] cabinetRefs = new int[cabinets.Length];
        // With shareRepeatedValues, rows with equal values name one pool string, as a database's string pool does.
        var shared = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < cabinets.Length; i++)
        {
            if (shareRepeatedValues && shared.TryGetValue(cabinets[i], out int existing))
            {
                cabinetRefs[i] = existing;
                continue;
            }
            cabinetRefs[i] = Add(cabinets[i]);
            if (shareRepeatedValues) shared.Add(cabinets[i], cabinetRefs[i]);
            if (i == 0 && replacementValue is not null) values[^1] = replacementValue;
        }
        using var pool = new MemoryStream();
        using var data = new MemoryStream();
        WriteU32(pool, (uint)codePage | (threeByteReferences ? 0x8000_0000u : 0));
        for (int i = 0; i < values.Count; i++)
        {
            byte[] value = values[i];
            bool extended = extendedLength && i == values.Count - 1 || value.Length > ushort.MaxValue;
            WriteU16(pool, extended ? (ushort)0 : (ushort)value.Length);
            WriteU16(pool, 1);
            if (extended) WriteU32(pool, (uint)value.Length);
            data.Write(value);
        }
        using var tables = new MemoryStream();
        for (int i = 0; i < oversizedTableReferences; i++) WriteReference(tables, oversizedRef, width);
        WriteReference(tables, mediaRef, width);
        using var columns = new MemoryStream();
        for (int i = 0; i < 3; i++) WriteReference(columns, mediaRef, width);
        for (int i = 1; i <= 3; i++) WriteU16(columns, (ushort)(0x8000 + i));
        foreach (int value in new[] { diskRef, sequenceRef, cabinetRef }) WriteReference(columns, value, width);
        foreach (int type in new[] { 2, fourByteSequence ? 4 : 2, 0x0cff })
            WriteU16(columns, unchecked((ushort)(type + 0x8000)));
        using var media = new MemoryStream();
        for (int i = 0; i < cabinets.Length; i++) WriteU16(media, (ushort)(0x8000 + i + 1));
        for (int i = 0; i < cabinets.Length; i++)
        {
            if (fourByteSequence) WriteU32(media, (uint)(0x8000_0000 + i + 2));
            else WriteU16(media, (ushort)(0x8000 + i + 2));
        }
        for (int i = 0; i < cabinetRefs.Length; i++)
            WriteReference(media, badReference && i == cabinetRefs.Length - 1 ? 0xffff : cabinetRefs[i], width);
        if (badMediaRowWidth) media.WriteByte(0);
        byte[] columnBytes = columns.ToArray();
        if (duplicateMediaColumnNumber) BinaryPrimitives.WriteUInt16LittleEndian(
            columnBytes.AsSpan(3 * width + 2), 0x8001);
        if (columnsPadding != 0) Array.Resize(ref columnBytes, columnBytes.Length + columnsPadding);
        return new CompoundFileTestWriter()
            .AddStream(EncodeName("_StringPool", true), pool.ToArray())
            .AddStream(EncodeName("_StringData", true), data.ToArray())
            .AddStream(EncodeName("_Tables", true), tables.ToArray())
            .AddStream(EncodeName("_Columns", true), columnBytes)
            .AddStream(EncodeName("Media", true), media.ToArray())
            .Build(4);
    }

    internal static string EncodeName(string text, bool table)
    {
        var result = new StringBuilder();
        if (table) result.Append('\u4840');
        for (int i = 0; i < text.Length; i += 2)
        {
            int first = Alphabet.IndexOf(text[i]);
            if (first < 0) throw new ArgumentException("The test name cannot be packed.");
            if (i + 1 == text.Length) result.Append((char)(0x4800 + first));
            else
            {
                int second = Alphabet.IndexOf(text[i + 1]);
                if (second < 0) throw new ArgumentException("The test name cannot be packed.");
                result.Append((char)(0x3800 + first + second * 64));
            }
        }
        return result.ToString();
    }

    private static void WriteReference(Stream stream, int value, int width)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
        if (width == 3) stream.WriteByte((byte)(value >> 16));
    }
    private static void WriteU16(Stream stream, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }
    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}
