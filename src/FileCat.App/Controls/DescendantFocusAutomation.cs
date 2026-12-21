using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FileCat.App.Controls;

/// <summary>A focused control whose keyboard focus rests on one of its own virtual item peers.</summary>
internal interface IFocusedDescendantPeer
{
    /// <summary>The focused item while the control has keyboard focus; otherwise null.</summary>
    AutomationPeer? FocusedDescendant { get; }

    /// <summary>Raised after the focused item may have changed while the control kept keyboard focus.</summary>
    event EventHandler? FocusedDescendantChanged;
}

/// <summary>
/// Avalonia reports the focused control as a window's focused element. A virtualized list keeps keyboard focus
/// on itself while its focused row changes, so a screen reader announced the list once and then nothing while the
/// user moved between files. This root reports the focused row instead and raises the native focus change whenever
/// that row changes: UI Automation focus on Windows, the focused-element notification on macOS and AT-SPI focus on
/// Linux. Neither Avalonia's AT-SPI nor its Windows bridge announces focus when a window becomes active, so on
/// Linux and Windows the current focus is announced again after activation.
/// </summary>
internal sealed class DescendantFocusWindowAutomationPeer : WindowAutomationPeer, IRootProvider
{
    private sealed class AtSpiState { internal bool Attached; }
    private static readonly ConditionalWeakTable<Window, AtSpiState> NativeAtSpi = new();
    private readonly Window _window;
    private EventHandler? _focusChanged;
    private IFocusedDescendantPeer? _owner;
    private AutomationPeer? _reported;
    private AutomationPeer? _valueSource;

    public DescendantFocusWindowAutomationPeer(Window owner) : base(owner)
    {
        _window = owner;
        base.FocusChanged += OnControlFocusChanged;
        owner.Activated += OnActivated;
        // A list can already own keyboard focus when this peer is first requested.
        TrackOwner();
        _reported = ResolveFocus();
    }

    /// <summary>This window's AT-SPI bridge on Linux, from the bridge's own subscription to its focus.</summary>
    private AtSpiBridge? _atSpi;
    internal AtSpiBridge? AtSpi
    {
        get => _atSpi;
        set
        {
            _atSpi = value;
            NativeAtSpi.GetValue(_window, static _ => new AtSpiState()).Attached = value is not null;
        }
    }

    // A row peer can be created while this root peer is still constructing.
    // Querying CreatePeerForElement(window) from that row recursively creates
    // another root and row; read only the state of an already attached bridge.
    internal static bool HasAtSpi(Window window) =>
        NativeAtSpi.TryGetValue(window, out var state) && state.Attached;

    AutomationPeer? IRootProvider.GetFocus() => ResolveFocus();
    AutomationPeer? IRootProvider.GetPeerFromPoint(Point p) => GetPeerFromPoint(p);
    ITopLevelImpl? IRootProvider.PlatformImpl => PlatformImpl;

    event EventHandler? IRootProvider.FocusChanged
    {
        add
        {
            _focusChanged += value;
            if (AtSpiBridge.TryCreate(value) is { } bridge) AtSpi = bridge;
        }
        remove
        {
            _focusChanged -= value;
            if (AtSpi?.IsFor(value) == true) AtSpi = null;
        }
    }

    internal AutomationPeer? ResolveFocus()
    {
        var focus = GetFocus();
        return focus is IFocusedDescendantPeer { FocusedDescendant: { } item } ? item : focus;
    }

    private void OnControlFocusChanged(object? sender, EventArgs e)
    {
        TrackOwner();
        // Avalonia raised a native focus change for every focused-control change; keep doing so.
        Report(always: true);
    }

    private void TrackOwner()
    {
        var owner = GetFocus() as IFocusedDescendantPeer;
        if (ReferenceEquals(owner, _owner)) return;
        if (_owner is not null) _owner.FocusedDescendantChanged -= OnDescendantChanged;
        _owner = owner;
        if (owner is not null) owner.FocusedDescendantChanged += OnDescendantChanged;
    }

    private void OnDescendantChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _owner)) Report(always: false);
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsMacOS()) return;
        // After Avalonia's own window activation signals, so the screen reader has an active window to present focus in.
        Dispatcher.UIThread.Post(() =>
        {
            if (Owner.IsActive) Report(always: true);
        }, DispatcherPriority.Background);
    }

    private void Report(bool always)
    {
        var focus = ResolveFocus();
        if (!always && ReferenceEquals(focus, _reported)) return;
        _reported = focus;
        AtSpi?.Attach(this, focus);
        // VoiceOver ignores a focused element whose parents do not lead to its window (see NativeLiveRegionBridges.Relink).
        if (NativeLiveRegionBridges.UseMacBridge && focus is not null && !ReferenceEquals(focus, this))
            NativeLiveRegionBridges.Relink(this, focus);
        TrackValue(focus);
        _focusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A focused slider's value changes are what screen readers speak as it moves, and Avalonia's AT-SPI bridge emits
    /// none: on Linux each change of the focused element's range value is sent from its own node.
    /// </summary>
    private void TrackValue(AutomationPeer? focus)
    {
        if (ReferenceEquals(focus, _valueSource)) return;
        if (_valueSource is not null) _valueSource.PropertyChanged -= OnFocusedPropertyChanged;
        _valueSource = focus;
        if (focus is not null) focus.PropertyChanged += OnFocusedPropertyChanged;
    }

    private void OnFocusedPropertyChanged(object? sender, AutomationPropertyChangedEventArgs e)
    {
        if (e.Property == RangeValuePatternIdentifiers.ValueProperty && e.NewValue is double value && sender is AutomationPeer peer)
            AtSpi?.ValueChanged(peer, value);
    }
}

/// <summary>
/// Avalonia's AT-SPI bridge names an element without an accessible name after its class, so Orca announced
/// "VisualLayerManager, Grid, Border, DockPanel" before every focused file or dialog field. Layout containers lost
/// that fallback first; the 1.2.0 RC rehearsal (18 December 2026) still found it on unnamed text ("TextBlock",
/// "AccessText"), fields ("TextBox"), icons, shapes and images, scroll, item, tab and spin hosts, popups, validation
/// wrappers, Avalonia's internal "WindowChrome" and FileCat's own views ("PanelView", "OperationsView"). A class name
/// is never a name a user can act on, so on Linux no element falls back to one: a named element keeps its name.
/// Avalonia's popup peer alone reports "Popup" whatever the override says; a closed popup is not spoken.
/// </summary>
internal static class AtSpiLayoutNames
{
    internal static void Install(Application application)
    {
        if (!OperatingSystem.IsLinux()) return;
        application.Styles.Add(Style());
    }

    /// <summary>The style that leaves every element no class name (tests apply it to a window of their own).</summary>
    internal static Style Style() =>
        new(s => s.Is<Control>()) { Setters = { new Setter(AutomationProperties.ClassNameOverrideProperty, string.Empty) } };
}

/// <summary>
/// Screen readers said nothing when Up or Down changed the value of a closed combo box (Orca while choosing an archive
/// format, NVDA while choosing password protection): neither Avalonia's AT-SPI bridge nor its UI Automation bridge
/// raises an event for that change. For a focused, closed combo box, Linux gets the new value as a polite announcement
/// from its window, and Windows gets UI Automation's value-changed event for the box, which NVDA speaks as it does for a
/// native combo box. Programmatic changes to a combo box without keyboard focus stay silent, and an open list is left to
/// the screen readers' own item focus announcements.
/// </summary>
internal static class ComboBoxAnnouncements
{
    private static int s_installed;

    internal static void Install()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        if (Interlocked.Exchange(ref s_installed, 1) != 0) return;
        Avalonia.Controls.Primitives.SelectingItemsControl.SelectionChangedEvent.AddClassHandler<ComboBox>((box, e) =>
        {
            if (!box.IsKeyboardFocusWithin || box.IsDropDownOpen || e.AddedItems.Count == 0) return;
            if (Text(box.SelectionBoxItem ?? e.AddedItems[0]) is not { } text) return;
            if (OperatingSystem.IsWindows())
                UiaValueChanges.Raise(ControlAutomationPeer.CreatePeerForElement(box), e.RemovedItems.Count > 0 ? Text(e.RemovedItems[0]) : null, text);
            else if (TopLevel.GetTopLevel(box) is Window window &&
                     ControlAutomationPeer.CreatePeerForElement(window) is DescendantFocusWindowAutomationPeer { AtSpi: { } bridge })
                bridge.Announce(text, AutomationLiveSetting.Polite);
        });
    }

    /// <summary>
    /// Every chooser in FileCat lists strings or records that name themselves; a control or an object without its own
    /// text (only its type name) is not announced rather than read out as a type name.
    /// </summary>
    private static string? Text(object? item) =>
        item is null or Control || item.ToString() is not { } text || string.IsNullOrWhiteSpace(text) || text == item.GetType().ToString()
            ? null : text;
}

/// <summary>
/// Screen readers hear a live region only when a platform bridge raises its live-region event, and each of
/// Avalonia's bridges did so only for an element an assistive client had already visited: the Windows bridge creates
/// an element's UI Automation node, and the macOS bridge its native element, on first visit, while the AT-SPI bridge
/// has no live regions at all. Notices, Find results and validation errors were therefore silent until a reader
/// happened to visit them. When a live control is attached to a window, this makes the bridge track it: Windows gets
/// the element's node, macOS gets native elements from the window down to it once the attachment is complete, and on
/// Linux each name change is sent as an AT-SPI announcement from the window. A validation message typically gets its
/// new text just before it is shown, so text that changed while its control was hidden is spoken once the shown
/// control is laid out.
/// </summary>
internal static class LiveRegions
{
    /// <summary>
    /// A watched control's peer, whether its text changed while hidden, whether it was just shown, and the live setting
    /// held Off while the change that emptied its name is raised (with the property that changed).
    /// </summary>
    private sealed class Region(AutomationPeer peer)
    {
        public AutomationPeer Peer { get; } = peer;
        public bool Deferred;
        public bool Showing;
        public IDisposable? Silence;
        public AvaloniaProperty? SilencedBy;
    }

    private static readonly ConditionalWeakTable<Control, Region> s_watched = [];
    private static int s_emptyNameGuard;
    /// <summary>Set while this class switches a live setting itself; the control's own setting is unchanged.</summary>
    [ThreadStatic] private static bool t_silencing;

    internal static void Install()
    {
        GuardEmptyNames();
        AutomationProperties.LiveSettingProperty.Changed.AddClassHandler<Control>((control, _) => Watch(control));
    }

    /// <summary>Tracks the control while it is live; its live setting may be switched later.</summary>
    internal static void Watch(Control control)
    {
        if (t_silencing) return;
        GuardEmptyNames();
        if (!s_watched.TryGetValue(control, out var region))
        {
            region = new Region(ControlAutomationPeer.CreatePeerForElement(control));
            s_watched.Add(control, region);
            var watched = region;
            control.AttachedToVisualTree += (_, _) =>
            {
                // Avalonia raises this while it attaches a subtree, before the subtree's root is told its new visual
                // parent. The macOS bridge walks up the parents, so tracking now linked that root to its parent just
                // before Avalonia dropped the link for good: every control in an in-window dialog's body lost its
                // window, and VoiceOver did not follow Tab into the body. The macOS bridge waits for the attachment.
                if (NativeLiveRegionBridges.UseMacBridge)
                    Dispatcher.UIThread.Post(() => Track(control, watched.Peer), DispatcherPriority.Loaded);
                else Track(control, watched.Peer);
                // A dialog can prepare its first result before being attached.
                // Its name change was deferred while it had no window; publish
                // the final text after its native element has a visible parent.
                if (watched.Deferred && control.IsEffectivelyVisible) Shown(control, watched);
            };
            // Subscribed after the peer was created, so this runs after the peer's own handler of the same change.
            control.PropertyChanged += (_, e) =>
            {
                if (ReferenceEquals(e.Property, watched.SilencedBy)) Unsilence(watched);
                if (e.Property == Visual.IsVisibleProperty && control.IsVisible) Shown(control, watched);
            };
            region.Peer.PropertyChanged += (_, e) => OnNameChanged(control, watched, e);
        }
        Track(control, region.Peer);
    }

    /// <summary>
    /// Avalonia.Native 12.1.4 announces a live element's new name by putting it into a dictionary without checking it, and
    /// an empty name reaches it as nil: a live text whose text was cleared, such as the validation message of Change
    /// attributes and times once a typed time became valid, ended FileCat with NSInvalidArgumentException ("attempt to
    /// insert nil object") while an accessibility client was active (I650; fixed upstream in Avalonia 12.1.5 by
    /// AvaloniaUI/Avalonia#22463). FileCat's live regions are text blocks, apart from one read-only text box, and Avalonia
    /// raises a name change for a text block's text only (a text box's text is a value change, which is never announced
    /// this way). Under the macOS bridge, a watched live text whose name becomes empty therefore reads as not live
    /// while that change is raised: this class handler runs before the text block's own property-changed event, from
    /// which its automation peer raises the name change the bridge acts on, and the control's handler in
    /// <see cref="Watch"/> restores the setting after the peer's. The Off value is held at animation priority, so the
    /// control's own setting never changes and an empty name is simply not announced.
    /// </summary>
    private static void GuardEmptyNames()
    {
        if (Interlocked.Exchange(ref s_emptyNameGuard, 1) != 0) return;
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((block, e) => SilenceEmptyName(block, e.Property));
    }

    private static void SilenceEmptyName(Control control, AvaloniaProperty changed)
    {
        if (!NativeLiveRegionBridges.UseMacBridge || !s_watched.TryGetValue(control, out var region)) return;
        // Left over only if an earlier change's event never reached the control's handler; this change decides anew.
        if (region.Silence is not null) Unsilence(region);
        if (region.Peer.GetLiveSetting() == AutomationLiveSetting.Off || region.Peer.GetName().Length > 0) return;
        t_silencing = true;
        try { region.Silence = control.SetValue(AutomationProperties.LiveSettingProperty, AutomationLiveSetting.Off, BindingPriority.Animation); }
        finally { t_silencing = false; }
        region.SilencedBy = region.Silence is null ? null : changed;
    }

    private static void Unsilence(Region region)
    {
        var silence = region.Silence;
        region.Silence = null;
        region.SilencedBy = null;
        t_silencing = true;
        try { silence?.Dispose(); }
        finally { t_silencing = false; }
    }

    /// <summary>Speaks the control's current text again, as for Enter on a value its message rejects.</summary>
    internal static void Repeat(Control control)
    {
        Watch(control);
        if (!control.IsEffectivelyVisible || !s_watched.TryGetValue(control, out var region)) return;
        if (region.Showing) region.Deferred = true;
        else if (Text(region) is { } text) region.Peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, string.Empty, text);
    }

    private static void Track(Control control, AutomationPeer peer)
    {
        if (AutomationProperties.GetLiveSetting(control) == AutomationLiveSetting.Off ||
            TopLevel.GetTopLevel(control) is not Window window)
            return;
        if (NativeLiveRegionBridges.UseMacBridge) NativeLiveRegionBridges.TrackOnMac(ControlAutomationPeer.CreatePeerForElement(window), peer);
        else if (OperatingSystem.IsWindows()) NativeLiveRegionBridges.TrackOnWindows(peer);
    }

    private static string? Text(Region region) =>
        region.Peer.GetLiveSetting() != AutomationLiveSetting.Off && region.Peer.GetName() is { Length: > 0 } text ? text : null;

    private static void Shown(Control control, Region region)
    {
        if (region.Showing) return;
        region.Showing = true;
        // After layout, as for notifications: NVDA ignored the live element of a message shown a moment before, and
        // the bridges list a control only once it is visible (macOS gets its native element then).
        Dispatcher.UIThread.Post(() =>
        {
            region.Showing = false;
            if (!region.Deferred) return;
            region.Deferred = false;
            if (!control.IsEffectivelyVisible || Text(region) is not { } text) return;
            Link(control, region);
            Track(control, region.Peer);
            region.Peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, string.Empty, text);
        }, DispatcherPriority.Background);
    }

    private static void OnNameChanged(Control control, Region region, AutomationPropertyChangedEventArgs e)
    {
        if (e.Property != AutomationElementIdentifiers.NameProperty || Text(region) is not { } text) return;
        // A change while shown is the platform bridges' own event, raised as it happens; deferring it would repeat it.
        if (!control.IsEffectivelyVisible || TopLevel.GetTopLevel(control) is not Window)
        {
            region.Deferred = true;
            return;
        }
        // Runs before the bridges' own handlers, so their event already carries the restored link.
        Link(control, region);
        // Acts only for a window with an AT-SPI bridge, which exists on Linux.
        if (TopLevel.GetTopLevel(control) is Window window &&
            ControlAutomationPeer.CreatePeerForElement(window) is DescendantFocusWindowAutomationPeer { AtSpi: { } bridge })
            bridge.Announce(text, region.Peer.GetLiveSetting());
    }

    /// <summary>
    /// A peer whose parent was looked up while its control or an ancestor was hidden keeps that empty link once shown
    /// (Avalonia caches it as known), and UI Automation, NVDA with it, drops the event of an element it cannot place in its
    /// window by walking up its parents. The gap can be anywhere above the live element: the operation strip is hidden
    /// until the first operation, so its archive phases went unheard although the phase text's own parent was set.
    /// Listing the children from the window down links every control on the path again.
    /// </summary>
    private static void Link(Control control, Region region)
    {
        if (TopLevel.GetTopLevel(control) is not Window window) return;
        var root = ControlAutomationPeer.CreatePeerForElement(window);
        if (AutomationPaths.Reaches(region.Peer, root)) return;
        foreach (var ancestor in AutomationPaths.FromWindow(root, region.Peer) ?? [])
            ancestor.GetChildren();
    }
}

/// <summary>
/// The two bridge members live regions need on Windows and macOS. Windows: Avalonia's public
/// <c>AutomationNode.GetOrCreate</c> on its internal UI Automation node type, which subscribes the node to the peer.
/// macOS: the protected <c>ControlAutomationPeer.InvalidateChildren</c>, whose children change makes the native
/// bridge create elements for a peer's children; applied from the window down, it creates the live element, and
/// applied to one ancestor, it restores that ancestor's links to its children (<see cref="Relink"/>). Each disables
/// itself if its member is missing or fails, leaving Avalonia's unmodified behavior.
/// </summary>
internal static class NativeLiveRegionBridges
{
    internal const string UiaNodeType = "Avalonia.Win32.Automation.AutomationNode, Avalonia.Win32.Automation";
    internal const string UiaNodeMethod = "GetOrCreate";
    internal const string InvalidateChildrenMethod = "InvalidateChildren";
    private static readonly Lazy<MethodInfo?> s_uiaNode = new(() => UiaNodeMember(Type.GetType(UiaNodeType)));
    private static readonly MethodInfo? s_invalidateChildren = InvalidateChildrenMember();
    private static bool s_uiaDisabled, s_macDisabled, s_relinkDisabled;

    /// <summary>Whether the macOS bridge serves this process; tests switch it on to run that route on any system.</summary>
    internal static bool UseMacBridge { get; set; } = OperatingSystem.IsMacOS();

    /// <summary>
    /// Restores the parent links between a peer and its window; true when the peer's parents then lead to the window.
    /// Avalonia links a peer to its parent only while that parent lists its children anew, and drops the link when the
    /// peer's control gets a new visual parent. A parent that listed the control before the drop (a walk up the parents
    /// during the control's attachment) or a lookup while an ancestor was hidden leaves the peer without a parent while
    /// its parent still lists it. On macOS every element below such a peer reported a parent chain ending at the
    /// application, no window and an empty frame, and VoiceOver ignored focus on it. Each ancestor whose child on the
    /// window's path has lost its link lists its children anew, which links them all to it again.
    /// </summary>
    internal static bool Relink(AutomationPeer root, AutomationPeer peer)
    {
        if (s_relinkDisabled) return false;
        try
        {
            if (AutomationPaths.Reaches(peer, root)) return true;
            if (s_invalidateChildren is not { } invalidate) throw new MissingMethodException(nameof(ControlAutomationPeer), InvalidateChildrenMethod);
            if (AutomationPaths.FromWindow(root, peer) is not { } path) return false;
            path.Add(peer);
            for (int i = 1; i < path.Count; i++)
            {
                if (ReferenceEquals(path[i].GetParent(), path[i - 1]) || path[i - 1] is not ControlAutomationPeer parent) continue;
                invalidate.Invoke(parent, null);
                parent.GetChildren();
            }
            return AutomationPaths.Reaches(peer, root);
        }
        catch (Exception ex)
        {
            s_relinkDisabled = true;
            Core.Diagnostics.AppLog.Warn("Focus links on macOS fall back to Avalonia's default behavior: " + (ex.InnerException?.Message ?? ex.Message));
            return false;
        }
    }

    internal static MethodInfo? UiaNodeMember(Type? nodeType) =>
        nodeType?.GetMethod(UiaNodeMethod, BindingFlags.Public | BindingFlags.Static, [typeof(AutomationPeer)]) is { } method &&
        method.ReturnType == nodeType ? method : null;

    internal static MethodInfo? InvalidateChildrenMember() =>
        typeof(ControlAutomationPeer).GetMethod(InvalidateChildrenMethod, BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes);

    /// <summary>Creates the peer's UI Automation node, so its live-region event is raised; returns the node.</summary>
    internal static object? TrackOnWindows(AutomationPeer peer)
    {
        if (s_uiaDisabled) return null;
        try
        {
            if (s_uiaNode.Value is not { } getOrCreate) throw new MissingMethodException(UiaNodeType, UiaNodeMethod);
            return getOrCreate.Invoke(null, [peer]);
        }
        catch (Exception ex)
        {
            s_uiaDisabled = true;
            Core.Diagnostics.AppLog.Warn("Live regions on Windows fall back to Avalonia's default behavior: " + (ex.InnerException?.Message ?? ex.Message));
            return null;
        }
    }

    /// <summary>Refreshes children from the window down to the live peer, so the native bridge creates its element.</summary>
    internal static void TrackOnMac(AutomationPeer root, AutomationPeer peer)
    {
        if (s_macDisabled) return;
        try
        {
            if (s_invalidateChildren is not { } invalidate) throw new MissingMethodException(nameof(ControlAutomationPeer), InvalidateChildrenMethod);
            // A layer the native bridge does not expose has no native element; refreshing it does nothing.
            foreach (var ancestor in AutomationPaths.FromWindow(root, peer) ?? [])
                if (ancestor is ControlAutomationPeer control) invalidate.Invoke(control, null);
        }
        catch (Exception ex)
        {
            s_macDisabled = true;
            Core.Diagnostics.AppLog.Warn("Live regions on macOS fall back to Avalonia's default behavior: " + (ex.InnerException?.Message ?? ex.Message));
        }
    }
}

/// <summary>
/// UI Automation's value-changed event, which Avalonia 12.1's Windows bridge never raises: its map from Avalonia's
/// automation properties to UI Automation's has no entry for the value. The event is raised for a peer's node through
/// the bridge's own <c>UiaCoreProviderApi.UiaRaiseAutomationPropertyChangedEvent</c>; it disables itself if that member is
/// missing or fails, leaving Avalonia's unmodified behavior.
/// </summary>
internal static class UiaValueChanges
{
    internal const string ApiType = "Avalonia.Win32.Automation.Interop.UiaCoreProviderApi, Avalonia.Win32.Automation";
    internal const string RaiseMethod = "UiaRaiseAutomationPropertyChangedEvent";
    /// <summary>UIA_ValueValuePropertyId.</summary>
    internal const int ValuePropertyId = 30045;
    private static readonly Lazy<MethodInfo?> s_raise = new(() => RaiseMember(Type.GetType(ApiType)));
    private static bool s_disabled;

    /// <summary>Sees each raised event: the node, the previous value, the value and UI Automation's result (tests).</summary>
    internal static Action<object, string?, string?, int>? Raised { get; set; }

    /// <summary>The raise function, if it still takes a provider interface, the property id and two values.</summary>
    internal static MethodInfo? RaiseMember(Type? api) =>
        api?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).FirstOrDefault(method =>
            method.Name == RaiseMethod && method.ReturnType == typeof(int) &&
            method.GetParameters() is [{ ParameterType.IsInterface: true }, { ParameterType: var id }, { ParameterType: var previous }, { ParameterType: var value }] &&
            id == typeof(int) && previous == typeof(object) && value == typeof(object));

    /// <summary>Raises the value change from the peer's node, which the bridge creates if no client has reached it yet.</summary>
    internal static void Raise(AutomationPeer peer, string? previous, string? value)
    {
        if (s_disabled) return;
        try
        {
            if (s_raise.Value is not { } raise) throw new MissingMethodException(ApiType, RaiseMethod);
            if (NativeLiveRegionBridges.TrackOnWindows(peer) is not { } node) return;
            int result = (int)raise.Invoke(null, [node, ValuePropertyId, previous, value])!;
            Raised?.Invoke(node, previous, value, result);
            if (result < 0) Core.Diagnostics.AppLog.Warn($"UI Automation did not take a value change (0x{result:X8}).");
        }
        catch (Exception ex)
        {
            s_disabled = true;
            Core.Diagnostics.AppLog.Warn("Value changes on Windows fall back to Avalonia's default behavior: " + (ex.InnerException?.Message ?? ex.Message));
        }
    }
}

/// <summary>
/// Reaches two parts of Avalonia 12.1's AT-SPI bridge that FileCat needs but Avalonia does not expose. Focus: the
/// bridge emits focus only for a node that an assistive client has already reached by enumerating children, and Orca
/// does not enumerate a window before it waits for focus, so before a focus change is raised the bridge's own child
/// enumeration attaches each node from the window to the focused peer. Announcements: the bridge never emits AT-SPI
/// announcements, so a live region's text is sent as one from the window's node. Only the members named below are
/// used, found on the actual subscriber of the window's focus event; each capability disables itself if a member is
/// missing or fails, leaving Avalonia's unmodified behavior. The first window's bridge also gives the application
/// object the desktop as its parent (<see cref="AtSpiApplicationParent"/>).
/// </summary>
internal sealed class AtSpiBridge
{
    internal const string RootNodeType = "Avalonia.FreeDesktop.AtSpi.RootAtSpiNode";
    internal const string ServerProperty = "Server";
    internal const string AttachedNodeMethod = "TryGetAttachedNode";
    internal const string EnsureChildrenMethod = "EnsureChildren";
    internal const string EventHandlerProperty = "EventObjectHandler";
    internal const string EmitSignalMethod = "EmitSignal";
    internal const string PropertyChangeMethod = "EmitPropertyChangeSignal";
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static bool s_reported;
    private readonly object _root;
    private readonly object _server;
    private readonly MethodInfo _attachedNode;
    private readonly MethodInfo _ensureChildren;
    private readonly AnnouncementMembers? _announce;
    private bool _focusDisabled, _announceDisabled, _valueDisabled;

    private AtSpiBridge(object root, object server, MethodInfo attachedNode, MethodInfo ensureChildren, AnnouncementMembers? announce)
    {
        _root = root;
        _server = server;
        _attachedNode = attachedNode;
        _ensureChildren = ensureChildren;
        _announce = announce;
    }

    internal static AtSpiBridge? TryCreate(Delegate? subscriber) =>
        OperatingSystem.IsLinux() && subscriber?.Target is { } root && root.GetType().FullName == RootNodeType ? ForNode(root) : null;

    /// <summary>A bridge for one window's node; null if the node lacks the members expected for focus.</summary>
    internal static AtSpiBridge? ForNode(object root)
    {
        try
        {
            if (Members(root.GetType()) is not var (server, attachedNode, ensureChildren) ||
                server.GetValue(root) is not { } instance)
            {
                Disable("the bridge members expected for Avalonia 12.1 were not found");
                return null;
            }
            // Avalonia builds a window's node while it adds the window, so for the first window this runs before the
            // application is embedded.
            AtSpiApplicationParent.Apply(instance);
            var announce = Announcements(root.GetType());
            if (announce is null) Disable("the bridge has no announcement members");
            return new AtSpiBridge(root, instance, attachedNode, ensureChildren, announce);
        }
        catch (Exception ex)
        {
            Disable(ex.Message);
            return null;
        }
    }

    /// <summary>The focus members, or null when this Avalonia version does not provide them as expected.</summary>
    internal static (PropertyInfo Server, MethodInfo AttachedNode, MethodInfo EnsureChildren)? Members(Type rootNodeType)
    {
        var server = rootNodeType.GetProperty(ServerProperty, Instance);
        var ensureChildren = Find(rootNodeType, EnsureChildrenMethod, Type.EmptyTypes);
        var attachedNode = server is null ? null : Find(server.PropertyType, AttachedNodeMethod, [typeof(AutomationPeer)]);
        if (server is null || ensureChildren is null || attachedNode is null ||
            !attachedNode.ReturnType.IsAssignableFrom(rootNodeType) ||
            ensureChildren.ReturnType.GetInterface("System.Collections.IEnumerable") is null)
            return null;
        return (server, attachedNode, ensureChildren);
    }

    internal sealed record AnnouncementMembers(PropertyInfo Handler, MethodInfo Emit, MethodInfo PropertyChange, ConstructorInfo Variant, Type Properties);

    /// <summary>The announcement members, or null when this Avalonia version does not provide them as expected.</summary>
    internal static AnnouncementMembers? Announcements(Type rootNodeType)
    {
        PropertyInfo? handler = null;
        for (var t = rootNodeType; t is not null && handler is null; t = t.BaseType)
            handler = t.GetProperty(EventHandlerProperty, Instance | BindingFlags.DeclaredOnly);
        if (handler is null) return null;
        var emit = Find(handler.PropertyType, EmitSignalMethod, [typeof(string), typeof(object[])]);
        var propertyChange = handler.PropertyType.GetMethods(Instance)
            .FirstOrDefault(m => m.Name == PropertyChangeMethod && m.GetParameters() is [{ ParameterType: var name }, _] && name == typeof(string));
        var variantType = propertyChange?.GetParameters()[1].ParameterType;
        var variant = variantType?.GetConstructor(Instance, [typeof(object)]);
        if (emit is null || propertyChange is null || variantType is null || variant is null) return null;
        return new AnnouncementMembers(handler, emit, propertyChange, variant, typeof(Dictionary<,>).MakeGenericType(typeof(string), variantType));
    }

    private static MethodInfo? Find(Type type, string name, Type[] parameters)
    {
        for (var t = type; t is not null; t = t.BaseType)
            if (t.GetMethod(name, Instance | BindingFlags.DeclaredOnly, null, parameters, null) is { } method)
                return method;
        return null;
    }

    internal bool IsFor(Delegate? subscriber) => ReferenceEquals(subscriber?.Target, _root);

    internal void Attach(AutomationPeer root, AutomationPeer? focused)
    {
        if (_focusDisabled || focused is null || ReferenceEquals(focused, root)) return;
        try
        {
            // A peer outside this window keeps Avalonia's behavior.
            if (AutomationPaths.FromWindow(root, focused) is not { } path) return;
            path.Add(focused);
            object node = _root;
            for (int i = 1; i < path.Count; i++)
            {
                _ensureChildren.Invoke(node, null);
                // A layout layer the bridge does not expose is skipped; its children are the node's own.
                if (_attachedNode.Invoke(_server, [path[i]]) is { } attached) node = attached;
            }
        }
        catch (Exception ex)
        {
            _focusDisabled = true;
            Disable(ex.InnerException?.Message ?? ex.Message);
        }
    }

    /// <summary>Sends an AT-SPI announcement from the window, as Orca presents live regions (polite or assertive).</summary>
    internal void Announce(string text, AutomationLiveSetting setting)
    {
        if (_announce is not { } members || _announceDisabled || setting == AutomationLiveSetting.Off) return;
        try
        {
            // The node replaces its event handler when the bridge re-registers it, so read the current one.
            if (members.Handler.GetValue(_root) is not { } handler) return;
            int politeness = setting == AutomationLiveSetting.Assertive ? 2 : 1;
            var properties = Activator.CreateInstance(members.Properties, StringComparer.Ordinal)!;
            object[] body = [string.Empty, politeness, 0, members.Variant.Invoke([text]), properties];
            members.Emit.Invoke(handler, ["Announcement", body]);
        }
        catch (Exception ex)
        {
            _announceDisabled = true;
            Disable(ex.InnerException?.Message ?? ex.Message);
        }
    }

    /// <summary>Tells AT-SPI clients that an attached node's range value changed, from that node.</summary>
    internal void ValueChanged(AutomationPeer peer, double value)
    {
        if (_announce is not { } members || _valueDisabled) return;
        try
        {
            if (_attachedNode.Invoke(_server, [peer]) is not { } node || members.Handler.GetValue(node) is not { } handler) return;
            members.PropertyChange.Invoke(handler, ["accessible-value", members.Variant.Invoke([value])]);
        }
        catch (Exception ex)
        {
            _valueDisabled = true;
            Disable(ex.InnerException?.Message ?? ex.Message);
        }
    }

    private static void Disable(string reason)
    {
        if (s_reported) return;
        s_reported = true;
        Core.Diagnostics.AppLog.Warn("Screen reader support on Linux falls back to Avalonia's default behavior: " + reason);
    }
}

/// <summary>
/// The peers from a window down to a target, for bridges that create native elements one level at a time. A peer's
/// parent link can be missing below the window: Avalonia links a peer to its parent only while the parent lists it
/// as a child, and keeps a link it looked up while the control was hidden, so the notification bar, hidden until its
/// first notice, had no parent. Where a control's link is missing its visual parent continues the path, which
/// always reaches the window. The path can hold layout layers a bridge does not expose; each bridge skips those.
/// </summary>
internal static class AutomationPaths
{
    private const int MaximumDepth = 256;

    /// <summary>The window's peer first, then each ancestor of the target; null when the target is outside the window.</summary>
    internal static List<AutomationPeer>? FromWindow(AutomationPeer root, AutomationPeer target)
    {
        var path = new List<AutomationPeer>();
        for (var peer = ParentOf(target); peer is not null && path.Count < MaximumDepth; peer = ParentOf(peer))
        {
            path.Add(peer);
            if (!ReferenceEquals(peer, root)) continue;
            path.Reverse();
            return path;
        }
        return null;
    }

    /// <summary>True when the peer's own parent links lead up to the root, as UI Automation walks them to place an event.</summary>
    internal static bool Reaches(AutomationPeer peer, AutomationPeer root)
    {
        int depth = 0;
        for (var current = peer.GetParent(); current is not null && depth++ < MaximumDepth; current = current.GetParent())
            if (ReferenceEquals(current, root)) return true;
        return false;
    }

    private static AutomationPeer? ParentOf(AutomationPeer peer)
    {
        if (peer.GetParent() is { } parent) return parent;
        if (peer is not ControlAutomationPeer { Owner: var owner }) return null;
        for (var visual = owner.GetVisualParent(); visual is not null; visual = visual.GetVisualParent())
            if (visual is Control control) return ControlAutomationPeer.CreatePeerForElement(control);
        return null;
    }
}
