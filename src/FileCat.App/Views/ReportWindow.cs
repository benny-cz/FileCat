using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Core.Resources;

namespace FileCat.App.Views;

/// <summary>
/// A report FileCat writes about an item, such as its file-system record (D-56): read-only text that opens at once and
/// fills in when ready, with Find (Ctrl+F, F3), Wrap (F2), source/display Copy (Ctrl+C: selection or visible lines), Copy all, Save as, and
/// Refresh (F5) to read it again. None of the viewer's modes, encodings, or checksums: there is no file here.
/// </summary>
public sealed partial class ReportWindow : Window
{
    // Screen readers follow a list's focused row and, on Linux, hear focus after window activation.
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new FileCat.App.Controls.DescendantFocusWindowAutomationPeer(this);

    private Func<CancellationToken, Task<string>>? _produce;
    private readonly JobManager? _mutationJobs;
    private Func<CancellationToken, Task<SupplementaryValueReport>>? _produceSupplementary;
    private SupplementaryValueReport? _supplementaryReport;
    private readonly string _subject;
    private readonly LocalizedText _kind;
    private readonly TextViewer _view = new() { Wrap = false, ReportStyle = true };
    private readonly TextBox _search = new() { PlaceholderText = ViewerMsg.FindPlaceholder(), MinWidth = 220,
        Classes = { "searchPending" } };
    private readonly CheckBox _matchCase = new() { Content = ViewerMsg.MatchCase, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _wrap = new() { Content = ViewerMsg.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _refresh = new() { Content = ViewerMsg.Refresh };
    private readonly Button _copyAll = new() { Content = ReportsMsg.CopyAll };
    private readonly Button _copyDisplayed = new() { Content = ViewerMsg.CopyDisplayedText };
    private readonly Button _save = new() { Content = ReportsMsg.SaveAs };
    private readonly WrapPanel _actions = new() { Margin = new Thickness(8, 2), ItemSpacing = 8, LineSpacing = 4 };
    private readonly ScrollViewer _chromeScroll = new()
    {
        Name = "ReportControlsScroll",
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private CancellationTokenSource? _saving;
    private readonly TextBlock _status = new() { Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private LocalizedText? _searchNotice;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _reading;
    private CancellationTokenSource? _searching;
    private readonly DispatcherTimer _findTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? _copying;
    private readonly SemaphoreSlim _copyWrites = new(1, 1);
    private readonly ContentCopyNotice _copyNotice = new();
    private readonly Button _copyVisible = new() { Content = ViewerMsg.CopyVisibleSourceText };
    private readonly Button _previousLine = new() { Content = ReportsMsg.PreviousLine };
    private readonly Button _nextLine = new() { Content = ReportsMsg.NextLine };
    private readonly TextBlock _spokenLine = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private const int SpokenSegmentLength = 4096;
    /// <summary>The most characters of the subject in the bar at the bottom.</summary>
    private const int LongestSubject = 400;
    private readonly List<int> _segmentStarts = [];
    private int _lineCount;
    private int _lineIndex;
    private int _lineStart;
    private int _segmentIndex;
    private PagedReader? _reader;
    private string _text = "";
    private long _lastHit = -1;
    private int _lastHitLength;
    private DateTime _readAt;

    /// <param name="title">What the report is ("File-system record").</param>
    /// <param name="subject">What it is about (a path), shown in the window's title and status line.</param>
    /// <param name="produce">Writes the report; run off the UI thread, again on Refresh.</param>
    public ReportWindow(LocalizedText title, string subject, Func<CancellationToken, Task<string>> produce,
        JobManager? mutationJobs = null)
    {
        _produce = produce;
        _mutationJobs = mutationJobs;
        _subject = subject;
        string name = Path.GetFileName(subject.TrimEnd('\\', '/'));
        Title = ReportsMsg.WindowTitle(name.Length > 0 ? name : subject, title);
        _kind = title;
        Width = 1000;
        Height = 760;
        WindowFit.Attach(this);
        MinWidth = 480;
        MinHeight = 300;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://FileCat/Assets/filecat.ico"))); } catch (Exception) { }

        Avalonia.Automation.AutomationProperties.SetName(_view, title);
        Avalonia.Automation.AutomationProperties.SetName(_search, ReportsMsg.FindInReport);
        ToolTip.SetTip(_refresh, ReportsMsg.ReadAgainHelp());
        ToolTip.SetTip(_wrap, ReportsMsg.WrapHelp());
        ToolTip.SetTip(_matchCase, ReportsMsg.MatchCaseHelp);
        var copy = _copyAll;
        ToolTip.SetTip(copy, ReportsMsg.CopyAllHelp());
        var displayed = _copyDisplayed;
        ToolTip.SetTip(displayed, ReportsMsg.CopyDisplayedHelp);
        _copyVisible.Click += async (_, _) => await CopyTextAsync(displayed: false, explicitVisible: true);
        displayed.Click += async (_, _) => await CopyTextAsync(displayed: true, explicitVisible: true);
        var save = _save;
        ToolTip.SetTip(save, OperatingSystem.IsLinux() ? ReportsMsg.SaveToExt4Help : ReportsMsg.SaveHelp);
        var toolbar = new WrapPanel { Margin = new Thickness(8, 4), ItemSpacing = 8, LineSpacing = 4 };
        foreach (var part in new Control[] { _refresh, _search, _matchCase, _wrap, copy, _copyVisible, displayed, save }) toolbar.Children.Add(part);
        var lineActions = new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
        lineActions.Children.Add(_previousLine);
        lineActions.Children.Add(_nextLine);
        var lineText = new ScrollViewer
        {
            MaxHeight = 84,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _spokenLine,
        };
        var lineNavigation = new StackPanel { Margin = new Thickness(8, 2, 8, 4), Spacing = 4 };
        lineNavigation.Children.Add(lineActions);
        lineNavigation.Children.Add(lineText);
        AutomationProperties.SetLiveSetting(_spokenLine, AutomationLiveSetting.Polite);
        var statusBar = new Border { Classes = { "status" }, Child = _status };
        var root = new DockPanel();
        var toolbarSurface = ThemeLayers.OpaqueControls(toolbar);
        var navigationSurface = ThemeLayers.OpaqueControls(lineNavigation);
        var chrome = new StackPanel();
        chrome.Children.Add(toolbarSurface);
        chrome.Children.Add(_actions);
        chrome.Children.Add(navigationSurface);
        _chromeScroll.Content = chrome;
        DockPanel.SetDock(_chromeScroll, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(_chromeScroll);
        root.Children.Add(statusBar);
        DockPanel.SetDock(_copyNotice, Dock.Bottom);
        root.Children.Add(_copyNotice);
        _copyNotice.StopRequested += () => _copying?.Cancel();
        var surface = new Border { Child = _view };
        root.Children.Add(surface);
        Content = ThemeLayers.Over(root, surface);

        _refresh.Click += async (_, _) => await ReadAsync();
        _previousLine.Click += (_, _) => MoveReportLine(forward: false);
        _nextLine.Click += (_, _) => MoveReportLine(forward: true);
        copy.Click += async (_, _) => await CopyAsync(all: true);
        save.Click += async (_, _) => await SaveAsync();
        _wrap.IsCheckedChanged += (_, _) => _view.Wrap = _wrap.IsChecked == true;
        _view.ContentChanged += () =>
        {
            _copyVisible.Content = _view.HasSelection ? ViewerMsg.CopySourceSelection : ViewerMsg.CopyVisibleSourceText;
            if (_view.SelectionEnded is { } ended && !_closing.IsCancellationRequested) _copyNotice.Show(ended);
        };
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await FindAsync((e.KeyModifiers & KeyModifiers.Shift) == 0);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                _findTimer.Stop();
                _searching?.Cancel();
                _view.Focus();
            }
        };
        // PropertyChanged retires the old request before an immediate Enter/F3 can start a new one.
        _search.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            _searching?.Cancel();
            _lastHit = -1;
            _searchNotice = null;
            _view.SetHighlight(null, false);
            ViewerSearchFeedback.Set(_search, null);
            ScheduleFind();
        };
        _matchCase.IsCheckedChanged += (_, _) =>
        {
            _searching?.Cancel();
            _lastHit = -1;
            _searchNotice = null;
            ViewerSearchFeedback.Set(_search, null);
            ScheduleFind();
        };
        _findTimer.Tick += (_, _) => { _findTimer.Stop(); _ = FindCoreAsync(forward: true, automatic: true); };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += async (_, _) =>
        {
            _view.Focus();
            await ReadAsync();
        };
        Closed += (_, _) =>
        {
            _findTimer.Stop();
            _closing.Cancel();
            _reading?.Cancel();
            _searching?.Cancel();
            _copying?.Cancel();
            _saving?.Cancel();
            _detailsReader?.Dispose();
            _detailsReader = null;
            _detailsObservation = null;
            var reader = _reader;
            _reader = null;
            _view.SetReader(null, new UTF8Encoding(false), 0);
            _text = "";
            Reading = null;
            _produce = null;
            _produceSupplementary = null;
            _supplementaryReport = null;
            reader?.Dispose();
        };
    }

    /// <summary>The report's text as shown (tests).</summary>
    public string Text => _text;

    internal string StatusText => _status.Text ?? "";
    internal string SpokenLine => _spokenLine.Text ?? "";

    /// <summary>Where the report is scrolled to, in bytes of its text (tests).</summary>
    internal long TopOffset => _view.TopOffset;

    /// <summary>The reading in progress, if any (tests wait for it).</summary>
    internal Task? Reading { get; private set; }

    internal static ReportWindow ForSupplementaryValue(string subject,
        Func<CancellationToken, Task<SupplementaryValueReport>> produce, JobManager? mutationJobs = null)
    {
        var window = new ReportWindow(ReportsMsg.SupplementaryValueReportText, subject, _ => Task.FromResult(string.Empty), mutationJobs)
        { _produceSupplementary = produce };
        window._save.Content = ReportsMsg.SaveAsNew;
        window.SetSupplementaryOutputActions();
        return window;
    }

    private bool CanPublishReport => CanPublishDetails && (_produceSupplementary is null ||
        _supplementaryReport is { ContentKind: ReportContentKind.Payload, CanPublish: true });

    private void SetSupplementaryOutputActions()
    {
        if (_produceSupplementary is not null)
            _copyAll.IsEnabled = _copyVisible.IsEnabled = _copyDisplayed.IsEnabled = _save.IsEnabled = CanPublishReport;
    }

    private Task ReadAsync() => Reading = _detailsReader is null ? ReadCoreAsync() : _recordShown ? ReadRecordCoreAsync() : ReadDetailsCoreAsync();

    private async Task ReadCoreAsync()
    {
        if (_closing.IsCancellationRequested) return;
        _searchNotice = null;
        // An active producer owns this snapshot until it returns, even if its window closes meanwhile.
        var produce = _produce;
        var supplementary = _produceSupplementary;
        if (produce is null && supplementary is null) return;
        _reading?.Cancel();
        _searching?.Cancel();
        _copying?.Cancel();
        if (supplementary is not null) _saving?.Cancel();
        using var cts = _reading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        _refresh.IsEnabled = false;
        if (_text.Length == 0) Show(ReportsMsg.Reading);
        _status.Text = ReportsMsg.ReadingSubject(_subject);
        try
        {
            string text;
            SupplementaryValueReport? captured = null;
            try
            {
                if (supplementary is null) text = await Task.Run(() => produce!(ct), ct);
                else
                {
                    captured = await Task.Run(() => supplementary(ct), ct);
                    text = captured.Text;
                }
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return; // closed, or read again
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                text = ReportsMsg.CouldNotBeRead(ErrorText.ForPeople(ex));
            }
            if (ct.IsCancellationRequested || _closing.IsCancellationRequested || !ReferenceEquals(_reading, cts)) return;
            _readAt = DateTime.Now;
            long top = _view.TopOffset;
            Show(text, captured);
            // Refresh keeps the place in the report.
            if (top > 0 && top < Encoding.UTF8.GetByteCount(text)) _view.ScrollToOffset(top);
            UpdateStatus();
        }
        finally
        {
            if (ReferenceEquals(_reading, cts))
            {
                _reading = null;
                if (!_closing.IsCancellationRequested) _refresh.IsEnabled = true;
            }
        }
    }

    /// <param name="spoken">What the spoken line says for each line of <paramref name="text"/> (null: the line as shown).</param>
    private void Show(string text, SupplementaryValueReport? supplementary = null, string?[]? spoken = null)
    {
        _searching?.Cancel();
        _copying?.Cancel();
        _saving?.Cancel();
        _supplementaryReport = supplementary;
        _spokenForms = spoken;
        _text = text;
        _lineCount = text.Length == 0 ? 0 : 1 + text.AsSpan(0, text[^1] == '\n' ? text.Length - 1 : text.Length).Count('\n');
        _lineIndex = _lineStart = _segmentIndex = 0;
        _segmentStarts.Clear();
        if (_lineCount > 0) _segmentStarts.Add(0);
        UpdateSpokenLine();
        var old = _reader;
        _reader = new PagedReader(new MemoryContentSource(_kind, Encoding.UTF8.GetBytes(text)));
        _view.SetReader(_reader, new UTF8Encoding(false), 0);
        // Its pages count against the shared content budget until it is disposed.
        old?.Dispose();
        _lastHit = -1;
        ViewerSearchFeedback.Set(_search, null);
        SetSupplementaryOutputActions();
        ScheduleFind();
    }

    private (int End, int Next) LineBounds()
    {
        int newline = _text.IndexOf('\n', _lineStart);
        int next = newline < 0 ? _text.Length : newline + 1;
        int end = newline < 0 ? _text.Length : newline;
        if (end > _lineStart && _text[end - 1] == '\r') end--;
        return (end, next);
    }

    private int SegmentEnd(int start, int end)
    {
        int last = Math.Min(start + SpokenSegmentLength, end);
        if (last < end && last > start && char.IsHighSurrogate(_text[last - 1]) &&
            char.IsLowSurrogate(_text[last])) last++;
        return last;
    }

    private void MoveReportLine(bool forward)
    {
        if (_lineCount == 0) return;
        var (end, next) = LineBounds();
        if (forward)
        {
            int nextSegment = SegmentEnd(_segmentStarts[_segmentIndex], end);
            if (nextSegment < end)
            {
                if (_segmentIndex + 1 == _segmentStarts.Count) _segmentStarts.Add(nextSegment);
                _segmentIndex++;
            }
            else if (_lineIndex + 1 < _lineCount)
            {
                _lineIndex++;
                _lineStart = next;
                _segmentStarts.Clear();
                _segmentStarts.Add(next);
                _segmentIndex = 0;
            }
        }
        else if (_segmentIndex > 0)
        {
            _segmentIndex--;
        }
        else if (_lineIndex > 0)
        {
            int before = _lineStart - 2;
            _lineStart = before < 0 ? 0 : _text.LastIndexOf('\n', before) + 1;
            _lineIndex--;
            _segmentStarts.Clear();
            _segmentStarts.Add(_lineStart);
            int priorEnd = LineBounds().End;
            while (SegmentEnd(_segmentStarts[^1], priorEnd) < priorEnd)
                _segmentStarts.Add(SegmentEnd(_segmentStarts[^1], priorEnd));
            _segmentIndex = _segmentStarts.Count - 1;
        }
        UpdateSpokenLine();
    }

    private void UpdateSpokenLine()
    {
        if (_lineCount == 0)
        {
            _spokenLine.Text = ReportsMsg.NoLinesYet;
            _previousLine.IsEnabled = _nextLine.IsEnabled = false;
            return;
        }
        int end = LineBounds().End;
        int segmentStart = _segmentStarts[_segmentIndex];
        int segmentEnd = SegmentEnd(segmentStart, end);
        // A structured report's line in words (a heading, a field, a table row under its column names), when it is read whole.
        string? said = _segmentIndex == 0 && segmentEnd == end ? _spokenForms?.ElementAtOrDefault(_lineIndex) : null;
        var body = said is null && segmentStart == end ? ReportsMsg.BlankLineText
            : LocalizedText.Of(MessageArg.Text(said ?? _text[segmentStart..segmentEnd], int.MaxValue));
        _spokenLine.Text = Fmt.Sentences(_segmentIndex > 0 || segmentEnd < end
            ? ReportsMsg.SpokenLinePartText(_lineIndex + 1, _lineCount, _segmentIndex + 1)
            : ReportsMsg.SpokenLineText(_lineIndex + 1, _lineCount), body);
        _previousLine.IsEnabled = _lineIndex > 0 || _segmentIndex > 0;
        _nextLine.IsEnabled = _lineIndex + 1 < _lineCount || segmentEnd < end;
    }

    private void UpdateStatus()
    {
        if (_detailsReader is not null)
        {
            if (_recordShown) UpdateRecordStatus();
            else UpdateDetailsStatus();
            return;
        }
        int lines = _text.Count(c => c == '\n');
        _status.Text = Fmt.Parts(_searchNotice, LocalizedText.Of(MessageArg.Text(_subject, LongestSubject)), ReportsMsg.ReadAtText(_readAt),
            ReportsMsg.LinesText(lines), ReportsMsg.KeyReadsAgainText());
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (e.Key == Key.Escape && _copying is not null) { e.Handled = true; _copying.Cancel(); return; }
        if (FocusManager?.GetFocusedElement() is TextBox && e.Key is not (Key.F3 or Key.F5 or Key.F10)) return;
        switch (e.Key)
        {
            case Key.Escape:
            case Key.F10:
                Close();
                break;
            case Key.F5:
            case Key.R when ctrl:
                await ReadAsync();
                break;
            case Key.F when ctrl:
            case Key.F7:
                _search.Focus();
                _search.SelectAll();
                break;
            case Key.F3:
                await FindAsync(!shift);
                break;
            case Key.F2:
                _wrap.IsChecked = _wrap.IsChecked != true;
                break;
            case Key.C when ctrl:
                if (shift) await CopyTextAsync(displayed: true, explicitVisible: false);
                else await CopyAsync(all: false);
                break;
            case Key.S when ctrl:
                await SaveAsync();
                break;
            case Key.OemPlus when ctrl:
            case Key.Add when ctrl:
                _view.FontSize += 1;
                break;
            case Key.OemMinus when ctrl:
            case Key.Subtract when ctrl:
                _view.FontSize -= 1;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void ScheduleFind()
    {
        _findTimer.Stop();
        if (!_closing.IsCancellationRequested && !string.IsNullOrEmpty(_search.Text) && _reader is not null)
            _findTimer.Start();
    }

    private Task FindAsync(bool forward) => FindCoreAsync(forward, automatic: false);

    private async Task FindCoreAsync(bool forward, bool automatic)
    {
        _findTimer.Stop();
        _searchNotice = null;
        _searching?.Cancel();
        if (_closing.IsCancellationRequested) return;
        string pattern = _search.Text ?? "";
        if (pattern.Length == 0 || _reader is not { } reader)
        {
            _search.Focus();
            return;
        }
        using var cts = _searching = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        var encoding = new UTF8Encoding(false);
        bool matchCase = _matchCase.IsChecked == true;
        long from = automatic ? 0 : _lastHit >= 0
            ? (forward ? _lastHit + Math.Max(1, _lastHitLength) : _lastHit) : _view.TopOffset;
        try
        {
            (long found, bool wrapped, bool searchedWhole) = await Task.Run(() =>
            {
                long SearchAt(long offset)
                {
                    if (forward) return ContentSearch.FindText(reader, encoding, offset, pattern, matchCase, ct);
                    return ContentSearch.FindTextBackward(reader, encoding, offset, pattern, matchCase, ct);
                }
                long first = SearchAt(from);
                if (first >= 0) return (first, false, false);
                if (automatic || forward && from <= 0 || !forward && from >= reader.Length)
                    return (-1L, false, true);
                long around = SearchAt(forward ? 0 : reader.Length);
                return (around, around >= 0, true);
            }, ct);
            if (ct.IsCancellationRequested || _closing.IsCancellationRequested || !ReferenceEquals(_searching, cts) || !ReferenceEquals(_reader, reader)) return;
            if (found < 0)
            {
                if (searchedWhole)
                {
                    ViewerSearchFeedback.Set(_search, false);
                }
                _status.Text = searchedWhole ? ReportsMsg.NotFoundInReport(pattern)
                    : ReportsMsg.NotFoundFromHere(ViewerWindow.Way(forward), pattern);
                return;
            }
            ViewerSearchFeedback.Set(_search, true);
            _lastHit = found;
            _lastHitLength = encoding.GetByteCount(pattern);
            _view.SetHighlight(pattern, matchCase);
            _view.ScrollToOffset(found);
            UpdateStatus();
            if (wrapped)
            {
                _searchNotice = ViewerMsg.WrappedInFileText(ViewerWindow.Way(forward), pattern);
                UpdateStatus();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer search, refresh, or closure owns the report now.
        }
        finally
        {
            if (ReferenceEquals(_searching, cts)) _searching = null;
        }
    }

    private async Task CopyAsync(bool all)
    {
        if (!all) { await CopyTextAsync(displayed: false, explicitVisible: false); return; }
        if (RecordOutputRefusal is { } refused) { _copyNotice.Show(refused); return; }
        if (_closing.IsCancellationRequested || !CanPublishReport || Clipboard is not { } clipboard) return;
        _copying?.Cancel();
        using var cts = _copying = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        string text = _text;
        var reader = _reader;
        bool publicationStarted = false;
        bool Current() => !ct.IsCancellationRequested && ReferenceEquals(_copying, cts) && ReferenceEquals(_reader, reader);
        try
        {
            if (text.Contains('\0'))
            {
                _copyNotice.Show(ReportsMsg.ReportHoldsNul);
                return;
            }
            await _copyWrites.WaitAsync(ct);
            try { if (!Current()) return; publicationStarted = true; await TextClipboard.SetTextAsync(clipboard, text); }
            finally { _copyWrites.Release(); }
            if (Current())
            {
                _status.Text = ReportsMsg.WholeReportOnClipboard;
                _copyNotice.Show(ReportsMsg.CopiedWholeReport(text.Length));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            if (Current()) _copyNotice.Show(ViewerMsg.CopyNotFinished(ErrorText.ForPeople(ex)));
        }
        finally
        {
            if (ReferenceEquals(_copying, cts))
            {
                if (ct.IsCancellationRequested && !_closing.IsCancellationRequested) _copyNotice.Show(ContentCopy.CanceledMessage(publicationStarted));
                _copying = null;
            }
        }
    }

    internal async Task CopyTextAsync(bool displayed, bool explicitVisible, Avalonia.Input.Platform.IClipboard? targetClipboard = null)
    {
        if (RecordOutputRefusal is { } refused) { _copyNotice.Show(refused); return; }
        if (_closing.IsCancellationRequested || !CanPublishReport || (targetClipboard ?? Clipboard) is not { } clipboard) return;
        _copying?.Cancel();
        using var cts = _copying = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        var scope = _view.CaptureCopyScope(explicitVisible);
        bool publicationStarted = false;
        bool Current() => !ct.IsCancellationRequested && ReferenceEquals(_copying, cts) && scope is not null
            && ReferenceEquals(_reader, scope.Reader) && scope.Generation == _view.SourceGeneration;
        try
        {
            if (scope is null) { _copyNotice.Show(_view.SelectionEnded ?? ReportsMsg.StillLoadingText); return; }
            _copyNotice.Show(ReportsMsg.ReadingRange(scope.Length, scope.Start), running: true);
            var result = await Task.Run(() => ContentCopy.Read(scope.Reader, scope.Start, scope.Length,
                displayed ? ContentCopyRepresentation.DisplayedText : ContentCopyRepresentation.SourceText, scope.Encoding, scope.DisplayColumn, scope.Revision, ct), ct);
            if (!Current()) return;
            if (result.CanPublish)
            {
                await _copyWrites.WaitAsync(ct);
                try { if (!Current()) return; publicationStarted = true; await TextClipboard.SetTextAsync(clipboard, result.Text); }
                finally { _copyWrites.Release(); }
            }
            if (Current()) { string message = result.Describe(scope.Selected); _copyNotice.Show(message); _status.Text = message; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_closing.IsCancellationRequested && ReferenceEquals(_copying, cts)) _copyNotice.Show(ContentCopy.CanceledMessage(publicationStarted));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            if (Current()) _copyNotice.Show(ViewerMsg.CopyNotFinished(ErrorText.ForPeople(ex)));
        }
        finally
        {
            if (ReferenceEquals(_copying, cts))
            {
                if (ct.IsCancellationRequested && !_closing.IsCancellationRequested) _copyNotice.Show(ContentCopy.CanceledMessage(publicationStarted));
                _copying = null;
            }
        }
    }

    /// <summary>The name that Save as proposes: what the report is about, and what the report is.</summary>
    internal static string ProposedFileName(string subject, LocalizedText kind)
    {
        string stem = Path.GetFileName(subject.TrimEnd('\\', '/')), what = MainViewModel.FileStem(kind);
        return stem.Length > 0 ? $"{stem} {ReportsMsg.FileNameEnd(what, ".txt")}" : ReportsMsg.NamelessFileName(what, ".txt");
    }

    private async Task SaveAsync()
    {
        if (RecordOutputRefusal is { } refused) { _status.Text = refused; return; }
        if (_closing.IsCancellationRequested || !CanPublishReport) return;
        _saving?.Cancel();
        using var cts = _saving = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        var capturedReader = _reader;
        var supplementary = _supplementaryReport;
        string capturedText = TextDirection.StripIsolates(supplementary?.Text ?? _text);
        var kind = _recordShown ? ReportsMsg.RecordTitleText : _kind;
        string? startedOutput = null;
        try
        {
            using var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = supplementary is null ? ReportsMsg.SaveTitle : ReportsMsg.SaveNewTitle,
                SuggestedFileName = ProposedFileName(_subject, kind),
                DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType(FileListMsg.TextFiles) { Patterns = ["*.txt"] }],
            });
            if (ct.IsCancellationRequested || !ReferenceEquals(_reader, capturedReader) || picked?.TryGetLocalPath() is not { } target) return;
            using var owner = _mutationJobs?.BeginDirectMutation();
            owner?.Verify();
            LocalizedText? verificationWarning = null;
            // Windows retains its destination guard. Linux claims a new name only after writing
            // an unnamed stage in a held local directory, so an existing path is never truncated.
            if (supplementary is null && OperatingSystem.IsWindows())
                verificationWarning = await Task.Run(() => FileCat.Platform.Windows.WindowsMetadataReportOutput.Save(target, capturedText, () => startedOutput = target, ct), ct);
            else if (OperatingSystem.IsLinux())
                await Task.Run(() => LinuxReviewedTextOutput.SaveNew(target, capturedText,
                    () => owner?.Verify(), () => startedOutput = target, ct), ct);
            else if (_detailsReader is null && supplementary is null)
                await File.WriteAllTextAsync(target, capturedText, new UTF8Encoding(true), ct);
            else await Task.Run(async () =>
            {
                ct.ThrowIfCancellationRequested();
                if (supplementary is not null && (!Path.IsPathFullyQualified(target) ||
                    OperatingSystem.IsWindows() && !StoragePaths.IsOrdinaryLocalPath(target) || PathUtil.IsOnNetwork(target)))
                    throw Fault.New<IOException>(ReportsMsg.ChooseNewLocalFileText);
                ct.ThrowIfCancellationRequested();
                owner?.Verify();
                await using var output = new FileStream(target, supplementary is null ? FileMode.Create : FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
                startedOutput = target;
                await output.WriteAsync(Encoding.UTF8.GetPreamble(), ct);
                var contents = Encoding.UTF8.GetBytes(capturedText);
                const int chunkSize = 64 * 1024;
                for (int offset = 0; offset < contents.Length; offset += chunkSize)
                    await output.WriteAsync(contents.AsMemory(offset, Math.Min(chunkSize, contents.Length - offset)), ct);
                await output.FlushAsync(ct);
            }, ct);
            owner?.Verify();
            if (!ct.IsCancellationRequested) _status.Text = verificationWarning ?? ReportsMsg.SavedAsText(PathValue.Local(target));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (startedOutput is not null && !_closing.IsCancellationRequested)
                _status.Text = OperatingSystem.IsLinux()
                    ? ReportsMsg.MayBePublishedBeforeCancellation(PathValue.Local(startedOutput))
                    : ReportsMsg.SaveCanceledIncomplete(PathValue.Local(startedOutput));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            if (!_closing.IsCancellationRequested)
                _status.Text = startedOutput is null ? ReportsMsg.NotSavedText(ErrorText.ForPeople(ex))
                    : Fmt.Sentences(OperatingSystem.IsLinux() ? ReportsMsg.MayBePublishedText(PathValue.Local(startedOutput))
                        : ReportsMsg.MayBeIncompleteText(PathValue.Local(startedOutput)), ErrorText.ForPeople(ex));
        }
        finally { if (ReferenceEquals(_saving, cts)) _saving = null; }
    }
}
