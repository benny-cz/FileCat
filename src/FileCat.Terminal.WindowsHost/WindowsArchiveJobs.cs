using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using FileCat.Platform.Windows.Archives;

namespace FileCat.Terminal.WindowsHost;

/// <summary>Desktop's qualified Windows routes, supplied to the console after launch admission.</summary>
internal static class WindowsArchiveJobs
{
    internal static JobManager Create(IFileSystemOperations files, ProviderRegistry providers, string journals,
        AccountMutationCoordinator mutationOwner)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(mutationOwner);
        ArgumentException.ThrowIfNullOrEmpty(journals);
        string? host = Environment.ProcessPath;
        string? executable = host is null ? null : Path.Combine(Path.GetDirectoryName(host)!, "filecat-archive-worker.exe");
        // The console entry and the confined worker share FileCat.dll, but the worker uses a windowless apphost.
        // Probe the image before offering a writer; a missing or console image must not reach staging.
        string? workerHostProblem = executable is null ? null : WindowsConsoleArchiveGuard.Problem(executable);
        var backends = executable is null ? null : ArchiveWriteRoutes.Compose(ArchiveWriteRoutes.Qualified,
            ArchiveHostRouteFacts.RuntimeIdentifier(),
            format => WindowsArchiveJobBackend.Create(format, executable, workerHostProblem: workerHostProblem),
            ArchiveHostRouteFacts.FileSystemOf, WindowsArchiveJobBackend.TargetProblem);
        return new JobManager(files, providers, journals, backends ?? ArchiveJobBackends.Empty,
            new NoStorageTransforms(),
            createPermissionJournal: (leaf, ct) =>
                WindowsAnalysisPrivateDirectory.CreatePermissionJournal(journals, leaf, ct),
            mutationCoordinator: mutationOwner);
    }
}
