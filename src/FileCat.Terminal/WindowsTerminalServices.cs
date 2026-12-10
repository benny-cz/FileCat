using FileCat.Core.Analysis;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// What a Windows terminal host supplies from the Windows platform adapters: the paired-deployment process census, the
/// file operations that bind identities, the local listing and disk usage backends, and the same qualified archive and
/// edit-storage compositions as desktop.
/// </summary>
public sealed class WindowsTerminalServices(
    Func<WindowsLaunchGuard, Action<int, string, string>?, bool?> census,
    Func<IFileSystemOperations> fileOperations,
    Func<LocalFileSystemProvider> localProvider,
    Func<string, IAnalysisBackend> analysisBackend,
    Func<IFileSystemOperations, ProviderRegistry, string, AccountMutationCoordinator, JobManager> archiveJobs,
    Func<string, string, IFileSystemOperations, EditSessionStore> editSessions)
{
    internal Func<WindowsLaunchGuard, Action<int, string, string>?, bool?> Census { get; } = census;
    internal Func<IFileSystemOperations> FileOperations { get; } = fileOperations;
    internal Func<LocalFileSystemProvider> LocalProvider { get; } = localProvider;
    internal Func<string, IAnalysisBackend> AnalysisBackend { get; } = analysisBackend;
    internal Func<IFileSystemOperations, ProviderRegistry, string, AccountMutationCoordinator, JobManager> ArchiveJobs { get; } = archiveJobs;
    internal Func<string, string, IFileSystemOperations, EditSessionStore> EditSessions { get; } = editSessions;
}
