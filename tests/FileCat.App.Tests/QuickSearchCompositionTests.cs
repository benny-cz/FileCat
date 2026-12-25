using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Listing;

namespace FileCat.App.Tests;

/// <summary>
/// Typing into the file list with an input method (<c>UI_AND_PLATFORMS.md</c> §3.4): what it is composing is shown and is not
/// searched for before it is finished.
/// </summary>
public sealed class QuickSearchCompositionTests
{
    [AvaloniaFact]
    public async Task Client_supports_preedit()
    {
        await WithPanel(async (window, list, tab) =>
        {
            var client = Assert.IsType<QuickSearchInputClient>(ClientOf(list));
            Assert.Same(list.InputClient, client);
            Assert.True(client.SupportsPreedit);
            Assert.False(client.SupportsSurroundingText);
            Assert.Equal("", client.SurroundingText);
            Assert.Same(list, client.TextViewVisual);

            // The box for a new name has the client of every text box, and the list offers none meanwhile.
            tab.Listing.SetFocus(1);
            window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            await FileListFixture.Wait(() => list.IsRenaming && window.FocusManager?.GetFocusedElement() is TextBox);
            Assert.Null(ClientOf(list));
            var other = ClientOf(Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement()));
            Assert.NotNull(other);
            Assert.IsNotType<QuickSearchInputClient>(other);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await FileListFixture.Wait(() => !list.IsRenaming && list.IsFocused);
            Assert.Same(client, ClientOf(list));
        });
    }

    [AvaloniaFact]
    public async Task Preedit_text_is_shown_after_the_typed_text()
    {
        await WithPanel((window, list, tab) =>
        {
            var composed = Composed(window);
            Assert.False(composed.IsEffectivelyVisible);

            window.KeyTextInput("b");
            list.InputClient.SetPreeditText("ni hao");
            Settle(window);
            Assert.Equal(["Quick search: ", "b", "ni hao"], Row(composed).Select(block => block.Text));
            Assert.Equal(Row(composed)[1].Bounds.Right, composed.Bounds.Left);
            Assert.Equal(TextDecorations.Underline, composed.TextDecorations);
            Assert.True(composed.Bounds.Width > 0);
            Assert.Equal(("b", "ni hao"), (tab.QuickSearch, tab.QuickSearchPreedit));

            // The first text of a search shows the row before anything is typed.
            tab.EndQuickSearch();
            list.InputClient.SetPreeditText(null);
            Settle(window);
            Assert.False(composed.IsEffectivelyVisible);
            list.InputClient.SetPreeditText("ni");
            Settle(window);
            Assert.True(composed.IsEffectivelyVisible);
            Assert.False(tab.IsQuickSearchActive);
            Assert.Equal(["Quick search: ", "ni"], Row(composed).Select(block => block.Text));
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Commit_appends_and_clears_the_preedit()
    {
        await WithPanel((window, list, tab) =>
        {
            Compose("ni hao", "你好", "你好.txt");
            Compose("ma", "吗", "你好吗.txt");
            Assert.Equal("你好吗", tab.QuickSearch);
            Assert.False(tab.QuickSearchNoMatch);
            return Task.CompletedTask;

            void Compose(string reading, string word, string found)
            {
                string? before = tab.QuickSearch;
                list.InputClient.SetPreeditText(reading[..1]);
                list.InputClient.SetPreeditText(reading);
                Assert.Equal((before, reading), (tab.QuickSearch, tab.QuickSearchPreedit));
                window.KeyTextInput(word);
                Assert.Equal((before + word, null), (tab.QuickSearch, tab.QuickSearchPreedit));
                Assert.Equal(found, tab.Listing.GetVisible(tab.Listing.FocusedIndex).Name);
            }
        });
    }

    [AvaloniaFact]
    public async Task Escape_clears_the_preedit_then_the_search()
    {
        await WithPanel((window, list, tab) =>
        {
            int resets = 0;
            list.InputClient.ResetRequested += (_, _) => resets++;
            window.KeyTextInput("b");
            list.InputClient.SetPreeditText("ni");

            // The keys that the input method takes for itself neither end the search nor what is being composed.
            foreach (var key in new[] { PhysicalKey.H, PhysicalKey.ArrowDown, PhysicalKey.Enter })
                window.KeyPress(Key.ImeProcessed, RawInputModifiers.None, key, null);
            Assert.Equal(("b", "ni", 0), (tab.QuickSearch, tab.QuickSearchPreedit, resets));

            Escape();
            Assert.Equal(("b", null, 1), (tab.QuickSearch, tab.QuickSearchPreedit, resets));
            Escape();
            Assert.Equal((null, null, 1), (tab.QuickSearch, tab.QuickSearchPreedit, resets));

            // Without typed text, one Escape is enough.
            list.InputClient.SetPreeditText("ni");
            Escape();
            Assert.Equal((null, null, 2), (tab.QuickSearch, tab.QuickSearchPreedit, resets));
            Assert.False(tab.IsQuickSearchShown);
            return Task.CompletedTask;

            void Escape() => window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        });
    }

    [AvaloniaFact]
    public async Task Cursor_rectangle_is_the_end_of_the_preedit_block()
    {
        await WithPanel((window, list, tab) =>
        {
            var composed = Composed(window);
            var status = composed.FindAncestorOfType<PanelView>()!.FindControl<Border>("StatusBar")!;
            var reported = new List<Rect>();
            list.InputClient.CursorRectangleChanged += (_, _) => reported.Add(list.InputClient.CursorRectangle);
            Assert.Equal(status.TranslatePoint(default, list), list.InputClient.CursorRectangle.Position);

            window.KeyTextInput("b");
            list.InputClient.SetPreeditText("ni");
            Settle(window);
            var at = list.InputClient.CursorRectangle;
            Assert.Equal(composed.TranslatePoint(new Point(composed.Bounds.Width, 0), list), at.Position);
            Assert.Equal(composed.Bounds.Height, at.Height);
            Assert.Equal(at, reported[^1]);

            // It moves with the text, and with the window.
            list.InputClient.SetPreeditText("ni hao");
            Settle(window);
            Assert.True(reported[^1].X > at.X);
            window.Height -= 100;
            Settle(window);
            Assert.Equal(at.Y - 100, reported[^1].Y);
            Assert.Equal(list.InputClient.CursorRectangle, reported[^1]);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Another_focus_or_tab_drops_the_preedit()
    {
        await WithPanel((window, list, tab) =>
        {
            int resets = 0;
            list.InputClient.ResetRequested += (_, _) => resets++;
            window.KeyTextInput("b");
            list.InputClient.SetPreeditText("ni");
            Assert.True(composedElsewhere(window).Focus());
            Assert.Equal(("b", null, 1), (tab.QuickSearch, tab.QuickSearchPreedit, resets));

            list.Focus();
            list.InputClient.SetPreeditText("ni");
            var panel = tab.Panel;
            panel.OpenTab(tab.Listing.Location!);
            Assert.NotSame(tab, list.Tab);
            Assert.Equal((null, 2), (tab.QuickSearchPreedit, resets));
            Assert.Null(list.Tab!.QuickSearchPreedit);
            return Task.CompletedTask;

            static Control composedElsewhere(MainWindow window) => window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible && box.Focusable && box.IsEffectivelyEnabled);
        });
    }

    private static async Task WithPanel(Func<MainWindow, FileListControl, TabViewModel, Task> test)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(prepareFiles: folder =>
        {
            foreach (string name in new[] { "你好.txt", "你好吗.txt" }) File.WriteAllText(Path.Combine(folder, name), "");
        });
        try
        {
            var tab = vm.ActiveTab!;
            await FileListFixture.Wait(() => tab.Listing.State == ListingState.Complete);
            var list = window.ActiveList!;
            list.Focus();
            Settle(window);
            await test(window, list, tab);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static void Settle(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static TextInputMethodClient? ClientOf(InputElement element)
    {
        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        element.RaiseEvent(request);
        return request.Client;
    }

    private static TextBlock Composed(MainWindow window) =>
        window.ActiveList!.FindAncestorOfType<PanelView>()!.FindControl<TextBlock>("ComposedSearchText")!;

    /// <summary>The blocks of the search's row that show something, from the start of the row.</summary>
    private static TextBlock[] Row(TextBlock composed) =>
        [.. composed.GetVisualParent()!.GetVisualChildren().OfType<TextBlock>().Where(block => block.IsVisible && !string.IsNullOrEmpty(block.Text))];
}
