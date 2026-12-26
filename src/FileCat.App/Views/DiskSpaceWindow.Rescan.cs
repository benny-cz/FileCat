using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private LocalizedText? _rescanReason;
        internal void RefreshRescanAvailability()
        {
            if (_disposed) return;
            RefreshRecordedResultAvailability();
            RefreshBranchAvailability();
            var refusal = _branchRefresh is not null ? DiskUsageWindowMsg.BranchRefreshAlreadyRunningText :
                Model.RescanUnavailableReason ?? (!_window._admissionPool.HasCapacity ? _window._admissionPool.Refusal : null);
            var usual = DiskUsageWindowMsg.RescanAllHelpText;
            Offer(_rescan, refusal, usual);
            var detail = refusal ?? usual;
            if (_rescanReason == detail) return;
            _rescanReason = detail;
            AutomationProperties.SetHelpText(_rescanHelp, detail);
            ToolTip.SetTip(_rescanHelp, new RichTip(DiskUsageWindow2Msg.RescanAllLocations, detail: detail));
        }

        private async Task RescanAllAsync()
        {
            if (_disposed || _branchRefresh is not null || !Model.CanRescan) return;
            AnalysisSessionAdmission.Slot? admission = null; DiskSpaceViewModel? refreshed = null;
            using var actual = _actualWork.Enter();
            try
            {
                admission = _window._admissionPool.Acquire(); // Reserve before any private/source I/O.
                refreshed = await Model.CreateRescannedAsync();
                if (_disposed || _window._closed || refreshed is null) return;
                var transferred = admission; admission = null;
                _window.AddReservedSession(refreshed, [], transferred, tabRole: AnalysisTabRole.Rescan);
                refreshed = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.RescanUnavailable(ErrorText.ForPeople(error))); }
            finally
            {
                Task close = Task.CompletedTask;
                if (refreshed is not null) { refreshed.Dispose(); close = refreshed.CloseCompletion; }
                if (admission is not null) await admission.CloseAfterAsync(close);
                else await close;
            }
        }
    }
}
