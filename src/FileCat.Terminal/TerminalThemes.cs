using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;
using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>The theme the person chose and where the choice came from; <see cref="Tokens"/> is null for ANSI and System.</summary>
internal sealed record ThemeChoice(string Id, LocalizedText DisplayName, ThemeTokens? Tokens, LocalizedText Source, LocalizedText? Warning = null)
{
    internal bool IsSystem => Id == TerminalThemes.SystemId;

    internal static readonly ThemeChoice Ansi = new(TerminalThemes.AnsiId, TerminalText.Code(TerminalThemes.AnsiId), null, TerminalMsg.ThemeDefaultText);
}

/// <summary>
/// The terminal theme file, <c>terminal-theme.json</c> beside <c>terminal-keys.json</c> (spec §3.7): the chosen theme,
/// whether to follow the desktop's theme, whether <c>LS_COLORS</c> applies, and user themes (§3.10). It never writes the
/// desktop's settings.
/// </summary>
internal sealed class TerminalThemeState : IVersionedState
{
    public int SchemaVersion { get; set; } = TerminalThemes.Schema;
    public string? Theme { get; set; }
    public bool FollowDesktop { get; set; }
    /// <summary>"auto" (the default) or "off".</summary>
    [Technical]
    public string LsColors { get; set; } = "auto";
    /// <summary>User themes by name: token names to colors, with an optional "base" theme and "isDark".</summary>
    public Dictionary<string, Dictionary<string, JsonElement>> Themes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(TerminalThemeState))]
internal sealed partial class TerminalThemeJsonContext : JsonSerializerContext;

/// <summary>
/// Theme names, precedence and persistence (spec §3.7): <c>--theme</c>, then <c>FILECAT_THEME</c>, then the theme file
/// (where <c>followDesktop</c> wins over its chosen ID), else <c>ANSI</c>. IDs and display names match without case; an
/// unknown name is reported once and the default is used.
/// </summary>
internal static class TerminalThemes
{
    internal const int Schema = 1;
    [Technical]
    internal const string FileName = "terminal-theme.json", AnsiId = "ANSI", SystemId = "System";

    /// <summary>The name System once had in the list: a theme file or an option may still hold it.</summary>
    // l10n: stored-form (a theme ID's old alias)
    private const string SystemAlias = "System (light or dark)";

    /// <summary>Every built-in theme in picker order: ANSI first, the eight painted themes, then System.</summary>
    internal static IReadOnlyList<string> Ids { get; } = [AnsiId, .. ThemeTokens.All.Select(t => t.Name), SystemId];

    /// <summary>
    /// The picker's list (I-15): the built-in themes, with the theme file's user themes before System, a gallery of what
    /// the person defined there (Solarized, Gruvbox or Nord, §3.10), each previewed and checked as a user theme. A user
    /// theme named like a built-in one is not listed twice: the built-in one wins, as <see cref="Named"/> resolves it.
    /// </summary>
    internal static IReadOnlyList<string> PickerIds(TerminalThemeState file) =>
    [
        .. Ids.Take(Ids.Count - 1),
        .. file.Themes.Keys.Where(name => !IsBuiltIn(name)).Order(StringComparer.OrdinalIgnoreCase),
        SystemId,
    ];

    private static bool IsBuiltIn(string name)
    {
        string trimmed = name.Trim();
        return trimmed.Equals(AnsiId, StringComparison.OrdinalIgnoreCase) || trimmed.Equals(SystemId, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals(SystemAlias, StringComparison.OrdinalIgnoreCase) || ThemeTokens.Find(trimmed) is not null;
    }

    /// <summary>A picker entry's name: a built-in theme's, or a user theme's own display name, marked as the user's.</summary>
    internal static LocalizedText PickerName(string id, TerminalThemeState file) =>
        Ids.Contains(id) ? DisplayName(id) : Named(id, file, SavedSource) is { Tokens: { } tokens } choice && choice.Id == id
            ? Fmt.Gap(tokens.DisplayName, TerminalMsg.UserThemeMarkText)
            : Fmt.Gap(TerminalEvidence.OutsideText(id), TerminalMsg.UserThemeRefusedMarkText);

    /// <summary>The source of a theme that the theme file names.</summary>
    private static LocalizedText SavedSource => TerminalText.Code(FileName);

    /// <summary>A picker entry's description; a user theme says where it comes from and any warning its check gave.</summary>
    internal static LocalizedText PickerDescription(string id, TerminalThemeState file)
    {
        if (Ids.Contains(id)) return Description(id);
        return Fmt.Sentences(TerminalMsg.UserThemeFromFileText(FileName), Named(id, file, SavedSource).Warning);
    }

    internal static LocalizedText DisplayName(string id) => id switch
    {
        AnsiId => TerminalMsg.AnsiThemeText,
        SystemId => TerminalMsg.SystemThemeText,
        _ => ThemeTokens.Find(id)?.DisplayName ?? TerminalEvidence.OutsideText(id),
    };

    internal static LocalizedText Description(string id) => id switch
    {
        AnsiId => TerminalMsg.AnsiThemeDescriptionText,
        SystemId => TerminalMsg.SystemThemeDescriptionText,
        _ => ThemeTokens.Find(id)!.Description,
    };

    /// <summary>The theme file's path beside the key overrides, or null where there is no settings folder.</summary>
    internal static string? PathBeside(string? keyOverridesPath) =>
        keyOverridesPath is null ? null : Path.Join(Path.GetDirectoryName(keyOverridesPath), FileName);

    /// <summary>The theme file, or defaults; a problem with it is reported and the defaults are used.</summary>
    internal static TerminalThemeState Load(string? path, out LocalizedText? problem)
    {
        problem = null;
        if (path is null) return new TerminalThemeState();
        try
        {
            var state = JsonFileStore.Load(path, TerminalThemeJsonContext.Default.TerminalThemeState, Schema, () => new TerminalThemeState(),
                out var status);
            if (status is StateLoadStatus.CorruptUsingDefaults or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly
                && File.Exists(path))
                problem = TerminalMsg.ThemeFileCouldNotReadText(FileName);
            state.Themes = new Dictionary<string, Dictionary<string, JsonElement>>(state.Themes ?? new(), StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            problem = TerminalMsg.ThemeFileCouldNotReadProblemText(FileName, ErrorText.ForPeople(ex));
            return new TerminalThemeState();
        }
    }

    /// <summary>Saves the theme file under the shared writer claim; false with the reason when it cannot be saved.</summary>
    internal static bool Save(string? path, TerminalThemeState state, out LocalizedText? problem)
    {
        problem = null;
        if (path is null)
        {
            problem = TerminalMsg.NoSettingsFolderSoThemeKeptText;
            return false;
        }
        if (ProcessAuthority.IsElevatedOrRoot)
        {
            problem = TerminalMsg.ElevatedSessionSavesNothingSoThemeKeptText;
            return false;
        }
        try
        {
            WorkspaceAutosaveSlot.WithShortWriterLock(path, verify =>
            {
                JsonFileStore.Load(path, TerminalThemeJsonContext.Default.TerminalThemeState, Schema, () => new TerminalThemeState(), out var status);
                if (status is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly)
                    throw Fault.New<IOException>(TerminalMsg.ThemeFileReadOnlyText(FileName));
                verify();
                JsonFileStore.Save(path, state, TerminalThemeJsonContext.Default.TerminalThemeState);
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            problem = ErrorText.ForPeople(ex);
            return false;
        }
    }

    /// <summary>
    /// The theme to show, first match wins: <paramref name="option"/> (<c>--theme</c>), <c>FILECAT_THEME</c>, the theme file
    /// (its <c>followDesktop</c> before its chosen ID), else ANSI. An unknown name gives ANSI with a warning.
    /// </summary>
    internal static ThemeChoice Choose(string? option, Func<string, string?> env, TerminalThemeState file, Func<string?> desktopTheme)
    {
        if (option is not null) return Named(option, file, TerminalText.Code(TerminalLookHost.ThemeArgument));
        if (env("FILECAT_THEME") is { Length: > 0 } variable) return Named(variable, file, TerminalText.Code("FILECAT_THEME"));
        if (file.FollowDesktop)
            return desktopTheme() is { Length: > 0 } desktop ? Named(desktop, file, TerminalMsg.DesktopsThemeText)
                : ThemeChoice.Ansi with { Source = TerminalMsg.DesktopsThemeCouldNotReadText };
        if (file.Theme is { Length: > 0 } saved) return Named(saved, file, SavedSource);
        return ThemeChoice.Ansi;
    }

    /// <summary>The theme named <paramref name="name"/> (an ID, a display name or a user theme), or ANSI with a warning.</summary>
    internal static ThemeChoice Named(string name, TerminalThemeState file, LocalizedText source)
    {
        string trimmed = name.Trim();
        if (trimmed.Equals(AnsiId, StringComparison.OrdinalIgnoreCase)) return ThemeChoice.Ansi with { Source = source };
        if (trimmed.Equals(SystemId, StringComparison.OrdinalIgnoreCase) || trimmed.Equals(SystemAlias, StringComparison.OrdinalIgnoreCase))
            return new ThemeChoice(SystemId, TerminalText.Code(SystemId), null, source);
        if (ThemeTokens.Find(trimmed) is { } builtIn) return new ThemeChoice(builtIn.Name, builtIn.DisplayName, builtIn, source);
        if (file.Themes.TryGetValue(trimmed, out var user)) return UserTheme(trimmed, user, source);
        return ThemeChoice.Ansi with
        {
            Source = source,
            Warning = TerminalMsg.ThemeUnknownText(TerminalEvidence.OutsideText(trimmed), source),
        };
    }

    /// <summary>
    /// A user theme (spec §3.10): its tokens over a base theme's. A Text below 3:1 on its page refuses the theme (ANSI is used);
    /// below 4.5:1 it is used with a warning. A token that is not a color is reported and the base's is kept.
    /// </summary>
    internal static ThemeChoice UserTheme(string name, IReadOnlyDictionary<string, JsonElement> values, LocalizedText source)
    {
        var problems = new List<LocalizedText>();
        string? Text([Technical] string key) => values.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is { Key: not null } pair &&
            pair.Value.ValueKind == JsonValueKind.String ? pair.Value.GetString() : null;
        bool? dark = values.FirstOrDefault(pair => pair.Key.Equals("isDark", StringComparison.OrdinalIgnoreCase)) is { Key: not null } d &&
            d.Value.ValueKind is JsonValueKind.True or JsonValueKind.False ? d.Value.GetBoolean() : null;
        var baseTokens = Text("base") is { } baseName && ThemeTokens.Find(baseName) is { } found ? found
            : dark == false ? ThemeTokens.Classic : ThemeTokens.ClassicDark;
        var colors = TokenProperties.ToDictionary(p => p.Name, p => (string)p.GetValue(baseTokens)!, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            if (key.Equals("base", StringComparison.OrdinalIgnoreCase) || key.Equals("isDark", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("displayName", StringComparison.OrdinalIgnoreCase)) continue;
            if (!colors.ContainsKey(key))
            {
                problems.Add(TerminalMsg.NotThemeTokenText(TerminalEvidence.OutsideText(key)));
                continue;
            }
            string? color = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            try
            {
                if (color is null) throw new FormatException();
                ThemeColor.ParseArgb(color);
                colors[key] = color;
            }
            catch (FormatException)
            {
                problems.Add(TerminalMsg.NotColorText(TerminalEvidence.OutsideText(key), ColorForm));
            }
        }
        var tokens = Create(name, dark ?? baseTokens.IsDark, colors, Text("displayName") ?? name, baseTokens.UseFlatChrome);
        // The words and names of the file are escaped here, once, for every place that shows them (core review round 2, #6).
        var shown = TerminalEvidence.OutsideText(name);
        LocalizedText? warning = problems.Count > 0
            ? TerminalMsg.UserThemeProblemsText(shown, Fmt.Clauses([.. problems])) : null;
        // Its own body text decides: below 3:1 the theme is refused; below 4.5:1 it is the person's choice, with a warning.
        var page = tokens.Flat(tokens.Panel);
        double body = ThemeColor.Contrast(ThemeColor.Opaque(tokens.Text, page), page);
        if (body < Gates.NonText)
            return ThemeChoice.Ansi with
            {
                Source = source,
                Warning = TerminalMsg.UserThemeRefusedText(shown, body),
            };
        if (body < Gates.Text)
            warning = Fmt.Sentences(warning, TerminalMsg.UserThemeHardToReadText(shown, body));
        return new ThemeChoice(name, tokens.DisplayName, tokens, source, warning);
    }

    /// <summary>The token properties a user theme may set: every color string of <see cref="ThemeTokens"/>.</summary>
    private static readonly PropertyInfo[] TokenProperties = typeof(ThemeTokens).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(string) && p.Name is not (nameof(ThemeTokens.Name) or nameof(ThemeTokens.DisplayName) or nameof(ThemeTokens.Description)))
        .ToArray();

    /// <summary>How the theme file writes a color.</summary>
    [Technical]
    private const string ColorForm = "#RRGGBB";

    private static ThemeTokens Create(string name, bool dark, IReadOnlyDictionary<string, string> colors, string displayName, bool flat)
    {
        var constructor = typeof(ThemeTokens).GetConstructors().Single(c => c.GetParameters().Length > 10);
        object?[] arguments = constructor.GetParameters().Select(parameter => parameter.Name switch
        {
            nameof(ThemeTokens.Name) => name,
            nameof(ThemeTokens.IsDark) => (object)dark,
            _ => colors[parameter.Name!],
        }).ToArray();
        var tokens = (ThemeTokens)constructor.Invoke(arguments);
        tokens = tokens with
        {
            DisplayName = TerminalEvidence.OutsideText(displayName),
            Description = TerminalMsg.UserThemeFromFileText(FileName),
            UseFlatChrome = flat,
            TextCompressed = colors[nameof(ThemeTokens.TextCompressed)],
            TextEncrypted = colors[nameof(ThemeTokens.TextEncrypted)],
            MenuBackground = colors[nameof(ThemeTokens.MenuBackground)],
        };
        return tokens;
    }

    /// <summary>The desktop's chosen theme ("System" or a theme's ID) from its settings.json in <paramref name="settingsFolder"/>.</summary>
    internal static string? DesktopTheme(string? settingsFolder)
    {
        if (settingsFolder is null) return null;
        string path = Path.Join(settingsFolder, "settings.json");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length > 8 * 1024 * 1024) return null;
            using var document = JsonDocument.Parse(File.ReadAllBytes(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Name.Equals("Theme", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                    return property.Value.GetString();
            return SystemId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
