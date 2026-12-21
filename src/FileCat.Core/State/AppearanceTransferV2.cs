using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileCat.Core.State;

/// <summary>Reviewed display values plus one complete, inert and bounded desktop appearance profile.</summary>
public sealed class AppearanceTransferV2 : AppearanceTransfer
{
    public new const int MaxCharacters = 72 * 1024;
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
        if (AppearanceCustomizationPolicy.Validate(settings.Appearance, out string problem) != AppearanceValidationResult.Valid)
            throw new IOException("The saved appearance cannot be copied: " + problem);
        if (!ValidInterfaceFont(settings.FontFamily))
            throw new IOException("The saved interface font cannot be copied. Choose a safe installed family in Settings first.");
        var allowed = ThemeIds(settings.Appearance);
        if (!allowed.Contains(settings.Theme, StringComparer.Ordinal))
            throw new IOException("The saved theme is not a shipped theme or a copy in this profile.");
        var display = AppearanceTransferV1.Capture(settings, allowed);
        if (display.Encode().Length > AppearanceTransferV1.MaxCharacters)
            throw new IOException("The display settings are too large for the appearance transfer.");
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
            throw new IOException("The appearance profile is too large to copy. Reduce custom themes or rules and try again.");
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

    public override IReadOnlyList<string> DescribeChanges(AppSettings before)
    {
        var after = new AppSettings { DateFormat = before.DateFormat };
        ApplyTo(after);
        return DescribeChanges(before, after);
    }

    internal static IReadOnlyList<string> DescribeChanges(AppSettings before, AppSettings after)
    {
        var changes = AppearanceTransferV1.DescribeChanges(before, after).ToList();
        if (before.FontFamily != after.FontFamily)
            changes.Add($"Interface font   {DisplayFont(before.FontFamily)} → {DisplayFont(after.FontFamily)}");
        if (before.Appearance.ListFontFamily != after.Appearance.ListFontFamily)
            changes.Add($"Panel list font   {DisplayFont(before.Appearance.ListFontFamily)} → {DisplayFont(after.Appearance.ListFontFamily)}");
        if (before.Appearance.ContentFontFamily != after.Appearance.ContentFontFamily)
            changes.Add($"Content font   {DisplayFont(before.Appearance.ContentFontFamily)} → {DisplayFont(after.Appearance.ContentFontFamily)}");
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
                    changes.Add($"Theme {id} · {role}   {oldColor ?? "base"} → {newColor ?? "base"}");
            }
        }
        foreach (string id in before.Appearance.NamedThemes.Select(copy => copy.Id)
                     .Concat(after.Appearance.NamedThemes.Select(copy => copy.Id))
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var oldCopy = before.Appearance.NamedThemes.FirstOrDefault(copy => copy.Id == id);
            var newCopy = after.Appearance.NamedThemes.FirstOrDefault(copy => copy.Id == id);
            string oldText = DescribeCopy(oldCopy), newText = DescribeCopy(newCopy);
            if (oldText != newText) changes.Add($"Named theme {id}   {oldText} → {newText}");
        }
        if (!before.Appearance.NamedThemes.Select(copy => copy.Id)
                .SequenceEqual(after.Appearance.NamedThemes.Select(copy => copy.Id), StringComparer.Ordinal))
            changes.Add("Named theme order changed.");
        int rows = Math.Max(before.Appearance.HighlightRules.Count, after.Appearance.HighlightRules.Count);
        for (int i = 0; i < rows; i++)
        {
            string oldRule = i < before.Appearance.HighlightRules.Count ? DescribeRule(before.Appearance.HighlightRules[i]) : "none";
            string newRule = i < after.Appearance.HighlightRules.Count ? DescribeRule(after.Appearance.HighlightRules[i]) : "none";
            if (oldRule != newRule) changes.Add($"Panel rule {i + 1}   {oldRule} → {newRule}");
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

    private static string[] ThemeIds(AppearanceCustomization appearance) =>
        ["System", .. AppearanceCustomizationPolicy.PresetIds, .. appearance.NamedThemes.Select(copy => copy.Id)];

    private static bool ValidInterfaceFont(string? value)
    {
        if (value is null || value.Length > 8 * 97) return false;
        if (value.Length == 0) return true;
        string[] families = value.Split(',', StringSplitOptions.TrimEntries);
        return families.Length <= 8 && families.All(family => family.Length > 0 && AppearanceCustomizationPolicy.ValidFont(family));
    }

    private static string DisplayFont(string value) => value.Length == 0 ? "theme default" : value;

    private static string DescribeCopy(NamedThemeCopy? copy) => copy is null ? "none" :
        $"{copy.Name} from {copy.BaseTheme}, " +
        string.Join(", ", copy.Overrides.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Key + "=" + entry.Value));

    private static string DescribeRule(PanelHighlightRule rule) =>
        $"{rule.Name} [{rule.Id}], {(rule.Enabled ? "enabled" : "disabled")}, {rule.Kind}, " +
        $"glob={rule.Glob}, extension={rule.Extension}, attribute={rule.Attribute}, " +
        $"name={rule.NameColor}, icon={rule.IconColor ?? "default"}, background={rule.BackgroundColor ?? "default"}";
}
