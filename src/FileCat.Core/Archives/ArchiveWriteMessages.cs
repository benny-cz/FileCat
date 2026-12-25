using FileCat.Core.Jobs;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

/// <summary>
/// The plan's user-facing text for a controlled archive refusal (§11.7). "Not saved" and "no replacement was published"
/// are only said where the job had not yet reached publication; once saving may have begun, the text says what is known.
/// The technical message is kept as issue details.
/// </summary>
public static class ArchiveWriteMessages
{
    /// <summary>The entry of <see cref="Exception.Data"/> with what a refusal said itself, before it got its text for the person.</summary>
    [Technical]
    private const string OwnTextKey = "FileCat.ArchiveOwnText";

    /// <summary>The text for the person that a refusal was given. Null when there is only its own message.</summary>
    public static LocalizedText? Attached(Exception error) => error.Data.Contains(OwnTextKey) ? LocalizedText.Of(error) : null;

    /// <summary>What a refusal says itself: the details beside its text for the person.</summary>
    internal static LocalizedText OwnText(Exception error) => error.Data[OwnTextKey] as LocalizedText ?? ErrorText.ForPeople(error);

    /// <summary>Gives a refusal its text for the person.</summary>
    internal static TException Word<TException>(TException error, LocalizedText text) where TException : Exception
    {
        error.Data[OwnTextKey] = OwnText(error);
        return Fault.Attach(error, text);
    }

    /// <summary>A refusal of a change to a cabinet: its own words are the text for the person, and the log names that text's ID.</summary>
    internal static ArchiveWriteException RefuseCab(string id, LocalizedText text, ArchiveWriteReason reason)
    {
        var error = Word(new ArchiveWriteException(reason, text), text);
        error.Data[CabTexts.RefusalIdKey] = id;
        return error;
    }

    internal static void ExplainCabRefusal(ArchiveWriteException error, ArchiveWriteProfile profile,
        Func<Stream> openReadView, CancellationToken ct)
    {
        if (profile.Format != ArchiveWriteFormat.Cab ||
            error.Reason is not (ArchiveWriteReason.UnsupportedFeature or ArchiveWriteReason.InvalidArchive) ||
            Attached(error) is not null) return;
        try
        {
            var explanation = CabRules.ExplainRefusal(openReadView, error.Reason, ct);
            if (explanation is not { } issue) return;
            Word(error, issue.Text);
            error.Data[CabTexts.RefusalIdKey] = issue.Rule.ToString();
            // l10n: technical (words of the log line below)
            string place = issue.File >= 0 ? "file " + issue.File
                : issue.Folder >= 0 ? "folder " + issue.Folder
                : issue.Rule is CabRefusal.InvalidArchive or CabRefusal.UnusedBlockBytes ? "data" : "header";
            AppLog.Warn("CAB refusal: " + issue.Rule + " at " + place);
        }
        catch (Exception cause) when (cause is IOException or UnauthorizedAccessException)
        { /* A failed explanation cannot replace the worker's refusal. */ }
    }

    internal static void ReportSparseInputs(Job job, string archivePath) => job.AddIssue(new(IssueSeverity.Warning, archivePath,
        ArchivesMsg.SparseFilesStoredWithoutHolesText, StepOutcome.Committed)
        { TargetPath = archivePath, TargetIsLocal = true, CommittedEffect = ArchivesMsg.ArchiveSavedText });

    /// <summary>
    /// The summary of a job that adds nothing (plan §5.8.1): the skipped and the excluded counts, and whether an existing
    /// archive was kept or none was created; every original was kept.
    /// </summary>
    internal static LocalizedText NothingAdded(bool cabinet, bool existing, int skipped, int excluded)
    {
        var kind = cabinet ? ArchiveNoun.Cabinet : ArchiveNoun.Archive;
        var counts = new List<LocalizedText>(2);
        if (skipped != 0) counts.Add(ArchivesMsg.SkippedEntriesText(skipped));
        if (excluded != 0) counts.Add(ArchivesMsg.ExcludedSourceItemsText(excluded));
        return Fmt.Sentences(
            counts.Count == 0 ? ArchivesMsg.NothingAddedText : ArchivesMsg.NothingAddedBecauseText(Fmt.List(counts, ListKind.And)),
            existing ? ArchivesMsg.OriginalsKeptText(kind) : ArchivesMsg.NoArchiveCreatedText(kind));
    }

    public static LocalizedText ForUser(ArchiveWriteException error, ArchiveWriteFormat? format, ArchiveJobPhase? phase)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (phase == ArchiveJobPhase.FinishingSafely) return ArchivesMsg.FollowUpStepDidNotFinishText;
        if (phase == ArchiveJobPhase.Saving)
            return error.Reason == ArchiveWriteReason.PublicationUnavailable ? OwnText(error) : ArchivesMsg.AmbiguousText;
        // A full drive surfaces through whichever step was writing (the stage, a sidecar or the worker transport).
        if (IsOutOfSpace(error)) return OutOfSpace;
        if (IsDriveError(error)) return DriveError;
        return error.Reason switch
        {
            ArchiveWriteReason.SourceChanged or ArchiveWriteReason.InvalidArchive or ArchiveWriteReason.BudgetExceeded or
                ArchiveWriteReason.WorkerUnavailable or ArchiveWriteReason.ProtocolViolation or ArchiveWriteReason.VerificationFailed =>
                ArchivesMsg.ForUserText(error.Reason),
            ArchiveWriteReason.UnsupportedFeature => ArchivesMsg.UnsupportedMetadataText(Noun(format)),
            ArchiveWriteReason.NeedsReview => ArchivesMsg.AmbiguousText,
            _ => OwnText(error),
        };
    }

    /// <summary>A file with another hard link is not archived or updated: its other names would silently diverge.</summary>
    internal static ArchiveWriteException HardLinked(string path) =>
        Word(new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, ArchivesMsg.RetainedBindingRequiresSingleLinkText(PathValue.Local(path))),
            HardLinkedText(path));

    /// <summary>What the user is told about an archive with another hard link (also before any job, by a target probe).</summary>
    internal static LocalizedText HardLinkedText(string path) => ArchivesMsg.HardLinkedText(Path.GetFileName(path));

    /// <summary>
    /// Another object took a new archive's name between the review and the exclusive claim. The claim is a no-replace rename
    /// that the system refused, so nothing at that name changed and the new archive was never published; the transaction's
    /// own objects stay for its discard. Saving had begun, so the text states exactly that instead of the generic outcome.
    /// </summary>
    internal static ArchiveWriteException NameTaken(string leaf, Exception? inner = null)
    {
        var text = ArchivesMsg.NameTakenText(leaf);
        return Word(new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, text, inner!), text);
    }

    /// <summary>Marks a refusal raised before any object was created, so no artifact review or reconciliation applies.</summary>
    [Technical]
    internal const string NothingCreatedKey = "FileCat.ArchiveNothingCreated";

    /// <summary>
    /// Marks a failure during saving that the journal proves never published anything: the original is untouched, so the
    /// text is the one before saving, never "could not confirm which version".
    /// </summary>
    [Technical]
    internal const string NothingPublishedKey = "FileCat.ArchiveNothingPublished";

    /// <summary>
    /// The phase that decides the wording. A refusal at the publication boundary that durable facts prove never published
    /// anything (for example the space review just before the content snapshot, or a refused exchange) is worded as one
    /// before saving: the original is untouched, so "could not confirm which version" would be false.
    /// </summary>
    internal static ArchiveJobPhase? WordingPhase(ArchiveJobPhase? phase, Exception error) =>
        error.Data[NothingPublishedKey] is true ? null : phase;

    /// <summary>
    /// The destination folder refused FileCat's first private object (permissions, a read-only mount or medium). Raised only
    /// where that creation failed, so a denied source file is never reported as a denied destination.
    /// </summary>
    internal static ArchiveWriteException DestinationDenied(string folder, Exception? inner = null, bool readOnly = false)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (name.Length == 0) name = folder;
        // A read-only drive or medium (EROFS, a write-protected medium): its permissions are not what refused.
        var error = Word(
            new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, ArchivesMsg.DestinationFolderRefusedNewFileText(PathValue.Local(folder)), inner!),
            readOnly ? ArchivesMsg.DriveIsReadOnlyNowText(name) : ArchivesMsg.NotAllowedToCreateFilesText(name));
        error.Data[NothingCreatedKey] = true;
        return error;
    }

    internal static LocalizedText OutOfSpace => ArchivesMsg.OutOfSpaceText;

    /// <summary>
    /// For a raw IO failure that escaped as itself rather than as a typed refusal. Only a full drive or quota gets the
    /// plan's text, and only before saving began; anything else keeps its own message.
    /// </summary>
    internal static LocalizedText? ForUser(IOException error, ArchiveJobPhase? phase) =>
        phase is ArchiveJobPhase.Saving or ArchiveJobPhase.FinishingSafely ? null
            : IsOutOfSpace(error) ? OutOfSpace
            // A drive error under a step's own wrapper, such as a stage folder whose creation could not be made durable.
            : IsDriveError(error) ? DriveError : null;

    /// <summary>
    /// True when the exception or one of its causes carries the operating system's out-of-space or quota error:
    /// ENOSPC/EDQUOT (raw errno in <see cref="Exception.HResult"/> on Unix) or ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL and
    /// ERROR_DISK_QUOTA_EXCEEDED on Windows.
    /// </summary>
    internal static bool IsOutOfSpace(Exception? error)
    {
        for (int depth = 0; error is not null && depth < 8; depth++)
        {
            if (error is IOException io && IsOutOfSpaceCode(io.HResult)) return true;
            if (error is AggregateException aggregate && aggregate.InnerExceptions.Any(IsOutOfSpace)) return true;
            error = error.InnerException;
        }
        return false;
    }

    private static bool IsOutOfSpaceCode(int code) => OperatingSystem.IsWindows()
        ? code is unchecked((int)0x80070070) or unchecked((int)0x80070027) or unchecked((int)0x8007050F)
        : code == 28 /* ENOSPC */ || code == (OperatingSystem.IsMacOS() ? 69 : 122) /* EDQUOT */;

    /// <summary>AT08: the drive itself failed (a write or flush returned an I/O error) before the archive was saved.</summary>
    internal static LocalizedText DriveError => ArchivesMsg.DriveErrorText;

    /// <summary>The same once saving may have begun: what is at the archive path is not known to be complete.</summary>
    internal static LocalizedText DriveErrorDuringSave => ArchivesMsg.DriveErrorDuringSaveText;

    /// <summary>
    /// True when the exception or one of its causes carries a Unix device error, EIO (raw errno in
    /// <see cref="Exception.HResult"/>, as .NET and FileCat's native layer keep it). A read-only file system (EROFS) is not
    /// one: a medium mounted read-only gives it too, and the destination refusal words it.
    /// </summary>
    internal static bool IsDriveError(Exception? error)
    {
        if (OperatingSystem.IsWindows()) return false;
        for (int depth = 0; error is not null && depth < 8; depth++)
        {
            if (error is IOException { HResult: 5 /* EIO */ }) return true;
            if (error is AggregateException aggregate && aggregate.InnerExceptions.Any(IsDriveError)) return true;
            error = error.InnerException;
        }
        return false;
    }

    private static ArchiveNoun Noun(ArchiveWriteFormat? format) => format switch
    {
        ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.TarZstd => ArchiveNoun.Tar,
        ArchiveWriteFormat.SevenZip => ArchiveNoun.SevenZip,
        ArchiveWriteFormat.Rar5 => ArchiveNoun.Rar,
        ArchiveWriteFormat.Zip => ArchiveNoun.Zip,
        ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd => ArchiveNoun.CompressedFile,
        ArchiveWriteFormat.Cab => ArchiveNoun.Cabinet, // CAB-D-23
        null => ArchiveNoun.Archive,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
