using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

internal static class LinuxCopyReplacementCrash
{
    internal static int Run(string root, string boundary)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(root) ||
            !Path.GetFileName(root).StartsWith("filecat-replace-crash-", StringComparison.Ordinal) ||
            boundary is not ("before-retire" or "after-retire" or "after-publish")) return 64;
        string source = Path.Join(root, "source.bin");
        string destination = Path.Join(root, "destination");
        string target = Path.Join(destination, "source.bin");
        var files = new PortableFileOperations();
        var destinationReview = DestinationPathReview.Capture(destination, files, () => { });
        var targetReview = FileTreeReview.Capture(target, files, new LocalFileSystemProvider(),
            itemLimit: 1, allowLinks: true, bindByIdentity: true) ?? throw new IOException("The target review failed.");
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(destination),
        };
        using var journal = JobJournal.Create(Path.Join(root, "journals"),
            new Job(request, LocalizedText.Rendered("Crash boundary replacement"), "device", [source], [target]));
        using var copy = new LinuxCopyArtifact(journal, source, target,
            Path.Join(destination, ".filecat-held-stage"), destinationReview, anonymous: true);
        using (var created = copy.Create())
        {
            RandomAccess.Write(created, "A\0a"u8, 0);
            RandomAccess.FlushToDisk(created);
            copy.Record(created);
        }
        int step = journal.Intent("replace", source, target);
        copy.PublishReplace(target, targetReview, step, CancellationToken.None,
            beforeRetireForTest: boundary == "before-retire" ? Die : null,
            afterRetireForTest: boundary == "after-retire" ? Die : null,
            afterPublishForTest: boundary == "after-publish" ? Die : null);
        return 65; // Each selected boundary must terminate this process before it returns.

        static void Die()
        {
            Process.GetCurrentProcess().Kill();
            Thread.Sleep(Timeout.Infinite);
        }
    }
}
