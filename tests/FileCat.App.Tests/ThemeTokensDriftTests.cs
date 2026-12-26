using FileCat.App.Services;
using FileCat.Core.Localization;
using FileCat.Themes;

namespace FileCat.App.Tests;

/// <summary>
/// The shared palette source (spec §3.2): FileCat.Application's <see cref="ThemeTokens"/> holds the pure data of every
/// desktop theme for the terminal. Until the desktop reads its palettes from there, every shared value must equal the
/// desktop's own <see cref="ThemePalette"/>, so the two front ends never drift apart. The shared color math must agree with
/// the desktop's too.
/// </summary>
public sealed class ThemeTokensDriftTests
{
    [Fact]
    public void Shared_tokens_equal_the_desktop_palettes_in_picker_order()
    {
        Assert.Equal(ThemePalette.All.Select(palette => palette.Name), ThemeTokens.All.Select(tokens => tokens.Name));
        foreach (var palette in ThemePalette.All)
        {
            var tokens = ThemeTokens.Find(palette.Name);
            Assert.NotNull(tokens);
            foreach (var property in typeof(ThemeTokens).GetProperties(Instance))
            {
                var desktop = typeof(ThemePalette).GetProperty(property.Name, Instance);
                Assert.True(desktop is not null, $"ThemePalette has no {property.Name}");
                object? own = desktop!.GetValue(palette), same = property.GetValue(tokens);
                Assert.True(Equals(own, same), $"{palette.Name}.{property.Name}: desktop {own}, shared {same}");
            }
        }
        // Every color token of the desktop palette is shared.
        var shared = typeof(ThemeTokens).GetProperties(Instance).Select(property => property.Name).ToHashSet();
        foreach (var property in typeof(ThemePalette).GetProperties(Instance).Where(property => property.PropertyType == typeof(string)))
            if (property.Name is not nameof(ThemePalette.FontFamily))
                Assert.Contains(property.Name, shared);
    }

    private const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;

    [Fact]
    public void Shared_color_math_agrees_with_the_desktop()
    {
        foreach (var palette in ThemePalette.All)
        {
            var window = Avalonia.Media.Color.Parse(palette.Window);
            var panel = ThemeManager.Opaque(Avalonia.Media.Color.Parse(palette.Panel), window);
            var shared = ThemeColor.Opaque(palette.Panel, ThemeColor.ParseArgb(palette.Window).Color);
            Assert.Equal((panel.R, panel.G, panel.B), (shared.R, shared.G, shared.B));
            var text = Avalonia.Media.Color.Parse(palette.Text);
            Assert.Equal(ThemeManager.Contrast(text, panel), ThemeColor.Contrast(ThemeColor.ParseArgb(palette.Text).Color, shared), 9);
            Assert.Equal(ThemeManager.OnColor(palette.Error) == "#FFFFFFFF",
                ThemeColor.OnColor(ThemeColor.ParseArgb(palette.Error).Color) == Rgb.White);
            var legible = ThemeManager.Legible(palette.Warning, [panel]);
            var sharedLegible = ThemeColor.Legible(ThemeColor.ParseArgb(palette.Warning).Color, [shared]);
            Assert.Equal((legible.R, legible.G, legible.B), (sharedLegible.R, sharedLegible.G, sharedLegible.B));
        }
    }
}
