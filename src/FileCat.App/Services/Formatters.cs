using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>Culture-aware display formatting only; nothing here is persisted (plan §19.4).</summary>
public static class Formatters
{
    /// <summary>"Culture" (the system's short date and long time, with seconds) or a .NET date format.</summary>
    public static string DateFormat
    {
        get => Fmt.DateFormat;
        set
        {
            if (Fmt.DateFormat == value) return;
            Fmt.DateFormat = value;
            DateFormatChanged?.Invoke();
        }
    }

    /// <summary>Raised when dates are shown differently: lists redraw them (and widen their date columns as needed).</summary>
    public static event Action? DateFormatChanged;


    /// <summary>Actual data bytes per elapsed run time, excluding logical rename or skipped-byte progress.</summary>
    internal static double? AverageBytesPerSecond(long bytes, TimeSpan elapsed)
    {
        if (bytes <= 0 || elapsed <= TimeSpan.Zero) return null;
        double rate = bytes / elapsed.TotalSeconds;
        return !double.IsFinite(rate) || rate <= 0 ? null : rate;
    }


    [DisplayText]
    public static string Date(long utcTicks) => utcTicks <= 0 ? string.Empty : Date(new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime());

    /// <summary>
    /// A local time as the date columns show it: by default the culture's short date and long time, with seconds
    /// (release issue I24: minutes alone hide which of two files is newer); otherwise the chosen format as it is.
    /// </summary>
    [DisplayText]
    public static string Date(DateTime local) => Fmt.DateAndTime(local, DateStyle.Column);

    /// <summary>
    /// An item's modified time as far as its listing states it (release issue I45): an FTP server's LIST gives only the
    /// minute, or for older files the day, and showing seconds (or a time of day) would show what nobody stated. A day is
    /// the server's (UTC), so it is not moved into this computer's time zone, which could change the date.
    /// </summary>
    /// <param name="seconds">With seconds whatever the format says: conflicts compare times a minute apart.</param>
    [DisplayText]
    public static string Date(in EntryData e, bool seconds = false)
    {
        if (e.Modified <= 0) return string.Empty;
        if ((e.Flags & EntryFlags.TimeToDay) != 0) return Fmt.Date(new DateTime(e.Modified, DateTimeKind.Utc), DateStyle.Column);
        if ((e.Flags & EntryFlags.TimeToMinute) != 0)
            return Fmt.DateAndTime(new DateTime(e.Modified, DateTimeKind.Utc).ToLocalTime(), DateStyle.ColumnMinutes);
        return seconds ? Fmt.DateAndTime(new DateTime(e.Modified, DateTimeKind.Utc).ToLocalTime(), DateStyle.ColumnSeconds) : Date(e.Modified);
    }

    public static string Attributes(in EntryData e, Location? location = null)
    {
        if (e.Kind is EntryKind.Parent or EntryKind.Drive or EntryKind.Server or EntryKind.Share) return string.Empty;
        if (!EntryPresentation.IsWindowsFileSystem(e, location))
        {
            var letters = new StringBuilder(5);
            if (e.Has(EntryFlags.ReadOnly)) letters.Append('R');
            if (e.Has(EntryFlags.Hidden)) letters.Append('H');
            if (EntryPresentation.IsLink(e, location)) letters.Append('L');
            if (e.Has(EntryFlags.Offline)) letters.Append('O');
            return letters.ToString();
        }
        var a = (FileAttributes)e.Attributes;
        Span<char> s = stackalloc char[8];
        int n = 0;
        if ((a & FileAttributes.ReadOnly) != 0) s[n++] = 'R';
        if ((a & FileAttributes.Hidden) != 0) s[n++] = 'H';
        if ((a & FileAttributes.System) != 0) s[n++] = 'S';
        if ((a & FileAttributes.Archive) != 0) s[n++] = 'A';
        if ((a & FileAttributes.Compressed) != 0) s[n++] = 'C';
        if ((a & FileAttributes.Encrypted) != 0) s[n++] = 'E';
        if ((a & FileAttributes.ReparsePoint) != 0) s[n++] = EntryPresentation.IsLink(e, location) ? 'L' : 'P';
        if (e.Has(EntryFlags.Offline)) s[n++] = 'O';
        return new string(s[..n]);
    }

    public static string SizeCell(in EntryData e, Location? location = null)
    {
        switch (e.Kind)
        {
            case EntryKind.Parent:
                return "<UP>";
            case EntryKind.Drive:
                if (e.Tag is DriveTag t)
                {
                    // Short enough for the size column ("<NOT READY>" was cut off), and as the location menu says it.
                    if (!t.Ready) return t.Kind == DriveKind.NotResponding ? ServicesMsg.DriveNotResponding : ServicesMsg.DriveNotReady;
                    return t.TotalBytes > 0 ? ServicesMsg.DriveFreeSpace(t.FreeBytes) : string.Empty;
                }
                return string.Empty;
            case EntryKind.Server or EntryKind.Share:
                return "<SHARE>";
            case EntryKind.RegistryKey:
                return "<KEY>";
        }
        if (e.IsContainer)
        {
            if (e.Has(EntryFlags.SizeComputed)) return (e.Has(EntryFlags.SizeLowerBound) ? "≥" : "") + Fmt.Size(e.Size, SizeStyle.Compact);
            if (e.Size >= 0) return Fmt.Size(e.Size, SizeStyle.Compact) + "…";
            return EntryPresentation.IsLink(e, location) ? "<LINK>" : "<DIR>";
        }
        return Fmt.Size(e.Size, SizeStyle.Compact);
    }

    public static string SafeName(string name) => DisplayNameEscaping.Escape(name);

    internal const char ZeroWidthSpace = '\u200B';
    internal const char WordJoiner = '\u2060';

    /// <summary>
    /// Display text for a (display-escaped) path in wrapped text: a line can break after a separator, never between a
    /// drive's colon and its separator and never inside a name. Unicode line breaking otherwise finds no break in
    /// "C:\long\path" except after "C:", and then splits names at any character. An escape that <see cref="SafeName"/>
    /// wrote ("\u202E") is not a separator: a line broken after its backslash would show one. For drawing only:
    /// accessible names, tool tips, copies and comparisons keep the plain text.
    /// </summary>
    public static string WrappablePath(string text)
    {
        if (text.IndexOfAny(['\\', '/']) < 0) return text;
        var builder = new System.Text.StringBuilder(text.Length + 16);
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            int unit = c == '\\' ? DisplayNameEscaping.DisplayedUnit(text.AsSpan(i)) : 1;
            builder.Append(text, i, unit);
            i += unit;
            if (i >= text.Length) break;
            char next = text[i];
            bool nextIsSeparator = next is '\\' or '/';
            if (c == ':' && nextIsSeparator) builder.Append(WordJoiner);
            else if (unit == 1 && (c is '\\' or '/') && !nextIsSeparator && !char.IsWhiteSpace(next)) builder.Append(ZeroWidthSpace);
        }
        return builder.ToString();
    }

    /// <summary>Speech-friendly evidence for characters escaped by <see cref="SafeName(string)"/>.</summary>
    public static string? DescribeHiddenNameCharacters(string name) => DisplayNameEscaping.DescribeHiddenNameCharacters(name);

}
