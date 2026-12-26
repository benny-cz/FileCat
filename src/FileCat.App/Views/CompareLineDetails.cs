using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.Core.Compare;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.App.Controls;

namespace FileCat.App.Views;

/// <summary>
/// Complete source-line inspection beside the virtualized aligned comparison. Only the current bounded part is
/// shaped by the text controls; exceptionally long lines remain inspectable through explicit part navigation.
/// The original decoded strings and the comparison's exact/heuristic result are never rewritten.
/// </summary>
internal sealed class CompareLineDetails : Grid, IDisposable
{
    internal const int PartCharacters = 16_384;
    internal const int DifferenceBoundaryExtension = 256;
    internal const int MaximumPartCharacters = PartCharacters + DifferenceBoundaryExtension + 2;
    private readonly TextBlock _leftLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _rightLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _previous = new() { Content = CompareMsg.PreviousPart };
    private readonly Button _next = new() { Content = CompareMsg.NextPart };
    private readonly Button _reveal = new() { Content = CompareMsg.RevealChange };
    private readonly CheckBox _wrap = new() { Content = CompareMsg.WrapLines, VerticalAlignment = VerticalAlignment.Center };
    private readonly string _leftName, _rightName;
    private CompareRow? _row;
    private CancellationTokenSource? _work;
    private ScrollViewer? _leftScroll, _rightScroll;
    private CompareTextEvidence.Difference _difference;
    private int _generation, _part, _leftStart, _rightStart;
    private bool _disposed, _syncScroll, _focusOnReady;
    private TopLevel? _focusRoot;
    private IInputElement? _focusOwner;

    internal TextBox LeftText { get; } = TextField();
    internal TextBox RightText { get; } = TextField();
    internal bool IsReady { get; private set; }
    internal int FirstDifferenceOffset => _difference.Start;
    internal int LeftPartStart => _leftStart;
    internal int RightPartStart => _rightStart;
    internal string Status => _status.Text ?? string.Empty;

    internal CompareLineDetails(string leftName, string rightName)
    {
        _leftName = leftName;
        _rightName = rightName;
        RowDefinitions = RowDefinitions.Parse("Auto,*,Auto");
        RowSpacing = 4;
        Margin = new Thickness(8, 4);
        AutomationProperties.SetName(this, CompareMsg.LineDetails);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var tools = new WrapPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(new TextBlock { Text = CompareMsg.LineDetailsHeading, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        tools.Children.Add(_wrap);
        tools.Children.Add(_reveal);
        tools.Children.Add(_previous);
        tools.Children.Add(_next);
        foreach (var control in tools.Children) control.Margin = new Thickness(0, 0, 8, 2);
        AutomationProperties.SetName(_wrap, CompareMsg.WrapLineDetails);
        AutomationProperties.SetName(_previous, CompareMsg.PreviousPartName);
        AutomationProperties.SetName(_next, CompareMsg.NextPartName);
        AutomationProperties.SetName(_reveal, CompareMsg.RevealChangeName);
        var pair = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,8,*"), RowDefinitions = RowDefinitions.Parse("Auto,*"), RowSpacing = 3 };
        SetColumn(_rightLabel, 2);
        SetColumn(RightText, 2);
        Grid.SetRow(LeftText, 1);
        Grid.SetRow(RightText, 1);
        pair.Children.Add(_leftLabel);
        pair.Children.Add(_rightLabel);
        pair.Children.Add(LeftText);
        pair.Children.Add(RightText);
        Grid.SetRow(pair, 1);
        Grid.SetRow(_status, 2);
        Children.Add(tools);
        Children.Add(pair);
        Children.Add(_status);
        _previous.Click += (_, _) => ShowPart(Math.Max(0, _part - 1), reveal: false);
        _next.Click += (_, _) => ShowPart(_part + 1, reveal: false);
        _reveal.Click += (_, _) => RevealDifference();
        _wrap.IsCheckedChanged += (_, _) =>
        {
            foreach (var field in new[] { LeftText, RightText })
            {
                field.TextWrapping = _wrap.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
                ScrollViewer.SetHorizontalScrollBarVisibility(field, _wrap.IsChecked == true ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            }
            QueueReveal();
        };
        LeftText.TemplateApplied += (_, _) => Dispatcher.UIThread.Post(AttachScrollers, DispatcherPriority.Loaded);
        RightText.TemplateApplied += (_, _) => Dispatcher.UIThread.Post(AttachScrollers, DispatcherPriority.Loaded);
        SetComparisonRow(null);
    }

    private static TextBox TextField()
    {
        var field = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = ThemeManager.ContentFontFamily,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(field, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(field, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        return field;
    }

    internal void ContentFontChanged()
    {
        if (_disposed) return;
        LeftText.FontFamily = RightText.FontFamily = ThemeManager.ContentFontFamily;
    }

    internal void SetComparisonRow(CompareRow? row)
    {
        if (_disposed) return;
        _generation++;
        ClearFocusRequest();
        _work?.Cancel();
        _work = null;
        _row = row;
        IsReady = false;
        _difference = new CompareTextEvidence.Difference(-1, 0, 0);
        _previous.IsEnabled = _next.IsEnabled = _reveal.IsEnabled = false;
        _previous.IsVisible = _next.IsVisible = false;
        LeftText.Text = RightText.Text = string.Empty;
        LeftText.PlaceholderText = RightText.PlaceholderText = null;
        LeftText.IsEnabled = row?.LeftLine is not null;
        RightText.IsEnabled = row?.RightLine is not null;
        _leftLabel.Text = Label(row?.LeftLine, ComparedSide.Left, row?.LeftText.Length ?? 0);
        _rightLabel.Text = Label(row?.RightLine, ComparedSide.Right, row?.RightText.Length ?? 0);
        AutomationProperties.SetName(LeftText, CompareMsg.FullLineOfSide(ComparedSide.Left, PathValue.Shown(_leftName)));
        AutomationProperties.SetName(RightText, CompareMsg.FullLineOfSide(ComparedSide.Right, PathValue.Shown(_rightName)));
        if (row is null)
        {
            _status.Text = CompareMsg.ChooseRowToInspect();
            return;
        }
        _status.Text = CompareMsg.PreparingDetails;
        var work = new CancellationTokenSource();
        _work = work;
        _ = PrepareAsync(row, _generation, work);
    }

    private async Task PrepareAsync(CompareRow row, int generation, CancellationTokenSource work)
    {
        try
        {
            var difference = await Task.Run(() => CompareTextEvidence.FirstDifference(row.LeftText, row.RightText, work.Token), work.Token);
            if (_disposed || generation != _generation || work.IsCancellationRequested) return;
            _difference = difference;
            IsReady = true;
            int start = difference.Start >= 0 ? difference.Start : row.EndingDiffers ? Math.Max(row.LeftText.Length, row.RightText.Length) : 0;
            ShowPart(start / PartCharacters, reveal: true);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_work, work)) _work = null;
            work.Dispose();
        }
    }

    private void ShowPart(int part, bool reveal)
    {
        if (!IsReady || _row is not { } row || _disposed) return;
        int maximum = Math.Max(0, (Math.Max(row.LeftText.Length, row.RightText.Length) - 1) / PartCharacters);
        _part = Math.Clamp(part, 0, maximum);
        int start = _part * PartCharacters;
        (LeftText.Text, _leftStart) = Slice(row.LeftText, start, _difference.Start, _difference.LeftLength);
        (RightText.Text, _rightStart) = Slice(row.RightText, start, _difference.Start, _difference.RightLength);
        var leftLabel = PartLabel(row.LeftLine, ComparedSide.Left, row.LeftText.Length, _leftStart, LeftText.Text?.Length ?? 0);
        var rightLabel = PartLabel(row.RightLine, ComparedSide.Right, row.RightText.Length, _rightStart, RightText.Text?.Length ?? 0);
        _leftLabel.Text = leftLabel;
        _rightLabel.Text = rightLabel;
        LeftText.PlaceholderText = row.LeftLine is null ? CompareMsg.NoCorrespondingLine : row.LeftText.Length == 0 ? CompareMsg.EmptyLine : LeftText.Text?.Length == 0 ? CompareMsg.LineEndsBeforePart : null;
        RightText.PlaceholderText = row.RightLine is null ? CompareMsg.NoCorrespondingLine : row.RightText.Length == 0 ? CompareMsg.EmptyLine : RightText.Text?.Length == 0 ? CompareMsg.LineEndsBeforePart : null;
        _previous.IsVisible = _next.IsVisible = maximum > 0;
        _previous.IsEnabled = _part > 0;
        _next.IsEnabled = _part < maximum;
        _reveal.IsEnabled = _difference.Start >= 0 || row.EndingDiffers;
        bool partialDifference = PartiallyContainsDifference(_leftStart, LeftText.Text?.Length ?? 0, _difference.LeftLength) ||
            PartiallyContainsDifference(_rightStart, RightText.Text?.Length ?? 0, _difference.RightLength);
        var status = Fmt.Sentences(Description(row),
            maximum > 0 ? CompareMsg.PartOfLineText(_part + 1, maximum + 1) : null, partialDifference ? CompareMsg.PartialElementText : null);
        _status.Text = status;
        // Keep the visible status about this source/part. Repeating the general controls in the
        // footer can consume the entire field viewport at a narrow width, especially after wrapping.
        var help = Fmt.Sentences(status, CompareMsg.LineUsageText());
        AutomationProperties.SetHelpText(LeftText, CompareMsg.LineHelp(leftLabel, help));
        AutomationProperties.SetHelpText(RightText, CompareMsg.LineHelp(rightLabel, help));
        if (reveal) QueueReveal();
        else
        {
            LeftText.CaretIndex = RightText.CaretIndex = 0;
            AttachScrollers();
            if (_leftScroll is not null) _leftScroll.Offset = default;
            if (_rightScroll is not null) _rightScroll.Offset = default;
        }
    }

    private static (string Text, int Start) Slice(string source, int start, int differenceStart, int differenceLength)
    {
        start = Math.Min(start, source.Length);
        int end = start + Math.Min(PartCharacters, source.Length - start);
        int differenceEnd = differenceStart + differenceLength;
        // Reveal must include the decisive combining mark when its text element straddles a
        // normal part boundary. Extend only this known element, using its off-thread result;
        // never scan or shape an unbounded combining sequence on the UI thread.
        if (differenceStart >= start && differenceStart < end && differenceEnd > end &&
            differenceEnd - end <= DifferenceBoundaryExtension)
            end = differenceEnd;
        // A part may overlap its neighbour by one UTF-16 code unit so a surrogate pair is never torn in half.
        if (start > 0 && start < source.Length && char.IsLowSurrogate(source[start]) && char.IsHighSurrogate(source[start - 1])) start--;
        if (end > 0 && end < source.Length && char.IsHighSurrogate(source[end - 1]) && char.IsLowSurrogate(source[end])) end++;
        return (source[start..end], start);
    }

    private bool PartiallyContainsDifference(int start, int shown, int differenceLength)
    {
        if (_difference.Start < 0 || differenceLength == 0 || shown == 0) return false;
        int end = start + shown, differenceEnd = _difference.Start + differenceLength;
        return _difference.Start < end && differenceEnd > start &&
            (_difference.Start < start || differenceEnd > end);
    }

    private static LocalizedText Label(int? line, ComparedSide side, int length) => line is { } number
        ? Fmt.Parts(CompareMsg.LineNumberOfSideText(side, number), CompareMsg.CharacterCountText(length)) : CompareMsg.GapOfSideText(side);

    private static LocalizedText PartLabel(int? line, ComparedSide side, int length, int start, int shown) => line is { } number && length > PartCharacters
        ? Fmt.Parts(CompareMsg.LineNumberOfSideText(side, number), CompareMsg.CharacterCountText(length), CompareMsg.ShowingCharactersText(start + (shown > 0 ? 1 : 0), start + shown))
        : Label(line, side, length);

    private LocalizedText Description(CompareRow row)
    {
        if (row.Kind == DiffKind.Unaligned) return CompareMsg.UnalignedLineText;
        if (row.LeftLine is null || row.RightLine is null) return CompareMsg.OnlyFileWithLineText(row.LeftLine is null ? ComparedSide.Right : ComparedSide.Left);
        if (_difference.Start < 0) return row.EndingDiffers ? CompareMsg.SameTextOtherEndingsText : CompareMsg.SameTextInBothText;
        int character = _difference.Start + 1;
        var place = _difference.LeftLength == 0 ? CompareMsg.LineEndsAtText(ComparedSide.Left, character)
            : _difference.RightLength == 0 ? CompareMsg.LineEndsAtText(ComparedSide.Right, character)
            : CompareMsg.FirstDifferenceAtText(character);
        return row.Kind == DiffKind.Equal ? Fmt.Sentences(CompareMsg.TreatedAsEqualText, place) : place;
    }

    internal void FocusText()
    {
        _focusRoot = TopLevel.GetTopLevel(this);
        _focusOwner = _focusRoot?.FocusManager?.GetFocusedElement();
        _focusOnReady = _focusRoot is not null;
        if (IsReady) RevealDifference();
    }

    private void ClearFocusRequest()
    {
        _focusOnReady = false;
        _focusRoot = null;
        _focusOwner = null;
    }

    internal void RevealCurrentDifference() => RevealDifference();

    private void RevealDifference()
    {
        if (!IsReady || _row is not { } row) return;
        int start = _difference.Start >= 0 ? _difference.Start : row.EndingDiffers ? Math.Max(row.LeftText.Length, row.RightText.Length) : 0;
        ShowPart(start / PartCharacters, reveal: true);
    }

    private void QueueReveal()
    {
        int generation = _generation, part = _part;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || generation != _generation || part != _part || !IsReady || _row is not { } row) return;
            AttachScrollers();
            _syncScroll = true;
            try
            {
                if (_focusOnReady)
                {
                    var root = _focusRoot;
                    bool stillOwned = root is not null && ReferenceEquals(TopLevel.GetTopLevel(this), root) &&
                        ReferenceEquals(root.FocusManager?.GetFocusedElement(), _focusOwner) &&
                        (root is not Window window || window.IsActive);
                    ClearFocusRequest();
                    // A delayed detail calculation/layout must not override a newer deliberate focus.
                    if (stillOwned) (row.LeftLine is not null ? LeftText : RightText).Focus();
                }
                int start = _difference.Start >= 0 ? _difference.Start : row.EndingDiffers ? Math.Max(row.LeftText.Length, row.RightText.Length) : 0;
                // Wrapping can change the text viewport after the queued reveal. Measure both fields at
                // their final width before asking the presenter to bring the decisive glyph into view.
                LeftText.UpdateLayout();
                RightText.UpdateLayout();
                Reveal(LeftText, start - _leftStart, _difference.LeftLength);
                Reveal(RightText, start - _rightStart, _difference.RightLength);
            }
            finally { _syncScroll = false; }
        }, DispatcherPriority.Loaded);
    }

    private static void Reveal(TextBox field, int at, int length)
    {
        at = Math.Clamp(at, 0, field.Text?.Length ?? 0);
        field.CaretIndex = at;
        field.SelectionStart = at;
        field.SelectionEnd = Math.Min(field.Text?.Length ?? 0, at + length);
        if (field.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { } presenter)
        {
            var bounds = presenter.TextLayout.HitTestTextPosition(at);
            // A wrapped or enlarged-font field can have less than 16 pixels of spare height.
            // Padding larger than the viewport makes the requested rectangle impossible to
            // reveal and can leave the changed glyph itself clipped at the bottom.
            var viewport = field.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
            double verticalPadding = viewport is null ? 0 :
                Math.Min(8, Math.Max(0, (viewport.Bounds.Height - bounds.Height) / 2 - 0.5));
            presenter.BringIntoView(bounds.Inflate(new Thickness(8, verticalPadding)));
        }
    }

    private void AttachScrollers()
    {
        if (_disposed) return;
        void Attach(TextBox field, ref ScrollViewer? existing)
        {
            var found = field.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (ReferenceEquals(found, existing)) return;
            if (existing is not null) existing.ScrollChanged -= SynchronizeScroll;
            existing = found;
            if (existing is not null) existing.ScrollChanged += SynchronizeScroll;
        }
        Attach(LeftText, ref _leftScroll);
        Attach(RightText, ref _rightScroll);
    }

    private void SynchronizeScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncScroll || _disposed || _wrap.IsChecked == true || e.OffsetDelta.X == 0 || sender is not ScrollViewer source) return;
        var target = ReferenceEquals(source, _leftScroll) ? _rightScroll : _leftScroll;
        if (target is null) return;
        _syncScroll = true;
        try { target.Offset = new Vector(source.Offset.X, target.Offset.Y); }
        finally { _syncScroll = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _generation++;
        ClearFocusRequest();
        _work?.Cancel();
        _work = null;
        if (_leftScroll is not null) _leftScroll.ScrollChanged -= SynchronizeScroll;
        if (_rightScroll is not null) _rightScroll.ScrollChanged -= SynchronizeScroll;
        _leftScroll = _rightScroll = null;
        _row = null;
        LeftText.Text = RightText.Text = string.Empty;
        IsReady = false;
    }

}
