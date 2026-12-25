using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    internal static async Task<bool> ConfirmFastNtfsAsync(IDialogService dialogs, FastNtfsScopeReview scope, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        var body = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = DialogText.Paragraphs(DiskUsageWindowMsg.ReadWholeVolumeText(scope.Selection),
                Fmt.Lines(DiskUsageWindowMsg.VolumeIdentifierText(scope.Volume), DiskUsageWindow2Msg.AllocationChoiceText(scope.Components)),
                DiskUsageWindowMsg.FastNtfsNeedsApprovalText)
        };
        var answer = await dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewFastNtfsScope, body,
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.ContinueToAuthorization, true)], closer: closer);
        return answer is true && !cancellation.IsCancellationRequested;
    }

    private sealed partial class SessionView
    {
        private readonly Button _fastNtfsScan = new() { Content = DiskUsageWindowMsg.FastNtfsScan };
        private readonly TextBlock _fastNtfsHelp = new() { TextWrapping = TextWrapping.Wrap };

        private void AddFastNtfsSetup()
        {
            if (Model.HistoryServices is null) return;
            AutomationProperties.SetAutomationId(_fastNtfsScan, "OpenFastNtfsScopeReview");
            AutomationProperties.SetAutomationId(_fastNtfsHelp, "FastNtfsAvailability");
            ToolTip.SetTip(_fastNtfsScan, new RichTip(DiskUsageWindowMsg.FastNtfsScanTooltip, detail:
                DiskUsageWindowMsg.ReadOneWholeLocalNtfsVolume));
            _fastNtfsScan.Click += async (_, _) =>
            {
                nint owner = _window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? handle.Handle : 0;
                await Model.StartFastNtfsAsync(_rootEditors.Select(e => e.Text ?? "").ToArray(), owner,
                    (scope, token) => ConfirmFastNtfsAsync(_window._dialogs, scope, token), CaptureFolderExclusions(), _usePanelFilter.IsChecked == true);
            };
            _setupOptionsPanel.Children.Add(_fastNtfsScan);
            _setupOptionsPanel.Children.Add(_fastNtfsHelp);
            AttachedToVisualTree += async (_, _) => await Model.CheckFastNtfsHelperAsync();
        }

        private void RefreshFastNtfsSetup()
        {
            if (Model.HistoryServices is null) return;
            var reason = Model.FastNtfsUnavailableReason;
            bool scoped = _folderExclusionEditors.Values.Any(editor => editor.Paths.Text?.Any(c => c is not ('\r' or '\n')) == true);
            _fastNtfsScan.IsVisible = reason is null;
            _fastNtfsScan.IsEnabled = reason is null && !scoped && !Model.IsPreparing;
            _fastNtfsHelp.Text = reason ?? (scoped ? DiskSpaceViewModel.FastNtfsFolderExclusionsReason :
                DiskUsageWindowMsg.OneWholeLocalNtfsVolumeAuthorization);
        }
    }
}
