using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// Shell integration (I-06). --choosedir FILE writes the active panel's local folder to FILE when FileCat exits, as
/// ranger's option does, for a shell function that then changes to it; FileCat never prints the folder to standard
/// output, which the plan refuses to redirect. FILECAT_TITLE=1 shows the active local folder in the terminal's title
/// (OSC 2), escaped as the screen shows paths; the terminal's own title is pushed first and restored after. After Ctrl+O
/// the panel follows the folder the shell was last in, read from the running shell on Linux and macOS.
/// </summary>
internal static class TerminalShellIntegration
{
    /// <summary>The file --choosedir names, or null.</summary>
    internal static string? ChooseDirPath { get; set; }

    [Technical]
    internal const string ChooseDirOption = "--choosedir";

    /// <summary>
    /// Removes <c>--choosedir FILE</c> and <c>--choosedir=FILE</c> from the arguments and keeps the file; an option without
    /// its value stays for the entry's own parser to refuse.
    /// </summary>
    internal static string[] TakeOptions(string[] args)
    {
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith(ChooseDirOption + "=", StringComparison.Ordinal) && arg.Length > 12) ChooseDirPath = arg[12..];
            else if (arg == ChooseDirOption && i + 1 < args.Length && args[i + 1].Length > 0) ChooseDirPath = args[++i];
            else rest.Add(arg);
        }
        return [.. rest];
    }

    /// <summary>
    /// Writes the folder to the --choosedir file: exactly its path, UTF-8 with no line end, or nothing when the panel shows
    /// no local folder. A link or a folder at that path is refused, so the file cannot be turned into a write elsewhere.
    /// Null when written, else why not.
    /// </summary>
    internal static LocalizedText? WriteChosenDirectory(string path, string? folder)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null) return TerminalMsg.ChoosedirNamesLinkText;
            if (Directory.Exists(path)) return TerminalMsg.ChoosedirNamesFolderText;
            File.WriteAllBytes(path, folder is null ? [] : new UTF8Encoding(false).GetBytes(folder));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return TerminalMsg.ChoosedirCouldNotWrittenText(ErrorText.ForPeople(ex));
        }
    }

    private static string? Variable([Technical] string name) =>
        (TerminalHandoff.EnvironmentForTest.Value ?? Environment.GetEnvironmentVariable)(name);

    /// <summary>FILECAT_TITLE=1 (on, yes, true) turns the terminal title on; FileCat sets no title otherwise.</summary>
    internal static bool TitleEnabled => Variable("FILECAT_TITLE")?.Trim().ToLowerInvariant() is "1" or "on" or "yes" or "true";

    /// <summary>XTWINOPS 22 and 23: save the terminal's window title on its title stack, and restore it.</summary>
    [Technical]
    internal static readonly string TitlePush = (char)0x1B + "[22;2t", TitlePop = (char)0x1B + "[23;2t";

    /// <summary>The title for a local folder, or "FileCat" where the panel shows none: escaped, at most 200 cells.</summary>
    [return: Technical]
    internal static string Title(string? folder) => folder is null ? "FileCat"
        : "FileCat: " + TerminalFrame.GuardControls(TerminalText.TailCell(TerminalText.BarePathEvidence(folder), 200));

    /// <summary>OSC 2, BEL-ended: the terminal's window title.</summary>
    internal static string TitleSequence(string title) => (char)0x1B + "]2;" + TerminalFrame.GuardControls(title) + (char)0x07;

    /// <summary>
    /// The working folder of a running process: /proc on Linux, proc_pidinfo on macOS; null elsewhere or when gone. Neither
    /// read touches the folder itself, so a mount that stopped answering cannot hold it; whether the folder is there is
    /// checked off the loop when the shell returns.
    /// </summary>
    internal static string? ProcessDirectory(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                string? target = new FileInfo($"/proc/{pid}/cwd").LinkTarget;
                // A folder removed while the shell was in it reads "PATH (deleted)": there is nothing to follow.
                return target is not null && Path.IsPathFullyQualified(target) &&
                    !target.EndsWith(" (deleted)", StringComparison.Ordinal) ? target : null;
            }
            if (OperatingSystem.IsMacOS())
            {
                // struct proc_vnodepathinfo: the current directory's vnode_info (152 bytes), then its path (MAXPATHLEN).
                const int VnodeInfo = 152, MaxPath = 1024, Size = 2 * (VnodeInfo + MaxPath);
                var buffer = new byte[Size];
                if (ProcPidInfo(pid, 9, 0, buffer, Size) < VnodeInfo + 1) return null;
                int end = Array.IndexOf(buffer, (byte)0, VnodeInfo, MaxPath);
                string path = Encoding.UTF8.GetString(buffer, VnodeInfo, (end < 0 ? VnodeInfo + MaxPath : end) - VnodeInfo);
                return Path.IsPathFullyQualified(path) ? path : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        { }
        return null;
    }

    [DllImport("libc", EntryPoint = "proc_pidinfo")]
    private static extern int ProcPidInfo(int pid, int flavor, ulong arg, byte[] buffer, int size);
}
