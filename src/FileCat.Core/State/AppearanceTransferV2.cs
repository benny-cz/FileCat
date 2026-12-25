using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>Reviewed display values plus one complete, inert and bounded desktop appearance profile.</summary>
public sealed class AppearanceTransferV2 : AppearanceTransfer
{
    public new const int MaxCharacters = 72 * 1024;
    [Technical]
    private const string Prefix = "FileCat-Appearance-2 ";
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        MaxDepth = 12,
        AllowDuplicateProperties = false,
    };

    private readonly AppearanceTransferV1 _display;
    private readonly string _interfaceFont;
    private readonly AppearanceCustomization _appearance;

    private AppearanceTransferV2(AppearanceTransferV1 display, string interfaceFont,
        AppearanceCustomization appearance)
    {
        _display = display;
        _interfaceFont = interfaceFont;
        _appearance = Clone(appearance);
    }

    public static string Export(AppSettings settings) => Capture(settings).Encode();

    public static AppearanceTransferV2 Capture(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (AppearanceCustomizationPolicy.Validate(settings.Appearance, out var problem) != AppearanceValidationResult.Valid)
            throw Fault.New<IOException>(StateMsg.SavedAppearanceCannotCopiedProblemText(problem));
        if (!ValidInterfaceFont(settings.FontFamily))
            throw Fault.New<IOException>(StateMsg.SavedInterfaceFontCannotCopiedChooseText);
        var allowed = ThemeIds(settings.Appearance);
        if (!allowed.Contains(settings.Theme, StringComparer.Ordinal))
            throw Fault.New<IOException>(StateMsg.SavedThemeNotShippedThemeCopyText);
        var display = AppearanceTransferV1.Capture(settings, allowed);
        if (display.Encode().Length > AppearanceTransferV1.MaxCharacters)
            throw Fault.New<IOException>(StateMsg.DisplaySettingsTooLargeAppearanceTransferText);
        var transfer = new AppearanceTransferV2(display, settings.FontFamily, settings.Appearance);
        _ = transfer.Encode(); // Refuse an over-limit profile before displaying a copy or remembering it.
        return transfer;
    }

    public override string Encode()
    {
        var values = new JsonObject
        {
            ["Display"] = _display.Encode(),
            ["FontFamily"] = _interfaceFont,
            ["Appearance"] = JsonSerializer.SerializeToNode(_appearance, StateJsonContext.Default.AppearanceCustomization),
        };
        string text = Prefix + values.ToJsonString();
        if (text.Length > MaxCharacters)
            throw Fault.New<IOException>(StateMsg.AppearanceProfileTooLargeToCopyText);
        return text;
    }

    public static bool TryParse(string? text, out AppearanceTransferV2? transfer)
    {
        transfer = null;
        if (text is null || text.Length > MaxCharacters) return false;
        text = text.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try
        {
            using var json = JsonDocument.Parse(text[Prefix.Length..], ReadOptions);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
                !root.TryGetProperty("Display", out var displayValue) || displayValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("FontFamily", out var fontValue) || fontValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("Appearance", out var appearanceValue) || appearanceValue.ValueKind != JsonValueKind.Object)
                return false;
            string? interfaceFont = fontValue.GetString();
            if (!ValidInterfaceFont(interfaceFont)) return false;
            var appearance = JsonSerializer.Deserialize(appearanceValue, StateJsonContext.Default.AppearanceCustomization);
            if (AppearanceCustomizationPolicy.Validate(appearance, out _) != AppearanceValidationResult.Valid) return false;
            var allowed = ThemeIds(appearance!);
            if (!AppearanceTransferV1.TryParse(displayValue.GetString(), allowed, out var display) || display is null)
                return false;
            var selected = new AppSettings();
            display.ApplyTo(selected);
            if (!allowed.Contains(selected.Theme, StringComparer.Ordinal)) return false;
            transfer = new AppearanceTransferV2(display, interfaceFont!, appearance!);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    public override void ApplyTo(AppSettings settings)
    {
        _display.ApplyTo(settings);
        settings.FontFamily = _interfaceFont;
        settings.Appearance = Clone(_appearance);
    }

    internal override void Patch(JsonObject settings)
    {
        _display.Patch(settings);
        settings[nameof(AppSettings.FontFamily)] = _interfaceFont;
        settings[nameof(AppSettings.Appearance)] =
            JsonSerializer.SerializeToNode(_appearance, StateJsonContext.Default.AppearanceCustomization);
    }

    public override IReadOnlyList<LocalizedText> DescribeChanges(AppSettings before)
    {
        var after = new AppSettings { DateFormat = before.DateFormat };
        ApplyTo(after);
        return DescribeChanges(before, after);
    }

    internal static IReadOnlyList<LocalizedText> DescribeChanges(AppSettings before, AppSettings after)
    {
        var changes = AppearanceTransferV1.DescribeChanges(before, after).ToList();
        void Add(LocalizedText what, LocalizedText old, LocalizedText next) => changes.Add(Fmt.Gap(what, Fmt.Route(old, next)));
        if (before.FontFamily != after.FontFamily)
            Add(StateMsg.InterfaceFontText, DisplayFont(before.FontFamily), DisplayFont(after.FontFamily));
        if (before.Appearance.ListFontFamily != after.Appearance.ListFontFamily)
            Add(StateMsg.PanelListFontText, DisplayFont(before.Appearance.ListFontFamily), DisplayFont(after.Appearance.ListFontFamily));
        if (before.Appearance.ContentFontFamily != after.Appearance.ContentFontFamily)
            Add(StateMsg.ContentFontText, DisplayFont(before.Appearance.ContentFontFamily), DisplayFont(after.Appearance.ContentFontFamily));
        foreach (string id in before.Appearance.PresetOverrides.Keys.Concat(after.Appearance.PresetOverrides.Keys)
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            before.Appearance.PresetOverrides.TryGetValue(id, out var oldColors);
            after.Appearance.PresetOverrides.TryGetValue(id, out var newColors);
            IEnumerable<string> oldRoles = oldColors is null ? [] : oldColors.Keys;
            IEnumerable<string> newRoles = newColors is null ? [] : newColors.Keys;
            foreach (string role in oldRoles.Concat(newRoles)
                         .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                string? oldColor = oldColors?.GetValueOrDefault(role), newColor = newColors?.GetValueOrDefault(role);
                if (oldColor != newColor)
                    Add(StateMsg.ThemeColorRoleText(id, role), Color(oldColor, StateMsg.BaseColorText), Color(newColor, StateMsg.BaseColorText));
            }
        }
        foreach (string id in before.Appearance.NamedThemes.Select(copy => copy.Id)
                     .Concat(after.Appearance.NamedThemes.Select(copy => copy.Id))
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var oldCopy = before.Appearance.NamedThemes.FirstOrDefault(copy => copy.Id == id);
            var newCopy = after.Appearance.NamedThemes.FirstOrDefault(copy => copy.Id == id);
            LocalizedText oldText = DescribeCopy(oldCopy), newText = DescribeCopy(newCopy);
            if (oldText != newText) Add(StateMsg.NamedThemeText(id), oldText, newText);
        }
        if (!before.Appearance.NamedThemes.Select(copy => copy.Id)
                .SequenceEqual(after.Appearance.NamedThemes.Select(copy => copy.Id), StringComparer.Ordinal))
            changes.Add(StateMsg.NamedThemeOrderChangedText);
        int rows = Math.Max(before.Appearance.HighlightRules.Count, after.Appearance.HighlightRules.Count);
        for (int i = 0; i < rows; i++)
        {
            var oldRule = i < before.Appearance.HighlightRules.Count ? DescribeRule(before.Appearance.HighlightRules[i]) : StateMsg.NoRuleText;
            var newRule = i < after.Appearance.HighlightRules.Count ? DescribeRule(after.Appearance.HighlightRules[i]) : StateMsg.NoRuleText;
            if (oldRule != newRule) Add(StateMsg.PanelRuleNumberText(i + 1), oldRule, newRule);
        }
        return changes;
    }

    internal static void RestoreFields(JsonObject settings, JsonObject backup)
    {
        AppearanceTransferV1.RestoreFields(settings, backup);
        foreach (string field in new[] { nameof(AppSettings.FontFamily), nameof(AppSettings.Appearance) })
        {
            if (backup.TryGetPropertyValue(field, out var value)) settings[field] = value?.DeepClone();
            else settings.Remove(field);
        }
    }

    internal static void ApplyChanges(AppSettings settings, AppSettings before, AppSettings after)
    {
        AppearanceTransferV1.ApplyChanges(settings, before, after);
        if (before.FontFamily != after.FontFamily) settings.FontFamily = after.FontFamily;
        if (!JsonNode.DeepEquals(Node(before.Appearance), Node(after.Appearance)))
            settings.Appearance = Clone(after.Appearance);
    }

    private static JsonNode? Node(AppearanceCustomization value) =>
        JsonSerializer.SerializeToNode(value, StateJsonContext.Default.AppearanceCustomization);

    private static AppearanceCustomization Clone(AppearanceCustomization value) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(value, StateJsonContext.Default.AppearanceCustomization),
            StateJsonContext.Default.AppearanceCustomization)!;

    [return: Technical]
    private static string[] ThemeIds(AppearanceCustomization appearance) =>
        ["System", .. AppearanceCustomizationPolicy.PresetIds, .. appearance.NamedThemes.Select(copy => copy.Id)];

    private static bool ValidInterfaceFont(string? value)
    {
        if (value is null || value.Length > 8 * 97) return false;
        if (value.Length == 0) return true;
        string[] families = value.Split(',', StringSplitOptions.TrimEntries);
        return families.Length <= 8 && families.All(family => family.Length > 0 && AppearanceCustomizationPolicy.ValidFont(family));
    }

    private static LocalizedText DisplayFont(string value) => value.Length == 0 ? StateMsg.ThemeDefaultText : LocalizedText.Of(MessageArg.Name(value));

    private static LocalizedText Color(string? color, LocalizedText none) => color is null ? none : LocalizedText.Of(MessageArg.Code(color));

    private static LocalizedText DescribeCopy(NamedThemeCopy? copy) => copy is null ? StateMsg.NoThemeText : Fmt.List(
        [
            StateMsg.NameFromBaseThemeText(copy.Name, copy.BaseTheme),
            .. copy.Overrides.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => LocalizedText.Of(MessageArg.Code(entry.Key + "=" + entry.Value))),
        ], ListKind.Plain);

    private static LocalizedText DescribeRule(PanelHighlightRule rule)
    {
        LocalizedText icon = Color(rule.IconColor, StateMsg.DefaultColorText), background = Color(rule.BackgroundColor, StateMsg.DefaultColorText);
        return rule.Enabled
            ? StateMsg.RuleEnabledText(rule.Name, rule.Id, rule.Kind, rule.Glob, rule.Extension, rule.Attribute, rule.NameColor, icon, background)
            : StateMsg.RuleDisabledText(rule.Name, rule.Id, rule.Kind, rule.Glob, rule.Extension, rule.Attribute, rule.NameColor, icon, background);
    }
}
