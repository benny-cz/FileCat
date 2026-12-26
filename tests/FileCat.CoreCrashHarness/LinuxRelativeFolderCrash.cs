using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

internal static class LinuxRelativeFolderCrash
{
    internal static int Run(string root)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(root) ||
            !Path.GetFileName(root).StartsWith("filecat-relative-folder-crash-", StringComparison.Ordinal)) return 64;
        string source = Path.Join(root, "source", "one", "deep", "a.bin");
        string destination = Path.Join(root, "destination");
        string existing = Path.Join(destination, "one");
        string created = Path.Join(existing, "deep");
        var files = new PortableFileOperations();
        var reviewedDestination = DestinationPathReview.Capture(destination, files, () => { });
        var reviewedExisting = DestinationPathReview.Capture(existing, files, () => { });
        var item = new ItemRef(Location.FileSystem(Path.GetDirectoryName(source)!), Path.GetFileName(source),
            EntryKind.File, new FileInfo(source).Length, File.GetLastWriteTimeUtc(source).Ticks)
        { RelativeFolder = "one/deep" };
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [item],
            Destination = Location.FileSystem(destination),
            ExpectedDestinationPath = reviewedDestination,
            ExpectedDestinationChildren = new Dictionary<string, DestinationPathReview> { [existing] = reviewedExisting },
        };
        using var journal = JobJournal.Create(Path.Join(root, "journals"),
            new Job(request, LocalizedText.Rendered("Crash after relative folder receipt"), "device", [source], [Path.Join(created, "a.bin")]));
        var known = new Dictionary<string, FileIdentity>(PathUtil.SafetyComparer);
        LinuxCopyArtifact.BindExistingDirectory(reviewedDestination, existing, known, reviewedExisting.Identity);
        LinuxCopyArtifact.CreateCopyDirectory(reviewedDestination, journal, created, known);
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
        return 65;
    }
}
