using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;
using FileCat.Core.Search;

namespace FileCat.App.Views;

/// <summary>Short, truthful search feedback kept separate from the changing folder path.</summary>
internal sealed record FindFeedback(LocalizedText Headline, LocalizedText Qualifications, LocalizedText Activity,
    LocalizedText EmptyHeadline, LocalizedText EmptyExplanation, bool HasLog)
{
    internal static FindFeedback Create(bool finished, bool complete, int resultCount, long folders, long files,
        long matches, string? currentFolder, IReadOnlyList<SearchLogEntry> log, bool regexTimedOut, LocalizedText scope,
        long predicatesUnexamined = 0, bool stoppedEarly = false)
    {
        int inaccessible = log.Count(e => e.Kind == SearchLogKind.Inaccessible);
        int ignored = log.Count(e => e.Kind == SearchLogKind.Ignored);
        int skipped = log.Count(e => e.Kind == SearchLogKind.Skipped);
        int gone = log.Count(e => e.Kind == SearchLogKind.Gone);
        int warnings = log.Count(e => e.Kind == SearchLogKind.Warning);
        int notSearched = inaccessible + ignored + skipped + gone;
        bool limited = inaccessible + skipped + gone + warnings > 0 || regexTimedOut;

        var headline = !finished
            ? resultCount == 0 ? FindMsg.SearchingNoMatchesText : FindMsg.SearchingResultsAppearingText
            : !complete && !stoppedEarly ? resultCount == 0 ? FindMsg.NoMatchesExaminedLimitedText : FindMsg.FinishedLimitedText
            : !complete ? resultCount == 0 ? FindMsg.StoppedNoResultsText : FindMsg.StoppedPartialResultsText
            : resultCount == 0 ? matches > 0 ? FindMsg.NoResultsInListText
                : limited ? FindMsg.NoMatchesSearchedPortionText
                : ignored > 0 ? FindMsg.NoMatchesOutsideExclusionsText : FindMsg.NoMatchesText
            : limited ? FindMsg.FinishedLimitedText : ignored > 0 ? FindMsg.FinishedExclusionsText : FindMsg.FinishedText;

        var reasons = new List<LocalizedText>();
        if (inaccessible > 0) reasons.Add(FindMsg.CountInaccessibleText(inaccessible));
        if (ignored > 0) reasons.Add(FindMsg.CountIgnoredText(ignored));
        if (skipped > 0) reasons.Add(FindMsg.CountSkippedText(skipped));
        if (gone > 0) reasons.Add(FindMsg.CountMissingText(gone));
        var qualifications = Fmt.Parts(
            predicatesUnexamined > 0 ? FindMsg.CandidatesUnexaminedText(predicatesUnexamined) : null,
            notSearched > 0 ? FindMsg.NotSearchedText(notSearched, Fmt.List(reasons, ListKind.Plain)) : null,
            warnings > 0 ? FindMsg.WarningsText(warnings) : null,
            regexTimedOut ? FindMsg.ExpressionTimedOutText : null);

        var activity = Fmt.Parts(DialogContractsMsg.FoldersText(folders), FindMsg.FilesReadText(files), FindMsg.CountMatchedText(matches),
            !finished && !string.IsNullOrWhiteSpace(currentFolder) ? DialogText.ShownPath(currentFolder) : null);

        var emptyHeadline = !finished ? FindMsg.SearchingNoMatchesYetText
            : !complete && !stoppedEarly ? FindMsg.NoMatchesExaminedText
            : !complete ? FindMsg.SearchStoppedNoResultsText
            : headline;
        var more = Fmt.Sentences(
            finished && complete && resultCount == 0 && matches > 0 ? FindMsg.MatchesHiddenText : null,
            finished && log.Count > 0 ? FindMsg.ReviewLogForExclusionsText : null,
            finished && regexTimedOut ? FindMsg.ContentChecksTimedOutText : null,
            !finished || complete ? null : stoppedEarly ? FindMsg.OnlyPartSearchedText : FindMsg.SomeNotCheckedText);
        var emptyExplanation = more.IsEmpty ? FindMsg.CriteriaAndScopeText(scope)
            : Fmt.Sentences(FindMsg.CriteriaAndScopeSentenceText(scope), more);
        return new FindFeedback(headline, qualifications, activity, emptyHeadline, emptyExplanation, log.Count > 0);
    }
}
