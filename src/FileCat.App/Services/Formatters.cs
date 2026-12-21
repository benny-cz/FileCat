using System.Globalization;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>Culture-aware display formatting only; nothing here is persisted (plan §19.4).</summary>
public static class Formatters
{
    private static string _dateFormat = "Culture";

    /// <summary>"Culture" (the system's short date and long time, with seconds) or a .NET date format.</summary>
    public static string DateFormat
    {
        get => _dateFormat;
        set
        {
            if (_dateFormat == value) return;
            _dateFormat = value;
            DateFormatChanged?.Invoke();
        }
    }

    /// <summary>Raised when dates are shown differently: lists redraw them (and widen their date columns as needed).</summary>
    public static event Action? DateFormatChanged;

    public static string Size(long bytes) => Core.Resources.SizeText.Compact(bytes);

    /// <summary>Size with a unit for sentences and status lines ("85 bytes", "12.4 MB").</summary>
    public static string SizeWithUnit(long bytes) => bytes < 0 ? "unknown size" : bytes < 1024 ? (bytes == 1 ? "1 byte" : bytes.ToString("N0", CultureInfo.CurrentCulture) + " bytes") : bytes < 1_000_000 ? (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB" : Size(bytes);

    /// <summary>
    /// A data rate with its unit for status lines ("512 bytes/s", "102.4 KB/s", "2.86 MB/s"). The panels' compact size
    /// has no unit below a megabyte, which read "10,229/s" and "limited to 104,857/s" (RC rehearsal, 18 December 2026).
    /// </summary>
    public static string Rate(double bytesPerSecond) =>
        !double.IsFinite(bytesPerSecond) || bytesPerSecond <= 0 ? "0 bytes/s"
        : bytesPerSecond < 1 ? "<1 byte/s"
        : SizeWithUnit(bytesPerSecond >= long.MaxValue ? long.MaxValue : (long)Math.Round(bytesPerSecond)) + "/s";

    /// <summary>Actual data bytes per elapsed run time, excluding logical rename or skipped-byte progress.</summary>
    internal static string? AverageDataRate(long bytes, TimeSpan elapsed)
    {
        if (bytes <= 0 || elapsed <= TimeSpan.Zero) return null;
        double rate = bytes / elapsed.TotalSeconds;
        if (!double.IsFinite(rate) || rate <= 0) return null;
        if (rate < 1) return "<1 byte/s";
        if (rate < 1024) return rate.ToString("0.#", CultureInfo.CurrentCulture) + " bytes/s";
        return SizeWithUnit(rate >= long.MaxValue ? long.MaxValue : (long)Math.Round(rate)) + "/s";
    }

    public static string ExactSize(long bytes) =>
        bytes < 0 ? "unknown" : bytes.ToString("N0", CultureInfo.CurrentCulture) + (bytes == 1 ? " byte" : " bytes");

    public static string Date(long utcTicks) => utcTicks <= 0 ? string.Empty : Date(new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime());

    /// <summary>
    /// A local time as the date columns show it: by default the culture's short date and long time, with seconds
    /// (release issue I24: minutes alone hide which of two files is newer); otherwise the chosen format as it is.
    /// </summary>
    public static string Date(DateTime local) =>
        DateFormat == "Culture" ? local.ToString("G", CultureInfo.CurrentCulture) : local.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// An item's modified time as far as its listing states it (release issue I45): an FTP server's LIST gives only the
    /// minute, or for older files the day, and showing seconds (or a time of day) would show what nobody stated. A day is
    /// the server's (UTC), so it is not moved into this computer's time zone, which could change the date.
    /// </summary>
    public static string Date(in EntryData e, bool seconds = false)
    {
        if (e.Modified <= 0) return string.Empty;
        if ((e.Flags & EntryFlags.TimeToDay) != 0)
        {
            var day = new DateTime(e.Modified, DateTimeKind.Utc);
            return DateFormat == "Culture" ? day.ToString("d", CultureInfo.CurrentCulture) : day.ToString(DatePart(DateFormat), CultureInfo.InvariantCulture);
        }
        if ((e.Flags & EntryFlags.TimeToMinute) != 0)
        {
            var local = new DateTime(e.Modified, DateTimeKind.Utc).ToLocalTime();
            return DateFormat == "Culture" ? local.ToString("g", CultureInfo.CurrentCulture) : local.ToString(WithoutSeconds(DateFormat), CultureInfo.InvariantCulture);
        }
        return seconds ? DateWithSeconds(e.Modified) : Date(e.Modified);
    }

    /// <summary>A .NET date format up to its time (hours, minutes, seconds, AM/PM): "dd.MM.yyyy HH:mm:ss" → "dd.MM.yyyy".</summary>
    internal static string DatePart(string format)
    {
        int time = format.IndexOfAny(['H', 'h', 'm', 's', 't', 'f', 'F']);
        string date = (time < 0 ? format : format[..time]).TrimEnd(' ', ',', 'T', '-', '/', '.', ':');
        return date.Length > 0 ? date : "d";
    }

    /// <summary>A .NET date format without seconds and their fractions: "dd.MM.yyyy HH:mm:ss" → "dd.MM.yyyy HH:mm".</summary>
    internal static string WithoutSeconds(string format)
    {
        string f = System.Text.RegularExpressions.Regex.Replace(format, @"[:.]?s{1,2}([.,][fF]+)?", "");
        return f.Length > 0 ? f : "g";
    }

    /// <summary>
    /// A time as the date columns show it, with seconds (conflicts compare times a minute apart): the culture's long
    /// time ("9/29/2026 5:29:34 AM"), or the chosen format with seconds after its minutes.
    /// </summary>
    public static string DateWithSeconds(long utcTicks)
    {
        if (utcTicks <= 0) return string.Empty;
        var local = new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();
        if (DateFormat == "Culture") return local.ToString("G", CultureInfo.CurrentCulture);
        string format = DateFormat.Contains("ss", StringComparison.Ordinal) || !DateFormat.Contains("mm", StringComparison.Ordinal)
            ? DateFormat
            : DateFormat.Replace("mm", "mm:ss", StringComparison.Ordinal);
        return local.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The time left as people say it (release issue I26): "about 40 s left", or "2–4 min left" while the likely and the
    /// pessimistic times differ. Longer times are rounded more coarsely, so the text does not flicker second by second.
    /// </summary>
    public static string TimeLeft(TimeSpan likely, TimeSpan pessimistic) => TimeSpanRange(likely, pessimistic) + " left";

    /// <summary>The same without "left", for a label that says it already ("Time left: 2–4 min").</summary>
    public static string TimeSpanRange(TimeSpan likely, TimeSpan pessimistic)
    {
        double low = Round(likely.TotalSeconds), high = Round(Math.Max(likely.TotalSeconds, pessimistic.TotalSeconds));
        if (high < 10) return "a few seconds";
        if (high <= low * 1.15 || high - low <= 10) return $"about {Duration(low)}";
        if (low < 10) return $"up to {Duration(high)}";
        // One unit for both ends where they share it: "20–40 s", "2–4 min".
        if (high < 60) return $"{low:0}–{high:0} s";
        if (low >= 120 && high < 3600 && low % 60 == 0 && high % 60 == 0) return $"{low / 60:0}–{high / 60:0} min";
        return $"{Duration(low)} – {Duration(high)}";

        static double Round(double seconds)
        {
            double step = seconds < 60 ? 5 : seconds < 120 ? 10 : seconds < 600 ? 30 : seconds < 3600 ? 60 : seconds < 36_000 ? 300 : 1800;
            return Math.Round(seconds / step) * step;
        }

        static string Duration(double seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            if (seconds < 60) return $"{seconds:0} s";
            if (seconds < 3600) return t.Seconds == 0 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalMinutes} min {t.Seconds} s";
            return t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min";
        }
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
                    if (!t.Ready) return t.DriveType == "Not responding" ? "no response" : "not ready";
                    return t.TotalBytes > 0 ? $"{Size(t.FreeBytes)} free" : string.Empty;
                }
                return string.Empty;
            case EntryKind.Server or EntryKind.Share:
                return "<SHARE>";
            case EntryKind.RegistryKey:
                return "<KEY>";
        }
        if (e.IsContainer)
        {
            if (e.Has(EntryFlags.SizeComputed)) return (e.Has(EntryFlags.SizeLowerBound) ? "≥" : "") + Size(e.Size);
            if (e.Size >= 0) return Size(e.Size) + "…";
            return EntryPresentation.IsLink(e, location) ? "<LINK>" : "<DIR>";
        }
        return Size(e.Size);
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

    public static string Plural(int n, string singular, string plural) =>
        n.ToString("N0", CultureInfo.CurrentCulture) + " " + (n == 1 ? singular : plural);
}
