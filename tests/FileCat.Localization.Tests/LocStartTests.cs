using System.Globalization;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.State;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// What <see cref="Loc.Start"/>, <see cref="Loc.OpenProfile"/> and <see cref="Loc.Freeze"/> do to a process
/// (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7.6). Each start is one of the probe program, except those of a test host.
/// </summary>
public sealed class LocStartTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-l10n-start-").FullName;
    private readonly string _registry;

    public LocStartTests()
    {
        _registry = Path.Combine(_folder, "languages.bin");
        File.WriteAllBytes(_registry, FixtureLanguages.Registry("cs preview, de reviewed, sk disabled, qps-ploc test"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A caller can word a failure before it reads the system's code for it: the texts that a process makes first leave the code alone.</summary>
    [Fact]
    public void First_texts_of_a_process_keep_the_last_system_error()
    {
        var codes = ProbeProcess.Run(["--last-error"]);
        Assert.Equal(["4711", "4711", "4711", "4711"], new[] { "afterFirst", "afterRendering", "afterEnglish", "afterJoiner" }.Select(name => codes[name]!.ToString()));
        Assert.Contains("bytes|", (string?)codes["texts"]);
    }

    [Fact]
    public void Sets_UI_cultures_not_CurrentCulture()
    {
        var german = Start("de");
        Assert.Equal(("de", "Argument", "de"), (Text(german, "language"), Text(german, "source"), Text(german, "textLanguage")));
        Assert.Equal(("de", "de"), (Text(german, "currentUICulture"), Text(german, "defaultThreadCurrentUICulture")));
        Assert.Equal(Text(german, "cultureBefore"), Text(german, "currentCulture"));

        // The names of days and the messages of .NET have no test language.
        var pseudo = Start("qps-ploc");
        Assert.Equal(("qps-ploc", "en", "en"), (Text(pseudo, "language"), Text(pseudo, "currentUICulture"), Text(pseudo, "defaultThreadCurrentUICulture")));
    }

    [Fact]
    public void CurrentCulture_is_never_assigned()
    {
        string settings = Settings("""{ "language": "cs" }""");
        foreach (string[] arguments in new string[][] { ["application", "--settings", settings], ["terminal", "--settings", settings], ["worker"] })
        {
            var process = Run(["--ui-language", "de", "--kind", .. arguments]);
            Assert.Equal(Text(process, "cultureBefore"), Text(process, "currentCulture"));
            Assert.Null(Text(process, "defaultThreadCurrentCulture"));
        }
    }

    /// <summary>Whatever the language of the interface is, numbers and dates have the form that the person chose for the system.</summary>
    [Theory]
    [InlineData("application", "Display")]
    [InlineData("terminal", "Terminal")]
    public void Programs_for_people_have_the_systems_numbers_and_dates(string kind, string keyNames)
    {
        var process = Run(["--ui-language", "en", "--kind", kind, "--freeze"], [("LC_ALL", "de_DE.UTF-8")]);
        string? system = OperatingSystem.IsLinux() ? "de-DE" : Text(process, "currentCulture");
        Assert.Equal((system, system, keyNames), (Text(process, "numbers"), Text(process, "dates"), Text(process, "keyNames")));
    }

    [Fact]
    public void Worker_has_invariant_numbers_and_dates()
    {
        var process = Run(["--ui-language", "de", "--kind", "worker"], [("LC_ALL", "de_DE.UTF-8")]);
        Assert.Equal(("", ""), (Text(process, "numbers"), Text(process, "dates")));
    }

    [Theory]
    [InlineData("application", "1")]
    [InlineData("application", "true")]
    [InlineData("terminal", "TRUE")]
    [InlineData("worker", "1")]
    public void Worker_under_invariant_globalization_does_not_throw(string kind, string value)
    {
        var process = Run(["--ui-language", "de", "--kind", kind, .. kind == "worker" ? [] : new[] { "--freeze" }], [("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", value)]);
        Assert.Equal(("de", true), (Text(process, "language"), Is(process, "cachedAfterFreeze")));
        Assert.Equal(("", null), (Text(process, "currentUICulture"), Text(process, "defaultThreadCurrentUICulture")));
    }

    [Fact]
    public void Second_Start_returns_the_first_decision()
    {
        // The probe asks for another language the second time.
        Assert.Equal("de", Text(Start("de"), "secondStart"));
        Assert.Equal("de", Text(Run(["--ui-language", "de"]), "secondStart"));
        Assert.Equal("de", Text(Run(["--ui-language", "de", "--kind", "worker"]), "secondStart"));
    }

    [Fact]
    public void Second_OpenProfile_throws()
    {
        var process = Start(null, "--settings", Settings("""{ "language": "de" }"""));
        Assert.Equal(("de", "Stored"), (Text(process, "language"), Text(process, "source")));
        Assert.Equal((nameof(InvalidOperationException), nameof(InvalidOperationException)), (Text(process, "secondOpenProfile"), Text(process, "secondFreeze")));
    }

    [Fact]
    public void OpenProfile_replaces_what_Start_has_applied()
    {
        // The system's list selects German before the settings are known.
        var process = Start(null, "--system-languages", "de-AT", "--settings", Settings("""{ "language": "cs" }"""));
        Assert.Equal(("cs", "cs", "cs"), (Text(process, "language"), Text(process, "textLanguage"), Text(process, "currentUICulture")));
        Assert.Equal("cs", Text(process, "defaultThreadCurrentUICulture"));
    }

    /// <summary>A person's own labels of commands are looked up by the system's language, whatever language FileCat runs in.</summary>
    [Fact]
    public void The_systems_language_stays_known()
    {
        var process = Start(null, "--system-languages", "de-AT", "--settings", Settings("""{ "language": "cs" }"""));
        Assert.Equal("cs", Text(process, "currentUICulture"));
        Assert.Equal(Text(process, "uiCultureBefore"), Text(process, "systemUICulture"));
    }

    [Fact]
    public void Elevated_process_reads_no_settings()
    {
        var process = Run(["--elevated", "--system-languages", "de-AT", "--settings", Settings("""{ "language": "de" }""")], [(LanguageSelection.EnvironmentVariable, "de")]);
        Assert.Equal(("en", "English"), (Text(process, "language"), Text(process, "source")));
        Assert.Equal("de", Text(Run(["--ui-language", "de", "--elevated", "--freeze"]), "language"));
    }

    [Fact]
    public void Test_host_flag_is_set() => Assert.True(Loc.TestHost);

    [Fact]
    public void Test_host_applies_nothing_and_never_throws()
    {
        using var authority = ProcessAuthority.Assume(false);
        var (culture, uiCulture, keyNames) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, KeyNames.DefaultUse);
        string settings = Settings("""{ "language": "de" }""");
        for (int i = 0; i < 2; i++)
        {
            // Each works out what it would do, with the languages of this build.
            Assert.Equal(("en", LanguageSource.Argument), Of(Loc.Start("en", StartKind.Terminal, CoreCatalog.Table)));
            Assert.Equal(("en", LanguageSource.English), Of(Loc.Start("de", StartKind.Worker)));
            var opened = Loc.OpenProfile(settings);
            Assert.Equal(("en", "de"), (opened.Language.Id, opened.StoredChoice));
            Loc.Freeze();
        }

        Assert.Same(LanguageRegistry.English, Loc.Language);
        Assert.Equal((LanguageSource.English, true), (Loc.Decision.Source, Loc.Decision.IsFallback));
        Assert.False(Loc.IsFixed);
        Assert.Equal((culture, uiCulture, keyNames), (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, KeyNames.DefaultUse));
        Assert.NotNull(Loc.FindMessage("Core.Units.Bytes")); // The one thing that stays: records can be read back.

        using var scope = Loc.UseForTest(FixtureLanguages.FirstWave.Single(l => l.Id == "de"));
        Assert.Equal(("de", LanguageSource.Argument), Of(Loc.Decision));
        Assert.Equal(["--ui-language", "de"], LanguageArguments.ForChild());

        static (string, LanguageSource) Of(LanguageDecision decision) => (decision.Language.Id, decision.Source);
    }

    [Fact]
    public void Pending_diagnostics_reach_the_log_after_it_is_initialized()
    {
        string log = Path.Combine(_folder, "log.txt");
        string settings = Settings("""{ "language": "tlh" }""");
        var process = Run(["--ui-language", "xx", "--settings", settings, "--log", log], [(LanguageSelection.EnvironmentVariable, "yy")]);
        string[] lines =
        [
            "Localization: unknown language xx in --ui-language; using en.",
            "Localization: unknown language yy in FILECAT_UI_LANGUAGE; using en.",
            "Localization: unknown language tlh in language.json; using en.",
        ];
        Assert.Equal(lines, List(process, "pendingDiagnostics"));
        Assert.Equal(lines, File.ReadAllLines(log));
    }

    [Fact]
    public void Rendering_is_cached_only_after_freeze()
    {
        var unfixed = Run(["--ui-language", "de"]);
        Assert.Equal((false, false), (Is(unfixed, "cachedAfterStart"), Is(unfixed, "cachedAfterFreeze")));
        var opened = Start("de", "--settings", _folder);
        Assert.Equal((false, true), (Is(opened, "cachedAfterStart"), Is(opened, "cachedAfterFreeze")));
        Assert.True(Is(Run(["--kind", "worker"]), "cachedAfterStart")); // A worker has nothing to wait for.
    }

    [Fact]
    public void Helper_freezes_after_Start()
    {
        // The administrator helper starts as an application that has no settings.
        var process = Run(["--ui-language", "de", "--elevated", "--freeze"]);
        Assert.Equal(("de", "Argument", true), (Text(process, "language"), Text(process, "source"), Is(process, "cachedAfterFreeze")));
        Assert.Equal((nameof(InvalidOperationException), nameof(InvalidOperationException)), (Text(process, "secondOpenProfile"), Text(process, "secondFreeze")));
    }

    [Fact]
    public void Worker_roles_start_in_English()
    {
        var process = Run(["--kind", "worker", "--system-languages", "de-AT"], [(LanguageSelection.EnvironmentVariable, "de")]);
        Assert.Equal(("en", "English", null), (Text(process, "language"), Text(process, "source"), Text(process, "defaultThreadCurrentUICulture")));
        Assert.Equal(nameof(InvalidOperationException), Text(process, "secondFreeze"));
        Assert.Empty(List(process, "windowsLanguages"));
    }

    [Fact]
    public void Windows_preferred_UI_languages_only_for_a_chosen_or_matched_language()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has languages of its own for each process.");
        Assert.Equal(["de-DE"], WindowsLanguages("--ui-language", "de", "--freeze"));
        Assert.Equal(["en-US"], WindowsLanguages("--ui-language", "en", "--freeze")); // English that somebody wants
        Assert.Equal(["de-AT"], WindowsLanguages("--system-languages", "de-AT,cs-CZ", "--freeze"));
        Assert.Equal(["cs-CZ"], WindowsLanguages("--system-languages", "de-AT", "--settings", Settings("""{ "language": "cs" }""")));

        // English that is only what is left: Windows keeps the languages of the person.
        Assert.Empty(WindowsLanguages("--system-languages", "nb-NO", "--freeze"));
        Assert.Empty(WindowsLanguages("--system-languages", "cs-CZ", "--freeze")); // FileCat asks before it uses Czech
        Assert.Empty(WindowsLanguages("--ui-language", "qps-ploc", "--freeze"));
        // What the start has asked for is taken back.
        Assert.Empty(WindowsLanguages("--system-languages", "de-AT", "--settings", Settings("""{ "language": "sk" }""")));
    }

    [Fact]
    public void Worker_sets_the_Windows_preferred_languages_from_its_argument()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has languages of its own for each process.");
        var process = Run(["--ui-language", "de", "--kind", "worker"]);
        Assert.Equal(["de-DE"], List(process, "windowsLanguages"));
        Assert.Null(Text(process, "defaultThreadCurrentUICulture"));
    }

    private string[] WindowsLanguages(params string[] arguments) => List(Run(arguments), "windowsLanguages");

    private JsonObject Start(string? language, params string[] arguments) =>
        Run([.. language is null ? [] : new[] { LanguageArguments.Option, language }, .. arguments, .. arguments.Contains("--settings") ? [] : new[] { "--freeze" }]);

    /// <summary>Runs the probe with the fixture's languages; the system has none unless the test gives some.</summary>
    private JsonObject Run(string[] arguments, params (string Name, string? Value)[] environment) =>
        ProbeProcess.Run([.. arguments, "--registry", _registry, .. arguments.Contains("--system-languages") ? [] : new[] { "--system-languages", "nb" }], environment);

    private string Settings(string choice)
    {
        string settings = Directory.CreateDirectory(Path.Combine(_folder, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(settings, LanguageChoiceFile.FileName), choice);
        return settings;
    }

    private static string? Text(JsonObject process, string member) => process.ContainsKey(member) ? (string?)process[member] : throw new ArgumentException(member);

    private static bool Is(JsonObject process, string member) => (bool)process[member]!;

    private static string[] List(JsonObject process, string member) => process[member] is JsonArray list ? [.. list.Select(i => (string)i!)] : [];
}
