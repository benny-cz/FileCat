using System.Globalization;
using Avalonia;
using Avalonia.Media;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>Resolves an inert saved family to an installed fixed-cell face before byte-oriented views use it.</summary>
internal static class ContentFontPolicy
{
    /// <summary>The font families that a view uses until the policy has chosen an installed one.</summary>
    [Technical]
    internal const string UsualFamilies = "Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,monospace";
    [Technical]
    private const string PortableFamilies = "Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,Liberation Mono,monospace";
    private static readonly FontFamily PortableFallback = new(PortableFamilies);
    private static string? _cachedPreference;
    private static FontFamily? _cachedFamily;
    private static readonly Dictionary<string, bool> MonospacedCache = new(StringComparer.OrdinalIgnoreCase);

    internal static FontFamily Resolve(string? preference)
    {
        preference ??= string.Empty;
        if (_cachedPreference == preference && _cachedFamily is not null) return _cachedFamily;
        // Address the actual installed family, not the comma-separated fallback alias. The latter
        // makes Avalonia repeatedly probe fonts while shaping an unsupported Unicode character.
        var fallback = Canonical(PortableFallback);
        FontFamily chosen = fallback;
        if (preference.Length > 0 && AppearanceCustomizationPolicy.ValidFont(preference) &&
            FontManager.Current.SystemFonts.Any(font => font.Name.Equals(preference, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var face = new Typeface(new FontFamily(preference));
                if (IsMonospaced(face)) chosen = new FontFamily(face.GlyphTypeface.FamilyName);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // A stale or broken platform font must not make an otherwise valid profile unusable.
            }
        }
        _cachedPreference = preference;
        _cachedFamily = chosen;
        return chosen;
    }

    internal static bool IsMonospaced(string family)
    {
        if (!AppearanceCustomizationPolicy.ValidFont(family)) return false;
        if (MonospacedCache.TryGetValue(family, out bool cached)) return cached;
        bool result;
        try { result = IsMonospaced(new Typeface(new FontFamily(family))); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        { result = false; }
        MonospacedCache[family] = result;
        return result;
    }

    private static bool IsMonospaced(Typeface face)
    {
        double Width(string sample) => new FormattedText(sample, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, face, 16, Brushes.Black).WidthIncludingTrailingWhitespace;
        double expected = Width("0000");
        return new[] { "iiii", "WWWW", "MMMM", "1111", "....", "____", "%%%%" }
            .All(sample => Math.Abs(Width(sample) - expected) <= 0.5);
    }

    private static FontFamily Canonical(FontFamily requested)
    {
        try { return new FontFamily(new Typeface(requested).GlyphTypeface.FamilyName); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        { return FontFamily.Default; }
    }
}
