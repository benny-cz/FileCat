using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.State;

namespace FileCat.App.Controls;

/// <summary>
/// Commander-style virtualized listing (ADR-02): draws only the visible rows straight from the
/// <see cref="ListingModel"/>, so a million entries never become a million controls. Focus, marked
/// selection, active panel, and target panel each have a non-color cue (outline, mark bar + bold,
/// accent header, dashed outline) in addition to color (PI-04).
/// </summary>
public sealed partial class FileListControl : Control, ILayoutReportText
{
    public static readonly StyledProperty<TabViewModel?> TabProperty =
        AvaloniaProperty.Register<FileListControl, TabViewModel?>(nameof(Tab));

    public static readonly StyledProperty<bool> IsActivePanelProperty =
        AvaloniaProperty.Register<FileListControl, bool>(nameof(IsActivePanel));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<FileListControl>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<FileListControl>();

    public static readonly StyledProperty<bool> ComfortableRowsProperty =
        AvaloniaProperty.Register<FileListControl, bool>(nameof(ComfortableRows));

    public static readonly StyledProperty<bool> PictureModeProperty =
        AvaloniaProperty.Register<FileListControl, bool>(nameof(PictureMode));

    private const double Padding = 6;
    private const double IconSize = 16;
    private const double MarkGutter = 5;
    private const double ResizeGrip = 4;

    private readonly ScrollBar _vbar;
    private readonly ScrollBar _hbar;
    // Each cached virtual row peer needs an attached visual owner so Avalonia's native bridges can
    // convert its logical bounds to screen coordinates. These inert owners are bounded by the peer cache.
    private readonly Canvas _automationOwners;
    private readonly WheelRowAccumulator _wheelRows = new();
    private bool _updatingScrollBar;
    private bool _updatingHorizontalScrollBar;
    private int? _refreshTopRow;
    private long _viewportIntentGeneration;
    private SortRevealIntent? _sortReveal;
    private sealed record SortRevealIntent(TabViewModel Tab, EntryStore Store, FileCat.Core.Resources.Location? Location,
        int FocusedStoreIndex, int ViewSpecVersion, long ViewportIntentGeneration, long NavigationGeneration);
    private readonly Dictionary<long, CellText> _textCache = new();
    // Only cells in the most recently drawn viewport. Pointer hover never starts provider or metadata work.
    private readonly Dictionary<(int Row, int Column), RenderedCell> _renderedCells = new();
    private sealed record RenderedCell(int StoreIndex, string Name, EntryKind Kind, string Text, bool Clipped,
        [DisplayText] string? Detail = null, bool NeedsExplanation = false, bool SuppressTooltip = false,
        IReadOnlyList<TipLine>? Lines = null);
    // Each text drawn, while the layout report asks for them; otherwise null.
    private List<LayoutReportedText>? _reported;
    private readonly Dictionary<int, MetadataRowContext> _metadataContexts = [];
    private MetadataRowContext? _focusedMetadataContext;
    private EntryStore? _inspectionStore;
    private SimpleGlyphs? _glyphs;
    private SimpleGlyphs? _boldGlyphs;

    /// <summary>Diagnostics hook (TV-01 benchmark): duration (ms) and UI-thread allocation (bytes) of each list render.</summary>
    internal static Action<double, long>? RenderTimed;
    private ListingModel? _listing;
    private int _topRow;
    private double _rowHeight = 20;
    private double _headerHeight = 22;
    private ColumnSpec[] _columns = ColumnProfiles.Defaults[0].Columns;
    private double[] _columnX = [];
    private double[] _columnW = [];
    private double _contentExtent;
    private double _horizontalViewport;
    private double _horizontalOffset;
    private double _layoutHeight;
    private Typeface _typeface;
    private Typeface _boldTypeface;
    // Cached row text belongs to one store instance: a refresh swaps stores, so identity (not generation) keys it.
    private EntryStore? _cachedStore;
    // A visible row number is not an identity: sorting, filtering and streaming can move it.
    // Store indexes stay stable only within one EntryStore. Refresh intentionally starts a new anchor.
    private EntryStore? _anchorStore;
    private PanelViewModel? _identityPanel;
    private Window? _focusWindow;
    private bool _viewEventsAttached;
    private int _anchorStoreIndex = -1;
    private bool? _extendState;
    private int _resizingColumn = -1;
    private double _resizeStartX;
    private double _resizeStartWidth;
    /// <summary>The dragged column's scale, taken when its border was pressed (the columns may be replaced meanwhile).</summary>
    private double _resizeScale = 1;
    /// <summary>The pointer holding a border, so the drag can let it go when it stops early.</summary>
    private IPointer? _resizePointer;
    /// <summary>The dragged column's own width before the drag (a view with columns of its own keeps one), put back if the drag stops.</summary>
    private double? _resizeOldOverride;
    // Widths dragged in this list, by column position, at the default font's scale as profiles keep theirs (so they follow
    // the font and the date format): live while a border is dragged, then stored in the profile and cleared, or kept for
    // this view only when its columns are its own.
    private readonly Dictionary<int, double> _widthOverrides = new();

    /// <summary>
    /// Fixed column widths are set for Segoe UI at 13 pixels; a larger size or a wider font (DejaVu Sans on Linux, a
    /// theme's monospace) widens them in proportion, so dates and sizes still fit. Never below 1: a narrower font keeps
    /// the widths set.
    /// </summary>
    private double _widthScale = 1;

    /// <summary>
    /// Date columns also follow the date format: widths are set for "28.09.2026 19:39", and "12/28/2026 10:58 PM" or a
    /// format with seconds needs more.
    /// </summary>
    private double _dateScale = 1;

    /// <summary>What <see cref="SampleWidth"/> measures in Segoe UI at 13 pixels, the font the fixed widths were set for.</summary>
    private const double ReferenceSampleWidth = 162.86;

    /// <summary>How much wider than set the fixed columns are drawn for the current font (tests).</summary>
    internal double WidthScale => _widthScale;

    /// <summary>How much wider than set the date columns are drawn for the current font and date format (tests).</summary>
    internal double DateScale => _dateScale;

    private double ScaleOf(ColumnSpec column) => column.Field is ColumnField.Modified or ColumnField.Created ? _dateScale : _widthScale;
    private double MinimumStarWidth(ColumnSpec column) => (column.Field == ColumnField.Name ? 140 : 80) * _widthScale;
    private bool _resizeInverse;
    private Point? _dragStart;
    private PointerPressedEventArgs? _pressArgs;
    private int _pressedRow = -1;
    private EntryStore? _nameClickStore;
    private int _nameClickStoreIndex = -1;
    private string? _nameClickName;
    private long _nameClickAt;
    private bool _secondNameClick;
    private DispatcherTimer? _loadingHintTimer;
    private bool _showLoadingHint;
    private readonly Action _metadataHandler;
    private Core.Metadata.MetadataService? _metadataSource;
    /// <summary>The icons this list draws (its tab's): when they are made anew or arrive, the list draws them again.</summary>
    private IconProvider? _iconSource;
    private GitStatusSnapshot? _gitStatuses;
    private string? _gitStatusFolder;
    private CancellationTokenSource? _gitStatusCancel;
    private int _gitStatusGeneration;
    private bool _gitStatusAgain;

    /// <summary>Git snapshots taken in so far (tests).</summary>
    internal int GitSnapshotsTaken { get; private set; }

    private readonly TextBox _renameEditor;
    private Canvas? _renameOverlay;
    private readonly Border _renameErrorBox;
    private readonly TextBlock _renameErrorText;
    private TaskCompletionSource<string?>? _renameCompletion;
    private PromptOptions? _renameOptions;
    private EntryStore? _renameStore;
    private int _renameStoreIndex = -1;
    private EntryStore? _renameRestoredStore;
    private int _renameRestoredStoreIndex = -1;
    private long _renameRestoredAt;
    private int _renameFocusGuardVersion;

    public bool IsRenaming => _renameCompletion is not null;

    // Brushes resolved from theme tokens.
    private IBrush _bg = Brushes.White, _bgInactive = Brushes.White, _header = Brushes.LightGray, _text = Brushes.Black;
    private IBrush _muted = Brushes.Gray, _dim = Brushes.Gray, _dir = Brushes.Black, _archive = Brushes.Brown, _exec = Brushes.Green, _link = Brushes.Blue;
    private IBrush _compressed = Brushes.Blue, _encrypted = Brushes.Green;
    private IBrush _markedText = Brushes.Red, _markedBg = Brushes.MistyRose, _focusBg = Brushes.LightBlue, _focusText = Brushes.Black;
    private IBrush _focusMarkedText = Brushes.Red, _focusSecondary = Brushes.Gray;
    private IBrush _focusBorder = Brushes.Blue, _focusInactive = Brushes.Gray, _grid = Brushes.LightGray, _headerText = Brushes.Black;
    private IBrush _accent = Brushes.Blue, _error = Brushes.Red;
    private IBrush? _columnRules;
    private PanelHighlightMatcher? _highlightMatcher;
    private readonly Dictionary<string, HighlightBrushes> _highlightBrushes = new(StringComparer.Ordinal);
    private sealed record HighlightBrushes(IBrush ActiveName, IBrush InactiveName, IBrush? Background, string? IconColor);

    public FileListControl()
    {
        Focusable = true;
        ClipToBounds = true;
        ToolTip.SetShowDelay(this, 650);
        // FileCat draws its own focus cues (row outline, panel frame); the default adorner would duplicate them.
        FocusAdorner = null;
        _vbar = new ScrollBar { Orientation = Avalonia.Layout.Orientation.Vertical, AllowAutoHide = false };
        _vbar.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                if (_updatingScrollBar) return;
                _wheelRows.Reset();
                int top = (int)Math.Round(_vbar.Value);
                if (top != _topRow)
                {
                    _listing?.CancelVisitViewport();
                    ClearNameClick();
                    ClearTip();
                    _viewportIntentGeneration++;
                    _topRow = top;
                    if (PictureMode)
                    {
                        ClampTop();
                        UpdateScrollBar();
                    }
                    if (_refreshTopRow.HasValue) _refreshTopRow = top;
                    if (IsRenaming) InvalidateArrange();
                    _automationPeer?.QueueUpdate(ListingChange.Rows);
                    InvalidateVisual();
                }
            }
        };
        VisualChildren.Add(_vbar);
        LogicalChildren.Add(_vbar);
        _hbar = new ScrollBar { Orientation = Avalonia.Layout.Orientation.Horizontal, AllowAutoHide = false, IsVisible = false };
        AutomationProperties.SetName(_hbar, ControlsMsg.ListingColumns);
        _hbar.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_updatingHorizontalScrollBar)
                ScrollToHorizontalOffset(_hbar.Value);
        };
        VisualChildren.Add(_hbar);
        LogicalChildren.Add(_hbar);
        _renameEditor = new TextBox
        {
            IsVisible = false,
            AcceptsReturn = false,
            Padding = new Thickness(3, 0),
            MinWidth = 80,
        };
        AutomationProperties.SetName(_renameEditor, ControlsMsg.RenameSelectedItem);
        _renameEditor.KeyDown += OnRenameKeyDown;
        _renameEditor.LostFocus += (_, _) => FinishRename(null, restoreFocus: false);
        _renameEditor.TextChanged += (_, _) => ClearRenameError();
        VisualChildren.Add(_renameEditor);
        LogicalChildren.Add(_renameEditor);
        _renameErrorText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _renameErrorBox = new Border
        {
            Child = _renameErrorText,
            IsVisible = false,
            Padding = new Thickness(5, 2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
        };
        VisualChildren.Add(_renameErrorBox);
        LogicalChildren.Add(_renameErrorBox);
        _automationOwners = new Canvas { IsHitTestVisible = false, Focusable = false };
        VisualChildren.Add(_automationOwners);
        LogicalChildren.Add(_automationOwners);
        _metadataHandler = () => Dispatcher.UIThread.Post(() =>
        {
            ClearTip();
            InvalidateVisual();
            _automationPeer?.QueueUpdate(ListingChange.State);
        }, DispatcherPriority.Background);
        UpdateTypefaces();
        InputClient = new QuickSearchInputClient(this);
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) =>
        {
            // The editor of a name is inside the list and asks for a client of its own.
            if (ReferenceEquals(e.Source, this) && !IsRenaming) e.Client = InputClient;
        });
    }

    /// <summary>What an input method composes for the quick search goes through it.</summary>
    internal QuickSearchInputClient InputClient { get; }

    /// <summary>
    /// Keep the editor visually inline while placing it outside the list's
    /// selection-provider subtree for Linux AT-SPI accessibility.
    /// </summary>
    internal void PlaceRenameEditorIn(Canvas overlay)
    {
        if (IsRenaming || _renameOverlay is not null)
            throw Fault.New<InvalidOperationException>(ControlsMsg.RenameEditorHostFixedText);
        VisualChildren.Remove(_renameEditor);
        LogicalChildren.Remove(_renameEditor);
        VisualChildren.Remove(_renameErrorBox);
        LogicalChildren.Remove(_renameErrorBox);
        overlay.Children.Add(_renameEditor);
        overlay.Children.Add(_renameErrorBox);
        _renameOverlay = overlay;
    }

    public TabViewModel? Tab
    {
        get => GetValue(TabProperty);
        set => SetValue(TabProperty, value);
    }

    public bool IsActivePanel
    {
        get => GetValue(IsActivePanelProperty);
        set => SetValue(IsActivePanelProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public bool ComfortableRows
    {
        get => GetValue(ComfortableRowsProperty);
        set => SetValue(ComfortableRowsProperty, value);
    }

    public bool PictureMode
    {
        get => GetValue(PictureModeProperty);
        set => SetValue(PictureModeProperty, value);
    }

    private double HorizontalBarHeight => _hbar.DesiredSize.Height > 0 ? _hbar.DesiredSize.Height : 12;
    public int VisibleRowCapacity => PictureMode
        ? _pictureColumns * Math.Max(1, (int)((_layoutHeight > 0 ? _layoutHeight : Bounds.Height) / PictureTileHeight))
        : Math.Max(1, (int)(((_layoutHeight > 0 ? _layoutHeight : Bounds.Height) - _headerHeight - (_hbar.IsVisible ? HorizontalBarHeight : 0)) / _rowHeight));

    /// <summary>
    /// How many items, from the top one, the view draws: the whole rows and the partly shown row after them. In the list
    /// that row is one item; in the picture grid it is a row of tiles, one per column. Drawing and the accessibility tree
    /// both use it, so every drawn tile is exposed and nothing more than one row past the view (I664).
    /// </summary>
    internal int DrawnItemCapacity => VisibleRowCapacity + (PictureMode ? _pictureColumns : 1);
    internal double HorizontalOffset => _horizontalOffset;
    internal double HorizontalExtent => PictureMode ? _horizontalViewport : _contentExtent;
    internal double HorizontalViewport => _horizontalViewport;
    internal bool HorizontalScrollBarVisible => _hbar.IsVisible;
    internal bool VerticalScrollBarVisible => _vbar.IsVisible;

    /// <summary>Raised when the user asks to open the focused row (double click).</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Raised after a second, separate click on the same filename.</summary>
    public event EventHandler? RenameRequested;

    /// <summary>Raised when the control is clicked so the owning panel becomes active.</summary>
    public event EventHandler? ActivateRequested;

    public event EventHandler<(Point Point, int StoreIndex)>? ContextMenuRequested;
    /// <summary>Keyboard inspection of the focused row's already-rendered safe values.</summary>
    public event EventHandler<string>? InspectRequested;
    /// <summary>A right click on listing whitespace, independent of focused or marked rows.</summary>
    public event EventHandler<Point>? BackgroundContextRequested;

    /// <summary>A right click on the column header row: its menu sets up the columns (Settings → Columns).</summary>
    public event EventHandler<Point>? HeaderContextRequested;

    /// <summary>
    /// Whether Shift was held for the right click that raised the latest <see cref="ContextMenuRequested"/> or
    /// <see cref="BackgroundContextRequested"/>: Windows then adds its extended verbs, as Explorer does.
    /// </summary>
    public bool ContextWithShift { get; private set; }

    /// <summary>Raised when a drag starts; carries the original press, which drag-and-drop requires.</summary>
    public event EventHandler<PointerPressedEventArgs>? DragRequested;

    public event EventHandler<int>? MiddleClickRequested;

    /// <summary>Edits the focused name in its row. Null means the user canceled or the row vanished.</summary>
    public Task<string?>? BeginRename(PromptOptions options)
    {
        ClearNameClick();
        if (_listing is null || !_listing.TryGetFocused(out var entry) || entry.Kind == EntryKind.Parent)
            return null;
        _renameRestoredStore = null;
        _renameFocusGuardVersion++;
        FinishRename(null, restoreFocus: false);
        EnsureFocusVisible();
        ScrollToHorizontalOffset(0);
        _renameOptions = options;
        _renameStore = _listing.Store;
        _renameStoreIndex = _listing.FocusedStoreIndex;
        _renameEditor.Text = options.Text;
        _renameCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_renameOverlay is not null) _renameOverlay.IsVisible = true;
        _renameEditor.IsVisible = true;
        ClearRenameError();
        InvalidateMeasure();
        InvalidateArrange();
        _renameEditor.Focus();
        SelectRenameText(options);
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsRenaming) return;
            _renameEditor.Focus();
            SelectRenameText(options);
        }, DispatcherPriority.Input);
        return _renameCompletion.Task;
    }

    private void SelectRenameText(PromptOptions options)
    {
        var name = _renameEditor.Text ?? string.Empty;
        if (options.SelectStem)
        {
            int dot = name.LastIndexOf('.');
            _renameEditor.SelectionStart = 0;
            _renameEditor.SelectionEnd = dot > 0 ? dot : name.Length;
        }
        else _renameEditor.SelectAll();
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishRename(null);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var name = _renameEditor.Text ?? string.Empty;
            var error = _renameOptions?.Validate?.Invoke(name);
            if (error is not null) ShowRenameError(error);
            else FinishRename(name);
        }
    }

    private void ShowRenameError(string error)
    {
        _renameErrorText.Text = error;
        _renameErrorText.Foreground = _error;
        _renameErrorBox.BorderBrush = _error;
        _renameErrorBox.Background = _bg;
        _renameEditor.BorderBrush = _error;
        ToolTip.SetTip(_renameEditor, error);
        _renameErrorBox.IsVisible = true;
        InvalidateMeasure();
        InvalidateArrange();
    }

    private void ClearRenameError()
    {
        if (_renameErrorBox is null) return;
        _renameErrorBox.IsVisible = false;
        _renameEditor.BorderBrush = null;
        ToolTip.SetTip(_renameEditor, null);
    }

    private void FinishRename(string? name, bool restoreFocus = true)
    {
        var completion = _renameCompletion;
        if (completion is null) return;
        _renameRestoredStore = null;
        _renameFocusGuardVersion++;
        var store = _renameStore;
        int storeIndex = _renameStoreIndex;
        _renameCompletion = null;
        _renameOptions = null;
        _renameStore = null;
        _renameStoreIndex = -1;
        _renameEditor.IsVisible = false;
        ClearRenameError();
        if (_renameOverlay is not null) _renameOverlay.IsVisible = false;
        InvalidateMeasure();
        InvalidateArrange();
        if (restoreFocus)
        {
            Focus();
            // The native editor can leave the model or AX cursor on a different
            // row while it is closing. Return to the exact item that was being
            // renamed, only if it still belongs to this visible listing.
            if (_listing is { } listing && ReferenceEquals(listing.Store, store) &&
                listing.GetVisibleIndex(storeIndex) is int row and >= 0)
            {
                listing.SetFocus(row);
                if (OperatingSystem.IsMacOS())
                {
                    // AX can replay a focus request for the editor's old row just
                    // after Esc returns to this one. Ignore only that short stale
                    // callback; later explicit VoiceOver navigation still works.
                    _renameRestoredStore = store;
                    _renameRestoredStoreIndex = storeIndex;
                    _renameRestoredAt = Stopwatch.GetTimestamp();
                    int version = ++_renameFocusGuardVersion;
                    DispatcherTimer.RunOnce(() =>
                    {
                        if (version == _renameFocusGuardVersion) _renameRestoredStore = null;
                    }, TimeSpan.FromMilliseconds(100));
                }
            }
        }
        completion.TrySetResult(name);
    }

    private void ArrangeRename(Size finalSize, double scrollWidth)
    {
        if (!IsRenaming || _listing is null) return;
        int row = _listing.GetVisibleIndex(_renameStoreIndex);
        if (row < 0) { FinishRename(null, restoreFocus: false); return; }
        if (PictureMode)
        {
            var tile = PictureTileBounds(row);
            double pictureEditorWidth = Math.Max(80, Math.Min(tile.Width - 12, finalSize.Width - scrollWidth - tile.X - 6));
            if (_renameOverlay is null) _renameEditor.Arrange(new Rect(tile.X + 6, tile.Bottom - 34, pictureEditorWidth, 26));
            else
            {
                Canvas.SetLeft(_renameEditor, tile.X + 6);
                Canvas.SetTop(_renameEditor, tile.Bottom - 34);
                _renameEditor.Width = pictureEditorWidth;
                _renameEditor.Height = 26;
            }
            if (_renameErrorBox.IsVisible)
            {
                if (_renameOverlay is null) _renameErrorBox.Arrange(new Rect(tile.X + 6, Math.Max(0, tile.Y - 42), pictureEditorWidth, 40));
                else
                {
                    Canvas.SetLeft(_renameErrorBox, tile.X + 6);
                    Canvas.SetTop(_renameErrorBox, Math.Max(0, tile.Y - 42));
                    _renameErrorBox.Width = pictureEditorWidth;
                    _renameErrorBox.Height = 40;
                }
            }
            return;
        }
        int nameColumn = Array.FindIndex(_columns, c => c.Field == ColumnField.Name);
        if (nameColumn < 0) nameColumn = 0;
        double y = _headerHeight + (row - _topRow) * _rowHeight;
        double x = _columnX[nameColumn] - _horizontalOffset + MarkGutter + IconSize + 4;
        double available = Math.Max(80, finalSize.Width - scrollWidth - x - Padding);
        double width = Math.Min(available, Math.Max(140, _columnW[nameColumn] - (x - _columnX[nameColumn]) - Padding));
        double editorHeight = Math.Max(18, _rowHeight - 2);
        if (_renameOverlay is null)
            _renameEditor.Arrange(new Rect(x, y + 1, width, editorHeight));
        else
        {
            Canvas.SetLeft(_renameEditor, x);
            Canvas.SetTop(_renameEditor, y + 1);
            _renameEditor.Width = width;
            _renameEditor.Height = editorHeight;
        }
        if (_renameErrorBox.IsVisible)
        {
            double errorY = y + _rowHeight + 2;
            if (errorY + 40 > finalSize.Height) errorY = Math.Max(_headerHeight, y - 42);
            double errorWidth = Math.Min(Math.Max(240, width), available);
            if (_renameOverlay is null)
                _renameErrorBox.Arrange(new Rect(x, errorY, errorWidth, 40));
            else
            {
                Canvas.SetLeft(_renameErrorBox, x);
                Canvas.SetTop(_renameErrorBox, errorY);
                _renameErrorBox.Width = errorWidth;
                _renameErrorBox.Height = 40;
            }
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty) _wheelRows.Reset();
        if (change.Property == TabProperty)
        {
            ClearPictureThumbnails();
            ClearMetadataContexts();
            _wheelRows.Reset();
            _sortReveal = null;
            _viewportIntentGeneration++;
            FinishRename(null, restoreFocus: false);
            ResetSelectionGesture();
            CancelColumnResize();
            if (change.OldValue is TabViewModel oldTab)
            {
                InputClient.Cancel(oldTab);
                oldTab.DetachHistoryViewport(ReadHistoryTopItem);
                oldTab.Listing.Changed -= OnListingChanged;
                oldTab.ColumnsChanged -= OnColumnsChanged;
                oldTab.ExplicitSortRequested -= OnExplicitSortRequested;
                oldTab.PropertyChanged -= OnTabPropertyChanged;
            }
            if (_identityPanel is not null) _identityPanel.PropertyChanged -= OnPanelIdentityChanged;
            _identityPanel = null;
            _listing = null;
            if (change.NewValue is TabViewModel tab)
            {
                _listing = tab.Listing;
                if (_viewEventsAttached) tab.ReadHistoryTop = ReadHistoryTopItem;
                _listing.Changed += OnListingChanged;
                if (!ReferenceEquals(_metadataSource, tab.Services.Metadata))
                {
                    if (_metadataSource is not null) _metadataSource.ValuesChanged -= _metadataHandler;
                    _metadataSource = tab.Services.Metadata;
                    if (_viewEventsAttached) _metadataSource.ValuesChanged += _metadataHandler;
                }
                if (!ReferenceEquals(_iconSource, tab.Services.Icons))
                {
                    DetachIconEvents();
                    _iconSource = tab.Services.Icons;
                    if (_viewEventsAttached) AttachIconEvents();
                }
                tab.ColumnsChanged += OnColumnsChanged;
                tab.ExplicitSortRequested += OnExplicitSortRequested;
                tab.PropertyChanged += OnTabPropertyChanged;
                _identityPanel = tab.Panel;
                if (_viewEventsAttached) _identityPanel.PropertyChanged += OnPanelIdentityChanged;
                _columns = tab.Columns;
            }
            else
            {
                if (_metadataSource is not null) _metadataSource.ValuesChanged -= _metadataHandler;
                _metadataSource = null;
                DetachIconEvents();
                _iconSource = null;
            }
            _widthOverrides.Clear();
            ClearTextCache();
            RefreshHighlightRules();
            WithdrawTip();
            _cachedStore = _listing?.Store;
            _topRow = 0;
            _horizontalOffset = 0;
            _refreshTopRow = null;
            EnsureFocusVisible();
            RestoreVisitViewport();
            RefreshGitStatuses();
            _automationPeer?.QueueUpdate(ListingChange.Reset);
            InvalidateMeasure();
            InvalidateVisual();
        }
        else if (change.Property == IsActivePanelProperty)
        {
            _automationPeer?.QueueUpdate(ListingChange.State);
            InvalidateVisual();
        }
        else if (change.Property == PictureModeProperty)
        {
            EndRightPress();
            CancelColumnResize(); // the pictures have no columns to drag
            ClearPictureThumbnails();
            _topRow = 0;
            _horizontalOffset = 0;
            WithdrawTip();
            AutomationProperties.SetName(this, PictureMode ? ControlsMsg.PicturesThumbnailGrid : ControlsMsg.FileList);
            EnsureFocusVisible();
            _automationPeer?.QueueUpdate(ListingChange.Reset);
            InvalidateArrange();
            InvalidateVisual();
        }
        else if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == ComfortableRowsProperty)
        {
            EndRightPress();
            UpdateTypefaces();
            InvalidateMeasure();
            InvalidateVisual();
        }
        else if (change.Property == BoundsProperty)
        {
            EndRightPress();
            // Resizing the panel changes its row capacity, not the user's chosen scroll position.
            ClampTop();
            UpdateScrollBar();
            _automationPeer?.QueueUpdate(ListingChange.Rows);
        }
    }

    private void OnPanelIdentityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PanelViewModel.Number) or nameof(PanelViewModel.IsActive) or nameof(PanelViewModel.IsTarget))
            _automationPeer?.QueueUpdate(ListingChange.State);
    }

    private void OnColumnsChanged(object? sender, ColumnsChangedEventArgs e)
    {
        if (Tab is null) return;
        // A drag stops when its columns are replaced; the same ones at other widths still hold the column it is on.
        if (!e.WidthsOnly) CancelColumnResize();
        _columns = Tab.Columns;
        // Other columns start from the first; the same ones at other widths (a border dragged here or in another list on
        // the profile, a width set in Settings) stay where they are scrolled, kept within the new widths on arrange.
        if (!e.WidthsOnly) _horizontalOffset = 0;
        _widthOverrides.Clear();
        ClearTextCache();
        WithdrawTip();
        InvalidateArrange();
        InvalidateVisual();
    }


    private void OnThemeChanged()
    {
        ClearTextCache();
        ResolveBrushes();
        RefreshHighlightRules();
        InvalidateVisual();
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName != nameof(TabViewModel.HighlightNameKey)) return;
        ClearTextCache();
        RefreshHighlightRules();
        InvalidateVisual();
    }

    /// <summary>
    /// The icons were made anew (Settings applied: Shell pictures on or off, say) or the platform's arrived (in a Find
    /// window as in a panel): drawn again where the list is, its scroll and widths kept.
    /// </summary>
    private void OnIconsChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnIconsChanged);
            return;
        }
        InvalidateVisual();
    }

    private void AttachIconEvents()
    {
        if (_iconSource is null) return;
        _iconSource.Cleared += OnIconsChanged;
        _iconSource.Loaded += OnIconsChanged;
    }

    private void DetachIconEvents()
    {
        if (_iconSource is null) return;
        _iconSource.Cleared -= OnIconsChanged;
        _iconSource.Loaded -= OnIconsChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewEventsAttached = true;
        if (Tab is { } tab) tab.ReadHistoryTop = ReadHistoryTopItem;
        if (_metadataSource is not null) _metadataSource.ValuesChanged += _metadataHandler;
        AttachIconEvents();
        if (_identityPanel is not null) _identityPanel.PropertyChanged += OnPanelIdentityChanged;
        _focusWindow = TopLevel.GetTopLevel(this) as Window;
        if (_focusWindow is not null) _focusWindow.Deactivated += OnWindowDeactivated;
        // Static events: subscribed while shown, so a closed list is not kept alive by them.
        ThemeManager.ThemeChanged += OnThemeChanged;
        Formatters.DateFormatChanged += OnDateFormatChanged;
        UpdateDateScale(); // the format may have changed while this list was not shown
        ResolveBrushes();
        RefreshHighlightRules();
        RefreshGitStatuses();
        RestoreVisitViewport();
        _automationPeer?.QueueUpdate(ListingChange.Rows | ListingChange.Focus | ListingChange.Marks);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Tab?.DetachHistoryViewport(ReadHistoryTopItem);
        base.OnDetachedFromVisualTree(e);
        _viewEventsAttached = false;
        if (_metadataSource is not null) _metadataSource.ValuesChanged -= _metadataHandler;
        DetachIconEvents();
        if (_identityPanel is not null) _identityPanel.PropertyChanged -= OnPanelIdentityChanged;
        if (_focusWindow is not null) _focusWindow.Deactivated -= OnWindowDeactivated;
        _focusWindow = null;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        Formatters.DateFormatChanged -= OnDateFormatChanged;
        _gitStatusGeneration++;
        _gitStatusCancel?.Cancel();
        _gitStatusCancel = null;
        _gitStatuses = null;
        _gitStatusFolder = null;
        ClearPictureThumbnails();
        _loadingHintTimer?.Stop();
        ResetSelectionGesture();
        FinishRename(null, restoreFocus: false);
        _automationPeer?.QueueUpdate(ListingChange.Rows | ListingChange.Focus | ListingChange.Marks);
    }

    private void UpdateTypefaces()
    {
        var family = FontFamily ?? FontFamily.Default;
        _typeface = new Typeface(family);
        _boldTypeface = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        double size = FontSize > 0 ? FontSize : 13;
        _rowHeight = Math.Ceiling(size * 1.62) + (ComfortableRows ? 6 : 0);
        _headerHeight = Math.Ceiling(size * 1.75) + (ComfortableRows ? 4 : 0);
        _glyphs = SimpleGlyphs.TryCreate(_typeface, size);
        _boldGlyphs = SimpleGlyphs.TryCreate(_boldTypeface, size);
        _widthScale = Math.Max(1, SampleWidth(_typeface, size) / ReferenceSampleWidth);
        UpdateDateScale();
        ClearTextCache();
        WithdrawTip();
        InvalidateArrange();
    }

    private void UpdateDateScale()
    {
        double size = FontSize > 0 ? FontSize : 13;
        // Two-digit months, days, and hours, afternoon and morning (AM is the wider designator), with seconds.
        double widest = Math.Max(TextWidth(Formatters.Date(new DateTime(2026, 12, 28, 22, 58, 58)), _typeface, size),
                                 TextWidth(Formatters.Date(new DateTime(2026, 12, 28, 10, 58, 58)), _typeface, size));
        _dateScale = _widthScale * Math.Max(1, widest / TextWidth("28.09.2026 19:39", _typeface, size));
    }

    private void OnDateFormatChanged()
    {
        // The format is a process-wide setting: whoever changes it, the list redraws on its own thread.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnDateFormatChanged);
            return;
        }
        UpdateDateScale();
        ClearTextCache();
        WithdrawTip();
        InvalidateArrange();
        InvalidateVisual();
    }

    /// <summary>What a date and a size take in a font: the widest cells the fixed columns hold.</summary>
    private static double SampleWidth(Typeface typeface, double size) => TextWidth("28.09.2026 19:39 12 345 678", typeface, size);

    private static double TextWidth(string text, Typeface typeface, double size) =>
        Math.Max(1, new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black).Width);

    /// <summary>Where the focused row is drawn (in this control), or null when it is scrolled out of view.</summary>
    public Rect? FocusedRowBounds()
    {
        if (_listing is null || _listing.FocusedIndex < 0) return null;
        int row = _listing.FocusedIndex - _topRow;
        if (row < 0 || row >= VisibleRowCapacity) return null;
        if (PictureMode) return PictureTileBounds(_listing.FocusedIndex);
        return new Rect(0, _headerHeight + row * _rowHeight, _horizontalViewport, _rowHeight);
    }

    private void ClearTextCache()
    {
        foreach (var cell in _textCache.Values) cell.Dispose();
        _textCache.Clear();
        _renderedCells.Clear();
        ClearTip();
    }

    private void ResolveBrushes()
    {
        IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;
        IBrush B(string key, IBrush fallback) => Brush(key) ?? fallback;
        _bg = B("FcPanel", Brushes.White);
        _bgInactive = B("FcPanelInactive", _bg);
        _header = B("FcHeader", Brushes.LightGray);
        _text = B("FcText", Brushes.Black);
        _muted = B("FcTextMuted", Brushes.Gray);
        _dim = B("FcActionableDimText", _text);
        _dir = B("FcTextDirectory", _text);
        _archive = B("FcTextArchive", _text);
        _exec = B("FcTextExecutable", _text);
        _compressed = B("FcTextCompressed", _text);
        _encrypted = B("FcTextEncrypted", _text);
        _link = B("FcTextLink", _text);
        _markedText = B("FcTextMarked", Brushes.Red);
        _markedBg = B("FcMarkedBackground", Brushes.Transparent);
        _focusBg = Brush("FcListFocusBackground") ?? B("FcFocusBackground", Brushes.LightBlue);
        var listFocusText = Brush("FcListFocusText");
        _focusText = listFocusText ?? B("FcFocusText", _text);
        _focusMarkedText = listFocusText ?? _markedText;
        _focusSecondary = B("FcListFocusSecondary", _muted);
        _focusBorder = B("FcFocusBorder", Brushes.Blue);
        _focusInactive = B("FcFocusInactiveBorder", Brushes.Gray);
        _grid = B("FcGridLine", Brushes.LightGray);
        _columnRules = Brush("FcListColumnRules");
        _headerText = B("FcHeaderText", _text);
        _accent = B("FcActiveAccent", Brushes.Blue);
        _error = B("FcError", Brushes.Red);
    }

    private void RefreshHighlightRules()
    {
        _highlightBrushes.Clear();
        var rules = ThemeManager.PanelHighlightRules;
        _highlightMatcher = rules.Count == 0 || ThemeManager.SystemHighContrastActive
            ? null : new PanelHighlightMatcher(rules, Tab?.HighlightNameKey);
        if (_highlightMatcher is null) return;
        var palette = ThemeManager.Current;
        var window = Color.Parse(palette.Window);
        var activePanel = ThemeManager.Opaque(Color.Parse(palette.Panel), window);
        var inactivePanel = ThemeManager.Opaque(Color.Parse(palette.PanelInactive), window);
        foreach (var rule in rules.Where(rule => rule.Enabled))
        {
            Color? fill = rule.BackgroundColor is { } color ? Color.Parse(color) : null;
            IBrush NameOn(Color panel)
            {
                Color surface = fill is { } background ? ThemeManager.Opaque(background, panel) : panel;
                Color requested = Color.Parse(rule.NameColor);
                Color shown = ThemeManager.Opaque(requested, surface);
                return new SolidColorBrush(ThemeManager.Contrast(shown, surface) >= 4.5
                    ? requested : Color.Parse(ThemeManager.OnColor(surface.ToString())));
            }
            _highlightBrushes[rule.Id] = new HighlightBrushes(NameOn(activePanel), NameOn(inactivePanel),
                fill is { } backgroundColor ? new SolidColorBrush(backgroundColor) : null, rule.IconColor);
        }
    }

    // ---- Listing notifications ------------------------------------------------------------------------------

    private void OnExplicitSortRequested(int version)
    {
        if (Tab is not { } tab || _listing is not { } listing) return;
        _sortReveal = new SortRevealIntent(tab, listing.Store, listing.Location,
            listing.FocusedStoreIndex, version, _viewportIntentGeneration, tab.NavigationGeneration);
    }

    private void OnListingChanged(object? sender, ListingChange change)
    {
        if (!ReferenceEquals(sender, _listing)) return;
        if ((change & (ListingChange.Rows | ListingChange.Reset | ListingChange.RefreshRows)) != 0)
        {
            EndRightPress();
            // A refresh creates a new entry store, but unchanged files keep the same
            // thumbnail key (item, size, modification time). Only navigation resets it.
            if ((change & ListingChange.Reset) != 0) ClearPictureThumbnails();
            _renderedCells.Clear();
            if (!ReferenceEquals(_inspectionStore, _listing?.Store)) ClearMetadataContexts();
            ClearTip();
        }
        if ((change & ListingChange.Focus) != 0 && (change & ListingChange.Rows) == 0)
            _viewportIntentGeneration++;
        if ((change & ListingChange.Reset) != 0) _sortReveal = null;
        if ((change & ListingChange.Reset) != 0 ||
            _anchorStore is not null && !ReferenceEquals(_anchorStore, _listing!.Store))
            ResetSelectionGesture();
        else if (_anchorStoreIndex >= 0 && _listing!.GetVisibleIndex(_anchorStoreIndex) < 0)
        {
            // Once filtered/deleted, the old anchor must not come back when that row is revealed again.
            // A subsequent Shift-click starts from the current visible focus instead.
            _anchorStore = null;
            _anchorStoreIndex = -1;
        }
        if (IsRenaming)
        {
            if ((change & ListingChange.Reset) != 0 || _listing!.GetVisibleIndex(_renameStoreIndex) < 0)
                FinishRename(null, restoreFocus: false);
            else InvalidateArrange();
        }
        if ((change & ListingChange.Reset) != 0)
        {
            RefreshGitStatuses();
            ClearTextCache();
            _topRow = 0;
            _refreshTopRow = null;
            _cachedStore = _listing!.Store;
            _showLoadingHint = false;
            _loadingHintTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
            {
                _loadingHintTimer!.Stop();
                _showLoadingHint = true;
                InvalidateVisual();
            });
            _loadingHintTimer.Stop();
            _loadingHintTimer.Start();
        }
        else if ((change & ListingChange.RefreshComplete) != 0)
        {
            // Watcher/manual rereads replace rows without Reset. Recheck Git after the
            // completed listing so a retained badge cannot describe an older work tree.
            RefreshGitStatuses();
        }
        EnsureCacheStore();
        if ((change & (ListingChange.Rows | ListingChange.Marks)) != 0 && _textCache.Count > 4000) ClearTextCache();
        if ((change & ListingChange.Marks) != 0) ClearTextCache();
        if ((change & ListingChange.RefreshRows) != 0)
        {
            _refreshTopRow ??= _topRow;
            _topRow = Math.Min(_refreshTopRow.Value, Math.Max(0, _listing!.VisibleCount - VisibleRowCapacity));
            if (PictureMode) ClampTop();
        }
        else if ((change & (ListingChange.Focus | ListingChange.Reset)) != 0)
        {
            EnsureFocusVisible();
            if (_refreshTopRow.HasValue) _refreshTopRow = _topRow;
        }
        if (_sortReveal is { } reveal && (change & ListingChange.Rows) != 0)
        {
            if (!ReferenceEquals(reveal.Tab, Tab) || !ReferenceEquals(reveal.Store, _listing!.Store) ||
                !Equals(reveal.Location, _listing.Location) || reveal.FocusedStoreIndex != _listing.FocusedStoreIndex ||
                reveal.NavigationGeneration != reveal.Tab.NavigationGeneration ||
                reveal.ViewportIntentGeneration != _viewportIntentGeneration ||
                _listing.ViewSpecVersion != reveal.ViewSpecVersion ||
                _listing.AppliedViewSpecVersion > reveal.ViewSpecVersion)
                _sortReveal = null;
            else if (_listing.AppliedViewSpecVersion == reveal.ViewSpecVersion &&
                     _listing.FocusedIndex >= 0)
            {
                EnsureFocusVisible();
                _sortReveal = null;
            }
        }
        if ((change & ListingChange.RefreshComplete) != 0) _refreshTopRow = null;
        RestoreVisitViewport();
        bool hadVerticalBar = _vbar.IsVisible;
        UpdateScrollBar();
        if (hadVerticalBar != _vbar.IsVisible) InvalidateArrange();
        _automationPeer?.QueueUpdate(change);
        InvalidateVisual();
    }

    private void EnsureCacheStore()
    {
        if (_listing is not null && !ReferenceEquals(_listing.Store, _cachedStore))
        {
            ClearTextCache();
            ResetSelectionGesture();
            _cachedStore = _listing.Store;
        }
    }

    internal void RefreshGitStatuses()
    {
        if (VisualRoot is null || Tab?.Location is not { IsFileSystem: true } location)
        {
            _gitStatusGeneration++;
            _gitStatusCancel?.Cancel();
            _gitStatuses = null;
            _gitStatusFolder = null;
            return;
        }
        bool sameFolder = string.Equals(_gitStatusFolder, location.Path,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        // A busy folder is reread again and again. A read of it under way finishes, and one more follows it: canceled
        // by every reread, a slow read in a large repository never finished (a Low of the review of 47f09505).
        if (sameFolder && _gitStatusCancel is not null)
        {
            _gitStatusAgain = true;
            return;
        }
        _gitStatusGeneration++;
        _gitStatusCancel?.Cancel();
        _gitStatusAgain = false;
        // A focus return or filesystem notification can refresh the same folder repeatedly. Keep the
        // existing badges on screen until the replacement snapshot is ready; only navigation clears them.
        if (!sameFolder) _gitStatuses = null;
        _gitStatusFolder = location.Path;
        var cancellation = new CancellationTokenSource();
        _gitStatusCancel = cancellation;
        int generation = _gitStatusGeneration;
        string folder = location.Path;
        _ = Task.Run(async () =>
        {
            try
            {
                // Coalesce rapid navigation and filesystem notifications before launching Git.
                await Task.Delay(250, cancellation.Token);
                var snapshot = await GitStatusReader.ReadAsync(folder, cancellation.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation != _gitStatusGeneration || Tab?.Location?.Path != folder) return;
                    bool changed = !GitStatusSnapshot.Same(_gitStatuses, snapshot);
                    _gitStatuses = snapshot;
                    GitSnapshotsTaken++;
                    // Only a change closes a tip, which may describe the old state; each snapshot closed every tip.
                    if (!changed) return;
                    ClearTip();
                    InvalidateVisual();
                    _automationPeer?.QueueUpdate(ListingChange.State);
                }, DispatcherPriority.Background);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { FileCat.Core.Diagnostics.AppLog.Warn("Git icon status: " + Fault.English(ex)); }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_gitStatusCancel, cancellation))
                    {
                        _gitStatusCancel = null;
                        if (_gitStatusAgain) RefreshGitStatuses();
                    }
                    cancellation.Dispose();
                }, DispatcherPriority.Background);
            }
        });
    }

    public void EnsureFocusVisible()
    {
        if (_listing is null) return;
        int f = _listing.FocusedIndex;
        if (f < 0) return;
        int cap = VisibleRowCapacity;
        if (f < _topRow) _topRow = PictureMode ? f / _pictureColumns * _pictureColumns : f;
        else if (f >= _topRow + cap) _topRow = PictureMode
            ? Math.Max(0, (f / _pictureColumns - Math.Max(1, cap / _pictureColumns) + 1) * _pictureColumns)
            : f - cap + 1;
        ClampTop();
        UpdateScrollBar();
        _automationPeer?.QueueUpdate(ListingChange.Rows);
    }

    private void ClampTop()
    {
        int count = _listing?.VisibleCount ?? 0;
        int maximum = Math.Max(0, count - VisibleRowCapacity);
        if (PictureMode) maximum = (int)Math.Ceiling(maximum / (double)_pictureColumns) * _pictureColumns;
        _topRow = Math.Clamp(PictureMode ? _topRow / _pictureColumns * _pictureColumns : _topRow, 0, maximum);
    }

    private void UpdateScrollBar()
    {
        int count = _listing?.VisibleCount ?? 0;
        int cap = VisibleRowCapacity;
        _updatingScrollBar = true;
        try
        {
            _vbar.Maximum = PictureMode
                ? Math.Max(0, (int)Math.Ceiling(Math.Max(0, count - cap) / (double)_pictureColumns) * _pictureColumns)
                : Math.Max(0, count - cap);
            _vbar.ViewportSize = cap;
            _vbar.SmallChange = PictureMode ? _pictureColumns : 1;
            _vbar.LargeChange = Math.Max(1, cap - 1);
            _vbar.Value = _topRow;
            _vbar.IsVisible = count > cap;
        }
        finally { _updatingScrollBar = false; }
    }

    internal void ScrollToHorizontalOffset(double offset)
    {
        double next = Math.Clamp(offset, 0, Math.Max(0, _contentExtent - _horizontalViewport));
        if (Math.Abs(next - _horizontalOffset) < 0.01) return;
        WithdrawTip();
        _viewportIntentGeneration++;
        _horizontalOffset = next;
        _updatingHorizontalScrollBar = true;
        try { _hbar.Value = next; }
        finally { _updatingHorizontalScrollBar = false; }
        if (IsRenaming) InvalidateArrange();
        _automationPeer?.QueueUpdate(ListingChange.Rows);
        InvalidateVisual();
    }

    private void UpdateHorizontalScrollBar()
    {
        _updatingHorizontalScrollBar = true;
        try
        {
            double maximum = Math.Max(0, _contentExtent - _horizontalViewport);
            _horizontalOffset = Math.Clamp(_horizontalOffset, 0, maximum);
            _hbar.Maximum = maximum;
            _hbar.ViewportSize = _horizontalViewport;
            _hbar.SmallChange = 48;
            _hbar.LargeChange = Math.Max(48, _horizontalViewport * 0.8);
            _hbar.Value = _horizontalOffset;
        }
        finally { _updatingHorizontalScrollBar = false; }
        _automationPeer?.QueueUpdate(ListingChange.Rows);
    }

    // ---- Layout -----------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size availableSize)
    {
        _vbar.Measure(availableSize);
        _hbar.Measure(availableSize);
        _automationOwners.Measure(availableSize);
        if (_renameOverlay is null && IsRenaming) _renameEditor.Measure(availableSize);
        if (_renameOverlay is null && _renameErrorBox.IsVisible) _renameErrorBox.Measure(availableSize);
        double w = double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height;
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double sbw = _vbar.DesiredSize.Width > 0 ? _vbar.DesiredSize.Width : 12;
        double hbh = HorizontalBarHeight;
        _layoutHeight = finalSize.Height;
        if (PictureMode)
        {
            int previousColumns = _pictureColumns;
            _hbar.IsVisible = false;
            _horizontalOffset = 0;
            for (int i = 0; i < 3; i++)
            {
                bool wasVisible = _vbar.IsVisible;
                _horizontalViewport = Math.Max(0, finalSize.Width - (wasVisible ? sbw : 0));
                _pictureColumns = Math.Max(1, (int)(_horizontalViewport / 184));
                ClampTop();
                UpdateScrollBar();
                if (wasVisible == _vbar.IsVisible) break;
            }
            _horizontalViewport = Math.Max(0, finalSize.Width - (_vbar.IsVisible ? sbw : 0));
            _pictureColumns = Math.Max(1, (int)(_horizontalViewport / 184));
            ClampTop();
            if (previousColumns != _pictureColumns) EnsureFocusVisible();
            UpdateScrollBar();
            _vbar.Arrange(new Rect(finalSize.Width - sbw, 0, sbw, finalSize.Height));
            _hbar.Arrange(new Rect(0, finalSize.Height, 0, 0));
            _automationOwners.Arrange(new Rect(finalSize));
            ArrangeRename(finalSize, _vbar.IsVisible ? sbw : 0);
            return finalSize;
        }
        for (int i = 0; i < 4; i++)
        {
            bool wasVertical = _vbar.IsVisible, wasHorizontal = _hbar.IsVisible;
            _horizontalViewport = Math.Max(0, finalSize.Width - (wasVertical ? sbw : 0));
            LayoutColumns(_horizontalViewport);
            _hbar.IsVisible = _contentExtent > _horizontalViewport + 0.5;
            ClampTop();
            UpdateScrollBar();
            if (wasVertical == _vbar.IsVisible && wasHorizontal == _hbar.IsVisible) break;
        }
        _horizontalViewport = Math.Max(0, finalSize.Width - (_vbar.IsVisible ? sbw : 0));
        LayoutColumns(_horizontalViewport);
        _hbar.IsVisible = _contentExtent > _horizontalViewport + 0.5;
        ClampTop();
        UpdateScrollBar();
        UpdateHorizontalScrollBar();
        _vbar.Arrange(new Rect(finalSize.Width - sbw, _headerHeight, sbw,
            Math.Max(0, finalSize.Height - _headerHeight - (_hbar.IsVisible ? hbh : 0))));
        _hbar.Arrange(new Rect(0, Math.Max(_headerHeight, finalSize.Height - hbh), _horizontalViewport, hbh));
        _automationOwners.Arrange(new Rect(finalSize));
        ArrangeRename(finalSize, _vbar.IsVisible ? sbw : 0);
        return finalSize;
    }

    private void LayoutColumns(double totalWidth)
    {
        int n = _columns.Length;
        _columnX = new double[n];
        _columnW = new double[n];
        double fixedSum = 0, starSum = 0;
        for (int i = 0; i < n; i++)
        {
            var c = _columns[i];
            double w = _widthOverrides.TryGetValue(i, out var ow) ? ow * ScaleOf(c) : c.Star ? c.Width : c.Width * ScaleOf(c);
            if (c.Star && !_widthOverrides.ContainsKey(i)) starSum += w;
            else fixedSum += w;
        }
        double minimumStarSpace = _columns.Where(c => c.Star).Sum(MinimumStarWidth);
        double starSpace = Math.Max(minimumStarSpace, totalWidth - fixedSum);
        double x = 0;
        for (int i = 0; i < n; i++)
        {
            var c = _columns[i];
            double w = _widthOverrides.TryGetValue(i, out var ow) ? ow * ScaleOf(c)
                : c.Star ? Math.Max(MinimumStarWidth(c),
                    starSpace * (c.Width / Math.Max(1, starSum))) : c.Width * ScaleOf(c);
            _columnX[i] = x;
            _columnW[i] = Math.Max(24, w);
            x += _columnW[i];
        }
        _contentExtent = x;
    }

    // ---- Rendering ----------------------------------------------------------------------------------------------

    public override void Render(DrawingContext dc)
    {
        long started = RenderTimed is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        long allocated = started == 0 ? 0 : GC.GetAllocatedBytesForCurrentThread();
        RenderCore(dc);
        RenderSelectionBox(dc);
        if (started != 0) RenderTimed?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    /// <summary>
    /// The column titles and the empty list's message are FileCat's words; the cells of the visible rows are data. The mark
    /// of the sorted column is no part of its title.
    /// </summary>
    IEnumerable<LayoutReportedText> ILayoutReportText.ReportTexts() => DrawnTexts.Of((dc, texts) =>
    {
        _reported = texts;
        try { RenderCore(dc); }
        finally { _reported = null; }
    });

    private void Report(string text, CellText drawn, double x, double y, bool isData) =>
        _reported?.Add(new LayoutReportedText(text, new Rect(x, y, drawn.Width, drawn.Height), drawn.IsTruncated, isData));

    internal static bool IsInCloudRoot(TabViewModel? tab) =>
        OperatingSystem.IsWindows() && tab is { Location: { IsFileSystem: true } location }
        && Core.FileSystem.CloudFiles.RootOf(location.Path, tab.Services.CloudSyncRoots) is not null;

    private void RenderCore(DrawingContext dc)
    {
        _renderedCells.Clear();
        _metadataContexts.Clear();
        if (!ReferenceEquals(_inspectionStore, _listing?.Store)) ClearMetadataContexts();
        _inspectionStore = _listing?.Store;
        // Icons are made for the pixels this display gives a 16-point icon (crisp at 125%, 150%, 200%).
        Tab?.Services.Icons.SetScale(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        var bounds = new Rect(Bounds.Size);
        bool active = IsActivePanel;
        bool inCloudRoot = IsInCloudRoot(Tab);
        dc.FillRectangle(active ? _bg : _bgInactive, bounds);
        if (PictureMode)
        {
            RenderPictureGrid(dc, bounds, active, inCloudRoot);
            return;
        }
        double contentWidth = _horizontalViewport > 0 ? _horizontalViewport : bounds.Width - (_vbar.IsVisible ? _vbar.Bounds.Width : 0);
        // New columns (another tab or location) can reach a frame before the next arrange lays them out.
        if (_columnW.Length != _columns.Length) LayoutColumns(contentWidth);
        RenderHeader(dc, contentWidth, active);

        var listing = _listing;
        if (listing is null) return;
        EnsureCacheStore();
        int count = listing.VisibleCount;
        double bodyHeight = Math.Max(0, bounds.Height - _headerHeight - (_hbar.IsVisible ? HorizontalBarHeight : 0));
        using (dc.PushClip(new Rect(0, _headerHeight, contentWidth, bodyHeight)))
        {
            if (_columnRules is { } rules)
                for (int i = 1; i < _columns.Length; i++)
                {
                    double x = _columnX[i] - _horizontalOffset;
                    if (x > 0 && x < contentWidth)
                        dc.FillRectangle(rules, new Rect(x, _headerHeight, 1, bodyHeight));
                }

            int cap = DrawnItemCapacity;
            // Scrolling must not keep every page it passed: a few pages of cells, so cached text dies young (GC).
            if (_textCache.Count > cap * _columns.Length * 3) ClearTextCache();
            int focused = listing.FocusedIndex;
            var visible = new HashSet<int>();
            for (int row = _topRow; row < Math.Min(count, _topRow + cap); row++)
                visible.Add(listing.GetStoreIndex(row));
            if (Tab is { } demandTab) demandTab.VisibleStoreIndices = visible;
            for (int row = _topRow; row < Math.Min(count, _topRow + cap); row++)
            {
                double y = _headerHeight + (row - _topRow) * _rowHeight;
                RenderRow(dc, listing, row, y, contentWidth, row == focused, active, inCloudRoot);
            }
            RenderEmptyState(dc, listing, count, contentWidth, bounds.Height);
        }
    }

    private void RenderHeader(DrawingContext dc, double width, bool active)
    {
        var rect = new Rect(0, 0, Bounds.Width, _headerHeight);
        dc.FillRectangle(_header, rect);
        // Active panel: a strong accent bar under the header (non-color cue: thickness).
        dc.FillRectangle(active ? _accent : _grid, new Rect(0, _headerHeight - (active ? 2 : 1), Bounds.Width, active ? 2 : 1));
        var sort = _listing?.Sort ?? default;
        using var clip = dc.PushClip(new Rect(0, 0, width, _headerHeight));
        using var transform = dc.PushTransform(Matrix.CreateTranslation(-_horizontalOffset, 0));
        for (int i = 0; i < _columns.Length; i++)
        {
            if (_columnX[i] + _columnW[i] < _horizontalOffset || _columnX[i] > _horizontalOffset + width) continue;
            var c = _columns[i];
            string title = c.DisplayHeader;
            if (c.SortField is { } sf && sf == sort.Field && (sf != SortField.Metadata || sort.MetadataId == c.MetadataId)) title += sort.Descending ? " ▼" : " ▲";
            using var ft = MakeText(title, _headerText, _typeface, _columnW[i] - 2 * Padding);
            double x = c.RightAlign ? _columnX[i] + _columnW[i] - Padding - ft.Width : _columnX[i] + Padding + (i == 0 ? IconSize + MarkGutter + 4 : 0);
            ft.Draw(dc, new Point(x, (_headerHeight - ft.Height) / 2));
            Report(c.DisplayHeader, ft, x - _horizontalOffset, (_headerHeight - ft.Height) / 2, isData: false);
            if (i > 0) dc.FillRectangle(_grid, new Rect(_columnX[i], 4, 1, _headerHeight - 8));
        }
    }

    /// <summary>
    /// A row's name color: marked, then under the active cursor, then unavailable; then NTFS-encrypted and compressed
    /// (green and blue as Explorer and Open Salamander draw them, in the theme's shades), which a hidden or system item
    /// keeps too, its icon being dimmed instead; then hidden, folder, archive, and program colors.
    /// </summary>
    internal IBrush NameBrush(in EntryData e, bool marked, bool cursor) =>
        NameBrush(e, marked, cursor, _highlightMatcher?.FirstMatch(e));

    private IBrush NameBrush(in EntryData e, bool marked, bool cursor, PanelHighlightRule? rule) =>
        marked ? (cursor ? _focusMarkedText : _markedText)
        : cursor ? _focusText
        : e.Has(EntryFlags.Unavailable) ? _dim
        : rule is not null && _highlightBrushes.TryGetValue(rule.Id, out var highlight)
            ? IsActivePanel ? highlight.ActiveName : highlight.InactiveName
        : e.Has(EntryFlags.Encrypted) ? _encrypted
        : e.Has(EntryFlags.Compressed) ? _compressed
        : e.Has(EntryFlags.Hidden) || e.Has(EntryFlags.System) ? _dim
        : e.IsContainer ? _dir
        : e.Has(EntryFlags.Container) ? _archive
        : IconProvider.Classify(e) == IconKind.Executable ? _exec
        : _text;

    /// <summary>
    /// Pending values use secondary ink, also on the active cursor. Quiet values keep the marked and active-cursor
    /// colors when they carry the row's state.
    /// </summary>
    internal IBrush MetadataBrush(in MetadataCellPresentation cell, IBrush rowBrush, bool marked, bool cursor) =>
        cell.State == Core.Metadata.MetadataState.Pending ? (cursor ? _focusSecondary : _muted)
        : cell.Quiet && !marked && !cursor ? _muted : rowBrush;

    private void RenderRow(DrawingContext dc, ListingModel listing, int row, double y, double width, bool focused, bool active, bool inCloudRoot)
    {
        var e = listing.GetVisible(row);
        int storeIndex = listing.GetStoreIndex(row);
        bool marked = listing.IsMarked(storeIndex);
        bool cursor = focused && active;
        var rowRect = new Rect(0, y, width, _rowHeight);

        var highlight = _highlightMatcher?.FirstMatchWithIndex(e);
        HighlightBrushes? highlightBrushes = highlight is { } matched && _highlightBrushes.TryGetValue(matched.Rule.Id, out var brushes)
            ? brushes : null;

        if (!marked && !cursor && highlightBrushes?.Background is { } rowBackground)
            dc.FillRectangle(rowBackground, rowRect);
        if (marked) dc.FillRectangle(_markedBg, rowRect);
        if (cursor) dc.FillRectangle(_focusBg, rowRect);
        if (marked) dc.FillRectangle(cursor ? _focusMarkedText : _markedText, new Rect(0, y + 1, 3, _rowHeight - 2));

        IBrush ordinaryBrush = NameBrush(e, marked, cursor, rule: null);
        IBrush highlightedNameBrush = NameBrush(e, marked, cursor, highlight?.Rule);
        int ordinaryStyle = marked ? (cursor ? 9 : 1) : cursor ? 2 : ReferenceEquals(ordinaryBrush, _dim) ? 3 : ReferenceEquals(ordinaryBrush, _dir) ? 4
            : ReferenceEquals(ordinaryBrush, _archive) ? 5 : ReferenceEquals(ordinaryBrush, _exec) ? 6
            : ReferenceEquals(ordinaryBrush, _compressed) ? 7 : ReferenceEquals(ordinaryBrush, _encrypted) ? 8 : 0;
        var typeface = marked ? _boldTypeface : _typeface;
        MetadataRowContext? metadataContext = null;
        MetadataCellPresentation MetadataCell(string id)
        {
            if (Tab is not { } owner) return MetadataCellPresentation.Inapplicable;
            var cell = owner.MetadataPresentation(e, storeIndex, id, metadataContext, demand: true, out metadataContext);
            if (metadataContext is not null)
            {
                _metadataContexts[storeIndex] = metadataContext;
                if (focused) _focusedMetadataContext = metadataContext;
            }
            return cell;
        }

        using (dc.PushTransform(Matrix.CreateTranslation(-_horizontalOffset, 0)))
        for (int i = 0; i < _columns.Length; i++)
        {
            var c = _columns[i];
            IBrush textBrush = i == 0 ? highlightedNameBrush : ordinaryBrush;
            int style = i == 0 && !marked && !cursor && highlightBrushes is not null && highlight is { } custom
                ? 10 + custom.Index : ordinaryStyle;
            double colX = _columnX[i];
            double colW = _columnW[i];
            if (colX + colW < _horizontalOffset || colX > _horizontalOffset + width)
            {
                // Only the focused row that is being painted has this horizontal demand exception.
                if (focused && c.Field == ColumnField.Metadata && c.MetadataId is { } hiddenId) _ = MetadataCell(hiddenId);
                continue;
            }
            double textX = colX + Padding;
            double avail = colW - 2 * Padding;
            if (i == 0)
            {
                double iconX = colX + MarkGutter;
                var icons = Tab?.Services.Icons;
                GitStatusKind git = _gitStatuses?.ForName(e.Name) ?? GitStatusKind.None;
                // A Git state is FileCat's own mark: an installed overlay (TortoiseGit's) drawn at 16 pixels hardly reads.
                var shellOverlay = _gitStatuses is not { TrackedOnly: false } || git != GitStatusKind.None
                    ? null : icons?.ShellOverlayIcon(e, Tab!.Location, git);
                var icon = shellOverlay ?? icons?.GetIcon(e, Tab!.Location);
                if (!marked && !cursor && icon is not null && highlightBrushes?.IconColor is { } iconColor)
                    icon = icon is DrawingImage && shellOverlay is null
                        ? icons!.VectorForRule(IconProvider.Classify(e), iconColor)
                        : icons?.TintForRule(icon, iconColor) ?? icon;
                if (icon is not null)
                {
                    var iconRect = new Rect(iconX, y + (_rowHeight - IconSize) / 2, IconSize, IconSize);
                    bool dimIcon = e.Has(EntryFlags.Hidden) || e.Has(EntryFlags.System) || e.Has(EntryFlags.Unavailable);
                    using (dimIcon ? dc.PushOpacity(0.5) : default(DrawingContext.PushedState?))
                    {
                        dc.DrawImage(icon, iconRect);
                    }
                    if (shellOverlay is null && (Core.FileSystem.EntryPresentation.IsLink(e, Tab?.Location) || IconProvider.IsShortcut(e))) dc.DrawImage(icons!.LinkOverlay, iconRect);
                    if (shellOverlay is null && e.Kind is EntryKind.File or EntryKind.Directory && icons?.GitOverlay(git) is { } gitOverlay)
                        dc.DrawImage(gitOverlay, iconRect);
                    // What checking it against the checksums and signatures beside it found (D-57): only in folders that have them.
                    if (e.Kind == EntryKind.File && Tab is { HasSidecars: true } checking && checking.Verification(e, storeIndex) is { } verified
                        && icons?.VerificationOverlay(verified.State) is { } verifiedOverlay)
                        dc.DrawImage(verifiedOverlay, iconRect);
                    if (e.Kind is EntryKind.File or EntryKind.Directory
                        && Core.FileSystem.EntryPresentation.IsWindowsFileSystem(e, Tab?.Location)
                        && icons?.CloudOverlay(Core.FileSystem.CloudFiles.StateOf((FileAttributes)e.Attributes, inCloudRoot, e.NativeReparseTag)) is { } cloudOverlay)
                        dc.DrawImage(cloudOverlay, iconRect);
                }
                textX = iconX + IconSize + 4;
                avail = colX + colW - textX - Padding;
            }
            if (avail < 4) continue;
            if (c.Field == ColumnField.Metadata && c.MetadataId is { } metadataId)
            {
                // Metadata changes state (pending -> value), so it is not cached with the static cells.
                var cell = MetadataCell(metadataId);
                bool pending = cell.State == Core.Metadata.MetadataState.Pending;
                var mtext = Formatters.SafeName(cell.Text);
                if (mtext.Length == 0) continue;
                using var mft = MakeText(mtext, MetadataBrush(cell, textBrush, marked, cursor), typeface, avail);
                double mx = c.RightAlign ? colX + colW - Padding - mft.Width : textX;
                mft.Draw(dc, new Point(mx, y + (_rowHeight - mft.Height) / 2));
                Report(mtext, mft, mx - _horizontalOffset, y + (_rowHeight - mft.Height) / 2, isData: true);
                _renderedCells[(row, i)] = new RenderedCell(storeIndex, e.Name, e.Kind, mtext, mft.IsTruncated, cell.Detail, cell.NeedsExplanation, pending, cell.Lines);
                continue;
            }
            long key = ((long)storeIndex << 16) | ((long)i << 8) | (uint)style;
            if (!_textCache.TryGetValue(key, out var ft) || Math.Abs(ft.MaxWidth - avail) > 0.5)
            {
                var s = CellString(e, c);
                ft?.Dispose();
                _textCache.Remove(key);
                if (s.Length == 0) continue;
                ft = MakeText(s, textBrush, typeface, avail);
                _textCache[key] = ft;
            }
            double x = c.RightAlign ? colX + colW - Padding - ft.Width : textX;
            ft.Draw(dc, new Point(x, y + (_rowHeight - ft.Height) / 2));
            Report(ft.Source, ft, x - _horizontalOffset, y + (_rowHeight - ft.Height) / 2, isData: true);
            _renderedCells[(row, i)] = new RenderedCell(storeIndex, e.Name, e.Kind, ft.Source, ft.IsTruncated);
        }

        if (focused)
        {
            var r = rowRect.Deflate(new Thickness(0.5, 0.5, 0.5, 0.5));
            if (active)
            {
                dc.DrawRectangle(null, new Pen(_focusBorder, 1.5), r);
            }
            else
            {
                dc.DrawRectangle(null, new Pen(_focusInactive, 1, new DashStyle([2, 2], 0)), r);
            }
        }
    }

    private void RenderEmptyState(DrawingContext dc, ListingModel listing, int count, double width, double height)
    {
        bool parentShown = listing.HasParentRow && listing.QuickNameFilter is null;
        int realRows = count - (parentShown ? 1 : 0);
        string? message = null;
        IBrush brush = _muted;
        if (listing.State == ListingState.Failed)
        {
            message = Fmt.Lines(Finished(listing.Error) ?? ControlsMsg.LocationCannotBeListedText, ControlsMsg.RetryOrGoUpText());
            brush = _error;
        }
        else if (listing.State == ListingState.Loading && realRows <= 0)
        {
            if (_showLoadingHint) message = Fmt.Gap(Finished(listing.LoadingProgress) ?? ControlsMsg.LoadingListingText, ControlsMsg.EscStopsText());
        }
        else if (realRows <= 0 && listing.State == ListingState.Complete)
        {
            message = listing.QuickNameFilter is not null
                ? ControlsMsg.NoMatchingItems()
                : listing.Filter is not null && listing.TotalCount > 0
                ? ControlsMsg.NoItemsMatchFilter(listing.Filter.Text)
                : Core.Search.ResultSetProvider.IsWorkingSetList(listing.Location)
                    ? ControlsMsg.NoWorkingSets()
                    : listing.Location?.Scheme == Schemes.HiddenData
                    ? listing.SupplementaryInventory?.Description.ToString() ?? ControlsMsg.SupplementaryInventoryNotInspected
                    : ControlsMsg.LocationEmpty;
        }
        if (message is null) return;
        var ft = new FormattedText(message, Loc.Language.Culture, FlowDirection.LeftToRight, _typeface, FontSize > 0 ? FontSize : 13, brush)
        {
            TextAlignment = TextAlignment.Center,
            MaxTextWidth = Math.Max(50, width - 40),
        };
        double top = Math.Min(_headerHeight + (parentShown ? _rowHeight : 0) + 24, Math.Max(_headerHeight, height / 2 - ft.Height));
        dc.DrawText(ft, new Point(20, top));
        _reported?.Add(new LayoutReportedText(message, new Rect(20 + (ft.MaxTextWidth - ft.Width) / 2, top, ft.Width, ft.Height), Trimmed: false, IsData: false));
    }

    /// <summary>What the listing says about itself: a text that its provider or the model has finished.</summary>
    private static LocalizedText? Finished([DisplayText] string? text) => text is null ? null : LocalizedText.Rendered(text);

    /// <summary>
    /// What a provider says about its item. Its names are safe already; the marks of the direction that a finished text
    /// may hold around them are taken off, so that they are not shown as escapes.
    /// </summary>
    [DisplayText]
    private static string ProviderText(string? text) => Formatters.SafeName(TextDirection.StripIsolates(text ?? string.Empty));

    /// <summary>Simple-script text becomes a glyph run; anything needing shaping or font fallback is formatted.</summary>
    private CellText MakeText(string s, IBrush brush, Typeface typeface, double maxWidth)
    {
        var glyphs = typeface == _boldTypeface ? _boldGlyphs : _glyphs;
        return glyphs?.TryLayout(s, brush, maxWidth) ?? Controls.CellText.Formatted(s, brush, typeface, FontSize > 0 ? FontSize : 13, maxWidth);
    }

    internal string CellString(in EntryData e, ColumnSpec column) => column.Field switch
    {
        ColumnField.Name => DisplayName(e),
        ColumnField.Extension => e.IsContainer ? string.Empty : Formatters.SafeName(NameParts.GetExtension(e.Name)),
        ColumnField.Size => Formatters.SizeCell(e, Tab?.Location),
        ColumnField.Modified => e.Kind == EntryKind.Parent ? string.Empty : Formatters.Date(e, column.Seconds),
        ColumnField.Created => e.Kind == EntryKind.Parent ? string.Empty : Formatters.Date(e.Created),
        ColumnField.Attributes => Formatters.Attributes(e, Tab?.Location),
        ColumnField.Folder => Formatters.SafeName(Tab?.GetFolderText(e) ?? string.Empty),
        ColumnField.Kind => ProviderText(Tab?.GetKindText(e)),
        ColumnField.Details => ProviderText(Tab?.GetDetailsText(e)),
        _ => string.Empty,
    };

    private string DisplayName(in EntryData e)
    {
        if (e.Kind == EntryKind.RegistryValue && e.Name.Length == 0) return ControlsMsg.DefaultValueName;
        if (e.Kind == EntryKind.Drive && e.Tag is Core.FileSystem.DriveTag t)
            return Formatters.SafeName(e.Name) + "  " + (string.IsNullOrEmpty(t.Label) ? t.DriveType : Formatters.SafeName(t.Label));
        bool showExt = !_columns.Any(c => c.Field == ColumnField.Extension);
        var name = e.IsContainer || showExt ? e.Name : NameParts.GetExtension(e.Name).Length > 0 ? NameParts.GetStem(e.Name) : e.Name;
        return Formatters.SafeName(name);
    }

    // ---- Keyboard ------------------------------------------------------------------------------------------------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        ClearNameClick();
        if (e.Handled || _listing is null || IsRenaming) return;
        if (e.Key == Key.I && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            if (FocusedInspectionText() is { } report) InspectRequested?.Invoke(this, report);
            e.Handled = true;
            return;
        }
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool other = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        if (!shift && !other && _hbar.IsVisible && e.Key is Key.Left or Key.Right)
        {
            ScrollToHorizontalOffset(_horizontalOffset + (e.Key == Key.Right ? 64 : -64));
            e.Handled = true;
            return;
        }
        if (other) return;
        int f = Math.Max(0, _listing.FocusedIndex);
        int count = _listing.VisibleCount;
        int cap = VisibleRowCapacity;
        int target = e.Key switch
        {
            Key.Left when PictureMode => f - 1,
            Key.Right when PictureMode => f + 1,
            Key.Up => f - (PictureMode ? _pictureColumns : 1),
            Key.Down => f + (PictureMode ? _pictureColumns : 1),
            Key.PageUp => f - Math.Max(1, cap - 1),
            Key.PageDown => f + Math.Max(1, cap - 1),
            Key.Home => 0,
            Key.End => count - 1,
            _ => int.MinValue,
        };
        if (target == int.MinValue)
        {
            if (!shift) _extendState = null;
            return;
        }
        _wheelRows.Reset();
        e.Handled = true;
        target = Math.Clamp(target, 0, Math.Max(0, count - 1));
        if (shift)
        {
            // Commander-style: Shift+movement marks (or unmarks) the rows passed over.
            _extendState ??= !_listing.IsVisibleMarked(f);
            bool inclusive = e.Key is Key.Home or Key.End;
            if (target > f) _listing.SetMarkRange(f, inclusive ? target : target - 1, _extendState.Value);
            else if (target < f) _listing.SetMarkRange(inclusive ? target : target + 1, f, _extendState.Value);
            else _listing.SetMark(f, _extendState.Value);
        }
        else
        {
            _extendState = null;
        }
        _listing.SetFocus(target);
        Tab?.OnUserMovedFocus();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) _extendState = null;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InputClient.Cancel(Tab);
        // KeyUp may go to another control/window; never continue its mark/unmark intent on return.
        EndInputGesture();
        _automationPeer?.QueueUpdate(ListingChange.Focus);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => EndInputGesture();

    private void EndInputGesture()
    {
        // Some platforms retain the window's focused control while another native window is active.
        _extendState = null;
        _dragStart = null;
        _pressArgs = null;
        _pressedRow = -1;
        ClearNameClick();
        EndRightPress();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _automationPeer?.QueueUpdate(ListingChange.Focus);
    }

    private void ResetSelectionGesture()
    {
        _anchorStore = null;
        _anchorStoreIndex = -1;
        EndInputGesture();
    }

    private void ClearNameClick()
    {
        _nameClickStore = null;
        _nameClickStoreIndex = -1;
        _nameClickName = null;
        _secondNameClick = false;
    }

    private bool IsOnFilename(Point pos, int row)
    {
        if (_listing is null || _listing.GetVisible(row).Kind == EntryKind.Parent) return false;
        if (PictureMode)
        {
            var tile = PictureTileBounds(row);
            return pos.X >= tile.X + 6 && pos.X < tile.Right - 6 &&
                   pos.Y >= tile.Bottom - 39 && pos.Y < tile.Bottom - 10;
        }
        int col = ColumnAt(pos);
        if (col < 0 || _columns[col].Field != ColumnField.Name) return false;
        double left = _columnX[col] + (col == 0 ? MarkGutter + IconSize + 4 : Padding);
        double available = _columnX[col] + _columnW[col] - Padding - left;
        if (available <= 0) return false;
        var entry = _listing.GetVisible(row);
        double textWidth = Math.Min(available, TextWidth(DisplayName(entry),
            _listing.IsVisibleMarked(row) ? _boldTypeface : _typeface, FontSize > 0 ? FontSize : 13));
        double x = pos.X + _horizontalOffset;
        return x >= left && x <= left + textWidth + 2;
    }

    internal static bool IsSecondNameClick(bool sameStore, bool sameEntry, int clickCount, TimeSpan elapsed) =>
        sameStore && sameEntry && clickCount == 1 && elapsed <= TimeSpan.FromSeconds(4);

    private int ResolveRangeAnchor()
    {
        if (_listing is null) return -1;
        int row = ReferenceEquals(_anchorStore, _listing.Store)
            ? _listing.GetVisibleIndex(_anchorStoreIndex) : -1;
        if (row >= 0) return row;
        // Capture the fallback identity once so repeated Shift-clicks extend from the same item.
        row = _listing.FocusedIndex;
        if (row >= 0) SetRangeAnchor(row);
        return row;
    }

    private void SetRangeAnchor(int row)
    {
        _anchorStore = _listing!.Store;
        _anchorStoreIndex = _listing.GetStoreIndex(row);
    }

    // ---- Pointer --------------------------------------------------------------------------------------------------

    private int RowAt(Point p)
    {
        if (!IsInListBody(p)) return -1;
        if (PictureMode)
        {
            int pictureRow = _topRow + (int)(p.Y / PictureTileHeight) * _pictureColumns +
                      Math.Min(_pictureColumns - 1, (int)(p.X / Math.Max(1, PictureTileWidth)));
            return _listing is not null && pictureRow < _listing.VisibleCount ? pictureRow : -1;
        }
        int row = _topRow + (int)((p.Y - _headerHeight) / _rowHeight);
        return _listing is not null && row < _listing.VisibleCount ? row : -1;
    }

    /// <summary>
    /// The column a header border drag resizes. A fill column's right border resizes the column after it (dragging
    /// right narrows that one), so the fill column keeps absorbing the window width; the last fill border does nothing.
    /// </summary>
    private int ColumnEdgeAt(Point p) => ResizeTargetAt(p, out _);

    private int ResizeTargetAt(Point p, out bool inverse)
    {
        inverse = false;
        if (PictureMode) return -1;
        if (p.Y >= _headerHeight || p.X < 0 || p.X >= _horizontalViewport) return -1;
        double x = p.X + _horizontalOffset;
        for (int i = 0; i < _columns.Length; i++)
        {
            double right = _columnX[i] + _columnW[i];
            if (Math.Abs(x - right) > ResizeGrip) continue;
            if (!_columns[i].Star) return i;
            if (i + 1 < _columns.Length && !_columns[i + 1].Star)
            {
                inverse = true;
                return i + 1;
            }
            return -1;
        }
        return -1;
    }

    private int ColumnAt(Point p)
    {
        if (PictureMode) return p.X >= 0 && p.X < _horizontalViewport ? 0 : -1;
        if (p.X < 0 || p.X >= _horizontalViewport) return -1;
        double x = p.X + _horizontalOffset;
        for (int i = 0; i < _columns.Length; i++)
        {
            if (x >= _columnX[i] && x < _columnX[i] + _columnW[i]) return i;
        }
        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // A drag is in progress: a press meanwhile (a pen's barrel button, a finger) neither takes the drag over nor
        // starts another gesture. (Another button of the same mouse arrives as a move, not a press.)
        if (_resizingColumn >= 0 || _rightPress is not null)
        {
            e.Handled = true;
            return;
        }
        Focus();
        ActivateRequested?.Invoke(this, EventArgs.Empty);
        var point = e.GetCurrentPoint(this);
        var pos = point.Position;
        if (_listing is null) return;
        _extendState = null; // A pointer gesture does not inherit a keyboard range's mark/unmark choice.

        int edge = ResizeTargetAt(pos, out bool inverse);
        if (edge >= 0 && point.Properties.IsLeftButtonPressed)
        {
            ClearNameClick();
            _resizeInverse = inverse;
            _resizeStartX = pos.X;
            _resizeStartWidth = _columnW[edge];
            _resizeScale = ScaleOf(_columns[edge]);
            _resizeOldOverride = _widthOverrides.TryGetValue(edge, out var own) ? own : null;
            _resizePointer = e.Pointer;
            _resizingColumn = edge; // last: a drag is under way only with all of the above in place
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!PictureMode && pos.Y < _headerHeight)
        {
            ClearNameClick();
            int col = ColumnAt(pos);
            if (col >= 0 && point.Properties.IsLeftButtonPressed && _columns[col] is { Field: ColumnField.Metadata or ColumnField.Folder, MetadataId: { } mid }) Tab?.SortByMetadata(mid);
            else if (col >= 0 && point.Properties.IsLeftButtonPressed && _columns[col].SortField is { } sf) Tab?.SortBy(sf);
            else if (point.Properties.IsRightButtonPressed) HeaderContextRequested?.Invoke(this, pos);
            e.Handled = true;
            return;
        }

        int row = RowAt(pos);
        if (point.Properties.IsMiddleButtonPressed)
        {
            ClearNameClick();
            if (row >= 0) MiddleClickRequested?.Invoke(this, row);
            e.Handled = true;
            return;
        }
        if (point.Properties.IsRightButtonPressed)
        {
            ClearNameClick();
            if (IsInListBody(pos)) BeginRightPress(e, pos, row);
            e.Handled = true;
            return;
        }
        if (row < 0)
        {
            ClearNameClick();
            e.Handled = true;
            return;
        }
        var mods = e.KeyModifiers;
        // macOS uses Command for additive selection; a physical Control-click is
        // commonly converted into a context click before it reaches this control.
        if ((mods & KeyModifiers.Control) != 0 ||
            OperatingSystem.IsMacOS() && (mods & KeyModifiers.Meta) != 0)
        {
            ClearNameClick();
            _listing.ToggleMark(row);
            _listing.SetFocus(row);
        }
        else if ((mods & KeyModifiers.Shift) != 0)
        {
            ClearNameClick();
            int from = ResolveRangeAnchor();
            if (from < 0) from = row;
            _listing.SetMarkRange(from, row, true);
            _listing.SetFocus(row);
        }
        else
        {
            bool onName = IsOnFilename(pos, row);
            int storeIndex = _listing.GetStoreIndex(row);
            string name = _listing.GetVisible(row).Name;
            bool secondNameClick = onName && IsSecondNameClick(ReferenceEquals(_nameClickStore, _listing.Store),
                _nameClickStoreIndex == storeIndex && _nameClickName == name,
                e.ClickCount, Stopwatch.GetElapsedTime(_nameClickAt));
            ClearNameClick();
            _secondNameClick = secondNameClick;
            _listing.SetFocus(row);
            SetRangeAnchor(row);
            if (e.ClickCount >= 2)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            _dragStart = pos;
            _pressedRow = row;
            _pressArgs = e;
            if (onName)
            {
                _nameClickStore = _listing.Store;
                _nameClickStoreIndex = storeIndex;
                _nameClickName = name;
            }
        }
        Tab?.OnUserMovedFocus();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_rightPress is { } rightPress)
        {
            if (!ReferenceEquals(e.Pointer, rightPress.Pointer)) return;
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsRightButtonPressed) MoveRightPress(rightPress, point.Position);
            else if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
                ReleaseRightPress(rightPress, point.Position);
            else EndRightPress();
            e.Handled = true;
            return;
        }
        var pos = e.GetPosition(this);
        if (_resizingColumn >= 0)
        {
            if (!ReferenceEquals(e.Pointer, _resizePointer)) return; // the drag is the held pointer's
            double delta = pos.X - _resizeStartX;
            double w = Math.Max(30, _resizeStartWidth + (_resizeInverse ? -delta : delta));
            _widthOverrides[_resizingColumn] = w / _resizeScale;
            ClearTextCache();
            WithdrawTip();
            InvalidateArrange();
            InvalidateVisual();
            return;
        }
        Cursor = ColumnEdgeAt(pos) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
        UpdateTip(pos);
        if (_dragStart is { } start && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (PassedDragThreshold(start, pos))
            {
                _dragStart = null;
                ClearNameClick();
                if (_pressedRow >= 0 && _pressArgs is { } press) DragRequested?.Invoke(this, press);
            }
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        // Still within the list: the pointer is now over something shown above it, as this list's own tooltip is when
        // there is no room for it beside the pointer (Reparse type's help, the tallest, on a short screen). The tip still
        // describes that point; withdrawing it closed the tooltip as soon as it covered the pointer (I665).
        if (new Rect(Bounds.Size).Contains(e.GetPosition(this))) return;
        UpdateTip(null);
    }

    private string? _tip;
    /// <summary>Whether the tip is a header's help, which no row's change makes stale (see <see cref="ClearTip"/>).</summary>
    private bool _tipIsHeader;

    /// <summary>
    /// Rendered, clipped cells supply their safe full value. Pointer movement never calls metadata providers.
    /// Verification icons retain their own status tip; ordinary short cells stay quiet.
    /// </summary>
    private void UpdateTip(Point? pos)
    {
        if (PictureMode)
        {
            string? pictureTip = pos is { } picturePoint && RowAt(picturePoint) is var pictureRow and >= 0 && _listing is { } pictureListing
                ? Formatters.SafeName(pictureListing.GetVisible(pictureRow).Name) : null;
            _tipIsHeader = false;
            if (_tip == pictureTip) return;
            _tip = pictureTip;
            ToolTip.SetTip(this, pictureTip);
            return;
        }
        string? tip = null;
        Control? richTip = null;
        bool headerHelp = false;
        if (pos is { } header && header.Y >= 0 && header.Y < _headerHeight && ColumnAt(header) is var headerColumn and >= 0)
        {
            if (HeaderTip(_columns[headerColumn]) is { } headerTip) (richTip, tip, headerHelp) = (headerTip, headerTip.Text, true);
        }
        else if (pos is { } p && _listing is { } listing && RowAt(p) is var row and >= 0 && ColumnAt(p) is var col and >= 0)
        {
            bool overIcon = col == 0 && p.X + _horizontalOffset >= _columnX[0] + MarkGutter &&
                p.X + _horizontalOffset < _columnX[0] + MarkGutter + IconSize + 2;
            bool overCell = _columns[col] is { Field: ColumnField.Metadata, MetadataId: "verified" };
            var entry = listing.GetVisible(row);
            var verified = (overIcon || overCell) && entry.Kind == EntryKind.File && Tab is { HasSidecars: true } tab
                ? tab.VerificationTip(entry, listing.GetStoreIndex(row)) : null;
            tip = verified;
            if (overIcon && GitStatusLabel(_gitStatuses?.ForName(entry.Name) ?? GitStatusKind.None,
                    _gitStatuses?.TrackedOnly == true && entry.Kind == EntryKind.Directory) is { } gitLabel)
                tip = verified is null ? gitLabel : Fmt.Lines(verified, gitLabel);
            if (tip is null && _renderedCells.TryGetValue((row, col), out var cell) &&
                cell.StoreIndex == listing.GetStoreIndex(row) && cell.Name == entry.Name && cell.Kind == entry.Kind &&
                !cell.SuppressTooltip && cell.Text.Length > 0 && (cell.Clipped || cell.NeedsExplanation))
            {
                // A field's own explanation lines are laid out by their kinds; any other detail stays plain text.
                if (cell.Lines is { } lines)
                {
                    var valueTip = new ValueTip(_columns[col].DisplayHeader, cell.Text, lines);
                    richTip = valueTip;
                    tip = valueTip.Text;
                }
                else tip = Fmt.Lines(CellTip(entry, _columns[col], cell.Text),
                    string.IsNullOrEmpty(cell.Detail) ? null : LocalizedText.Rendered(cell.Detail));
            }
            if (tip is null && _columns[col].Field is ColumnField.Name or ColumnField.Extension)
                tip = IdentityTip(entry);
        }
        // l10n: technical (the longest tooltip; nothing reads its words, and the line end after a cut closes every isolate)
        if (tip is { Length: > 8192 }) tip = tip[..8192] + "…\n" + ControlsMsg.ShowsCompleteFocusedRow();
        _tipIsHeader = headerHelp;
        // l10n: same-process (the tooltip on the screen is compared with the new one)
        if (tip == _tip) return;
        _tip = tip;
        ToolTip.SetTip(this, (object?)richTip ?? tip);
    }

    /// <summary>
    /// A header's tooltip, laid out as the toolbar's are in the theme's tooltip styles: the column's title, what the column
    /// shows where the title cannot say it (<see cref="ColumnDescriptions.HeaderHelp"/>), then hints in the muted color:
    /// where to look further, and how clicking it sorts. A header with nothing to add has none.
    /// </summary>
    internal RichTip? HeaderTip(ColumnSpec column)
    {
        Core.Commands.KeyChord? key = Tab?.Services.Keymap.GetChords(Core.Commands.CommandIds.FileRecord) is [var first, ..] ? first : null;
        var help = ColumnDescriptions.HeaderHelpFor(column, OperatingSystem.IsWindows(), key, OperatingSystem.IsLinux());
        if (help is null && column.SortField is null) return null;
        string? sort = column.SortField is null ? null : ControlsMsg.ClickToSort;
        return new RichTip(column.DisplayHeader, detail: help?.Lead, hints: [.. help?.Hints ?? [], sort], legend: help?.Legend);
    }

    private static LocalizedText CellTip(in EntryData entry, ColumnSpec column, [DisplayText] string text) =>
        column.Field is ColumnField.Name or ColumnField.Extension ? FullName(entry.Name)
            : Fmt.LabelValue(column.DisplayHeader, LocalizedText.Rendered(text));

    /// <summary>The whole name, and the characters in it that show nothing.</summary>
    private static LocalizedText FullName(string name) => Fmt.Lines(
        Fmt.LabelValue(ControlsMsg.FullNameText, LocalizedText.Of(MessageArg.Name(name, ushort.MaxValue))),
        DisplayNameEscaping.DescribeHiddenNameCharacters(name));

    /// <summary>
    /// Withdraws a row's tip, which can describe what its row no longer shows: values read since, rows that moved. A
    /// header's help stays, as it describes its column whatever the rows show: withdrawn each time values arrived, it closed
    /// while a folder's values were being read (I665). <see cref="WithdrawTip"/> withdraws that too.
    /// </summary>
    private void ClearTip()
    {
        if (!_tipIsHeader) WithdrawTip();
    }

    /// <summary>Withdraws the tip, a header's help too: the columns, their widths, or where they are scrolled changed.</summary>
    private void WithdrawTip()
    {
        _tipIsHeader = false;
        if (_tip is null) return;
        _tip = null;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
    }

    private void ClearMetadataContexts()
    {
        _metadataContexts.Clear();
        _focusedMetadataContext = null;
        _inspectionStore = null;
    }

    /// <summary>Full values for the focused row, without starting metadata work from a key or pointer event.</summary>
    internal string? FocusedInspectionText()
    {
        if (_listing is not { } listing) return null;
        int row = listing.FocusedIndex;
        if (row < 0 || row >= listing.VisibleCount) return null;
        var entry = listing.GetVisible(row);
        if (entry.Kind == EntryKind.Parent) return null;
        int storeIndex = listing.GetStoreIndex(row);
        string safeName = Formatters.SafeName(entry.Name);
        const int limit = 1_048_576;
        var report = new StringBuilder().AppendLine(Fmt.LabelValue(ControlsMsg.FocusedItemText, LocalizedText.Of(MessageArg.Name(entry.Name, ushort.MaxValue))));
        if (Core.FileSystem.EntryPresentation.Kind(entry, Tab?.Location) is { Length: > 0 } kind)
            report.AppendLine(Fmt.LabelValue(ControlsMsg.ObservedKindText, LocalizedText.Rendered(kind)));
        if (Core.FileSystem.EntryPresentation.IsWindowsFileSystem(entry, Tab?.Location))
        {
            if (entry.NativeReparseTag != 0) report.AppendLine(ControlsMsg.ObservedReparseTag("0x" + entry.NativeReparseTag.ToString("X8", CultureInfo.InvariantCulture)));
            if (Core.FileSystem.CloudFiles.Observe((FileAttributes)entry.Attributes, IsInCloudRoot(Tab), reparseTag: entry.NativeReparseTag)
                is { Indicator: not Core.FileSystem.CloudState.None } cloud)
                report.AppendLine(cloud.Description);
        }
        report.AppendLine(ControlsMsg.FileDetailsNotInspected);
        if (safeName != entry.Name) report.AppendLine(Formatters.DescribeHiddenNameCharacters(entry.Name));
        for (int col = 0; col < _columns.Length; col++)
        {
            var spec = _columns[col];
            string value;
            string detail = "";
            if (spec.Field == ColumnField.Name) value = safeName;
            else if (spec.Field == ColumnField.Metadata && spec.MetadataId is { } fieldId && Tab is { } tab)
            {
                var context = _metadataContexts.GetValueOrDefault(storeIndex) ?? _focusedMetadataContext;
                var cell = tab.MetadataPresentation(entry, storeIndex, fieldId, context, demand: false);
                if (!cell.Applicable) continue;
                value = Formatters.SafeName(cell.InspectionValue);
                detail = cell.Detail;
            }
            else if (_renderedCells.TryGetValue((row, col), out var rendered) &&
                rendered.StoreIndex == storeIndex && rendered.Name == entry.Name && rendered.Kind == entry.Kind)
                value = rendered.Text;
            else if (spec.Field == ColumnField.Metadata) value = ControlsMsg.ValueNotYetDisplayed;
            else value = CellString(entry, spec);
            if (value.Length == 0) continue;
            if (detail.Length > 0) value += "\n    " + detail.Replace("\n", "\n    ", StringComparison.Ordinal);
            string header = spec.DisplayHeader;
            int room = limit - report.Length - header.Length - 2;
            bool cut = value.Length > room;
            if (cut) value = string.Concat(value.AsSpan(0, Math.Max(0, room)), "…");
            report.AppendLine(Fmt.LabelValue(spec.DisplayHeader, LocalizedText.Rendered(value)));
            if (!cut) continue;
            report.Append(ControlsMsg.InspectionLimited(limit));
            break;
        }
        return report.ToString();
    }

    internal static string? IdentityTip(in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return null;
        return Formatters.SafeName(entry.Name) == entry.Name ? null : FullName(entry.Name);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_rightPress is { } rightPress && ReferenceEquals(e.Pointer, rightPress.Pointer))
        {
            e.Handled = true;
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsRightButtonPressed) ReleaseRightPress(rightPress, point.Position);
            return;
        }
        if (_dragStart is not null && _listing is { } listing && _pressedRow >= 0 &&
            ReferenceEquals(_nameClickStore, listing.Store) &&
            _nameClickStoreIndex == listing.GetStoreIndex(_pressedRow) &&
            _nameClickName == listing.GetVisible(_pressedRow).Name &&
            RowAt(e.GetPosition(this)) == _pressedRow && IsOnFilename(e.GetPosition(this), _pressedRow))
        {
            if (_secondNameClick)
            {
                ClearNameClick();
                RenameRequested?.Invoke(this, EventArgs.Empty);
            }
            else _nameClickAt = Stopwatch.GetTimestamp();
        }
        else ClearNameClick();
        _dragStart = null;
        _pressArgs = null;
        _pressedRow = -1;
        if (_resizingColumn >= 0 && ReferenceEquals(e.Pointer, _resizePointer))
        {
            _resizePointer = null;
            FinishColumnResize(e.Pointer);
        }
    }

    /// <summary>
    /// A border drag ends with the width as drawn. The profile keeps it for every tab using it (and across restarts), at
    /// the default font's scale as the override holds it (the width the user sees is the stored one times the font's);
    /// stored, rounded and kept within the profile's limits, it is what this list draws too, as every other list on the
    /// profile does. A view with columns of its own keeps it for itself.
    /// </summary>
    private void FinishColumnResize(IPointer? release)
    {
        int column = _resizingColumn;
        _resizingColumn = -1;
        release?.Capture(null);
        if (_widthOverrides.TryGetValue(column, out var width) && column < _columns.Length &&
            Tab?.SetColumnWidth(column, width) == true && _widthOverrides.Remove(column))
        {
            InvalidateArrange();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// A border drag stops where it is when the columns it was on are replaced (another tab, profile or view): the column
    /// it held may be gone, and its width is not stored for another.
    /// </summary>
    private void CancelColumnResize()
    {
        if (_resizingColumn < 0) return;
        int column = _resizingColumn;
        _resizingColumn = -1;
        // The column as it was before the drag (what the profile or this view keeps), not as the drag left it.
        if (_resizeOldOverride is { } old) _widthOverrides[column] = old;
        else _widthOverrides.Remove(column);
        InvalidateArrange();
        InvalidateVisual();
        var pointer = _resizePointer;
        _resizePointer = null;
        if (ReferenceEquals(pointer?.Captured, this)) pointer!.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(e.Pointer, _rightPress?.Pointer)) EndRightPress();
        // Another window or control took the pointer mid-drag: the drag ends as a release would end it.
        if (_resizingColumn < 0 || !ReferenceEquals(e.Pointer, _resizePointer)) return;
        _resizePointer = null;
        FinishColumnResize(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ClearNameClick();
        if (_hbar.IsVisible && (Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) || (e.KeyModifiers & KeyModifiers.Shift) != 0))
        {
            _wheelRows.Reset();
            double delta = Math.Abs(e.Delta.X) > 0 ? e.Delta.X : e.Delta.Y;
            ScrollToHorizontalOffset(_horizontalOffset - delta * 48);
            e.Handled = true;
            return;
        }
        int previousTop = _topRow;
        if (e.Delta.Y != 0) _listing?.CancelVisitViewport();
        int maxTop = Math.Max(0, (_listing?.VisibleCount ?? 0) - VisibleRowCapacity);
        if (PictureMode) maxTop = (int)Math.Ceiling(maxTop / (double)_pictureColumns) * _pictureColumns;
        bool beyondEnd = e.Delta.Y > 0 && _topRow == 0 || e.Delta.Y < 0 && _topRow >= maxTop;
        if (beyondEnd) _wheelRows.Reset();
        int rows = beyondEnd ? 0 : _wheelRows.Consume(e.Delta.Y);
        _topRow = (int)Math.Clamp((long)_topRow - rows * (PictureMode ? _pictureColumns : 1), 0, maxTop);
        if (_topRow != previousTop) ClearTip();
        ClampTop();
        if (rows != 0 && _topRow == previousTop) _wheelRows.Reset();
        if (_topRow != previousTop) _viewportIntentGeneration++;
        if (_refreshTopRow.HasValue) _refreshTopRow = _topRow;
        UpdateScrollBar();
        if (IsRenaming) InvalidateArrange();
        _automationPeer?.QueueUpdate(ListingChange.Rows);
        InvalidateVisual();
        e.Handled = true;
    }

    public Rect GetRowBounds(int row) => PictureMode ? PictureTileBounds(row)
        : new Rect(0, _headerHeight + (row - _topRow) * _rowHeight, Bounds.Width, _rowHeight);

    private FileListAutomationPeer? _automationPeer;

    protected override AutomationPeer OnCreateAutomationPeer() => _automationPeer = new FileListAutomationPeer(this);

    internal ListingModel? AutomationListing => _viewEventsAttached && _listing is { IsDisposed: false } ? _listing : null;
    internal int TopRow => _topRow;

    private ItemRef? ReadHistoryTopItem()
    {
        if (_listing is not { IsDisposed: false, Location: { } location } listing || (uint)_topRow >= (uint)listing.VisibleCount)
            return null;
        int index = listing.GetStoreIndex(_topRow);
        return listing.GetVisible(_topRow).Kind == EntryKind.Parent
            ? new ItemRef(location, "..", EntryKind.Parent) : listing.GetItemRef(index);
    }

    private void RestoreVisitViewport()
    {
        if (!_viewEventsAttached || _listing is not { State: ListingState.Complete, VisitTopStoreIndex: >= 0 } listing) return;
        int row = listing.GetVisibleIndex(listing.VisitTopStoreIndex);
        listing.CancelVisitViewport();
        if (row >= 0) ScrollToTopRow(row);
    }
    internal int VerticalScrollStep => PictureMode ? _pictureColumns : 1;
    internal int MaximumTopRow => PictureMode
        ? (int)Math.Ceiling(Math.Max(0, (AutomationListing?.VisibleCount ?? 0) - VisibleRowCapacity) / (double)_pictureColumns) * _pictureColumns
        : Math.Max(0, (AutomationListing?.VisibleCount ?? 0) - VisibleRowCapacity);
    internal int AutomationOwnerCount => _automationOwners.Children.Count;
    internal bool IsAutomationOwnerHost(AutomationPeer peer) =>
        peer is ControlAutomationPeer control && ReferenceEquals(control.Owner, _automationOwners);
    internal Control AddAutomationOwner()
    {
        var owner = new Control { IsHitTestVisible = false, Focusable = false };
        _automationOwners.Children.Add(owner);
        return owner;
    }
    internal void RemoveAutomationOwner(Control owner) => _automationOwners.Children.Remove(owner);

    internal Rect VisibleRowBounds(int row)
    {
        if (AutomationListing is not { } listing || (uint)row >= (uint)listing.VisibleCount) return default;
        var viewport = new Rect(0, PictureMode ? 0 : _headerHeight, _horizontalViewport,
            Math.Max(0, Bounds.Height - (PictureMode ? 0 : _headerHeight) - (_hbar.IsVisible ? HorizontalBarHeight : 0)));
        return GetRowBounds(row).Intersect(viewport);
    }

    internal void ScrollToRow(int row)
    {
        if (AutomationListing is not { } listing || (uint)row >= (uint)listing.VisibleCount)
            throw Fault.New<InvalidOperationException>(ControlsMsg.ItemNoLongerVisibleText);
        int cap = VisibleRowCapacity;
        int target = row < _topRow ? (PictureMode ? row / _pictureColumns * _pictureColumns : row)
            : row >= _topRow + cap ? (PictureMode ? (row / _pictureColumns - Math.Max(1, cap / _pictureColumns) + 1) * _pictureColumns : row - cap + 1)
            : _topRow;
        ScrollToTopRow(target);
    }

    internal void ScrollToTopRow(int row)
    {
        _listing?.CancelVisitViewport();
        _wheelRows.Reset();
        int previousTop = _topRow;
        _topRow = row;
        ClampTop();
        if (_topRow != previousTop) _viewportIntentGeneration++;
        if (_refreshTopRow.HasValue) _refreshTopRow = _topRow;
        UpdateScrollBar();
        if (IsRenaming) InvalidateArrange();
        InvalidateVisual();
        _automationPeer?.QueueUpdate(ListingChange.Rows);
    }

    internal void FocusAutomationItem(int row, bool invoke = false)
    {
        if (IsRenaming) throw Fault.New<InvalidOperationException>(ControlsMsg.FinishRenamingFirstText);
        var listing = AutomationListing;
        if (listing is null || (uint)row >= (uint)listing.VisibleCount)
            throw Fault.New<InvalidOperationException>(ControlsMsg.ItemNoLongerVisibleText);
        var store = listing.Store;
        int item = listing.GetStoreIndex(row);
        if (IgnoreStaleRenameAutomationFocus(invoke, ReferenceEquals(store, _renameRestoredStore),
            item, _renameRestoredStoreIndex, listing.FocusedStoreIndex,
            Stopwatch.GetElapsedTime(_renameRestoredAt)))
            return;
        var tab = Tab;
        void CheckOwner()
        {
            if (!ReferenceEquals(listing, AutomationListing) || !ReferenceEquals(store, listing.Store) || !ReferenceEquals(tab, Tab))
                throw Fault.New<InvalidOperationException>(ControlsMsg.ListingChangedWhileActivatingText);
        }
        ScrollToRow(row);
        ActivateRequested?.Invoke(this, EventArgs.Empty);
        CheckOwner();
        Focus();
        CheckOwner();
        int currentRow = listing.GetVisibleIndex(item);
        if (currentRow < 0) throw Fault.New<InvalidOperationException>(ControlsMsg.ItemHiddenWhileActivatingText);
        listing.SetFocus(currentRow);
        CheckOwner();
        tab?.OnUserMovedFocus();
        CheckOwner();
        if (invoke)
        {
            if (listing.FocusedStoreIndex != item) throw Fault.New<InvalidOperationException>(ControlsMsg.FocusChangedWhileActivatingText);
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static bool IgnoreStaleRenameAutomationFocus(bool invoke, bool sameStore,
        int requestedStoreIndex, int restoredStoreIndex, int focusedStoreIndex, TimeSpan elapsed)
        => !invoke && sameStore && requestedStoreIndex != restoredStoreIndex &&
           focusedStoreIndex == restoredStoreIndex && elapsed < TimeSpan.FromMilliseconds(100);

    /// <summary>Right border of a laid-out column (tests and automation).</summary>
    internal double ColumnRightEdge(int column) => _columnX[column] + _columnW[column] - _horizontalOffset;
    internal double ColumnLeftEdge(int column) => _columnX[column] - _horizontalOffset;

    [DisplayText]
    internal string DescribeFocus()
    {
        if (AutomationListing is not { } listing) return ControlsMsg.NoLocationLoaded;
        if (!listing.TryGetFocused(out _)) return DescribeListingState();
        return DescribeItem(listing.FocusedStoreIndex);
    }

    internal string DescribeListName()
    {
        if (Tab is not { } tab) return ControlsMsg.FileListWithoutLocation;
        var panel = tab.Panel;
        var role = panel.IsActive ? PanelRole.Source : panel.IsTarget ? PanelRole.Target : PanelRole.None;
        var path = PathValue.Shown(tab.DisplayPath);
        return PictureMode ? ControlsMsg.PanelPicturesName(role, panel.Number, path) : ControlsMsg.PanelListName(role, panel.Number, path);
    }

    internal string DescribeListingState() => ListingStateText();

    private LocalizedText ListingStateText()
    {
        if (AutomationListing is not { } listing) return ControlsMsg.NoLocationLoadedText;
        if (listing.State == ListingState.Failed)
            return Fmt.Sentences(ControlsMsg.ListNotAvailableText, Finished(listing.Error) ?? ControlsMsg.LocationNotReadText, ControlsMsg.RefreshOrEditLocationText);
        if (listing.State == ListingState.Loading)
            return Fmt.Sentences(ControlsMsg.ListLoadingText, Finished(listing.LoadingProgress) ?? ControlsMsg.ItemsStillArrivingText, ControlsMsg.EscapeStopsListingText());
        if (listing.IsPartial)
            return Fmt.Sentences(ControlsMsg.ListingIncompleteText, listing.Issues.LastOrDefault() ?? ControlsMsg.OnlyPartShownText, ControlsMsg.UseRefreshToTryAgainText);
        if (listing.IsRefreshing)
            return Fmt.Sentences(ControlsMsg.ListRefreshingText, Finished(listing.LoadingProgress) ?? ControlsMsg.CurrentItemsRemainText);
        if (listing.LastRefreshError is { } error)
            return Fmt.Sentences(ControlsMsg.RefreshFailedText, ListingModel.DescribeError(error), ControlsMsg.PreviousItemsShownText);
        bool parentShown = listing.HasParentRow && listing.QuickNameFilter is null;
        var status = listing.VisibleCount > (parentShown ? 1 : 0)
            ? ControlsMsg.VisibleRowsOfItemsText(listing.VisibleCount, ControlsMsg.ItemCountText(listing.TotalCount))
            : listing.QuickNameFilter is not null ? ControlsMsg.ListNoMatchingItemsText()
            : listing.Filter is not null ? ControlsMsg.ListNoItemsMatchFilterText
            : !listing.ShowHidden && listing.TotalCount > 0 ? ControlsMsg.AllItemsHiddenText
            : ControlsMsg.ListEmptyText;
        return listing.Issues.Count == 0 && listing.Notes.Count > 0 ? WithListingNotes(status, listing.Notes) : status;
    }

    private static LocalizedText WithListingNotes(LocalizedText status, IReadOnlyList<LocalizedText> notes)
    {
        const int limit = 1024, maxNotes = 4;
        var shown = new List<LocalizedText>(maxNotes + 1);
        int added = 0;
        for (int i = 0; i < Math.Min(maxNotes, notes.Count); i++)
        {
            int more = notes.Count - i - 1;
            int remainder = more == 0 ? 0 : 1 + Core.Archives.Cab.CabTexts.MoreNotes(more).ToString().Length;
            if (added + 1 + notes[i].ToString().Length + remainder > limit) break;
            shown.Add(notes[i]);
            added += 1 + notes[i].ToString().Length;
        }
        if (shown.Count < notes.Count) shown.Add(Core.Archives.Cab.CabTexts.MoreNotes(notes.Count - shown.Count));
        return Fmt.Sentences([status, .. shown]);
    }

    internal string DescribeListHelp()
    {
        if (AutomationListing is not { } listing) return DescribeListingState();
        // Tab status already maintains and caches complete mark statistics; this read performs no provider I/O.
        var marks = listing.GetMarkStats();
        var field = listing.Sort.Field.DisplayName();
        return Fmt.Sentences(ListingStateText(),
            marks.Count == 0 ? ControlsMsg.NoMarkedItemsText : ControlsMsg.MarkedItemsWithHiddenText(marks.Count, marks.HiddenByFilter),
            listing.Filter is { } mask ? ControlsMsg.ListFilterText(mask.Text) : listing.QuickNameFilter is null ? ControlsMsg.NoFilterText : null,
            // The optional quick-search filter hides rows too; "No filter" alone told a screen-reader user nothing was hidden.
            listing.QuickNameFilter is null ? null : ControlsMsg.QuickSearchShowsMatchesText(),
            listing.Sort.Descending ? ControlsMsg.SortedDescendingText(field) : ControlsMsg.SortedAscendingText(field),
            ControlsMsg.ReviewMarkedItemsHelpText,
            PictureMode ? ControlsMsg.PictureTilesHelpText : ControlsMsg.UpDownMoveFocusText(),
            ControlsMsg.ShiftMarksInsertTogglesText(),
            _hbar.IsVisible ? ControlsMsg.LeftRightScrollColumnsText() : null);
    }

    internal static AutomationRowKind RowKind(in EntryData e) => e.Kind switch
    {
        EntryKind.Parent => AutomationRowKind.ParentNavigation,
        EntryKind.Drive => AutomationRowKind.Drive,
        EntryKind.Server => AutomationRowKind.Server,
        EntryKind.Share => AutomationRowKind.Share,
        EntryKind.RegistryKey => AutomationRowKind.RegistryKey,
        EntryKind.RegistryValue => AutomationRowKind.RegistryValue,
        _ when e.Tag is IDisplayDetails { KindText.Length: > 0 } => AutomationRowKind.ProviderItem,
        EntryKind.Directory => AutomationRowKind.Folder,
        _ => AutomationRowKind.File,
    };

    [DisplayText]
    internal static string ItemKind(in EntryData e) => RowKind(e) is var kind && kind == AutomationRowKind.ProviderItem
        ? ProviderText(((IDisplayDetails)e.Tag!).KindText) : kind.DisplayName();

    [DisplayText]
    internal static string ItemName(in EntryData e) => e.Kind == EntryKind.Parent ? ControlsMsg.GoToParentLocation :
        e.Kind == EntryKind.RegistryValue && e.Name.Length == 0 ? ControlsMsg.DefaultValueName : Formatters.SafeName(e.Name);

    /// <summary>Cached original identity for result sets; never resolves an item or asks a provider to read it.</summary>
    internal static LocalizedText ItemLocation(TabViewModel tab, in EntryData e)
    {
        static LocalizedText Place(string path) => LocalizedText.Of(MessageArg.Path(PathValue.Shown(path), ushort.MaxValue));
        if (e.Tag is not ResultTag result) return Place(tab.DisplayPath);
        var parent = result.Parent;
        var location = Place(result.Folder is { Length: > 0 } folder ? folder :
            parent.IsFileSystem ? parent.Path : parent.ToString());
        // ToString omits session qualifiers. Equal paths can belong to distinct remote profiles,
        // Registry views or nested archive owners; retaining these qualifiers prevents false identity.
        for (var owner = parent; owner is not null; owner = owner.Container)
            if (owner.Session is { Length: > 0 } session)
                location = ControlsMsg.LocationInViewText(location, owner.Scheme, session);
        return result.Ordinal > 0 ? Fmt.List([location, ControlsMsg.ArchiveOccurrenceText((long)result.Ordinal + 1)], ListKind.Plain) : location;
    }

    /// <summary>What else is to be known about an item before it is opened, as a list; empty when there is nothing.</summary>
    internal static LocalizedText ItemWarnings(in EntryData e, Core.Resources.Location? location = null, bool inCloudRoot = false)
    {
        var warnings = new List<LocalizedText>();
        if (DisplayNameEscaping.DescribeHiddenNameCharacters(e.Name) is { } hidden) warnings.Add(hidden);
        if (e.Has(EntryFlags.Offline)) warnings.Add(ControlsMsg.ContentMayDownloadText);
        if (e.Has(EntryFlags.Unavailable)) warnings.Add(ControlsMsg.ItemUnavailableText);
        if (e.Has(EntryFlags.Protected)) warnings.Add(ControlsMsg.ProtectedContentText);
        if (Core.FileSystem.EntryPresentation.Kind(e, location) is { Length: > 0 } kind && e.Tag is not IDisplayDetails)
            warnings.Add(LocalizedText.Rendered(kind));
        if (e.Kind is EntryKind.File or EntryKind.Directory && Core.FileSystem.EntryPresentation.IsWindowsFileSystem(e, location) &&
            Core.FileSystem.CloudFiles.Observe((FileAttributes)e.Attributes, inCloudRoot, reparseTag: e.NativeReparseTag)
                is { Indicator: not Core.FileSystem.CloudState.None } cloud)
            warnings.Add(cloud.Description);
        if (e.Tag is IDisplayDetails display && display.DetailsText.Length > 0) warnings.Add(LocalizedText.Rendered(ProviderText(display.DetailsText)));
        return Fmt.List(warnings, ListKind.Plain);
    }

    /// <summary>
    /// What Git says about an item, or null. An unknown state (I647: its comparison needed a filter automatic Git does not
    /// run) puts no mark on the row; the tip and the description say so.
    /// </summary>
    internal static LocalizedText? GitStatusLabel(GitStatusKind status, bool trackedOnlyDirectory = false) => status switch
    {
        GitStatusKind.None => null,
        GitStatusKind.Clean when trackedOnlyDirectory => ControlsMsg.GitTrackedFilesCleanText,
        _ => ControlsMsg.GitStatusNameText(status),
    };

    /// <summary>The item's spoken details. A row's own description omits the name its accessible name already says.</summary>
    internal string DescribeItem(int storeIndex, bool includeName = true)
    {
        if (AutomationListing is not { } listing || (uint)storeIndex >= (uint)listing.Store.Count) return ControlsMsg.ItemNoLongerAvailable;
        var e = listing.Store[storeIndex];
        int row = listing.GetVisibleIndex(storeIndex);
        var facts = new List<LocalizedText>();
        if (includeName) facts.Add(e.Kind == EntryKind.Parent || e.Name.Length == 0 ? LocalizedText.Rendered(ItemName(e)) : LocalizedText.Of(MessageArg.Name(e.Name, ushort.MaxValue)));
        facts.Add(LocalizedText.Rendered(ItemKind(e)));
        if (!e.IsContainer) facts.Add(LocalizedText.Of(MessageArg.Size(e.Size)));
        if (e.Modified > 0 && e.Kind != EntryKind.Parent) facts.Add(ControlsMsg.ModifiedAtText(LocalizedText.Rendered(Formatters.Date(e))));
        facts.Add(ItemWarnings(e, Tab?.Location, IsInCloudRoot(Tab)));
        if (Tab is { } owner && e.Tag is ResultTag) facts.Add(ControlsMsg.ItemLocationFactText(ItemLocation(owner, e)));
        // Inspection may only read cached verification; asking an offscreen peer must not start file reads.
        if (Tab is { HasSidecars: true, Location.IsFileSystem: true } tab && e.Kind == EntryKind.File &&
            tab.Services.Metadata.Peek("verified", Path.Join(tab.Location.Path, e.Name), e).Value is Core.Verification.VerificationResult { Text.IsEmpty: false } verification)
            facts.Add(ControlsMsg.ItemVerificationText(verification.Text));
        // Parent navigation can never be marked, so its mark state is not described.
        if (e.Kind != EntryKind.Parent) facts.Add(listing.IsMarked(storeIndex) ? ControlsMsg.ItemMarkedText : ControlsMsg.ItemNotMarkedText);
        if (GitStatusLabel(_gitStatuses?.ForName(e.Name) ?? GitStatusKind.None,
                _gitStatuses?.TrackedOnly == true && e.Kind == EntryKind.Directory) is { } git)
            facts.Add(git);
        facts.Add(row < 0 ? ControlsMsg.HiddenByFilteringText : ControlsMsg.RowPositionText(row + 1, listing.VisibleCount));
        return Fmt.List(facts.Where(fact => !fact.IsEmpty), ListKind.Plain);
    }
}
