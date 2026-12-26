using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>The orders of a panel's rows that a key or a command chooses.</summary>
internal enum PanelOrder
{
    /// <summary>The order in which the provider lists its items.</summary>
    Provider,
    NameUp,
    NameDown,
    ExtensionUp,
    ExtensionDown,
    OldestFirst,
    NewestFirst,
    SmallestFirst,
    LargestFirst,
}

/// <summary>One of the two panels, for the texts that name it.</summary>
internal enum PanelSide { Left, Right }

/// <summary>The jobs that can start at once or wait in the queue, as the question before them names them.</summary>
internal enum AskedJob { Copy, Move, Rename, Duplicate, ServerTransfer, DeviceUpload, ArchiveChange }

/// <summary>The other reviewed changes of files, as the question before them names them.</summary>
internal enum AskedFileChange
{
    Synchronization, Undo, Extraction, Archive, Names, Links, ArchiveFolder, ArchiveEdit, ArchiveCleanup, CopyArtifact, Bytes, EditedCopy,
    RollBack, FinishSave, Report,
}

/// <summary>The reviewed changes on a server, on a device, of permissions and in the Registry, as the question before them names them.</summary>
internal enum AskedSystemChange
{
    ServerChange, ServerEdit, DeviceFolder, DeviceName, AccessRule, Mode, RegistryKey, RegistryValue, RegistryValueData, RegistryName, RegistryCopy,
}

/// <summary>Whether everything was counted, or counting ended at its limit.</summary>
internal enum CountingEnd { Complete, StoppedEarly }

/// <summary>What a step of an Undo does.</summary>
internal enum UndoStepWord { MoveBack, RenameBack, RemoveEmptyFolder, RemoveCreatedFile, RemoveCreatedLink, ChangeRegistry, Other }

/// <summary>What a step of an Undo does to a value in the Registry, and whether the value has a name.</summary>
internal enum RegistryValueStep { CreateNamed, CreateDefault, SetNamed, SetDefault, DeleteNamed, DeleteDefault }

/// <summary>What a step of an Undo does to a key in the Registry.</summary>
internal enum RegistryKeyStep { Create, Delete }

/// <summary>Whether a value in the Registry and the one that it becomes have names, or are the default values of their keys.</summary>
internal enum RegistryValueNames { NamedToNamed, NamedToDefault, DefaultToNamed, DefaultToDefault }

/// <summary>The part of the Registry that a key belongs to where Windows keeps two.</summary>
internal enum RegistryBits { Bits32, Bits64 }

/// <summary>What is done with a Registry value, for the text that says it is too large for that.</summary>
internal enum RegistryValueWork { Copy, Review, Edit, Rename }

/// <summary>What a synchronization does with items that differ, and with those that only the target has.</summary>
internal enum SyncPlanMode { Update, Mirror, MirrorPermanent, UpdateNoReplacements, MirrorNoReplacements, MirrorPermanentNoReplacements }

/// <summary>What a synchronization does with one item.</summary>
internal enum SyncRowAction { Copy, Update, Replace, Remove, DeletePermanently, Keep }

/// <summary>How many folders are among the items that a sentence counts.</summary>
internal enum FoldersAmong { None, One, Many }

/// <summary>How a symbolic link names its target.</summary>
internal enum LinkTargetWay { Relative, Absolute }

/// <summary>The page that Esc goes back to from the list of working sets: the panels, or a search's results.</summary>
internal enum SetsReturnTo { Panels, Results }

/// <summary>How the checksums of a list of files ended.</summary>
internal enum HashingEnd { Done, Stopped }

/// <summary>What an addition to an archive does with the files that it reads.</summary>
internal enum ArchiveAddition
{
    Add,

    /// <summary>The local originals go once the archive holds them.</summary>
    Move,

    /// <summary>A compressed stream, such as a .gz file, holds one file, and that file gets new contents.</summary>
    ReplacePayload,
}

/// <summary>How the comparison of two files shows them.</summary>
internal enum DiffView { Hex, Text }

/// <summary>What the comparison of two files steps through: runs of differing bytes, or hunks of differing lines.</summary>
internal enum DiffPart { Run, Hunk }

/// <summary>What F5 copies into a local folder. One review serves all four.</summary>
internal enum CopyOut
{
    /// <summary>Deleted items of a disk or of its image.</summary>
    Recover,

    /// <summary>Files of a phone or a camera.</summary>
    Device,

    /// <summary>The originals of a working set, local files among them.</summary>
    WorkingSet,

    /// <summary>Members of an archive.</summary>
    Extract,
}

/// <summary>Whether folders, whose contents go with them, are among the marked items.</summary>
internal enum RootsAre { Files, WithFolders }

/// <summary>What a recovery's review says one of its items is: the volume and its file system, where they are known.</summary>
internal enum RecoveredRoot { File, FileInVolume, FileInNamedVolume, Folder, FolderInVolume, FolderInNamedVolume }

/// <summary>What the review of a copy says one of its items is.</summary>
internal enum ReviewedRoot { DeviceFile, DeviceFolder, LocalFile, ArchiveFolder, ArchiveMember }

/// <summary>Whether a copy or a move takes the marked items that the panel's filter hides.</summary>
internal enum HiddenMarks { LeftOut, Included }

/// <summary>The folders that the items of a result set get at the destination.</summary>
internal enum ResultFolders
{
    /// <summary>One folder for all of them, as every move does it.</summary>
    FlatNames,

    /// <summary>One folder for all of them, by the person's choice.</summary>
    FlatFolders,

    /// <summary>The folders in which they were found.</summary>
    RelativeFolders,
}

/// <summary>How much of an item in a list of deleted items can come back, for the word beside its name.</summary>
internal enum DeletedItemState
{
    /// <summary>A deleted folder has no content of its own: its items carry their states.</summary>
    DeletedFolder,
    NotDeleted,

    /// <summary>Bytes were not found where FAT's guess of one run looked; they can be intact elsewhere.</summary>
    Incomplete,
    Recoverable,
    Uncertain,
    PartlyLost,
    Overwritten,
    NameOnly,
}

/// <summary>What the read-only viewer shows, for the sentences that name it.</summary>
internal enum ViewerSubject { HeldFile, ArchiveMember, DeviceFile, RecoveredContent, RemoteFile }

/// <summary>What Copy path, Copy name and Copy hash put on the system clipboard.</summary>
internal enum CopiedText { Name, Path, Hash }

/// <summary>A page that holds work, so that FileCat does not leave it.</summary>
internal enum OpenPage
{
    DecisionWithWord,
    ReviewWithWord,
    CleanupConfirmation,
    HexRecovery,
    HexEditor,
    WorkingSets,
    BulkRename,
    DiskUsage,
    LiveDiskScan,
    ArchiveReview,
    ServerFileEdit,
    ServerReview,
    Find,
    Checksums,
    LinkReview,
    ExtractReview,
    ArchiveRecoveryReview,
    AclPage,
    PermissionsPage,
    RegistryEvidencePage,
    OtherReview,
}

/// <summary>A page that opened above the one whose key waited for its folder.</summary>
internal enum CoveringPage { Help, Quit, Operations, ActionsMenu, Hotlist, ThemePicker, Language, KeyCapture, FullNames, ServerQuestion, Other }

/// <summary>What a person types to confirm what cannot be undone: each is a word of the catalog (<c>Session.TypedWord…</c>).</summary>
internal enum TypedWord
{
    Delete,
    Replace,
    Discard,
    Rebase,
    Finish,
    Rollback,

    /// <summary>A connection without encryption. The word is the same in every language.</summary>
    Plain,
    Move,
    MoveAndReplace,
    Create,
    Overwrite,
    Trust,

    /// <summary>A server's identity that is not the one of earlier connections. The word is the same in every language.</summary>
    Change,
}

/// <summary>
/// One rule for destructive confirmations (M-44): an action that deletes, overwrites or replaces data without a
/// recoverable copy needs the verb shown typed, compared ordinally and without regard to case, then Enter. Every review in
/// scope says it in the same words: <see cref="TypedWord.Delete"/> for permanent deletes (local, server, device, archive
/// member, Registry, copy cleanup, an archive recovery's retained previous version), <see cref="TypedWord.Replace"/> for a
/// Windows replace that deletes the old file, Move, Replace, Rebase or Discard for archive rewrites, Finish or Rollback for a
/// hex-save journal, and Overwrite, Create or Discard for a server file's edit. A held or repeating key cannot type a word,
/// so none of these proceeds on a bare letter.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>Whether <paramref name="typed"/> is exactly the word of the interface's language or the English one, in any case.</summary>
    internal static bool Typed(string typed, TypedWord word) => TypedWords.Matches(typed, WordText(word));

    /// <summary>The word in the language of the interface, as the field's label and the key rows name it.</summary>
    internal static LocalizedText WordText(TypedWord word) => word switch
    {
        TypedWord.Delete => SessionMsg.TypedWordDeleteText,
        TypedWord.Replace => SessionMsg.TypedWordReplaceText,
        TypedWord.Discard => SessionMsg.TypedWordDiscardText,
        TypedWord.Rebase => SessionMsg.TypedWordRebaseText,
        TypedWord.Finish => SessionMsg.TypedWordFinishText,
        TypedWord.Rollback => SessionMsg.TypedWordRollbackText,
        TypedWord.Plain => SessionMsg.TypedWordPlainText,
        TypedWord.Move => SessionMsg.TypedWordMoveText,
        TypedWord.MoveAndReplace => SessionMsg.TypedWordMoveAndReplaceText,
        TypedWord.Create => SessionMsg.TypedWordCreateText,
        TypedWord.Overwrite => SessionMsg.TypedWordOverwriteText,
        TypedWord.Trust => SessionMsg.TypedWordTrustText,
        TypedWord.Change => SessionMsg.TypedWordChangeText,
        _ => throw new ArgumentOutOfRangeException(nameof(word)),
    };

    /// <summary>The word as a rule or a refusal names it: with the English one beside it where the language has its own.</summary>
    internal static LocalizedText WordToType(TypedWord word) =>
        WordText(word) is var text && TypedWords.IsTranslated(text) ? SessionMsg.TypedWordOrText(text, text.ToEnglish()) : text;

    /// <summary>The field's label, the same on every review: "Type delete".</summary>
    private static LocalizedText TypeWordLabel(TypedWord word) => SessionMsg.TypeWordLabelText(WordText(word));

    /// <summary>The rule shown on every review in scope.</summary>
    private static LocalizedText TypeWordRule(TypedWord word) => SessionMsg.TypeWordRuleText(WordToType(word));

    /// <summary>What Enter says on a hex-save journal's page while the word of the chosen outcome is not typed.</summary>
    private static LocalizedText HexWordRefusal(TypedWord word) => word == TypedWord.Rollback
        ? SessionMsg.TypeWordThenPressEnterToRollText(WordToType(word)) : SessionMsg.TypeWordThenPressEnterToFinishText(WordToType(word));

    /// <summary>Which hex-save outcome the typed text asks for: finish (false), roll back (true), or neither (null).</summary>
    private static bool? TypedHexOutcome(string typed) =>
        Typed(typed, TypedWord.Finish) ? false : Typed(typed, TypedWord.Rollback) ? true : null;
}

/// <summary>What a server asks for before FileCat is connected to it.</summary>
internal enum ServerQuestion { NewHostKey, ChangedHostKey, Certificate, UnencryptedFtp, KeyPassphrase, Password, SignIn }

/// <summary>How far FileCat has counted what is in a folder of a server.</summary>
internal enum FolderCount { Whole, AtLeast, NotCounted, NotWhollyRead, Counting }

/// <summary>What a scan for deleted files reads: a disk, or one that Linux puts together from others.</summary>
internal enum ScannedDisk { Disk, MappedSource }

/// <summary>What the page with the evidence of a scanned disk is about.</summary>
internal enum EvidenceItem { Volume, Folder, File, DeletedItem }

/// <summary>What stands in brackets behind a deleted item's name in a panel, where not all is well with it.</summary>
internal enum RecoveredTag
{
    UnknownFileSystem, Incomplete, IncompleteNameUncertain, PartlyLost, PartlyLostNameUncertain, Uncertain, UncertainNameUncertain,
    NameUncertain, Overwritten, NameOnly, NotDeleted,
}

/// <summary>What a review of a recovery says about one of the items, among other facts.</summary>
internal enum RecoveredState { NotDeleted, Uncertain, Incomplete, PartlyLost, NameUncertain }

/// <summary>Bytes of a deleted file that do not come back: other data took them, or FileCat did not find them.</summary>
internal enum BytesGone { Lost, NotFound }

/// <summary>Why bytes of a deleted file do not come back.</summary>
internal enum LostBytesCause { NotFoundInUseAndPastEnd, NotFoundInUse, NotFoundPastEnd, InUseOrUnreadable, InUse, Unreadable }

/// <summary>The order of the rows in the table of disk usage.</summary>
internal enum UsageOrder
{
    NameAscending, NameDescending, FilesAscending, FilesDescending, TimeAscending, TimeDescending, SizeAscending, SizeDescending,
}

/// <summary>Why an analysis of disk usage does not count an item, where no failure to read a folder says it.</summary>
internal enum LeftOutItem { NotListed, LinkNotFollowed, SpecialNotEntered, OtherFileSystem, CloudFolder, Changed, DeviceSilent, TooDeep }

/// <summary>The type of the files in a group of the table of disk usage; none where the analysis did not look at it.</summary>
internal enum FileFamily { None, Text, Code, Image, Audio, Video, Archive, Executable, Document, Other, Unknown }

/// <summary>What a page of access rules is about.</summary>
internal enum RuledItem { File, Folder }

/// <summary>Why the page that removes an access rule on Windows keeps one of them.</summary>
internal enum KeptRule { NotInterpreted, Inherited, Deny, ReachesChildren }

/// <summary>The two lists of access rules that a folder has on Linux: for itself, and for what will be created in it.</summary>
internal enum AclList { Access, Default }

/// <summary>The bits that let a program run with the rights of its owner or group, where a change of permissions takes them away.</summary>
internal enum ClearedIdBits { User, Group, Both }

/// <summary>A right in an access rule on macOS.</summary>
internal enum MacRight
{
    List, Read, AddFile, Write, Search, Execute, Delete, AddFolder, Append, DeleteChild, ReadAttributes, WriteAttributes,
    ReadExtendedAttributes, WriteExtendedAttributes, ReadSecurity, WriteSecurity, ChangeOwner, Synchronize,
}

/// <summary>A job that changes the permissions of one item.</summary>
internal enum AccessChange { NtfsRule, NtfsRemoval, AccessRule, AccessRemoval, DefaultRule, DefaultRemoval, Mode }

/// <summary>How long ago the files in a group of the table of disk usage were changed last.</summary>
internal enum FileAge { Unknown, Today, ThisWeek, ThisMonth, ThisYear, OneToThreeYears, Older }
