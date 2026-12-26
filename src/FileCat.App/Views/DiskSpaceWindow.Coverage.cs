using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        /// <summary>
        /// M-04: the coverage line of the viewed scope. While the scan runs it says so ("Scanning · results so far") and
        /// warns of nothing yet; afterwards it reports this scope: complete, complete with folders unread elsewhere, or
        /// partial with the folders here that could not be read. Only a partial scope or a changed source warns.
        /// </summary>
        private LocalizedText CoverageReading(AnalysisTree tree, bool compact, out bool warning)
        {
            warning = false;
            if (Model.Running)
                return DiskUsageWindowMsg.ReadingSoFarText(Model.Phase is AnalysisPhase.Paused or AnalysisPhase.Pausing ? AnalysisPhase.Paused
                    : Model.Phase == AnalysisPhase.Refreshing ? AnalysisPhase.Refreshing : AnalysisPhase.Scanning);
            var (complete, here, elsewhere, whole) = Model.ScopeCoverage();
            var source = tree.Snapshot.Freshness switch
            {
                AnalysisFreshness.SourceUnavailable => compact ? DiskUsageWindowMsg.SourceUnavailableText : DiskUsageWindowMsg.SourceUnavailableShowingWhatRecordedText,
                AnalysisFreshness.IdentityMismatch => compact ? DiskUsageWindowMsg.SourceChangedText : DiskUsageWindowMsg.SourceChangedShowingWhatRecordedText,
                AnalysisFreshness.PossiblyStale => DiskUsageWindow2Msg.ResultsMayBeStaleText,
                _ => null
            };
            // Review round 1, #1: a capture partial as a whole says why, whatever scope is viewed.
            var reading = complete
                ? elsewhere == 0 ? DiskUsageWindowMsg.CoverageCompleteText : DiskUsageWindowMsg.ThisFolderCompleteText(elsewhere)
                : whole switch
                {
                    AnalysisPartialCapture.Stopped or AnalysisPartialCapture.Failed or AnalysisPartialCapture.CoverageUnknown or AnalysisPartialCapture.Preview =>
                        compact ? DiskUsageWindowMsg.PartialCaptureShortText(whole.Value) : DiskUsageWindowMsg.PartialCaptureLongText(whole.Value),
                    _ => here > 0 ? DiskUsageWindowMsg.FoldersHereUnreadText(here) : compact ? DiskUsageWindowMsg.PartialResultsText : DiskUsageWindowMsg.PartialResultsUnplacedText
                };
            warning = !complete || source is not null;
            return Fmt.Parts(source, reading);
        }
    }
}
