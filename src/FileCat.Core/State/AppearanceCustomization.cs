using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;

namespace FileCat.Core.State;

/// <summary>
/// Inert desktop appearance data. The eight shipped palettes are identified by their stable IDs and never rewritten.
/// The terminal's independent terminal-theme.json is intentionally outside this model.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AppearanceCustomization
{
    public const int CurrentSchema = 1;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public Dictionary<string, Dictionary<string, string>> PresetOverrides { get; set; } = new(StringComparer.Ordinal);
    public List<NamedThemeCopy> NamedThemes { get; set; } = [];
    public List<PanelHighlightRule> HighlightRules { get; set; } = [];
    /// <summary>A single preferred installed family; the renderer supplies portable fallback fonts.</summary>
    public string ListFontFamily { get; set; } = string.Empty;
    /// <summary>A single preferred installed family; fixed-cell views require a monospaced face.</summary>
    public string ContentFontFamily { get; set; } = string.Empty;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class NamedThemeCopy
{
    /// <summary>Stable user ID, independent of the displayed name.</summary>
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BaseTheme { get; set; } = "Classic";
    public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>First enabled rule that matches a file row wins. Only captured listing metadata is consulted.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PanelHighlightRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    /// <summary>Any, File or Folder.</summary>
    public string Kind { get; set; } = "Any";
    /// <summary>A bounded filename glob using only * and ?; empty means any name.</summary>
    public string Glob { get; set; } = string.Empty;
    /// <summary>A literal suffix including its leading dot; empty means any extension.</summary>
    public string Extension { get; set; } = string.Empty;
    /// <summary>None, Compressed, Encrypted, Hidden, System or Link.</summary>
    public string Attribute { get; set; } = "None";
    public string NameColor { get; set; } = "#000000";
    public string? IconColor { get; set; }
    public string? BackgroundColor { get; set; }
}

public enum AppearanceValidationResult { Valid, NewerSchema, Invalid }

/// <summary>Bound and validate appearance input before any Avalonia resource or glob matcher is created.</summary>
public static class AppearanceCustomizationPolicy
{
    public const int MaxSerializedBytes = 64 * 1024;
    public const int MaxNamedThemes = 24;
    public const int MaxRules = 64;
    public const int MaxGlobLength = 128;

    public static IReadOnlySet<string> PresetIds { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal",
    };

    /// <summary>The only mutable color roles. These names match ThemePalette's properties exactly.</summary>
    public static IReadOnlySet<string> ColorTokens { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Window", "Panel", "PanelInactive", "Header", "Text", "TextMuted", "TextDim", "TextDirectory",
        "TextArchive", "TextExecutable", "TextLink", "TextMarked", "MarkedBackground", "FocusBackground",
        "FocusText", "FocusBorder", "FocusInactiveBorder", "ActiveAccent", "TargetAccent", "GridLine",
        "HeaderText", "KeyBarBackground", "KeyBarKey", "KeyBarLabel", "StatusBackground", "Warning",
        "Error", "Success", "Progress", "Card", "Border", "Backdrop", "FolderIcon", "FileIcon",
        "ArchiveIcon", "DriveIcon", "ExecIcon", "ImageIcon", "CodeIcon", "ChangedByte", "SearchHit",
        "MenuBackground", "IconTint", "TextCompressed", "TextEncrypted",
    };

    public static AppearanceValidationResult Validate(AppearanceCustomization? appearance, out string problem)
    {
        problem = string.Empty;
        if (appearance is null) return Fail("Appearance settings are missing.", out problem);
        if (appearance.SchemaVersion > AppearanceCustomization.CurrentSchema)
        {
            problem = "Appearance settings were written by a newer FileCat.";
            return AppearanceValidationResult.NewerSchema;
        }
        if (appearance.SchemaVersion != AppearanceCustomization.CurrentSchema) return Fail("Appearance schema is invalid.", out problem);
        if (appearance.PresetOverrides is null || appearance.NamedThemes is null || appearance.HighlightRules is null)
            return Fail("Appearance collections are missing.", out problem);
        if (appearance.PresetOverrides.Count > PresetIds.Count || appearance.NamedThemes.Count > MaxNamedThemes ||
            appearance.HighlightRules.Count > MaxRules) return Fail("Appearance contains too many themes or rules.", out problem);
        if (!ValidFont(appearance.ListFontFamily) || !ValidFont(appearance.ContentFontFamily))
            return Fail("Choose one installed font family name, without a path or URI.", out problem);
        foreach (var (preset, overrides) in appearance.PresetOverrides)
        {
            if (!PresetIds.Contains(preset)) return Fail("An appearance preset has an unknown ID.", out problem);
            if (!ValidOverrides(overrides, out problem)) return AppearanceValidationResult.Invalid;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(PresetIds, StringComparer.OrdinalIgnoreCase) { "System" };
        foreach (var copy in appearance.NamedThemes)
        {
            if (copy is null || !ValidId(copy.Id, "user-") || !ids.Add(copy.Id) ||
                !ValidThemeName(copy.Name) || !names.Add(copy.Name) || !PresetIds.Contains(copy.BaseTheme))
                return Fail("A named theme has an invalid or duplicate ID, name or base.", out problem);
            if (!ValidOverrides(copy.Overrides, out problem)) return AppearanceValidationResult.Invalid;
        }
        ids.Clear();
        foreach (var rule in appearance.HighlightRules)
        {
            if (!ValidRule(rule, out problem)) return AppearanceValidationResult.Invalid;
            if (!ids.Add(rule!.Id)) return Fail("Panel highlight rule IDs must be unique.", out problem);
        }
        if (JsonSerializer.SerializeToUtf8Bytes(appearance, StateJsonContext.Default.AppearanceCustomization).Length > MaxSerializedBytes)
            return Fail("Appearance settings exceed the safe size limit.", out problem);
        return AppearanceValidationResult.Valid;
    }

    private static AppearanceValidationResult Fail(string message, out string problem)
    {
        problem = message;
        return AppearanceValidationResult.Invalid;
    }

    public static bool ValidColor(string? color)
    {
        if (color is null || color.Length is not (7 or 9) || color[0] != '#') return false;
        foreach (char c in color.AsSpan(1))
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    public static bool ValidFont(string? family)
    {
        if (family is null || family.Length > 96) return false;
        if (family.Length == 0) return true;
        if (family != family.Trim()) return false;
        return SafeScalars(family) && family.All(c => c is not ('/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or ','));
    }

    private static bool ValidOverrides(Dictionary<string, string>? overrides, out string problem)
    {
        problem = string.Empty;
        if (overrides is null || overrides.Count > ColorTokens.Count)
        {
            problem = "A theme has too many or missing color overrides.";
            return false;
        }
        foreach (var (token, color) in overrides)
            if (!ColorTokens.Contains(token) || !ValidColor(color))
            {
                problem = "A theme has an unknown token or malformed color.";
                return false;
            }
        return true;
    }

    private static bool ValidId(string? id, string prefix) => id is { Length: 37 } &&
        id.StartsWith(prefix, StringComparison.Ordinal) &&
        id.AsSpan(prefix.Length).ToString().All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool ValidThemeName(string? name) => ValidLabel(name, 48);

    public static bool ValidRule(PanelHighlightRule? rule, out string problem)
    {
        problem = string.Empty;
        if (rule is null || !ValidId(rule.Id, "rule-")) problem = "Rule identity is invalid.";
        else if (!ValidLabel(rule.Name, 64)) problem = "Give the rule a short name without a path separator.";
        else if (rule.Kind is not ("Any" or "File" or "Folder")) problem = "Choose a file or folder kind.";
        else if (rule.Attribute is not ("None" or "Compressed" or "Encrypted" or "Hidden" or "System" or "Link"))
            problem = "Choose a known listing attribute.";
        else if (!ValidGlob(rule.Glob)) problem = "Use a filename glob of at most 128 characters with * and ? only.";
        else if (!ValidExtension(rule.Extension)) problem = "Use a short extension beginning with a dot, or leave it empty.";
        else if (!ValidColor(rule.NameColor)) problem = "Use #RRGGBB or #AARRGGBB for the name color.";
        else if (rule.IconColor is not null && !ValidColor(rule.IconColor)) problem = "Use a hex icon color or leave it empty.";
        else if (rule.BackgroundColor is not null && !ValidColor(rule.BackgroundColor))
            problem = "Use a hex row background or leave it empty.";
        return problem.Length == 0;
    }

    private static bool ValidLabel(string? name, int maximum) => name is { Length: > 0 } && name.Length <= maximum &&
        name == name.Trim() && SafeScalars(name) && name.All(c => c is not ('/' or '\\'));

    private static bool ValidGlob(string? glob) => glob is not null && glob.Length <= MaxGlobLength &&
        SafeScalars(glob) && glob.All(c => c is not ('/' or '\\' or '[' or ']'));

    private static bool ValidExtension(string? extension) => extension is not null && extension.Length <= 24 &&
        (extension.Length == 0 || extension[0] == '.' && extension.Length > 1 &&
            ValidExtensionCharacters(extension[1..]));

    private static bool ValidExtensionCharacters(string text)
    {
        if (!SafeScalars(text)) return false;
        foreach (Rune rune in text.EnumerateRunes())
            if (!Rune.IsLetterOrDigit(rune) && rune.Value is not ('-' or '_')) return false;
        return true;
    }

    private static bool SafeScalars(string text)
    {
        for (int i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out Rune rune)) return false;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format) return false;
            i += rune.Utf16SequenceLength;
        }
        return true;
    }
}
