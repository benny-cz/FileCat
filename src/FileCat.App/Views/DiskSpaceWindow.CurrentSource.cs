using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed record RecordedSourceChoice(string Name, AnalysisKind Kind);
    private bool _choosingCurrentSource;

    private async Task BindCurrentSourceAsync(AppServices services, RecordedSourceChoice recorded, Action<string> status, CancellationToken lifetime)
    {
        if (_closed || _choosingCurrentSource || _dialogs.IsOpen || lifetime.IsCancellationRequested) return;
        if (!CanAddSession) { ExplainSessionLimit(); return; }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime, _indexedLifetime.Token);
        AnalysisSessionAdmission.Slot? admission = null;
        DiskSpaceViewModel? pendingModel = null;
        bool preparing = false;
        _choosingCurrentSource = true;
        try
        {
            if (AnalysisAdmission.Refusal() is { } reason) throw Fault.New<InvalidOperationException>(reason);
            // The chooser receives only a title and type. Recorded locators and names
            // must never seed the current picker, be resolved, or open a source.
            IReadOnlyList<IStorageItem> picked = recorded.Kind == AnalysisKind.Directory
                ? await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = DiskUsageWindowMsg.ChooseCurrentFolder, AllowMultiple = false })
                : await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = DiskUsageWindowMsg.ChooseCurrentFile, AllowMultiple = false });
            using var items = new PickedStorageItems(picked);
            if (picked.Count != 1) return;
            cancel.Token.ThrowIfCancellationRequested();
            string path = picked[0].TryGetLocalPath() ?? throw Fault.New<NotSupportedException>(DiskUsageWindowMsg.ChooseDirectlyAccessibleLocalFileFolderText);
            ValidateCurrentSourceChoice(path);
            bool network = await AnalysisIo.Run(services.Io, PathUtil.GetDeviceKey(path), _ => PathUtil.IsOnNetwork(path), cancel.Token);
            if (network) throw Fault.New<NotSupportedException>(DiskUsageWindowMsg.ChooseFileFolderLocalDiskText);
            cancel.Token.ThrowIfCancellationRequested();
            if (!CanAddSession) { ExplainSessionLimit(); return; }
            admission = _admissionPool.Acquire();
            preparing = true;
            if (_pendingIndexed++ == 0) _indexedIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            status(DiskUsageWindowMsg.CheckingCurrentItemReview);
            var model = pendingModel = DiskSpaceViewModel.ForCurrentSource(services, recorded.Kind);
            await model.StartReviewedCurrentSourceAsync(path, async (resolved, token) =>
            {
                if (!await ReviewCurrentSourceAsync(_dialogs, recorded.Name, path, token, resolved)) return false;
                token.ThrowIfCancellationRequested();
                var slot = admission!;
                admission = null;
                AddReservedSession(model, [resolved], slot);
                pendingModel = null;
                return true;
            }, cancel.Token);
            if (pendingModel is not null && !_closed && !cancel.IsCancellationRequested) status(model.Status);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        { if (!_closed && !cancel.IsCancellationRequested) status(ErrorText.ForPeople(error)); }
        finally
        {
            try
            {
                pendingModel?.Dispose();
                Task close = pendingModel?.CloseCompletion ?? Task.CompletedTask;
                if (admission is not null) await admission.CloseAfterAsync(close);
                else await close;
            }
            catch (Exception error) { RecordIndexedCloseFailure(error); }
            finally
            {
                _choosingCurrentSource = false;
                if (preparing && --_pendingIndexed == 0) { _indexedIdle.TrySetResult(); if (_closed) _indexedLifetime.Dispose(); }
            }
        }
    }

    private static void ValidateCurrentSourceChoice(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || path.Contains('\ufffd') ||
            !AnalysisPrivateInventoryStore.WellFormedText(path) || System.Text.Encoding.UTF8.GetByteCount(path) > AnalysisLimits.LocatorBytes ||
            path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(component => component is "." or ".."))
            throw Fault.New<NotSupportedException>(DiskUsageWindowMsg.ChooseAbsoluteLocalPathFromFileText);
        if (OperatingSystem.IsWindows() && Path.GetPathRoot(path) is not [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '\\' or '/'])
            throw Fault.New<NotSupportedException>(DiskUsageWindowMsg.ChooseFileFolderLocalDriveText);
    }

    internal static async Task<bool> ReviewCurrentSourceAsync(IDialogService dialogs, string recorded, string current,
        CancellationToken cancellation, string? resolved = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        var rules = OperatingSystem.IsWindows() ? AnalysisNameRules.Windows : AnalysisNameRules.Unix;
        string currentDisplay = AnalysisNames.DisplayPath(current, rules);
        var review = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = DialogText.Paragraphs(DiskUsageWindowMsg.RecordedEntryReviewText(recorded), DiskUsageWindowMsg.CurrentItemReviewText(PathValue.Shown(currentDisplay)),
                resolved is null || resolved == current ? null : DiskUsageWindowMsg.ResolvedPathReviewText(PathValue.Shown(AnalysisNames.DisplayPath(resolved, rules))),
                DiskUsageWindowMsg.ReadCurrentItemExplanationText)
        };
        var choice = await dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewCurrentSource, review,
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.AnalyzeCurrentSelection, true)], closer: closer);
        return choice is true && !cancellation.IsCancellationRequested;
    }

    private sealed partial class SessionView
    {
        private readonly Button _bindCurrentSource = new() { Content = DiskUsageWindow2Msg.BindCurrentSource, IsVisible = false };

        private RecordedSourceChoice? RecordedChoice()
        {
            var tree = Model.Tree;
            if (tree is null || tree.Snapshot.Origin == AnalysisOrigin.LiveSession || Model.HistoryServices is null ||
                tree.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.CapturedNode is not { Kind: AnalysisKind.File or AnalysisKind.Directory } node ||
                !tree.Snapshot.Roots.Any(root => root.Id == node.RootId && root.Scheme == "file")) return null;
            return new(node.Name, node.Kind);
        }

        private async Task BindRecordedSourceAsync(RecordedSourceChoice choice)
        {
            if (_disposed || Model.HistoryServices is not { } services) return;
            using var work = _actualWork.Enter();
            _bindCurrentSource.IsEnabled = false;
            try { await _window.BindCurrentSourceAsync(services, choice, Model.SetStatus, Model.HistoryLifetime); }
            finally { if (!_disposed) _bindCurrentSource.IsEnabled = true; }
        }
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _bindIndexedSource = new() { Content = DiskUsageWindow2Msg.BindCurrentSource, IsVisible = false };

        private RecordedSourceChoice? IndexedRecordedChoice()
        {
            if (_services is null || _explorer.Descriptor.Origin == AnalysisOrigin.LiveSession ||
                _shownInspection?.Row.Path is not { Kind: AnalysisKind.File or AnalysisKind.Directory } path || path.Id != _focus ||
                !_explorer.Descriptor.Roots.Any(root => root.Id == path.RootId && root.Scheme == "file")) return null;
            return new(path.Name, path.Kind);
        }

        private async Task BindIndexedSourceAsync()
        {
            if (_disposed || _services is not { } services || IndexedRecordedChoice() is not { } choice) return;
            using var work = _actualWork.Enter();
            _bindIndexedSource.IsEnabled = false;
            try { await _window.BindCurrentSourceAsync(services, choice, text => _inspectorStatus.Text = text, _selectionLifetime.Token); }
            finally { if (!_disposed) _bindIndexedSource.IsEnabled = true; }
        }
    }
}
