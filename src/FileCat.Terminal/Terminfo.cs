using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// The extended capabilities of a compiled terminfo entry (ncurses term(5): the legacy format and the 32-bit number
/// format), read only for the color ladder's <c>RGB</c> and <c>Tc</c> (spec §3.5 step 8). Nothing is run and nothing is
/// written; an entry that cannot be read is no answer.
/// </summary>
internal sealed class Terminfo
{
    private const int LegacyMagic = 0x011A, NumberMagic = 0x021E, MaximumSize = 1 << 16;
    private readonly HashSet<string> _present;

    private Terminfo(HashSet<string> present) => _present = present;

    /// <summary>Whether the entry sets the extended capability <paramref name="name"/> (a true boolean, a number, a string).</summary>
    internal bool Has(string name) => _present.Contains(name);

    /// <summary>The extended capabilities the entry sets, for tests.</summary>
    internal IReadOnlyCollection<string> Extended => _present;

    /// <summary>The entry for <paramref name="term"/>, searched as ncurses searches: $TERMINFO, ~/.terminfo, $TERMINFO_DIRS, then the system folders.</summary>
    internal static Terminfo? Find(string term, Func<string, string?> env)
    {
        if (term.Length == 0 || term.Length > 128 || term.Contains('/') || term.Contains('\\') || term.Contains("..", StringComparison.Ordinal) ||
            term.Any(char.IsControl))
            return null;
        foreach (string directory in SearchDirectories(env))
        {
            foreach (string sub in new[] { term[0].ToString(), ((int)term[0]).ToString("x2", System.Globalization.CultureInfo.InvariantCulture) })
            {
                string path = Path.Join(directory, sub, term);
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length > MaximumSize) continue;
                    if (Parse(File.ReadAllBytes(path)) is { } entry) return entry;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        return null;
    }

    /// <summary>Where systems keep compiled entries.</summary>
    [Technical]
    private static readonly string[] SystemDirectories = ["/etc/terminfo", "/lib/terminfo", "/usr/share/terminfo", "/usr/lib/terminfo",
        "/usr/share/lib/terminfo", "/usr/local/share/terminfo", "/opt/homebrew/share/terminfo", "/usr/local/opt/ncurses/share/terminfo"];

    private static IEnumerable<string> SearchDirectories(Func<string, string?> env)
    {
        if (env("TERMINFO") is { Length: > 0 } terminfo) yield return terminfo;
        if (env("HOME") is { Length: > 0 } home) yield return Path.Join(home, ".terminfo");
        if (env("TERMINFO_DIRS") is { Length: > 0 } dirs)
            foreach (string part in dirs.Split(':'))
            {
                if (part.Length > 0) yield return part;
                else foreach (string fallback in SystemDirectories) yield return fallback;
            }
        foreach (string fallback in SystemDirectories) yield return fallback;
    }

    /// <summary>Parses a compiled entry; null when it is not one.</summary>
    internal static Terminfo? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) return null;
        int magic = Short(data, 0);
        if (magic is not (LegacyMagic or NumberMagic)) return null;
        int numberSize = magic == NumberMagic ? 4 : 2;
        int namesSize = Short(data, 2), booleans = Short(data, 4), numbers = Short(data, 6), strings = Short(data, 8), table = Short(data, 10);
        if (namesSize < 0 || booleans < 0 || numbers < 0 || strings < 0 || table < 0) return null;
        long position = 12L + namesSize + booleans;
        if (position % 2 != 0) position++;
        position += (long)numbers * numberSize + strings * 2L + table;
        if (position % 2 != 0) position++;
        var present = new HashSet<string>(StringComparer.Ordinal);
        // No extended section: an old entry without RGB or Tc.
        if (position + 10 > data.Length) return new Terminfo(present);
        int at = (int)position;
        int extBooleans = Short(data, at), extNumbers = Short(data, at + 2), extStrings = Short(data, at + 4);
        int extTable = Short(data, at + 8);
        if (extBooleans < 0 || extNumbers < 0 || extStrings < 0 || extTable < 0) return null;
        at += 10;
        int booleanAt = at;
        at += extBooleans;
        if (at % 2 != 0) at++;
        int numberAt = at;
        at += extNumbers * numberSize;
        int valueOffsetsAt = at;
        at += extStrings * 2;
        int names = extBooleans + extNumbers + extStrings;
        int nameOffsetsAt = at;
        at += names * 2;
        int tableAt = at;
        if (tableAt > data.Length) return null;
        var stringTable = data[tableAt..Math.Min(data.Length, tableAt + extTable)];
        // The names follow the string values in the table; their offsets count from the end of the last value.
        int valuesEnd = 0;
        for (int i = 0; i < extStrings; i++)
        {
            int offset = Short(data, valueOffsetsAt + i * 2);
            if (offset < 0 || offset >= stringTable.Length) continue;
            int end = stringTable[offset..].IndexOf((byte)0);
            if (end >= 0) valuesEnd = Math.Max(valuesEnd, offset + end + 1);
        }
        for (int i = 0; i < names; i++)
        {
            int nameOffset = Short(data, nameOffsetsAt + i * 2);
            if (nameOffset < 0 || valuesEnd + nameOffset >= stringTable.Length) continue;
            var rest = stringTable[(valuesEnd + nameOffset)..];
            int end = rest.IndexOf((byte)0);
            if (end <= 0) continue;
            string name = Encoding.ASCII.GetString(rest[..end]);
            bool set = i < extBooleans ? data[booleanAt + i] == 1
                : i < extBooleans + extNumbers ? Number(data, numberAt + (i - extBooleans) * numberSize, numberSize) >= 0
                : Short(data, valueOffsetsAt + (i - extBooleans - extNumbers) * 2) >= 0;
            if (set) present.Add(name);
        }
        return new Terminfo(present);
    }

    private static int Short(ReadOnlySpan<byte> data, int at) =>
        at + 2 <= data.Length ? BinaryPrimitives.ReadInt16LittleEndian(data[at..]) : -1;

    private static int Number(ReadOnlySpan<byte> data, int at, int size) =>
        at + size > data.Length ? -1 : size == 4 ? BinaryPrimitives.ReadInt32LittleEndian(data[at..]) : BinaryPrimitives.ReadInt16LittleEndian(data[at..]);
}
