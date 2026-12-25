extern alias tool;

using System.Security.Cryptography;
using System.Text;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using SlotState = FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests;

/// <summary>Who approved which translation: <c>review record</c>, <c>review carry</c> and what the ledger decides (<c>CATALOG_FORMAT.md</c> §6.3 to §6.5).</summary>
public sealed class ReviewLedgerTests : IDisposable
{
    private const string Deleted = """
        "Deleted": { "text": "Deleted “{name}” form the folder.", "args": { "name": "name" }, "role": "status", "note": "After one file was deleted." }
        """;
    private const string Files = """
        "Files": { "text": { "one": "{count} file is there now.", "other": "{count} files are there now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }
        """;
    private const string German = "„{name}“ wurde aus dem Ordner gelöscht.";
    private static readonly string[] s_germanFiles = ["Jetzt ist {count} Datei da.", "Jetzt sind {count} Dateien da."];

    private readonly TranslationFixture _texts = new($"{Deleted},\n{Files}");

    public ReviewLedgerTests()
    {
        _texts.Sync();
        _texts.Draft("de", "Deleted", German);
        _texts.Draft("de", "Files", s_germanFiles);
        _texts.Files.Commit();
    }

    public void Dispose() => _texts.Dispose();

    private ToolRun Record(params string[] options) => _texts.Run("review record", ["--language", "de", "--reviewer", "Anna N.", "--mr", "!12", "--date", "2027-02-03", .. options]);

    private ToolRun Carry(params string[] options) => _texts.Run("review carry", ["--maintainer", "a-maintainer", .. options]);

    private string[] Recorded => [.. _texts.Ledger("de").Lines.Select(l => l.Id)];

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The state that a build gives the first text of a message.</summary>
    private SlotState Compiled(string name)
    {
        var findings = new Findings();
        var repository = new Repository(_texts.Files.Root);
        var set = SourceSet.Read(repository, _ => true, findings);
        var texts = LanguageTexts.Read(repository, set, set.Languages!.Languages, _ => true, findings);
        Assert.Empty(findings.All);
        var catalogs = new FixtureCatalogs(_texts.Files, translations: id => texts.Of(set.Languages.Find(id)!));
        Assert.True(catalogs.TryOpen("de", catalogs.Catalogs["de"], out var german, out string? problem), problem);
        return german!.State(german.FirstSlot(catalogs.Message(name)));
    }

    [Fact]
    public void Record_writes_a_line_per_unfuzzied_entry()
    {
        Assert.Equal(["0 entries recorded, 0 refused"], Record().Output); // both are drafts
        _texts.Approve("de", "Deleted");
        _texts.Approve("de", "Files");
        var run = Record();

        Assert.Equal((0, "2 entries recorded, 0 refused"), (run.ExitCode, run.Output[^1]));
        Assert.Equal(["Core.Sample.Deleted", "Core.Sample.Files"], Recorded);
        Assert.Equal((SlotState.Reviewed, SlotState.Reviewed), (Compiled("Deleted"), Compiled("Files")));
        Assert.Empty(_texts.Files.Validate().Findings);
        Assert.Equal(["0 entries recorded, 0 refused"], Record().Output); // nothing is left to do, and nothing is written

        // An approved text that a reviewer corrects gets a new line in the place of the old one.
        string old = _texts.Ledger("de").Find("Core.Sample.Deleted")!.Translation;
        _texts.Change("de", "Deleted", e => e with { Texts = ["„{name}“ ist aus dem Ordner gelöscht."] });
        Assert.Equal("1 entries recorded, 0 refused", Record().Output[^1]);
        Assert.Equal(2, Recorded.Length);
        Assert.NotEqual(old, _texts.Ledger("de").Find("Core.Sample.Deleted")!.Translation);
    }

    [Fact]
    public void Record_takes_only_entries_changed_since_the_base()
    {
        _texts.Approve("de", "Deleted"); // somebody's mistake that nobody recorded
        _texts.Files.Commit();
        _texts.Approve("de", "Files");

        Assert.Equal("1 entries recorded, 0 refused", Record().Output[^1]);
        Assert.Equal(["Core.Sample.Files"], Recorded);
        Assert.Equal((SlotState.Draft, SlotState.Reviewed), (Compiled("Deleted"), Compiled("Files")));

        Assert.Equal("1 entries recorded, 0 refused", Record("--base", "HEAD~1").Output[^1]);
        Assert.Equal(["Core.Sample.Deleted", "Core.Sample.Files"], Recorded);
    }

    [Fact]
    public void Line_has_the_seven_columns_in_order()
    {
        _texts.Approve("de", "Deleted");
        Record();
        string contract = EntryNotes.ContractOf(_texts.Entry("de", "Deleted"))!;
        Assert.Equal($"Core.Sample.Deleted\t{contract}\t{Fingerprint.Of([German])}\tAnna N.\t2027-02-03\t!12\t\n", _texts.Text("lang/de/REVIEW.tsv"));

        // Without a date the line has the day of the run in UTC.
        _texts.Approve("de", "Files");
        string before = ReviewLedger.Today;
        _texts.Run("review record", "--language", "de", "--reviewer", "b", "--mr", "!13");
        Assert.InRange(_texts.Ledger("de").Find("Core.Sample.Files")!.Date, before, ReviewLedger.Today);
    }

    [Fact]
    public void Record_needs_who_where_and_which_language()
    {
        Refuses("--reviewer is missing", "--language", "de", "--mr", "!1");
        Refuses("--mr is missing", "--language", "de", "--reviewer", "a");
        Refuses("--language is missing", "--reviewer", "a", "--mr", "!1");
        Refuses("there is no language qps-ploc with translation files", "--language", "qps-ploc", "--reviewer", "a", "--mr", "!1");
        Refuses("--date is no date", "--language", "de", "--reviewer", "a", "--mr", "!1", "--date", "3.2.2027");
        Refuses("--reviewer is no name of at most 40 characters", "--language", "de", "--reviewer", "a\tb", "--mr", "!1");
        Refuses("--reviewer is no name of at most 40 characters", "--language", "de", "--reviewer", new string('a', 41), "--mr", "!1");

        void Refuses(string problem, params string[] options)
        {
            var run = _texts.Run("review record", options);
            Assert.Equal(2, run.ExitCode);
            Assert.Contains(problem, run.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Fingerprints_cover_the_source_contract_and_ordered_translation_forms()
    {
        // The form of RFC 8785: members in ordinal order, nothing between the tokens, no character escaped without need.
        Assert.Equal(Sha256("""{"args":{"name":{"type":"name"}},"english":"Deleted “{name}” form the folder.","note":"After one file was deleted.","role":"status"}"""), EntryNotes.ContractOf(_texts.Entry("de", "Deleted")));
        Assert.Equal(Sha256("""{"args":{"count":{"type":"count"}},"english":{"one":"{count} file is there now.","other":"{count} files are there now."},"plural":"count","role":"status"}"""), EntryNotes.ContractOf(_texts.Entry("de", "Files")));

        _texts.Approve("de", "Files");
        Record();
        Assert.Equal(Sha256("""["Jetzt ist {count} Datei da.","Jetzt sind {count} Dateien da."]"""), _texts.Ledger("de").Find("Core.Sample.Files")!.Translation);
        _texts.Change("de", "Files", e => e with { Texts = [.. s_germanFiles.Reverse()] });
        Assert.Equal(SlotState.Draft, Compiled("Files"));
    }

    [Fact]
    public void Hash_mismatch_demotes_to_Draft()
    {
        _texts.Approve("de", "Deleted");
        Record();
        Assert.Equal(SlotState.Reviewed, Compiled("Deleted"));

        _texts.Change("de", "Deleted", e => e with { Texts = ["„{name}“ wurde gelöscht."] });
        Assert.Equal(SlotState.Draft, Compiled("Deleted"));
        _texts.Change("de", "Deleted", e => e with { Texts = [German] });
        Assert.Equal(SlotState.Reviewed, Compiled("Deleted"));

        // The mark that nobody has approved the text wins over a line that is still there.
        _texts.Draft("de", "Deleted", German);
        Assert.Equal(SlotState.Draft, Compiled("Deleted"));
        _texts.Approve("de", "Deleted");

        // Another note for translators can mean another translation, although the English words are the same.
        _texts.SetMessages($"{Deleted.Replace("After one file", "After a folder", StringComparison.Ordinal)},\n{Files}");
        Assert.Equal(SlotState.Draft, Compiled("Deleted"));
        _texts.Sync();
        Assert.Equal(SlotState.NeedsReview, Compiled("Deleted"));
    }

    [Fact]
    public void Entry_without_fuzzy_and_without_a_line_is_judged_as_a_Draft()
    {
        _texts.Draft("de", "Deleted", "{name} wurde aus dem Ordner gelöscht."); // no quotation marks
        _texts.Approve("de", "Deleted");
        var run = _texts.Files.Validate();
        Assert.Equal((0, "0 errors, 1 warnings, 1 notes; 1 entries without a line of the review ledger count as drafts"), (run.ExitCode, run.Output[^1]));
        Assert.Equal(["note V-13", "warning V-11"], run.Findings.Select(f => $"{f.Level} {f.Rule}"));
        Assert.Empty(_texts.Files.Validate("--language", "de", "--reviewed-only").Findings);
    }

    [Fact]
    public void Record_refuses_an_entry_that_would_have_an_error_as_Reviewed_and_ends_with_code_1()
    {
        _texts.Draft("de", "Deleted", "{name} wurde aus dem Ordner gelöscht.");
        _texts.Approve("de", "Deleted");
        _texts.Approve("de", "Files");
        var run = Record();

        Assert.Equal((1, "1 entries recorded, 1 refused"), (run.ExitCode, run.Output[^1]));
        var finding = Assert.Single(run.Findings);
        Assert.Equal((TranslationFixture.PathOf("de"), _texts.Entry("de", "Deleted").TextLines[0] + 1, "error", "V-11"), (finding.File, finding.Line, finding.Level, finding.Rule));
        Assert.StartsWith("Core.Sample.Deleted: ", finding.Message, StringComparison.Ordinal);
        Assert.Equal(["Core.Sample.Files"], Recorded);
    }

    [Fact]
    public void Record_refuses_an_entry_whose_English_text_the_reviewer_has_not_seen()
    {
        _texts.Approve("de", "Deleted");
        _texts.SetMessages($"{Deleted.Replace("form the folder", "for ever", StringComparison.Ordinal)},\n{Files}");
        var run = Record();
        Assert.Equal((1, "0 entries recorded, 1 refused"), (run.ExitCode, run.Output[^1]));
        Assert.Contains("L10N-REVIEW: Core.Sample.Deleted: the entry is not in step with the English text; run filecat-l10n sync", run.Output[0], StringComparison.Ordinal);
        Assert.False(File.Exists(_texts.Files.Full(ReviewLedger.PathOf("de"))));
    }

    [Fact]
    public void Carry_requires_a_matching_base_and_unchanged_review_metadata()
    {
        string corrected = Deleted.Replace("form the", "from the", StringComparison.Ordinal);
        _texts.Approve("de", "Deleted");
        Record();
        _texts.Files.Commit();
        var line = _texts.Ledger("de").Find("Core.Sample.Deleted")!;

        // More than the wording has changed.
        _texts.SetMessages($"{corrected.Replace("After one file", "After a folder", StringComparison.Ordinal)},\n{Files}");
        Refuses("the entry is not in step with the English text; run filecat-l10n sync");
        _texts.Sync();
        Refuses("more than the English wording has changed: note");

        // The wording alone, but the translation is another one than the reviewer saw.
        _texts.SetMessages($"{corrected},\n{Files}");
        _texts.Sync();
        _texts.Change("de", "Deleted", e => e with { Texts = ["„{name}“ wurde gelöscht."] });
        Refuses("the translation has changed since its review");
        _texts.Change("de", "Deleted", e => e with { Texts = [German] });
        Assert.Equal(SlotState.NeedsReview, Compiled("Deleted"));

        // The review was for a text that is older than the base.
        var foreign = new ReviewLedger(_texts.Ledger("de"), [line with { Source = new string('0', 64) }]);
        string good = _texts.Text(ReviewLedger.PathOf("de"));
        _texts.Files.Write(ReviewLedger.PathOf("de"), foreign.Text);
        Refuses("the review was for another text than the one of the base");
        _texts.Files.Write(ReviewLedger.PathOf("de"), good);

        var run = Carry("Core.Sample.Deleted", "Core.Sample.Files"); // nobody has reviewed the second one
        Assert.Equal((0, "1 reviews carried, 0 refused"), (run.ExitCode, run.Output[^1]));
        var entry = _texts.Entry("de", "Deleted");
        Assert.Equal((false, null, German), (entry.IsFuzzy, entry.Previous, entry.Texts[0]));
        var carried = _texts.Ledger("de").Find("Core.Sample.Deleted")!;
        Assert.Equal(line with { Source = EntryNotes.ContractOf(entry)!, Note = carried.Note }, carried);
        Assert.Matches(@"^carried by a-maintainer \d{4}-\d\d-\d\d$", carried.Note);
        Assert.Equal(SlotState.Reviewed, Compiled("Deleted"));
        Assert.Empty(_texts.Files.Validate().Findings);
        Assert.Empty(_texts.Sync());
        Assert.True(_texts.Entry("de", "Files").IsFuzzy);

        Assert.Contains("there is no message and no entry Core.Sample.Gone", Carry("Core.Sample.Gone").Error, StringComparison.Ordinal);

        void Refuses(string problem)
        {
            string file = _texts.Text(TranslationFixture.PathOf("de")), ledger = _texts.Text(ReviewLedger.PathOf("de"));
            var refused = Carry("Core.Sample.Deleted");
            Assert.Equal((1, "0 reviews carried, 1 refused"), (refused.ExitCode, refused.Output[^1]));
            Assert.Contains($"L10N-REVIEW: Core.Sample.Deleted: {problem}", refused.Output[0], StringComparison.Ordinal);
            Assert.Equal((file, ledger), (_texts.Text(TranslationFixture.PathOf("de")), _texts.Text(ReviewLedger.PathOf("de"))));
        }
    }

    [Fact]
    public void Carry_refuses_an_entry_that_would_have_an_error_as_Reviewed()
    {
        _texts.SetMessages($"{Deleted.Replace("“{name}”", "{name}", StringComparison.Ordinal)},\n{Files}");
        _texts.Sync();
        _texts.Draft("de", "Deleted", "{name} wurde aus dem Ordner gelöscht.");
        _texts.Approve("de", "Deleted");
        Record();
        _texts.Files.Commit();
        _texts.SetMessages($"{Deleted},\n{Files}"); // the English text gets quotation marks, and the translation has none
        _texts.Sync();
        var run = Carry("Core.Sample.Deleted");
        Assert.Equal((1, "0 reviews carried, 1 refused"), (run.ExitCode, run.Output[^1]));
        Assert.Equal("V-11", Assert.Single(run.Findings).Rule);
        Assert.True(_texts.Entry("de", "Deleted").IsFuzzy);
    }
}
