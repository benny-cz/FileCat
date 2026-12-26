using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>Why the removal of an old edit folder keeps it, in the words that Windows shares with the other systems.</summary>
internal static class LegacyEditRemovalText
{
    internal static LocalizedText RootReplaced => EditMsg.OldEditRootReplacedText;
    internal static LocalizedText AnotherFolderHasName => EditMsg.AnotherFolderHasOldEditNameText;
    internal static LocalizedText WorkingFolderReplaced => EditMsg.RemovalReplacedText(RemovalKind.OldWorkingFolder, "");
    internal static LocalizedText WorkingFolderHoldsOtherFiles => EditMsg.OldWorkingFolderHoldsOtherFilesText;
    internal static LocalizedText FolderHoldsOtherFiles => EditMsg.OldEditFolderHoldsOtherFilesText;

    internal static LocalizedText WorkingCopyDiffers(OldFileChange change) => EditMsg.OldWorkingCopyDiffersText(change);
    internal static LocalizedText RecordDiffers(OldFileChange change) => EditMsg.OldEditRecordDiffersText(change);

    /// <param name="why">A whole sentence, with its period.</param>
    internal static LocalizedText Kept(string folder, LocalizedText why) => EditMsg.OldEditFolderKeptAtText(PathValue.Local(folder), why);
}
