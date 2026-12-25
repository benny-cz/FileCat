using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>
/// FCUX-010 speech: a screen reader follows the focused file row, not only the list that owns keyboard focus,
/// and Linux AT-SPI nodes on the focused path exist before their focus is announced.
/// </summary>
public sealed class DescendantFocusAutomationTests
{
    [AvaloniaFact]
    public async Task Window_focus_follows_the_focused_row_with_one_native_change_per_move()
    {
        using var f = new FileListFixture(new FileListFixture.ListProvider { Items = ["a", "b", "c"] }, new FocusWindow());
        await f.Load();
        var provider = Root(f.Window);
        var reported = new List<string?>();
        provider.FocusChanged += (_, _) => reported.Add(provider.GetFocus()?.GetName());

        f.List.Focus();
        Dispatcher.UIThread.RunJobs();
        var first = Assert.IsAssignableFrom<AutomationPeer>(provider.GetFocus());
        Assert.Equal(AutomationControlType.ListItem, first.GetAutomationControlType());
        Assert.Equal("a", first.GetName());
        Assert.True(first.HasKeyboardFocus());
        Assert.Equal("a", reported[^1]);

        reported.Clear();
        f.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new string?[] { "b" }, reported);
        Assert.True(provider.GetFocus()!.HasKeyboardFocus());

        // A mark change on the focused row is not a focus move; focus moved by the model is announced once.
        f.Tab.Listing.SetMark(1, true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new string?[] { "b" }, reported);
        f.Tab.Listing.SetFocus(2);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new string?[] { "b", "c" }, reported);

        // Leaving the list reports the newly focused control, never the list's last row.
        f.Other.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Other focus target", reported[^1]);
        Assert.Same(ControlAutomationPeer.CreatePeerForElement(f.Other), provider.GetFocus());
        f.Tab.Listing.SetFocus(0);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Other focus target", reported[^1]);
        Assert.Same(ControlAutomationPeer.CreatePeerForElement(f.Other), provider.GetFocus());
    }

    [AvaloniaFact]
    public async Task Moving_focus_inside_the_visible_rows_keeps_the_exposed_children()
    {
        using var f = new FileListFixture(new FileListFixture.ListProvider { SyntheticCount = 200 }, new FocusWindow());
        await f.Load();
        var list = ListPeer(f.List);
        f.List.Focus();
        Dispatcher.UIThread.RunJobs();
        _ = list.GetChildren();
        int rebuilt = 0;
        list.ChildrenChanged += (_, _) => rebuilt++;

        f.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();
        f.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, rebuilt);
        Assert.Equal("item-0000002", Root(f.Window).GetFocus()!.GetName());

        // Paging past the visible rows scrolls them, which changes the exposed children.
        f.Window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
        Dispatcher.UIThread.RunJobs();
        f.Window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(rebuilt > 0);
        var focused = Root(f.Window).GetFocus()!;
        Assert.Contains(list.GetChildren(), child => ReferenceEquals(child, focused));
        Assert.True(focused.HasKeyboardFocus());
    }

    [AvaloniaFact]
    public async Task Parent_navigation_is_focusable_and_never_selectable()
    {
        using var f = new FileListFixture(new FileListFixture.ListProvider { Items = ["a"], HasParent = true }, new FocusWindow());
        await f.Load();
        f.List.Focus();
        Dispatcher.UIThread.RunJobs();
        var parent = Assert.IsAssignableFrom<AutomationPeer>(Root(f.Window).GetFocus());
        Assert.Equal("Go to parent location", parent.GetName());
        Assert.True(parent.HasKeyboardFocus());
        var selection = parent.GetProvider<ISelectionItemProvider>();
        if (OperatingSystem.IsLinux())
        {
            // AT-SPI exposes only selection items as a selection container's children.
            Assert.NotNull(selection);
            Assert.False(selection.IsSelected);
            // Native AT-SPI callbacks cannot propagate an exception to reject
            // an unavailable selection action without terminating the app.
            selection.Select();
            selection.AddToSelection();
            selection.RemoveFromSelection();
            Assert.Equal(0, f.Tab.Listing.MarkedCount);
            Assert.Same(parent, Root(f.Window).GetFocus());
        }
        else Assert.Null(selection);
        Assert.Contains(ListPeer(f.List).GetChildren(), child => ReferenceEquals(child, parent));
    }

    [Fact]
    public void Avalonia_AtSpi_bridge_still_provides_the_members_used_for_Linux_focus()
    {
        var node = Type.GetType(AtSpiBridge.RootNodeType + ", Avalonia.FreeDesktop.AtSpi", throwOnError: true)!;
        Assert.NotNull(AtSpiBridge.Members(node));
        Assert.NotNull(AtSpiBridge.Announcements(node));
    }

    [AvaloniaFact]
    public async Task Linux_attachment_enumerates_each_ancestor_down_to_the_focused_row()
    {
        using var f = new FileListFixture(new FileListFixture.ListProvider { Items = ["a", "b"] }, new FocusWindow());
        await f.Load();
        f.List.Focus();
        f.Tab.Listing.SetFocus(1);
        Dispatcher.UIThread.RunJobs();
        var window = ControlAutomationPeer.CreatePeerForElement(f.Window);
        var row = ((IRootProvider)window).GetFocus()!;
        Assert.Equal("b", row.GetName());
        var server = new FakeBridgeServer();
        var root = new FakeBridgeNode(server, window);
        server.Attached[window] = root;
        var attachment = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(root));

        attachment.Attach(window, row);
        Assert.True(server.Attached.ContainsKey(row));
        Assert.Same(window, server.Enumerated[0]);
        Assert.Same(ListPeer(f.List), server.Enumerated[^1]);
        for (int i = 1; i < server.Enumerated.Count; i++)
            Assert.Same(server.Enumerated[i - 1], server.Enumerated[i].GetParent());

        // A peer from another window is not attached through this window's bridge node.
        int enumerated = server.Enumerated.Count;
        using var other = new FileListFixture("x");
        await other.Load();
        attachment.Attach(window, ListPeer(other.List).GetChildren()[0]);
        Assert.Equal(enumerated, server.Enumerated.Count);
        Assert.Null(AtSpiBridge.ForNode(new object()));
    }

    [Fact]
    public void Avalonia_still_provides_the_members_live_regions_use_on_Windows_and_macOS()
    {
        Assert.NotNull(NativeLiveRegionBridges.UiaNodeMember(Type.GetType(NativeLiveRegionBridges.UiaNodeType, throwOnError: true)));
        Assert.NotNull(NativeLiveRegionBridges.InvalidateChildrenMember());
        Assert.NotNull(UiaValueChanges.RaiseMember(Type.GetType(UiaValueChanges.ApiType, throwOnError: true)));
    }

    /// <summary>
    /// NVDA said nothing when Down chose "Protect contents" in the closed password protection box: Avalonia's Windows
    /// bridge raises no value change. The box's own node now raises it, once per keyboard change of a focused, closed box.
    /// </summary>
    [AvaloniaFact]
    public void A_keyboard_change_of_a_closed_combo_box_raises_its_value_change_on_Windows()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("UI Automation is Windows'."); return; }
        ComboBoxAnnouncements.Install();
        var box = new ComboBox { ItemsSource = new[] { "No password", "Protect contents", "Protect contents and names" }, SelectedIndex = 0 };
        var other = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 };
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { box, other } } };
        var raised = new List<(object Node, string? Previous, string? Value, int Result)>();
        window.Show();
        UiaValueChanges.Raised = (node, previous, value, result) => raised.Add((node, previous, value, result));
        try
        {
            box.Focus(); Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, box.SelectedIndex);
            var change = Assert.Single(raised);
            Assert.Same(NativeLiveRegionBridges.TrackOnWindows(ControlAutomationPeer.CreatePeerForElement(box)), change.Node);
            Assert.Equal(("No password", "Protect contents", 0), (change.Previous, change.Value, change.Result));

            // A change to a box without keyboard focus, and one made while the list is open, raise nothing more.
            other.SelectedIndex = 1; Dispatcher.UIThread.RunJobs();
            box.IsDropDownOpen = true; Dispatcher.UIThread.RunJobs();
            box.SelectedIndex = 2; Dispatcher.UIThread.RunJobs();
            box.IsDropDownOpen = false; Dispatcher.UIThread.RunJobs();
            Assert.Single(raised);
        }
        finally
        {
            UiaValueChanges.Raised = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_live_region_is_tracked_by_the_Windows_bridge_once_attached()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("UI Automation nodes are Windows'."); return; }
        var status = new TextBlock { Text = "Ready" };
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { status } } };
        window.Show();
        try
        {
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            LiveRegions.Watch(status);
            var peer = ControlAutomationPeer.CreatePeerForElement(status);
            var node = NativeLiveRegionBridges.TrackOnWindows(peer);
            Assert.NotNull(node);
            Assert.Same(node, NativeLiveRegionBridges.TrackOnWindows(peer));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_macOS_bridge_refresh_runs_from_the_window_down_to_the_live_region()
    {
        var status = new TextBlock { Text = "Ready" };
        var bar = new Border { Child = status, IsVisible = false };
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { bar } } };
        window.Show();
        try
        {
            var root = ControlAutomationPeer.CreatePeerForElement(window);
            var peer = ControlAutomationPeer.CreatePeerForElement(status);
            var barPeer = ControlAutomationPeer.CreatePeerForElement(bar);
            // Looked up while the bar is hidden, the bar keeps no parent link once shown, as the notification bar did.
            Assert.Same(barPeer, peer.GetParent());
            Assert.Null(barPeer.GetParent());
            bar.IsVisible = true;
            Assert.Null(barPeer.GetParent());

            // Avalonia 12 hosts the window in a TopLevelHost, above the window's own peer.
            var ancestors = status.GetVisualAncestors().OfType<Control>().TakeWhile(control => control != window).Append(window)
                .Select(ControlAutomationPeer.CreatePeerForElement).Reverse().ToList();
            var refreshed = new List<AutomationPeer>();
            foreach (var ancestor in ancestors) ancestor.ChildrenChanged += (_, _) => refreshed.Add(ancestor);
            NativeLiveRegionBridges.TrackOnMac(root, peer);
            // Every layer from the window down to the bar, in the order the native bridge creates their elements.
            Assert.Same(root, ancestors[0]);
            Assert.Equal(ancestors, refreshed);
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// VoiceOver did not follow Tab into an in-window dialog's body on macOS 27: tracking the body's live region walked up
    /// its automation parents while Avalonia was still attaching the body, and Avalonia then dropped the link from the
    /// body's content to the dialog. Every control in the body reported parents that ended outside the window.
    /// </summary>
    [AvaloniaFact]
    public void A_dialog_body_with_a_live_region_stays_linked_to_its_window_under_the_macOS_bridge()
    {
        var host = new Panel();
        var window = new FocusWindow { Width = 800, Height = 600, Content = host };
        window.Show();
        bool mac = NativeLiveRegionBridges.UseMacBridge;
        NativeLiveRegionBridges.UseMacBridge = true;
        try
        {
            var root = ControlAutomationPeer.CreatePeerForElement(window);
            _ = new NativeElementsStandIn(root);
            var status = new TextBlock { Text = "Copied." };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            LiveRegions.Watch(status);
            var copy = new Button { Content = "Copy exact path" };
            host.Children.Add(new DialogCard("Permissions and ownership", new StackPanel { Children = { copy, status } }, null, 560));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Nothing in the body has focus, so no focus report relinks it: the links are the attachment's own.
            Assert.False(copy.IsFocused);
            foreach (var control in new Control[] { copy, status })
                Assert.True(AutomationPaths.Reaches(ControlAutomationPeer.CreatePeerForElement(control), root),
                    $"{control.GetType().Name} in the dialog body has no parent chain to the window.");
        }
        finally
        {
            NativeLiveRegionBridges.UseMacBridge = mac;
            window.Close();
        }
    }

    /// <summary>
    /// A walk up the automation parents while Avalonia attaches a subtree leaves the subtree's root without a parent: Avalonia
    /// drops the link the walk made, and the parent keeps listing the root. Focus reported on macOS links such a chain to the
    /// window again before the native bridge is told, so VoiceOver finds the focused element in its window.
    /// </summary>
    [AvaloniaFact]
    public void Focus_reported_under_the_macOS_bridge_relinks_a_body_whose_parent_link_Avalonia_dropped()
    {
        var host = new Panel();
        var window = new FocusWindow { Width = 800, Height = 600, Content = host };
        window.Show();
        bool mac = NativeLiveRegionBridges.UseMacBridge;
        NativeLiveRegionBridges.UseMacBridge = true;
        try
        {
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var provider = (IRootProvider)root;
            var copy = new Button { Content = "Copy exact path" };
            var peer = ControlAutomationPeer.CreatePeerForElement(copy);
            // Stands in for any walk made during the attachment, as live-region tracking made one.
            copy.AttachedToVisualTree += (_, _) => AutomationPaths.FromWindow(root, peer);
            host.Children.Add(new DialogCard("Permissions and ownership", new StackPanel { Children = { copy } }, null, 560));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(AutomationPaths.Reaches(peer, root),
                "Avalonia kept the link; if it no longer drops it, NativeLiveRegionBridges.Relink may be unnecessary.");

            // The native bridge reads the focused element's parents when it is told, so the links must be back by then.
            var reported = new List<(AutomationPeer? Focus, bool Linked)>();
            provider.FocusChanged += (_, _) => reported.Add((provider.GetFocus(), AutomationPaths.Reaches(peer, root)));
            copy.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(((AutomationPeer?)peer, true), Assert.Single(reported));
            // The window is what the native bridge resolves as the focused element's top-level element and window.
            Assert.Same(root, peer.GetAutomationRoot());
        }
        finally
        {
            NativeLiveRegionBridges.UseMacBridge = mac;
            window.Close();
        }
    }

    /// <summary>
    /// VoiceOver read an ACL row as a bare "table row": it says a row's position and the list's size only for a row whose
    /// parent is its list, and Avalonia's list box reaches its rows through its template. Under the macOS bridge a counted
    /// list's rows are its own children, in item order, each naming the list as its parent; elsewhere it is a list box.
    /// </summary>
    [AvaloniaFact]
    public void A_counted_list_owns_its_rows_in_order_under_the_macOS_bridge()
    {
        bool mac = NativeLiveRegionBridges.UseMacBridge;
        NativeLiveRegionBridges.UseMacBridge = true;
        var list = new CountedListBox { ItemsSource = new[] { "Deny · everyone · Write data", "Allow · everyone · Read data" },
            ItemsPanel = PermissionInspectorView.AllRows() };
        AutomationProperties.SetName(list, "Access now");
        var window = new FocusWindow { Width = 400, Height = 300, Content = list };
        window.Show();
        try
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var root = ControlAutomationPeer.CreatePeerForElement(window);
            var listPeer = ControlAutomationPeer.CreatePeerForElement(list);
            Assert.Equal(AutomationControlType.List, listPeer.GetAutomationControlType());
            var rows = listPeer.GetChildren();
            Assert.Equal(["Deny · everyone · Write data", "Allow · everyone · Read data"], rows.Select(row => row.GetName()));
            Assert.All(rows, row =>
            {
                Assert.Equal(AutomationControlType.ListItem, row.GetAutomationControlType());
                Assert.Same(listPeer, row.GetParent());
                Assert.True(AutomationPaths.Reaches(row, root));
            });

            // New items are listed again once their rows are prepared.
            list.ItemsSource = new[] { "Only rule" };
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["Only rule"], listPeer.GetChildren().Select(row => row.GetName()));
        }
        finally
        {
            NativeLiveRegionBridges.UseMacBridge = mac;
            window.Close();
        }

        // Without the macOS bridge the list keeps Avalonia's own peer and template children.
        NativeLiveRegionBridges.UseMacBridge = false;
        try { Assert.IsType<ListBoxAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(new CountedListBox())); }
        finally { NativeLiveRegionBridges.UseMacBridge = mac; }
    }

    /// <summary>
    /// VoiceOver moves its cursor to a dialog that opens or grows and asks to focus what it reached: the dialog card or
    /// its resize grip took the keyboard from the group chooser or the Discard button FileCat had just focused. Under the
    /// macOS bridge those requests leave the keyboard where it is while it is in the dialog.
    /// </summary>
    [AvaloniaFact]
    public void Under_the_macOS_bridge_the_dialog_card_and_grip_keep_the_keyboard_on_the_focused_field()
    {
        var host = new Grid();
        var window = new FocusWindow { Content = host, Width = 800, Height = 600 };
        window.Show();
        bool mac = NativeLiveRegionBridges.UseMacBridge;
        NativeLiveRegionBridges.UseMacBridge = true;
        var dialogs = new OverlayDialogService(host, () => null);
        try
        {
            var chooser = new ComboBox { ItemsSource = new[] { "20", "12" }, SelectedIndex = 0 };
            AutomationProperties.SetName(chooser, "Assignable group ID");
            _ = dialogs.ShowCustomAsync("Change group and mode", new StackPanel { Children = { chooser } },
                [new DialogButton("Cancel", "cancel", IsCancel: true)], initialFocus: chooser, resizable: true);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chooser.IsFocused);
            var card = host.GetVisualDescendants().OfType<DialogCard>().Single();
            var grip = card.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().Single(thumb => thumb.Name == "DialogResizeGrip");
            var cardPeer = ControlAutomationPeer.CreatePeerForElement(card);
            var gripPeer = ControlAutomationPeer.CreatePeerForElement(grip);
            Assert.Equal(AutomationControlType.Group, cardPeer.GetAutomationControlType());
            Assert.Equal(AutomationControlType.Thumb, gripPeer.GetAutomationControlType());

            // What VoiceOver asks when its cursor reaches the card or the grip.
            cardPeer.SetFocus();
            gripPeer.SetFocus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chooser.IsFocused);

            // Off the macOS bridge the request is carried out, as before.
            NativeLiveRegionBridges.UseMacBridge = false;
            gripPeer.SetFocus();
            Assert.True(grip.IsFocused);
        }
        finally
        {
            NativeLiveRegionBridges.UseMacBridge = mac;
            window.Close();
        }
    }

    /// <summary>
    /// The macOS layout notices replace Avalonia.Native's two methods only where the native classes and methods exist
    /// with the expected signatures. Without them, as in a headless process or on another system, nothing is replaced.
    /// </summary>
    [AvaloniaFact]
    public void Layout_notices_replace_nothing_without_Avalonia_Natives_methods() =>
        Assert.False(MacLayoutNotices.Install());

    [AvaloniaFact]
    public void Linux_attachment_reaches_a_field_inside_a_container_that_was_hidden()
    {
        var field = new TextBox { Text = "New folder" };
        var card = new Border { Child = field, IsVisible = false };
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { card } } };
        window.Show();
        try
        {
            var root = ControlAutomationPeer.CreatePeerForElement(window);
            var peer = ControlAutomationPeer.CreatePeerForElement(field);
            var cardPeer = ControlAutomationPeer.CreatePeerForElement(card);
            Assert.Same(cardPeer, peer.GetParent());
            Assert.Null(cardPeer.GetParent());
            card.IsVisible = true;
            Assert.Null(cardPeer.GetParent());
            var server = new FakeBridgeServer();
            var node = new FakeBridgeNode(server, root);
            server.Attached[root] = node;

            Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node)).Attach(root, peer);
            Assert.True(server.Attached.ContainsKey(peer));
            Assert.Same(root, server.Enumerated[0]);
            Assert.Same(cardPeer, server.Enumerated[^1]);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Linux_live_regions_announce_their_new_text_through_the_window_bridge()
    {
        var status = new TextBlock { Text = "Ready" };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { status } } };
        window.Show();
        try
        {
            Assert.False(DescendantFocusWindowAutomationPeer.HasAtSpi(window));
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var node = new FakeBridgeNode(new FakeBridgeServer(), root);
            root.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));
            Assert.True(DescendantFocusWindowAutomationPeer.HasAtSpi(window));
            LiveRegions.Watch(status);

            status.Text = "Cut 1 item to the clipboard";
            Dispatcher.UIThread.RunJobs();
            var polite = Assert.Single(node.EventObjectHandler.Signals);
            Assert.Equal("Announcement", polite.Member);
            Assert.Equal(string.Empty, polite.Body[0]);
            Assert.Equal(1, polite.Body[1]);
            Assert.Equal(0, polite.Body[2]);
            Assert.Equal("Cut 1 item to the clipboard", Assert.IsType<FakeVariant>(polite.Body[3]).Value);
            Assert.Empty(Assert.IsType<Dictionary<string, FakeVariant>>(polite.Body[4]));

            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
            status.Text = "The folder name is invalid";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, node.EventObjectHandler.Signals[^1].Body[1]);

            // A region that stopped being live, or an empty text, announces nothing.
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Off);
            status.Text = "Quiet change";
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            status.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, node.EventObjectHandler.Signals.Count);
            root.AtSpi = null;
            Assert.False(DescendantFocusWindowAutomationPeer.HasAtSpi(window));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_live_region_that_gains_text_while_hidden_speaks_once_when_shown()
    {
        var status = new TextBlock { IsVisible = false };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { status } } };
        window.Show();
        try
        {
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var node = new FakeBridgeNode(new FakeBridgeServer(), root);
            root.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));
            LiveRegions.Watch(status);
            string[] Spoken() => node.EventObjectHandler.Signals.Select(s => (string)Assert.IsType<FakeVariant>(s.Body[3]).Value).ToArray();
            // Looked up while hidden, the parent link stays empty once shown; NVDA drops events it cannot place.
            var statusPeer = ControlAutomationPeer.CreatePeerForElement(status);
            Assert.Null(statusPeer.GetParent());
            var parents = new List<AutomationPeer?>();
            statusPeer.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationElementIdentifiers.NameProperty && status.IsEffectivelyVisible) parents.Add(statusPeer.GetParent());
            };

            // A validation message gets its text, then is shown: heard once, after its layout.
            status.Text = "The name cannot be empty.";
            Assert.Empty(Spoken());
            status.IsVisible = true;
            Assert.Empty(Spoken());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["The name cannot be empty."], Spoken());
            var panel = ControlAutomationPeer.CreatePeerForElement((Control)window.Content!);
            Assert.Equal([panel], parents);
            status.Text = "The name is too long.";
            Assert.Equal(["The name cannot be empty.", "The name is too long."], Spoken());
            // Hiding and showing the same text, or changing it only while hidden and clearing it, says nothing new.
            status.IsVisible = false;
            status.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            status.IsVisible = false;
            status.Text = "Never shown.";
            status.Text = string.Empty;
            status.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, Spoken().Length);
            LiveRegions.Repeat(status);
            Assert.Equal(2, Spoken().Length);
            status.Text = "Shown again.";
            LiveRegions.Repeat(status);
            // Shown and changed in one step, as bindings may apply both: the final text, once.
            status.IsVisible = false;
            status.IsVisible = true;
            status.Text = "Changed as shown.";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["The name cannot be empty.", "The name is too long.", "Shown again.", "Shown again.", "Changed as shown."], Spoken());
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// I650: Avalonia.Native 12.1.4 puts a live element's new name into a dictionary when the name changes while the
    /// element is live, and an empty name ended FileCat with NSInvalidArgumentException. The subscriber below stands in
    /// for the native bridge: it subscribes after FileCat, as the bridge does when an accessibility client first reaches
    /// the element, and records what the bridge would read.
    /// </summary>
    [AvaloniaFact]
    public void Under_the_macOS_bridge_an_emptied_live_region_is_never_announced_and_keeps_its_own_setting()
    {
        var status = new TextBlock { Text = "Enter a valid modified time or clear the field." };
        var quiet = new TextBlock { Text = "Not live" };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { status, quiet } } };
        window.Show();
        bool mac = NativeLiveRegionBridges.UseMacBridge;
        NativeLiveRegionBridges.UseMacBridge = true;
        try
        {
            LiveRegions.Watch(status);
            Dispatcher.UIThread.RunJobs();
            var announced = new List<(AutomationLiveSetting Live, string Name)>();
            var peer = ControlAutomationPeer.CreatePeerForElement(status);
            peer.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationElementIdentifiers.NameProperty) announced.Add((peer.GetLiveSetting(), peer.GetName()));
            };

            status.Text = null; // a valid time clears the message
            status.Text = "Enter a valid creation time or clear the field.";
            status.Text = string.Empty;
            status.Text = "Applying changes. Follow progress in Operations.";
            quiet.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(announced, change => change.Live != AutomationLiveSetting.Off && change.Name.Length == 0);
            Assert.Equal(
                [(AutomationLiveSetting.Off, ""), (AutomationLiveSetting.Polite, "Enter a valid creation time or clear the field."),
                 (AutomationLiveSetting.Off, ""), (AutomationLiveSetting.Polite, "Applying changes. Follow progress in Operations.")],
                announced);
            // Only the emptying change itself was not live: the region keeps its own setting, empty or not.
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            status.Text = null;
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(quiet));
        }
        finally
        {
            NativeLiveRegionBridges.UseMacBridge = mac;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_dialog_live_result_prepared_before_attachment_speaks_when_its_window_is_shown()
    {
        var result = new TextBlock();
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        LiveRegions.Watch(result);
        result.Text = "1 of 2 shown · From: source/b.txt · To: target/reviewed_1.txt";
        var window = new FocusWindow { Width = 400, Height = 200,
            Content = new StackPanel { Children = { result } } };
        window.Show();
        try
        {
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var node = new FakeBridgeNode(new FakeBridgeServer(), root);
            root.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));
            Dispatcher.UIThread.RunJobs();
            var spoken = Assert.Single(node.EventObjectHandler.Signals);
            Assert.Equal("1 of 2 shown · From: source/b.txt · To: target/reviewed_1.txt",
                Assert.IsType<FakeVariant>(spoken.Body[3]).Value);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(node.EventObjectHandler.Signals);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_rejected_prompt_value_is_spoken_described_on_its_field_and_explained_again_on_Enter()
    {
        var host = new Grid();
        var window = new FocusWindow { Content = host, Width = 800, Height = 600 };
        window.Show();
        // As the app does, every control that becomes live is watched; only for this test.
        using var watch = AutomationProperties.LiveSettingProperty.Changed.AddClassHandler<Control>((control, _) => LiveRegions.Watch(control));
        var dialogs = new OverlayDialogService(host, () => null);
        try
        {
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var node = new FakeBridgeNode(new FakeBridgeServer(), root);
            root.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));
            var result = dialogs.PromptAsync(new PromptOptions("Quick filter", "Mask:")
            {
                Validate = t => t.Length == 0 ? "Enter a mask." : Core.Selection.Mask.TryParse(t, out _, out var error) ? null : error,
            });
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var box = host.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(box.IsFocused);
            (string, object)[] Spoken() => node.EventObjectHandler.Signals.Select(s => ((string)Assert.IsType<FakeVariant>(s.Body[3]).Value, s.Body[1])).ToArray();

            // Enter before typing anything shows and speaks why nothing happened.
            Assert.Empty(Spoken());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([("Enter a mask.", (object)2)], Spoken());
            Assert.Equal("Enter a mask.", AutomationProperties.GetHelpText(box));
            // TextBox reports a text change from the dispatcher.
            box.Text = "/";
            Dispatcher.UIThread.RunJobs();
            box.Text = "/a";
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            const string unclosed = "Unclosed regular expression in mask.";
            Assert.Equal([("Enter a mask.", (object)2), (unclosed, 2), (unclosed, 2)], Spoken());
            Assert.Equal(unclosed, AutomationProperties.GetHelpText(box));
            Assert.False(result.IsCompleted);

            box.Text = "*.txt";
            Dispatcher.UIThread.RunJobs();
            Assert.Null(AutomationProperties.GetHelpText(box));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("*.txt", Assert.IsType<PromptResult>(result.Result).Text);
            Assert.Equal(3, Spoken().Length);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Linux_hears_each_value_change_of_the_focused_slider_from_its_own_node()
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50 };
        var other = new Slider { Minimum = 0, Maximum = 100, Value = 10 };
        var window = new FocusWindow { Width = 400, Height = 200, Content = new StackPanel { Children = { slider, other } } };
        window.Show();
        try
        {
            var root = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var server = new FakeBridgeServer();
            var node = new FakeBridgeNode(server, root);
            server.Attached[root] = node;
            root.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));
            slider.Focus();
            Dispatcher.UIThread.RunJobs();
            var sliderNode = server.Attached[ControlAutomationPeer.CreatePeerForElement(slider)];

            slider.Value = 51;
            Assert.Equal([("accessible-value", (object)51.0)], sliderNode.EventObjectHandler.PropertyChanges);
            // Only the focused element is followed.
            other.Value = 20;
            Assert.Single(sliderNode.EventObjectHandler.PropertyChanges);
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            slider.Value = 52;
            Assert.Single(sliderNode.EventObjectHandler.PropertyChanges);
        }
        finally { window.Close(); }
    }
    [AvaloniaFact]
    public void Every_main_window_notification_is_announced_including_the_first_and_an_error_after_a_notice()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var texts = new[] { "NotificationInfoText", "NotificationErrorText" }.Select(name => window.FindControl<SelectableTextBlock>(name)!).ToArray();
            // The UI Automation and macOS bridges speak every name change of a live element: one per notice.
            int liveChanges = 0;
            foreach (var text in texts)
            {
                LiveRegions.Watch(text);
                var textPeer = ControlAutomationPeer.CreatePeerForElement(text);
                textPeer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && textPeer.GetLiveSetting() != AutomationLiveSetting.Off) liveChanges++;
                };
            }
            var peer = Assert.IsType<DescendantFocusWindowAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(window));
            var node = new FakeBridgeNode(new FakeBridgeServer(), peer);
            peer.AtSpi = Assert.IsType<AtSpiBridge>(AtSpiBridge.ForNode(node));

            vm.Notify(LocalizedText.Rendered("First notice"), false);
            Dispatcher.UIThread.RunJobs();
            vm.Notify(LocalizedText.Rendered("Then an error"), true);
            Dispatcher.UIThread.RunJobs();
            vm.Notify(LocalizedText.Rendered("A notice again"), false);
            Dispatcher.UIThread.RunJobs();
            // A repeated notice keeps its text but is still a new event for the listener.
            vm.Notify(LocalizedText.Rendered("A notice again"), false);
            Dispatcher.UIThread.RunJobs();
            var spoken = node.EventObjectHandler.Signals.Select(s => (Assert.IsType<FakeVariant>(s.Body[3]).Value, s.Body[1])).ToArray();
            Assert.Equal(new (object, object)[] { ("First notice", 1), ("Then an error", 2), ("A notice again", 1), ("A notice again", 1) }, spoken);
            Assert.Equal(4, liveChanges);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Main_window_reports_file_rows_and_dialog_fields_as_the_focused_element()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var listing = vm.ActiveTab!.Listing;
            await FileListFixture.Wait(() => listing.State == ListingState.Complete && listing.VisibleCount == 3);
            var provider = Root(window);
            Assert.IsType<DescendantFocusWindowAutomationPeer>(provider);
            var reported = new List<AutomationPeer?>();
            provider.FocusChanged += (_, _) => reported.Add(provider.GetFocus());
            window.ActiveList!.Focus();
            listing.SetFocus(1);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("a.txt", provider.GetFocus()!.GetName());

            window.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("b.txt", reported[^1]!.GetName());
            Assert.True(listing.IsMarked(listing.GetStoreIndex(1)));

            vm.Execute(CommandIds.MakeDirectory);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await FileListFixture.Wait(() => dialogs.IsOpen);
            Dispatcher.UIThread.RunJobs();
            var field = Assert.IsAssignableFrom<AutomationPeer>(provider.GetFocus());
            Assert.Equal(AutomationControlType.Edit, field.GetAutomationControlType());
            Assert.True(field.HasKeyboardFocus());
            Assert.Same(field, reported[^1]);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await FileListFixture.Wait(() => !dialogs.IsOpen);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("b.txt", provider.GetFocus()!.GetName());
            Assert.Equal("b.txt", reported[^1]!.GetName());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static IRootProvider Root(Window window) =>
        Assert.IsAssignableFrom<IRootProvider>(ControlAutomationPeer.CreatePeerForElement(window));

    private static FileListAutomationPeer ListPeer(FileListControl list) =>
        Assert.IsType<FileListAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(list));

    private sealed class FocusWindow : Window
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new DescendantFocusWindowAutomationPeer(this);
    }

    /// <summary>
    /// Does what Avalonia's macOS bridge does with the peers it has native elements for, from the window down: lists a
    /// peer's children again as soon as they change, and gives each listed child its own element.
    /// </summary>
    private sealed class NativeElementsStandIn
    {
        private readonly HashSet<AutomationPeer> _elements = new(ReferenceEqualityComparer.Instance);

        public NativeElementsStandIn(AutomationPeer root) => Add(root);

        private void Add(AutomationPeer peer)
        {
            if (!_elements.Add(peer)) return;
            peer.ChildrenChanged += (_, _) =>
            {
                foreach (var child in peer.GetChildren()) Add(child);
            };
        }
    }

    /// <summary>Stands in for Avalonia's internal AT-SPI server with the same member shapes.</summary>
    private sealed class FakeBridgeServer
    {
        public Dictionary<AutomationPeer, FakeBridgeNode> Attached { get; } = new(ReferenceEqualityComparer.Instance);
        public List<AutomationPeer> Enumerated { get; } = [];
        internal FakeBridgeNode? TryGetAttachedNode(AutomationPeer? peer) =>
            peer is not null && Attached.TryGetValue(peer, out var node) ? node : null;
    }

    private sealed class FakeBridgeNode(FakeBridgeServer server, AutomationPeer peer)
    {
        public FakeBridgeServer Server { get; } = server;
        internal FakeEventHandler EventObjectHandler { get; } = new();

        internal IReadOnlyList<FakeBridgeNode> EnsureChildren()
        {
            Server.Enumerated.Add(peer);
            var children = new List<FakeBridgeNode>();
            foreach (var child in peer.GetChildren())
            {
                if (!Server.Attached.TryGetValue(child, out var node)) Server.Attached[child] = node = new FakeBridgeNode(Server, child);
                children.Add(node);
            }
            return children;
        }
    }

    /// <summary>The event handler's member shapes: a private signal emitter and a variant-typed public signal.</summary>
    private sealed class FakeEventHandler
    {
        internal List<(string Member, object[] Body)> Signals { get; } = [];
        internal List<(string Property, object Value)> PropertyChanges { get; } = [];
        public void EmitPropertyChangeSignal(string propertyName, FakeVariant value) => PropertyChanges.Add((propertyName, value.Value));
        private void EmitSignal(string member, params object[] body) => Signals.Add((member, body));
    }

    private sealed class FakeVariant(object value)
    {
        public object Value { get; } = value;
    }
}
