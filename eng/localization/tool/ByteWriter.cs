using System.Buffers.Binary;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>Writes the encoding that the compiled files share (<c>CATALOG_FORMAT.md</c> §10.1): little-endian numbers, strings with two bytes of length, lists with one byte of count.</summary>
internal sealed class ByteWriter
{
    private const int Alignment = 4;
    private readonly MemoryStream _bytes = new();

    public int Length => (int)_bytes.Length;

    public void Raw(ReadOnlySpan<byte> bytes) => _bytes.Write(bytes);

    public void Byte(int value) => _bytes.WriteByte(checked((byte)value));

    public void UInt16(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)value));
        Raw(bytes);
    }

    public void Int32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        Raw(bytes);
    }

    public void Text(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        UInt16(bytes.Length);
        Raw(bytes);
    }

    public void List<T>(IReadOnlyCollection<T> items, Action<T> write)
    {
        Byte(items.Count);
        foreach (var item in items) write(item);
    }

    /// <summary>Writes zeros up to the next multiple of four.</summary>
    public void Align()
    {
        while (_bytes.Length % Alignment != 0) _bytes.WriteByte(0);
    }

    /// <summary>Puts a number in a place that was written before its value was known.</summary>
    public void SetInt32(int at, int value)
    {
        _bytes.Position = at;
        Int32(value);
        _bytes.Position = _bytes.Length;
    }

    public byte[] ToArray() => _bytes.ToArray();
}
