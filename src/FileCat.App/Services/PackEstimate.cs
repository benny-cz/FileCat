using System.Diagnostics;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal sealed record PackEstimateResult(long Files, long Bytes, long LargestFile,
    string LargestFileName, bool Partial, LocalizedText Text);

/// <summary>Bounded count of what a pack would read, and an upper bound of the extra space it needs (plan §11.2 step 6).</summary>
internal static class PackEstimate
{
    internal const long MaximumEntries = 1_000_000;
    internal static readonly TimeSpan MaximumTime = TimeSpan.FromSeconds(10);
    // The job's own bound adds evidence and this margin to the stage; the stage is at most about the input size.
    private const long Margin = 64L << 20;

    internal static PackEstimateResult Measure(IReadOnlyList<(string Path, bool Folder)> items, string destination, CancellationToken ct)
    {
        long files = 0, bytes = 0, largest = 0;
        string largestName = "";
        bool partial = false; var watch = Stopwatch.StartNew();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var (path, folder) in items)
        {
            if (!folder) { ct.ThrowIfCancellationRequested(); var info = new FileInfo(path); if (info.Exists) Count(info, info.Name); continue; }
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                Count(file, Path.GetRelativePath(path, file.FullName));
                if (files >= MaximumEntries || watch.Elapsed > MaximumTime) { partial = true; break; }
            }
            if (partial) break;
        }
        var counted = partial ? ServicesMsg.AtLeastFilesToPackText(files, bytes) : ServicesMsg.FilesToPackText(files, bytes);
        long needed = bytes > long.MaxValue - Margin ? long.MaxValue : bytes + Margin;
        var capacity = FileSystemCapacity.Query(destination);
        var space = capacity is null ? ServicesMsg.SavingNeedsSpaceNotCheckedText(needed)
            : capacity.AvailableBytes < needed ? ServicesMsg.SavingNeedsSpaceMayNotBeEnoughText(needed, capacity.AvailableBytes)
            : ServicesMsg.SavingNeedsSpaceAvailableText(needed, capacity.AvailableBytes);
        return new(files, bytes, largest, largestName, partial, Fmt.Sentences(counted, space));

        void Count(FileInfo file, string name)
        {
            files++;
            bytes = file.Length > long.MaxValue - bytes ? long.MaxValue : bytes + file.Length;
            if (files == 1 || file.Length > largest) { largest = file.Length; largestName = name; }
        }
    }
}
