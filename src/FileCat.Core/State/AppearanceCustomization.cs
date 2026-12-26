using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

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
    [Technical]
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    [Technical]
    public string BaseTheme { get; set; } = "Classic";
    public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>First enabled rule that matches a file row wins. Only captured listing metadata is consulted.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PanelHighlightRule
{
    [Technical]
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    /// <summary>Any, File or Folder.</summary>
    [Technical]
    public string Kind { get; set; } = "Any";
    /// <summary>A bounded filename glob using only * and ?; empty means any name.</summary>
    public string Glob { get; set; } = string.Empty;
    /// <summary>A literal suffix including its leading dot; empty means any extension.</summary>
    public string Extension { get; set; } = string.Empty;
    /// <summary>None, Compressed, Encrypted, Hidden, System or Link.</summary>
    [Technical]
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
    public const int MaxRuleName = 64;
    public const int MaxGlobLength = 128;

    [Technical]
    public static IReadOnlySet<string> PresetIds { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal",
    };

    /// <summary>The only mutable color roles. These names match ThemePalette's properties exactly.</summary>
    [Technical]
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

    public static AppearanceValidationResult Validate(AppearanceCustomization? appearance, out LocalizedText problem)
    {
        problem = LocalizedText.Empty;
        if (appearance is null) return Fail(StateMsg.AppearanceSettingsMissingText, out problem);
        if (appearance.SchemaVersion > AppearanceCustomization.CurrentSchema)
        {
            problem = StateMsg.AppearanceSettingsWrittenByNewerFileCatText;
            return AppearanceValidationResult.NewerSchema;
        }
        if (appearance.SchemaVersion != AppearanceCustomization.CurrentSchema) return Fail(StateMsg.AppearanceSchemaInvalidText, out problem);
        if (appearance.PresetOverrides is null || appearance.NamedThemes is null || appearance.HighlightRules is null)
            return Fail(StateMsg.AppearanceCollectionsMissingText, out problem);
        if (appearance.PresetOverrides.Count > PresetIds.Count || appearance.NamedThemes.Count > MaxNamedThemes ||
            appearance.HighlightRules.Count > MaxRules) return Fail(StateMsg.AppearanceContainsTooManyThemesRulesText, out problem);
        if (!ValidFont(appearance.ListFontFamily) || !ValidFont(appearance.ContentFontFamily))
            return Fail(StateMsg.ChooseOneInstalledFontFamilyNameText, out problem);
        foreach (var (preset, overrides) in appearance.PresetOverrides)
        {
            if (!PresetIds.Contains(preset)) return Fail(StateMsg.AppearancePresetHasUnknownIdText, out problem);
            if (!ValidOverrides(overrides, out problem)) return AppearanceValidationResult.Invalid;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        // l10n: technical (the ID of the theme that follows the system)
        var names = new HashSet<string>(PresetIds, StringComparer.OrdinalIgnoreCase) { "System" };
        foreach (var copy in appearance.NamedThemes)
        {
            if (copy is null || !ValidId(copy.Id, "user-") || !ids.Add(copy.Id) ||
                !ValidThemeName(copy.Name) || !names.Add(copy.Name) || !PresetIds.Contains(copy.BaseTheme))
                return Fail(StateMsg.NamedThemeHasInvalidDuplicateIdText, out problem);
            if (!ValidOverrides(copy.Overrides, out problem)) return AppearanceValidationResult.Invalid;
        }
        ids.Clear();
        foreach (var rule in appearance.HighlightRules)
        {
            if (ValidRule(rule).Problem is { IsEmpty: false } ruleProblem) return Fail(ruleProblem, out problem);
            if (!ids.Add(rule!.Id)) return Fail(StateMsg.PanelHighlightRuleIDsMustUniqueText, out problem);
        }
        if (JsonSerializer.SerializeToUtf8Bytes(appearance, StateJsonContext.Default.AppearanceCustomization).Length > MaxSerializedBytes)
            return Fail(StateMsg.AppearanceSettingsExceedSafeSizeLimitText, out problem);
        return AppearanceValidationResult.Valid;
    }

    private static AppearanceValidationResult Fail(LocalizedText message, out LocalizedText problem)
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

    private static bool ValidOverrides(Dictionary<string, string>? overrides, out LocalizedText problem)
    {
        problem = LocalizedText.Empty;
        if (overrides is null || overrides.Count > ColorTokens.Count)
        {
            problem = StateMsg.ThemeHasTooManyMissingColorText;
            return false;
        }
        foreach (var (token, color) in overrides)
            if (!ColorTokens.Contains(token) || !ValidColor(color))
            {
                problem = StateMsg.ThemeHasUnknownTokenMalformedColorText;
                return false;
            }
        return true;
    }

    private static bool ValidId(string? id, [Technical] string prefix) => id is { Length: 37 } &&
        id.StartsWith(prefix, StringComparison.Ordinal) &&
        id.AsSpan(prefix.Length).ToString().All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool ValidThemeName(string? name) => ValidLabel(name, 48);

    /// <summary>What is wrong with a rule and the part to correct; an empty problem for a valid rule.</summary>
    public static (PanelRuleField Field, LocalizedText Problem) ValidRule(PanelHighlightRule? rule)
    {
        if (rule is null || !ValidId(rule.Id, "rule-")) return (PanelRuleField.None, StateMsg.RuleIdentityInvalidText);
        if (!ValidLabel(rule.Name, MaxRuleName)) return (PanelRuleField.None, StateMsg.GiveRuleShortNameWithoutPathText);
        if (rule.Kind is not ("Any" or "File" or "Folder")) return (PanelRuleField.Kind, StateMsg.ChooseFileFolderKindText);
        if (rule.Attribute is not ("None" or "Compressed" or "Encrypted" or "Hidden" or "System" or "Link"))
            return (PanelRuleField.Attribute, StateMsg.ChooseKnownListingAttributeText);
        if (!ValidGlob(rule.Glob)) return (PanelRuleField.Glob, StateMsg.UseFilenameGlobAtMost128Text);
        if (!ValidExtension(rule.Extension))
            return (PanelRuleField.Extension, StateMsg.UseShortExtensionBeginningWithDotText);
        if (!ValidColor(rule.NameColor)) return (PanelRuleField.NameColor, StateMsg.UseRrggbbAarrggbbNameColorText);
        if (rule.IconColor is not null && !ValidColor(rule.IconColor))
            return (PanelRuleField.IconColor, StateMsg.UseHexIconColorLeaveItText);
        if (rule.BackgroundColor is not null && !ValidColor(rule.BackgroundColor))
            return (PanelRuleField.Background, StateMsg.UseHexRowBackgroundLeaveItText);
        return (PanelRuleField.None, LocalizedText.Empty);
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
