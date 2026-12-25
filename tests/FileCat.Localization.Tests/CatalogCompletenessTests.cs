extern alias tool;

using System.Collections;
using FileCat.Localization.Tests.Support;
using FileCat.Tests;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>
/// Every language that a person can choose has every text, and each text can be shown. The methods of the release gate do not
/// run for a merge request: other work adds English messages every day, and a language catches up before a release.
/// </summary>
public sealed class CatalogCompletenessTests
{
    private const string Gate = "Gate", Release = "release";

    /// <summary>Set to 1, the release checks take every language that has translation files, also those that are switched off.</summary>
    private static readonly bool s_takesAll = Environment.GetEnvironmentVariable("FILECAT_COMPLETENESS_ALL") == "1";

    [Fact]
    public void No_validation_error()
    {
        var languages = Completeness.Languages(CatalogForTests.Root, all: false);
        var run = FixtureRepository.Run(["validate", "--root", CatalogForTests.Root, .. languages.Count == 0 ? ["--source-only"] : languages.SelectMany(l => new[] { "--language", l })]);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
    }

    [Fact, Trait(Gate, Release)]
    public void No_missing_entry() => AssertNone(c => c.MissingEntries());

    [Fact, Trait(Gate, Release)]
    public void Every_variant_formats() => AssertNone(c => c.TextsThatDoNotRender());

    [Fact, Trait(Gate, Release)]
    public void Safety_entries_have_a_valid_second_pass_line() => AssertNone(c => c.SafetyEntriesWithoutSecondPass());

    [Fact, Trait(Gate, Release)]
    public void Reviewed_language_meets_its_state_rules() => AssertNone(c => c.ErrorsOf("V-15"));

    [Fact, Trait(Gate, Release)]
    public void Typed_words_are_typeable() => AssertNone(c => c.ErrorsOf("V-18"));

    private static void AssertNone(Func<Completeness, IEnumerable<string>> check)
    {
        var languages = Completeness.Languages(CatalogForTests.Root, s_takesAll);
        Assert.SkipWhen(languages.Count == 0, "No language but English is enabled; FILECAT_COMPLETENESS_ALL=1 takes the others too.");
        Assert.Empty(languages.SelectMany(l => check(new Completeness(CatalogForTests.Root, l)).Take(50).Select(p => $"{l}: {p}")));
    }

    /// <summary>Each check says nothing of a complete language, and finds what a language lacks.</summary>
    [Fact]
    public void Checks_find_what_a_language_lacks()
    {
        using var files = new FixtureRepository();
        files.RemoveCatalogs();
        var texts = new TranslationFixture("""
            "Copied": { "text": { "one": "{count} file was copied to {path}.", "other": "{count} files were copied to {path}." }, "args": { "count": "count", "path": "path" }, "plural": "count", "role": "status" },
            "Erase": { "text": { "drive": "This erases the whole drive {name}.", "folder": "This erases the whole folder {name}." }, "args": { "what": { "type": "enum", "of": "FileCat.Core.Erased", "members": ["drive", "folder"] }, "name": "name" }, "select": "what", "role": "question", "safety": true },
            "Keys": { "fit": ["{esc} Back to the list of files", "{esc} Back"], "args": { "esc": { "type": "key", "chord": "Escape" } }, "role": "hint" },
            "TypeDelete": { "text": "delete", "role": "typedWord", "note": "The word that a person types to delete for good." }
            """, files);
        texts.Sync();
        texts.Draft("cs", "Copied", "{count} soubor byl zkopírován do {path}.", "{count} soubory byly zkopírovány do {path}.", "{count} souborů bylo zkopírováno do {path}.");
        texts.Draft("cs", "Erase[drive]", "Tím se vymaže celý disk {name}.");
        texts.Draft("cs", "Erase[folder]", "Tím se vymaže celá složka {name}.");
        texts.Draft("cs", "Keys@1", "{esc} Zpět na seznam souborů");
        texts.Draft("cs", "Keys@2", "{esc} Zpět");
        texts.Draft("cs", "TypeDelete", "smazat");
        string[] erase = ["Core.Sample.Erase[drive]", "Core.Sample.Erase[folder]"];

        Assert.Contains("cs", Completeness.Languages(files.Root, all: true));
        Assert.DoesNotContain("cs", Completeness.Languages(files.Root, all: false)); // the fixture's languages are switched off
        var complete = Check();
        Assert.Empty(complete.MissingEntries());
        Assert.Empty(complete.TextsThatDoNotRender());
        Assert.Equal(erase, complete.SafetyEntriesWithoutSecondPass());
        Assert.Empty(complete.ErrorsOf("V-15"));
        Assert.Empty(complete.ErrorsOf("V-18"));

        files.Write(PassedPath, TsvFile.Text(erase.Select(id => texts.Entry("cs", id["Core.Sample.".Length..])).Select(e => new[] { e.Id, EntryNotes.ContractOf(e)!, Fingerprint.Of(e.Texts), "pass", "2027-01-31", "one", "two" })));
        Assert.Empty(Check().SafetyEntriesWithoutSecondPass());
        texts.Draft("cs", "Erase[folder]", "Tím se vymaže složka {name}.");
        Assert.Equal(erase[1..], Check().SafetyEntriesWithoutSecondPass());

        texts.Draft("cs", "Keys@2", "");
        Assert.Equal(["Core.Sample.Keys"], Check().MissingEntries());
        texts.Draft("cs", "TypeDelete", "удалить");
        Assert.Single(Check().ErrorsOf("V-18"));
        files.Change(FixtureRepository.Languages, "\"state\": \"preview\", \"enabled\": false, \"match\": [\"cs\"]", "\"state\": \"reviewed\", \"enabled\": false, \"match\": [\"cs\"]");
        Assert.NotEmpty(Check().ErrorsOf("V-15"));

        Completeness Check() => new(files.Root, "cs");
    }

    private const string PassedPath = "lang/cs/SECOND_PASS.tsv";
}
