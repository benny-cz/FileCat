using System.Text;
using System.Text.Unicode;

namespace FileCat.Localization.Tool;

/// <summary>
/// A text file of the repository: its decoded text, and the line and column of each of its bytes. Reading it applies the
/// part of rule V-01 that holds for the bytes of every file: UTF-8 without a byte-order mark, LF line ends, NFC.
/// </summary>
internal sealed class SourceText
{
    private readonly byte[] _bytes;
    private readonly List<int> _lineStarts = [0];

    private SourceText(string path, byte[] bytes)
    {
        Path = path;
        _bytes = bytes;
        for (int i = 0; i < bytes.Length; i++)
            if (bytes[i] == '\n') _lineStarts.Add(i + 1);
        Text = Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The path from the repository's root, written with "/".</summary>
    public string Path { get; }

    /// <summary>The file's bytes, without a byte-order mark. Offsets count from here.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes;

    public string Text { get; }

    /// <summary>Reads a file and reports what rule V-01 finds in its bytes. Null when they are not UTF-8.</summary>
    public static SourceText? Read(Repository repository, string path, Findings findings) =>
        Of(path, File.ReadAllBytes(repository.Full(path)), findings);

    public static SourceText? Of(string path, byte[] bytes, Findings findings)
    {
        bool mark = bytes.AsSpan().StartsWith("\uFEFF"u8);
        var source = new SourceText(path, mark ? bytes[3..] : bytes);
        if (mark) findings.Error(source, 0, "V-01", "the file starts with a byte-order mark");
        if (!Utf8.IsValid(source.Bytes))
        {
            Utf8.ToUtf16(source.Bytes, new char[source.Bytes.Length], out int valid, out _, replaceInvalidSequences: false);
            findings.Error(source, valid, "V-01", "the file is not UTF-8");
            return null;
        }

        int carriageReturn = source.Bytes.IndexOf((byte)'\r');
        if (carriageReturn >= 0) findings.Error(source, carriageReturn, "V-01", "a line ends with CR LF; the file has LF line ends");
        if (!source.Text.IsNormalized(NormalizationForm.FormC))
        {
            var lines = source.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
                if (!lines[i].IsNormalized(NormalizationForm.FormC))
                    findings.Error(source, source._lineStarts[i], "V-01", "the line is not in Unicode Normalization Form C");
        }
        return source;
    }

    /// <summary>The line and the column of a byte, both from 1. A column counts UTF-16 units.</summary>
    public (int Line, int Column) Locate(int offset)
    {
        offset = Math.Clamp(offset, 0, _bytes.Length);
        int line = _lineStarts.BinarySearch(offset);
        if (line < 0) line = ~line - 1;
        return (line + 1, 1 + Encoding.UTF8.GetCharCount(_bytes, _lineStarts[line], offset - _lineStarts[line]));
    }

    /// <summary>The offset of a byte that is named by its line, from 0, and its place in that line.</summary>
    public int Offset(long line, long bytesIntoLine) =>
        (int)Math.Min(_lineStarts[(int)Math.Clamp(line, 0, _lineStarts.Count - 1)] + bytesIntoLine, _bytes.Length);
}
