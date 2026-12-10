using System.Globalization;
using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>The <c>LS_COLORS</c> type keys FileCat reads (spec §3.8), in GNU ls's names.</summary>
internal enum LsTypeKey
{
    /// <summary>fi: a regular file.</summary>
    File,
    /// <summary>di: a directory.</summary>
    Directory,
    /// <summary>ln: a symbolic link.</summary>
    Link,
    /// <summary>or: a link whose target does not exist.</summary>
    Orphan,
    /// <summary>mi: a missing file (a target that does not exist).</summary>
    Missing,
    /// <summary>ex: an executable file.</summary>
    Executable,
    /// <summary>pi: a FIFO.</summary>
    Fifo,
    /// <summary>so: a socket.</summary>
    Socket,
    /// <summary>bd: a block device.</summary>
    BlockDevice,
    /// <summary>cd: a character device.</summary>
    CharDevice,
    /// <summary>su: a set-user-ID file.</summary>
    SetUid,
    /// <summary>sg: a set-group-ID file.</summary>
    SetGid,
    /// <summary>tw: a sticky, other-writable directory.</summary>
    StickyOtherWritable,
    /// <summary>ow: an other-writable directory that is not sticky.</summary>
    OtherWritable,
    /// <summary>st: a sticky directory that is not other-writable.</summary>
    Sticky,
}

/// <summary>
/// The person's <c>LS_COLORS</c> (GNU) or <c>LSCOLORS</c> (BSD and macOS, with <c>CLICOLOR</c>), parsed for the SGR subset of
/// spec §3.8. Only foreground colors, bold and italic are kept: backgrounds, faint, underline, reverse and blink are ignored,
/// and the raw value is never written to the terminal.
/// </summary>
internal sealed class LsColors
{
    /// <summary>
    /// One entry's style: a foreground (an index 0-255 or a 24-bit color), bold and italic, and whether the person's entry
    /// had a background that FileCat drops.
    /// </summary>
    internal sealed record Entry(int? Index, Rgb? TrueColor, bool Bold, bool Italic, bool HadBackground);

    private readonly Dictionary<LsTypeKey, Entry> _types = new();
    private readonly List<(string Suffix, Entry Entry)> _suffixes = [];
    private bool _ignoreCase;

    /// <summary>All entries, in the order they were read, for the look's per-entry styles.</summary>
    internal List<Entry> Entries { get; } = [];

    /// <summary>An entry's index in <see cref="Entries"/> (by identity), or -1.</summary>
    internal int IndexOf(Entry entry)
    {
        for (int i = 0; i < Entries.Count; i++)
            if (ReferenceEquals(Entries[i], entry)) return i;
        return -1;
    }

    /// <summary><c>ln=target</c>: a link is colored as its target.</summary>
    internal bool LinkAsTarget { get; private set; }

    /// <summary>Whether <c>di</c> is set: then its color and bold define folders.</summary>
    internal bool HasDirectory => _types.ContainsKey(LsTypeKey.Directory);

    private static readonly Dictionary<string, LsTypeKey> Keys = new(StringComparer.Ordinal)
    {
        ["fi"] = LsTypeKey.File, ["di"] = LsTypeKey.Directory, ["ln"] = LsTypeKey.Link, ["or"] = LsTypeKey.Orphan,
        ["mi"] = LsTypeKey.Missing, ["ex"] = LsTypeKey.Executable, ["pi"] = LsTypeKey.Fifo, ["so"] = LsTypeKey.Socket,
        ["bd"] = LsTypeKey.BlockDevice, ["cd"] = LsTypeKey.CharDevice, ["su"] = LsTypeKey.SetUid, ["sg"] = LsTypeKey.SetGid,
        ["tw"] = LsTypeKey.StickyOtherWritable, ["ow"] = LsTypeKey.OtherWritable, ["st"] = LsTypeKey.Sticky,
    };

    /// <summary>
    /// The colors from the environment, or null where none apply: <c>LS_COLORS</c>, else <c>LSCOLORS</c> where
    /// <c>CLICOLOR</c> is set (and its default on macOS), never under <c>NO_COLOR</c>.
    /// </summary>
    internal static LsColors? FromEnvironment(Func<string, string?> env, bool macOS)
    {
        if (!string.IsNullOrEmpty(env("NO_COLOR"))) return null;
        if (env("LS_COLORS") is { Length: > 0 } gnu) return Parse(gnu);
        if (!string.IsNullOrEmpty(env("CLICOLOR")))
        {
            if (env("LSCOLORS") is { Length: > 0 } bsd) return ParseBsd(bsd);
            if (macOS) return ParseBsd(BsdDefault);
        }
        return null;
    }

    /// <summary>BSD ls's default LSCOLORS.</summary>
    internal const string BsdDefault = "exfxcxdxbxegedabagacad";

    /// <summary>Parses GNU <c>LS_COLORS</c> ("di=01;34:ln=01;36:*.tar=01;31:…"); entries it cannot read are skipped.</summary>
    internal static LsColors Parse(string value)
    {
        var colors = new LsColors();
        var extensions = new List<string>();
        foreach (string item in value.Split(':'))
        {
            int equals = item.IndexOf('=');
            if (equals <= 0) continue;
            string key = item[..equals], sgr = item[(equals + 1)..];
            if (key == "ln" && sgr == "target")
            {
                colors.LinkAsTarget = true;
                continue;
            }
            if (ParseSgr(sgr) is not { } entry) continue;
            if (key.StartsWith('*') && key.Length > 1)
            {
                colors._suffixes.Add((key[1..], entry));
                extensions.Add(key[1..]);
                colors.Entries.Add(entry);
            }
            else if (Keys.TryGetValue(key, out var type))
            {
                colors._types[type] = entry;
                colors.Entries.Add(entry);
            }
        }
        // Extensions match without case where no two differ only in case, as coreutils 9.2 and later do (a Check).
        colors._ignoreCase = extensions.GroupBy(suffix => suffix, StringComparer.OrdinalIgnoreCase).All(group => group.Distinct(StringComparer.Ordinal).Count() == 1);
        return colors;
    }

    /// <summary>
    /// Parses BSD <c>LSCOLORS</c>: eleven foreground and background letter pairs for di, ln, so, pi, ex, bd, cd, su, sg, tw and
    /// ow. a-h are the eight colors, A-H the same in bold, x the default.
    /// </summary>
    internal static LsColors ParseBsd(string value)
    {
        var colors = new LsColors();
        LsTypeKey[] order = [LsTypeKey.Directory, LsTypeKey.Link, LsTypeKey.Socket, LsTypeKey.Fifo, LsTypeKey.Executable,
            LsTypeKey.BlockDevice, LsTypeKey.CharDevice, LsTypeKey.SetUid, LsTypeKey.SetGid, LsTypeKey.StickyOtherWritable, LsTypeKey.OtherWritable];
        for (int i = 0; i < order.Length && 2 * i + 1 < value.Length; i++)
        {
            char fg = value[2 * i], bg = value[2 * i + 1];
            int? index = fg is >= 'a' and <= 'h' ? fg - 'a' : fg is >= 'A' and <= 'H' ? fg - 'A' : null;
            bool bold = fg is >= 'A' and <= 'H';
            bool background = bg is >= 'a' and <= 'h' or >= 'A' and <= 'H';
            if (index is null && !bold && !background) continue;
            var entry = new Entry(index, null, bold, false, background);
            colors._types[order[i]] = entry;
            colors.Entries.Add(entry);
        }
        return colors;
    }

    /// <summary>The SGR subset of §3.8, or null for an entry with nothing FileCat keeps or one it cannot read.</summary>
    internal static Entry? ParseSgr(string sgr)
    {
        if (sgr.Length == 0) return null;
        string[] parts = sgr.Split(';');
        int? index = null;
        Rgb? trueColor = null;
        bool bold = false, italic = false, background = false;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int code)) return null;
            switch (code)
            {
                case 0: index = null; trueColor = null; bold = italic = background = false; break;
                case 1: bold = true; break;
                case 3: italic = true; break;
                case 2 or 4 or 5 or 7: break;
                case 22: bold = false; break;
                case 23: italic = false; break;
                case 24 or 25 or 26 or 27: break;
                case >= 30 and <= 37: index = code - 30; trueColor = null; break;
                case 39: index = null; trueColor = null; break;
                case >= 40 and <= 47 or 49 or >= 100 and <= 107: background = code != 49 || background; break;
                case >= 90 and <= 97: index = code - 90 + 8; trueColor = null; break;
                case 38 or 48:
                {
                    if (i + 1 >= parts.Length) return null;
                    if (parts[i + 1] == "5" && i + 2 < parts.Length &&
                        int.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 255)
                    {
                        if (code == 38) { index = n; trueColor = null; }
                        else background = true;
                        i += 2;
                    }
                    else if (parts[i + 1] == "2" && i + 4 < parts.Length &&
                             byte.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out byte r) &&
                             byte.TryParse(parts[i + 3], NumberStyles.None, CultureInfo.InvariantCulture, out byte g) &&
                             byte.TryParse(parts[i + 4], NumberStyles.None, CultureInfo.InvariantCulture, out byte b))
                    {
                        if (code == 38) { trueColor = new Rgb(r, g, b); index = null; }
                        else background = true;
                        i += 4;
                    }
                    else return null;
                    break;
                }
                default: break;
            }
        }
        if (index is null && trueColor is null && !bold && !italic) return background ? new Entry(null, null, false, false, true) : null;
        return new Entry(index, trueColor, bold, italic, background);
    }

    /// <summary>
    /// The entry for an item of <paramref name="type"/> named <paramref name="name"/>, as GNU ls picks it: a type without an
    /// entry of its own falls back along GNU's order (tw to ow, st and di; ow and st to di; or to ln; su and sg to ex), and a
    /// program without ex is colored as a regular file, whose matching <c>*.ext</c> or <c>*name</c> suffix wins over fi.
    /// Null when nothing applies.
    /// </summary>
    internal Entry? Match(LsTypeKey type, string name)
    {
        foreach (var key in Chain(type))
        {
            if (key == LsTypeKey.File) return SuffixOrFile(name);
            if (_types.TryGetValue(key, out var entry)) return entry;
        }
        return null;
    }

    /// <summary>The keys GNU ls tries for a type, most specific first; a program ends at the regular file.</summary>
    private static LsTypeKey[] Chain(LsTypeKey type) => type switch
    {
        LsTypeKey.StickyOtherWritable => [LsTypeKey.StickyOtherWritable, LsTypeKey.OtherWritable, LsTypeKey.Sticky, LsTypeKey.Directory],
        LsTypeKey.OtherWritable or LsTypeKey.Sticky => [type, LsTypeKey.Directory],
        LsTypeKey.Orphan => [LsTypeKey.Orphan, LsTypeKey.Link],
        LsTypeKey.SetUid or LsTypeKey.SetGid => [type, LsTypeKey.Executable, LsTypeKey.File],
        LsTypeKey.Executable => [LsTypeKey.Executable, LsTypeKey.File],
        _ => [type],
    };

    /// <summary>Whether the variable has an entry of this type's own (not a fallback).</summary>
    internal bool Has(LsTypeKey type) => _types.ContainsKey(type);

    private Entry? SuffixOrFile(string name)
    {
        Entry? best = null;
        int bestLength = -1;
        var comparison = _ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var (suffix, entry) in _suffixes)
            if (suffix.Length > bestLength && name.EndsWith(suffix, comparison))
            {
                best = entry;
                bestLength = suffix.Length;
            }
        return best ?? _types.GetValueOrDefault(LsTypeKey.File);
    }

    /// <summary>The xterm 256-color table's color for an index of 16 or more (the 6x6x6 cube and the gray ramp).</summary>
    internal static Rgb Xterm256(int index)
    {
        if (index >= 232) { byte level = (byte)(8 + 10 * (index - 232)); return new Rgb(level, level, level); }
        int cube = index - 16;
        static byte Level(int step) => (byte)(step == 0 ? 0 : 55 + 40 * step);
        return new Rgb(Level(cube / 36), Level(cube / 6 % 6), Level(cube % 6));
    }

    /// <summary>The GNU dircolors defaults (coreutils 9.4), for tests of the safety rules.</summary>
    internal const string GnuDefaults =
        "rs=0:di=01;34:ln=01;36:mh=00:pi=40;33:so=01;35:do=01;35:bd=40;33;01:cd=40;33;01:or=40;31;01:mi=00:su=37;41:sg=30;43:" +
        "ca=00:tw=30;42:ow=34;42:st=37;44:ex=01;32:*.tar=01;31:*.tgz=01;31:*.zip=01;31:*.gz=01;31:*.jpg=01;35:*.png=01;35:" +
        "*.mp3=00;36:*.flac=00;36:*~=00;90:*#=00;90:*.bak=00;90:*.tmp=00;90";
}
