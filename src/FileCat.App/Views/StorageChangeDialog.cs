using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;

namespace FileCat.App.Views;

/// <summary>One immutable capture, one in-flight check and one replaceable latest revision.</summary>
internal sealed class StorageChangeDialog : IDisposable
{
    private readonly bool _efs;
    private readonly StorageSelectionReview _review;
    private readonly DeviceIoScheduler _io;
    private readonly string _device;
    private readonly ImmutableArray<bool> _hidden;
    private readonly CancellationTokenSource _stop;
    private readonly DialogCloser _closer = new();
    private readonly DialogButtonPresentation _primary = new(new(OperationDialogsMsg.ChooseAction));
    private readonly TextBlock _status = Text(), _counts = Text(), _help = Text(), _scopeHelp = Text();
    private readonly TextBox _search = new() { PlaceholderText = OperationDialogsMsg.FindSelected };
    private readonly TextBox _items = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 };
    private readonly Expander _disclosure;
    private readonly RadioButton _selectedOnly, _contents;
    private readonly RadioButton _firstAction, _secondAction;
    private readonly CheckBox _pathConsent = new(), _streamConsent = new(), _decryptionConsent = new();
    private readonly TextBlock _pathDisclosure = Text();
    private readonly bool _hasFiles, _hasFolders;
    private readonly Button _retry;
    private readonly Button _showBlocker = new() { Content = OperationDialogsMsg.CancelAndShowOperation, IsVisible = false };
    private readonly DispatcherTimer _resourceTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private StorageAction? _selectedAction;
    private StorageScope _scope = StorageScope.SelectedItems;
    private Task? _work;
    private bool _pending, _open = true, _milestone, _frozen;
    private ReviewedStorageRoots? _approved;
    private StorageReviewApproval? _approval;
    private CancellationTokenRegistration _initialRegistration, _shutdownRegistration;
    private readonly CancellationToken _initial;
    private readonly Action? _onReady;

    /// <param name="detailsItem">The review is for the one item a File-system details report was opened for (I-DETAILS-C),
    /// not a panel's selection: it says so, and speaks of this item and this folder rather than selected items and marks.</param>
    internal StorageChangeDialog(StorageSelectionReview review, DeviceIoScheduler io, string device,
        IReadOnlyList<bool> hidden, CancellationToken initial = default, Action? onReady = null, bool efs = false, bool detailsItem = false)
    {
        if (hidden.Count != review.Targets.Length) throw Fault.New<ArgumentException>(OperationDialogsMsg.HiddenMarksDoNotMatchText);
        _review = review; _io = io; _device = device; _hidden = hidden.ToImmutableArray(); _initial = initial; _onReady = onReady;
        _efs = efs;
        _hasFolders = review.Sources.Any(source => source.Kind == Core.Resources.EntryKind.Directory);
        _hasFiles = review.Sources.Any(source => source.Kind == Core.Resources.EntryKind.File);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(io.StoppingToken);
        // l10n: technical (names of the two groups of radio buttons)
        string actionGroup = "storage-action-" + Guid.NewGuid().ToString("N");
        _firstAction = ActionOption(efs ? StorageAction.EncryptEfs : StorageAction.Compress, actionGroup);
        _secondAction = ActionOption(efs ? StorageAction.DecryptEfs : StorageAction.RemoveCompression, actionGroup);
        // l10n: technical (the second group of radio buttons)
        string group = "storage-scope-" + Guid.NewGuid().ToString("N");
        string selectedOnly = detailsItem ? OperationDialogsMsg.ScopeFolderOnly : OperationDialogsMsg.ScopeSelectedOnly;
        string withContents = detailsItem ? OperationDialogsMsg.ScopeFolderAndContents : OperationDialogsMsg.ScopeSelectedAndContents;
        _selectedOnly = new RadioButton { Content = Text(selectedOnly), GroupName = group, IsChecked = true };
        _contents = new RadioButton { Content = Text(withContents), GroupName = group };
        _selectedOnly.IsCheckedChanged += (_, _) => { if (_selectedOnly.IsChecked == true) { _scope = StorageScope.SelectedItems; Request(); } };
        _contents.IsCheckedChanged += (_, _) => { if (_contents.IsChecked == true) { _scope = StorageScope.ExistingDescendants; Request(); } };
        AutomationProperties.SetName(_selectedOnly, selectedOnly);
        AutomationProperties.SetName(_contents, withContents);
        _retry = new Button { Content = OperationDialogsMsg.RetryInspection };
        _retry.Click += (_, _) => Request(retry: true);
        _showBlocker.Click += (_, _) =>
        {
            if (StorageReviewResources.NativeBlocker is not { } blocker || blocker.State.IsFinished()) { RenderResourceWait(); return; }
            RequestedOperation = blocker; _closer.Close("blocker");
        };
        AutomationProperties.SetName(_showBlocker, OperationDialogsMsg.CancelAndShowOperationName);
        _resourceTimer.Tick += (_, _) => { if (_open && !_frozen) RenderResourceWait(); };
        AutomationProperties.SetName(_retry, OperationDialogsMsg.RetryInspectionName);
        AutomationProperties.SetName(_search, OperationDialogsMsg.SearchSelectedName);
        AutomationProperties.SetName(_items, OperationDialogsMsg.SelectedListName);
        _search.TextChanged += (_, _) => RenderItems(_review.State);
        _disclosure = new Expander { Header = detailsItem ? OperationDialogsMsg.ItemAndLocation : OperationDialogsMsg.SelectedItemsHeader(review.Targets.Length),
            HorizontalAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Spacing = 6, Children = { _search, _items } } };
        AutomationProperties.SetName(_disclosure, detailsItem ? OperationDialogsMsg.ItemAndLocationName : OperationDialogsMsg.AllSelectedName(review.Targets.Length));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        int hiddenCount = _hidden.Count(value => value);
        Body = new StackPanel { Spacing = 10, Children =
        {
            Text(detailsItem ? OperationDialogsMsg.OnlyDetailsItem
                : Fmt.Sentences(OperationDialogsMsg.SelectedItemsCountText(review.Targets.Length), OperationDialogsMsg.HiddenItemsIncludedText(hiddenCount))),
            _counts, Text(OperationDialogsMsg.CurrentStateNote),
            Text(OperationDialogsMsg.ChooseActionLabel), _firstAction, _secondAction, _help,
        } };
        if (_hasFolders)
        {
            Body.Children.Add(_selectedOnly); Body.Children.Add(_contents); Body.Children.Add(_scopeHelp);
        }
        Body.Children.Add(_status); Body.Children.Add(_showBlocker); Body.Children.Add(_retry); Body.Children.Add(_disclosure);
        if (_efs) AddEfsControls();
        else Body.Children.Add(Text(OperationDialogsMsg.MainDataOnly));
        Body.Children.Add(Text(OperationDialogsMsg.StorageChangesRunSeparately));
        if (!_efs) _review.Request(null, StorageScope.SelectedItems);
        Render();
    }

    internal StackPanel Body { get; }
    internal bool Ready => _milestone;
    internal Task? PendingWork => _work;
    internal Job? RequestedOperation { get; private set; }

    /// <summary>The returned owner must be submitted or disposed by the caller.</summary>
    internal async Task<StorageChangeChoice?> ShowAsync(IDialogService dialogs)
    {
        Task<object?>? dialog = null;
        try
        {
            dialog = dialogs.ShowCustomAsync(OperationDialogsMsg.StorageChangeTitle(Feature), Body,
                [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsDefault: _efs, IsCancel: true),
                 new DialogButton(OperationDialogsMsg.Queue, "queue") { IsAvailable = CanApprove, Validate = Freeze },
                 new DialogButton(OperationDialogsMsg.ChooseAction, "start", IsDefault: !_efs) { Presentation = _primary, IsAvailable = CanApprove, Validate = Freeze }],
                _firstAction, closer: _closer, resizable: true,
                behavior: new DialogBehavior { KeepOperationsUsable = true, SizeKey = _efs ? "storage.efs" : "storage.compression" });
            _initialRegistration = _initial.Register(() => Dispatcher.UIThread.Post(() => { if (!_milestone && _open) _closer.Close("cancel"); }));
            _shutdownRegistration = _stop.Token.Register(() => Dispatcher.UIThread.Post(() => { if (_open) _closer.Close("cancel"); }));
            _resourceTimer.Start();
            Request();
            object? result = await dialog;
            if (result is not ("start" or "queue") || _approved is null || _approval is null) return null;
            var choice = new StorageChangeChoice(_approved, _approval, result is "queue" ? QueueMode.Queue : QueueMode.Start);
            _approved = null; return choice;
        }
        finally
        {
            _open = false; _stop.Cancel();
            _resourceTimer.Stop();
            _initialRegistration.Dispose(); _shutdownRegistration.Dispose();
            try
            {
                if (_work is not null) await _work; // Cancellation cannot retire a native delegate's owner early.
            }
            finally
            {
                _closer.Close("cancel");
                try { if (dialog is not null) await dialog; }
                finally { _approved?.Dispose(); _approved = null; _review.Dispose(); }
            }
        }
    }

    private bool CanApprove() => _open && _milestone && !_frozen && !_stop.IsCancellationRequested && _review.State.CanApprove &&
        (!_efs || _pathConsent.IsChecked == true && (_selectedAction == StorageAction.EncryptEfs
            ? _streamConsent.IsChecked == true : _decryptionConsent.IsChecked == true));
    private bool Freeze()
    {
        if (!CanApprove()) return false;
        var state = _review.State;
        var frozen = _review.Freeze(state.Revision);
        try
        {
            _approval = _efs
                ? frozen.ApproveEfs(state.Action!.Value, state.Scope, new(_pathConsent.IsChecked == true, _streamConsent.IsChecked == true))
                : frozen.Approve(state.Action!.Value, state.Scope);
            _approved = frozen;
            _frozen = true;
            return true;
        }
        catch { frozen.Dispose(); throw; }
    }
    private void Request(bool retry = false)
    {
        if (!_open || _frozen || _stop.IsCancellationRequested) return;
        if (!_milestone && _initial.IsCancellationRequested) { _closer.Close("cancel"); return; }
        if (_efs)
        {
            if (_selectedAction is null) { Render(); return; }
            _pathConsent.IsChecked = false;
            _streamConsent.IsChecked = false;
            _decryptionConsent.IsChecked = false;
        }
        _review.Request(_selectedAction, _scope, retry);
        _pending = _review.State.NeedsInspection;
        Render();
        if (_pending && (_work is null || _work.IsCompleted)) _work = InspectPendingAsync();
    }
    private async Task InspectPendingAsync()
    {
        while (_open && _pending && !_stop.IsCancellationRequested)
        {
            _pending = false; long revision = _review.State.Revision;
            try
            {
                await _review.InspectAsync(_io, _device, revision, _stop.Token, state => Dispatcher.UIThread.Post(() =>
                { if (_open && !_frozen && state.Revision == _review.State.Revision) Render(); }));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error)
            {
                AppLog.Warn("Storage change inspection failed", error);
                if (_open) { Render(); _status.Text = OperationDialogsMsg.CannotInspect(ErrorText.ForPeople(error)); _disclosure.IsExpanded = true; }
                return;
            }
            if (!_open || _stop.IsCancellationRequested || _frozen) return;
            var current = _review.State;
            if (current.Revision != revision) { _pending = true; continue; }
            if (!_milestone && !current.NeedsInspection)
            {
                if (_initial.IsCancellationRequested) { _closer.Close("cancel"); return; }
                _milestone = true; _initialRegistration.Dispose(); _onReady?.Invoke();
            }
            Render();
        }
    }
    private void Render()
    {
        var state = _review.State;
        int enabled = 0, disabled = 0, unknown = 0, unsupported = 0;
        foreach (var root in state.Roots)
        {
            if (root.Problem is not null || root.Stale) unknown++;
            else switch (Observation(root))
            {
                case StorageObservationState.Enabled: enabled++; break;
                case StorageObservationState.Disabled: disabled++; break;
                case StorageObservationState.Unsupported: unsupported++; break;
                default: unknown++; break;
            }
        }
        _counts.Text = OperationDialogsMsg.StateCounts(Feature, Fmt.List([OperationDialogsMsg.EnabledCountText(enabled), OperationDialogsMsg.DisabledCountText(disabled),
            OperationDialogsMsg.UnknownCountText(unknown), OperationDialogsMsg.UnsupportedCountText(unsupported)], ListKind.Plain));
        _help.Text = DialogText.Paragraphs(
            state.Action is { } chosen ? OperationDialogsMsg.StorageActionHelpText(chosen) : OperationDialogsMsg.ChooseExplicitActionText,
            state.Action == StorageAction.EncryptEfs && _hasFiles ? OperationDialogsMsg.EditorsReplaceFilesText : null);
        _scopeHelp.Text = OperationDialogsMsg.ScopeHelp(_scope);
        bool refused = state.Problem is not null || state.Roots.Any(root => root.Problem is not null || root.Stale || root.Observation?.Ineligible is not null ||
            !state.NeedsInspection && Observation(root) is not (StorageObservationState.Enabled or StorageObservationState.Disabled));
        bool chooseBeforeInspection = _efs && _selectedAction is null;
        _status.Text = state.Problem?.Text ?? (chooseBeforeInspection ? OperationDialogsMsg.ChooseActionToInspectText
            : state.Inspecting ? OperationDialogsMsg.CheckingSelectedText(state.Checked, state.Roots.Length)
            : state.NeedsInspection ? OperationDialogsMsg.WaitingForStorageText
            : refused ? OperationDialogsMsg.SomeCannotUseActionText
            : state.Action is null ? OperationDialogsMsg.ChooseActionToContinueText : OperationDialogsMsg.InspectionPassedText);
        if (refused) _disclosure.IsExpanded = true;
        _retry.IsEnabled = !chooseBeforeInspection && !_frozen && !_stop.IsCancellationRequested;
        RenderItems(state);
        RenderApproval(state);
        RenderResourceWait();
    }
    private void RenderResourceWait()
    {
        var state = _review.State;
        bool waiting = _open && !_frozen && !_stop.IsCancellationRequested && (!_efs || _selectedAction is not null) && state.NeedsInspection && !state.Inspecting;
        var blocker = waiting ? StorageReviewResources.NativeBlocker : null;
        _showBlocker.IsVisible = blocker is not null && !blocker.State.IsFinished();
        if (!waiting) return;
        _status.Text = _showBlocker.IsVisible ? OperationDialogsMsg.WaitingForOperation(blocker!.TitleText) : OperationDialogsMsg.WaitingForStorage;
    }
    private void RenderItems(StorageSelectionState state)
    {
        string filter = _search.Text ?? string.Empty;
        var rows = new List<LocalizedText>();
        for (int i = 0; i < _review.Targets.Length; i++)
        {
            var target = _review.Targets[i]; var root = state.Roots[i];
            string location = target.Path;
            if (filter.Length != 0 && !location.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !target.Source.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var reason = root.Problem?.Text ?? root.Observation?.Ineligible?.Text ?? (root.Stale ? OperationDialogsMsg.BindingChangedText
                : state.NeedsInspection ? OperationDialogsMsg.InspectionPendingText
                : root.Observation is null ? OperationDialogsMsg.NotInspectedText : OperationDialogsMsg.InspectionCompleteText);
            rows.Add(Fmt.Lines(
                Fmt.LabelValue(OperationDialogsMsg.FactNameText, StorageRejectedSelectionDialog.Exact(target.Source.Name)),
                Fmt.LabelValue(OperationDialogsMsg.FactOriginalLocationText, ReportQuotes.Path(location)),
                Fmt.LabelValue(OperationDialogsMsg.FactProviderText, OperationDialogsMsg.LocalFilesystemText),
                Fmt.LabelValue(OperationDialogsMsg.FactHiddenMarkText, _hidden[i] ? OperationDialogsMsg.YesText : OperationDialogsMsg.NoText),
                Fmt.LabelValue(OperationDialogsMsg.FactFeatureText(Feature), Observation(root) is { } observed
                    ? OperationDialogsMsg.ObservedStateText(observed) : OperationDialogsMsg.NotInspectedText),
                Fmt.LabelValue(OperationDialogsMsg.FactEligibilityText, ReportQuotes.Text(reason))));
        }
        _items.Text = rows.Count == 0 ? OperationDialogsMsg.NoSelectedMatch : DialogText.Paragraphs(rows.ToArray());
    }

    private StorageFeature Feature => _efs ? StorageFeature.EfsProtection : StorageFeature.NtfsCompression;

    private RadioButton ActionOption(StorageAction action, string group)
    {
        string label = OperationDialogsMsg.StorageActionChoice(action);
        var option = new RadioButton { Content = label, GroupName = group };
        AutomationProperties.SetName(option, label);
        option.IsCheckedChanged += (_, _) =>
        {
            if (option.IsChecked != true) return;
            _selectedAction = action;
            Request();
        };
        return option;
    }

    private StorageObservationState? Observation(StorageSelectionRoot root) => _efs ? root.Observation?.Efs : root.Observation?.Compression;

    private void AddEfsControls()
    {
        _pathDisclosure.Text = OperationDialogsMsg.EfsPathDisclosure;
        SetConsentText(_pathConsent, OperationDialogsMsg.EfsPathConsent);
        SetConsentText(_streamConsent, OperationDialogsMsg.EfsStreamConsent);
        foreach (var consent in new[] { _pathConsent, _streamConsent, _decryptionConsent })
            consent.IsCheckedChanged += (_, _) => RenderApproval(_review.State);
        Body.Children.Add(_pathDisclosure);
        Body.Children.Add(_pathConsent);
        Body.Children.Add(_streamConsent);
        Body.Children.Add(_decryptionConsent);
    }

    private void RenderApproval(StorageSelectionState state)
    {
        string label = state.Action is { } chosen ? OperationDialogsMsg.StorageActionChoice(chosen) : OperationDialogsMsg.ChooseAction;
        var scope = state.Scope == StorageScope.SelectedItems ? OperationDialogsMsg.ScopeSelectedOnlyText : OperationDialogsMsg.ScopeSelectedAndContentsText;
        var effect = OperationDialogsMsg.EffectCompressionText;
        if (_efs)
        {
            _pathDisclosure.IsVisible = _pathConsent.IsVisible = state.Action is not null;
            _streamConsent.IsVisible = state.Action == StorageAction.EncryptEfs;
            _decryptionConsent.IsVisible = state.Action == StorageAction.DecryptEfs;
            if (_decryptionConsent.IsVisible)
            {
                SetConsentText(_decryptionConsent, Fmt.Sentences(_hasFiles ? OperationDialogsMsg.DecryptFilesConsentText : null,
                    _hasFolders ? OperationDialogsMsg.DecryptFoldersConsentText(state.Scope) : null));
            }
            effect = state.Action switch
            {
                StorageAction.EncryptEfs => OperationDialogsMsg.EffectEncryptText,
                StorageAction.DecryptEfs => OperationDialogsMsg.EffectDecryptText,
                _ => OperationDialogsMsg.EffectNoEfsActionText,
            };
        }
        _primary.Update(new(label, label, OperationDialogsMsg.ScopeAndEffect(scope, effect)));
    }

    private static void SetConsentText(CheckBox box, [DisplayText] string text)
    {
        if (box.Content is TextBlock label) label.Text = text;
        else box.Content = Text(text);
        AutomationProperties.SetName(box, text);
    }

    private static TextBlock Text([DisplayText] string? text = null) => new() { Text = text, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch };
    public void Dispose()
    {
        _open = false; _stop.Cancel(); _initialRegistration.Dispose(); _shutdownRegistration.Dispose();
        _resourceTimer.Stop();
        _review.Dispose(); _approved?.Dispose(); _stop.Dispose();
    }
}

internal sealed record StorageChangeChoice(ReviewedStorageRoots Roots, StorageReviewApproval Approval, QueueMode Mode) : IDisposable
{
    public void Dispose() => Roots.Dispose();
}
