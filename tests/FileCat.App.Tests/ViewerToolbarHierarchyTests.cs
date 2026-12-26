using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

public sealed class ViewerToolbarHierarchyTests
{
    [AvaloniaFact]
    public async Task Viewer_keeps_modes_and_core_actions_visible_with_search_and_secondary_actions_reachable()
    {
        using var fixture = new Fixture();
        var viewer = new ViewerWindow(fixture.Services,
            new MemoryContentSource("note.txt", Encoding.UTF8.GetBytes("alpha beta alpha")), "note.txt", hex: false);
        viewer.Show();
        try
        {
            var findBar = Field<WrapPanel>(viewer, "_findBar");
            var search = Field<TextBox>(viewer, "_search");
            var mode = Named<TextBlock>(viewer, "Current viewer mode");
            var find = Named<Button>(viewer, "Show or hide viewer Find bar");
            var more = Named<Button>(viewer, "More viewer actions");
            Assert.Equal("Mode: Text", mode.Text);
            Assert.False(findBar.IsVisible);
            Assert.True(find.IsVisible);
            Assert.True(more.IsVisible);
            viewer.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Assert.True(findBar.IsVisible);
            Assert.True(search.IsFocused);
            search.Text = "alpha";
            Named<Button>(viewer, "Close viewer Find bar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(findBar.IsVisible);
            Assert.Equal("alpha", search.Text);
            Assert.True(Field<TextViewer>(viewer, "_text").IsFocused);
            viewer.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Assert.True(findBar.IsVisible);
            Assert.Equal("alpha", search.Text);
            viewer.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(findBar.IsVisible);
            Assert.Equal("alpha", search.Text);
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(findBar.IsVisible);
            var menuItems = Assert.IsAssignableFrom<IEnumerable<Control>>(more.ContextMenu!.ItemsSource)
                .OfType<MenuItem>().ToArray();
            var actions = menuItems.Select(item => item.Header as string).ToArray();
            Assert.Contains("Checksum…", actions);
            Assert.Contains("Copy visible source text", actions);
            Assert.Contains("Copy displayed text", actions);
            var pathCopy = menuItems.Single(item => item.Header as string == "Copy full path");
            Assert.Null(viewer.ViewedPath);
            Assert.False(pathCopy.IsEnabled);
            Assert.Equal("note.txt — FileCat Viewer", viewer.Title);
            menuItems.Single(item => item.Header as string == "Checksum…")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(Field<Border>(viewer, "_checksumPanel").IsVisible);

            viewer.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
            Assert.Equal("Mode: Hex", mode.Text);
            await viewer.ShowInfoAsync();
            Assert.Equal("Mode: Info", mode.Text);
            foreach (var (width, height) in new[] { (640, 420), (1280, 720) })
            {
                viewer.Width = width;
                viewer.Height = height;
                viewer.UpdateLayout();
                AssertInside(viewer, more);
                AssertInside(viewer, find);
                Assert.True(Field<TextViewer>(viewer, "_info").Bounds.Height > 100);
            }
        }
        finally { viewer.Close(); }
    }

    [AvaloniaFact]
    public async Task Provider_viewer_titles_and_copies_its_FileCat_path_not_its_memory_source_name()
    {
        using var fixture = new Fixture();
        const string path = "archive:/home/marek/reports.zip/inside/report.txt";
        var viewer = new ViewerWindow(fixture.Services,
            new MemoryContentSource("temporary content", "report"u8.ToArray()), "report.txt", hex: false,
            deviceKey: null, preparedReader: null, viewedPath: path, viewedPathIsProvider: true);
        viewer.Show();
        try
        {
            Assert.Equal(path, viewer.ViewedPath);
            Assert.Equal($"{path} [FileCat path] — FileCat Viewer", viewer.Title);
            var more = Named<Button>(viewer, "More viewer actions");
            var pathCopy = Assert.IsAssignableFrom<IEnumerable<Control>>(more.ContextMenu!.ItemsSource)
                .OfType<MenuItem>().Single(item => item.Header as string == "Copy full path");
            Assert.True(pathCopy.IsEnabled);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("FileCat provider path", AutomationProperties.GetHelpText(pathCopy) ?? "");
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(viewer.Clipboard!, "before");
            pathCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            for (int i = 0; i < 50 && await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(viewer.Clipboard!) != path; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(path, await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(viewer.Clipboard!));
        }
        finally { viewer.Close(); }
    }

    [AvaloniaFact]
    public void Hex_editor_keeps_save_and_history_visible_and_retains_find_query_behind_more_menu()
    {
        using var fixture = new Fixture();
        string path = Path.Combine(fixture.Root, "edit.bin");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        Assert.Null(HexEditorWindow.OpenOrActivate(fixture.Services, path));
        var editor = Assert.Single(HexEditorWindow.OpenWindows);
        try
        {
            var findBar = Field<WrapPanel>(editor, "_findBar");
            var search = Field<TextBox>(editor, "_search");
            var find = Named<Button>(editor, "Show or hide hex editor Find bar");
            var more = Named<Button>(editor, "More hex editor actions");
            Assert.False(findBar.IsVisible);
            Assert.True(Field<Button>(editor, "_save").IsVisible);
            Assert.True(Field<Button>(editor, "_undo").IsVisible);
            Assert.True(Field<Button>(editor, "_redo").IsVisible);
            editor.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            Assert.True(findBar.IsVisible);
            Assert.True(search.IsFocused);
            search.Text = "01 02";
            Named<Button>(editor, "Close hex editor Find bar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(findBar.IsVisible);
            Assert.True(Field<HexView>(editor, "_hex").IsFocused);
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("01 02", search.Text);
            editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(findBar.IsVisible);
            Assert.Equal("01 02", search.Text);
            find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menuItems = Assert.IsAssignableFrom<IEnumerable<Control>>(more.ContextMenu!.ItemsSource)
                .OfType<MenuItem>().ToArray();
            var actions = menuItems.Select(item => item.Header as string).ToArray();
            Assert.Contains("Save As…", actions);
            Assert.Contains("Export patch…", actions);
            Assert.Contains("Apply patch…", actions);
            Assert.Contains("Stop copying", actions);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(menuItems.Single(item => item.Header as string == "Save As…").IsEnabled);
            Assert.False(menuItems.Single(item => item.Header as string == "Export patch…").IsEnabled);
            AssertInside(editor, more);
        }
        finally { editor.Close(); }
    }

    private static T Field<T>(object owner, string name) where T : class =>
        Assert.IsType<T>(owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetName(control) == name);

    private static void AssertInside(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(point);
        Assert.InRange(point.Value.X, 0, window.ClientSize.Width);
        Assert.True(point.Value.X + control.Bounds.Width <= window.ClientSize.Width + 1);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "filecat-viewer-toolbar-" + Guid.NewGuid().ToString("N"));
        public AppServices Services { get; }

        public Fixture()
        {
            Directory.CreateDirectory(Root);
            Services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Root));
        }

        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }
}
