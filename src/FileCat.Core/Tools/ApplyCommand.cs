using System.Diagnostics;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Core.Tools;

/// <summary>
/// A command run once per item (FAR's Apply command, plan §14.2): a program with arguments, split into tokens before
/// any name is substituted, or an explicit shell command line in which every name is quoted for that shell.
/// </summary>
public sealed record ApplyCommandSpec(string CommandLine, bool ShellMode = false, string Shell = "");

/// <summary>One planned run; <see cref="Problem"/> blocks it (and, in the dialog, the whole plan).</summary>
public sealed record ApplyInvocation(ItemRef Item, string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string Display, string? Problem)
{
    /// <summary>
    /// The command line after the program's name, passed exactly as written instead of <see cref="Arguments"/> (which
    /// is then empty): cmd.exe reads its own command line, and the quoting .NET adds for programs that split theirs
    /// (every <c>"</c> as <c>\"</c>) would garble it (H-19). Null for a program that takes an argument vector.
    /// </summary>
    public string? RawArguments { get; init; }

    /// <summary>How this run starts: its program, its arguments as that program reads them, and its item's folder.</summary>
    public ProcessStartInfo StartInfo()
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, WorkingDirectory = WorkingDirectory };
        if (RawArguments is not null) start.Arguments = RawArguments;
        else foreach (var argument in Arguments) start.ArgumentList.Add(argument);
        KeepProgramsOutOfTheFolder(start);
        return start;
    }

    /// <summary>
    /// Programs never come from the item's folder (I16), for the command itself or anything it starts: cmd.exe looks in
    /// its current folder before PATH unless NoDefaultCurrentDirectoryInExePath is set, and a PATH entry that is not a
    /// full path ("." or an empty one) names a folder relative to the current one in every shell. A program there runs
    /// by its path (.\name, ./name).
    /// </summary>
    internal static void KeepProgramsOutOfTheFolder(ProcessStartInfo start)
    {
        if (OperatingSystem.IsWindows()) start.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
        if (start.Environment.TryGetValue("PATH", out string? path) && path is not null)
            start.Environment["PATH"] = ApplyCommandPlanner.AbsolutePathEntries(path);
    }

    /// <summary>The length of the command line Windows builds for this run (its name quoted, then a space and the arguments), with its terminating null.</summary>
    internal int CommandLineLength => RawArguments is null
        ? ToolLauncher.CommandLineLength(Executable, Arguments)
        : Executable.Length + 4 + RawArguments.Length;
}

public static class ApplyCommandPlanner
{
    public static IReadOnlyList<string> Placeholders { get; } = ["{file}", "{name}", "{stem}", "{ext}", "{dir}", "{target}", "{index}"];

    private const string CmdMetacharacters = "&|<>^%!\"\r\n()";

    /// <summary>What cmd.exe reads in a batch file's arguments: its special characters, and the , ; = at which it splits
    /// an unquoted argument as it does at spaces. .NET quotes an argument only for whitespace or '"'.</summary>
    private static readonly char[] BatchArgumentSpecial = [.. CmdMetacharacters, ',', ';', '='];

    /// <summary>Where the shell-mode alternative and a mapped drive are named, for refusals in network and \\?\ folders.</summary>
    private const string NetworkFolderWayOut = "Run the program directly, without \"Run through the shell\", or from a mapped network drive.";

    /// <summary>
    /// Splits a command line into tokens: whitespace separates, double quotes group (a doubled quote inside quotes is
    /// one literal quote). Backslashes are literal, so Windows paths need no escaping.
    /// </summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { current.Append('"'); i++; }
                else quoted = !quoted;
                any = true;
            }
            else if (!quoted && char.IsWhiteSpace(c))
            {
                if (any) tokens.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any) tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>The shell FileCat uses for shell mode on this platform: cmd on Windows, /bin/sh elsewhere.</summary>
    public static string DefaultShell => OperatingSystem.IsWindows() ? "cmd" : "sh";

    public static IReadOnlyList<ApplyInvocation> Plan(ApplyCommandSpec spec, IReadOnlyList<ItemRef> items, string? targetDirectory,
        Func<string, string> resolveProgram)
    {
        var rows = new List<ApplyInvocation>(items.Count);
        var tokens = spec.ShellMode ? [] : Split(spec.CommandLine);
        string shell = spec.Shell.Length > 0 ? spec.Shell.ToLowerInvariant() : DefaultShell;
        bool cmdShell = shell is "cmd" or "cmd.exe";
        string? programProblem = null;
        string program = "";
        if (spec.CommandLine.Trim().Length == 0) programProblem = "Enter a command.";
        else if (spec.ShellMode && !cmdShell && shell is not ("sh" or "posix"))
            programProblem = "Commands run through the shell with cmd.exe on Windows and /bin/sh elsewhere.";
        else if (!spec.ShellMode)
        {
            try { program = resolveProgram(tokens[0]); }
            catch (ToolLaunchException ex) { programProblem = ex.Message + " Commands built into the shell (such as copy or ren) need \"Run through the shell\"."; }
        }
        string[] used = Placeholders.Where(p => spec.CommandLine.Contains(p, StringComparison.Ordinal)).ToArray();
        // A shell line's commands as that shell splits them, for the readers inside them (review round 4).
        var shellCommands = !spec.ShellMode ? []
            : cmdShell ? CommandReaders.CmdCommands(spec.CommandLine) : CommandReaders.PosixCommands(spec.CommandLine);
        string? targetProblem = targetDirectory is null && used.Contains("{target}") ? "There is no target panel folder for {target}." : null;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.FileSystemPath is not { } path)
            {
                rows.Add(new ApplyInvocation(item, "", [], "", item.Name, "Commands run only for files and folders on disk."));
                continue;
            }
            string dir = Path.GetDirectoryName(path) ?? path;
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["{file}"] = path,
                ["{name}"] = item.Name,
                ["{stem}"] = item.IsContainer ? item.Name : Path.GetFileNameWithoutExtension(item.Name),
                ["{ext}"] = item.IsContainer ? "" : Path.GetExtension(item.Name).TrimStart('.'),
                ["{dir}"] = dir,
                ["{target}"] = targetDirectory ?? "",
                ["{index}"] = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            // A line break or other control character ends or reshapes a command line in every shell (H-19).
            string? itemProblem = used.Any(p => values[p].Any(char.IsControl))
                ? "This name holds a control character, such as a line break, which a command line cannot carry as written."
                : NetworkFolderProblem(dir, spec.ShellMode && cmdShell, program, used) ?? AnsiProblem(used, values);
            if (spec.ShellMode)
            {
                var expansion = cmdShell ? ShellCommandTemplate.ExpandCmd(spec.CommandLine, values) : ShellCommandTemplate.ExpandPosix(spec.CommandLine, values);
                // cmd.exe gets its line raw (H-19): /s removes only the quotes added around it; no AutoRun commands (/d), and no
                // delayed expansion (/v:off) even where the Registry turns it on, so "!" in a quoted name stays a "!" (B11).
                var row = cmdShell
                    ? new ApplyInvocation(item, CommandProcessor, [], dir, expansion.Line, null) { RawArguments = "/d /v:off /s /c \"" + expansion.Line + "\"" }
                    : new ApplyInvocation(item, "/bin/sh", ["-c", expansion.Line], dir, expansion.Line, null);
                // The line is quoted for the shell that runs it, not for a reader inside it: a nested shell's code, ssh's remote
                // shell or inline code parses the value again (review round 3: ssh printed x and ran "touch pwned").
                string? readerProblem = null;
                foreach (var command in shellCommands)
                {
                    foreach (var nested in CommandReaders.Find("", command.Words, 0, command.Words.Count, shellMode: true))
                        readerProblem ??= ReaderProblem(nested, command.Words, values, shellMode: true, cmdShell);
                    readerProblem ??= FeedProblem(command, values, used);
                }
                rows.Add(row with { Problem = programProblem ?? targetProblem ?? itemProblem ?? expansion.Problem ?? readerProblem ?? LengthProblem(row) });
                continue;
            }
            var arguments = new List<string>();
            string? argumentProblem = programProblem ?? itemProblem;
            // A word that its program parses again as code or a command line takes only plain names: a shell's -c code (the
            // program's, or one a wrapper runs), ssh's remote command, inline code (python -c, perl -e, awk's program), su -c.
            // Any other word reaches its program as it is: "python script.py {file}", "sh convert.sh {name}" and
            // "grep python {file}" read no name as code (CommandReaders; review rounds 2 to 5). These come first, so a
            // dash-led name in ssh's remote command gets the remote shell's answer, not {file}'s (a local path there).
            foreach (var reader in CommandReaders.Find(program, tokens, 0, tokens.Count, shellMode: false))
                argumentProblem ??= ReaderProblem(reader, tokens, values, shellMode: false, cmdShell: false);
            foreach (var token in tokens.Skip(1))
            {
                string value = Substitute(token, values, v => v);
                // A bare name that starts with '-' could be read as an option; the full path never can (plan §14.2).
                if (value.StartsWith('-') && (token.StartsWith("{name}", StringComparison.Ordinal) || token.StartsWith("{stem}", StringComparison.Ordinal) || token.StartsWith("{ext}", StringComparison.Ordinal)))
                    argumentProblem ??= $"\"{value}\" starts with '-', so the program could read it as an option; use {{file}} (the full path) instead.";
                arguments.Add(value);
            }
            argumentProblem ??= targetProblem;
            // cmd.exe reads a batch file's arguments itself: special characters, and , ; = splitting an argument (BatBadBut).
            if (IsBatch(program) && arguments.FirstOrDefault(a => a.IndexOfAny(BatchArgumentSpecial) >= 0) is { } special)
                argumentProblem ??= $"\"{Path.GetFileName(program)}\" is a batch file, and cmd.exe would interpret special characters in \"{special}\" or split it at , ; or = (BatBadBut). Use the real program, or \"Run through the shell\", which quotes them.";
            var direct = new ApplyInvocation(item, program, arguments, dir, Display(program.Length > 0 ? program : tokens.FirstOrDefault() ?? "", arguments), null);
            rows.Add(direct with { Problem = argumentProblem ?? (program.Length > 0 ? LengthProblem(direct) : null) });
        }
        return rows;
    }

    /// <summary>
    /// A PATH with only its full-path entries, as program mode finds programs (<see cref="ToolLauncher.FindOnPath"/>): "."
    /// and empty entries, which name the current folder, and other relative ones are left out (I16).
    /// </summary>
    internal static string AbsolutePathEntries(string path) => string.Join(Path.PathSeparator,
        PathEntries(path).Where(entry => entry.Trim().Trim('"') is { Length: > 0 } folder && Path.IsPathFullyQualified(folder)));

    /// <summary>PATH's entries as the shell splits them: on Windows a ';' inside double quotes belongs to its entry, as
    /// cmd.exe reads it (C2 review: "C:\a;b" was cut in two, and every entry after it lost).</summary>
    private static IEnumerable<string> PathEntries(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (string entry in path.Split(Path.PathSeparator)) yield return entry;
            yield break;
        }
        int start = 0;
        bool quoted = false;
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] == '"') quoted = !quoted;
            else if (path[i] == ';' && !quoted)
            {
                yield return path[start..i];
                start = i + 1;
            }
        }
        yield return path[start..];
    }

    /// <summary>System32's command processor, by full path (a bare name would be looked for in the current directory first, I16).</summary>
    private static string CommandProcessor => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static bool IsShell(string program) => program.Length > 0 && CommandReaders.Shells.Contains(Path.GetFileNameWithoutExtension(program));

    /// <summary>
    /// Why a placeholder's value cannot go into a word <paramref name="reader"/> parses again, or null. Only plain names go
    /// there. Where the reader splits a command line again, none that starts with '-' either (it would start a word a
    /// program reads as an option), unless shell mode writes it with its folder: ./ under /bin/sh, but not .\ under
    /// cmd.exe for a reader that takes '\' as an escape (review round 5: wsl ls .\-x.txt looked for .-x.txt). Inside code
    /// a leading '-' is harmless, but Perl code must have the name inside quotes (a bare qx:id: runs a program). Where the
    /// reader takes '\' as an escape (all but cmd.exe, PowerShell and runas), none with '\'. A make operand refuses '$'
    /// where it is, or the name makes it, an assignment. No name at all goes into code a program runs as its script.
    /// Each reader names its own way out.
    /// </summary>
    private static string? ReaderProblem(CommandReaders.Reading reader, IReadOnlyList<string> words,
        IReadOnlyDictionary<string, string> values, bool shellMode, bool cmdShell)
    {
        foreach (var (placeholder, value) in values)
        {
            int at = -1;
            foreach (int word in reader.Words)
                if (words[word].Contains(placeholder, StringComparison.Ordinal))
                {
                    at = word;
                    break;
                }
            if (at < 0) continue;
            switch (reader.Kind)
            {
                case CommandReaders.Kind.Program:
                    return $"\"{reader.Name}\" would run code made from {placeholder}: what the process substitution prints is its script. {reader.Way}";
                case CommandReaders.Kind.Make:
                    if (value.Contains('$') && (CommandReaders.IsMakeAssignment(words[at]) || value.Contains('=')))
                        return $"\"{reader.Name}\" reads \"{value}\" as a variable assignment and expands '$' in it where the variable is used, as in $(shell …). {reader.Way}";
                    continue;
            }
            string reads = reader.Kind switch
            {
                CommandReaders.Kind.Code => $"\"{reader.Name}\" reads this code itself",
                CommandReaders.Kind.Remote => $"\"{reader.Name}\" sends this command line to the remote shell, which parses it again",
                _ => $"\"{reader.Name}\" reads this command line itself",
            };
            if (!IsPlain(value) || value.IndexOfAny(reader.Forbidden.ToCharArray()) >= 0)
                return $"{reads} and would interpret special characters or spaces in \"{value}\". {reader.Way}";
            if (reader.Quoted && !InsideQuotes(words[at], placeholder))
                return $"{reads}, and {placeholder} stands outside quotes in it, where even a plain name can be code. {reader.Way}";
            bool writtenWithFolder = shellMode && !(cmdShell && reader.Escapes) && placeholder is "{name}" or "{stem}"
                && words[at].StartsWith(placeholder, StringComparison.Ordinal);
            if (reader.Kind != CommandReaders.Kind.Code && value.StartsWith('-') && !writtenWithFolder)
                return $"\"{value}\" starts with '-', and \"{reader.Name}\" would pass it on as a word that a program can read as an option. " +
                    (reader.Kind == CommandReaders.Kind.Remote
                        ? "The remote command line reads it so too: only names that do not start with '-' can go there."
                        : "Use {file} (the full path), which never starts with '-'.");
            if (reader.Escapes && value.Contains('\\'))
                return $"\"{reader.Name}\" reads '\\' in \"{value}\" as an escape character. {reader.Way}";
        }
        return null;
    }

    /// <summary>Whether <paramref name="placeholder"/> stands inside single or double quotes of the code in
    /// <paramref name="word"/>; a backslash escapes the next character inside double quotes.</summary>
    private static bool InsideQuotes(string word, string placeholder)
    {
        int at = word.IndexOf(placeholder, StringComparison.Ordinal);
        char quote = '\0';
        for (int i = 0; i < at; i++)
        {
            char c = word[i];
            if (quote == '\0')
            {
                if (c is '\'' or '"') quote = c;
            }
            else if (c == '\\' && quote == '"') i++;
            else if (c == quote) quote = '\0';
        }
        return quote != '\0';
    }

    /// <summary>
    /// Why a name the line sends into a command's input cannot go there, or null (review round 5). A program that runs its
    /// input as code (sh, python, PowerShell's -Command -) would run the name as a command ("echo {name} | sh"), and xargs
    /// splits its input at blanks and quotes and reads backslashes as escapes, so only plain names without '\' go into it.
    /// </summary>
    private static string? FeedProblem(CommandReaders.ShellCommand command, IReadOnlyDictionary<string, string> values, string[] used)
    {
        if (command.Feed.Count == 0) return null;
        foreach (string placeholder in used)
        {
            if (!command.Feed.Any(text => text.Contains(placeholder, StringComparison.Ordinal))) continue;
            if (CommandReaders.StdinCodeReader(command.Words) is { } reader)
                return $"The line sends {placeholder} into \"{reader}\", which runs what it reads as code, so the name would run as a command. Pass the name to it as an argument instead.";
            string value = values[placeholder];
            if (CommandReaders.SplitsInput(command.Words) is { } splitter && (!IsPlain(value) || value.Contains('\\')))
                return $"The line sends {placeholder} into \"{splitter}\", which splits what it reads at spaces and quotes, so \"{value}\" would reach the command as other words. Use xargs -0 with names that end in NUL, or pass the name as an argument.";
        }
        return null;
    }

    /// <summary>
    /// On Windows, why a name cannot go into a command line, or null (review round 5). A program that reads its command
    /// line in the ANSI code page receives a character the code page lacks by best fit, and some arrive as ASCII
    /// punctuation or a space: "aʺ bʺ c.txt" reached perl as two arguments, and a name with U+02BC as Perl code.
    /// </summary>
    private static string? AnsiProblem(string[] used, IReadOnlyDictionary<string, string> values)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (string placeholder in used)
            foreach (char c in values[placeholder])
                if (AnsiCommandLine.BestFit(c) is char ascii && !char.IsAsciiLetterOrDigit(ascii) && ascii is not ('.' or '_' or '-'))
                    return $"This name holds '{c}', which programs that read their command line in the Windows code page receive as '{ascii}', so the command would change. Rename the item.";
        return null;
    }

    private static bool IsBatch(string program) =>
        program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlain(string value) => value.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '\\' or '/' or ':');

    /// <summary>
    /// A network (UNC) or <c>\\?\</c> folder (H-19): cmd.exe refuses such a current directory and runs in C:\Windows
    /// instead ("UNC paths are not supported"), and WSL and the other shells on the list may leave it too, so nothing they
    /// would run is started there: shell mode under cmd.exe, a batch file, or such a shell named as the program; Windows
    /// PowerShell and pwsh keep the folder. A name relative to the folder ({name}, {stem}, {ext}) is refused for every
    /// program, because a program can still start cmd.exe itself, out of FileCat's sight; {file} does not depend on the
    /// folder. Null elsewhere, and outside Windows.
    /// </summary>
    private static string? NetworkFolderProblem(string folder, bool cmdShellMode, string program, IReadOnlyCollection<string> used)
    {
        if (!OperatingSystem.IsWindows() || !(folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)))
            return null;
        string where = $"\"{folder}\" is a network (UNC) or \\\\?\\ folder";
        if (cmdShellMode)
            return $"{where}, where cmd.exe does not run: it would run the command in C:\\Windows instead. {NetworkFolderWayOut}";
        if (IsBatch(program))
            return $"{where}, and \"{Path.GetFileName(program)}\" is a batch file, which cmd.exe would run in C:\\Windows instead. {NetworkFolderWayOut}";
        if (IsShell(program) && Path.GetFileNameWithoutExtension(program).ToLowerInvariant() is not ("powershell" or "pwsh"))
            return $"{where}, which \"{Path.GetFileName(program)}\" does not keep: its command could run in another folder. {NetworkFolderWayOut}";
        if (used.Any(p => p is "{name}" or "{stem}" or "{ext}"))
            return $"{where}: use {{file}} (the full path) instead of {{name}}, {{stem}} or {{ext}}, which name files relative to a folder that a program, or a command processor it starts, could leave.";
        return null;
    }

    private static string? LengthProblem(ApplyInvocation run)
    {
        if (!OperatingSystem.IsWindows()) return null;
        int limit = ToolLauncher.CommandLineLimit(run.Executable);
        if (run.CommandLineLength <= limit) return null;
        return limit == ToolLauncher.WindowsCommandLineLimit
            ? "The command line would exceed Windows' limit of 32,767 characters."
            : "The command line would exceed the Windows command processor's available argument budget.";
    }

    private static string Substitute(string text, IReadOnlyDictionary<string, string> values, Func<string, string> quote)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '{')
            {
                int close = text.IndexOf('}', i);
                if (close > i && values.TryGetValue(text[i..(close + 1)], out var value))
                {
                    sb.Append(quote(value));
                    i = close + 1;
                    continue;
                }
            }
            sb.Append(text[i++]);
        }
        return sb.ToString();
    }

    /// <summary>How the invocation looks on a command line (for the preview; the launch passes the tokens as they are).</summary>
    public static string Display(string exe, IReadOnlyList<string> args) =>
        string.Join(" ", new[] { exe }.Concat(args).Select(a => a.Length == 0 || a.IndexOfAny([' ', '\t']) >= 0 ? "\"" + a + "\"" : a));
}

/// <summary>
/// Runs <see cref="JobRequest.Invocations"/> one after another, each in its item's folder, and records each exit code.
/// Output is captured (bounded) for per-item reports and failure reasons. A cancel stops before the next item and
/// leaves a running program to finish on its own.
/// </summary>
internal sealed class ApplyCommandExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    private const int OutputTail = JobCommandResult.StreamTailCharacterLimit;
    // Windows redirects through synchronous pipes. Their asynchronous reads can take longer to
    // finish on a busy thread pool, even when the direct process has already closed its writers.
    private static readonly TimeSpan OutputCloseGrace = TimeSpan.FromMilliseconds(OperatingSystem.IsWindows() ? 3_000 : 750);
    private sealed record RunResult(int? ExitCode, string Stdout, string Stderr,
        bool StdoutTruncated, bool StderrTruncated, bool OutputIncomplete);

    public override void Execute()
    {
        var runs = Job.Request.Invocations ?? throw new InvalidOperationException("The invocations are required.");
        int succeeded = 0, failed = 0;
        Job.AddTotals(runs.Count, 0);
        try
        {
            for (int i = 0; i < runs.Count; i++)
            {
                Job.Checkpoint();
                var run = runs[i];
                string path = run.Item.FileSystemPath ?? run.Item.Name;
                Job.SetCurrent(path);
                // Only the item's own folder: relative names, and a command's own relative paths, mean files there (H-19).
                if ((run.Problem ?? FolderProblem(run.WorkingDirectory)) is { } problem)
                {
                    failed++;
                    Job.ItemFailed();
                    Job.RootFailed(i);
                    Job.AddCommandResult(new JobCommandResult(path, null, "", "Not run; see issue.",
                        false, false, false));
                    Issue(IssueSeverity.Error, path, "Not run: " + problem, StepOutcome.Failed);
                    continue;
                }
                var result = RunOne(run);
                Job.AddCommandResult(new JobCommandResult(path, result.ExitCode, result.Stdout, result.Stderr,
                    result.StdoutTruncated, result.StderrTruncated, result.OutputIncomplete));
                if (result.ExitCode == 0)
                {
                    succeeded++;
                    Job.ItemDone();
                    Job.RootCompleted(i);
                }
                else
                {
                    failed++;
                    Job.ItemFailed();
                    Job.RootFailed(i);
                    string tail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
                    var lastLines = tail.Trim().Split('\n').Select(l => l.TrimEnd('\r'))
                        .Where(l => l.Length > 0).TakeLast(3);
                    string output = string.Join(" / ", lastLines);
                    Issue(IssueSeverity.Error, path, result.ExitCode is null
                        ? "The program could not be started: " + output
                        : $"The program ended with exit code {result.ExitCode}" + (output.Length > 0 ? ": " + output : "."), StepOutcome.Failed);
                }
            }
        }
        finally
        {
            string canceled = Job.IsCancellationRequested ? $"canceled after {succeeded + failed:N0} of {runs.Count:N0}; " : "";
            Job.SetSummary(canceled + (failed == 0 ? $"{succeeded:N0} succeeded" : $"{succeeded:N0} succeeded, {failed:N0} failed"));
        }
    }

    /// <summary>
    /// Why the item's folder cannot be the command's working folder: missing (renamed or removed after the review, perhaps
    /// by an earlier item's command), not a folder, or unreadable. Nothing then runs for the item; there is no fallback
    /// folder, where a relative name would mean another file (H-19). If the folder goes away after this check, the start
    /// itself fails: neither Windows nor .NET on Unix starts a program in another folder.
    /// </summary>
    internal static string? FolderProblem(string folder)
    {
        if (folder.Length == 0) return "The item has no folder to run the command in.";
        try
        {
            if ((File.GetAttributes(folder) & FileAttributes.Directory) == 0)
                return $"\"{folder}\", the item's folder, is not a folder now; the command runs only in the item's own folder.";
            return null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return $"The item's folder \"{folder}\" no longer exists; the command runs only in the item's own folder.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            return $"The item's folder \"{folder}\" cannot be read ({ex.Message.TrimEnd('.')}); the command runs only in the item's own folder.";
        }
    }

    private RunResult RunOne(ApplyInvocation run)
    {
        var psi = run.StartInfo();
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        Process process;
        try
        {
            process = ProgramStart.Start(psi) ?? throw new InvalidOperationException("No process was started.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            string message = ex.Message;
            bool truncated = message.Length > OutputTail;
            return new RunResult(null, "", truncated ? message[^OutputTail..] : message, false, truncated, false);
        }
        using (process)
        {
            // DataReceived builds an entire line before invoking the callback. A command that emits
            // no newline can therefore retain arbitrary output even though we keep only its tail.
            using var outputCancel = new CancellationTokenSource();
            var stdoutTail = new OutputTailCollector();
            var stderrTail = new OutputTailCollector();
            Task stdout = ReadOutputTailAsync(process.StandardOutput, stdoutTail, outputCancel.Token);
            Task stderr = ReadOutputTailAsync(process.StandardError, stderrTail, outputCancel.Token);
            // Programs that ask for input get end-of-file instead of waiting forever.
            process.StandardInput.Close();
            while (!process.WaitForExit(200))
            {
                if (Job.IsCancellationRequested)
                {
                    outputCancel.Cancel();
                    Issue(IssueSeverity.Warning, run.Item.FileSystemPath ?? run.Item.Name,
                        $"\"{Path.GetFileName(run.Executable)}\" was still running for this item when the job was canceled; it was left to finish.", StepOutcome.Skipped);
                    throw new OperationCanceledException();
                }
            }
            // A descendant can inherit the pipe after the command itself exits. Do not wait for
            // that descendant forever; a bounded tail is enough for the job's issue message.
            outputCancel.CancelAfter(OutputCloseGrace);
            bool drained = Task.WaitAll([stdout, stderr], OutputCloseGrace + TimeSpan.FromMilliseconds(250));
            if (!drained || outputCancel.IsCancellationRequested)
            {
                outputCancel.Cancel();
                Issue(IssueSeverity.Warning, run.Item.FileSystemPath ?? run.Item.Name,
                    "The program exited, but its output pipes stayed open; FileCat stopped collecting output.", StepOutcome.Skipped);
            }
            // A descendant can keep a pipe open after the direct process exits. Preserve bytes
            // already captured even if a reader has not completed at the cancellation deadline.
            return new RunResult(process.ExitCode, stdoutTail.Snapshot(), stderrTail.Snapshot(),
                stdoutTail.Truncated, stderrTail.Truncated, !drained || outputCancel.IsCancellationRequested);
        }
    }

    internal sealed class OutputTailCollector
    {
        private readonly object _gate = new();
        private readonly StringBuilder _tail = new(OutputTail);
        private bool _truncated;

        internal bool Truncated { get { lock (_gate) return _truncated; } }

        internal void Append(ReadOnlySpan<char> chars)
        {
            lock (_gate)
            {
                if (chars.Length >= OutputTail)
                {
                    _truncated |= _tail.Length > 0 || chars.Length > OutputTail;
                    _tail.Clear();
                    _tail.Append(chars[^OutputTail..]);
                    return;
                }
                int excess = _tail.Length + chars.Length - OutputTail;
                if (excess > 0)
                {
                    _truncated = true;
                    _tail.Remove(0, excess);
                }
                _tail.Append(chars);
            }
        }

        internal string Snapshot()
        {
            lock (_gate) return _tail.ToString();
        }
    }

    private static async Task ReadOutputTailAsync(StreamReader stream, OutputTailCollector tail, CancellationToken ct)
    {
        var buffer = new char[1024];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                tail.Append(buffer.AsSpan(0, read));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }
}
