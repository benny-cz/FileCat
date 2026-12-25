using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Rendering.Tests;

/// <summary>What a person sees of an access key (docs/design/localization/UI_AND_PLATFORMS.md §3.1).</summary>
public sealed class AccessKeyRenderTests
{
    [AvaloniaTheory]
    [InlineData("de")]
    [InlineData("ru")]
    [InlineData("zh-Hans")]
    public void Marked_character_is_underlined(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS has no access keys.");
        using var language = Loc.UseForTest(FixtureCatalogs.Language(id));
        // A window looks for the theme of its controls when it is made.
        var theme = new FluentTheme();
        Avalonia.Application.Current!.Styles.Add(theme);
        var menu = new Menu { ItemsSource = FixtureCatalogs.MenuTexts().Select(text => new MenuItem { Header = text }).ToList() };
        var button = new Button { Content = FixtureCatalogs.Text("Exit").ToString() };
        var window = new Window { Width = 400, Height = 120, Content = new StackPanel { Children = { menu, button } } };
        try
        {
            window.Show();
            window.UpdateLayout();
            byte[] before = Pixels(window);
            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            byte[] after = Pixels(window);

            var texts = window.GetVisualDescendants().OfType<AccessText>().Where(text => text.IsEffectivelyVisible).ToList();
            Assert.Equal(4, texts.Count);
            foreach (var text in texts)
            {
                Assert.True(text.ShowAccessKey);
                int marker = text.Text!.IndexOf('_', StringComparison.Ordinal);
                var at = text.TextLayout.HitTestTextPosition(marker);
                var place = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(window)!.Value);
                var changed = Changed(before, after, place);
                Assert.NotEmpty(changed);
                // A line under the marked character, and nothing beside it.
                double left = place.X + at.X, right = left + at.Width;
                Assert.All(changed, pixel => Assert.InRange(pixel.X, left - 1.5, right + 1.5));
                Assert.InRange(changed.Max(pixel => pixel.X) - changed.Min(pixel => pixel.X) + 1, at.Width * 0.7, at.Width + 3);
                Assert.InRange(changed.Select(pixel => pixel.Y).Distinct().Count(), 1, 3);
                Assert.All(changed, pixel => Assert.InRange(pixel.Y, place.Center.Y, place.Bottom + 1));
            }
        }
        finally
        {
            window.Close();
            Avalonia.Application.Current.Styles.Remove(theme);
        }
    }

    private static List<PixelPoint> Changed(byte[] before, byte[] after, Rect place)
    {
        var changed = new List<PixelPoint>();
        for (int y = Math.Max((int)place.Y, 0); y <= Math.Min((int)place.Bottom + 1, 119); y++)
            for (int x = Math.Max((int)place.X - 2, 0); x <= Math.Min((int)place.Right + 2, 399); x++)
                if (!before.AsSpan((y * 400 + x) * 4, 4).SequenceEqual(after.AsSpan((y * 400 + x) * 4, 4))) changed.Add(new PixelPoint(x, y));
        return changed;
    }

    private static byte[] Pixels(Window window)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window was not drawn.");
        Assert.Equal(new PixelSize(400, 120), frame.PixelSize);
        byte[] pixels = new byte[400 * 120 * 4];
        unsafe
        {
            fixed (byte* first = pixels) frame.CopyPixels(new PixelRect(0, 0, 400, 120), (nint)first, pixels.Length, 400 * 4);
        }
        return pixels;
    }
}
