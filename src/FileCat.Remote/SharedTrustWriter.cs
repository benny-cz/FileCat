using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Messages;

namespace FileCat.Remote;

/// <summary>One short, local claim for a profile trust file. The caller rereads trust under this claim.</summary>
internal static class SharedTrustWriter
{
    internal static void WithClaim(string path, Action<Action> write)
    {
        if (!Path.IsPathFullyQualified(path)) throw Fault.New<IOException>(RemoteMsg.TrustFileNeedsAbsolutePathText);
        // AppPaths owns creation of this private state directory after launch admission. A trust prompt
        // cannot create its own coordination root before that admission has been established.
        WorkspaceAutosaveSlot.WithShortWriterLock(path, write);
    }

    internal static void ReplaceLines(string path, IEnumerable<string> lines, int maxBytes, Action verify)
    {
        string parent = Path.GetDirectoryName(path)!;
        string temporary = Path.Join(parent, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        string[] materialized = lines.ToArray();
        if (materialized.Length > 32768) throw Fault.New<IOException>(RemoteMsg.TrustFileExceedsLineBudgetText);
        byte[] bytes = new UTF8Encoding(false).GetBytes(string.Join('\n', materialized) + "\n");
        if (bytes.Length > maxBytes) throw Fault.New<IOException>(RemoteMsg.TrustFileExceedsInputBudgetText);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            Share = FileShare.None, Options = FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            verify();
            File.Move(temporary, path, overwrite: true);
            verify();
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
