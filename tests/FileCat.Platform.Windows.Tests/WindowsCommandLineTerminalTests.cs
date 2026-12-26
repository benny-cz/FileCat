using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FileCat.Core.Tools;
using FileCat.Platform.Windows;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// H-19: the desktop command line, name insertion, Open terminal and the Windows Terminal model. No terminal window
/// opens: plans are checked without starting anything, and where a test runs a planned line it runs System32's cmd.exe
/// hidden, with redirected output and its input closed (so /K ends), and only echo, an echo-only batch file or the argv
/// probe. Windows Terminal itself is never started; its parsing is modelled from its source and checked here.
/// </summary>
public sealed class WindowsCommandLineTerminalTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filecat-h19-terminal-").FullName;

    public void Dispose()
    {
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(_root));
        Directory.Delete(_root, recursive: true);
    }

    private static string Probe => Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.exe");

    private const string FakeTerminal = @"C:\Program Files\WindowsApps\Owned.FakeTerminal\wt.exe";

    /// <summary>A computer with or without a registered Windows Terminal; programs found by name are owned fakes never started.</summary>
    private static WindowsShellServices.TerminalPrograms Programs(bool terminal) =>
        new(terminal ? FakeTerminal : null, null, (exe, _) => @"C:\Owned\Fake\" + exe);

    [Fact]
    public void The_model_splits_unescapes_and_rebuilds_as_Windows_Terminal_does()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("CommandLineToArgvW.");
        static string[][] Split(string arguments) => WindowsTerminalCommandLine.Commands(arguments).Select(c => c.ToArray()).ToArray();

        Assert.Equal([["wt.exe", "-d", @"C:\x y\", @"C:\Windows\system32\cmd.exe", "/K", "echo a"]],
            Split("-d \"C:\\x y\\\\\" \"C:\\Windows\\system32\\cmd.exe\" /K \"echo a\""));
        // Every ';' that no backslash precedes starts another command, inside quotes too (they are gone after the split).
        Assert.Equal([["wt.exe", "a"], ["wt.exe", "b"]], Split("a;b"));
        Assert.Equal([["wt.exe", "a"], ["wt.exe", "b"]], Split("\"a;b\""));
        Assert.Equal([["wt.exe", "git", "pull"], ["wt.exe", "git", "status"]], Split("git pull; git status"));
        Assert.Equal([["wt.exe"], ["wt.exe", "a"]], Split(";a"));
        Assert.Equal([["wt.exe", "a"], ["wt.exe"]], Split("a;"));
        Assert.Equal([["wt.exe", "a"], ["wt.exe"], ["wt.exe", "b"]], Split("a;;b"));
        // \; is no delimiter, and becomes ';'; a backslash before it is no escape of the escape.
        Assert.Equal([["wt.exe", "a;b"]], Split("a\\;b"));
        Assert.Equal([["wt.exe", "a\\;b"]], Split("a\\\\;b"));
        Assert.Equal([["wt.exe", ";"]], Split("\\;"));
        Assert.Equal([["wt.exe", ""]], Split("\"\""));

        // The rebuild quotes only arguments that hold a space, and escapes nothing.
        Assert.Equal("notepad x&del,y.doc&.txt", WindowsTerminalCommandLine.Rebuild(["notepad", "x&del,y.doc&.txt"]));
        Assert.Equal("cmd /K \"echo \"a b\"\"", WindowsTerminalCommandLine.Rebuild(["cmd", "/K", "echo \"a b\""]));
        Assert.Equal("x\ty", WindowsTerminalCommandLine.Rebuild(["x\ty"]));

        var tab = WindowsTerminalCommandLine.NewTab(["wt.exe", "-d", @"C:\work", "cmd.exe", "/K", "echo %OS%"]);
        Assert.NotNull(tab);
        Assert.Equal(@"C:\work", tab.Value.Folder);
        Assert.Equal("cmd.exe /K \"echo %OS%\"", tab.Value.CommandLine);
        Assert.Equal("cmd.exe /K \"echo " + Environment.GetEnvironmentVariable("OS") + "\"", tab.Value.Expanded);
        Assert.Null(WindowsTerminalCommandLine.NewTab(["wt.exe", "new-tab", "cmd.exe"]));

        // The argument encoding is CommandLineToArgvW's inverse.
        foreach (string value in new[] { "", "a", "a b", @"C:\", @"C:\a b\", "a\"b", "a\\\"b", "end\\\\", "\\\\srv\\my share\\" })
            Assert.Equal(["x", value], ProcessIdentity.Arguments("x " + WindowsTerminalCommandLine.QuoteArgument(value))!);
    }

    [Theory]
    [InlineData("git pull; git status", "split the line at ';'")]
    [InlineData("echo a\\;b", "read \\; as ;")]
    [InlineData("echo %OS%", "expand its %variables%")]
    [InlineData("echo ;", "split the line at ';'")]
    public void Under_wt_a_line_the_model_would_change_is_refused(string line, string why)
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows Terminal.");
        var ex = Assert.Throws<IOException>(() => WindowsShellServices.CommandLineStartInfo(_root, line, "wt", Programs(terminal: true)));
        Assert.Contains(why, ex.Message);
        Assert.Contains("\"auto\" or \"cmd\"", ex.Message);
        // auto and cmd start cmd.exe directly, where the same line runs as typed.
        foreach (string shell in new[] { "auto", "cmd" })
        {
            var start = WindowsShellServices.CommandLineStartInfo(_root, line, shell, Programs(terminal: true));
            Assert.Equal(WindowsShellServices.SystemCommandProcessor, start.FileName);
            Assert.Equal("/D /V:OFF /S /K \"" + line + "\"", start.Arguments);
        }
    }

    [Fact]
    public void Under_wt_a_folder_with_a_semicolon_is_refused_and_unchanged_lines_pass()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows Terminal.");
        string semicolon = Directory.CreateDirectory(Path.Combine(_root, "a;b")).FullName;
        var ex = Assert.Throws<IOException>(() => WindowsShellServices.CommandLineStartInfo(semicolon, "dir", "wt", Programs(terminal: true)));
        Assert.Contains("as the start of another command", ex.Message);
        string escaped = Directory.CreateDirectory(Path.Combine(_root, ";x")).FullName; // its path holds "\;"
        Assert.Throws<IOException>(() => WindowsShellServices.CommandLineStartInfo(escaped, "dir", "wt", Programs(terminal: true)));

        foreach (string line in new[] { "dir", "notepad \"x&del,y.doc&.txt\"", "\"my tool.bat\" \"a b.txt\"", "echo \"C:\\a b\"\\^%\"x y\"", "cd ..", "echo a\tb" })
        {
            var start = WindowsShellServices.CommandLineStartInfo(_root, line, "wt", Programs(terminal: true));
            Assert.Equal(@"C:\Owned\Fake\wt.exe", start.FileName);
            Assert.Equal(_root, start.WorkingDirectory);
            var tab = WindowsTerminalCommandLine.NewTab(Assert.Single(WindowsTerminalCommandLine.Commands(start.Arguments)))!.Value;
            Assert.Equal(_root, tab.Folder);
            Assert.Equal(WindowsShellServices.SystemCommandProcessor + " " + WindowsShellServices.CommandProcessorArguments(line), tab.Expanded);
        }
    }

    [Fact]
    public void The_command_line_is_refused_in_a_share_and_a_long_path_folder_where_cmd_would_run_it()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("UNC and \\\\?\\ folders are Windows'.");
        string[] folders = [@"\\?\" + _root, @"\\localhost\C$\Users", @"\\srv\share\work", @"\\?\UNC\srv\share\work"];
        foreach (string folder in folders)
        {
            foreach (var (shell, terminal) in new[] { ("auto", true), ("auto", false), ("cmd", true), ("wt", true) })
            {
                var ex = Assert.Throws<IOException>(() => WindowsShellServices.CommandLineStartInfo(folder, "del *.tmp", shell, Programs(terminal)));
                Assert.Contains("C:\\Windows", ex.Message);
            }
            // PowerShell keeps such a folder.
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                WindowsShellServices.CommandLineStartInfo(folder, "Get-ChildItem", "powershell", Programs(true)).FileName);
            Assert.Equal(@"C:\Owned\Fake\pwsh.exe", WindowsShellServices.CommandLineStartInfo(folder, "Get-ChildItem", "pwsh", Programs(true)).FileName);
            // Open terminal: cmd.exe refused there; PowerShell, pwsh and Windows Terminal's own shell open (the last is a Check).
            Assert.Contains("C:\\Windows", Assert.Throws<IOException>(() => WindowsShellServices.OpenTerminalStartInfo(folder, "cmd", Programs(true))).Message);
            Assert.Equal(FakeTerminal, WindowsShellServices.OpenTerminalStartInfo(folder, "auto", Programs(true)).FileName);
            Assert.EndsWith("powershell.exe", WindowsShellServices.OpenTerminalStartInfo(folder, "auto", Programs(false)).FileName);
        }
    }

    [Fact]
    public void Open_terminal_refuses_a_folder_with_a_semicolon_under_Windows_Terminal()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows Terminal.");
        string folder = Directory.CreateDirectory(Path.Combine(_root, "a;b")).FullName;
        string calc = Directory.CreateDirectory(Path.Combine(_root, "a;calc")).FullName;
        foreach (string semicolon in new[] { folder, calc })
        {
            foreach (string shell in new[] { "auto", "wt" })
            {
                var ex = Assert.Throws<IOException>(() => WindowsShellServices.OpenTerminalStartInfo(semicolon, shell, Programs(terminal: true)));
                Assert.Contains("reads ';' as the start of another command", ex.Message);
            }
        }
        // Without a registered Windows Terminal, "auto" is PowerShell; cmd opens there as well.
        Assert.EndsWith("powershell.exe", WindowsShellServices.OpenTerminalStartInfo(folder, "auto", Programs(terminal: false)).FileName);
        Assert.Equal(WindowsShellServices.SystemCommandProcessor, WindowsShellServices.OpenTerminalStartInfo(folder, "cmd", Programs(true)).FileName);
        // An ordinary folder still opens in Windows Terminal, with the folder exactly as named.
        string plain = Directory.CreateDirectory(Path.Combine(_root, "plain folder")).FullName + "\\";
        var start = WindowsShellServices.OpenTerminalStartInfo(plain, "auto", Programs(terminal: true));
        Assert.Equal(FakeTerminal, start.FileName);
        Assert.Equal(["wt.exe", "-d", plain], Assert.Single(WindowsTerminalCommandLine.Commands(start.Arguments)));
    }

    [Fact]
    public void With_auto_and_Windows_Terminal_registered_an_inserted_name_runs_nothing_else()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe.");
        const string name = "x&echo,PWNED&.txt";
        string inserted = ShellQuoting.QuoteForCommandLine(name, "auto", relativeName: true);
        string line = "echo " + inserted;
        var start = WindowsShellServices.CommandLineStartInfo(_root, line, "auto", Programs(terminal: true));
        Assert.Equal(WindowsShellServices.SystemCommandProcessor, start.FileName);
        var direct = Run(start.FileName, start.Arguments, _root);
        // The same line through Windows Terminal (the "wt" setting), as the model says Windows Terminal would start it.
        var viaTerminal = WindowsShellServices.CommandLineStartInfo(_root, line, "wt", Programs(terminal: true));
        var tab = WindowsTerminalCommandLine.NewTab(Assert.Single(WindowsTerminalCommandLine.Commands(viaTerminal.Arguments)))!.Value;
        string program = WindowsShellServices.SystemCommandProcessor;
        Assert.StartsWith(program + " ", tab.Expanded);
        var modelled = Run(program, tab.Expanded![(program.Length + 1)..], _root);
        foreach (var (stdout, stderr) in new[] { direct, modelled })
        {
            Assert.Equal("", stderr);
            Assert.Equal(["\"" + name + "\""], Printed(stdout));
        }
        // The control: a name that lost its quotes, as Windows Terminal's rebuild dropped them on the old route, runs its
        // second command (cut before the trailing ".txt", which cmd.exe would try to start as a program).
        var old = Run(program, "/D /K echo " + name[..^"&.txt".Length], _root);
        Assert.Equal(["x", "PWNED"], Printed(old.Stdout));
    }

    [Fact]
    public void The_command_line_runs_a_quoted_batch_file_with_one_argument()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe.");
        File.WriteAllText(Path.Combine(_root, "my tool.bat"), "@echo off\r\necho batch=[%~nx0] one=[%~1] two=[%~2]\r\n", Encoding.ASCII);
        File.WriteAllText(Path.Combine(_root, "my.bat"), "@echo off\r\necho decoy=[%*]\r\n", Encoding.ASCII);
        string line = ShellQuoting.QuoteForCommandLine("my tool.bat", "cmd", true) + " " + ShellQuoting.QuoteForCommandLine("a b.txt", "cmd", true);
        Assert.Equal("\"my tool.bat\" \"a b.txt\"", line);
        foreach (string shell in new[] { "auto", "cmd" })
        {
            var start = WindowsShellServices.CommandLineStartInfo(_root, line, shell, Programs(true));
            var (stdout, stderr) = Run(start.FileName, start.Arguments, _root);
            Assert.Equal("", stderr);
            Assert.Equal(["batch=[my tool.bat] one=[a b.txt] two=[]"], Printed(stdout));
        }
        // The control: without /S, cmd.exe's old rule strips the first and last quote and runs my.bat from this folder.
        Assert.Contains("decoy=[tool.bat\" \"a b.txt]", Printed(Run(WindowsShellServices.SystemCommandProcessor, "/D /K " + line, _root).Stdout));
    }

    [Fact]
    public void An_inserted_name_arrives_unchanged_with_delayed_expansion_on()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe.");
        string line = "\"" + Probe + "\" --argv-probe " + ShellQuoting.QuoteForCommandLine("a!OS!b.txt", "auto", true);
        var start = WindowsShellServices.CommandLineStartInfo(_root, line, "auto", Programs(true));
        // The Registry's DelayedExpansion is left alone (other cmd.exe processes read it): /V:ON before the planned
        // switches turns it on the same way, and the planned /V:OFF comes later and wins.
        Assert.Equal(["a!OS!b.txt"], Report(Run(start.FileName, "/V:ON " + start.Arguments, _root).Stdout).Arguments);
        // The control: without /V:OFF, the name is rewritten.
        string without = start.Arguments.Replace("/V:OFF ", "", StringComparison.Ordinal);
        Assert.Equal(["a" + Environment.GetEnvironmentVariable("OS") + "b.txt"], Report(Run(start.FileName, "/V:ON " + without, _root).Stdout).Arguments);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("cmd")]
    [InlineData("wt")]
    public void Name_insertion_and_QuoteForDisplay_pass_the_quoting_tests(string shell)
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("cmd.exe and CommandLineToArgvW.");
        Assert.True(File.Exists(Probe), Probe);
        // Names as the panel inserts them (relative), full paths (as Shift inserts them, and as display quoting shows them).
        (string Value, bool Relative, string Expected)[] cases =
        [
            ("a b.txt", true, "a b.txt"), ("a&b.txt", true, "a&b.txt"), ("%PATH%.txt", true, "%PATH%.txt"), ("!OS!.txt", true, "!OS!.txt"),
            ("a^b.txt", true, "a^b.txt"), ("-a b.txt", true, ".\\-a b.txt"), ("-rf", true, ".\\-rf"), ("x&echo,PWNED&.txt", true, "x&echo,PWNED&.txt"),
            ("100%sure%.txt", true, "100%sure%.txt"), ("it's (1) `x`.txt", true, "it's (1) `x`.txt"), ("n\u00e1zev \u6587\u4ef6.txt", true, "n\u00e1zev \u6587\u4ef6.txt"),
            (@"C:\a b\%x y", false, @"C:\a b\%x y"), (@"C:\proj\%USERPROFILE%\x.txt", false, @"C:\proj\%USERPROFILE%\x.txt"), (@"C:\", false, @"C:\"),
            (@"\\srv\my share\", false, @"\\srv\my share\"), (@"C:\-dash\x.txt", false, @"C:\-dash\x.txt"),
        ];
        string inserted = string.Join(" ", cases.Select(c => ShellQuoting.QuoteForCommandLine(c.Value, shell, c.Relative)));
        string displayed = string.Join(" ", cases.Where(c => !c.Relative).Select(c => WindowsShellServices.QuoteForDisplay(c.Value)));
        foreach (var (line, expected) in new[]
                 {
                     ("\"" + Probe + "\" --argv-probe " + inserted, cases.Select(c => c.Expected).ToArray()),
                     ("\"" + Probe + "\" --argv-probe " + displayed, cases.Where(c => !c.Relative).Select(c => c.Value).ToArray()),
                 })
        {
            var start = WindowsShellServices.CommandLineStartInfo(_root, line, shell, Programs(true));
            string program = WindowsShellServices.SystemCommandProcessor, arguments = start.Arguments;
            if (shell == "wt")
            {
                // What Windows Terminal would start, by the model; then that command line through the real cmd.exe.
                string started = WindowsTerminalCommandLine.NewTab(Assert.Single(WindowsTerminalCommandLine.Commands(start.Arguments)))!.Value.Expanded!;
                arguments = started[(program.Length + 1)..];
            }
            else Assert.Equal(program, start.FileName);
            var (stdout, stderr) = Run(program, arguments, _root);
            Assert.Equal("", stderr);
            var report = Report(stdout);
            Assert.Equal(expected, report.Arguments);
            Assert.Equal(expected, ProcessIdentity.Arguments(report.CommandLine)!.Skip(2));
        }
    }

    private sealed record ProbeReport(string[] Arguments, string CommandLine, string Directory);

    private static ProbeReport Report(string stdout) =>
        JsonSerializer.Deserialize<ProbeReport>(Assert.Single(Lines(stdout), l => l.StartsWith("argv-probe:", StringComparison.Ordinal))["argv-probe:".Length..])!;

    private static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.TrimEnd('\r'));

    /// <summary>What the line printed: every non-empty line but the prompt cmd.exe /K shows before reading its closed input.</summary>
    private static string[] Printed(string stdout) => Lines(stdout).Where(l => l.Length > 0 && !l.EndsWith('>')).ToArray();

    /// <summary>Runs <paramref name="program"/> hidden with exactly <paramref name="arguments"/>, its input closed.</summary>
    private static (string Stdout, string Stderr) Run(string program, string arguments, string folder)
    {
        Assert.Equal(WindowsShellServices.SystemCommandProcessor, program); // only System32's cmd.exe is started here
        var start = new ProcessStartInfo(program)
        {
            Arguments = arguments, WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // As on an ordinary desktop, cmd.exe looks for a command in its current folder first; some hosts (this test
        // session's among them) turn that off for their children with this variable.
        start.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("cmd.exe did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("cmd.exe did not finish: " + arguments);
        }
        return (stdout.Result, stderr.Result);
    }
}
