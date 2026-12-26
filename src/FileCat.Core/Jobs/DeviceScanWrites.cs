using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Jobs;

/// <summary>
/// The scan owner's own file changes (Package 1, terminal gate 1): while a FileCat holds a live-device scan, every place a
/// change writes must be a local path, or the local file an archive is in, known to lie on another physical disk than every
/// held device, or a remote location. A change that does not say where it writes, an unbounded scope, or a place whose disk
/// cannot be told is refused before any job, journal or write exists. The desktop and the terminal share this rule.
/// </summary>
public static class DeviceScanWrites
{
    /// <summary>
    /// Null when every write lies elsewhere; otherwise why the change is refused. <paramref name="sharesDisk"/> answers
    /// whether a folder lies on a held device's disk (null: unknown).
    /// </summary>
    public static LocalizedText? Admit(IReadOnlyList<string>? writes, IReadOnlyList<string> devices, Func<string, string, bool?>? sharesDisk)
    {
        if (devices.Count == 0) return null;
        if (writes is null || writes.Count == 0)
            return Fmt.Sentences(JobsMsg.ScanWritesOnlyElsewhereText, JobsMsg.ScanChangeWithoutPlaceText);
        foreach (string write in writes)
        {
            string? local = DiskPath(write, out bool remote);
            if (remote) continue;
            if (local is null)
                return Refusal(JobsMsg.ScanCannotTellDiskText(PathValue.Shown(write)));
            foreach (string device in devices)
            {
                bool? same = sharesDisk?.Invoke(device, local);
                if (same == true)
                    return Refusal(JobsMsg.ScanOnScannedDiskText(PathValue.Local(local)));
                if (same is null)
                    return Refusal(JobsMsg.ScanCannotTellWhetherScannedText(PathValue.Local(local)));
            }
        }
        return null;

        static LocalizedText Refusal(LocalizedText reason) =>
            Fmt.Sentences(JobsMsg.ScanWritesOnlyElsewhereText, reason, JobsMsg.ScanChooseAnotherDiskText);
    }

    /// <summary>
    /// The local path a job's write scope lands on: the path itself, or the local file an archive member lives in; null
    /// for a remote location (<paramref name="remote"/>) or anything else, such as "all locations".
    /// </summary>
    public static string? DiskPath(string write, out bool remote)
    {
        remote = false;
        if (JobManager.IsUnboundedWriteScope(write)) return null;
        if (Path.IsPathFullyQualified(write)) return write;
        int container = write.IndexOf('!');
        if (container > 0 && Path.IsPathFullyQualified(write[..container])) return write[..container];
        remote = write.StartsWith(Schemes.Sftp + ":", StringComparison.Ordinal) || write.StartsWith(Schemes.Ftp + ":", StringComparison.Ordinal);
        return null;
    }
}
