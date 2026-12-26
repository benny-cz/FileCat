using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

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
    public LocalizedText? StartupNotice => EntryMsg.ElevatedIsReadOnlyText;
    public IFileSystemOperations? FileOperations => _windows?.FileOperations();
    public LocalFileSystemProvider? LocalProvider => _windows?.LocalProvider();
    public IReadOnlyList<(LocalizedText What, string Folder)> WriteFolders => [(TerminalMsg.WriteFolderProtectedSessionText, _root)];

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
                throw Fault.New<IOException>(EntryMsg.ElevatedNeedsRootOrAdministratorText(InstalledTerminalEntry.Elevated));
            launch.VerifyStartupClaim();
            string source = RequireLocalDirectory(left);
            string target = RequireLocalDirectory(right);
            launch.VerifyStartupClaim();
            AppPaths state;
            if (OperatingSystem.IsWindows())
            {
                if (windows is null) throw Fault.New<IOException>(EntryMsg.ElevatedNeedsPlatformAdaptersText);
                root = CreatePrivateWindowsRoot();
                oldTemp = SetSessionTemp(root);
                state = AppPaths.Resolve(dataRoot: root);
            }
            else
            {
                // RootSession allocates a random mode-0700 child of /tmp or /private/tmp, independently of HOME and TMPDIR.
                state = AppPaths.Resolve();
                root = state.DataRoot ?? throw Fault.New<IOException>(EntryMsg.RootSessionFolderNotCreatedText);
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
            throw Fault.New<IOException>(EntryMsg.ElevatedPanelNeedsExistingDirectoryText);
        var refusal = Refuse(full);
        if (refusal is not null) throw Fault.New<IOException>(EntryMsg.ElevatedPanelNeedsDirectDirectoryText(refusal));
        if (!Directory.Exists(full)) throw Fault.New<IOException>(EntryMsg.ElevatedPanelNeedsExistingDirectoryText);
        return full;
    }

    private static LocalizedText? Refuse(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return EntryMsg.UseAbsoluteLocalPathText;
        if (OperatingSystem.IsWindows()) return WindowsTerminalPaths.RefusePath(path);
        foreach (string part in TerminalLocalFacts.AncestorsFromRoot(path))
            if (UnixFiles.Stat(part) is { IsLink: true }) return EntryMsg.FolderOnPathIsSymbolicLinkText;
        return null;
    }

    public LocalizedText? Refusal(string path) => Refuse(path);

    [Technical]
    private static string[] TemporaryFolderVariables => OperatingSystem.IsWindows() ? ["TMP", "TEMP"] : ["TMPDIR"];

    private static Dictionary<string, string?> SetSessionTemp(string root)
    {
        var old = TemporaryFolderVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        foreach (string name in TemporaryFolderVariables) Environment.SetEnvironmentVariable(name, root);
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
        var problem = WindowsTerminalPaths.RefusePath(parent);
        if (problem is not null || !Directory.Exists(parent))
            throw Fault.New<IOException>(problem is null ? EntryMsg.WindowsTemporaryFolderUnavailableText : EntryMsg.WindowsTemporaryFolderProblemText(problem));
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw Fault.New<IOException>(EntryMsg.AdministratorTokenHasNoUserText);
        string root = Path.Join(parent, "FileCat-TUI-Administrator-" + Guid.NewGuid().ToString("N"));
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(PrivateAcl(sid), 1, out nint descriptor, out _))
            throw Failed(Marshal.GetLastPInvokeError(), EntryMsg.ProtectedSessionAclNotMadeText);
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            if (!CreateDirectory(root, ref attributes))
                throw Failed(Marshal.GetLastPInvokeError(), EntryMsg.ProtectedSessionFolderNotMadeText);
        }
        finally { LocalFree(descriptor); }
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw Fault.New<IOException>(EntryMsg.ProtectedSessionFolderIsReparsePointText);
            return root;
        }
        catch
        {
            Remove(root);
            throw;
        }
    }

    /// <summary>Full access for the account and for the system, for nobody else, passed on to everything below.</summary>
    [return: Technical]
    private static string PrivateAcl(string sid) => $"O:{sid}G:BAD:P(A;OICI;FA;;;{sid})(A;OICI;FA;;;SY)";

    private static Win32Exception Failed(int error, LocalizedText text) => Fault.Attach(new Win32Exception(error, text.ToString()), text);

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
