using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using System.Text.Json;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>What a theme draws behind functional surfaces.</summary>
public enum ThemeEffect
{
    None,
    /// <summary>Quiet circuitry and crisp green edges.</summary>
    Cyberpunk,
    /// <summary>Lava-lamp light and slowly drifting colors in decorative regions.</summary>
    Psychedelic,
    /// <summary>Riveted, rusty iron with gears, and stained glass above and below.</summary>
    Steampunk,
}

/// <summary>
/// Semantic color tokens (plan §18.2). Themes change colors, never control order or status meaning;
/// every state also has a non-color cue drawn by the controls (mark glyph, focus outline, target label).
/// Panel colors may be translucent where a theme's effect shows through them.
/// </summary>
public sealed record ThemePalette(
    string Name, bool IsDark,
    string Window, string Panel, string PanelInactive, string Header, string Text, string TextMuted, string TextDim,
    string TextDirectory, string TextArchive, string TextExecutable, string TextLink,
    string TextMarked, string MarkedBackground, string FocusBackground, string FocusText, string FocusBorder, string FocusInactiveBorder,
    string ActiveAccent, string TargetAccent, string GridLine, string HeaderText,
    string KeyBarBackground, string KeyBarKey, string KeyBarLabel, string StatusBackground,
    string Warning, string Error, string Success, string Progress,
    string Card, string Border, string Backdrop,
    string FolderIcon, string FileIcon, string ArchiveIcon, string DriveIcon, string ExecIcon, string ImageIcon, string CodeIcon,
    string ChangedByte, string SearchHit)
{
    /// <summary>The name people see (the stored name stays <see cref="Name"/>).</summary>
    public string DisplayName { get; init; } = Name;

    /// <summary>One line for the theme picker.</summary>
    public string Description { get; init; } = "";

    public ThemeEffect Effect { get; init; }

    /// <summary>Behind the menu bar (transparent where the window or a theme's glass should show).</summary>
    public string MenuBackground { get; init; } = "#00000000";

    /// <summary>Icons drawn in one color by their brightness (a phosphor screen), or null for their own colors.</summary>
    public string? IconTint { get; init; }

    /// <summary>Font families for the whole window (a terminal look), or null for the platform's own.</summary>
    public string? FontFamily { get; init; }

    /// <summary>Square controls and text-oriented workspace chrome.</summary>
    public bool UseFlatChrome { get; init; }

    /// <summary>
    /// Names of NTFS-compressed items: blue, as Explorer and Open Salamander draw them, in the theme's own shade (readable
    /// on its panel at 4.5:1, apart from its folder, archive, and program colors). The attribute column says "C" too.
    /// </summary>
    public required string TextCompressed { get; init; }

    /// <summary>
    /// Names of EFS-encrypted items: green, as Explorer and Open Salamander draw them, in the theme's shade ("E"); High
    /// Contrast uses magenta, its green being the marked items' color.
    /// </summary>
    public required string TextEncrypted { get; init; }

    public static readonly ThemePalette Classic = new("Classic", false,
        "#F3F3F3", "#FFFFFF", "#FBFBFB", "#F0F0F0", "#1B1B1B", "#5E5E5E", "#8A8A8A",
        "#1B1B1B", "#7A4A00", "#0B5E0B", "#0B4F9E",
        "#C00000", "#FFEDED", "#CCE4F7", "#000000", "#0063B1", "#888888",
        "#0063B1", "#B8730A", "#EBEBEB", "#444444",
        "#E9E9E9", "#0063B1", "#1B1B1B", "#EDEDED",
        "#9D5D00", "#C42B1C", "#0F7B0F", "#0063B1",
        "#FFFFFF", "#CFCFCF", "#66000000",
        "#E3A21A", "#8A8A8A", "#C8742B", "#5A6B7C", "#2E8B57", "#3C8DDE", "#7D56C2",
        "#FFD7A8", "#FFF3A0")
    {
        DisplayName = "Classic", Description = "Light, calm, and familiar.",
        TextCompressed = "#0000FF", TextEncrypted = "#13850D",
    };

    public static readonly ThemePalette ClassicDark = new("ClassicDark", true,
        "#1C1C1C", "#232323", "#202020", "#2B2B2B", "#E8E8E8", "#A6A6A6", "#7C7C7C",
        "#E8E8E8", "#E3B26B", "#8FD18F", "#7FB8FF",
        "#FF6B6B", "#3A2426", "#0B4A7A", "#FFFFFF", "#3A96FF", "#727272",
        "#3A96FF", "#E0A030", "#303030", "#C8C8C8",
        "#1A1A1A", "#5BA8FF", "#E0E0E0", "#1E1E1E",
        "#F0B34C", "#FF6A5C", "#6CCB6C", "#3A96FF",
        "#2A2A2A", "#444444", "#88000000",
        "#E8B040", "#A0A0A0", "#E09050", "#8FA3B8", "#5CC08A", "#6AB0F0", "#A98BE8",
        "#6B4A20", "#5A5320")
    {
        DisplayName = "Classic Dark", Description = "Dark and quiet for long sessions.",
        TextCompressed = "#6CB2FF", TextEncrypted = "#26A65B",
    };

    public static readonly ThemePalette Cyberpunk = new("Cyberpunk", true,
        "#06110D", "#F20A1812", "#F20A1511", "#10251B", "#E2F4E8", "#9BBEAA", "#718D7B",
        "#9CF0B1", "#F3C875", "#D4A1EB", "#8CCFFF",
        "#F5FFF7", "#234032", "#173A2B", "#FFFFFF", "#55D989", "#42755B",
        "#55D989", "#62C6B1", "#214132", "#B9E8C6",
        "#F60A1812", "#83E4A6", "#DBF3E1", "#F60A1812",
        "#F2C875", "#FF817E", "#81E7A6", "#55D989",
        "#10241B", "#37634A", "#D9000000",
        "#8EDDA5", "#ACCAB4", "#F3C875", "#8CCFFF", "#D4A1EB", "#62C6B1", "#B9A4EF",
        "#35553C", "#4C5B29")
    {
        DisplayName = "Cyberpunk",
        TextCompressed = "#4DB2FF", TextEncrypted = "#C6FF4D",
        Description = "Dark circuitry, crisp green edges, and restrained color for file types and states.",
        Effect = ThemeEffect.Cyberpunk,
        FontFamily = "Cascadia Mono, Consolas, DejaVu Sans Mono, Menlo, Liberation Mono, monospace",
        MenuBackground = "#F3091812",
    };

    public static readonly ThemePalette Psychedelic = new("Psychedelic", true,
        "#170D29", "#1F1235", "#1B1030", "#2A1A46", "#F7EEFF", "#C7B2E2", "#9580B3",
        "#FFD166", "#FF9F1C", "#06D6A0", "#4CC9F0",
        "#FF5DA2", "#3D1747", "#40297A", "#FFFFFF", "#FFD166", "#7B5AA8",
        "#F72585", "#06D6A0", "#2E1E4A", "#E2CFFF",
        "#130A22", "#FFD166", "#F7EEFF", "#130A22",
        "#FF9F1C", "#FF5C8A", "#06D6A0", "#F72585",
        "#28183F", "#4A3470", "#99000000",
        "#FFD166", "#C7B2E2", "#FF9F1C", "#4CC9F0", "#06D6A0", "#F72585", "#B388FF",
        "#6A2358", "#4A4A1A")
    {
        DisplayName = "Psychedelic",
        TextCompressed = "#4CC9F0", TextEncrypted = "#B8F25C",
        Description = "Soft neon light around stable, readable work surfaces.",
        Effect = ThemeEffect.Psychedelic,
        MenuBackground = "#170D29",
    };

    public static readonly ThemePalette Steampunk = new("Steampunk", true,
        "#1A120B", "#F1221912", "#F1221913", "#3A2817", "#F2E6CC", "#D6C29E", "#A99672",
        "#E8B25A", "#D98C4A", "#6FC3A5", "#9CC6E8",
        "#FF7A45", "#4A2412", "#5A3A1A", "#FFF4DC", "#E8B25A", "#927044",
        "#E8B25A", "#43B3AE", "#3B2A18", "#E9D2A8",
        "#241A13", "#E8B25A", "#F2E6CC", "#251B14",
        "#E8A33D", "#E0573A", "#8FBF6A", "#E8B25A",
        "#2E2016", "#7A5C38", "#AA0A0604",
        "#E8B25A", "#C8B48C", "#D98C4A", "#9CC6E8", "#6FC3A5", "#43B3AE", "#C79BFF",
        "#6B4A20", "#5A4A12")
    {
        DisplayName = "Steampunk",
        TextCompressed = "#9CC6E8", TextEncrypted = "#A6CF5B",
        Description = "Brass, copper, and walnut with a restrained stained-glass canopy.",
        Effect = ThemeEffect.Steampunk,
        MenuBackground = "#E61B130D",
    };

    public static readonly ThemePalette HighContrast = new("HighContrast", true,
        "#000000", "#000000", "#000000", "#000000", "#FFFFFF", "#FFFFFF", "#D0D0D0",
        "#FFFFFF", "#FFFFFF", "#FFFFFF", "#00FFFF",
        "#00FF00", "#002A00", "#000000", "#FFFF00", "#FFFF00", "#FFFFFF",
        "#FFFF00", "#00FFFF", "#FFFFFF", "#FFFFFF",
        "#000000", "#FFFF00", "#FFFFFF", "#000000",
        "#FFFF00", "#FF4040", "#00FF00", "#00FFFF",
        "#000000", "#FFFFFF", "#CC000000",
        "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF",
        "#800080", "#004080")
    {
        DisplayName = "High Contrast",
        TextCompressed = "#00FFFF", TextEncrypted = "#FF80FF",
        Description = "Maximum contrast. Always used when the system asks for high contrast.",
    };

    /// <summary>
    /// The text-mode commanders (Norton Commander, Volkov Commander, FAR Manager) in the 16 colors of the PC's text
    /// screen: blue panels, light cyan names, white folders, yellow marks and column titles, a cyan bar under the
    /// cursor, a black key bar, and a fixed-width font.
    /// </summary>
    public static readonly ThemePalette DosCommander = new("DosCommander", true,
        "#000000", "#0000AA", "#0000AA", "#0000AA", "#55FFFF", "#00AAAA", "#5555FF",
        "#FFFFFF", "#FF55FF", "#55FF55", "#FFFFFF",
        "#FFFF55", "#0000AA", "#00AAAA", "#000000", "#00AAAA", "#7777FF",
        "#00AAAA", "#FFFF55", "#00AAAA", "#FFFF55",
        "#000000", "#FFFFFF", "#00AAAA", "#0000AA",
        "#FFFF55", "#FF5555", "#55FF55", "#55FFFF",
        "#0000AA", "#00AAAA", "#AA000000",
        "#FFFF55", "#55FFFF", "#FF55FF", "#AAAAAA", "#55FF55", "#FF5555", "#FFFFFF",
        "#AA0000", "#AA5500")
    {
        DisplayName = "DOS Commander",
        TextCompressed = "#55AAFF", TextEncrypted = "#55AA55",
        Description = "Blue panels, cyan names, and yellow marks: the look of Norton Commander, Volkov Commander, and FAR Manager.",
        FontFamily = "Cascadia Mono, Consolas, DejaVu Sans Mono, Menlo, Liberation Mono, monospace",
        MenuBackground = "#000000",
    };

    public static readonly ThemePalette Terminal = new("Terminal", true,
        "#202223", "#232526", "#212324", "#272A2B", "#C8CCCC", "#AFB4B6", "#969C9E",
        "#9ABBD0", "#BFC3C4", "#C8CCCC", "#9ABBD0",
        "#DDDFDF", "#373A3C", "#3B4245", "#DEE2E3", "#ADB4B7", "#81898D",
        "#A2ACB0", "#979FA2", "#383C3E", "#B8BFC0",
        "#202223", "#858E92", "#C6CACA", "#232526",
        "#D3BC8A", "#E1A6A9", "#A5C8AA", "#9ABBD0",
        "#292C2D", "#7D868A", "#A0171819",
        "#9ABBD0", "#C0C4C6", "#BFC3C4", "#A5AEB3", "#C0C4C6", "#A5AEB3", "#C0C4C6",
        "#819098", "#BCBFC1")
    {
        Description = "Monospaced text, a reverse-video file cursor, and a shell-style key bar.",
        TextCompressed = "#809EEB", TextEncrypted = "#BBD485",
        FontFamily = "Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace",
        MenuBackground = "#202223",
        UseFlatChrome = true,
    };

    /// <summary>In the order the theme picker shows them.</summary>
    public static IReadOnlyList<ThemePalette> All { get; } = [Classic, ClassicDark, HighContrast, Cyberpunk, Psychedelic, Steampunk, DosCommander, Terminal];

    public static ThemePalette? Find(string name) => All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

public static class ThemeManager
{
    private static ResourceDictionary? _current;
    private static AppearanceCustomization _appearance = new();
    private static string _interfaceFontFamily = string.Empty;
    private static bool _appearanceChanged;

    public static ThemePalette Current { get; private set; } = ThemePalette.Classic;

    public static string RequestedName { get; private set; } = "System";
    internal static bool SystemHighContrastActive { get; private set; }
    internal static FontFamily ContentFontFamily { get; private set; } = new("Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,monospace");

    /// <summary>The validated, detached presentation rules for the active desktop profile.</summary>
    internal static IReadOnlyList<PanelHighlightRule> PanelHighlightRules => _appearance.HighlightRules;

    public static event Action? ThemeChanged;

    // Reused popups detach from their local resource host when closed.
    public static IObservable<object?> MenuFont => Application.Current!.GetResourceObservable("FcFontFamily");

    /// <summary>"System" and every theme's name, in picker order.</summary>
    public static IReadOnlyList<string> Names =>
        ["System", .. ThemePalette.All.Select(p => p.Name), .. _appearance.NamedThemes.Select(copy => copy.Id)];

    public static string DisplayName(string name) => name == "System" ? "System (light or dark)" :
        _appearance.NamedThemes.FirstOrDefault(copy => copy.Id == name)?.Name ?? ThemePalette.Find(name)?.DisplayName ?? name;

    public static string Description(string name) =>
        name == "System" ? "Follows the system: light or dark, and high contrast." :
        _appearance.NamedThemes.FirstOrDefault(copy => copy.Id == name) is { } copy
            ? $"Personal copy of {ThemePalette.Find(copy.BaseTheme)?.DisplayName ?? copy.BaseTheme}."
            : ThemePalette.Find(name)?.Description ?? "";

    /// <summary>Sets the validated saved or draft appearance before rendering it. Does not write settings.</summary>
    public static void ConfigureAppearance(AppearanceCustomization appearance, string interfaceFontFamily)
    {
        if (AppearanceCustomizationPolicy.Validate(appearance, out string problem) != AppearanceValidationResult.Valid)
            throw new ArgumentException(problem, nameof(appearance));
        // Settings previews keep editing their draft after a successful frame. Hold a validated snapshot so a later
        // platform color notification cannot render a half-edited or invalid object graph.
        _appearance = JsonSerializer.Deserialize(
            JsonSerializer.SerializeToUtf8Bytes(appearance, StateJsonContext.Default.AppearanceCustomization),
            StateJsonContext.Default.AppearanceCustomization)!;
        // A legacy profile may hold a comma-separated fallback list. Keep its saved bytes, but never treat a path,
        // URI or malformed name as a font source when constructing a resource.
        string[] legacyFamilies = (interfaceFontFamily ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
        _interfaceFontFamily = legacyFamilies.Length <= 8 &&
            legacyFamilies.All(family => family.Length > 0 && AppearanceCustomizationPolicy.ValidFont(family))
                ? interfaceFontFamily ?? string.Empty : string.Empty;
        _appearanceChanged = true;
    }

    /// <summary>Where the operating system's colors are read (tests stand in for the operating system).</summary>
    internal static Func<IPlatformSettings?> Platform { get; set; } = () => Application.Current?.PlatformSettings;

    /// <summary>Applies a theme by name; "System" follows the OS light/dark and high-contrast settings.</summary>
    public static void Apply(string name)
    {
        var app = Application.Current;
        if (app is null) return;
        RequestedName = name;
        var platform = Platform();
        var colors = platform?.GetColorValues();
        bool highContrast = colors?.ContrastPreference == ColorContrastPreference.High;
        bool contrastModeChanged = SystemHighContrastActive != highContrast;
        var palette = Resolve(name, platform);
        // Windows can repeat color notifications when a popup opens. Rebuilding unchanged resources/chrome
        // detaches the menu that just opened; keep it, while still remembering "System" versus an explicit theme.
        if (!_appearanceChanged && !contrastModeChanged && _current is not null && palette == Current && app.Resources.MergedDictionaries.Contains(_current)) return;
        ContentFontFamily = ContentFontPolicy.Resolve(_appearance.ContentFontFamily);
        var dict = Build(palette);
        if (_current is not null) app.Resources.MergedDictionaries.Remove(_current);
        app.Resources.MergedDictionaries.Add(dict);
        _current = dict;
        Current = palette;
        SystemHighContrastActive = highContrast;
        _appearanceChanged = false;
        app.RequestedThemeVariant = palette.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        ThemeChanged?.Invoke();
    }

    /// <summary>
    /// The operating system's colors changed (dark mode, high contrast, accent): the requested theme is applied again. System
    /// follows light, dark and high contrast; any other theme gives way to high contrast while it is on, as it does at
    /// startup (plan §18.2), open dialogs included. A theme being previewed (the theme picker, Settings) stays previewed.
    /// </summary>
    public static void PlatformColorsChanged() => Apply(RequestedName);

    /// <summary>WCAG's contrast ratio between two solid colors, from 1 to 21.</summary>
    internal static double Contrast(Color a, Color b)
    {
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>A color laid over another as it would be drawn: a see-through color made solid.</summary>
    internal static Color Opaque(Color over, Color under)
    {
        double a = over.A / 255.0;
        byte Mix(byte top, byte bottom) => (byte)Math.Round(top * a + bottom * (1 - a));
        return Color.FromRgb(Mix(over.R, under.R), Mix(over.G, under.G), Mix(over.B, under.B));
    }

    /// <summary>The theme <paramref name="step"/> places on in the list (1: next, -1: previous), round the end.</summary>
    public static string CycleThemeName(string current, int step)
    {
        int i = Names.ToList().FindIndex(n => n.Equals(current, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return step > 0 ? Names[0] : Names[^1];
        return Names[((i + step) % Names.Count + Names.Count) % Names.Count];
    }

    private static ThemePalette Resolve(string name, IPlatformSettings? settings)
    {
        var colors = settings?.GetColorValues();
        // The OS contrast preference always wins over decorative themes (plan §18.2).
        if (colors?.ContrastPreference == ColorContrastPreference.High) return ThemePalette.HighContrast;
        if (_appearance.NamedThemes.FirstOrDefault(copy => copy.Id == name) is { } custom)
            return ThemeColorOverrides.Apply(ThemePalette.Find(custom.BaseTheme)!, custom.Overrides);
        var selected = ThemePalette.Find(name) ??
            (colors?.ThemeVariant == PlatformThemeVariant.Dark ? ThemePalette.ClassicDark : ThemePalette.Classic);
        return ThemeColorOverrides.Apply(selected,
            _appearance.PresetOverrides.GetValueOrDefault(selected.Name));
    }

    private static ResourceDictionary Build(ThemePalette p)
    {
        var d = new ResourceDictionary();
        void Add(string key, string hex)
        {
            var c = Color.Parse(hex);
            var brush = new SolidColorBrush(c);
            d["Fc" + key + "Color"] = c;
            d["Fc" + key] = brush;
        }
        Add("Window", p.Window);
        Add("Panel", p.Panel);
        Add("PanelInactive", p.PanelInactive);
        Add("Header", p.Header);
        Add("Text", p.Text);
        Add("TextMuted", p.TextMuted);
        Add("TextDim", p.TextDim);
        // Hidden and unavailable entries remain actionable. Choose a readable muted color
        // against the actual panel, including palettes with a translucent panel.
        var panel = Opaque(Color.Parse(p.Panel), Color.Parse(p.Window));
        string actionableDim = new[] { p.TextDim, p.TextMuted, p.Text }
            .FirstOrDefault(c => Contrast(Opaque(Color.Parse(c), panel), panel) >= 4.5)
            ?? OnColor(panel.ToString());
        Add("ActionableDimText", actionableDim);
        Add("TextDirectory", p.TextDirectory);
        Add("TextArchive", p.TextArchive);
        Add("TextExecutable", p.TextExecutable);
        Add("TextCompressed", p.TextCompressed);
        Add("TextEncrypted", p.TextEncrypted);
        Add("TextLink", p.TextLink);
        Add("TextMarked", p.TextMarked);
        Add("MarkedBackground", p.MarkedBackground);
        Add("FocusBackground", p.FocusBackground);
        Add("FocusText", p.FocusText);
        Add("FocusBorder", p.FocusBorder);
        Add("FocusInactiveBorder", p.FocusInactiveBorder);
        Add("ActiveAccent", p.ActiveAccent);
        Add("TargetAccent", p.TargetAccent);
        Add("GridLine", p.GridLine);
        Add("HeaderText", p.HeaderText);
        Add("KeyBarBackground", p.KeyBarBackground);
        Add("KeyBarKey", p.KeyBarKey);
        Add("KeyBarLabel", p.KeyBarLabel);
        Add("StatusBackground", p.StatusBackground);
        Add("Warning", p.Warning);
        Add("Error", p.Error);
        // Error is also used as text on cards. Destructive controls need their own
        // stable foreground/fill pair throughout pointer and keyboard states.
        Add("DangerFill", p.Error);
        Add("OnDanger", OnColor(p.Error));
        Add("Success", p.Success);
        Add("Progress", p.Progress);
        Add("Card", p.Card);
        // Tooltips float over anything: the card's color laid over the window's, never see-through (I80).
        var tip = Opaque(Color.Parse(p.Card), Color.Parse(p.Window));
        d["FcTipBackgroundColor"] = tip;
        d["FcTipBackground"] = new SolidColorBrush(tip);
        var warning = Color.Parse(p.Warning);
        var analysisWarning = Opaque(Color.FromArgb(26, warning.R, warning.G, warning.B), tip);
        Add("AnalysisSurface", tip.ToString());
        Add("AnalysisText", Readable(tip, p.Text));
        Add("AnalysisSecondary", Readable(tip, p.TextDim, p.TextMuted, p.Text));
        Add("AnalysisAccent", Readable(tip, p.ActiveAccent, p.Text));
        Add("AnalysisWarningSurface", analysisWarning.ToString());
        Add("AnalysisWarningText", Readable(analysisWarning, p.Warning, p.Text));
        Add("AnalysisDivider", Readable(tip, p.Border, p.GridLine, actionableDim));

        static string Readable(Color surface, params string[] preferred)
        {
            foreach (string token in preferred)
            {
                Color color = Opaque(Color.Parse(token), surface);
                if (Contrast(color, surface) >= 4.5) return color.ToString();
            }
            return OnColor(surface.ToString());
        }
        // Error, warning and success text: on a dialog's card, its header (review boxes and lists use it too) and footer, on a
        // panel, a tooltip and the window. Steampunk's and DOS Commander's reds read at about 4.2:1 on their cards, so text
        // takes the palette's own hue just light (or dark) enough for 4.5:1 everywhere; fills and edges keep FcError.
        var window = Color.Parse(p.Window);
        var card = Opaque(Color.Parse(p.Card), window);
        Color[] textSurfaces = [window, card, Opaque(Color.Parse(p.Header), card), Opaque(Color.Parse(p.StatusBackground), card),
            Opaque(Color.Parse(p.StatusBackground), window), panel, tip];
        Add("ErrorText", Legible(p.Error, textSurfaces).ToString());
        Add("WarningText", Legible(p.Warning, textSurfaces).ToString());
        Add("SuccessText", Legible(p.Success, textSurfaces).ToString());
        // A tooltip's key in the accent color where that reads as text does (WCAG's 4.5:1), else in the text color.
        var key = Opaque(Color.Parse(p.ActiveAccent), tip);
        d["FcTipKey"] = new SolidColorBrush(Contrast(key, tip) >= 4.5 ? key : Color.Parse(p.Text));
        Add("Border", p.Border);
        Add("Backdrop", p.Backdrop);
        Add("FolderIcon", p.FolderIcon);
        Add("FileIcon", p.FileIcon);
        Add("ArchiveIcon", p.ArchiveIcon);
        Add("DriveIcon", p.DriveIcon);
        Add("ExecIcon", p.ExecIcon);
        Add("ImageIcon", p.ImageIcon);
        Add("CodeIcon", p.CodeIcon);
        Add("ChangedByte", p.ChangedByte);
        Add("SearchHit", p.SearchHit);
        Add("OnChangedByte", OnColor(Opaque(Color.Parse(p.ChangedByte), panel).ToString()));
        Add("OnSearchHit", OnColor(Opaque(Color.Parse(p.SearchHit), panel).ToString()));
        void AddDiff(string name, string source)
        {
            var color = Color.Parse(source);
            var normal = Color.FromArgb(0x50, color.R, color.G, color.B);
            var current = Color.FromArgb(0x9C, color.R, color.G, color.B);
            Add("Diff" + name + "Fill", normal.ToString());
            Add("Diff" + name + "CurrentFill", current.ToString());
            Add("OnDiff" + name, OnColor(Opaque(normal, panel).ToString()));
            Add("OnDiff" + name + "Current", OnColor(Opaque(current, panel).ToString()));
        }
        AddDiff("Changed", p.Warning);
        AddDiff("Left", p.Error);
        AddDiff("Right", p.Success);
        AddDiff("Unaligned", p.Border);
        var gap = Color.Parse(p.Border);
        Add("DiffGapFill", Color.FromArgb(0x1C, gap.R, gap.G, gap.B).ToString());
        Add("MenuBackground", p.MenuBackground);
        // Text on an accent (primary buttons, the target badge): white, unless black reads clearly better (a yellow or a
        // bright green accent).
        Add("OnAccent", OnColor(p.ActiveAccent));
        Add("OnTarget", OnColor(p.TargetAccent));
        // Fills with text on them stay fixed; the decorative backdrop provides motion without
        // recoloring focus borders, byte grids or other functional marks.
        d["FcAccentFill"] = new SolidColorBrush(Color.Parse(p.ActiveAccent));
        d["FcTargetFill"] = new SolidColorBrush(Color.Parse(p.TargetAccent));
        // Fluent's selection controls otherwise keep the operating system's blue accent inside every custom theme.
        // Use separate brushes so the psychedelic theme drifts only its decorative edges, not form state colors.
        var selection = new SolidColorBrush(Color.Parse(p.ActiveAccent));
        var onSelection = new SolidColorBrush(Color.Parse(OnColor(p.ActiveAccent)));
        d["TabItemHeaderSelectedPipeFill"] = selection;
        d["CheckBoxCheckBackgroundFillChecked"] = selection;
        d["CheckBoxCheckBackgroundStrokeChecked"] = selection;
        d["CheckBoxCheckBackgroundFillCheckedPointerOver"] = selection;
        d["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = selection;
        d["CheckBoxCheckBackgroundFillCheckedPressed"] = selection;
        d["CheckBoxCheckBackgroundStrokeCheckedPressed"] = selection;
        d["CheckBoxCheckGlyphForegroundChecked"] = onSelection;
        d["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = onSelection;
        d["CheckBoxCheckGlyphForegroundCheckedPressed"] = onSelection;
        // Three-state boxes (Find's attributes: "either") fill with the theme's color too.
        foreach (var state in new[] { "Indeterminate", "IndeterminatePointerOver", "IndeterminatePressed" })
        {
            d["CheckBoxCheckBackgroundFill" + state] = selection;
            d["CheckBoxCheckBackgroundStroke" + state] = selection;
            d["CheckBoxCheckGlyphForeground" + state] = onSelection;
        }
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            d["RadioButtonOuterEllipseCheckedStroke" + state] = selection;
            d["RadioButtonOuterEllipseCheckedFill" + state] = selection;
            d["RadioButtonCheckGlyphFill" + state] = onSelection;
        }
        d["TextControlBorderBrushFocused"] = selection;
        d["SystemControlRevealFocusVisualBrush"] = selection;
        // The rest of what Fluent draws in the system accent and FileCat's dialogs show: links, a pressed-in toggle (a
        // review's "Hide details"), selected text, and a combo box's keyboard focus, list and chosen item. A chosen item
        // looks like a list's chosen row (High Contrast: yellow text and edge on black); the list floats like a tooltip.
        var link = new SolidColorBrush(Color.Parse(p.TextLink));
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Visited", "VisitedPointerOver", "VisitedPressed" })
            d["HyperlinkButtonForeground" + state] = link;
        foreach (var state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            d["ToggleButtonBackground" + state] = selection;
            d["ToggleButtonBorderBrush" + state] = selection;
            d["ToggleButtonForeground" + state] = onSelection;
        }
        d["TextControlSelectionHighlightColor"] = selection;
        var focusFill = new SolidColorBrush(Color.Parse(p.FocusBackground));
        var focusText = new SolidColorBrush(Color.Parse(p.FocusText));
        var focusEdge = new SolidColorBrush(Color.Parse(p.FocusBorder));
        d["ComboBoxBackgroundUnfocused"] = focusFill;
        d["ComboBoxBackgroundBorderBrushUnfocused"] = focusEdge;
        d["ComboBoxBackgroundBorderBrushFocused"] = focusEdge;
        foreach (var focused in new[] { "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed", "ComboBoxDropDownGlyphForegroundFocused",
                     "ComboBoxDropDownGlyphForegroundFocusedPressed", "ComboBoxPlaceHolderForegroundFocusedPressed" })
            d[focused] = focusText;
        d["ComboBoxDropDownBackground"] = new SolidColorBrush(tip);
        d["ComboBoxDropDownBorderBrush"] = new SolidColorBrush(Color.Parse(p.Border));
        foreach (var state in new[] { "Selected", "SelectedPointerOver", "SelectedPressed" })
        {
            d["ComboBoxItemBackground" + state] = focusFill;
            d["ComboBoxItemForeground" + state] = focusText;
            d["ComboBoxItemBorderBrush" + state] = focusEdge;
        }
        d["FcThemeName"] = p.Name;
        string? fallbackFont = p.FontFamily;
        d["FcFontFamily"] = _interfaceFontFamily.Length > 0
            ? new FontFamily(_interfaceFontFamily + (fallbackFont is null ? "" : ", " + fallbackFont))
            : fallbackFont is { } font ? new FontFamily(font) : FontFamily.Default;
        d["FcListFontFamily"] = _appearance.ListFontFamily.Length > 0
            ? new FontFamily(_appearance.ListFontFamily + ", " + ((FontFamily)d["FcFontFamily"]!).Name)
            : d["FcFontFamily"];
        d["FcContentFontFamily"] = ContentFontFamily;
        d["FcPanelTabCornerRadius"] = p.UseFlatChrome ? new CornerRadius(0) : new CornerRadius(4, 4, 0, 0);
        d["FcFunctionKeyCornerRadius"] = new CornerRadius(p.UseFlatChrome ? 0 : 2);
        d["FcDialogCardCornerRadius"] = new CornerRadius(p.UseFlatChrome ? 0 : 8);
        d["FcPanelFrameCornerRadius"] = new CornerRadius(p.UseFlatChrome ? 0 : 4);
        d["FcSmallCornerRadius"] = new CornerRadius(p.UseFlatChrome ? 0 : 3);
        d["FcPopupCornerRadius"] = new CornerRadius(p.UseFlatChrome ? 0 : 6);
        d["FcPanelFrameBorder"] = d[p.UseFlatChrome ? "FcGridLine" : "FcBorder"];
        d["FcStatusBorderThickness"] = new Thickness(0, p.UseFlatChrome ? 1 : 0, 0, 0);
        d["FcToolbarCaptionIconVisible"] = !p.UseFlatChrome;
        d["FcCommandPromptForeground"] = d[p.UseFlatChrome ? "FcTextDirectory" : "FcTextMuted"];
        d["FcCommandPromptWeight"] = p.UseFlatChrome ? FontWeight.SemiBold : FontWeight.Normal;
        d["FcFunctionKeyPrefix"] = p.UseFlatChrome ? "F" : "";
        d["FcFunctionKeyLegendBackground"] = p.UseFlatChrome ? d["FcKeyBarKey"] : Brushes.Transparent;
        d["FcFunctionKeyLegendForeground"] = d[p.UseFlatChrome ? "FcWindow" : "FcKeyBarKey"];
        d["FcFunctionKeyLegendPadding"] = new Thickness(p.UseFlatChrome ? 2 : 0, 0);
        d["FcFunctionKeyPadding"] = new Thickness(p.UseFlatChrome ? 2 : 4, 2);
        if (p.UseFlatChrome)
        {
            // The active file cursor reverses the table's colors. Other controls and viewers keep their focus fills.
            d["FcListFocusBackground"] = d["FcActiveAccent"];
            d["FcListFocusText"] = d["FcWindow"];
            Add("ListFocusSecondary", Legible(p.FocusBackground, [Color.Parse(p.ActiveAccent)]).ToString());
            d["FcListColumnRules"] = d["FcGridLine"];

            d["ControlCornerRadius"] = d["OverlayCornerRadius"] = new CornerRadius(0);
            d["MenuFlyoutPresenterBackground"] = d["FlyoutPresenterBackground"] = d["FcCard"];
            d["MenuFlyoutPresenterBorderBrush"] = d["FcBorder"];
            d["MenuFlyoutPresenterBorderThemeThickness"] = new Thickness(1);
            d["MenuFlyoutItemForeground"] = d["FcText"];
            d["MenuFlyoutItemForegroundDisabled"] = d["FcTextDim"];
            d["MenuFlyoutItemKeyboardAcceleratorTextForeground"] = d["FcTextMuted"];
            d["MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled"] = d["FcTextDim"];
            foreach (var state in new[] { "PointerOver", "Pressed" })
            {
                d["MenuFlyoutItemBackground" + state] = focusFill;
                d["MenuFlyoutItemForeground" + state] = focusText;
                d["MenuFlyoutItemKeyboardAcceleratorTextForeground" + state] = focusText;
            }
            foreach (var control in new[] { "Button", "ToggleButton" })
            {
                d[control + "Background"] = d["FcHeader"];
                d[control + "BackgroundDisabled"] = Brushes.Transparent;
                d[control + "BackgroundPointerOver"] = focusFill;
                d[control + "BackgroundPressed"] = d["FcHeader"];
                d[control + "BorderBrush"] = d["FcGridLine"];
                d[control + "BorderBrushDisabled"] = Brushes.Transparent;
                d[control + "BorderBrushPointerOver"] = d["FcBorder"];
                d[control + "BorderBrushPressed"] = focusEdge;
                d[control + "Foreground"] = d["FcText"];
                d[control + "ForegroundDisabled"] = d["FcTextDim"];
                d[control + "ForegroundPointerOver"] = d[control + "ForegroundPressed"] = focusText;
            }
            foreach (var state in new[] { "", "PointerOver", "Focused" })
            {
                d["TextControlBackground" + state] = d["FcPanel"];
                d["TextControlForeground" + state] = d["FcText"];
                d["TextControlPlaceholderForeground" + state] = d["FcTextMuted"];
            }
            d["TextControlBorderBrush"] = d["FcBorder"];
            d["TextControlBorderBrushPointerOver"] = focusEdge;
            d["ComboBoxBackground"] = d["FcPanel"];
            d["ComboBoxBackgroundPointerOver"] = d["ComboBoxBackgroundPressed"] = focusFill;
            d["ComboBoxBorderBrush"] = d["FcBorder"];
            d["ComboBoxBorderBrushPointerOver"] = d["ComboBoxBorderBrushPressed"] = focusEdge;
            d["ComboBoxForeground"] = d["FcText"];
            d["ScrollBarTrackFill"] = d["ScrollBarTrackFillPointerOver"] = d["FcStatusBackground"];
            d["ScrollBarThumbBackgroundColor"] = d["FcBorderColor"];
            d["ScrollBarThumbFillPointerOver"] = d["FcKeyBarKey"];
            d["ScrollBarThumbFillPressed"] = d["FcActiveAccent"];
        }
        return d;
    }

    /// <summary>
    /// <paramref name="hex"/> as text on every one of <paramref name="surfaces"/>: unchanged where it reads at WCAG's 4.5:1,
    /// else blended toward white (on dark surfaces) or black (on light ones) by the smallest step that reads everywhere, so
    /// the palette's hue stays recognizable.
    /// </summary>
    internal static Color Legible(string hex, IReadOnlyList<Color> surfaces)
    {
        var color = Color.Parse(hex);
        bool Reads(Color ink) => surfaces.All(surface => Contrast(Opaque(ink, surface), surface) >= 4.5);
        if (Reads(color)) return color;
        var toward = surfaces.Min(surface => Contrast(Colors.White, surface)) >= surfaces.Min(surface => Contrast(Colors.Black, surface))
            ? Colors.White : Colors.Black;
        for (int step = 1; step <= 40; step++)
        {
            double f = step / 40.0;
            byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * f);
            var mixed = Color.FromArgb(255, Mix(color.R, toward.R), Mix(color.G, toward.G), Mix(color.B, toward.B));
            if (Reads(mixed)) return mixed;
        }
        return toward;
    }

    /// <summary>White or black text on a color, by WCAG contrast; white unless black is clearly better.</summary>
    internal static string OnColor(string background)
    {
        var c = Color.Parse(background);
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double onWhite = 1.05 / (luminance + 0.05), onBlack = (luminance + 0.05) / 0.05;
        // White where it reads well enough for text (WCAG's 4.5:1), as Windows puts it on accents; else the better one.
        return onWhite >= 4.5 || onWhite >= onBlack ? "#FFFFFFFF" : "#FF000000";
    }
}
