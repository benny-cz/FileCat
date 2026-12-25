extern alias tool;

using System.Text.Json;
using System.Text.RegularExpressions;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>
/// The native programs of this system in a start that they refuse (<c>docs/design/localization/TESTS.md</c> §11.3): each is
/// compiled from the product's source, with its texts in the test languages, into a folder from which it does nothing else.
/// </summary>
public sealed partial class NativeTextTests(NativeTextTests.Programs programs) : IClassFixture<NativeTextTests.Programs>
{
    // MB_OK, MB_ICONERROR and MB_TOPMOST; MB_RIGHT and MB_RTLREADING.
    private const int Box = 0x40010, RightToLeft = 0x180000;

    [Fact]
    public void Refusal_is_in_the_selected_language()
    {
        foreach (var program in programs.All)
        {
            Assert.Equal("en", LanguageOf(program));
            foreach (string language in new[] { "en", "qps-ploc", "qps-ploca" })
                foreach (string[] option in new string[][] { ["--ui-language", language], ["--ui-language=" + language] })
                    Assert.Equal(language, LanguageOf(program, [.. program.Before, .. option]));
        }
    }

    [Fact]
    public void Unknown_language_gives_English()
    {
        foreach (var program in programs.All)
            foreach (string[] option in new string[][] { ["--ui-language", "xx"], ["--ui-language=QPS-PLOC"], ["--ui-language", ""], ["--ui-language"], ["--ui-languages", "qps-ploc"] })
                Assert.Equal("en", LanguageOf(program, [.. program.Before, .. option]));
    }

    [Fact]
    public void Placeholders_are_filled_and_a_short_buffer_cuts_at_a_character()
    {
        // The launcher names the program that is not there, whatever its folder is called.
        if (OperatingSystem.IsWindows())
        {
            var launcher = programs.All.First(p => p.Area == "AdminLauncher");
            string folder = Directory.CreateDirectory(Path.Combine(programs.Folder, "Žluť {1} 日本 😀")).FullName;
            string copy = Path.Combine(folder, Path.GetFileName(launcher.Path));
            File.Copy(launcher.Path, copy, overwrite: true);
            foreach (string language in new[] { "en", "qps-ploc" })
                Assert.Equal($"{Box:X}\t{programs.Shown(launcher.Area, "FileCatCouldNotStartPathAs", language, Path.Combine(folder, "FileCat.exe"), "2")}\r\n",
                    NativeCompiler.Run(copy, ["--ui-language", language]).ErrorText);
        }

        string text = programs.CutText, whole = text.Replace("{path}", "C:\\Ž", StringComparison.Ordinal);
        string[] items = NativeCompiler.Run(programs.Cut, ["format", "C:\\Ž"]).Text.Split('\0')[..^1];
        Assert.Equal((Units(whole) + 2) * 2, items.Length);
        for (int capacity = 1; capacity <= items.Length / 2; capacity++)
        {
            string shown = items[capacity * 2 - 1];
            Assert.Equal($"{Units(shown)}", items[capacity * 2 - 2]);
            // The longest start of the text that ends between two characters and leaves room for the terminator.
            Assert.StartsWith(shown, whole, StringComparison.Ordinal);
            int next = shown.Length == whole.Length ? 0 : Units(whole.Substring(shown.Length, char.IsHighSurrogate(whole[shown.Length]) ? 2 : 1));
            Assert.True(Units(shown) < capacity && (next == 0 || Units(shown) + next >= capacity), $"{capacity}: {shown}");
        }

        static int Units(string text) => OperatingSystem.IsWindows() ? text.Length : System.Text.Encoding.UTF8.GetByteCount(text);
    }

    [Fact]
    public void Right_to_left_language_adds_the_two_message_box_flags()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only programs of Windows show a message box.");

        var boxes = programs.All.Where(p => !p.IsConsole).ToList();
        Assert.Equal(["AdminLauncher", "HelperBootstrap"], boxes.Select(p => p.Area));
        foreach (var program in boxes)
            foreach (string language in new[] { "en", "qps-ploc", "qps-plocm" })
            {
                string[] line = Error(program, [.. program.Before, "--ui-language", language]).Split('\t', 2);
                Assert.Equal(language == "qps-plocm" ? Box | RightToLeft : Box, Convert.ToInt32(line[0], 16));
                Assert.Equal(language, LanguageOf(program, line[1]));
            }
    }

    [Fact]
    public void Console_launcher_prints_English_for_a_right_to_left_language()
    {
        var consoles = programs.All.Where(p => p.IsConsole).ToList();
        Assert.Single(consoles);
        foreach (var program in consoles) Assert.Equal("en", LanguageOf(program, "--ui-language", "qps-plocm"));
    }

    [Fact]
    public void Console_launcher_prints_English_where_the_encoding_lacks_the_letters()
    {
        foreach (var program in programs.All.Where(p => p.IsConsole))
        {
            string error = OperatingSystem.IsWindows()
                ? NativeCompiler.RunLine(CommandProcessor, OnConsole(437, program, "--ui-language qps-ploc")).ErrorText
                : NativeCompiler.Run(program.Path, ["--ui-language", "qps-ploc"], ("LANG", "de_DE.ISO-8859-1")).ErrorText;
            Assert.Equal("en", LanguageOf(program, error));
        }
    }

    [Fact]
    public void Native_and_managed_slots_agree()
    {
        // The table is written by hand: what each command line is, and what each side has to make of it.
        var rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "native", "arguments.tsv")).Skip(1).Select(l => l.Split('\t'))
            .Select(c => (Role: c[0], Line: c[1], Arguments: JsonSerializer.Deserialize<string[]>(c[2])!, Language: c[3], Forwarded: JsonSerializer.Deserialize<string[]>(c[4])!)).ToList();
        Assert.Equal(["console", "helper", "launcher", "worker"], rows.Select(r => r.Role).Distinct().Order(StringComparer.Ordinal));
        Assert.All(rows.Where(r => r.Role == "worker"), r => Assert.Equal(r.Arguments, r.Forwarded));

        foreach (var row in rows)
        {
            // The launchers get what the C runtime makes of the line, and so does the FileCat to which they hand it as it stands. The
            // helper's entry splits it with a function of Windows and hands the result over.
            if (OperatingSystem.IsWindows())
            {
                string[] items = NativeCompiler.RunLine(programs.Arguments, row.Line).Text.Split('\0')[..^1];
                int count = int.Parse(items[0]), other = int.Parse(items[count + 1]);
                Assert.Equal(row.Arguments, row.Role == "helper" ? items[(count + 2)..] : items[1..(count + 1)]);
                Assert.Equal(count + other + 2, items.Length);
            }

            int slot = row.Role == "helper" ? 4 : 0;
            string[] added = row.Role == "console" ? ["--elevated"] : [];
            var (id, remaining, _) = LanguageArguments.Take([.. row.Arguments, .. added], slot);
            Assert.Equal([.. row.Forwarded, .. added], remaining);
            Assert.True((programs.Languages.Contains(id) ? id : "en") == row.Language, $"The managed program reads {id} from {row.Line}");

            foreach (var program in programs.All.Where(p => p.Area == (OperatingSystem.IsWindows()
                         ? row.Role switch { "helper" => "HelperBootstrap", "console" => "TerminalAdminWindows", _ => "AdminLauncher" }
                         : row.Role == "helper" ? "" : "TerminalAdminUnix")))
            {
                string error = !OperatingSystem.IsWindows() ? Error(program, row.Arguments)
                    : NativeCompiler.RunLine(program.IsConsole ? CommandProcessor : program.Path, program.IsConsole ? OnConsole(65001, program, row.Line) : row.Line).ErrorText;
                string expected = program.IsConsole && row.Language == "qps-plocm" ? "en" : row.Language;
                Assert.True(LanguageOf(program, error) == expected, $"{program.Area} is not in {expected} for {row.Line}: {error}");
            }
        }
    }

    private static string CommandProcessor => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    /// <summary>Starts a console program in a console with a code page. Its output is in a pipe, which gets the text in that code page.</summary>
    private static string OnConsole(int codePage, NativeProgram program, string line) => $"/d /s /c \"chcp {codePage} >nul & \"{program.Path}\" {line}\"";

    private static string Error(NativeProgram program, params string[] arguments)
    {
        var run = !program.IsConsole ? NativeCompiler.Run(program.Path, arguments)
            : OperatingSystem.IsWindows() ? NativeCompiler.RunLine(CommandProcessor, OnConsole(65001, program, string.Join(' ', arguments.Select(a => a.Length == 0 ? "\"\"" : a))))
            : NativeCompiler.Run(program.Path, arguments, ("LANG", "C.UTF-8"));
        Assert.Equal(program.Refused, run.ExitCode);
        Assert.Empty(run.Output);
        return run.ErrorText;
    }

    private string LanguageOf(NativeProgram program, params string[] arguments) => LanguageOf(program, Error(program, arguments));

    /// <summary>The language of the refusal that a program wrote.</summary>
    private string LanguageOf(NativeProgram program, string error)
    {
        string text = program.IsConsole ? error : error[(error.IndexOf('\t', StringComparison.Ordinal) + 1)..];
        var found = programs.Languages.Where(l => program.Refusals.Any(r => text.TrimEnd('\r', '\n') == programs.Shown(program.Area, r, l, program.Values))).ToList();
        Assert.True(found.Count == 1, $"{program.Area} wrote what is no refusal of this start: {error}");
        return found[0];
    }

    /// <summary>One native program of this system.</summary>
    /// <param name="Before">The arguments before the place of the language.</param>
    /// <param name="Refused">Its exit code.</param>
    /// <param name="Refusals">The messages that a start from this folder can end with.</param>
    /// <param name="Values">What stands for their placeholders.</param>
    internal sealed record NativeProgram(string Area, string Path, bool IsConsole, string[] Before, int Refused, string[] Refusals, string[] Values);

    /// <summary>The programs, compiled once for all tests.</summary>
    public sealed partial class Programs : IDisposable
    {
        private readonly FixtureRepository _files = new();
        private readonly SourceSet _set = SourceSet.Read(new Repository(NativeCompiler.Root), c => c == NativeVerb.Component, new Findings());

        public Programs()
        {
            Folder = Directory.CreateDirectory(_files.Full("native programs")).FullName;
            All = OperatingSystem.IsWindows()
                ?
                [
                    ForWindows("AdminLauncher", "src/FileCat.App/Windows/AdministratorLauncher.cpp", [], 2, "FileCatCouldNotStartPathAs"),
                    ForWindows("HelperBootstrap", "src/FileCat.PrivilegedHost/NativeBootstrap.cpp", ["--plan", "C:\\plan", "--sha256", "00ff"], 2, "AdministratorHelperRunsOnlyFromInstalled"),
                    ForWindows("TerminalAdminWindows", "src/FileCat.Terminal.WindowsHost/Windows/TerminalAdministratorLauncher.cpp", [], 65, "AdministratorInspectionNeedsProtectedPerMachine"),
                ]
                : [ForUnix("src/FileCat.Terminal.UnixHost/TerminalAdministratorLauncher.c")];

            // A small program for each question that no refused start answers.
            _files.RemoveCatalogs();
            _files.WriteMessages($$""" "Cut": { "text": "{{CutText}}", "role": "native", "note": "A path.", "args": { "path": "path" } } """,
                NativeVerb.Component, "eng/localization/messages/FileCat.Native", OperatingSystem.IsWindows() ? "Cut" : "CutUnix");
            Cut = Fixture("print.c", OperatingSystem.IsWindows() ? "Cut" : "CutUnix", OperatingSystem.IsWindows() ? ["WIDE"] : [], "");
            Arguments = OperatingSystem.IsWindows() ? Fixture("arguments.c", "Cut", [], "shell32.lib") : "";
        }

        /// <summary>Where the programs lie.</summary>
        internal string Folder { get; }

        internal IReadOnlyList<NativeProgram> All { get; }

        /// <summary>Formats one message, <see cref="CutText"/>, into buffers of every length.</summary>
        internal string Cut { get; }

        /// <summary>Prints the arguments of a command line of Windows.</summary>
        internal string Arguments { get; }

        /// <summary>A text whose characters have one to four bytes, and one or two units of UTF-16.</summary>
        internal string CutText => "Žluť 😀 {path} – 日本 “😀”";

        internal IReadOnlyList<string> Languages { get; } = ["en", "qps-ploc", "qps-ploca", "qps-plocm"];

        public void Dispose() => _files.Dispose();

        /// <summary>A message in a language as a console or a window shows it.</summary>
        internal string Shown(string area, string name, string language, params string[] values)
        {
            var message = _set.CatalogsOf(NativeVerb.Component).Single(c => c.Area == area).Messages.Single(m => m.Name == name);
            var text = message.Variants[0].Text;
            if (language != "en") text = new PseudoTexts(_set, _set.Languages!.Find(language)!).Of(message, text);
            string shown = string.Concat(text.Parts.Select(p => p.Kind == PartKind.Placeholder ? values[message.PositionOf(message.Arg(p.Value)!)] : p.Value));
            return TextDirection.StripIsolates(shown).Replace('\u00A0', ' ');
        }

        private NativeProgram ForWindows(string area, string source, string[] before, int refused, string refusal)
        {
            // The entry point and the libraries are those of the product's build.
            string stem = Regex.Escape(Path.GetFileNameWithoutExtension(source)), folder = Header(NativeCompiler.Root, area);
            string Of(string member) => NativeCompiler.OptionsIn(NativeCompiler.WindowsBuild, new Regex($@"Stem = '{stem}';[^}}]*? {member} = '([^']+)'"));
            bool isConsole = Of("Entry") == "wmainCRTStartup";
            string program = NativeCompiler.Build(Path.Combine(NativeCompiler.Root, source), folder, area, ["FILECAT_TEXT_TEST"],
                $"/SUBSYSTEM:{(isConsole ? "CONSOLE" : "WINDOWS")} /ENTRY:{Of("Entry")} {Of("Libraries")}");
            return new(area, program, isConsole, before, refused, [refusal], [Path.Combine(folder, "FileCat.exe"), "2"]);
        }

        private NativeProgram ForUnix(string source)
        {
            const string area = "TerminalAdminUnix";
            // Root gets further: to the programs that are not here, or to a folder that is not root's.
            string[] refusals = Environment.IsPrivilegedProcess ? ["ManagedApphostAncestorNotRootOwned", "LauncherAncestorNotRootOwnedProtected"] : ["RunThisLauncherWithRootAuthority"];
            string program = NativeCompiler.Build(Path.Combine(NativeCompiler.Root, source), Header(NativeCompiler.Root, area), area, ["FILECAT_TEXT_TEST"]);
            return new(area, program, IsConsole: true, [], 65, refusals, []);
        }

        private string Fixture(string source, string area, string[] definitions, string link) => NativeCompiler.Build(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "native", source), Header(_files.Root, area), Path.GetFileNameWithoutExtension(source), definitions, link);

        private string Header(string root, string area)
        {
            string folder = Path.Combine(Folder, area);
            var run = FixtureRepository.Run("native", "--root", root, "--program", area, "--out", folder, "--test-languages");
            Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
            return folder;
        }
    }
}
