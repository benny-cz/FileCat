using System.Diagnostics;
using System.Globalization;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

/// <summary>M-13: the live scan's progress, read in the summary line.</summary>
public sealed partial class DiskSpaceViewModel
{
    private readonly Stopwatch _scanClock = new();
    private bool _scanStarted;
    private int _scanPaths;
    private long _scanFiles, _scanFolders;
    private ulong _scanBytes;
    private int _scanPercent = -1;

    private void StartScanProgress()
    {
        _scanStarted = true; _scanPaths = 0; _scanFiles = 0; _scanFolders = 0; _scanBytes = 0; _scanPercent = -1; _scanClock.Restart();
    }

    private void TrackScanProgress(AnalysisProgress progress)
    {
        if (!_scanStarted) return;
        _scanPaths = progress.ObservedPaths; _scanBytes = Math.Max(_scanBytes, progress.ObservedBytes);
        _scanFiles = Math.Max(_scanFiles, progress.ObservedFiles); _scanFolders = Math.Max(_scanFolders, progress.ObservedFolders);
        // The clock counts the time the scan was reading: it holds while paused and stops when the scan ends.
        if (progress.Phase is AnalysisPhase.Scanning or AnalysisPhase.Refreshing) _scanClock.Start(); else _scanClock.Stop();
    }

    /// <summary>
    /// The live scan's progress: files, bytes and elapsed time, with a percentage only when the total is known (every
    /// location is a whole volume whose used space was sampled). The percentage never decreases, stays at most 99% while
    /// the scan runs (hard links, compression and sparse files can make the bytes read exceed the used space), and is
    /// 100% once the scan has finished. L-01: its one count is files, as in the summary's reading; Detail splits the
    /// paths read into files, folders and other entries. Null when this tab shows no live scan of its own.
    /// </summary>
    internal (string Text, int? Percent, string Detail)? ScanProgress
    {
        get
        {
            if (!_scanStarted || _disposed || IsRescanning) return null;
            bool finished = Phase == AnalysisPhase.Finished;
            int? percent = null;
            if (UsedSpace() is { } used && used > 0)
            {
                int reading = finished ? 100 : (int)UInt128.Min(99, (UInt128)_scanBytes * 100 / used);
                _scanPercent = Math.Max(_scanPercent, reading); percent = _scanPercent;
            }
            string files = Count(_scanFiles, "file"), elapsed = Elapsed(_scanClock.Elapsed);
            string text = (percent is { } shown ? shown.ToString(CultureInfo.CurrentCulture) + "% · " : "") +
                files + " · " + Bytes(_scanBytes) + " · " + elapsed;
            long others = Math.Max(0, _scanPaths - _scanFiles - _scanFolders);
            string detail = (Running ? "Read so far: " : "Read: ") + files + ", " + Count(_scanFolders, "folder") +
                (others == 0 ? "" : " and " + Count(others, "other entry", "other entries")) + " (" + Count(_scanPaths, "path") + "), " +
                Bytes(_scanBytes) + " allocated, in " + elapsed + "." + (percent is null ? "" : $" {percent}% of the used space of the scanned volumes.");
            return (text, percent, detail);
        }
    }

    /// <summary>Stands in for the capacity samples of a whole-volume scan, which a test cannot run.</summary>
    internal Func<System.Collections.Immutable.ImmutableDictionary<string, AnalysisVolumeCapacity>>? CapacitiesForTests { get; set; }

    /// <summary>The used space of the scanned volumes, when every location is a whole volume with its own capacity sample.</summary>
    private UInt128? UsedSpace()
    {
        var roots = Tree?.Snapshot.Roots ?? [];
        if (roots.IsDefaultOrEmpty) return null;
        var capacities = CapacitiesForTests?.Invoke() ?? VolumeCapacities; UInt128 used = 0;
        foreach (var root in roots)
        {
            if (!capacities.TryGetValue(root.Id, out var sample) || !sample.WholeVolumeVerified || sample.MayShareCapacity) return null;
            used += sample.UsedBytes;
        }
        return used;
    }

    private static string Count(long count, string one, string? many = null) =>
        count.ToString("N0", CultureInfo.CurrentCulture) + " " + (count == 1 ? one : many ?? one + "s");

    /// <summary>L-03: a scan phase in words.</summary>
    internal static string PhaseLabel(AnalysisPhase phase) => phase switch
    {
        AnalysisPhase.Ready => "Ready",
        AnalysisPhase.Scanning => "Scanning",
        AnalysisPhase.Pausing => "Pausing",
        AnalysisPhase.Paused => "Paused",
        AnalysisPhase.Refreshing => "Rescanning",
        AnalysisPhase.Finished => "Finished",
        AnalysisPhase.Stopped => "Stopped",
        AnalysisPhase.Failed => "Failed",
        _ => "Unknown state"
    };

    internal static string Elapsed(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? ((int)elapsed.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture)
        : ((int)elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + elapsed.ToString("ss", CultureInfo.InvariantCulture);
}
