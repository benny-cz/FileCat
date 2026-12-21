using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// A separate, session-only elevated terminal. No ordinary requester is inferred from root, the high token, HOME or an
/// environment variable. This path supplies no profile, worker, saved rule or durable recovery route; the session's
/// closed input set admits only local browsing and a held read-only viewer.
/// </summary>
internal sealed class ElevatedReadOnlyPaths : ITerminalSessionPaths
{
    private readonly LaunchAdmission _launch;
    private readonly string _root;
    private readonly WindowsTerminalServices? _windows;
    private readonly Dictionary<string, string?> _oldTemp;
    private bool _disposed;

    private ElevatedReadOnlyPaths(LaunchAdmission launch, AppPaths state, string root, string left, string right,
        WindowsTerminalServices? windows, Dictionary<string, string?> oldTemp)
    {
        _launch = launch;
        _root = root;
        _windows = windows;
        _oldTemp = oldTemp;
        Left = left;
        Right = right;
        Journals = state.JournalDirectory;
        Scratch = state.ListingScratchDirectory;
        HexRecoveryDirectory = state.HexRecoveryDirectory;
    }

    public string Left { get; }
    public string Right { get; }
    public string Journals { get; }
    public LinuxHeldJournalDirectory? HeldJournals => null;
    public string Scratch { get; }
    public string ListingScratch => Scratch;
    public string HexRecoveryDirectory { get; }
    public AccountMutationCoordinator MutationOwner => _launch.MutationOwner;
    public bool ElevatedReadOnly => true;
    public string? StartupNotice => "Elevated inspection is read only; changes, workers and external programs are unavailable.";
    public IFileSystemOperations? FileOperations => _windows?.FileOperations();
    public LocalFileSystemProvider? LocalProvider => _windows?.LocalProvider();
    public IReadOnlyList<(string What, string Folder)> WriteFolders => [("protected session state and scratch", _root)];

    public void CompleteStartup() => _launch.ReleaseStartupClaim();

    internal static ElevatedReadOnlyPaths Open(LaunchAdmission launch, string left, string right,
        WindowsTerminalServices? windows = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        string? root = null;
        Dictionary<string, string?>? oldTemp = null;
        try
        {
            if (!ProcessAuthority.IsElevatedOrRoot)
                throw new IOException("--elevated needs root or an elevated administrator token.");
            launch.VerifyStartupClaim();
            string source = RequireLocalDirectory(left);
            string target = RequireLocalDirectory(right);
            launch.VerifyStartupClaim();
            AppPaths state;
            if (OperatingSystem.IsWindows())
            {
                if (windows is null) throw new IOException("The elevated Windows terminal needs its installed platform adapters.");
                root = CreatePrivateWindowsRoot();
                oldTemp = SetSessionTemp(root);
                state = AppPaths.Resolve(dataRoot: root);
            }
            else
            {
                // RootSession allocates a random mode-0700 child of /tmp or /private/tmp, independently of HOME and TMPDIR.
                state = AppPaths.Resolve();
                root = state.DataRoot ?? throw new IOException("Root's protected session folder was not created.");
                oldTemp = SetSessionTemp(root);
            }
            launch.VerifyStartupClaim();
            return new ElevatedReadOnlyPaths(launch, state, root, source, target, windows, oldTemp);
        }
        catch
        {
            if (oldTemp is not null) RestoreTemp(oldTemp);
            if (root is not null) Remove(root);
            launch.Dispose();
            throw;
        }
    }

    private static string RequireLocalDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsMacOS()) full = UnixFiles.RealPath(full) ??
            throw new IOException("An elevated panel needs an existing local directory.");
        string? refusal = Refuse(full);
        if (refusal is not null) throw new IOException("An elevated panel needs a direct local directory: " + refusal);
        if (!Directory.Exists(full)) throw new IOException("An elevated panel needs an existing local directory.");
        return full;
    }

    private static string? Refuse(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return "Use an absolute local path.";
        if (OperatingSystem.IsWindows()) return WindowsTerminalPaths.RefusePath(path);
        foreach (string part in TerminalLocalFacts.AncestorsFromRoot(path))
            if (UnixFiles.Stat(part) is { IsLink: true }) return "A folder on this path is a symbolic link.";
        return null;
    }

    public string? Refusal(string path) => Refuse(path);

    private static Dictionary<string, string?> SetSessionTemp(string root)
    {
        string[] names = OperatingSystem.IsWindows() ? ["TMP", "TEMP"] : ["TMPDIR"];
        var old = names.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        foreach (string name in names) Environment.SetEnvironmentVariable(name, root);
        return old;
    }

    private static void RestoreTemp(Dictionary<string, string?> old)
    {
        foreach (var (name, value) in old) Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>Create an unpredictable Windows system-temp child with its private DACL in the creation call.</summary>
    private static string CreatePrivateWindowsRoot()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string parent = Path.Join(system, "Temp");
        string? problem = WindowsTerminalPaths.RefusePath(parent);
        if (problem is not null || !Directory.Exists(parent))
            throw new IOException("The Windows system temporary folder is unavailable: " + problem);
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new IOException("The administrator token has no user SID.");
        string root = Path.Join(parent, "FileCat-TUI-Administrator-" + Guid.NewGuid().ToString("N"));
        string sddl = $"O:{sid}G:BAD:P(A;OICI;FA;;;{sid})(A;OICI;FA;;;SY)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out nint descriptor, out _))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not make a protected session ACL.");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            if (!CreateDirectory(root, ref attributes))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not make a protected session folder.");
        }
        finally { LocalFree(descriptor); }
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The protected session folder became a reparse point.");
            return root;
        }
        catch
        {
            Remove(root);
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal nint Descriptor;
        [MarshalAs(UnmanagedType.Bool)] internal bool InheritHandle;
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision,
        out nint descriptor, out uint size);

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, ref SecurityAttributes attributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint memory);

    private static void Remove(string root)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string parent = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
                if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(parent) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetFileName(root).StartsWith("FileCat-TUI-Administrator-", StringComparison.Ordinal)) return;
            }
            else if (!Path.GetFileName(root).StartsWith("filecat-root-", StringComparison.Ordinal)) return;
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
            Directory.Delete(root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { RestoreTemp(_oldTemp); }
        finally
        {
            try { Remove(_root); }
            finally { _launch.Dispose(); }
        }
    }
}
