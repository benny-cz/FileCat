using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.ViewModels;

/// <summary>Wording shared by both reviews of an interrupted operation: Operations' review and Run again.</summary>
internal static class InterruptedJobText
{
    /// <summary>Up to ten paths, whole and each on a line with a bullet, then how many more there are.</summary>
    public static LocalizedText Bullets(IReadOnlyList<string> paths) => Bullets([.. paths.Select(DialogText.WholePath)]);

    /// <summary>Up to <paramref name="max"/> lines with a bullet, then how many more there are.</summary>
    public static LocalizedText Bullets(IReadOnlyList<LocalizedText> items, int max = 10) => DialogText.Bullets(items, max);

    public static LocalizedText TransferReview(JobKind kind, Location destination, IReadOnlyList<ItemRef> sources, string? newName,
        TransferOptions options, QueueMode mode, bool continuing)
    {
        var mapping = Bullets([.. sources.Select(item =>
        {
            string folder = options.Flatten || string.IsNullOrEmpty(item.RelativeFolder)
                ? destination.Path : RelativeFolders.Resolve(destination.Path, item.RelativeFolder);
            return Fmt.Route(DialogText.WholePath(item.FileSystemPath!),
                DialogText.WholePath(Path.Combine(folder, sources.Count == 1 && newName is { Length: > 0 } ? newName : item.Name)));
        })], max: RecoverableTransferIntent.RootLimit);
        var choices = Fmt.Lines(
            InterruptedJobTextMsg.DestinationText(PathValue.Local(destination.Path)),
            FilesMatching(options),
            options.Filter is { } filter ? InterruptedJobTextMsg.ResolvedMatchingRulesText(filter.ResolvedDescription) : null,
            options.Flatten ? InterruptedJobTextMsg.FolderLayoutFlatText : InterruptedJobTextMsg.FolderLayoutKeptText,
            options.Verify == VerifyMode.ReadBack ? InterruptedJobTextMsg.VerificationReadBackText : InterruptedJobTextMsg.VerificationSizeText,
            Fmt.Parts(
                options.PreserveTimestamps ? InterruptedJobTextMsg.TimestampsPreservedText : InterruptedJobTextMsg.TimestampsNotPreservedText,
                options.PreserveAttributes ? InterruptedJobTextMsg.AttributesPreservedText : InterruptedJobTextMsg.AttributesNotPreservedText),
            Fmt.Parts(options.RateLimit == 0 ? InterruptedJobTextMsg.SpeedUnlimitedText : InterruptedJobTextMsg.SpeedLimitedText(options.RateLimit), Start(mode)),
            Fmt.Sentences(
                continuing && options.Conflicts == ConflictPolicy.Skip
                    ? InterruptedJobTextMsg.ExistingItemsSkippedByRecoveryText : InterruptedJobTextMsg.ExistingItemsText(Known(options.Conflicts)),
                options.Conflicts == ConflictPolicy.Skip ? InterruptedJobTextMsg.SkippedFilesAreKeptText : InterruptedJobTextMsg.ConflictsUseSelectedPolicyText,
                kind == JobKind.Move ? InterruptedJobTextMsg.SkippedDestinationKeepsSourceText : null));
        return DialogText.Paragraphs(choices, Fmt.Lines(InterruptedJobTextMsg.MappingForEveryRootText, mapping));
    }

    public static IReadOnlyList<OverlayLine> ApprovalHighlights(JobKind kind, Location destination,
        IReadOnlyList<ItemRef> sources, int recordedSources, string? newName,
        TransferOptions options, QueueMode mode, bool newTransfer)
    {
        var shown = kind == JobKind.Move ? JobKind.Move : JobKind.Copy;
        var highlights = new List<OverlayLine>
        {
            Fmt.Parts(newTransfer ? InterruptedJobTextMsg.NewTransferActionText(shown) : InterruptedJobTextMsg.ContinuedTransferActionText(shown),
                InterruptedJobTextMsg.RecordedRootsAvailableText(sources.Count, recordedSources)),
            InterruptedJobTextMsg.DestinationText(PathValue.Local(destination.Path)),
            FilesMatching(options),
            new(Fmt.Parts(InterruptedJobTextMsg.ExistingItemsInShortText(Known(options.Conflicts)),
                options.Verify == VerifyMode.ReadBack ? InterruptedJobTextMsg.VerificationReadBackInShortText : InterruptedJobTextMsg.VerificationSizeText),
                OverlayLineKind.ExistingItems),
            Start(mode),
        };
        if (sources.Count == 1)
        {
            var item = sources[0];
            string name = newName is { Length: > 0 } ? newName : item.Name;
            string target = options.Flatten || string.IsNullOrEmpty(item.RelativeFolder)
                ? name : Path.Combine(item.RelativeFolder, name);
            highlights.Insert(2, new(InterruptedJobTextMsg.SourceToTargetNameText(item.Name, PathValue.Local(target)),
                OverlayLineKind.SourceToTargetName));
        }
        return highlights;
    }

    private static LocalizedText FilesMatching(TransferOptions options) =>
        options.Filter is { } filter ? InterruptedJobTextMsg.FilesMatchingText(filter.Text) : InterruptedJobTextMsg.AllFilesMatchText;

    private static LocalizedText Start(QueueMode mode) =>
        mode == QueueMode.Queue ? InterruptedJobTextMsg.StartQueuedText : InterruptedJobTextMsg.StartNowText;

    /// <summary>The policy may come from a journal: a value that this version does not know asks about each conflict.</summary>
    private static ConflictPolicy Known(ConflictPolicy policy) => Enum.IsDefined(policy) ? policy : ConflictPolicy.Ask;

    public static IReadOnlyList<LocalizedText> ApprovalWarnings(JobKind kind, int availableSources,
        int recordedSources, TransferOptions options, bool newTransfer, int partialFiles,
        int unreviewedStaged, int differingCopies, bool reviewLimited)
    {
        var warnings = new List<LocalizedText>();
        if (newTransfer)
            warnings.Add(InterruptedJobTextMsg.WarnNewlyReviewedTransferText);
        if (availableSources < recordedSources)
            warnings.Add(InterruptedJobTextMsg.WarnUnavailableRootsText(recordedSources - availableSources));
        if (partialFiles > 0)
            warnings.Add(InterruptedJobTextMsg.WarnPartialFilesDeletedText(partialFiles));
        switch (options.Conflicts)
        {
            case ConflictPolicy.Skip:
                warnings.Add(InterruptedJobTextMsg.WarnSkippedFilesNotVerifiedText);
                break;
            case ConflictPolicy.Replace:
                warnings.Add(InterruptedJobTextMsg.WarnFilesReplacedText);
                break;
            case ConflictPolicy.ReplaceIfNewer:
                warnings.Add(InterruptedJobTextMsg.WarnFilesReplacedWhenNewerText);
                break;
            case ConflictPolicy.KeepBothRenameExisting:
                warnings.Add(InterruptedJobTextMsg.WarnExistingItemsRenamedText);
                break;
        }
        if (kind == JobKind.Move)
        {
            warnings.Add(InterruptedJobTextMsg.WarnMovedSourcesRemovedText);
            if (options.Conflicts == ConflictPolicy.Skip)
                warnings.Add(InterruptedJobTextMsg.WarnSkippedDestinationKeepsSourceText);
        }
        if (unreviewedStaged > 0)
            warnings.Add(InterruptedJobTextMsg.WarnStagedFilesUncheckedText(unreviewedStaged));
        if (differingCopies > 0)
            warnings.Add(InterruptedJobTextMsg.WarnCopiesDifferText(differingCopies));
        if (reviewLimited)
            warnings.Add(InterruptedJobTextMsg.WarnReviewLimitReachedText);
        return warnings;
    }

    /// <summary>
    /// What recovery leaves as it is, in paragraphs (empty when there is nothing to say): files that differ from
    /// their source in a way an interrupted copy does not explain are never deleted (release issue I19).
    /// </summary>
    public static LocalizedText CopyNotes(CopyReview review) => DialogText.Paragraphs(
        review.Differing.Count > 0 ? Fmt.Lines(InterruptedJobTextMsg.CopiedFilesDifferText(review.Differing.Count), Bullets(review.Differing)) : null,
        review.LimitReached ? InterruptedJobTextMsg.NotEveryFileCheckedText : null);
}
