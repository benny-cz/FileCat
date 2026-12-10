using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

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
        private string CoverageReading(AnalysisTree tree, bool compact, out bool warning)
        {
            warning = false;
            if (Model.Running)
                return (Model.Phase is AnalysisPhase.Paused or AnalysisPhase.Pausing ? "Paused" : Model.Phase == AnalysisPhase.Refreshing ? "Refreshing" : "Scanning") +
                    " · results so far";
            var (complete, here, elsewhere, whole) = Model.ScopeCoverage();
            string? source = tree.Snapshot.Freshness switch
            {
                AnalysisFreshness.SourceUnavailable => compact ? "Source unavailable" : "Source unavailable · showing what was recorded",
                AnalysisFreshness.IdentityMismatch => compact ? "Source changed" : "Source changed · showing what was recorded",
                AnalysisFreshness.PossiblyStale => "Results may be stale",
                _ => null
            };
            // Review round 1, #1: a capture partial as a whole says why, whatever scope is viewed.
            string reading = complete
                ? elsewhere == 0 ? "Complete" : "This folder complete · " + Folders(elsewhere) + " elsewhere unread"
                : whole switch
                {
                    AnalysisPartialCapture.Stopped => compact ? "Stopped · partial" : "Stopped · partial results",
                    AnalysisPartialCapture.Failed => compact ? "Failed · partial" : "Scan failed · partial results",
                    AnalysisPartialCapture.CoverageUnknown => compact ? "Coverage unknown" : "Partial results · which folders were read is unknown",
                    AnalysisPartialCapture.Preview => compact ? "Preview · partial" : "Bounded preview · partial results",
                    _ => here > 0 ? "Partial · " + Folders(here) + " here couldn't be read" : compact ? "Partial results" : "Partial results · some contents were not read"
                };
            warning = !complete || source is not null;
            return source is null ? reading : source + " · " + reading;
            static string Folders(int count) => count == 1 ? "1 folder" : count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " folders";
        }
    }
}
