using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using SkiaSharp;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

public sealed class TerminalNameRenderingTests
{
    [AvaloniaFact]
    public async Task Shaped_names_fit_while_copy_and_accessibility_keep_the_provider_identity()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-terminal-names", Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        string longName = "long-" + new string('w', 150) + "-tail.txt";
        foreach (string name in new[] { "Czech-čáp.txt", "Combining-a\u0301.txt", "東京.txt", "Engineer-👩‍💻.txt",
            "עברית.pdf", "Symbols-⟳…⋯.txt", longName })
            File.WriteAllText(Path.Combine(folder, name), "Owned name fixture");
        // Native volumes can normalize the decomposed name. Compare against the identities they actually return.
        string[] nativeNames = Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        string previous = ThemeManager.RequestedName;
        var app = Avalonia.Application.Current!;
        var fluent = new FluentTheme();
        var styles = new StyleInclude(new Uri("avares://FileCat/")) { Source = new Uri("avares://FileCat/Themes/Styles.axaml") };
        app.Styles.Add(fluent);
        app.Styles.Add(styles);
        var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "state")));
        var vm = new MainViewModel(services);
        var window = new MainWindow(vm, null) { Width = 840, Height = 720 };
        try
        {
            ThemeManager.Apply("ClassicDark");
            vm.Initialize(null);
            var tab = vm.ActiveTab!;
            tab.Navigate(Location.FileSystem(folder));
            window.Show();
            window.CaptureRenderedFrame()?.Dispose();
            var ct = TestContext.Current.CancellationToken;
            for (int i = 0; i < 250; i++)
            {
                Dispatcher.UIThread.RunJobs();
                if (window.ActiveList is not null && tab.Listing.State == ListingState.Complete && tab.Listing.VisibleCount > nativeNames.Length)
                    break;
                await Task.Delay(20, ct);
            }
            var list = Assert.IsType<FileListControl>(window.ActiveList);
            var rows = Enumerable.Range(0, tab.Listing.VisibleCount).Where(row => tab.Listing.GetVisible(row).Kind != EntryKind.Parent).ToArray();
            Assert.Equal(nativeNames, rows.Select(row => tab.Listing.GetVisible(row).Name).Order(StringComparer.Ordinal));
            int longRow = Assert.Single(rows, row => tab.Listing.GetVisible(row).Name == longName);
            tab.Listing.SetFocus(longRow);

            ThemeManager.Apply("Terminal");
            Assert.Equal(new FontFamily(ThemePalette.Terminal.FontFamily!), list.FontFamily);
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(list.FontFamily), out var face));
            TestContext.Current.TestOutputHelper?.WriteLine($"Terminal list font: {face!.FamilyName}; scale: {window.RenderScaling}");
            foreach (int size in new[] { 9, 24 })
            {
                list.FontSize = size;
                list.ComfortableRows = size == 24;
                using (var regular = window.CaptureRenderedFrame()) Assert.NotNull(regular);
                foreach (int row in rows) tab.Listing.SetMark(row, true);
                using (var marked = window.CaptureRenderedFrame()) Assert.NotNull(marked);
                Assert.Equal(longRow, tab.Listing.FocusedIndex);
                int nameColumn = tab.Columns.ToList().FindIndex(column => column.Field == ColumnField.Name);
                if (size == 24)
                {
                    // The marked rows have already drawn. A cursor move must replace their cached text ink.
                    int next = rows.First(row => row != longRow);
                    tab.Listing.SetFocus(next);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    using var png = new MemoryStream();
                    frame.Save(png, new PngBitmapEncoderOptions());
                    png.Position = 0;
                    using var pixels = SKBitmap.Decode(png);
                    var bounds = list.VisibleRowBounds(next);
                    var name = list.TranslatePoint(new Point(list.ColumnLeftEdge(nameColumn) + 26, bounds.Y + 2), window)!.Value;
                    double scale = window.RenderScaling;
                    int x = (int)Math.Ceiling(name.X * scale);
                    int y = (int)Math.Ceiling(name.Y * scale);
                    var ink = Color.Parse(ThemePalette.Terminal.Window);
                    var fill = Color.Parse(ThemePalette.Terminal.ActiveAccent);
                    var namePixels = Enumerable.Range(y, (int)((bounds.Height - 4) * scale))
                        .SelectMany(line => Enumerable.Range(x, (int)(60 * scale)).Select(column => pixels.GetPixel(column, line)))
                        .ToArray();
                    Assert.Contains(namePixels, pixel => pixel.Red == fill.R && pixel.Green == fill.G && pixel.Blue == fill.B);
                    Assert.Contains(namePixels, pixel => pixel.Blue < (ink.B + fill.B) / 2);
                    tab.Listing.SetFocus(longRow);
                    window.CaptureRenderedFrame()?.Dispose();
                }
                foreach (int row in rows)
                {
                    int storeIndex = tab.Listing.GetStoreIndex(row);
                    string expected = Formatters.SafeName(tab.Listing.GetVisible(row).Name);
                    Assert.Contains(expected, list.DescribeItem(storeIndex));
                }
                Assert.Contains("Focused item: " + longName, list.FocusedInspectionText());
                var rowBounds = list.VisibleRowBounds(longRow);
                Assert.True(rowBounds.Height > 0);
                double visibleLeft = Math.Max(0, list.ColumnLeftEdge(nameColumn));
                double visibleRight = Math.Min(list.Bounds.Width, list.ColumnRightEdge(nameColumn));
                Assert.True(visibleRight > visibleLeft + 8);
                double nameX = visibleLeft + Math.Min(40, (visibleRight - visibleLeft) / 2);
                var pointer = list.TranslatePoint(new Point(nameX, rowBounds.Center.Y), window)!.Value;
                string expectedTip = "Full name: " + longName;
                object? actualTip = null;
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    // A row refresh can clear the rendered-cell cache after the previous frame. Draw the current
                    // viewport and cross the row boundary so headless input delivers a fresh hover event.
                    Dispatcher.UIThread.RunJobs();
                    window.CaptureRenderedFrame()?.Dispose();
                    window.MouseMove(new Point(0, 0));
                    window.MouseMove(pointer);
                    actualTip = ToolTip.GetTip(list);
                    if (Equals(actualTip, expectedTip)) break;
                    await Task.Delay(20, ct);
                }
                if (!Equals(actualTip, expectedTip))
                    TestContext.Current.TestOutputHelper?.WriteLine($"Tooltip pointer {pointer}; visible name column {visibleLeft}..{visibleRight}; row {rowBounds}; actual {actualTip ?? "(none)"}");
                Assert.Equal(expectedTip, actualTip);
                await vm.ExecuteAsync(CommandIds.CopyNames);
                string copied = Assert.IsType<string>(await window.Clipboard!.TryGetTextAsync());
                Assert.Equal(nativeNames, copied.Split(Environment.NewLine).Order(StringComparer.Ordinal));
                foreach (int row in rows) tab.Listing.SetMark(row, false);
            }
        }
        finally
        {
            window.Close();
            foreach (var tab in vm.Workspace.Panels.SelectMany(panel => panel.Tabs)) tab.Dispose();
            services.Dispose();
            app.Styles.Remove(styles);
            app.Styles.Remove(fluent);
            ThemeManager.Apply(previous);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
