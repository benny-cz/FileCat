using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.Tools;

namespace FileCat.Core.Tests;

/// <summary>
/// H-19 end to end: Run a command for each item in shell mode goes through the real shell (cmd.exe with its line passed
/// raw on Windows, /bin/sh elsewhere) and the real job executor into a probe program, which reports the arguments it
/// received as its C runtime split them and, on Windows, its raw command line, split here with CommandLineToArgvW as
/// programs that split their own command line (.NET, Python, Git's tools) do. Every value must arrive exactly, as one
/// argument. The probe only prints; the commands also contain only echo.
/// </summary>
public sealed class ApplyCommandShellEndToEndTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>
    /// The program that starts the probe: its own executable on Windows; elsewhere the dotnet host of the runtime running
    /// these tests, because an executable finds no runtime where .NET is not installed in a default folder.
    /// </summary>
    internal static string Probe => OperatingSystem.IsWindows()
        ? Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.exe")
        : Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet"));

    /// <summary>The probe's arguments before the values.</summary>
    internal static string[] ProbePrefix => OperatingSystem.IsWindows()
        ? ["--argv-probe"]
        : [Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.dll"), "--argv-probe"];

    /// <summary>The probe as the first words of a shell-mode command.</summary>
    private static string ProbeCommand => string.Join(" ", new[] { Probe }.Concat(ProbePrefix)
        .Select(word => OperatingSystem.IsWindows() ? word.StartsWith('-') ? word : "\"" + word + "\"" : ShellQuoting.QuotePosix(word))) + " ";

    /// <summary>The probe as a program-mode command, its program found as "probe".</summary>
    internal static string ProbeProgramCommand => "probe " + string.Join(" ", ProbePrefix.Select(word => "\"" + word + "\"")) + " ";

    private sealed record Case(string Label, string Template, ItemRef Item, string? Target, string[] Expected);

    private static readonly string[] HostileNames =
    [
        "a b.txt", "a&b.txt", "%PATH%.txt", "!OS!.txt", "a!OS!b.txt", "a^b.txt", "100%sure%.txt", "x&echo,PWNED&.txt",
        "semi;colon,comma=eq.txt", "it's `tick`.txt", "(paren) [bracket] {brace}.txt", "a%%b%c.txt", "%.txt", "^",
        "n\u00e1zev \u6587\u4ef6.txt", "x;echo PWNED;.txt", "$(echo PWNED).txt", "`echo PWNED`.txt", "a|b>c<d.txt",
        // No Windows file name holds a double quote, but a Linux one can (and the cmd.exe quoting must carry it anyway).
        "say \"hi\" & echo PWNED.txt",
        // COPY reads an unquoted '+' as joining files; cmd.exe drops a leading '@' from a command.
        "a+b.txt", "@at.txt",
    ];

    [Fact]
    public void Shell_mode_never_runs_a_program_from_the_items_folder()
    {
        // The command's first word names a real program on PATH (System32's where.exe, /bin/ls), and a planted one of that
        // name waits in the item's folder: cmd.exe looks there before PATH, and every shell looks there through a PATH
        // entry "." (given here). Only the real one may run.
        string folder = _dir.Dir("planted");
        File.WriteAllText(Path.Combine(folder, "item.txt"), "item");
        string marker = Path.Combine(folder, "planted.txt");
        string word = OperatingSystem.IsWindows() ? "where" : "ls";
        if (OperatingSystem.IsWindows()) File.WriteAllText(Path.Combine(folder, "where.bat"), "@echo planted>\"%~dp0planted.txt\"\r\n");
        else
        {
            File.WriteAllText(Path.Combine(folder, "ls"), "#!/bin/sh\necho planted > \"$(dirname \"$0\")/planted.txt\"\n");
            File.SetUnixFileMode(Path.Combine(folder, "ls"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(word + " {name}", ShellMode: true),
            [Item(Path.Combine(folder, "item.txt"))], null, ToolLauncher.ResolveExecutable));
        Assert.Null(row.Problem);
        void Run(ProcessStartInfo start)
        {
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            using var process = Process.Start(start)!;
            var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            string printed = process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(30_000));
            output.WriteLine(printed + stderr.GetAwaiter().GetResult());
        }
        // A start without the guard, and without the variable this host may set by itself: the planted program runs, so
        // this test can fail (C2 review: on a host that set NoDefaultCurrentDirectoryInExePath it could not).
        ProcessStartInfo Unguarded()
        {
            var start = row.StartInfo();
            start.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
            start.Environment["PATH"] = "." + Path.PathSeparator + start.Environment["PATH"];
            return start;
        }
        Run(Unguarded());
        Assert.True(File.Exists(marker), "Without the guard the planted program did not run, so this test could not fail.");
        File.Delete(marker);
        var guarded = Unguarded();
        ApplyInvocation.KeepProgramsOutOfTheFolder(guarded);
        Run(guarded);
        Assert.False(File.Exists(marker), "The program planted in the item's folder ran.");
    }

    [Fact]
    public async Task Shell_mode_runs_a_first_word_that_starts_with_at_as_written()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("cmd.exe's '@'."); return; }
        // Unquoted, cmd.exe drops a command's leading '@', so "@x.bat" ran x.bat (round 1, finding 2): both are on PATH here.
        string bin = _dir.Dir("at-bin"), folder = _dir.Dir("at-items");
        // The marker by its full path: cmd.exe sets %~dp0 to the current folder for a batch started by a quoted bare name.
        string ran = Path.Combine(bin, "ran.txt");
        File.WriteAllText(Path.Combine(bin, "x.bat"), $"@echo x>\"{ran}\"\r\n");
        File.WriteAllText(Path.Combine(bin, "@x.bat"), $"@echo at>\"{ran}\"\r\n");
        File.WriteAllText(Path.Combine(folder, "@x.bat"), "rem the item\r\n");
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("{name}", ShellMode: true),
            [Item(Path.Combine(folder, "@x.bat"))], null, ToolLauncher.ResolveExecutable));
        Assert.Null(row.Problem);
        var start = row.StartInfo();
        start.Environment["PATH"] = bin + Path.PathSeparator + start.Environment["PATH"];
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        string printed;
        using (var process = Process.Start(start)!)
        {
            var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            printed = process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(30_000));
            printed += await stderr;
        }
        output.WriteLine(start.Arguments + " / " + printed);
        Assert.Equal("at", File.ReadAllText(ran).Trim());
    }

    [Fact]
    public void Shell_mode_copy_of_a_name_with_plus_copies_that_one_file()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("COPY's '+' is cmd.exe's."); return; }
        // Unquoted, COPY would join the files "a" and "b.txt" into out\a and report one file copied.
        string folder = _dir.Dir("plus");
        Directory.CreateDirectory(Path.Combine(folder, "out"));
        File.WriteAllText(Path.Combine(folder, "a+b.txt"), "plus");
        File.WriteAllText(Path.Combine(folder, "a"), "A");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "B");
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("copy {name} out", ShellMode: true),
            [Item(Path.Combine(folder, "a+b.txt"))], null, ToolLauncher.ResolveExecutable));
        Assert.Null(row.Problem);
        var start = row.StartInfo();
        start.RedirectStandardOutput = true;
        using (var process = Process.Start(start)!)
        {
            output.WriteLine(process.StandardOutput.ReadToEnd());
            Assert.True(process.WaitForExit(30_000));
        }
        Assert.Equal("plus", File.ReadAllText(Path.Combine(folder, "out", "a+b.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "out", "a")));
    }

    [Fact]
    public async Task Shell_mode_values_reach_the_program_exactly_as_one_argument()
    {
        Assert.True(File.Exists(Probe), Probe);
        bool windows = OperatingSystem.IsWindows();
        char sep = Path.DirectorySeparatorChar;
        var cases = new List<Case>();

        string names = _dir.Dir("names");
        foreach (string name in HostileNames)
            cases.Add(new($"name {name}", ProbeCommand + "{name}", Item(Path.Combine(names, name)), null, [name]));
        // A leading '-' at the start of a word: written with its folder, before quoting, so it is part of a path.
        string dot = windows ? ".\\" : "./";
        cases.Add(new("name -a b.txt", ProbeCommand + "{name}", Item(Path.Combine(names, "-a b.txt")), null, [dot + "-a b.txt"]));
        cases.Add(new("name -rf", ProbeCommand + "{name}", Item(Path.Combine(names, "-rf")), null, [dot + "-rf"]));
        cases.Add(new("stem.ext -a b.txt", ProbeCommand + "{stem}.{ext}", Item(Path.Combine(names, "-a b.txt")), null, [dot + "-a b.txt"]));
        // cmd.exe expands %NAME% before it reads carets: neither a value's last '%' nor the command's own percent signs
        // around a value may name a variable (the command's own text arrives as written too).
        cases.Add(new("name a% before PATH%", ProbeCommand + "{name}PATH%", Item(Path.Combine(names, "a%")), null, ["a%PATH%"]));
        cases.Add(new("percent signs around OS", ProbeCommand + "%{name}%", Item(Path.Combine(names, "OS")), null, ["%OS%"]));

        // Full paths through a folder that starts with '%' after a space, and through %USERPROFILE%.
        string percent = _dir.Dir(Path.Combine("a b", "%x y"));
        string profile = _dir.Dir(Path.Combine("proj", "%USERPROFILE%"));
        var inPercent = Item(Path.Combine(percent, "item one.txt"));
        var inProfile = Item(Path.Combine(profile, "x.txt"));
        cases.Add(new("file dir target %x y", ProbeCommand + "{file} {dir} {target}", inPercent, percent,
            [inPercent.FileSystemPath!, percent, percent]));
        string share = windows ? @"\\srv\my share\" : _dir.Dir("my share") + "/";
        cases.Add(new("file dir share-root target", ProbeCommand + "{file} {dir} {target}", inProfile, share,
            [inProfile.FileSystemPath!, profile, share]));

        // A drive root (the root folder elsewhere): the item need not exist; the probe only prints there.
        string root = Path.GetPathRoot(_dir.Path)!;
        var inRoot = Item(Path.Combine(root, "h19 probe item.txt"));
        string otherRoot = windows ? @"D:\" : "/";
        cases.Add(new("file dir target in a root", ProbeCommand + "{file} {dir} {target}", inRoot, otherRoot,
            [Path.Combine(root, "h19 probe item.txt"), root, otherRoot]));
        cases.Add(new("dir+name in a root", ProbeCommand + "{dir}{name}", inRoot, null, [root + "h19 probe item.txt"]));
        // Two quoted values back to back are joined, not written as "a""b" (which programs read as a literal quote).
        cases.Add(new("dir+name in a quoted folder", ProbeCommand + "{dir}{name}", inPercent, null, [percent + "item one.txt"]));

        // Backslashes the template writes before a value's opening quote, and a drive or share root before them.
        string work = _dir.Dir("work");
        var myFile = Item(Path.Combine(work, "my file.txt"));
        cases.Add(new("dir sep stem.tmp", ProbeCommand + "{dir}" + sep + "{stem}.tmp", myFile, null, [work + sep + "my file.tmp"]));
        cases.Add(new("drive target sep stem.tmp", ProbeCommand + "{target}" + sep + "{stem}.tmp", myFile, otherRoot, [otherRoot + sep + "my file.tmp"]));
        cases.Add(new("share target sep stem.tmp", ProbeCommand + "{target}" + sep + "{stem}.tmp", myFile, share, [share + sep + "my file.tmp"]));

        // An empty value is an empty argument; a folder has no extension.
        var folderItem = ItemRef.ForFileSystemPath(_dir.Dir("folder item"), EntryKind.Directory);
        cases.Add(new("empty ext and index", ProbeCommand + "{ext} {index}", folderItem, null, ["", "1"]));

        var rows = new List<ApplyInvocation>();
        foreach (var c in cases)
        {
            var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(c.Template, ShellMode: true), [c.Item], c.Target, ToolLauncher.ResolveExecutable));
            Assert.True(row.Problem is null, c.Label + ": " + row.Problem);
            if (windows)
            {
                // The line is cmd.exe's own, passed raw: .NET's argument quoting would write each " as \" (H-19).
                Assert.Empty(row.Arguments);
                Assert.Equal("/d /v:off /s /c \"" + row.Display + "\"", row.RawArguments);
                Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), row.Executable);
            }
            else Assert.Equal(["-c", row.Display], row.Arguments);
            rows.Add(row);
        }

        // /bin/sh is dash on Debian and Ubuntu; macOS's is bash in its POSIX mode, which runs the same lines here too.
        var runs = new List<(string Shell, IReadOnlyList<ApplyInvocation> Rows)> { (windows ? "cmd.exe" : "/bin/sh", rows) };
        if (!windows && File.Exists("/bin/bash"))
            runs.Add(("bash --posix", rows.Select(r => r with { Executable = "/bin/bash", Arguments = ["--posix", "-c", r.Display] }).ToList()));
        foreach (var (shell, shellRows) in runs)
        {
            var results = await RunJobAsync(shellRows);
            Assert.Equal(cases.Count, results.Count);
            for (int i = 0; i < cases.Count; i++)
            {
                var c = cases[i];
                var r = results[i];
                output.WriteLine($"{shell} {c.Label}: {rows[i].Display}");
                Assert.True(r.ExitCode == 0, $"{shell} {c.Label}: exit {r.ExitCode}; {r.StandardErrorTail}");
                Assert.True(r.StandardErrorTail.Length == 0, $"{shell} {c.Label}: {r.StandardErrorTail}");
                var report = ProbeReport.Read(r.StandardOutputTail);
                Assert.Equal(c.Expected, report.Arguments);
                if (windows) Assert.Equal(c.Expected, report.ArgvW().Skip(2));
                Assert.Equal(Real(Path.GetDirectoryName(c.Item.FileSystemPath!)!), Real(report.Directory));
            }
        }
    }

    [Fact]
    public async Task An_item_whose_folder_is_gone_fails_and_nothing_runs_anywhere_else()
    {
        string gone = _dir.Dir("renamed later");
        string kept = _dir.Dir("kept");
        var items = new[] { Item(Path.Combine(gone, "a.txt")), Item(Path.Combine(kept, "b.txt")) };
        var shell = ApplyCommandPlanner.Plan(new ApplyCommandSpec(ProbeCommand + "{name}", ShellMode: true), items, null, ToolLauncher.ResolveExecutable);
        var direct = ApplyCommandPlanner.Plan(new ApplyCommandSpec(ProbeProgramCommand + "{name}"), items, null, _ => Probe);
        Assert.All(shell.Concat(direct), r => Assert.Null(r.Problem));
        // After the review, an earlier item's command (or anything else) removes the first item's folder.
        Directory.Delete(gone, recursive: true);

        var results = await RunJobAsync([shell[0], shell[1], direct[0], direct[1]]);
        foreach (int i in new[] { 0, 2 })
        {
            Assert.Null(results[i].ExitCode);
            Assert.Equal("", results[i].StandardOutputTail);
        }
        foreach (int i in new[] { 1, 3 })
        {
            Assert.Equal(0, results[i].ExitCode);
            Assert.Equal(Real(kept), Real(ProbeReport.Read(results[i].StandardOutputTail).Directory));
        }
        Assert.Equal(2, _lastJob!.Issues.Count(issue => issue.Severity == IssueSeverity.Error &&
            issue.Message.ToString().StartsWith("Not run: The item's folder", StringComparison.Ordinal) && issue.Message.ToString().Contains("no longer exists", StringComparison.Ordinal)));
        Assert.Equal("2 succeeded, 2 failed", _lastJob.Summary);
    }

    [Fact]
    public void Delayed_expansion_stays_off_where_something_turns_it_on()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe's delayed expansion.");
        string names = _dir.Dir("names");
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(ProbeCommand + "{name}", ShellMode: true),
            [Item(Path.Combine(names, "a!OS!b.txt"))], null, ToolLauncher.ResolveExecutable));
        Assert.Null(row.Problem);
        // The Registry's DelayedExpansion=1 is not changed on this machine (other cmd.exe processes read it); a /v:on before
        // the planned switches turns delayed expansion on in the same way, and the planned /v:off, which comes later, wins.
        var on = RunCommandProcessor("/v:on " + row.RawArguments, names);
        Assert.Equal(["a!OS!b.txt"], ProbeReport.Read(on).Arguments);
        // The control: without /v:off, delayed expansion would rewrite the name.
        var without = RunCommandProcessor("/v:on " + row.RawArguments!.Replace("/v:off ", "", StringComparison.Ordinal), names);
        Assert.Equal(["a" + Environment.GetEnvironmentVariable("OS") + "b.txt"], ProbeReport.Read(without).Arguments);
    }

    [Fact]
    public void QuoteCmd_values_reach_the_program_exactly_through_cmd()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe and CommandLineToArgvW.");
        // As name insertion and the shell services' display quoting write them: each value a word of its own.
        string[] values =
        [
            @"C:\a b\%x y", @"C:\proj\%USERPROFILE%\x.txt", @"C:\", @"\\srv\my share\", @"\\srv\share\", @".\-a b.txt",
            "a\"b c", "\"", "x\\\"y z", "end\\", "a\\\\\"b", "%", "%%", "!OS!", "a^b", "", "plain.txt", "x&echo,PWNED&.txt",
        ];
        string line = "\"" + Probe + "\" --argv-probe " + string.Join(" ", values.Select(ShellQuoting.QuoteCmd));
        var report = ProbeReport.Read(RunCommandProcessor("/d /v:off /s /c \"" + line + "\"", _dir.Path));
        Assert.Equal(values, report.Arguments);
        Assert.Equal(values, report.ArgvW().Skip(2));
    }

    private ItemRef Item(string path) => ItemRef.ForFileSystemPath(path, EntryKind.File);

    /// <summary>
    /// A folder as the system names it once its links are followed: the probe reports its working folder so, and on macOS
    /// the temporary folder /var/folders/… is /private/var/folders/… there (the final check on the Mac).
    /// </summary>
    private static string Real(string path) => OperatingSystem.IsWindows() ? path : UnixFiles.RealPath(path) ?? path;

    private Job? _lastJob;

    /// <summary>
    /// The results of a job over these rows. After a command ends, FileCat waits less than a second for the rest of its output
    /// and says in the result when that was not enough, as happens on a busy machine: such a row runs again. These commands
    /// start no other program that could hold the output open, so a result that stays incomplete is a fault.
    /// </summary>
    private async Task<IReadOnlyList<JobCommandResult>> RunJobAsync(IReadOnlyList<ApplyInvocation> rows)
    {
        var results = (await RunOnceAsync(rows)).ToList();
        var first = _lastJob;
        for (int attempt = 0; attempt < 5 && results.Exists(r => r.OutputIncomplete); attempt++)
        {
            int[] late = [.. Enumerable.Range(0, rows.Count).Where(i => results[i].OutputIncomplete)];
            var again = await RunOnceAsync([.. late.Select(i => rows[i])]);
            for (int i = 0; i < late.Length; i++) results[late[i]] = again[i];
        }
        _lastJob = first;
        Assert.DoesNotContain(results, r => r.OutputIncomplete);
        return results;
    }

    private async Task<IReadOnlyList<JobCommandResult>> RunOnceAsync(IReadOnlyList<ApplyInvocation> rows)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(_dir.Path, "journal"));
        var job = jobs.Submit(new JobRequest { Kind = JobKind.ApplyCommand, Sources = rows.Select(r => r.Item).ToList(), Invocations = rows });
        _lastJob = job;
        try
        {
            await Task.Factory.StartNew(() => { while (!job.State.IsFinished()) Thread.Sleep(10); }, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            job.Cancel();
            throw;
        }
        var results = job.ReadCommandResults(0, rows.Count);
        Assert.Equal(rows.Count, results.Count);
        return results;
    }

    /// <summary>Runs System32's cmd.exe with exactly these arguments, hidden, and returns what it printed.</summary>
    internal static string RunCommandProcessor(string arguments, string folder)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = arguments, WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("cmd.exe did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("cmd.exe did not finish: " + arguments);
        }
        Assert.True(stderr.Result.Length == 0, stderr.Result);
        return stdout.Result;
    }
}

/// <summary>One report of the argv probe (tests/FileCat.CoreCrashHarness/ArgvProbe.cs).</summary>
internal sealed record ProbeReport(string[] Arguments, string? CommandLine, string Directory)
{
    internal static ProbeReport Read(string output)
    {
        string line = Assert.Single(output.Split('\n').Select(l => l.TrimEnd('\r')), l => l.StartsWith("argv-probe:", StringComparison.Ordinal));
        return JsonSerializer.Deserialize<ProbeReport>(line["argv-probe:".Length..])!;
    }

    /// <summary>The raw command line as CommandLineToArgvW splits it: the program, the probe's marker, then the values.</summary>
    internal string[] ArgvW() => WindowsArgv.Split(CommandLine ?? throw new InvalidOperationException("No raw command line outside Windows."));
}

internal static partial class WindowsArgv
{
    internal static unsafe string[] Split(string commandLine)
    {
        nint list = CommandLineToArgv(commandLine, out int count);
        if (list == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var arguments = new string[count];
            for (int i = 0; i < count; i++) arguments[i] = new string(((char**)list)[i]);
            return arguments;
        }
        finally { LocalFree(list); }
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CommandLineToArgv(string commandLine, out int count);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LocalFree(nint memory);
}
