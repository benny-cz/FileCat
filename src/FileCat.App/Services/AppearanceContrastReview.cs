using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>Where the color of a highlight rule is shown.</summary>
internal enum RulePlace { NameOnActivePanel, NameOnInactivePanel, IconOnActivePanel, IconOnInactivePanel }

/// <summary>Whether a panel is the one that takes the keys.</summary>
internal enum PanelActivity { Active, Inactive }

/// <summary>Where a theme's text or boundary is shown.</summary>
internal enum PalettePlace
{
    MarkedNameOnActivePanel, MarkedNameOnInactivePanel, FocusedNameOnActivePanel, FocusedNameOnInactivePanel,
    FocusBoundaryOnActivePanel, FocusBoundaryOnInactivePanel, InactiveFocusBoundaryOnActivePanel, InactiveFocusBoundaryOnInactivePanel,
    TextOnWindow, TextOnCard, TextOnMenu, TextOnStatus, MutedTextOnCard, HeaderText, KeyBarLabel, KeyBarKey,
}

/// <summary>Checks user-controlled text and row colors against every desktop palette before Settings saves them.</summary>
internal static class AppearanceContrastReview
{
    internal sealed record Issue(LocalizedText Message, [Technical] string? RuleId = null, [Technical] string? Token = null, [Technical] string? ThemeId = null);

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
                foreach (var side in Panels)
                {
                    bool active = side == PanelActivity.Active;
                    Color panel = ThemeManager.Opaque(Color.Parse(active ? palette.Panel : palette.PanelInactive), window);
                    Color surface = rule.BackgroundColor is { } fill
                        ? ThemeManager.Opaque(Color.Parse(fill), panel) : panel;
                    var namePlace = active ? RulePlace.NameOnActivePanel : RulePlace.NameOnInactivePanel;
                    if (Problem((ratio, minimum, color) => ServicesMsg.RuleContrastTooLowText(namePlace, rule.Name, name, ratio, minimum, color),
                        rule.NameColor, surface, 4.5, rule.Id, nameof(PanelHighlightRule.NameColor), id) is { } nameIssue) return nameIssue;
                    var iconPlace = active ? RulePlace.IconOnActivePanel : RulePlace.IconOnInactivePanel;
                    if (rule.IconColor is { } icon && Problem((ratio, minimum, color) => ServicesMsg.RuleContrastTooLowText(iconPlace, rule.Name, name, ratio, minimum, color),
                        icon, surface, 3, rule.Id, nameof(PanelHighlightRule.IconColor), id) is { } iconIssue) return iconIssue;
                }
            }
        }
        return null;
    }

    private static readonly PanelActivity[] Panels = [PanelActivity.Active, PanelActivity.Inactive];

    private static IEnumerable<(string Id, LocalizedText Name, ThemePalette Palette)> Palettes(AppearanceCustomization appearance)
    {
        foreach (var preset in ThemePalette.All)
            yield return (preset.Name, preset.DisplayName, ThemeColorOverrides.Apply(preset,
                appearance.PresetOverrides.GetValueOrDefault(preset.Name)));
        foreach (var copy in appearance.NamedThemes)
            yield return (copy.Id, LocalizedText.Of(MessageArg.Name(copy.Name)), ThemeColorOverrides.Apply(ThemePalette.Find(copy.BaseTheme)!, copy.Overrides));
    }

    private static Issue? PaletteIssue(string id, LocalizedText theme, ThemePalette palette)
    {
        Issue? Find(PalettePlace place, [Technical] string ink, Color background, double minimum, [Technical] string token) =>
            Problem((ratio, needed, color) => ServicesMsg.PaletteContrastTooLowText(place, theme, ratio, needed, color),
                ink, background, minimum, token: token, themeId: id);

        Color window = Color.Parse(palette.Window);
        foreach (var side in Panels)
        {
            bool active = side == PanelActivity.Active;
            Color panel = ThemeManager.Opaque(Color.Parse(active ? palette.Panel : palette.PanelInactive), window);
            foreach (var (token, ink) in new[]
            {
                (nameof(palette.Text), palette.Text), (nameof(palette.TextMuted), palette.TextMuted),
                (nameof(palette.TextDirectory), palette.TextDirectory), (nameof(palette.TextArchive), palette.TextArchive),
                (nameof(palette.TextExecutable), palette.TextExecutable), (nameof(palette.TextCompressed), palette.TextCompressed),
                (nameof(palette.TextEncrypted), palette.TextEncrypted), (nameof(palette.TextLink), palette.TextLink),
            })
                if (Problem((ratio, minimum, color) => ServicesMsg.TokenContrastTooLowText(side, theme, token, ratio, minimum, color),
                    ink, panel, 4.5, token: token, themeId: id) is { } issue)
                    return issue;
            Color marked = ThemeManager.Opaque(Color.Parse(palette.MarkedBackground), panel);
            if (Find(active ? PalettePlace.MarkedNameOnActivePanel : PalettePlace.MarkedNameOnInactivePanel, palette.TextMarked, marked, 4.5,
                nameof(palette.TextMarked)) is { } markedIssue) return markedIssue;
            Color focus = ThemeManager.Opaque(Color.Parse(palette.UseFlatChrome
                ? palette.ActiveAccent : palette.FocusBackground), panel);
            string focusText = palette.UseFlatChrome ? palette.Window : palette.FocusText;
            if (Find(active ? PalettePlace.FocusedNameOnActivePanel : PalettePlace.FocusedNameOnInactivePanel, focusText, focus, 4.5,
                palette.UseFlatChrome ? nameof(palette.ActiveAccent) : nameof(palette.FocusText)) is { } focusIssue) return focusIssue;
            if (Find(active ? PalettePlace.FocusBoundaryOnActivePanel : PalettePlace.FocusBoundaryOnInactivePanel, palette.FocusBorder, panel, 3,
                nameof(palette.FocusBorder)) is { } borderIssue) return borderIssue;
            if (Find(active ? PalettePlace.InactiveFocusBoundaryOnActivePanel : PalettePlace.InactiveFocusBoundaryOnInactivePanel, palette.FocusInactiveBorder,
                panel, 3, nameof(palette.FocusInactiveBorder)) is { } inactiveBorderIssue) return inactiveBorderIssue;
        }
        Color card = ThemeManager.Opaque(Color.Parse(palette.Card), window);
        foreach (var (place, surface) in new[]
        {
            (PalettePlace.TextOnWindow, window), (PalettePlace.TextOnCard, card),
            (PalettePlace.TextOnMenu, ThemeManager.Opaque(Color.Parse(palette.MenuBackground), window)),
            (PalettePlace.TextOnStatus, ThemeManager.Opaque(Color.Parse(palette.StatusBackground), card)),
        })
        {
            if (Find(place, palette.Text, surface, 4.5, nameof(palette.Text)) is { } textIssue) return textIssue;
        }
        if (Find(PalettePlace.MutedTextOnCard, palette.TextMuted, card, 4.5, nameof(palette.TextMuted)) is { } mutedIssue) return mutedIssue;
        Color header = ThemeManager.Opaque(Color.Parse(palette.Header), window);
        if (Find(PalettePlace.HeaderText, palette.HeaderText, header, 4.5, nameof(palette.HeaderText)) is { } headerIssue) return headerIssue;
        Color keyBar = ThemeManager.Opaque(Color.Parse(palette.KeyBarBackground), window);
        if (Find(PalettePlace.KeyBarLabel, palette.KeyBarLabel, keyBar, 4.5, nameof(palette.KeyBarLabel)) is { } keyIssue) return keyIssue;
        if (Find(PalettePlace.KeyBarKey, palette.KeyBarKey, keyBar, 4.5, nameof(palette.KeyBarKey)) is { } keyNameIssue) return keyNameIssue;
        return null;
    }

    /// <param name="message">Words the problem: the ratio that was measured, the ratio that is needed, and a color that can be read.</param>
    private static Issue? Problem(Func<double, double, string, LocalizedText> message, [Technical] string inkText, Color background, double minimum,
        [Technical] string? ruleId = null, [Technical] string? token = null, [Technical] string? themeId = null)
    {
        Color ink = ThemeManager.Opaque(Color.Parse(inkText), background);
        double ratio = ThemeManager.Contrast(ink, background);
        if (ratio >= minimum) return null;
        string suggestion = ThemeManager.OnColor(background.ToString());
        return new Issue(message(ratio, minimum, suggestion), ruleId, token, themeId);
    }
}
