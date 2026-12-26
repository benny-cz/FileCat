using FileCat.Core.Localization;

namespace FileCat.Themes;

/// <summary>
/// The pure data of FileCat's themes (spec §3.2): names, light or dark, the semantic color tokens, display name and
/// description, shared by both front ends. The desktop draws them with its own effects, fonts and chrome; the terminal
/// resolves them into roles under its gates. Colors are "#RRGGBB", or "#AARRGGBB" where a token is translucent (flatten it
/// over <see cref="Window"/> before measuring). A drift test keeps these values equal to the desktop's ThemePalette.
/// </summary>
public sealed record ThemeTokens(
    [Technical] string Name, bool IsDark,
    [Technical] string Window, [Technical] string Panel, [Technical] string PanelInactive, [Technical] string Header,
    [Technical] string Text, [Technical] string TextMuted, [Technical] string TextDim,
    [Technical] string TextDirectory, [Technical] string TextArchive, [Technical] string TextExecutable, [Technical] string TextLink,
    [Technical] string TextMarked, [Technical] string MarkedBackground, [Technical] string FocusBackground, [Technical] string FocusText,
    [Technical] string FocusBorder, [Technical] string FocusInactiveBorder,
    [Technical] string ActiveAccent, [Technical] string TargetAccent, [Technical] string GridLine, [Technical] string HeaderText,
    [Technical] string KeyBarBackground, [Technical] string KeyBarKey, [Technical] string KeyBarLabel, [Technical] string StatusBackground,
    [Technical] string Warning, [Technical] string Error, [Technical] string Success, [Technical] string Progress,
    [Technical] string Card, [Technical] string Border, [Technical] string Backdrop,
    [Technical] string FolderIcon, [Technical] string FileIcon, [Technical] string ArchiveIcon, [Technical] string DriveIcon,
    [Technical] string ExecIcon, [Technical] string ImageIcon, [Technical] string CodeIcon,
    [Technical] string ChangedByte, [Technical] string SearchHit)
{
    /// <summary>The name people see (the stored name stays <see cref="Name"/>).</summary>
    public LocalizedText DisplayName { get; init; } = LocalizedText.Of(MessageArg.Code(Name));

    /// <summary>One line for the theme picker.</summary>
    public LocalizedText Description { get; init; } = LocalizedText.Empty;

    /// <summary>Behind the menu bar (transparent where the window or a theme's glass should show).</summary>
    [Technical] public string MenuBackground { get; init; } = "#00000000";

    /// <summary>Icons drawn in one color by their brightness (a phosphor screen), or null for their own colors.</summary>
    [Technical] public string? IconTint { get; init; }

    /// <summary>Square controls and text-oriented chrome; the file cursor reverses the table's colors.</summary>
    public bool UseFlatChrome { get; init; }

    /// <summary>Names of NTFS-compressed items.</summary>
    [Technical] public required string TextCompressed { get; init; }

    /// <summary>Names of EFS-encrypted items.</summary>
    [Technical] public required string TextEncrypted { get; init; }

    public static readonly ThemeTokens Classic = new("Classic", false,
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
        DisplayName = DraftsMsg.ClassicText, Description = DraftsMsg.LightCalmAndFamiliarText,
        TextCompressed = "#0000FF", TextEncrypted = "#13850D",
    };

    public static readonly ThemeTokens ClassicDark = new("ClassicDark", true,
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
        DisplayName = DraftsMsg.ClassicDarkText, Description = DraftsMsg.DarkAndQuietForLongSessionsText,
        TextCompressed = "#6CB2FF", TextEncrypted = "#26A65B",
    };

    public static readonly ThemeTokens Cyberpunk = new("Cyberpunk", true,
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
        DisplayName = DraftsMsg.CyberpunkText,
        TextCompressed = "#4DB2FF", TextEncrypted = "#C6FF4D",
        Description = DraftsMsg.DarkCircuitryText,
        MenuBackground = "#F3091812",
    };

    public static readonly ThemeTokens Psychedelic = new("Psychedelic", true,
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
        DisplayName = DraftsMsg.PsychedelicText,
        TextCompressed = "#4CC9F0", TextEncrypted = "#B8F25C",
        Description = DraftsMsg.SoftNeonLightText,
        MenuBackground = "#170D29",
    };

    public static readonly ThemeTokens Steampunk = new("Steampunk", true,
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
        DisplayName = DraftsMsg.SteampunkText,
        TextCompressed = "#9CC6E8", TextEncrypted = "#A6CF5B",
        Description = DraftsMsg.BrassCopperAndWalnutText,
        MenuBackground = "#E61B130D",
    };

    public static readonly ThemeTokens HighContrast = new("HighContrast", true,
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
        DisplayName = DraftsMsg.HighContrastText,
        TextCompressed = "#00FFFF", TextEncrypted = "#FF80FF",
        Description = DraftsMsg.MaximumContrastText,
    };

    public static readonly ThemeTokens DosCommander = new("DosCommander", true,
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
        DisplayName = DraftsMsg.DosCommanderText,
        TextCompressed = "#55AAFF", TextEncrypted = "#55AA55",
        Description = DraftsMsg.BluePanelsCyanNamesText,
        MenuBackground = "#000000",
    };

    public static readonly ThemeTokens Terminal = new("Terminal", true,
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
        DisplayName = DraftsMsg.TerminalText, Description = DraftsMsg.MonospacedTextAndShellKeyBarText,
        TextCompressed = "#809EEB", TextEncrypted = "#BBD485",
        MenuBackground = "#202223",
        UseFlatChrome = true,
    };

    /// <summary>In the order the theme pickers show them.</summary>
    public static IReadOnlyList<ThemeTokens> All { get; } = [Classic, ClassicDark, HighContrast, Cyberpunk, Psychedelic, Steampunk, DosCommander, Terminal];

    /// <summary>The theme with this stable ID or English display name, compared without case; null for any other name.</summary>
    public static ThemeTokens? Find(string name) =>
        All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        All.FirstOrDefault(p => p.DisplayName.ToEnglish().Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        All.FirstOrDefault(p => p.DisplayName.ToEnglish().Replace(" ", "", StringComparison.Ordinal).Equals(name, StringComparison.OrdinalIgnoreCase));
}
