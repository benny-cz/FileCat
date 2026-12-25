using System.Runtime.InteropServices;
using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Tools;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.Tests;

public sealed class TerminalCommandTests
{
    [Fact]
    public void Actual_command_shell_passes_names_and_uses_the_captured_working_folder()
    {
        string folder = Path.Join(Path.GetTempPath(), "FileCat-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string expectedDirectoryIdentity = DirectoryIdentity(folder);
            bool windows = OperatingSystem.IsWindows();
            string probe = Path.Join(AppContext.BaseDirectory, windows ? "FileCat.CoreCrashHarness.exe" : "FileCat.CoreCrashHarness.dll");
            string shell = windows ? "cmd" : "posix";
            string program = windows ? ShellQuoting.Quote(probe, shell) :
                ShellQuoting.Quote(Path.GetFullPath(Path.Join(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet")), shell) +
                " " + ShellQuoting.Quote(probe, shell);
            string[] marked = ["-a b.txt", "a&s.txt", "!OS!.txt", "a^b.txt", "%PATH%.txt", "a%%b%c.txt", "it's `tick`.txt",
                "semi;colon,s.txt", "$(echo ARG).txt"];
            string inserted = "a%s b%%.txt";
            string prefix = program + " --argv-probe %f %s ";
            var input = new TerminalCommandLine();
            Assert.Null(input.Field.PasteLine(prefix));
            Assert.Null(input.InsertName(inserted));
            Assert.Null(input.Field.PasteLine(" %% %systemroot% > report.txt"));
            var (line, problem) = input.Expand("a b.txt", () => marked);
            Assert.Null(problem);
            using (var handoff = TerminalHandoff.Command(line, folder, wait: false, () => null))
                Assert.Equal(0, handoff.Run());
            using var report = ReadReport(folder);
            string[] expected = ["a b.txt", windows ? @".\-a b.txt" : "./-a b.txt", .. marked.Skip(1), inserted,
                "%", windows ? Environment.GetEnvironmentVariable("SystemRoot")! : "%systemroot%"];
            Assert.Equal(expected, report.RootElement.GetProperty("Arguments").EnumerateArray().Select(arg => arg.GetString()));
            string reportedDirectory = report.RootElement.GetProperty("Directory").GetString()!;
            Assert.Equal(expectedDirectoryIdentity, DirectoryIdentity(reportedDirectory));

            if (windows)
            {
                var concatenated = ShellQuoting.ExpandTerminalCommand(program + @" --argv-probe C:\x\%f > report.txt",
                    true, "a b.txt", [], [], TerminalHandoff.CommandLineLimit);
                Assert.Null(concatenated.Problem);
                using var handoff = TerminalHandoff.Command(concatenated.Line, folder, wait: false, () => null);
                Assert.Equal(0, handoff.Run());
                using var second = ReadReport(folder);
                Assert.Equal(@"C:\x\a b.txt", Assert.Single(second.RootElement.GetProperty("Arguments").EnumerateArray()).GetString());
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static JsonDocument ReadReport(string folder) =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(folder, "report.txt"))["argv-probe:".Length..]);

    private static string DirectoryIdentity(string path)
    {
        string? identity = OperatingSystem.IsWindows()
            ? new WindowsFileOperations().GetFileIdentity(path)
            : UnixFiles.Stat(path, followLinks: true)?.Identity.ToString();
        Assert.False(string.IsNullOrEmpty(identity));
        return identity!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rejects_unsafe_contexts_missing_inputs_controls_and_overflow(bool windows)
    {
        (string Line, string? Problem) Expand(string text, string? name = "a b.txt", string[]? marks = null, int limit = 80) =>
            ShellQuoting.ExpandTerminalCommand(text, windows, name, marks ?? ["foo", "bar"], [], limit);
        Assert.NotNull(Expand("tool \"%f\"").Problem);
        Assert.NotNull(Expand(windows ? "tool ^%f" : @"tool \%f").Problem);
        Assert.NotNull(Expand("tool p%s").Problem);
        Assert.NotNull(Expand("tool %s.txt").Problem);
        Assert.NotNull(Expand("tool %s", marks: []).Problem);
        Assert.NotNull(Expand("tool %f", name: null).Problem);
        Assert.NotNull(Expand("tool %f", "a\nb").Problem);
        Assert.NotNull(Expand("tool %f", "a b.txt", limit: 6).Problem);
        Assert.Equal("tool %systemroot% %files %s_ %F", Expand("tool %systemroot% %files %s_ %F").Line);
        int shellLimit = TerminalHandoff.CommandLineLimit;
        Assert.Null(Expand(new('a', shellLimit), limit: shellLimit).Problem);
        Assert.NotNull(Expand(new('a', shellLimit + 1), limit: shellLimit).Problem);
    }

    /// <summary>
    /// RC rehearsal, 18 December 2026: on Linux a typed <c>printf '%s\n'</c> showed as <c>printf '%s\\n'</c> while typed
    /// and in its review, so the review read as another command. A shell command shows '\' as itself on every desktop;
    /// the rendering stays injective (a typed <c>\u{202E}</c> differs from the character it names), and other fields keep
    /// escaping a Unix name's '\' (H-17).
    /// </summary>
    [Fact]
    public void A_shell_command_shows_its_backslashes_as_typed_and_stays_unambiguous()
    {
        var input = new TerminalCommandLine();
        Assert.Null(input.Field.PasteLine(@"printf '%s\n' a\b"));
        Assert.Equal(@"printf '%s\n' a\b", string.Concat(input.Field.Render(80).Runs.Select(run => run.Text)).TrimEnd());
        Assert.Equal(@"printf '%s\n' 'it'\''s'", TerminalText.FieldEvidence(@"printf '%s\n' 'it'\''s'", literalBackslash: true));
        Assert.Equal(@"\\u{75}{202E}", TerminalText.FieldEvidence(@"\u{202E}", literalBackslash: true));
        Assert.Equal(@"\u{202E}", TerminalText.FieldEvidence("\u202E", literalBackslash: true));
        Assert.Equal(OperatingSystem.IsWindows() ? @"a\b" : @"a\\b", TerminalText.FieldEvidence(@"a\b"));
        var rename = new TerminalTextField();
        Assert.Null(rename.PasteLine(@"a\b"));
        Assert.Equal(OperatingSystem.IsWindows() ? @"a\b" : @"a\\b", string.Concat(rename.Render(80).Runs.Select(run => run.Text)).TrimEnd());
    }

    [Fact]
    public void Editing_around_a_literal_name_does_not_expand_its_percent_tokens()
    {
        var input = new TerminalCommandLine();
        Assert.Null(input.Field.PasteLine("tool tail"));
        for (int i = 0; i < 4; i++) input.Field.Edit(new KeyChord("Left", KeyMods.None), null);
        Assert.Null(input.InsertName("a%s%%.txt"));
        Assert.Null(input.Field.PasteLine(" "));
        input.Field.Edit(new KeyChord("Home", KeyMods.None), null);
        Assert.Null(input.Field.PasteLine("new-"));
        var (line, problem) = input.Expand(null, () => throw new InvalidOperationException("The command did not use visible marks."));
        Assert.Null(problem);
        Assert.StartsWith("new-tool ", line);
        Assert.EndsWith(" tail", line);
        Assert.Contains(OperatingSystem.IsWindows() ? "^%" : "%s%%", line);
    }

    [Theory]
    [InlineData("\u001b[1;5A")]
    [InlineData("\u001bOA")]
    [InlineData("\u001b[[A")]
    [InlineData("á")]
    public void Acknowledgement_consumes_the_entire_key(string key)
    {
        var input = new Queue<byte>(System.Text.Encoding.UTF8.GetBytes(key + "q"));
        TerminalCommandInput.ConsumeKey(_ => input.Dequeue());
        Assert.Equal((byte)'q', Assert.Single(input));
    }

    [Fact]
    public void Configured_handlers_are_opt_in_and_an_ambiguous_match_is_refused()
    {
        string path = Path.Join(Path.GetTempPath(), "terminal-commands-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.False(TerminalCommandSettings.Read(path, out _).EnterToOpen);
            string executable = JsonSerializer.Serialize(TerminalHandoff.CommandShell);
            string rule = "{\"extension\":\".txt\",\"program\":" + executable + ",\"arguments\":[\"fixed\"]}";
            File.WriteAllText(path, "{\"enterToOpen\":true,\"waitAfterCommand\":false,\"openers\":[" + rule + "]}");
            var settings = TerminalCommandSettings.Read(path, out LocalizedText? problem);
            Assert.Null(problem);
            Assert.False(settings.WaitAfterCommand);
            Assert.Equal(["fixed"], settings.Match("a.TXT", out problem)!.Arguments);
            Assert.Null(problem);
            File.WriteAllText(path, "{\"enterToOpen\":true,\"openers\":[" + rule + "," + rule + "]}");
            Assert.Null(TerminalCommandSettings.Read(path, out _).Match("a.txt", out problem));
            Assert.Contains("More than one", problem);
        }
        finally { File.Delete(path); }
    }
}
