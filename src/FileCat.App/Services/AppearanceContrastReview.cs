using Avalonia.Media;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>Checks user-controlled text and row colors against every desktop palette before Settings saves them.</summary>
internal static class AppearanceContrastReview
{
    internal sealed record Issue(string Message, string? RuleId = null, string? Token = null, string? ThemeId = null);

    internal static Issue? FirstIssue(AppearanceCustomization appearance)
    {
        foreach (var (id, name, palette) in Palettes(appearance))
        {
            if (PaletteIssue(id, name, palette) is { } issue) return issue;
        }
        foreach (var rule in appearance.HighlightRules.Where(rule => rule.Enabled))
        {
            foreach (var (id, name, palette) in Palettes(appearance))
            {
                Color window = Color.Parse(palette.Window);
                foreach (var (panelName, panelValue) in new[]
                {
                    ("active panel", palette.Panel), ("inactive panel", palette.PanelInactive),
                })
                {
                    Color panel = ThemeManager.Opaque(Color.Parse(panelValue), window);
                    Color surface = rule.BackgroundColor is { } fill
                        ? ThemeManager.Opaque(Color.Parse(fill), panel) : panel;
                    if (Problem($"Rule '{rule.Name}' name on {name} {panelName}", rule.NameColor,
                        surface, 4.5, rule.Id, "NameColor", id) is { } nameIssue) return nameIssue;
                    if (rule.IconColor is { } icon && Problem($"Rule '{rule.Name}' icon on {name} {panelName}",
                        icon, surface, 3, rule.Id, "IconColor", id) is { } iconIssue) return iconIssue;
                }
            }
        }
        return null;
    }

    private static IEnumerable<(string Id, string Name, ThemePalette Palette)> Palettes(AppearanceCustomization appearance)
    {
        foreach (var preset in ThemePalette.All)
            yield return (preset.Name, preset.DisplayName, ThemeColorOverrides.Apply(preset,
                appearance.PresetOverrides.GetValueOrDefault(preset.Name)));
        foreach (var copy in appearance.NamedThemes)
            yield return (copy.Id, copy.Name, ThemeColorOverrides.Apply(ThemePalette.Find(copy.BaseTheme)!, copy.Overrides));
    }

    private static Issue? PaletteIssue(string id, string theme, ThemePalette palette)
    {
        Color window = Color.Parse(palette.Window);
        foreach (var (panelName, panelValue) in new[]
        {
            ("active panel", palette.Panel), ("inactive panel", palette.PanelInactive),
        })
        {
            Color panel = ThemeManager.Opaque(Color.Parse(panelValue), window);
            foreach (var (token, ink) in new[]
            {
                ("Text", palette.Text), ("TextMuted", palette.TextMuted),
                ("TextDirectory", palette.TextDirectory), ("TextArchive", palette.TextArchive),
                ("TextExecutable", palette.TextExecutable), ("TextCompressed", palette.TextCompressed),
                ("TextEncrypted", palette.TextEncrypted), ("TextLink", palette.TextLink),
            })
                if (Problem($"{theme} {token} on {panelName}", ink, panel, 4.5, token: token, themeId: id) is { } issue)
                    return issue;
            Color marked = ThemeManager.Opaque(Color.Parse(palette.MarkedBackground), panel);
            if (Problem($"{theme} marked name on {panelName}", palette.TextMarked, marked, 4.5,
                token: "TextMarked", themeId: id) is { } markedIssue) return markedIssue;
            Color focus = ThemeManager.Opaque(Color.Parse(palette.UseFlatChrome
                ? palette.ActiveAccent : palette.FocusBackground), panel);
            string focusText = palette.UseFlatChrome ? palette.Window : palette.FocusText;
            if (Problem($"{theme} focused name on {panelName}", focusText, focus, 4.5,
                token: palette.UseFlatChrome ? "ActiveAccent" : "FocusText", themeId: id) is { } focusIssue) return focusIssue;
            if (Problem($"{theme} focus boundary on {panelName}", palette.FocusBorder, panel, 3,
                token: "FocusBorder", themeId: id) is { } borderIssue) return borderIssue;
            if (Problem($"{theme} inactive focus boundary on {panelName}", palette.FocusInactiveBorder, panel, 3,
                token: "FocusInactiveBorder", themeId: id) is { } inactiveBorderIssue) return inactiveBorderIssue;
        }
        Color card = ThemeManager.Opaque(Color.Parse(palette.Card), window);
        foreach (var (surfaceName, surface) in new[]
        {
            ("window", window), ("card", card),
            ("menu", ThemeManager.Opaque(Color.Parse(palette.MenuBackground), window)),
            ("status", ThemeManager.Opaque(Color.Parse(palette.StatusBackground), card)),
        })
        {
            if (Problem($"{theme} ordinary text on {surfaceName}", palette.Text, surface, 4.5,
                token: "Text", themeId: id) is { } textIssue) return textIssue;
        }
        if (Problem($"{theme} muted text on card", palette.TextMuted, card, 4.5,
            token: "TextMuted", themeId: id) is { } mutedIssue) return mutedIssue;
        Color header = ThemeManager.Opaque(Color.Parse(palette.Header), window);
        if (Problem($"{theme} header text", palette.HeaderText, header, 4.5, token: "HeaderText", themeId: id) is { } headerIssue)
            return headerIssue;
        Color keyBar = ThemeManager.Opaque(Color.Parse(palette.KeyBarBackground), window);
        if (Problem($"{theme} key-bar label", palette.KeyBarLabel, keyBar, 4.5, token: "KeyBarLabel", themeId: id) is { } keyIssue)
            return keyIssue;
        if (Problem($"{theme} key-bar key", palette.KeyBarKey, keyBar, 4.5, token: "KeyBarKey", themeId: id) is { } keyNameIssue)
            return keyNameIssue;
        return null;
    }

    private static Issue? Problem(string surface, string inkText, Color background, double minimum,
        string? ruleId = null, string? token = null, string? themeId = null)
    {
        Color ink = ThemeManager.Opaque(Color.Parse(inkText), background);
        double ratio = ThemeManager.Contrast(ink, background);
        if (ratio >= minimum) return null;
        string suggestion = ThemeManager.OnColor(background.ToString());
        return new Issue($"{surface} has {ratio:0.00}:1 contrast; it needs at least {minimum:0.0}:1. Try {suggestion} or choose a different background.",
            ruleId, token, themeId);
    }
}
