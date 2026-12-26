using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// How a process chooses its language (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7 and §4.9), as a function of
/// everything that the choice depends on.
/// </summary>
public sealed class LanguageSelectionTests
{
    // Every state: Czech waits for its review, Slovak was taken out, and the last one exists in builds for tests alone.
    private static readonly IReadOnlyList<UiLanguage> Languages =
        FixtureLanguages.Of("cs preview, de reviewed, fr reviewed, sk disabled, uk reviewed, he preview, qps-ploc test");

    private static readonly LanguageInputs NothingAsked = new(null, null, LanguageChoice.Default, [], ElevatedOrRoot: false,
        StartKind.Application, Languages, FrontEnd.Desktop, CanShow: null);

    [Fact]
    public void Argument_beats_environment_beats_file_beats_system()
    {
        var inputs = NothingAsked with { Argument = "fr", EnvironmentValue = "uk", Stored = Chosen("cs"), SystemTags = ["de-AT"] };
        AssertDecision("fr", LanguageSource.Argument, inputs);
        AssertDecision("uk", LanguageSource.Environment, inputs with { Argument = null });
        AssertDecision("uk", LanguageSource.Environment, inputs with { Argument = "" });
        AssertDecision("cs", LanguageSource.Stored, inputs with { Argument = null, EnvironmentValue = null });
        AssertDecision("de", LanguageSource.System, inputs with { Argument = null, EnvironmentValue = "", Stored = LanguageChoice.Default });
        AssertDecision("de", LanguageSource.System, inputs with { Argument = null, EnvironmentValue = null, Stored = null });
        AssertDecision("en", LanguageSource.System, NothingAsked);
    }

    [Fact]
    public void Both_argument_forms_parse()
    {
        foreach (string[] typed in new string[][] { ["--ui-language", "de", "--left", "C:\\"], ["--ui-language=de", "--left", "C:\\"] })
            AssertTaken("de", ["--left", "C:\\"], isInvalid: false, typed, slot: 0);
        AssertTaken("-x", [], isInvalid: false, ["--ui-language", "-x"], slot: 0); // one dash is a value, and an ID that nobody has
        AssertTaken("a=b", [], isInvalid: false, ["--ui-language=a=b"], slot: 0);
    }

    [Theory]
    // The desktop application, filecat-tui and an administrator window: before everything else.
    [InlineData(0, "--left C:\\ --ui-language de")]
    [InlineData(0, "--left --ui-language de")]
    [InlineData(0, "C:\\--ui-language de")]
    [InlineData(0, "--UI-language de")]
    [InlineData(0, "--ui-languages de")]
    [InlineData(0, "-- --ui-language de")]
    [InlineData(0, "--native-context-menu --ui-language de 10 20 C:\\x")]
    // The host of the context menu: behind its role.
    [InlineData(1, "--native-context-menu 10 20 --ui-language de")]
    [InlineData(1, "--ui-language de 10 20 C:\\x")]
    // The administrator helper: behind the plan.
    [InlineData(4, "--plan p --sha256 h")]
    [InlineData(4, "--plan --ui-language --sha256 de")]
    [InlineData(4, "--ui-language de")]
    [InlineData(4, "")]
    public void Uses_only_the_entry_slot_and_preserves_every_other_argument(int slot, string arguments)
    {
        string[] typed = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        AssertTaken(null, typed, isInvalid: false, typed, slot);
        if (typed.Length < slot) return;
        // In its place the option is taken, once, and nothing else changes.
        AssertTaken("uk", typed, isInvalid: false, [.. typed[..slot], "--ui-language", "uk", .. typed[slot..]], slot);
        AssertTaken("uk", typed, isInvalid: false, [.. typed[..slot], "--ui-language=uk", .. typed[slot..]], slot);
    }

    [Theory]
    [InlineData("--ui-language=", "")]
    [InlineData("--ui-language", "")]
    [InlineData("--ui-language --left x", "--left x")]
    [InlineData("--ui-language -- x", "-- x")]
    [InlineData("--ui-language= x", "x")]
    [InlineData("--ui-language de --ui-language de x", "x")]
    [InlineData("--ui-language=de --ui-language uk x", "x")]
    [InlineData("--ui-language --ui-language uk x", "x")]
    [InlineData("--ui-language de --ui-language", "")]
    public void Malformed_language_option_has_the_entry_outcome(string arguments, string remaining)
    {
        string[] left = remaining.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        AssertTaken(null, left, isInvalid: true, arguments.Split(' '), slot: 0);
        AssertTaken(null, ["--plan", "p", "--sha256", "h", .. left], isInvalid: true, ["--plan", "p", "--sha256", "h", .. arguments.Split(' ')], slot: 4);
    }

    [Fact]
    public void An_empty_argument_is_no_value()
    {
        AssertTaken(null, ["", "x"], isInvalid: true, ["--ui-language", "", "x"], slot: 0);
        // Behind the end of the options it is a name like any other.
        AssertTaken(null, ["--", "--ui-language", ""], isInvalid: false, ["--", "--ui-language", ""], slot: 0);
    }

    [Fact]
    public void Unknown_stored_ID_decides_as_System()
    {
        var decision = LanguageSelection.Decide(NothingAsked with { Stored = Chosen("nl"), SystemTags = ["de-AT"] });
        Assert.Equal(("de", LanguageSource.System, "de-AT", "nl"), (decision.Language.Id, decision.Source, decision.MatchedSystemTag, decision.StoredChoice));
        Assert.Null(decision.DisabledChoice);
        Assert.Equal(["Localization: unknown language nl in language.json; using de."], decision.Diagnostics);
    }

    [Fact]
    public void Disabled_stored_ID_gives_English_and_DisabledChoice()
    {
        var inputs = NothingAsked with { Stored = Chosen("sk"), SystemTags = ["de-AT"] };
        var decision = LanguageSelection.Decide(inputs);
        Assert.Equal(("en", LanguageSource.Stored, "sk", "sk"), (decision.Language.Id, decision.Source, decision.DisabledChoice?.Id, decision.StoredChoice));
        Assert.Empty(decision.Diagnostics);

        var told = LanguageSelection.Decide(inputs with { Stored = inputs.Stored! with { DisabledNoticeShown = ["cs", "sk"] } });
        Assert.Equal(("en", null, "sk"), (told.Language.Id, told.DisabledChoice, told.StoredChoice));
        // A language that somebody asks for today leaves the old choice alone.
        Assert.Null(LanguageSelection.Decide(inputs with { Argument = "fr" }).DisabledChoice);
    }

    [Fact]
    public void Disabled_language_is_refused_as_an_argument()
    {
        var decision = LanguageSelection.Decide(NothingAsked with { Argument = "sk", EnvironmentValue = "sk", Stored = Chosen("fr") });
        Assert.Equal(("fr", LanguageSource.Stored), (decision.Language.Id, decision.Source));
        Assert.Null(decision.DisabledChoice);
        Assert.Equal(["Localization: unknown language sk in --ui-language; using fr.", "Localization: unknown language sk in FILECAT_UI_LANGUAGE; using fr."],
            decision.Diagnostics);
    }

    [Fact]
    public void Unknown_ID_is_ignored_and_reported()
    {
        foreach (string id in new[] { "DE", "de-DE", "de ", "../de", "System" })
        {
            var decision = LanguageSelection.Decide(NothingAsked with { Argument = id, SystemTags = ["uk"] });
            Assert.Equal(("uk", LanguageSource.System), (decision.Language.Id, decision.Source));
            Assert.Equal([$"Localization: unknown language {id} in --ui-language; using uk."], decision.Diagnostics);
        }

        // The log gets neither a line of somebody else's nor a very long one.
        string line = Assert.Single(LanguageSelection.Decide(NothingAsked with { Argument = "x\ny" + new string('z', 1000) }).Diagnostics);
        Assert.DoesNotContain('\n', line);
        Assert.InRange(line.Length, 60, 120);
    }

    [Fact]
    public void Test_language_is_selected_by_an_explicit_input_or_the_stored_choice_and_never_by_the_system_list()
    {
        AssertDecision("qps-ploc", LanguageSource.Argument, NothingAsked with { Argument = "qps-ploc" });
        AssertDecision("qps-ploc", LanguageSource.Environment, NothingAsked with { EnvironmentValue = "qps-ploc" });
        AssertDecision("qps-ploc", LanguageSource.Stored, NothingAsked with { Stored = Chosen("qps-ploc") });
        // Not even one that names a tag of the system by mistake.
        var greedy = new UiLanguage(new RegistryEntry { Id = "qps-ploc", State = LanguageState.Test, Enabled = true, Match = ["qps", "de"] });
        AssertDecision("de", LanguageSource.System, NothingAsked with { All = [greedy, .. Languages], SystemTags = ["qps-ploc", "de"] });
    }

    [Fact]
    public void Stored_test_language_is_used_in_a_test_build()
    {
        var decision = LanguageSelection.Decide(NothingAsked with { Stored = Chosen("qps-ploc"), SystemTags = ["de-AT"] });
        Assert.Equal(("qps-ploc", LanguageSource.Stored, "qps-ploc"), (decision.Language.Id, decision.Source, decision.StoredChoice));
        Assert.Empty(decision.Diagnostics);
    }

    /// <summary>A release build has no test language, so a choice that a test build has stored is an ID that it does not know.</summary>
    [Fact]
    public void Stored_test_language_is_ignored_in_a_release_build()
    {
        IReadOnlyList<UiLanguage> release = [.. Languages.Where(language => language.State != LanguageState.Test)];
        var decision = LanguageSelection.Decide(NothingAsked with { All = release, Stored = Chosen("qps-ploc"), SystemTags = ["de-AT"] });
        Assert.Equal(("de", LanguageSource.System, "qps-ploc"), (decision.Language.Id, decision.Source, decision.StoredChoice));
        Assert.Null(decision.DisabledChoice); // It is no language that a person would miss.
        Assert.Equal(["Localization: unknown language qps-ploc in language.json; using de."], decision.Diagnostics);
    }

    [Fact]
    public void Worker_kind_reads_the_argument_only()
    {
        var inputs = NothingAsked with { Kind = StartKind.Worker, EnvironmentValue = "uk", Stored = Chosen("fr"), SystemTags = ["de"] };
        AssertDecision("en", LanguageSource.English, inputs);
        AssertDecision("de", LanguageSource.Argument, inputs with { Argument = "de" });
        AssertDecision("en", LanguageSource.English, inputs with { Argument = "nl" });
    }

    [Fact]
    public void Elevated_ignores_environment_file_and_system_list()
    {
        var inputs = NothingAsked with { ElevatedOrRoot = true, EnvironmentValue = "uk", Stored = Chosen("sk"), SystemTags = ["cs"] };
        foreach (var kind in new[] { StartKind.Application, StartKind.Terminal })
        {
            var decision = LanguageSelection.Decide(inputs with { Kind = kind });
            Assert.Equal(("en", LanguageSource.English), (decision.Language.Id, decision.Source));
            Assert.Equal((null, null), (decision.PreviewOffer, decision.DisabledChoice));
        }
        AssertDecision("de", LanguageSource.Argument, inputs with { Argument = "de" });
        AssertDecision("cs", LanguageSource.Argument, inputs with { Argument = "cs" }); // whoever passed it has asked the person
        AssertDecision("en", LanguageSource.English, inputs with { Argument = "sk" });
    }

    [Fact]
    public void Preview_first_match_stays_English_and_offers()
    {
        var inputs = NothingAsked with { SystemTags = ["nb", "cs-CZ", "de-DE"] };
        var decision = LanguageSelection.Decide(inputs);
        Assert.Equal(("en", LanguageSource.System, "cs"), (decision.Language.Id, decision.Source, decision.PreviewOffer?.Id));
        Assert.Null(decision.MatchedSystemTag);

        // Each front end asks once.
        var answered = inputs with { Stored = LanguageChoice.Default with { OfferedDesktop = ["cs"] } };
        var again = LanguageSelection.Decide(answered);
        Assert.Equal(("en", null), (again.Language.Id, again.PreviewOffer));
        Assert.Equal("cs", LanguageSelection.Decide(answered with { Kind = StartKind.Terminal, FrontEnd = FrontEnd.Terminal }).PreviewOffer?.Id);
        Assert.Equal("cs", LanguageSelection.Decide(inputs with { Stored = LanguageChoice.Default with { OfferedDesktop = ["he"] } }).PreviewOffer?.Id);
    }

    [Fact]
    public void Reviewed_first_match_is_used()
    {
        var decision = LanguageSelection.Decide(NothingAsked with { SystemTags = ["nb", "de_AT", "cs"] });
        Assert.Equal(("de", LanguageSource.System, "de_AT"), (decision.Language.Id, decision.Source, decision.MatchedSystemTag));
        Assert.Null(decision.PreviewOffer);
        Assert.False(decision.IsFallback);
    }

    [Fact]
    public void Stored_Preview_choice_is_used()
    {
        var decision = LanguageSelection.Decide(NothingAsked with { Stored = Chosen("cs"), SystemTags = ["he"] });
        Assert.Equal(("cs", LanguageSource.Stored, "cs"), (decision.Language.Id, decision.Source, decision.StoredChoice));
        Assert.Null(decision.PreviewOffer);
    }

    [Fact]
    public void CanShow_false_gives_English_and_Suppressed()
    {
        var asked = new List<string>();
        var inputs = NothingAsked with { Argument = "uk", CanShow = l => { asked.Add(l.Id); return l.Id != "uk"; } };
        var decision = LanguageSelection.Decide(inputs);
        Assert.Equal(("en", LanguageSource.Argument, "uk"), (decision.Language.Id, decision.Source, decision.Suppressed?.Id));
        Assert.True(decision.IsFallback);
        Assert.Equal(["uk"], asked);

        Assert.Null(LanguageSelection.Decide(inputs with { Argument = "de" }).Suppressed);
        var byTheSystem = LanguageSelection.Decide(inputs with { Argument = null, SystemTags = ["uk-UA"] });
        Assert.Equal(("en", "uk", null), (byTheSystem.Language.Id, byTheSystem.Suppressed?.Id, byTheSystem.MatchedSystemTag));

        // English is always shown, and what cannot be shown is not offered.
        asked.Clear();
        AssertDecision("en", LanguageSource.Argument, inputs with { Argument = "en" });
        Assert.Empty(asked);
        var offer = LanguageSelection.Decide(NothingAsked with { SystemTags = ["he"], CanShow = l => !l.IsRightToLeft });
        Assert.Equal((null, null), (offer.PreviewOffer, offer.Suppressed));
    }

    [Fact]
    public void English_that_nobody_asked_for_is_a_fallback()
    {
        Assert.True(LanguageSelection.Decide(NothingAsked).IsFallback);
        Assert.True(LanguageSelection.Decide(NothingAsked with { SystemTags = ["cs"] }).IsFallback);
        Assert.True(LanguageSelection.Decide(NothingAsked with { Stored = Chosen("sk") }).IsFallback);
        Assert.True(LanguageSelection.Decide(NothingAsked with { ElevatedOrRoot = true }).IsFallback);
        Assert.False(LanguageSelection.Decide(NothingAsked with { SystemTags = ["en-GB"] }).IsFallback);
        Assert.False(LanguageSelection.Decide(NothingAsked with { Stored = Chosen("en") }).IsFallback);
        Assert.False(LanguageSelection.Decide(NothingAsked with { Argument = "en" }).IsFallback);
    }

    /// <summary>What a person sees after an update that has changed the state of Czech, with German as their second language.</summary>
    [Theory]
    // Preview becomes Reviewed.
    [InlineData("preview", "reviewed", "cs", "cs", "cs", null, null)]
    [InlineData("preview", "reviewed", "System", "en", "cs", null, null)]
    [InlineData("preview", "reviewed", "en", "en", "en", null, null)]
    // Reviewed becomes Preview.
    [InlineData("reviewed", "preview", "cs", "cs", "cs", null, null)]
    [InlineData("reviewed", "preview", "System", "cs", "en", "cs", null)]
    [InlineData("reviewed", "preview", "fr", "fr", "fr", null, null)]
    // Enabled becomes disabled.
    [InlineData("reviewed", "disabled", "cs", "cs", "en", null, "cs")]
    [InlineData("reviewed", "disabled", "System", "cs", "de", null, null)]
    [InlineData("reviewed", "disabled", "en", "en", "en", null, null)]
    // The language is added. A choice can name it already when a newer FileCat has been there before.
    [InlineData("", "preview", "cs", "de", "cs", null, null)]
    [InlineData("", "reviewed", "System", "de", "cs", null, null)]
    [InlineData("", "preview", "System", "de", "en", "cs", null)]
    [InlineData("", "reviewed", "en", "en", "en", null, null)]
    public void State_changes_between_releases(string before, string after, string stored, string languageBefore, string languageAfter, string? offer, string? disabled)
    {
        Assert.Equal(languageBefore, Decide(before).Language.Id);
        var decision = Decide(after);
        Assert.Equal((languageAfter, offer, disabled), (decision.Language.Id, decision.PreviewOffer?.Id, decision.DisabledChoice?.Id));
        Assert.Equal(stored, decision.StoredChoice);

        LanguageDecision Decide(string state) => LanguageSelection.Decide(NothingAsked with
        {
            All = FixtureLanguages.Of((state.Length == 0 ? "" : $"cs {state}, ") + "de reviewed, fr reviewed"),
            Stored = Chosen(stored),
            SystemTags = ["cs-CZ", "de-DE"],
        });
    }

    private static LanguageChoice Chosen(string language) => LanguageChoice.Default with { Language = language };

    private static void AssertDecision(string language, LanguageSource source, in LanguageInputs inputs)
    {
        var decision = LanguageSelection.Decide(inputs);
        Assert.Equal((language, source), (decision.Language.Id, decision.Source));
    }

    private static void AssertTaken(string? id, string[] remaining, bool isInvalid, string[] typed, int slot)
    {
        var taken = LanguageArguments.Take(typed, slot);
        Assert.Equal((id, isInvalid), (taken.Id, taken.Invalid));
        Assert.Equal(remaining, taken.Remaining);
    }
}
