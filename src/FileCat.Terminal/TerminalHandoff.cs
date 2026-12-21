using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// A foreground child receives the terminal while FileCat's screen is closed. Editors, openers and helpers have
/// structured arguments. An explicitly typed command goes through the platform's fixed command shell. FileCat ignores
/// interrupt keys while the child runs. An editor holds the account mutation lease until it exits.
/// </summary>
internal sealed class TerminalHandoff : IDisposable
{
    private static readonly string[] UnixEditorFallbacks = ["sensible-editor", "editor", "nano", "vi"];
    // A GUI launcher such as modern Notepad may return before the edited file is saved. Only foreground
    // console editors are safe defaults for a retained private edit's mutation lease.
    private static readonly string[] WindowsEditorFallbacks = ["nvim", "vim", "nano"];
    private const string ShellSyntax = "'\"$`;|&<>()\\*?[]{}~!#";
    private readonly IDisposable? _ownership;

    /// <summary>Tests supply their own environment; the session reads the process environment otherwise.</summary>
    internal static readonly AsyncLocal<Func<string, string?>?> EnvironmentForTest = new();

    internal TerminalHandoff(string executable, IReadOnlyList<string> arguments, string workingDirectory, string banner,
        string? editedPath, IDisposable? ownership)
    {
        Executable = executable;
        Arguments = arguments;
        WorkingDirectory = workingDirectory;
        Banner = banner;
        EditedPath = editedPath;
        _ownership = ownership;
    }

    internal string Executable { get; }
    internal IReadOnlyList<string> Arguments { get; }
    internal string WorkingDirectory { get; }
    internal string Banner { get; }
    internal string? EditedPath { get; }
    private string? WindowsCommandTail { get; init; }
    internal bool IsCommand { get; private init; }
    internal bool WaitAfterCommand { get; private init; }
    internal Func<string?>? ValidateLaunch { get; init; }

    internal static string CommandShell => OperatingSystem.IsWindows()
        ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe") : "/bin/sh";

    private const string CmdPrefix = "/d /v:off /s /c \"";
    internal static int CommandLineLimit => OperatingSystem.IsWindows()
        ? 8191 - (CommandShell.Length + 3 + CmdPrefix.Length + 1) : 32 * 1024;

    internal static TerminalHandoff Command(string line, string folder, bool wait, Func<string?> validate) =>
        new(CommandShell, OperatingSystem.IsWindows() ? [] : ["-c", line], folder,
            "filecat-tui: command in " + TerminalText.PathEvidence(folder), null, null)
        {
            IsCommand = true, WaitAfterCommand = wait, ValidateLaunch = validate,
            WindowsCommandTail = OperatingSystem.IsWindows() ? CmdPrefix + line + '"' : null,
        };

    /// <summary>A shell's handoff: afterwards the panel follows the folder the shell was last in (I-06).</summary>
    internal bool FollowsDirectory { get; init; }

    /// <summary>The folder the shell was last seen in, read while it ran (Linux and macOS); null otherwise.</summary>
    internal string? LastDirectory { get; set; }

    /// <summary>Runs at the start of each tick of the folder watch, for tests that hold a tick while the child exits.</summary>
    internal Action? WatchTickForTests { get; init; }

    /// <summary>
    /// The child's standard output is read (up to 4 KiB) instead of shown: the root census's reply (terminal gate 1). Its
    /// input and error stay on the terminal, where pkexec's own agent asks for a password on /dev/tty.
    /// </summary>
    internal bool CaptureOutput { get; init; }

    /// <summary>What the child wrote to its standard output, when <see cref="CaptureOutput"/>; null if it wrote more than 4 KiB.</summary>
    internal string? CapturedOutput { get; private set; }

    /// <summary>Called by the session once the child has finished: its exit code, captured output and failure, if any.</summary>
    internal Action<int, string?, string?>? Completed { get; init; }

    /// <summary>
    /// One read of the folder watch: the folder of the child, read by <paramref name="pid"/>, the number taken once as it
    /// started; null once it has exited or been released. A child released meanwhile reads as gone, never as an exception
    /// on a pool thread, which would end FileCat (core review round 1, #8).
    /// </summary>
    internal static string? WatchTick(Process child, int pid)
    {
        try
        {
            if (child.HasExited || TerminalShellIntegration.ProcessDirectory(pid) is not { } folder || child.HasExited) return null;
            return folder;
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Run the child in the foreground and wait for it. Returns its exit code.</summary>
    internal int Run()
    {
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
        using var quit = OperatingSystem.IsWindows() ? null :
            PosixSignalRegistration.Create(PosixSignal.SIGQUIT, context => context.Cancel = true);
        try
        {
            int exit = RunChild();
            if (WaitAfterCommand) TerminalCommandInput.WaitForKey();
            return exit;
        }
        finally
        {
            if (IsCommand) TerminalCommandInput.Flush();
        }
    }

    private int RunChild()
    {
        if (ValidateLaunch?.Invoke() is { } refusal) throw new IOException(refusal);
        try
        {
            Console.Out.WriteLine(Banner);
            Console.Out.Flush();
        }
        catch (IOException) { /* a severed terminal still lets the child report its own failure */ }
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, WorkingDirectory = WorkingDirectory, RedirectStandardOutput = CaptureOutput,
        };
        if (WindowsCommandTail is { } tail) start.Arguments = tail;
        else foreach (string argument in Arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new IOException("The program did not start.");
        int pid = child.Id;
        Task<string?>? captured = CaptureOutput ? ReadBoundedAsync(child.StandardOutput) : null;
        // A shell's folder is read while it runs, ten times a second: once it exits the system no longer reports it. A read
        // that finishes after the exit is dropped, so a reused process number cannot supply a folder. The read never stats
        // the folder (a mount that stopped answering would hold the tick), and a tick is skipped while one still runs, so
        // a slow read holds one pool thread at most (core review round 2, #10).
        int reading = 0;
        var watch = FollowsDirectory && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) ? new Timer(_ =>
        {
            if (Interlocked.Exchange(ref reading, 1) != 0) return;
            try
            {
                WatchTickForTests?.Invoke();
                if (WatchTick(child, pid) is { } folder) LastDirectory = folder;
            }
            finally { Volatile.Write(ref reading, 0); }
        }, null, 0, 100) : null;
        try
        {
            child.WaitForExit();
            if (captured is not null) CapturedOutput = captured.GetAwaiter().GetResult();
            return child.ExitCode;
        }
        finally
        {
            // A tick still running reads the child: the timer is stopped, and waited for, before the child is released.
            if (watch is not null)
            {
                using var stopped = new ManualResetEvent(false);
                if (watch.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(2));
            }
        }
    }

    /// <summary>The child's output up to 4 KiB, read to its end; null when it wrote more.</summary>
    private static async Task<string?> ReadBoundedAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        var buffer = new char[512];
        int count;
        bool over = false;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            if (text.Length + count > 4096) over = true;
            else text.Append(buffer, 0, count);
        }
        return over ? null : text.ToString();
    }

    public void Dispose() => _ownership?.Dispose();

    private static string? Variable(string name) =>
        (EnvironmentForTest.Value ?? Environment.GetEnvironmentVariable)(name);

    /// <summary>The editor from VISUAL, then EDITOR, then a conventional fallback, as an executable and arguments.</summary>
    internal static (string Executable, string[] Arguments)? EditorCommand(out string problem)
    {
        foreach (string name in new[] { "VISUAL", "EDITOR" })
        {
            if (Variable(name) is not { Length: > 0 } value) continue;
            if (OperatingSystem.IsWindows())
            {
                if (!TryParseWindowsEditor(value, out string program, out string[] arguments))
                {
                    problem = $"{name} needs a program and arguments with balanced double quotes around any part containing spaces.";
                    return null;
                }
                if (Resolve(program, out problem) is not { } windowsExecutable)
                {
                    problem = $"{name}: {problem}";
                    return null;
                }
                problem = "";
                return (windowsExecutable, arguments);
            }
            if (value.IndexOfAny(ShellSyntax.ToCharArray()) >= 0)
            {
                problem = $"{name} contains shell syntax. Set it to a program and plain arguments, for example nano or vim -p.";
                return null;
            }
            string[] words = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (Resolve(words[0], out problem) is not { } executable)
            {
                problem = $"{name}: {problem}";
                return null;
            }
            problem = "";
            return (executable, words[1..]);
        }
        foreach (string fallback in OperatingSystem.IsWindows() ? WindowsEditorFallbacks : UnixEditorFallbacks)
            if (Resolve(fallback, out _) is { } executable)
            {
                problem = "";
                return (executable, []);
            }
        problem = OperatingSystem.IsWindows()
            ? "No foreground editor was found. Set VISUAL or EDITOR to an editor that waits until you save, or install nvim, vim or nano."
            : "No editor was found. Set VISUAL or EDITOR, or install nano or vi.";
        return null;
    }

    private static bool TryParseWindowsEditor(string value, out string program, out string[] arguments)
    {
        program = "";
        arguments = [];
        var words = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, started = false;
        foreach (char ch in value)
        {
            if (ch is '\0' or '\r' or '\n') return false;
            if (ch == '"') { quoted = !quoted; started = true; continue; }
            if ((ch is ' ' or '\t') && !quoted)
            {
                if (started) { words.Add(current.ToString()); current.Clear(); started = false; }
                continue;
            }
            current.Append(ch);
            started = true;
        }
        if (quoted) return false;
        if (started) words.Add(current.ToString());
        if (words.Count == 0 || words[0].Length == 0 || words.Skip(1).Any(word => word.Length == 0)) return false;
        program = words[0];
        arguments = words.Skip(1).ToArray();
        return true;
    }

    /// <summary>The account's Unix SHELL, or Windows ComSpec; both must name an absolute checked program.</summary>
    internal static string? ShellCommand(out string problem)
    {
        if (OperatingSystem.IsWindows())
        {
            string windowsShell = Variable("ComSpec") is { Length: > 0 } configured ? configured :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            if (!Path.IsPathFullyQualified(windowsShell))
            {
                problem = "ComSpec must be an absolute path to a program.";
                return null;
            }
            if (Trusted(windowsShell, out problem) is { } trusted) return trusted;
            problem = "ComSpec: " + problem;
            return null;
        }
        if (Variable("SHELL") is { Length: > 0 } shell)
        {
            if (!Path.IsPathFullyQualified(shell))
            {
                problem = "SHELL must be an absolute path to a program.";
                return null;
            }
            if (Trusted(shell, out problem) is { } trusted) return trusted;
            problem = "SHELL: " + problem;
            return null;
        }
        return Trusted("/bin/sh", out problem);
    }

    /// <summary>An absolute command, or a name found on an absolute PATH entry, that passes the trust check.</summary>
    internal static string? Resolve(string command, out string problem)
    {
        if (command.Contains('/') || OperatingSystem.IsWindows() && (command.Contains('\\') || command.Contains(':')))
        {
            if (!Path.IsPathFullyQualified(command))
            {
                problem = "a program path must be absolute.";
                return null;
            }
            return Trusted(command, out problem);
        }
        foreach (string directory in (Variable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (directory.Length == 0 || !Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Join(directory, OperatingSystem.IsWindows() && Path.GetExtension(command).Length == 0
                ? command + ".exe" : command);
            if (OperatingSystem.IsWindows() ? !File.Exists(candidate) : UnixFiles.Stat(candidate, followLinks: true) is not { IsRegular: true }) continue;
            return Trusted(candidate, out problem);
        }
        problem = $"{command} was not found on an absolute PATH entry.";
        return null;
    }

    /// <summary>
    /// On Unix the program and every folder on its resolved path must belong to root or this account and must not be
    /// writable by others (a sticky folder excepted). Windows requires an ordinary .exe on a local drive with no
    /// reparse point in its path. No shell is used to parse the command or its arguments.
    /// </summary>
    internal static string? Trusted(string candidate, out string problem)
    {
        if (OperatingSystem.IsWindows())
        {
            string? refusal = WindowsTerminalPaths.RefusePath(candidate);
            if (refusal is not null ||
                !string.Equals(Path.GetExtension(candidate), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !TerminalLocalFacts.IsOrdinaryFile(candidate))
            {
                problem = refusal ?? $"{candidate} is not an ordinary local .exe program.";
                return null;
            }
            problem = "";
            return Path.GetFullPath(candidate);
        }
        string? real = UnixFiles.RealPath(candidate);
        if (real is null || UnixFiles.Stat(real) is not { IsRegular: true } program || (program.Mode & 0x49) == 0)
        {
            problem = $"{candidate} is not an executable program.";
            return null;
        }
        uint user = UnixPermissions.CurrentUserId;
        for (string? part = real; part is not null; part = Path.GetDirectoryName(part))
        {
            if (UnixFiles.Stat(part) is not { } facts)
            {
                problem = $"{part} cannot be checked.";
                return null;
            }
            bool sticky = facts.IsDirectory && (facts.Mode & 0x200) != 0;
            if (facts.Owner != 0 && facts.Owner != user || (facts.Mode & 0x12) != 0 && !sticky)
            {
                problem = $"{candidate} is not trusted: {part} can be changed by another account.";
                return null;
            }
        }
        problem = "";
        return candidate;
    }
}
