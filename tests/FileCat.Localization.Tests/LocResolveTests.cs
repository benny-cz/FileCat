using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// Which language a stored choice stands for (<see cref="Loc.Resolve(string, Func{UiLanguage, bool}?)"/>), and which decision a
/// front end reads at the end of its start (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7.6).
/// </summary>
public sealed class LocResolveTests : IDisposable
{
    private static readonly IReadOnlyList<UiLanguage> Languages = FixtureLanguages.Of("cs preview, de reviewed, fr reviewed, sk disabled, qps-ploc test");

    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-l10n-resolve-").FullName;
    private readonly IDisposable _authority = ProcessAuthority.Assume(false);

    public void Dispose()
    {
        _authority.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Stored_language_resolves_to_itself()
    {
        foreach (var language in Languages.Where(l => l.State is LanguageState.Source or LanguageState.Reviewed or LanguageState.Preview && l.Enabled))
            Assert.Same(language, Resolve(language.Id, "fr"));
        // A front end that cannot show the language starts in English.
        Assert.Equal("en", Loc.Resolve("de", language => language.Id != "de", ["fr"], Languages).Id);
    }

    [Fact]
    public void System_resolves_to_the_first_Reviewed_match()
    {
        Assert.Equal("de", Resolve(LanguageChoice.FollowsSystem, "de-AT", "fr").Id);
        Assert.Equal("fr", Resolve(LanguageChoice.FollowsSystem, "nl", "fr-CA", "de").Id);
        // Disabled Slovak is passed over as a language that FileCat does not have.
        Assert.Equal("de", Resolve(LanguageChoice.FollowsSystem, "sk-SK", "de").Id);
        // One that the front end cannot show is not replaced by the next in the list, but by English, as at a start.
        Assert.Equal("en", Loc.Resolve(LanguageChoice.FollowsSystem, language => language.Id != "de", ["de", "fr"], Languages).Id);
        Assert.Equal("en", Resolve(LanguageChoice.FollowsSystem).Id);
    }

    [Fact]
    public void System_with_a_Preview_first_match_resolves_to_English()
    {
        Assert.Equal("en", Resolve(LanguageChoice.FollowsSystem, "cs-CZ", "de").Id);
        Assert.Equal("en", Resolve(LanguageChoice.FollowsSystem, "nl", "cs").Id);
    }

    [Theory]
    [InlineData("sk")] // disabled
    [InlineData("nl")] // unknown
    [InlineData("")]
    [InlineData("de-AT")] // A tag of the system is no ID.
    [InlineData("qps-ploc")]
    [InlineData("cs")]
    [InlineData("System")]
    public void Disabled_or_unknown_ID_resolves_as_at_start(string stored)
    {
        foreach (string[] tags in new string[][] { ["de-AT"], ["cs", "de"], ["en-US", "de"], [] })
        {
            var decision = LanguageSelection.Decide(new LanguageInputs(null, null, LanguageChoice.Default with { Language = stored }, tags, ElevatedOrRoot: false,
                StartKind.Application, Languages, FrontEnd.Desktop, CanShow: null));
            Assert.Same(decision.Language, Resolve(stored, tags));
        }
        Assert.Equal("en", Resolve("sk", "de").Id);
        Assert.Equal("de", Resolve("nl", "de").Id);

        // An elevated FileCat reads no choice when it starts, so nothing that is stored selects a language for it.
        using var elevated = ProcessAuthority.Assume(true);
        Assert.Equal("en", Resolve(stored, "de").Id);
    }

    [Fact]
    public void Resolve_changes_nothing()
    {
        var before = (Loc.Language, Loc.Decision, System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.CurrentCulture, Loc.PendingDiagnostics.Count);
        Assert.Equal("de", Resolve("de").Id);
        Assert.Equal("de", Resolve("nl", "de").Id); // At a start it gives a line for the log.
        Assert.Equal(before, (Loc.Language, Loc.Decision, System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CultureInfo.CurrentCulture, Loc.PendingDiagnostics.Count));

        // What decides this process does not count, and neither does the environment.
        using var german = Loc.UseForTest("qps-ploc");
        Assert.Equal("en", Resolve(LanguageChoice.FollowsSystem).Id);
        Assert.Equal("qps-ploc", Loc.Language.Id);
    }

    [Fact]
    public void Decision_is_the_last_of_Start_and_OpenProfile()
    {
        string registry = Path.Combine(_folder, "languages.bin");
        File.WriteAllBytes(registry, FixtureLanguages.Registry("cs preview, de reviewed, sk disabled, qps-ploc test"));
        File.WriteAllText(Path.Combine(_folder, LanguageChoiceFile.FileName), """{ "language": "cs" }""");

        // Before the settings are read the system's list decides, afterwards the stored choice.
        var process = ProbeProcess.Run(["--registry", registry, "--system-languages", "de-AT", "--settings", _folder]);
        Assert.Equal(("de", "System", "System"), Of(process, "decisionAfterStart"));
        Assert.Equal(("cs", "Stored", "cs"), Of(process, "decision"));
        Assert.Equal(((string?)process["language"], (string?)process["source"]), ((string?)process["decision"]!["language"], (string?)process["decision"]!["source"]));

        // Without settings the first one stays, also when a worker is asked again.
        foreach (string kind in new[] { "terminal", "worker" })
        {
            process = ProbeProcess.Run(["--ui-language", "de", "--kind", kind, "--registry", registry, "--system-languages", "nb"]);
            Assert.Equal(("de", "Argument", "System"), Of(process, "decisionAfterStart"));
            Assert.Equal(("de", "Argument", "System"), Of(process, "decision"));
        }
    }

    private static UiLanguage Resolve(string stored, params string[] systemLanguages) => Loc.Resolve(stored, null, systemLanguages, Languages);

    private static (string?, string?, string?) Of(JsonObject process, string member)
    {
        var decision = Assert.IsType<JsonObject>(process[member]);
        return ((string?)decision["language"], (string?)decision["source"], (string?)decision["storedChoice"]);
    }
}
