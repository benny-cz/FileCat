using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Core.Jobs;

namespace FileCat.App.Views;

/// <summary>
/// The details window's optional "NTFS compression for this item…" link (I-DETAILS-C). <see cref="Unavailable"/> says why the
/// main window cannot host a review now, or null when it can. <see cref="Open"/> runs one review there for the item the report
/// was opened for, given whether it is a folder and this report's lifetime, and returns once that review has closed.
/// </summary>
public sealed record DetailsCompressionLink(Func<LocalizedText?> Unavailable, Func<bool, CancellationToken, Task> Open);

public sealed partial class ReportWindow
{
    private FileDetailsReader? _detailsReader;
    private FileDetailsObservation? _detailsObservation;
    private FileDetailsTargetCheck? _targetCheck;
    private CancellationTokenSource? _checkingTarget;
    private FileDetailsTier _detailsTier;
    private FileDetailsTier _detailsDisplayedTier;
    private readonly Button _tier = new() { Content = ReportsMsg.ReadFullRecord };
    private LocalizedText? _detailsNotice;
    private Action? _openExtraData;
    private readonly Button _extraData = new() { Content = OperatingSystem.IsWindows() ? ReportsMsg.OpenStreamsAndAttributes : ReportsMsg.OpenAttributes };
    private readonly Button _copyTarget = new() { Content = ReportsMsg.CopyStoredTarget, IsVisible = false };
    private readonly Button _navigateTarget = new() { Content = ReportsMsg.OpenTargetLocation, IsVisible = false };
    private Func<string, CancellationToken, Task<FileDetailsTargetCheck>>? _openTarget;
    private readonly Button _permissions = new() { Content = ReportsMsg.PermissionsAndOwnership };
    private Func<FileDetailsSnapshot?, LocalizedText?>? _permissionsUnavailable;
    private Func<FileDetailsSnapshot, Func<bool>, CancellationToken, Task>? _openPermissions;
    private bool _openingPermissions;
    private DetailsCompressionLink? _compression;
    private readonly Button _compress = new() { Content = ReportsMsg.CompressThisItem, IsVisible = false };
    private Task? _compressing;

    public ReportWindow(string subject, FileDetailsReader reader, Action? openExtraData = null,
        Func<string, CancellationToken, Task<FileDetailsTargetCheck>>? openTarget = null, DetailsCompressionLink? compression = null,
        Func<FileDetailsSnapshot?, LocalizedText?>? permissionsUnavailable = null,
        Func<FileDetailsSnapshot, Func<bool>, CancellationToken, Task>? openPermissions = null,
        JobManager? mutationJobs = null)
        // The details have their own reader; the report's producer is never asked.
        : this(ReportsMsg.DetailsTitleText, subject, _ => throw new InvalidOperationException(), mutationJobs)
    {
        _detailsReader = reader;
        _openExtraData = openExtraData;
        _openTarget = openTarget;
        _compression = compression;
        _permissionsUnavailable = permissionsUnavailable;
        _openPermissions = openPermissions;
        Width = 840; Height = 640; MinWidth = 240; MinHeight = 280;
        // The inherited toolbar and spoken-line controls can exceed a short report's height
        // after wrapping or system text scaling. Keep a report viewport and let focus reveal
        // controls inside their own scroll area.
        void FitChrome()
        {
            double height = ClientSize.Height > 0 ? ClientSize.Height : Height;
            double limit = height * 0.58;
            if (_copyNotice.IsVisible) limit = Math.Min(limit, height - 250);
            _chromeScroll.MaxHeight = Math.Max(50, limit);
        }
        FitChrome();
        SizeChanged += (_, _) => FitChrome();
        _copyNotice.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitChrome(); };
        _view.Wrap = true; _wrap.IsChecked = true;
        _search.MinWidth = 100;
        _actions.Children.Add(_tier);
        _actions.Children.Add(_recordButton);
        _recordButton.Click += async (_, _) => await ToggleRecordAsync();
        if (openExtraData is not null) _actions.Children.Add(_extraData);
        if (openPermissions is not null) _actions.Children.Add(_permissions);
        _actions.Children.Add(_copyTarget);
        _actions.Children.Add(_navigateTarget);
        _actions.Children.Add(_compress);
        _copyTarget.Click += async (_, _) => await CopyStoredTargetAsync();
        _navigateTarget.Click += async (_, _) => await NavigateTargetAsync();
        _compress.Click += async (_, _) => await OpenCompressionReviewAsync();
        _tier.Click += async (_, _) => await SwitchDetailsTierAsync();
        _extraData.Click += (_, _) => _openExtraData?.Invoke();
        _permissions.Click += async (_, _) => await OpenDetailsPermissionsAsync();
        AutomationProperties.SetHelpText(_extraData, ReportsMsg.OpenAttributesHelp);
        ToolTip.SetShowOnDisabled(_compress, true);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        SetDetailsActions();
        // The main window's state (a dialog open there, closing) decides whether the link can open a review: look again
        // whenever the user comes back to this window.
        Activated += (_, _) => { if (!_closing.IsCancellationRequested) SetDetailsActions(); };
        Closed += (_, _) =>
        {
            _openExtraData = null; _openTarget = null; _compression = null; _permissionsUnavailable = null; _openPermissions = null;
            _record = null; _recordNotice = null;
        };
    }

    /// <summary>
    /// Copy and Save take a successful observation: the details tier shown, or a record bound to one object whose values
    /// cannot be decrypted EFS content (<see cref="FileRecordObservation.OutputRefusal()"/>). Never a reading placeholder.
    /// </summary>
    private bool CanPublishDetails => _detailsReader is null || (_recordShown
        ? _record is { } record && !_recordPlaceholder && record.OutputRefusal() is null
        : _detailsObservation is not null);

    private void SetDetailsActions()
    {
        bool ready = CanPublishDetails;
        bool details = !_recordShown;
        _copyAll.IsEnabled = _copyVisible.IsEnabled = _copyDisplayed.IsEnabled = _save.IsEnabled = ready;
        _extraData.IsEnabled = _detailsObservation is not null;
        // The record view keeps only its own actions; every details action returns with the details.
        _extraData.IsVisible = _permissions.IsVisible = _tier.IsVisible = details;
        SetRecordAction();
        string? permissionsReason = _openingPermissions ? ReportsMsg.PermissionsOpen
            : _permissionsUnavailable?.Invoke(_detailsObservation?.Summary);
        _permissions.IsEnabled = permissionsReason is null && _openPermissions is not null;
        ToolTip.SetTip(_permissions, permissionsReason);
        ToolTip.SetShowOnDisabled(_permissions, true);
        AutomationProperties.SetHelpText(_permissions, permissionsReason ?? ReportsMsg.PermissionsHelp);
        _copyTarget.IsVisible = details && _detailsObservation?.Summary.Target.State == FactState.Known;
        bool network = false;
        bool qualified = _detailsObservation is { Summary.Identity.State: FactState.Known } observation &&
            FileDetailsTargets.TryResolve(observation.Summary, OperatingSystem.IsWindows(), out _, out network);
        _navigateTarget.IsVisible = details && qualified && _openTarget is not null;
        _navigateTarget.IsEnabled = _checkingTarget is null;
        _navigateTarget.Content = network ? ReportsMsg.OpenNetworkTargetLocation : ReportsMsg.OpenTargetLocation;
        _tier.Content = _detailsTier == FileDetailsTier.Full ? ReportsMsg.ShowSummary
            : _detailsObservation?.Full is not null ? ReportsMsg.ShowFullRecord : ReportsMsg.ReadFullRecord;
        // Shown wherever the build offers compression; a reason says why it cannot open a review now.
        _compress.IsVisible = details && _compression is not null && _detailsObservation is not null;
        string? blocked = CompressionBlocked();
        _compress.IsEnabled = blocked is null;
        string help = blocked ?? ReportsMsg.CompressHelp;
        ToolTip.SetTip(_compress, help);
        AutomationProperties.SetHelpText(_compress, help);
    }

    private async Task OpenDetailsPermissionsAsync()
    {
        if (_openingPermissions || _closing.IsCancellationRequested || _detailsObservation is not { } captured ||
            _openPermissions is not { } open || _permissionsUnavailable?.Invoke(captured.Summary) is not null) return;
        _openingPermissions = true;
        SetDetailsActions();
        try
        {
            await open(captured.Summary, () => ReferenceEquals(_detailsObservation, captured), _closing.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!_closing.IsCancellationRequested && ReferenceEquals(_detailsObservation, captured))
            {
                _detailsNotice = ReportsMsg.PermissionsNotOpenedText(ErrorText.ForPeople(ex));
                UpdateDetailsStatus();
            }
        }
        finally
        {
            _openingPermissions = false;
            if (!_closing.IsCancellationRequested) SetDetailsActions();
        }
    }

    /// <summary>
    /// Why the compression link cannot open a review now, or null. The observation only says what it is plainly not for (not
    /// a file or folder, not on NTFS); the review reads the item afresh and decides, as it does for a panel's selection.
    /// </summary>
    private LocalizedText? CompressionBlocked()
    {
        if (_compression is not { } link || _detailsObservation is not { } observation) return ReportsMsg.NotReadYetText;
        if (_compressing is not null) return ReportsMsg.CompressionReviewOpenText;
        var summary = observation.Summary;
        if (summary.Kind is not (FileObjectKind.File or FileObjectKind.Directory)) return ReportsMsg.CompressionNeedsFileOrFolderText;
        if (summary.FileSystem is { State: FactState.Known, Value: { } format } && !format.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            return ReportsMsg.CompressionNeedsNtfsText(format);
        return link.Unavailable();
    }

    /// <summary>
    /// One review at a time, for the item this report was opened for. It belongs to this report until it is actionable (closing
    /// the report before then closes it); from then on it belongs to the main window, and closing the report changes nothing.
    /// </summary>
    private async Task OpenCompressionReviewAsync()
    {
        if (_closing.IsCancellationRequested || _compression is not { } link || _detailsObservation is not { } observation ||
            CompressionBlocked() is not null) return;
        var review = link.Open(observation.Summary.Kind == FileObjectKind.Directory, _closing.Token);
        _compressing = review;
        SetDetailsActions();
        try { await review; }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_compressing, review)) _compressing = null;
            if (!_closing.IsCancellationRequested) SetDetailsActions();
        }
    }

    internal Task OpenCompressionReviewForTestAsync() => OpenCompressionReviewAsync();
    internal Button CompressionLinkForTest => _compress;

    private async Task SwitchDetailsTierAsync()
    {
        if (_detailsReader is null || _closing.IsCancellationRequested) return;
        // From the record, a tier switch is first a way back to the details; a record still being read is retired below.
        if (_recordShown) ExitRecordView();
        _reading?.Cancel();
        _checkingTarget?.Cancel();
        _copying?.Cancel(); _saving?.Cancel();
        _detailsReader.Cancel();
        _detailsTier = _detailsTier == FileDetailsTier.Summary ? FileDetailsTier.Full : FileDetailsTier.Summary;
        if (_detailsObservation is not null && (_detailsTier == FileDetailsTier.Summary || _detailsObservation.Full is not null))
        {
            _detailsDisplayedTier = _detailsTier;
            _detailsNotice = null;
            PublishDetails();
        }
        else await (Reading = ReadDetailsCoreAsync(_detailsTier));
        SetDetailsActions();
    }

    private async Task ReadDetailsCoreAsync(FileDetailsTier? requestedTier = null)
    {
        if (_detailsReader is not { } reader || _closing.IsCancellationRequested) return;
        _reading?.Cancel();
        _checkingTarget?.Cancel();
        _copying?.Cancel(); _saving?.Cancel();
        using var cts = _reading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cts.Token;
        var requested = requestedTier ?? (_detailsObservation is null ? _detailsTier : _detailsDisplayedTier);
        _detailsTier = requested;
        _detailsNotice = _detailsObservation is null ? ReportsMsg.ReadingText : ReportsMsg.ReadingAgainText;
        if (_detailsObservation is null)
        {
            Show(ReportsMsg.ReadingDetails);
            UpdateDetailsStatus(announce: false);
        }
        else PublishDetails(announceStatus: false);
        SetDetailsActions();
        try
        {
            var observation = await reader.ReadAsync(requested, ct);
            if (ct.IsCancellationRequested || _closing.IsCancellationRequested || !ReferenceEquals(_reading, cts) || _detailsTier != requested) return;
            if (observation.Full is { ContentKind: not ReportContentKind.MetadataOnly }) throw Fault.New<NotSupportedException>(ReportsMsg.UnqualifiedContentText);
            if (_detailsObservation?.Summary.Identity is { State: FactState.Known } previous &&
                observation.Summary.Identity is { State: FactState.Known } current && previous.Value != current.Value)
            {
                var changed = observation.Summary with { Notes = observation.Summary.Notes.Add(ReportsMsg.OtherObjectThanBeforeText) };
                observation = observation with { Summary = changed, Full = observation.Full is { } paired ? paired with { Summary = changed } : null };
            }
            _detailsObservation = observation;
            _targetCheck = null;
            _detailsDisplayedTier = requested;
            _detailsNotice = null;
            PublishDetails();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _closing.IsCancellationRequested)
        {
            if (!ct.IsCancellationRequested && !_closing.IsCancellationRequested) _detailsNotice = ReportsMsg.ReadCanceledText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && ReferenceEquals(_reading, cts))
            {
                _detailsTier = _detailsDisplayedTier;
                _detailsNotice = ReportsMsg.ReadFailedText(ErrorText.ForPeople(ex));
                if (_detailsObservation is null) { Show(_detailsNotice); _status.Text = _detailsNotice; }
                else PublishDetails();
            }
        }
        finally
        {
            if (ReferenceEquals(_reading, cts)) _reading = null;
            if (!_closing.IsCancellationRequested) SetDetailsActions();
        }
    }

    /// <summary>The report about the item as it is shown, copied and saved.</summary>
    [DisplayText]
    internal static string DetailsText(FileDetailsObservation observation, FileDetailsTier tier, FileDetailsTargetCheck? targetCheck)
    {
        var summary = observation.Summary.ToReport(targetCheck);
        return summary.WithLanguageLine(tier == FileDetailsTier.Full && observation.Full is { } full ? full.ToText(targetCheck) : summary.ToText());
    }

    private void PublishDetails(bool announceStatus = true)
    {
        // The record view owns the text; the details publish again when it is left.
        if (_detailsObservation is not { } observation || _recordShown) return;
        var assembled = new StringBuilder();
        if (_detailsNotice is { } notice)
            assembled.AppendLine(Fmt.Parts(notice, ReportsMsg.ShowingObservationText(observation.Summary.ObservedAt.ToString("O", CultureInfo.InvariantCulture))));
        assembled.Append(DetailsText(observation, _detailsDisplayedTier, _targetCheck));
        // All native acquisition is bounded first. This also bounds newly assembled viewer text.
        const int MaxChars = 2 * 1024 * 1024 - 128;
        if (assembled.Length > MaxChars)
        {
            assembled.Length = MaxChars;
            assembled.Append('\n').Append(ReportsMsg.TextLimitReached);
        }
        string text = assembled.ToString();
        long top = _view.TopOffset;
        Show(text);
        if (top > 0 && top < Encoding.UTF8.GetByteCount(text)) _view.ScrollToOffset(top);
        _readAt = observation.Summary.ObservedAt.LocalDateTime;
        UpdateDetailsStatus(announceStatus);
    }

    private void UpdateDetailsStatus(bool announce = true)
    {
        if (_recordShown) { UpdateRecordStatus(announce); return; }
        // The report itself exposes the pending read. Keep the status live event for the outcome,
        // since a fast read can otherwise lose its completion announcement behind the pending event.
        if (!announce) AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Off);
        var notice = _detailsNotice;
        if (notice is null && _targetCheck is { Kind.State: not FactState.Known } target)
            notice = ReportsMsg.TargetNotOpenedText(target.Kind.Describe(kind => kind.DisplayName()));
        _status.Text = _detailsObservation is { } observation
            ? Fmt.Parts(notice, _detailsDisplayedTier == FileDetailsTier.Full ? ReportsMsg.FullTierText : ReportsMsg.SummaryTierText,
                ReportsMsg.ObservedAtText(observation.Summary.ObservedAt.LocalDateTime), ReportsMsg.KeyReadsTierAgainText())
            : notice ?? ReportsMsg.NoObservationText;
        if (!announce) AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
    }

    internal Task SwitchDetailsTierForTestAsync() => SwitchDetailsTierAsync();
    internal Task RefreshDetailsForTestAsync() => ReadAsync();

    private async Task CopyStoredTargetAsync()
    {
        if (_closing.IsCancellationRequested || _detailsObservation?.Summary.Target.Value is not { } target || Clipboard is not { } clipboard) return;
        _copying?.Cancel();
        using var cts = _copying = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        try
        {
            await _copyWrites.WaitAsync(cts.Token);
            try
            {
                cts.Token.ThrowIfCancellationRequested();
                await Services.TextClipboard.SetExactAsync(clipboard, target.SubstituteName);
            }
            finally { _copyWrites.Release(); }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        { if (!_closing.IsCancellationRequested) _copyNotice.Show(ViewerMsg.CopyNotFinished(ErrorText.ForPeople(ex))); }
        finally { if (ReferenceEquals(_copying, cts)) _copying = null; }
    }

    private async Task NavigateTargetAsync()
    {
        if (_recordShown || _checkingTarget is not null || _closing.IsCancellationRequested || _detailsReader is not { } reader ||
            _detailsObservation is not { Summary.Identity.State: FactState.Known } captured || _openTarget is not { } navigate ||
            !FileDetailsTargets.TryResolve(captured.Summary, OperatingSystem.IsWindows(), out string path, out _)) return;
        _reading?.Cancel();
        using var check = _checkingTarget = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = check.Token;
        SetDetailsActions();
        try
        {
            var fresh = await reader.ReadAsync(FileDetailsTier.Summary, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(_detailsObservation, captured)) return;
            if (fresh.Summary.Target != captured.Summary.Target || fresh.Summary.Identity != captured.Summary.Identity)
            {
                _copying?.Cancel();
                _saving?.Cancel();
                _detailsObservation = fresh;
                _targetCheck = null;
                _detailsTier = _detailsDisplayedTier = FileDetailsTier.Summary;
                _detailsNotice = ReportsMsg.TargetOrSourceChangedText;
                PublishDetails();
                return;
            }
            var target = await navigate(path, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(_detailsObservation, captured)) return;
            _copying?.Cancel();
            _saving?.Cancel();
            _targetCheck = target;
            _detailsNotice = null;
            PublishDetails();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!ct.IsCancellationRequested && ReferenceEquals(_detailsObservation, captured))
            {
                _detailsNotice = ReportsMsg.TargetNotOpenedText(ErrorText.ForPeople(ex));
                UpdateDetailsStatus();
            }
        }
        finally
        {
            _checkingTarget = null;
            if (!_closing.IsCancellationRequested) SetDetailsActions();
        }
    }
}
