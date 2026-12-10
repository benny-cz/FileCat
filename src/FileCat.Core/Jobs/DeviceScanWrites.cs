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
    private const string During = "While FileCat reads a disk for deleted files, it writes only to other disks, so that nothing it writes lands where deleted files still lie. ";
    private const string Close = "Choose a folder on another disk, or close FileCat (which ends the scan) and do it then.";

    /// <summary>
    /// Null when every write lies elsewhere; otherwise why the change is refused. <paramref name="sharesDisk"/> answers
    /// whether a folder lies on a held device's disk (null: unknown); <paramref name="shown"/> writes a path for the message.
    /// </summary>
    public static string? Admit(IReadOnlyList<string>? writes, IReadOnlyList<string> devices, Func<string, string, bool?>? sharesDisk,
        Func<string, string> shown)
    {
        if (devices.Count == 0) return null;
        if (writes is null || writes.Count == 0)
            return During + "This change does not say where it writes, so FileCat does not make it now. Close FileCat (which ends the scan) and do it then.";
        foreach (string write in writes)
        {
            string? local = DiskPath(write, out bool remote);
            if (remote) continue;
            if (local is null)
                return During + $"FileCat cannot tell which disk this change writes to ({shown(write)}). " + Close;
            foreach (string device in devices)
            {
                bool? same = sharesDisk?.Invoke(device, local);
                if (same == true)
                    return During + $"{shown(local)} is on the disk being scanned. " + Close;
                if (same is null)
                    return During + $"FileCat cannot tell whether {shown(local)} is on the disk being scanned. " + Close;
            }
        }
        return null;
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
