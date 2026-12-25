using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Controls;

/// <summary>
/// A modal's header and actions own their space first. Only its body scrolls. The parent gives this
/// card the actual client area after the overlay margins; no screen size or display-scale guess is used.
/// </summary>
internal sealed class DialogCard : Border
{
    internal event Action? CloseRequested;
    internal Button CloseButton { get; }

    private readonly Border _bodyBorder;
    private readonly Control _body;
    private readonly TextBlock _titleText;
    private readonly WidthConstrainedContent _content;
    private readonly Grid _layout;
    private double _lastAvailableWidth = double.NaN;
    private Size _requestedSize;
    private bool _resizable;

    internal DialogCard([DisplayText] string title, Control body, Control? buttons, double maxWidth, Control? pinnedReview = null)
    {
        _body = body;
        // l10n: technical (a style class of the dialog)
        Classes.Add("card");
        // Screen readers announce the dialog when focus first enters it, before its field: a named group is
        // presented as context by NVDA and VoiceOver, and as a named panel by Orca. Avalonia keeps plain
        // containers out of UI Automation's control view, where NVDA looks for that context.
        AutomationProperties.SetName(this, ControlsMsg.DialogName(LocalizedText.Rendered(title)));
        AutomationProperties.SetControlTypeOverride(this, Avalonia.Automation.Peers.AutomationControlType.Group);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
        MaxWidth = maxWidth;
        ClipToBounds = true;
        Styles.Add(new Style(s => s.OfType<CheckBox>())
        {
            Setters = { new Setter(ContentControl.ContentTemplateProperty, DialogLayout.StringContentTemplate()) },
        });
        Styles.Add(new Style(s => s.OfType<RadioButton>())
        {
            Setters = { new Setter(ContentControl.ContentTemplateProperty, DialogLayout.StringContentTemplate()) },
        });
        var titleLine = new Grid { ColumnDefinitions = new ColumnDefinitions("4,*,Auto"), ColumnSpacing = 10 };
        titleLine.Children.Add(new Border { Classes = { "dialogAccent" }, Height = 20, VerticalAlignment = VerticalAlignment.Center });
        _titleText = new TextBlock { Text = title, Classes = { "dialogTitle" }, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(_titleText, 1);
        titleLine.Children.Add(_titleText);
        var close = new Button
        {
            Name = "DialogCloseButton",
            Content = new PathIcon
            {
                Data = Geometry.Parse("M1.5,0 L6,4.5 L10.5,0 L12,1.5 L7.5,6 L12,10.5 L10.5,12 L6,7.5 L1.5,12 L0,10.5 L4.5,6 L0,1.5 Z"),
                Width = 14, Height = 14,
            },
            Width = 30, Height = 30,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        CloseButton = close;
        AutomationProperties.SetName(close, ControlsMsg.CloseDialog);
        AutomationProperties.SetHelpText(close, ControlsMsg.CloseDialogHelp());
        ToolTip.SetTip(close, ControlsMsg.CloseDialogTip());
        close.Click += (_, _) => CloseRequested?.Invoke();
        Grid.SetColumn(close, 2);
        titleLine.Children.Add(close);

        _content = new WidthConstrainedContent { Child = body };
        var scroll = new ScrollViewer
        {
            Name = "DialogBodyScroll",
            Content = _content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(scroll, ControlsMsg.DialogContent(LocalizedText.Rendered(title)));
        // Horizontal Auto normally measures with infinity, preventing wrapped forms from responding to
        // the viewport. Keep a finite measure constraint, but retain an honest horizontal extent for a
        // legacy/custom child that genuinely cannot shrink. Scrollbars themselves consume viewport space.
        scroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
            {
                if (scroll.Viewport.Width > 0) _content.ConstrainWidth(scroll.Viewport.Width);
                if (_resizable && scroll.Viewport.Height > 0) _body.MinHeight = scroll.Viewport.Height;
            }
        };
        _bodyBorder = new Border { Classes = { "dialogBody" }, Child = scroll };
        _layout = new Grid { RowDefinitions = new RowDefinitions(
            pinnedReview is null ? "Auto,*,Auto" : "Auto,*,Auto,Auto") };
        _layout.Children.Add(new Border { Classes = { "dialogHeader" }, Child = titleLine });
        Grid.SetRow(_bodyBorder, 1);
        _layout.Children.Add(_bodyBorder);
        if (pinnedReview is not null)
        {
            var review = new Border { Classes = { "dialogBody" }, Child = pinnedReview, IsVisible = pinnedReview.IsVisible };
            pinnedReview.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) review.IsVisible = pinnedReview.IsVisible;
            };
            Grid.SetRow(review, 2);
            _layout.Children.Add(review);
        }
        if (buttons is not null)
        {
            var footer = new Border { Classes = { "dialogFooter" }, Child = buttons };
            Grid.SetRow(footer, pinnedReview is null ? 2 : 3);
            _layout.Children.Add(footer);
        }
        Child = _layout;
    }

    internal void AnnounceOpened()
    {
        // VoiceOver can leave its last spoken phrase on a background listing update even
        // after native focus reaches the first field of an in-window dialog. Repeat the
        // visible title through the existing live-region bridge once layout is attached.
        if (!OperatingSystem.IsMacOS() || TopLevel.GetTopLevel(this) is not Window window ||
            ControlAutomationPeer.CreatePeerForElement(window) is not IRootProvider { PlatformImpl: { } platform }) return;
        // Headless Mac tests have no native accessibility bridge. Publishing
        // a live title there creates a peer that outlives a closed test dialog.
        if (platform.GetType().Assembly.GetName().Name == "Avalonia.Headless") return;
        AutomationProperties.SetLiveSetting(_titleText, AutomationLiveSetting.Polite);
        LiveRegions.Repeat(_titleText);
    }

    /// <summary>
    /// Optional pointer and keyboard size control for substantial search dialogs. A dialog that remembers its size opens at
    /// <paramref name="savedSize"/> and gives <paramref name="remember"/> the size each resize ends with (a drag released,
    /// arrow keys paused or the grip left), or null once the grip restored the default size.
    /// </summary>
    internal void EnableResizing(Panel host, Size? preferredSize = null, Size? savedSize = null, Action<Size?>? remember = null)
    {
        _resizable = true;
        MaxWidth = double.PositiveInfinity;
        Size defaultSize = preferredSize ?? new Size(700, 560);
        _requestedSize = savedSize ?? defaultSize;
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var gripRow = new Grid { Height = 24 };
        var thumb = new ResizeGrip { Name = "DialogResizeGrip", Width = 32, Height = 24,
            HorizontalAlignment = HorizontalAlignment.Right, Focusable = true, Background = Brushes.Transparent,
            Template = new FuncControlTemplate<Thumb>((_, _) => new Border { Background = Brushes.Transparent }) };
        AutomationProperties.SetName(thumb, ControlsMsg.ResizeDialog);
        AutomationProperties.SetHelpText(thumb, ControlsMsg.ResizeDialogHelp());
        ToolTip.SetTip(thumb, ControlsMsg.ResizeDialogTip());
        gripRow.Children.Add(new TextBlock { Text = "◢", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), IsHitTestVisible = false });
        gripRow.Children.Add(thumb);
        Grid.SetRow(gripRow, _layout.RowDefinitions.Count - 1);
        _layout.Children.Add(gripRow);

        void ClampSize()
        {
            double maxWidth = Math.Max(1, host.Bounds.Width - 48);
            double maxHeight = Math.Max(1, host.Bounds.Height - 48);
            Width = Math.Clamp(_requestedSize.Width, Math.Min(400, maxWidth), maxWidth);
            Height = Math.Clamp(_requestedSize.Height, Math.Min(280, maxHeight), maxHeight);
        }
        // Only the user's resizing is reported, once it ends: never each drag step, and never a fit to a smaller window.
        bool resized = false, dragging = false, ignoreDrag = false;
        var keysPaused = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Report()
        {
            keysPaused.Stop();
            if (!resized) return;
            resized = false;
            remember?.Invoke(new Size(Width, Height));
        }
        keysPaused.Tick += (_, _) => Report();
        void Resize(double dx, double dy)
        {
            if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;
            double width = Width, height = Height;
            _requestedSize = new Size(Math.Max(1, Width + dx), Math.Max(1, Height + dy));
            ClampSize();
            resized |= Width != width || Height != height;
        }
        void RestoreDefault()
        {
            keysPaused.Stop();
            resized = false;
            _requestedSize = defaultSize;
            ClampSize();
            remember?.Invoke(null);
        }
        thumb.DragStarted += (_, _) => { dragging = true; ignoreDrag = false; };
        thumb.DragDelta += (_, e) => { if (!ignoreDrag) Resize(e.Vector.X, e.Vector.Y); };
        thumb.DragCompleted += (_, _) =>
        {
            dragging = ignoreDrag = false;
            Report();
        };
        thumb.DoubleTapped += (_, e) =>
        {
            // The second press starts a drag too: a slight movement before its release must not move off the default size.
            ignoreDrag = dragging;
            RestoreDefault();
            e.Handled = true;
        };
        thumb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Home && e.KeyModifiers == KeyModifiers.None)
            {
                RestoreDefault();
                e.Handled = true;
                return;
            }
            double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 48 : 16;
            (double x, double y) = e.Key switch
            {
                Key.Left => (-step, 0d), Key.Right => (step, 0d),
                Key.Up => (0d, -step), Key.Down => (0d, step), _ => (0d, 0d),
            };
            if (x == 0 && y == 0) return;
            Resize(x, y);
            // Held arrow keys repeat; their size is reported once, when they pause.
            keysPaused.Stop();
            keysPaused.Start();
            e.Handled = true;
        };
        thumb.LostFocus += (_, _) => Report();
        host.SizeChanged += OnHostSizeChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            host.SizeChanged -= OnHostSizeChanged;
            Report();
        };
        void OnHostSizeChanged(object? _, SizeChangedEventArgs __) => ClampSize();
        ClampSize();
    }

    protected override Type StyleKeyOverride => typeof(Border);

    // VoiceOver moves its cursor to a dialog that opens or grows and, keeping keyboard focus with its cursor, asks for
    // focus there: the card or its resize grip took the keyboard from the field or button FileCat had just focused.
    protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    /// <summary>
    /// Under the macOS bridge, an assistive request to focus the card or its grip is ignored while the keyboard is
    /// already in this dialog, its open choice lists included; the keyboard stays where it is.
    /// </summary>
    internal static bool KeepsKeyboard(DialogCard card) =>
        NativeLiveRegionBridges.UseMacBridge && TopLevel.GetTopLevel(card)?.FocusManager?.GetFocusedElement() is Visual focused &&
        Views.OverlayDialogService.IsInCardOrPopup(focused, card);

    private sealed class CardPeer(DialogCard owner) : NoneAutomationPeer(owner)
    {
        protected override void SetFocusCore()
        {
            if (!KeepsKeyboard(owner)) base.SetFocusCore();
        }
    }

    private sealed class ResizeGrip : Thumb
    {
        protected override Type StyleKeyOverride => typeof(Thumb);
        protected override AutomationPeer OnCreateAutomationPeer() => new GripPeer(this);
    }

    private sealed class GripPeer(ResizeGrip owner) : Avalonia.Controls.Automation.Peers.ThumbAutomationPeer(owner)
    {
        protected override void SetFocusCore()
        {
            if (owner.FindAncestorOfType<DialogCard>() is not { } card || !KeepsKeyboard(card)) base.SetFocusCore();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width) && !availableSize.Width.Equals(_lastAvailableWidth))
        {
            _lastAvailableWidth = availableSize.Width;
            _content.ConstrainWidth(Math.Max(0, availableSize.Width - BorderThickness.Left - BorderThickness.Right
                - Padding.Left - Padding.Right - _bodyBorder.Padding.Left - _bodyBorder.Padding.Right));
        }
        var measured = base.MeasureOverride(availableSize);
        // A stable width avoids a form jumping sideways when an error, a tab or a preview changes.
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : measured.Width, measured.Height);
    }

    private sealed class WidthConstrainedContent : Decorator
    {
        private double _width = double.PositiveInfinity;
        private double _leftOverflow;
        private double _rightOverflow;

        internal void ConstrainWidth(double width)
        {
            if (!double.IsFinite(width) || width < 0 || Math.Abs(_width - width) < 0.1) return;
            _width = width;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is null) return default;
            Child.Measure(new Size(Math.Min(_width, availableSize.Width), availableSize.Height));
            return new Size(Child.DesiredSize.Width + _leftOverflow + _rightOverflow, Child.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is null) return finalSize;
            double width = Math.Min(_width, finalSize.Width);
            // Keep responsive content at the real viewport width even when a fixed-width descendant
            // needs overflow space. Expanding the form itself would undo wrapping for every other field.
            Child.Arrange(new Rect(_leftOverflow, 0, width, finalSize.Height));
            double left = 0, right = width;
            CollectOverflow(Child, ref left, ref right);
            double nextLeft = Math.Max(0, -left), nextRight = Math.Max(0, right - width);
            if (Math.Abs(nextLeft - _leftOverflow) > 0.5 || Math.Abs(nextRight - _rightOverflow) > 0.5)
            {
                _leftOverflow = nextLeft;
                _rightOverflow = nextRight;
                InvalidateMeasure();
            }
            return finalSize;
        }

        private void CollectOverflow(Visual visual, ref double left, ref double right)
        {
            if (!visual.IsVisible) return;
            if (visual.TranslatePoint(default, this) is { } start &&
                visual.TranslatePoint(new Point(visual.Bounds.Width, 0), this) is { } end)
            {
                left = Math.Min(left, Math.Min(start.X, end.X) - _leftOverflow);
                right = Math.Max(right, Math.Max(start.X, end.X) - _leftOverflow);
            }
            // Only realized, unclipped layout participates. Text editors, lists and custom viewports
            // own their internal scrolling; their full content must not enlarge the enclosing modal.
            if (visual.ClipToBounds || visual is ScrollViewer) return;
            foreach (var child in visual.GetVisualChildren()) CollectOverflow(child, ref left, ref right);
        }
    }
}

/// <summary>Labels sit beside fields when there is room, and above them in a narrow dialog.</summary>
internal sealed class DialogForm : Grid
{
    private static readonly AttachedProperty<Control?> LabelIconProperty = AvaloniaProperty.RegisterAttached<DialogForm, Control, Control?>("LabelIcon");
    private readonly (Control? Label, Control Field)[] _rows;
    private bool? _wide;

    /// <summary>Puts an icon before the label that <paramref name="field"/> gets in a form.</summary>
    internal static void SetLabelIcon(Control field, Control icon) => field.SetValue(LabelIconProperty, icon);

    internal DialogForm(params (string Label, Control Control)[] rows)
    {
        _rows = rows.Select(row =>
        {
            TextBlock? label = row.Label.Length == 0 ? null : new TextBlock
            {
                Text = row.Label,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Control? head = label;
            if (label is not null)
            {
                if (row.Control.GetValue(LabelIconProperty) is { } icon)
                {
                    icon.Margin = new Thickness(0, 0, 6, 0);
                    icon.VerticalAlignment = VerticalAlignment.Top;
                    DockPanel.SetDock(icon, Dock.Left);
                    head = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Children = { icon, label } };
                }
                Children.Add(head!);
                if (string.IsNullOrEmpty(AutomationProperties.GetName(row.Control)))
                    AutomationProperties.SetName(row.Control, row.Label);
                AutomationProperties.SetLabeledBy(row.Control, label);
            }
            Children.Add(row.Control);
            return (head, row.Control);
        }).ToArray();
        SetLayout(wide: false);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        SetLayout(availableSize.Width >= 640);
        return base.MeasureOverride(availableSize);
    }

    private void SetLayout(bool wide)
    {
        if (_wide == wide) return;
        _wide = wide;
        ColumnDefinitions = new ColumnDefinitions(wide ? "200,*" : "*");
        RowDefinitions.Clear();
        int row = 0;
        foreach (var (label, field) in _rows)
        {
            RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            if (label is not null)
            {
                SetRow(label, row);
                label.Margin = wide ? new Thickness(0, 6, 12, 4) : new Thickness(0, 8, 0, 2);
                if (!wide)
                {
                    row++;
                    RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                }
            }
            SetRow(field, row++);
            SetColumn(field, wide && label is not null ? 1 : 0);
            SetColumnSpan(field, wide && label is null ? 2 : 1);
            field.Margin = new Thickness(0, 4);
        }
    }
}

internal static class DialogLayout
{
    internal static void RevealVertically(ScrollViewer scroll, Control target)
    {
        if (target.Bounds.Height > scroll.Viewport.Height) return;
        var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
        if (viewport is null || target.TranslatePoint(default, viewport) is not { } top) return;
        double delta = top.Y < 0 ? top.Y : Math.Max(0, top.Y + target.Bounds.Height - viewport.Bounds.Height);
        if (Math.Abs(delta) > 0.5)
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + delta, 0,
                Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
    }

    // Keep the original string Content (and thus the accessible name and access key) intact.
    internal static readonly IDataTemplate WrappingText = new FuncDataTemplate<string>((text, _) =>
        new AccessText { Text = text, TextWrapping = TextWrapping.Wrap });

    /// <summary>
    /// <see cref="WrappingText"/> for a string label only: a label that is already a control (a wrapping TextBlock) shows as
    /// itself. Set for every label, the template met a control it does not match and the presenter fell back to the control's
    /// type name: the folder choices of the NTFS compression review read "Avalonia.Controls.TextBlock".
    /// </summary>
    internal static Avalonia.Data.Binding StringContentTemplate() => new(nameof(ContentControl.Content))
    {
        RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.Self),
        Converter = new Avalonia.Data.Converters.FuncValueConverter<object?, IDataTemplate?>(content => content is string ? WrappingText : null),
    };

    internal static readonly IDataTemplate WrappingListText = new FuncDataTemplate<string>((text, _) =>
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });

    internal static WrapPanel Actions(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }
}

/// <summary>
/// The color of the emphasized paths in a review line (OverlayDialogService.ReviewLine), set by style on the line: the
/// theme's link color, and on a list's chosen row that row's text color. Styles do not reach a line's runs themselves.
/// </summary>
public sealed class ReviewText
{
    private ReviewText() { }

    public static readonly AttachedProperty<IBrush?> PathForegroundProperty =
        AvaloniaProperty.RegisterAttached<ReviewText, TextBlock, IBrush?>("PathForeground");

    public static IBrush? GetPathForeground(TextBlock element) => element.GetValue(PathForegroundProperty);

    public static void SetPathForeground(TextBlock element, IBrush? value) => element.SetValue(PathForegroundProperty, value);
}

/// <summary>Two related sections keep their reading order when a compact dialog stacks them.</summary>
internal sealed class DialogColumns : Grid
{
    private readonly Control _second;
    private bool? _wide;

    internal DialogColumns(Control first, Control second)
    {
        _second = second;
        Children.Add(first);
        Children.Add(second);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        bool wide = availableSize.Width >= 640;
        if (_wide != wide)
        {
            _wide = wide;
            ColumnDefinitions = new ColumnDefinitions(wide ? "*,*" : "*");
            RowDefinitions = new RowDefinitions(wide ? "Auto" : "Auto,Auto");
            ColumnSpacing = 24;
            RowSpacing = 12;
            SetColumn(_second, wide ? 1 : 0);
            SetRow(_second, wide ? 0 : 1);
        }
        return base.MeasureOverride(availableSize);
    }
}
