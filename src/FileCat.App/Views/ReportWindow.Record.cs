using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;

namespace FileCat.App.Views;

/// <summary>
/// DEC-05: the item's full file-system record (D-56) in the details window. The summary and the metadata-only full record
/// stay first; the record is read only through its own action, on the item's device through the details reader (off the UI
/// thread, admitted, one running and one pending request, retired by leaving, refreshing or closing). It is shown as the
/// record writes itself, with a spoken form for every heading, warning, field and table row, and it is copied or saved only
/// while it is bound to one object whose values cannot be decrypted EFS content.
/// </summary>
public sealed partial class ReportWindow
{
    private readonly Button _recordButton = new() { Content = ReportsMsg.ReadRecord };
    private bool _recordShown;
    private FileRecordObservation? _record;
    private LocalizedText? _recordNotice;
    /// <summary>What the spoken line says for each line of the text shown (null: as shown).</summary>
    private string?[]? _spokenForms;

    /// <summary>The record view shows a placeholder, not a record: nothing there is an observation to copy or save.</summary>
    private bool _recordPlaceholder;

    /// <param name="placeholder">The notice stands in the place of a record that has not been read yet.</param>
    private void SetRecordNotice(LocalizedText? notice, bool placeholder = false)
    {
        _recordNotice = notice;
        _recordPlaceholder = placeholder;
    }

    /// <summary>The record's refusal while it is shown and read, said where Copy or Save was asked for; null otherwise.</summary>
    private LocalizedText? RecordOutputRefusal => _detailsReader is not null && _recordShown && !_closing.IsCancellationRequested &&
        !_recordPlaceholder && _record?.OutputRefusal() is { } refusal
            ? ReportsMsg.OutputUnavailableText(refusal) : null;

    private void SetRecordAction()
    {
        string help;
        if (_recordShown)
        {
            _recordButton.Content = _detailsDisplayedTier == FileDetailsTier.Full ? ReportsMsg.ShowFullRecord : ReportsMsg.ShowSummary;
            help = _reading is null ? ReportsMsg.ReturnsToDetails(_detailsDisplayedTier) : ReportsMsg.ReturnsToDetailsAndStops(_detailsDisplayedTier);
            _recordButton.IsEnabled = true;
        }
        else
        {
            _recordButton.Content = _record is null ? ReportsMsg.ReadRecord : ReportsMsg.ShowRecord;
            help = ReportsMsg.RecordHelp;
            _recordButton.IsEnabled = _detailsObservation is not null;
        }
        AutomationProperties.SetHelpText(_recordButton, help);
        ToolTip.SetTip(_recordButton, help);
    }

    /// <summary>The view's name for the reader, the title and Save as: details or the record.</summary>
    private void SetViewNames()
    {
        var kind = _recordShown ? ReportsMsg.RecordTitleText : _kind;
        AutomationProperties.SetName(_view, kind);
        string name = Path.GetFileName(_subject.TrimEnd('\\', '/'));
        Title = ReportsMsg.WindowTitle(name.Length > 0 ? name : _subject, kind);
    }

    private async Task ToggleRecordAsync()
    {
        if (_detailsReader is not { } reader || _closing.IsCancellationRequested) return;
        if (_recordShown)
        {
            ExitRecordView();
            PublishDetails();
            SetDetailsActions();
            return;
        }
        if (_detailsObservation is null) return;
        // The record takes the reader's one running request: a details read or target check in progress is retired.
        _reading?.Cancel();
        _checkingTarget?.Cancel();
        _copying?.Cancel(); _saving?.Cancel();
        reader.Cancel();
        _detailsTier = _detailsDisplayedTier;
        _detailsNotice = null;
        _recordShown = true;
        SetViewNames();
        if (_record is not null)
        {
            SetRecordNotice(null);
            PublishRecord(keepPlace: false);
            SetDetailsActions();
        }
        else await (Reading = ReadRecordCoreAsync());
    }

    /// <summary>Leaves the record view; a record still being read is retired at once, its native read keeps its permit until it returns.</summary>
    private void ExitRecordView()
    {
        _reading?.Cancel();
        _copying?.Cancel(); _saving?.Cancel();
        _detailsReader?.Cancel();
        _recordShown = false;
        SetRecordNotice(null);
        SetViewNames();
    }

    private async Task ReadRecordCoreAsync()
    {
        if (_detailsReader is not { } reader || _closing.IsCancellationRequested || !_recordShown) return;
        _reading?.Cancel();
        _checkingTarget?.Cancel();
        _copying?.Cancel(); _saving?.Cancel();
        using var cts = _reading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        if (_record is null)
        {
            SetRecordNotice(ReportsMsg.ReadingRecordText, placeholder: true);
            Show(ReportsMsg.ReadingRecord);
            UpdateRecordStatus(announce: false);
        }
        else
        {
            SetRecordNotice(ReportsMsg.ReadingRecordAgainText);
            PublishRecord(announceStatus: false);
        }
        SetDetailsActions();
        // Another window's record holds FileCat's one record reservation: say so instead of an unexplained wait.
        void Waiting() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(_reading, cts) || !_recordShown) return;
            if (_record is null)
            {
                SetRecordNotice(ReportsMsg.WaitingForRecordText, placeholder: true);
                Show(ReportsMsg.WaitingForRecord);
                UpdateRecordStatus();
            }
            else
            {
                SetRecordNotice(ReportsMsg.WaitingForRecordAgainText);
                PublishRecord();
            }
        });
        try
        {
            FileRecordObservation? record = null;
            LocalizedText? failure = null;
            try { record = await reader.ReadRecordAsync(ct, Waiting); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _closing.IsCancellationRequested) { return; }
            // The record parses on-disk structures: any failure is said in the window, never thrown at it.
            catch (Exception ex) { failure = ErrorText.ForPeople(ex); }
            if (ct.IsCancellationRequested || _closing.IsCancellationRequested || !ReferenceEquals(_reading, cts) || !_recordShown) return;
            if (record is not null)
            {
                _record = record;
                SetRecordNotice(null);
                PublishRecord();
                return;
            }
            var failed = ReportsMsg.RecordReadFailedText(failure ?? LocalizedText.Empty);
            SetRecordNotice(failed);
            if (_record is not null) PublishRecord();
            else
            {
                Show(failed);
                UpdateRecordStatus();
            }
        }
        finally
        {
            if (ReferenceEquals(_reading, cts)) _reading = null;
            if (!_closing.IsCancellationRequested) SetDetailsActions();
        }
    }

    /// <summary>The record as it is shown, copied and saved, and what the spoken line says for each of its lines (null: as shown).</summary>
    internal static (string Text, string?[]? Spoken) RecordText(InspectionReport record)
    {
        string report = record.ToText();
        var spoken = SpokenReport.Lines(record, report);
        // The line with the language stands after the title and is read as shown.
        return Fmt.LanguageLine() is null ? (report, spoken)
            : (record.WithLanguageLine(report), spoken is [var title, .. var rest] ? [title, null, .. rest] : spoken);
    }

    /// <param name="keepPlace">Keep the scroll position (a refresh of the record); false when the record replaces the details.</param>
    private void PublishRecord(bool announceStatus = true, bool keepPlace = true)
    {
        if (_record is not { } observation || !_recordShown) return;
        var heading = new List<string>();
        if (_recordNotice is { } notice) heading.Add(Fmt.Parts(notice, ReportsMsg.ShowingRecordText(observation.Before.ObservedAt.ToString("O", CultureInfo.InvariantCulture))));
        if (_detailsObservation?.Summary.Identity is { State: FactState.Known, Value: { } seen } &&
            observation.Before.Identity is { State: FactState.Known, Value: { } recorded } && seen != recorded)
            heading.Add(ReportsMsg.RecordOfOtherObject);
        if (observation.OutputRefusal() is { } refusal) heading.Add(ReportsMsg.OutputUnavailable(refusal));
        var (report, forms) = RecordText(observation.Record);
        // One line each (a failure's message can hold line breaks), so the spoken forms stay on their own lines.
        string text = heading.Count == 0 ? report
            : string.Join(Environment.NewLine, heading.Select(line => line.ReplaceLineEndings(" "))) + Environment.NewLine + report;
        string?[]? spoken = forms is { } lines ? [.. Enumerable.Repeat<string?>(null, heading.Count), .. lines] : null;
        // The same bound as the details text: every native acquisition is bounded first; this bounds the assembled text.
        const int MaxChars = 2 * 1024 * 1024 - 128;
        if (text.Length > MaxChars)
        {
            int whole = text.AsSpan(0, MaxChars).Count('\n'); // lines before the cut; the cut line is read as shown
            if (spoken is not null && spoken.Length > whole) spoken = spoken[..whole];
            text = text[..MaxChars] + "\n" + ReportsMsg.TextLimitReached;
        }
        long top = keepPlace ? _view.TopOffset : 0;
        Show(text, spoken: spoken);
        if (top > 0 && top < System.Text.Encoding.UTF8.GetByteCount(text)) _view.ScrollToOffset(top);
        _readAt = observation.Before.ObservedAt.LocalDateTime;
        UpdateRecordStatus(announceStatus);
    }

    private void UpdateRecordStatus(bool announce = true)
    {
        // As for the details: the pending read is in the text, and the status announces the outcome.
        if (!announce) AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Off);
        _status.Text = _record is { } record && !_recordPlaceholder
            ? Fmt.Parts(_recordNotice, ReportsMsg.RecordTitleText, ReportsMsg.ReadAtText(record.Before.ObservedAt.LocalDateTime), ReportsMsg.LinesText(_lineCount),
                record.OutputRefusal() is null ? null : ReportsMsg.CopyAndSaveUnavailableText, ReportsMsg.KeyReadsAgainText())
            : _recordNotice ?? ReportsMsg.RecordNotReadText;
        if (!announce) AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
    }
}
