using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>Paths and one mutation authority for a foreground terminal session.</summary>
internal interface ITerminalSessionPaths : IDisposable
{
    string Left { get; }
    string Right { get; }
    string Journals { get; }
    LinuxHeldJournalDirectory? HeldJournals { get; }
    string Scratch { get; }
    string ListingScratch { get; }
    string HexRecoveryDirectory { get; }
    AccountMutationCoordinator MutationOwner { get; }
    /// <summary>Session-only elevated inspection admits only the closed read-only key set.</summary>
    bool ElevatedReadOnly => false;
    /// <summary>Why a path cannot be opened, in words without the path (callers show and throw it), or null.</summary>
    LocalizedText? Refusal(string path);

    /// <summary>
    /// The refusal for a message on the screen (review round 3, L12 and pages #10): it may name the folder that is the link,
    /// or the one that cannot be read.
    /// </summary>
    LocalizedText? RefusalShown(string path) => Refusal(path);
    void CompleteStartup();

    /// <summary>A one-line notice for the first panel frame, or null.</summary>
    LocalizedText? StartupNotice => null;

    /// <summary>The terminal-only key override file, or null for the default keys.</summary>
    string? KeyOverridesPath => null;

    /// <summary>The folder of the settings that both front ends share, or null for a session that reads none.</summary>
    string? SettingsDirectory => Path.GetDirectoryName(KeyOverridesPath);

    /// <summary>Shared, account-owned persistent reference sets; null disables this feature.</summary>
    string? WorkingSetsFile => null;

    /// <summary>The prompts' history file (M-36), or null to keep the history in memory.</summary>
    string? PromptHistoryPath => null;

    /// <summary>The file operations the session's jobs use, or null for the Unix operations.</summary>
    IFileSystemOperations? FileOperations => null;

    /// <summary>The local listing provider, or null for the portable one.</summary>
    LocalFileSystemProvider? LocalProvider => null;

    /// <summary>Private scale fixtures can lower these; installed sessions use the normal shared budgets.</summary>
    long? ListingMemoryBudgetBytes => null;
    long? ListingIndexBudgetBytes => null;

    /// <summary>Opens a folder for disk usage analysis, or null for the Unix analysis backend.</summary>
    Func<string, IAnalysisBackend>? AnalysisBackend => null;

    /// <summary>
    /// Linux live-device recovery (terminal gate 1): enters the installed machine guard's exclusive scan, which also repeats
    /// the paired legacy census. A hold while no other FileCat window or terminal session runs or can start; null with the
    /// reason otherwise. The property is null where this session has no installed launch guard (fixtures, other
    /// systems): live devices are refused there.
    /// </summary>
    DeviceScanAdmission? EnterDeviceScan => null;

    /// <summary>Every folder this session writes to while it runs, named as a live-device scan's refusal names them.</summary>
    IReadOnlyList<(LocalizedText What, string Folder)> WriteFolders =>
    [
        (TerminalMsg.WriteFolderJournalsText, Journals), (TerminalMsg.WriteFolderSessionScratchText, Scratch),
        (TerminalMsg.WriteFolderListingScratchText, ListingScratch), (TerminalMsg.WriteFolderHexRecoveryText, HexRecoveryDirectory),
        (TerminalMsg.WriteFolderRuntimeTemporaryFilesText, Path.GetTempPath()),
    ];
}

/// <summary>One hold on the machine-wide exclusive scan, or null with the reason it cannot be had now.</summary>
internal delegate IDisposable? DeviceScanAdmission(out LocalizedText? refusal);
