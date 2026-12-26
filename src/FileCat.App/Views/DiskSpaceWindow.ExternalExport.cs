using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>What an export of the Disk usage window holds.</summary>
internal enum AnalysisExportKind { Inventory, Comparison, Report }
public sealed partial class DiskSpaceWindow
{
    internal static async Task<string?> ReviewExternalExportAsync(IDialogService dialogs, string folder, LocalizedText observed, string initialName, CancellationToken cancellation)
        => await ReviewExternalOutputAsync(dialogs, folder, observed, initialName, null, cancellation);
    internal static async Task<string?> ReviewExternalOutputAsync(IDialogService dialogs, string folder, LocalizedText observed, string initialName, ReportOptions? report, CancellationToken cancellation)
    {
        var name = new TextBox { Text = initialName, MaxLength = 120 };
        AutomationProperties.SetName(name, report is null ? DiskUsageWindowMsg.ExternalInventoryFilename : DiskUsageWindowMsg.ReportFilename);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        string? NameError()
        {
            try
            {
                if (report is null) AnalysisPrivateInventoryStore.ValidateName(name.Text ?? "");
                else { AnalysisExportDestination.ValidateName(name.Text ?? ""); if (!(name.Text ?? "").EndsWith(report.Extension, StringComparison.Ordinal)) return DiskUsageWindowMsg.UseSelectedReportExtension(report.Extension); }
                return null;
            }
            catch (ArgumentException) { return DiskUsageWindowMsg.UsePortableFilename(report?.Extension ?? ".fcdsa"); }
        }
        name.TextChanged += (_, _) => error.Text = NameError();
        var body = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = report?.Description ?? DiskUsageWindowMsg.ExportInventoryExplanationText, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = Fmt.Lines(DiskUsageWindowMsg.DestinationFolderText(PathValue.Local(folder)), observed), TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = DiskUsageWindowMsg.SensitiveFileNotice, TextWrapping = TextWrapping.Wrap },
            name, error
        } };
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => closer.Close(false)));
        var choice = await dialogs.ShowCustomAsync(report is null ? DiskUsageWindowMsg.ExportEntireInventory : report.ComparisonBundle ? DiskUsageWindowMsg.ExportComparisonBundleTitle : DiskUsageWindowMsg.ExportCapturedReport, body,
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(report is null ? DiskUsageWindowMsg.ExportNewInventory : report.ComparisonBundle ? DiskUsageWindowMsg.ExportNewComparisonBundle : DiskUsageWindowMsg.ExportNewReport, true) { IsAvailable = () => NameError() is null }], name, closer: closer);
        return choice is true ? name.Text : null;
    }
    internal static async Task<bool> ReviewExistingExternalExportAsync(IDialogService dialogs, string name, CancellationToken cancellation)
    {
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => closer.Close(false)));
        return await dialogs.ShowCustomAsync(DiskUsageWindowMsg.KeepExistingOutput, new TextBlock
        {
            Text = DiskUsageWindowMsg.DestinationAlreadyContains(name), TextWrapping = TextWrapping.Wrap
        }, [new DialogButton(DiskUsageWindowMsg.KeepExisting, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.ChooseNewName, true)], closer: closer) is true;
    }
    private async Task<string?> ExportExternalInventoryAsync(AppServices services, LocalizedText observed, CancellationToken lifetime,
        Func<AnalysisIndexedAcquisition, string, string, CancellationToken, Task<AnalysisExportReceipt>> export, Action<Exception> rememberFailure, ReportOptions? report = null)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime, _indexedLifetime.Token);
        try
        {
            if (AnalysisAdmission.Refusal() is { } reason) throw Fault.New<InvalidOperationException>(reason);
            var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = report is null ? DiskUsageWindowMsg.ChooseInventoryExportFolder : report.ComparisonBundle ? DiskUsageWindowMsg.ChooseComparisonExportFolder : DiskUsageWindowMsg.ChooseReportExportFolder, AllowMultiple = false });
            using var picked = new PickedStorageItems(items);
            cancel.Token.ThrowIfCancellationRequested(); if (items.Count == 0) return null;
            string folder = items[0].TryGetLocalPath() ?? throw Fault.New<NotSupportedException>(DiskUsageWindowMsg.ChooseDirectlyAccessibleLocalOutputFolderText);
            AnalysisExportDestination.ValidateFolder(folder);
            string offered = DiskUsageWindowMsg.ProposedAnalysisName(DiskSpaceViewModel.FileStamp(DateTime.Now), report?.Extension ?? ".fcdsa");
            while (true)
            {
                string? reviewed = await ReviewExternalOutputAsync(_dialogs, folder, observed, offered, report, cancel.Token);
                // The name as it was typed; a second review, after a name that exists already, offers it again.
                if (reviewed is null) return null; string name = offered = reviewed; cancel.Token.ThrowIfCancellationRequested();
                try
                {
                    var task = WriteAsync(); var closer = new DialogCloser();
                    using var close = cancel.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => closer.Close(false)));
                    try
                    {
                        if (!task.IsCompleted)
                        {
                            var dismissed = _dialogs.ShowCustomAsync(report is null ? DiskUsageWindowMsg.ExportingCapturedInventory : report.ComparisonBundle ? DiskUsageWindowMsg.ExportingComparisonBundle : DiskUsageWindowMsg.ExportingCapturedReport, new TextBlock
                            { Text = DiskUsageWindowMsg.WritingReviewedCapturedScopeCancelRequests, TextWrapping = TextWrapping.Wrap },
                                [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
                            if (await Task.WhenAny(task, dismissed) == dismissed) cancel.Cancel();
                        }
                        var receipt = await task;
                        return DiskUsageWindowMsg.ExportedAs(report is null ? AnalysisExportKind.Inventory : report.ComparisonBundle ? AnalysisExportKind.Comparison : AnalysisExportKind.Report,
                            receipt.Name, receipt.Bytes);
                    }
                    finally { closer.Close(null); }
                    async Task<AnalysisExportReceipt> WriteAsync()
                    {
                        AnalysisExportReceipt? published = null;
                        try
                        {
                            await using var prepared = await AnalysisIndexedAcquisition.PrepareExportAsync(services, cancel.Token);
                            published = await export(prepared, folder, name, cancel.Token); return published;
                        }
                        catch (Exception error) when (published is not null && error is not AnalysisExportUncertainException)
                        { throw new AnalysisExportUncertainException(name, error); }
                    }
                }
                catch (AnalysisExportTargetExistsException)
                { if (!await ReviewExistingExternalExportAsync(_dialogs, name, cancel.Token)) return null; }
            }
        }
        catch (OperationCanceledException) { return DiskUsageWindowMsg.ExportCanceledNoSuccessfulFullOutput; }
        catch (AnalysisExportUncertainException error)
        { rememberFailure(error); return DiskUsageWindowMsg.OutputPublicationReleaseUncertainKeepExisting; }
        catch (AggregateException error)
        { rememberFailure(new AnalysisCloseUnconfirmedException(error)); return DiskUsageWindowMsg.OutputPickerCleanupUnconfirmedInspectDestination; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException)
        { rememberFailure(error); return DiskUsageWindowMsg.OutputNotExported(ErrorText.ForPeople(error)); }
    }
    private static LocalizedText ExportObservation(SessionIdentity identity, NamespaceCoverage coverage, AnalysisTaint taint) => Fmt.Sentences(
        DiskUsageWindowMsg.ObservedIntervalText(DiskSpaceViewModel.LocalInterval(identity.StartedUtc, identity.ObservedUtc)),
        coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.TraversalCompleteText : DiskUsageWindowMsg.PartialStayPartialText,
        taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageChartMsg.IncludesPrivilegedObservationsText : null);
    private sealed partial class SessionView
    {
        private readonly Button _exportExternal = new() { Content = DiskUsageWindowMsg.ExportEntireInventoryButton };
        private async Task ExportExternalAsync()
        {
            if (_disposed || _persistenceBusy || !Model.CanExport || _actualWork.HasUnconfirmedClose || Model.HistoryServices is not { } services) return;
            using var actual = _actualWork.Enter(); _persistenceBusy = true; Model.Interaction(true); Refresh();
            try
            {
                using var revision = Model.CaptureDisplayedRevision(); var source = revision.Snapshot;
                var status = await _window.ExportExternalInventoryAsync(services, ExportObservation(source.Identity, source.Coverage, source.Taint), Model.HistoryLifetime,
                    (prepared, folder, name, token) => prepared.ExportInventoryAsync(source, folder, name, token), _actualWork.RecordUnconfirmedClose);
                if (!_disposed && status is not null) Model.SetStatus(status);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or AggregateException)
            { _actualWork.RecordUnconfirmedClose(error); if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.ExportReleaseUnconfirmed(ErrorText.ForPeople(error))); }
            finally { _persistenceBusy = false; Model.Interaction(false); if (!_disposed) Refresh(); }
        }
    }
    private sealed partial class IndexedSessionView
    {
        private readonly Button _exportExternal = new() { Content = DiskUsageWindowMsg.ExportEntireInventoryButton };
        private async Task ExportExternalAsync()
        {
            if (_disposed || _persistenceBusy || !HasInventoryStore) return;
            using var actual = _actualWork.Enter(); _persistenceBusy = true; Interaction(true); RefreshIndexedPersistence();
            try
            {
                await using var source = await _source.RetainAsync(_selectionLifetime.Token); var descriptor = source.Descriptor;
                var status = await _window.ExportExternalInventoryAsync(_services!, ExportObservation(descriptor.Identity, descriptor.Coverage, descriptor.Taint), _selectionLifetime.Token,
                    (prepared, folder, name, token) => prepared.ExportInventoryAsync(source, folder, name, token), RememberViewCloseFailure);
                if (!_disposed && status is not null) PersistenceStatus = status;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or AggregateException)
            { RememberViewCloseFailure(error); if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ExportReleaseUnconfirmed(ErrorText.ForPeople(error)); }
            finally { _persistenceBusy = false; Interaction(false); if (!_disposed) RefreshIndexedPersistence(); }
        }
    }
}
