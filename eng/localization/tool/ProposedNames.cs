using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>Rule V-20: a file name that FileCat proposes is a valid one on every system.</summary>
internal static class ProposedNames
{
    private const int Longest = 120;
    private static readonly string[] Devices = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"];

    /// <summary>What is wrong with a text of the role <c>proposedName</c> when its placeholders are at their longest, or null.</summary>
    public static string? Problem(Measure measure, SourceMessage message, MessageText text)
    {
        // Some regional formats write a date with "/", so the date that counts here is not the longest one.
        if (measure.Longest(message, text, a => a.Kind == PlaceholderKind.Date ? "12/31/2026" : null) is not { Length: > 0 } name) return null;
        string? problem =
            name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) is >= 0 and var at ? $"holds {Findings.Quote(name[at].ToString())}, which a file name cannot have on every system"
            : name.Any(char.IsControl) ? "holds a control character"
            : name[0] is ' ' or '.' || name[^1] is ' ' or '.' ? "starts or ends with a space or a period"
            : IsDevice(name) ? "is a device name of Windows"
            : name.Length > Longest ? string.Create(CultureInfo.InvariantCulture, $"has {name.Length} characters with its placeholders at their longest; the most is {Longest}")
            : null;
        return problem is null ? null : "the proposed file name " + problem;
    }

    private static bool IsDevice(string name)
    {
        string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return Devices.Contains(stem) || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³');
    }
}
