using FileCat.Core.Localization;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.WindowsHost;

internal static class Program
{
    // The Shell's file operations (the Recycle Bin) are COM objects that expect a single-threaded apartment.
    [STAThread]
    private static int Main(string[] args)
    {
        // A worker must verify its restricted token and job before launch admission, profile writes or Terminal.Gui.
        if (args.Length > 0 && WindowsArchiveWorkerEntry.IsArgument(args[0]))
        {
            Loc.Start(null, StartKind.Worker);
            return WindowsArchiveWorkerEntry.Run(args);
        }
        // The paired WinExe apphost is only a confined worker entry. Never start the interactive shell under it.
        if (string.Equals(Path.GetFileName(Environment.ProcessPath), "filecat-archive-worker.exe", StringComparison.OrdinalIgnoreCase))
            return 64;
        return TerminalEntry.RunPairedWindows(args, new WindowsTerminalServices(
        WindowsLegacyProcessCensus.LegacyFileCatRunning,
        () => new WindowsFileOperations(),
        () => new WindowsFileSystemProvider
        {
            // As the desktop does: the native tag-bearing listing where the process runs natively (not emulated).
            UseNativeEnumeration = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture,
        },
        path => new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path),
        WindowsArchiveJobs.Create,
        WindowsEditSessions.Create));
    }
}
