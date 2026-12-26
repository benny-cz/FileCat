extern alias tool;

using System.Security.Cryptography;
using System.Text;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>stats</c> and the evidence of a review (<c>CONVERSION_RULES.md</c> §8.6): tiers, samples, and what may change after them.</summary>
public sealed class StatsTests : IDisposable
{
    private readonly FixtureRepository _files = new();
    private readonly TranslationFixture _texts;

    public StatsTests()
    {
        _files.RemoveCatalogs();
        _texts = new TranslationFixture(files: _files);
    }

    public void Dispose() => _files.Dispose();

    /// <summary>Names like <c>B07</c>.</summary>
    private static string[] Names(char tier, int count, int first = 1) => [.. Enumerable.Range(first, count).Select(i => $"{tier}{i:00}")];

    private static string Message(string name, string now = "now") => name[0] == 'B'
        ? $$"""    "{{name}}": { "text": "Folder {{name}} is here {{now}}.", "role": "status" }"""
        : $$"""    "{{name}}": { "text": "Folder {{name}} was not opened {{now}}.", "role": "error" }""";

    /// <summary>Writes these messages of the tiers B and C with German drafts, and commits them.</summary>
    private void Write(params string[] names)
    {
        _texts.SetMessages(string.Join(",\n", names.Select(n => Message(n))));
        _texts.Sync();
        Draft(names);
        _files.Commit();
    }

    private void Draft(IEnumerable<string> names, string now = "jetzt") => _texts.Change("de", names, e => e with
    {
        Texts = [e.Id[^3] == 'B' ? $"Ordner {e.Id[^3..]} ist {now} hier." : $"Ordner {e.Id[^3..]} ging {now} nicht auf."],
        Flags = [PoEntry.Fuzzy],
        Previous = null,
    });

    private ToolRun Stats(params string[] options) => _texts.Run("stats", ["--language", "de", .. options]);

    private void Draw(char tier, int size, string seed = "de:1")
    {
        var run = Stats("--sample", $"{size}", "--tier", $"{tier}", "--seed", seed);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
    }

    private string SamplePath(char tier) => $"lang/de/SAMPLE-{tier}.tsv";

    private string[] Sampled(char tier) => [.. _texts.Text(SamplePath(tier)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split('\t')[0]["Core.Sample.".Length..])];

    /// <summary>Gives the rows of a sample these verdicts, the last one to all that are left.</summary>
    private void Judge(char tier, params string[] verdicts)
    {
        string[] lines = _texts.Text(SamplePath(tier)).TrimEnd('\n').Split('\n');
        _files.Write(SamplePath(tier), string.Join('\n', lines.Index().Select(l => l.Index == 0 ? l.Item : $"{l.Item.Split('\t')[0]}\t{verdicts[Math.Min(l.Index - 1, verdicts.Length - 1)]}\ta-reviewer\t2027-01-31")) + "\n");
    }

    private void SetRegistry(string state, string more = "") => _files.Change(FixtureRepository.Languages, "nplurals=2; plural=(n != 1);\",\n      \"state\": \"preview\", \"enabled\": false, \"match\": [\"de\"]", $"nplurals=2; plural=(n != 1);\",\n      \"state\": \"{state}\", \"enabled\": true, {more} \"match\": [\"de\"]");

    private static string Row(ToolRun run, string start) => Assert.Single(run.Output, l => l.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void Every_role_has_a_tier()
    {
        Assert.Equal(CatalogSchema.Roles.Order(StringComparer.Ordinal), Tiers.Roles.SelectMany(t => t.Value).Order(StringComparer.Ordinal));
        Assert.Equal((16, 12, 4), (Tiers.Roles[Tier.A].Length, Tiers.Roles[Tier.B].Length, Tiers.Roles[Tier.C].Length));
    }

    [Fact]
    public void Counts_by_state_and_tier_with_a_line_for_safety()
    {
        _texts.SetMessages("""
            "Open": { "text": "Open the folder now", "role": "button" },
            "Failed": { "text": "FileCat could not open {name}.", "args": { "name": "name" }, "role": "error", "safety": true },
            "Files": { "text": { "one": "{count} file is here now.", "other": "{count} of the files are here now." }, "args": { "count": "count" }, "plural": "count", "role": "status" },
            "Moved": { "text": { "windows": "It is in the Recycle Bin.", "linux": "It is in the trash folder now." }, "args": { "system": { "type": "enum", "of": "FileCat.Core.Localization.HostSystem", "members": ["windows", "linux"] } }, "select": "system", "role": "status" },
            "Used": { "text": "Another program uses it", "role": "inspectorValue" },
            "Logged": { "text": "A line for the log alone", "role": "status", "english": true, "note": "A script reads it." }
            """);
        _texts.Sync();
        _texts.Review("de", "Open", "Den Ordner jetzt öffnen");
        _texts.Draft("de", "Failed", "FileCat konnte {name} nicht öffnen.");
        _texts.Change("de", "Failed", e => e with { Previous = ["FileCat cannot open {name}."] });
        _texts.Draft("de", "Files", "{count} Datei ist jetzt hier.", "{count} Dateien sind jetzt hier.");
        _texts.Draft("de", "Moved[windows]", "Das ist im Papierkorb."); // the other text is missing, and so the message is

        Assert.Equal(
            [
                "| Language | Texts | Messages | Words | Reviewed | Draft | Needs review | Missing |",
                "|---|---|--:|--:|--:|--:|--:|--:|",
                "| de | tier A | 2 | 8 | 1 (4 words) | 0 | 1 (4 words) | 0 |",
                "| de | tier B | 2 | 13 | 0 | 1 (6 words) | 0 | 1 (7 words) |",
                "| de | tier C | 1 | 4 | 0 | 0 | 0 | 1 (4 words) |",
                "| de | safety | 1 | 4 | 0 | 0 | 1 (4 words) | 0 |",
                "| de | all | 5 | 25 | 1 (4 words) | 1 (6 words) | 1 (4 words) | 2 (11 words) |",
            ],
            Stats().Output);

        // A line for each language that has translation files, switched on or not.
        var all = _texts.Run("stats");
        Assert.Equal(["cs", "de", "es", "fr", "he", "pl", "pt-BR", "ru", "sk", "uk", "zh-Hans"], all.Output.Where(l => l.Contains(" | all | ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]).Order(StringComparer.Ordinal));
        Assert.Equal(2, _texts.Run("stats", "--language", "xx").ExitCode);
        Assert.Equal(2, Stats("--samples", "--notes").ExitCode);
    }

    [Fact]
    public void Component_table_and_rows_that_are_wider_on_purpose()
    {
        _texts.SetMessages(Message("B01"));
        _files.WriteMessages("""
            "Keys": { "fit": ["{enter} Open the folder   {esc} Back to the list", "{enter} Open  {esc} Back"], "args": { "enter": { "type": "key", "chord": "Enter" }, "esc": { "type": "key", "chord": "Escape" } }, "role": "hint", "note": "Keys of the page." }
            """, "FileCat.Terminal", "src/FileCat.Terminal/Messages");
        _texts.Sync();
        string path = TranslationFixture.PathOf("de", "FileCat.Terminal");
        var file = _texts.Read(path);
        _files.Write(path, PoWriter.Write(file with { Entries = [.. file.Entries.Select(e => e with { Texts = [e.Id.EndsWith('1') ? "{enter} Den Ordner öffnen   {esc} Zurück zur Liste" : "{enter} Öffnen  {esc} Zurück"], Flags = [PoEntry.Fuzzy], Comments = e.Id.EndsWith('2') ? ["Width exception: no shorter word is clear"] : [] })] }));

        var run = Stats("--by-component");
        Assert.Equal("| de | FileCat.Core | 1 | 5 | 0 | 0 | 0 | 1 (5 words) |", run.Output[2]);
        Assert.Equal("| de | FileCat.Terminal | 1 | 7 | 0 | 1 (7 words) | 0 | 0 |", run.Output[3]);
        Assert.Matches(@"^de: Terminal\.Sample\.Keys@2 takes \d+ cells: no shorter word is clear$", run.Output[^1]);
    }

    [Fact]
    public void Sample_is_drawn_from_one_tier_and_is_the_same_for_the_same_seed()
    {
        string[] b = Names('B', 10), c = Names('C', 5);
        Write([.. b, .. c]);
        Draw('B', 4);

        var expected = b.OrderBy(n => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"de:1\nCore.Sample.{n}"))), StringComparer.Ordinal).Take(4).Order(StringComparer.Ordinal);
        Assert.Equal(expected, Sampled('B'));

        // A sample is drawn once.
        string first = _texts.Text(SamplePath('B'));
        var again = Stats("--sample", "4", "--tier", "B", "--seed", "de:2");
        Assert.Equal((1, "filecat-l10n: tier B of de has its sample already, and a sample is drawn once"), (again.ExitCode, again.Output[0]));
        Assert.Equal(first, _texts.Text(SamplePath('B')));
        File.Delete(_files.Full(SamplePath('B')));
        File.Delete(_files.Full(Population.PathOf("de", Tier.B)));
        Draw('B', 4);
        Assert.Equal(first, _texts.Text(SamplePath('B')));

        // A small tier is read as a whole. What the reviewer sees is what the next promotion compares with.
        var small = Stats("--sample", "6", "--tier", "C", "--seed", "de:1");
        Assert.Equal("tier C of de has 5 messages; a reviewer reads all of them", small.Output[^1]);
        Assert.False(File.Exists(_files.Full(SamplePath('C'))));
        Assert.Equal(6, _texts.Text(Population.PathOf("de", Tier.C)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        foreach (string[] wrong in new string[][] { ["--sample", "4", "--tier", "A", "--seed", "x"], ["--sample", "4", "--tier", "B"], ["--sample", "x", "--tier", "B", "--seed", "x"], ["--sample", "4", "--seed", "x"] })
            Assert.Equal(2, Stats(wrong).ExitCode);
        Assert.Equal(2, _texts.Run("stats", "--sample", "4", "--tier", "B", "--seed", "x").ExitCode); // of which language?
    }

    [Fact]
    public void Sample_names_a_commit_that_has_its_texts()
    {
        Write(Names('B', 4));
        Draft(["B01"], "nun");
        var run = Stats("--sample", "2", "--tier", "B", "--seed", "de:1");
        Assert.Equal((1, "filecat-l10n: lang/de/FileCat.Core/Sample.po is not as in the last commit, which the sample names"), (run.ExitCode, run.Output[0]));
        _files.Commit();
        Draw('B', 2);
    }

    [Fact]
    public void Sample_file_has_the_seed_line_and_four_columns()
    {
        _texts.SetMessages($$"""
            {{Message("B01")}},
            "B02": { "text": { "windows": "It is in the Recycle Bin.", "linux": "It is in the trash folder." }, "args": { "system": { "type": "enum", "of": "FileCat.Core.Localization.HostSystem", "members": ["windows", "linux"] } }, "select": "system", "role": "status" }
            """);
        _texts.Sync();
        _texts.Draft("de", "B01", "Ordner B01 ist jetzt hier.");
        _files.Commit();
        Draw('B', 1, "de:abc");

        string id = Assert.Single(Sampled('B')), head = new Git(new Repository(_files.Root)).Head();
        Assert.Equal($"# seed de:abc, drawn at {head}\nCore.Sample.{id}\t\t\t\n", _texts.Text(SamplePath('B')));
        var (one, linux, windows) = (_texts.Entry("de", "B01"), _texts.Entry("de", "B02[linux]"), _texts.Entry("de", "B02[windows]"));
        string contracts = Fingerprint.Of([EntryNotes.ContractOf(windows)!, EntryNotes.ContractOf(linux)!]), texts = Fingerprint.Of([Fingerprint.Of([""]), Fingerprint.Of([""])]); // in the order of the members
        Assert.Equal(
            $"# version 1, drawn at {head}, tier B, size 1, seed de:abc\nCore.Sample.B01\t{EntryNotes.ContractOf(one)}\t{Fingerprint.Of(one.Texts)}\nCore.Sample.B02\t{contracts}\t{texts}\n",
            _texts.Text(Population.PathOf("de", Tier.B)));
    }

    [Fact]
    public void Samples_option_requires_exact_draw_and_current_approvals()
    {
        Write(Names('B', 10));
        Assert.Equal("| de | B | 0 | 0 | 0 | the messages were not recorded when the review began |", Row(Stats("--samples"), "| de | B"));
        Draw('B', 8);
        string drawn = _texts.Text(SamplePath('B'));
        string[] sampled = Sampled('B');

        Is("| de | B | 8 | 0 | 0 | 8 messages of the sample have no verdict |");
        Judge('B', "ok");
        Is("| de | B | 8 | 8 | 0 | 8 messages of the sample have no approval |");
        _texts.Review("de", sampled);
        Is("| de | B | 8 | 8 | 0 | accepted |");
        string accepted = _texts.Text(SamplePath('B'));

        // Up to six texts may have meant something else before the reviewer corrected them.
        Judge('B', "meaning", "meaning", "meaning", "meaning", "meaning", "meaning", "style");
        Is("| de | B | 8 | 8 | 6 | accepted |");
        Judge('B', "meaning", "meaning", "meaning", "meaning", "meaning", "meaning", "meaning", "ok");
        Is("| de | B | 8 | 8 | 7 | 7 texts of the sample meant something else; the most is 6 |");
        Judge('B', "ok", "good");
        Is("| de | B | 8 | 1 | 0 | 7 messages of the sample have no verdict |");

        // The rows are exactly those that were drawn.
        string[] lines = accepted.TrimEnd('\n').Split('\n');
        Set(lines[..^1]);
        Is("| de | B | 7 | 7 | 0 | the sample does not have exactly the messages that were drawn |");
        Set(lines[0]);
        Is("| de | B | 0 | 0 | 0 | the sample is missing |");
        Set([.. lines, lines[^1]]);
        Is("| de | B | 9 | 9 | 0 | lang/de/SAMPLE-B.tsv is damaged in line 10: “Core.Sample.");
        string other = Names('B', 10).Except(sampled).First();
        Set([lines[0], .. lines[1..].Select((l, i) => i == 0 ? l.Replace(sampled[0], other, StringComparison.Ordinal) : l).Order(StringComparer.Ordinal)]);
        Is("| de | B | 8 | 8 | 0 | the sample does not have exactly the messages that were drawn |");
        Set([lines[0].Replace("de:1", "de:2", StringComparison.Ordinal), .. lines[1..]]);
        Is("| de | B | 8 | 8 | 0 | lang/de/SAMPLE-B.tsv is damaged in line 1: the first line names another draw than the population |");
        File.Delete(_files.Full(SamplePath('B')));
        Is("| de | B | 0 | 0 | 0 | the sample is missing |");

        // An approval is for the text as it was.
        _files.Write(SamplePath('B'), accepted);
        Draft([sampled[0]], "nun");
        Is("| de | B | 8 | 8 | 0 | 1 messages of the sample have no approval |");
        Assert.NotEqual(drawn, accepted);

        void Is(string row) => Assert.StartsWith(row, Row(Stats("--samples"), "| de | B"), StringComparison.Ordinal);
        void Set(params string[] rows) => _files.Write(SamplePath('B'), string.Join('\n', rows) + "\n");
    }

    [Fact]
    public void Promotion_needs_current_approval_for_changed_or_added_IDs()
    {
        string[] b = Names('B', 6), c = Names('C', 2);
        Write([.. b, .. c]);
        Draw('B', 3);
        Draw('C', 3); // more than there are
        Judge('B', "ok");
        Assert.Equal(
            [
                "lang/de/REVIEW.tsv: 3 messages (Core.Sample." + string.Join(", Core.Sample.", Sampled('B')) + ") of the tiers B and C were drawn, added or changed since the review began and have no approval; the most is 0",
                "lang/de/SAMPLE-C.population.tsv: nothing speaks for tier C: no sample was drawn; and 2 messages (Core.Sample.C01, Core.Sample.C02) have no approval",
                "lang/languages.json: the language de is a reviewed one and names no reviewer",
            ],
            Problems("--promotion"));

        SetRegistry("preview", "\"reviewers\": [\"a-reviewer\"],");
        _texts.Review("de", [.. Sampled('B'), .. c]);
        Assert.Empty(Problems("--promotion"));

        // A text that no sample speaks for: the drafter has another idea, the English text changes, a message is new.
        string free = b.Except(Sampled('B')).First();
        Draft([free], "nun");
        Assert.Contains($"1 messages (Core.Sample.{free}) of the tiers B and C were drawn, added or changed", Assert.Single(Problems("--promotion")), StringComparison.Ordinal);
        _texts.Review("de", [free]);
        Assert.Empty(Problems("--promotion"));
        _texts.SetMessages(string.Join(",\n", [.. b.Select(n => Message(n, n == free ? "again" : "now")), .. c.Select(n => Message(n)), Message("B99")]));
        _texts.Sync();
        Draft(["B99"]);
        Assert.Contains($"2 messages (Core.Sample.{free}, Core.Sample.B99) of the tiers B and C", Assert.Single(Problems("--promotion")), StringComparison.Ordinal);
        _texts.Review("de", [free, "B99"]);
        Assert.Empty(Problems("--promotion"));

        // A message that is gone needs nobody.
        _texts.SetMessages(string.Join(",\n", [.. b.Skip(1).Select(n => Message(n, n == free ? "again" : "now")), .. c.Select(n => Message(n)), Message("B99")]));
        _texts.Sync();
        Assert.Empty(Problems("--promotion"));

        Assert.Equal(2, _files.Validate("--promotion").ExitCode); // which language?
        Assert.Equal(2, _files.Validate("--promotion", "--release", "--language", "de").ExitCode);
        Assert.Equal(2, _files.Validate("--release", "--component", "FileCat.Core").ExitCode);
    }

    /// <summary>What <c>validate</c> says against the state of German; anything else fails the test.</summary>
    private string[] Problems(string option, string level = "error")
    {
        var run = _files.Validate(option, "--language", "de");
        Assert.All(run.Findings, f => Assert.Equal((level, "V-15"), (f.Level, f.Rule)));
        Assert.Equal(run.Findings.Count > 0 && level == "error" ? 1 : 0, run.ExitCode);
        return [.. run.Findings.Select(f => $"{f.File}: {f.Message}").Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Release_counts_redrafted_changes_against_the_frozen_population()
    {
        string[] b = Names('B', 24), c = Names('C', 4);
        Write([.. b, .. c]);
        Draw('B', 3);
        Draw('C', 2);
        Judge('B', "ok");
        Judge('C', "ok");
        _texts.Review("de", [.. Sampled('B'), .. Sampled('C')]);
        SetRegistry("reviewed", "\"reviewers\": [\"a-reviewer\"],");
        Assert.Empty(Problems("--release"));

        // Twenty messages of both tiers have a new text and a new draft.
        string[] changed = [.. b.Except(Sampled('B')).Take(19), .. c.Except(Sampled('C')).Take(1)];
        Change(changed);
        Assert.Empty(Problems("--release"));
        Assert.Contains("20 messages", Assert.Single(Problems("--promotion")), StringComparison.Ordinal);

        Change([.. changed, c.Except(changed).Except(Sampled('C')).First()]);
        Assert.Matches(@"^lang/de/REVIEW\.tsv: 21 messages \(Core\.Sample\.B\d\d, .*, …\) of the tiers B and C .* have no approval; the most is 20$", Assert.Single(Problems("--release")));
        Assert.Single(_files.Validate().Findings, f => (f.Level, f.Rule) == ("warning", "V-15"));

        // One approval is enough again.
        _texts.Review("de", [changed[0]]);
        Assert.Empty(Problems("--release"));

        void Change(string[] names)
        {
            _texts.SetMessages(string.Join(",\n", b.Concat(c).Select(n => Message(n, names.Contains(n) ? "again" : "now"))));
            _texts.Sync();
            Draft(names, "wieder");
        }
    }

    [Fact]
    public void Tier_that_was_read_in_full_has_a_population_and_no_sample()
    {
        string[] b = Names('B', 5);
        Write(b);
        Draw('B', 3);
        Judge('B', "meaning"); // three are not too many here, but the reviewer reads the others too
        Assert.Equal((1, "filecat-l10n: 5 messages of tier B have no approval; --sample 0 records a tier that was read in full"), (Stats("--sample", "0", "--tier", "B", "--seed", "full") is var early ? early.ExitCode : 0, early.Output[0]));
        _texts.Review("de", b);
        _files.Commit();
        Draw('B', 0, "full");

        Assert.False(File.Exists(_files.Full(SamplePath('B'))));
        Assert.Equal("| de | B | 0 | 0 | 0 | read in full |", Row(Stats("--samples"), "| de | B"));
        SetRegistry("reviewed", "\"reviewers\": [\"a-reviewer\"],");
        Assert.Empty(Problems("--promotion"));

        // No sample speaks for a text whose approval is lost, so it is not one of the twenty.
        string ledger = _texts.Text(ReviewLedger.PathOf("de"));
        _files.Write(ReviewLedger.PathOf("de"), string.Join('\n', ledger.Split('\n').Skip(1)));
        Assert.Equal("lang/de/SAMPLE-B.population.tsv: nothing speaks for tier B: no sample was drawn; and 1 messages (Core.Sample.B01) have no approval",
            Assert.Single(_files.Validate("--release", "--language", "de").Findings.Where(f => f.Rule == "V-15").Select(f => $"{f.File}: {f.Message}")));
    }

    [Fact]
    public void Mixed_sample_takes_its_three_groups()
    {
        string[] Group(string prefix, int count, string text, string args) => [.. Enumerable.Range(1, count).Select(i => $$"""    "{{prefix}}{{i}}": { "text": "{{text}} {{i}}", "args": { {{args}} }, "role": "status", "note": "A text of a test." }""")];
        _texts.SetMessages(string.Join(",\n",
        [
            .. Group("Mixed", 5, "The folder {name} has {count} files in line", "\"name\": \"name\", \"count\": \"count\""),
            .. Group("Measured", 4, "The copy takes {time} in all for part", "\"time\": \"duration\""),
            .. Group("Keyed", 4, "Press {key} to go on with part", "\"key\": { \"type\": \"key\", \"chord\": \"Enter\" }"),
            .. Group("Plain", 9, "Nothing is here to see in part", ""),
        ]));
        _texts.Sync();
        _files.Commit();

        var run = Stats("--sample-mixed", "8", "--seed", "he:1");
        Assert.Equal((0, "written: artifacts/l10n/sample-mixed-de.tsv"), (run.ExitCode, run.Output[^1]));
        string[] lines = _texts.Text("artifacts/l10n/sample-mixed-de.tsv").TrimEnd('\n').Split('\n');
        Assert.StartsWith("# seed he:1, drawn at ", lines[0], StringComparison.Ordinal);
        Assert.Equal(["Keyed: 2", "Measured: 2", "Mixed: 4"], lines[1..].GroupBy(l => l.Split('\t')[0]["Core.Sample.".Length..].TrimEnd("123456789".ToCharArray())).Select(g => $"{g.Key}: {g.Count()}").Order(StringComparer.Ordinal));
        Assert.All(lines[1..], l => Assert.EndsWith("\t\t\t", l, StringComparison.Ordinal));

        Assert.Equal("only 13 messages have the placeholders", Stats("--sample-mixed", "40", "--seed", "he:1").Output[^1]);
    }

    [Fact]
    public void Consistency_lists_equal_English_with_different_translations_and_terms_with_two_forms()
    {
        _files.WriteGlossary([], FixtureRepository.Term("folder", "folder", "\"de\": [{ \"text\": \"Ordner\", \"vendor\": true }, { \"text\": \"Verzeichnis\" }, { \"text\": \"Ord.\", \"short\": true }]"));
        _texts.SetMessages("""
            "Gone1": { "text": "The folder is gone now.", "role": "status" },
            "Gone2": { "text": "The folder is gone now.", "role": "status" },
            "Gone3": { "text": "The folder is gone now.", "role": "status" },
            "GoneTitle": { "text": "The folder is gone now.", "role": "title" },
            "Other": { "text": "The file is gone now.", "role": "status" }
            """);
        _texts.Sync();
        _texts.Draft("de", "Gone1", "Der Ordner ist weg.");
        _texts.Draft("de", "Gone2", "Der Ordner ist weg.");
        _texts.Draft("de", "GoneTitle", "Der Ordner ist verschwunden."); // another role can have other words
        Assert.Equal("de: 0 differences", Stats("--consistency").Output[^1]);

        _texts.Draft("de", "Gone3", "Das Verzeichnis ist weg.");
        Assert.Equal("de: 2 differences", Stats("--consistency").Output[^1]);
        Assert.Equal(
            "text\tstatus\tThe folder is gone now.\t“Der Ordner ist weg.”: Core.Sample.Gone1, Core.Sample.Gone2\t“Das Verzeichnis ist weg.”: Core.Sample.Gone3\n"
                + "term\tfolder\tfolder\t“Ordner”: Core.Sample.Gone1, Core.Sample.Gone2, Core.Sample.GoneTitle\t“Verzeichnis”: Core.Sample.Gone3\n",
            _texts.Text("artifacts/l10n/consistency-de.tsv"));
    }

    [Fact]
    public void Notes_lists_draft_and_review_notes()
    {
        _texts.SetMessages($"{Message("B01")},\n{Message("B02")},\n\"Ask\": {{ \"text\": \"Delete the folder for ever?\", \"role\": \"question\", \"safety\": true }}");
        _texts.Sync();
        _texts.Change("de", "B01", e => e with { Comments = ["Draft note: is it a folder of the archive?", "An ordinary comment", "Review note: what is “here”?", "Review note answered: the panel"] });
        _texts.Change("de", "Ask", e => e with { Comments = ["Review note: which folder?"] });

        Assert.Equal("written: artifacts/l10n/notes-de.tsv", Stats("--notes").Output[^1]);
        Assert.Equal("Core.Sample.Ask\treview\twhich folder?\nCore.Sample.B01\tdraft\tis it a folder of the archive?\nCore.Sample.B01\treview\twhat is “here”?\n", _texts.Text("artifacts/l10n/notes-de.tsv"));
        Assert.Equal(["de: Core.Sample.Ask, tier A, critical for safety: which folder?"], Stats("--notes", "--open").Output);
    }

    [Fact]
    public void Release_table_lists_the_enabled_languages_with_state_and_reviewers()
    {
        _texts.SetMessages(Message("B01"));
        _files.Change(FixtureRepository.Languages, "\"poPluralForms\": \"nplurals=3; plural=(n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;\",\n      \"state\": \"preview\", \"enabled\": false, \"match\": [\"es\"]", "\"poPluralForms\": \"nplurals=3; plural=(n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;\",\n      \"state\": \"preview\", \"enabled\": true, \"match\": [\"es\"]");
        SetRegistry("reviewed", "\"reviewers\": [\"Anna N.\", \"b|c\"],");
        Assert.Equal(
            ["| Language | State | Reviewed by |", "|---|---|---|", "| Deutsch | Reviewed | Anna N., b\\|c |", "| Español | Preview | |"],
            _texts.Run("stats", "--release-table").Output.Take(2).Concat(_texts.Run("stats", "--release-table").Output.Skip(2).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void English_only_component_is_left_out()
    {
        _texts.SetMessages(Message("B01"));
        _files.WriteMessages(Message("B02"), "FileCat.ShellHost", "src/FileCat.ShellHost/Messages");
        Assert.Equal("| de | all | 2 | 10 | 0 | 0 | 0 | 2 (10 words) |", Row(Stats(), "| de | all"));
        _files.Change("eng/localization/parts.json", "\"englishOnlyComponents\": []", "\"englishOnlyComponents\": [\"FileCat.ShellHost\"]");
        Assert.Equal("| de | all | 1 | 5 | 0 | 0 | 0 | 1 (5 words) |", Row(Stats(), "| de | all"));
        Assert.DoesNotContain(Stats("--by-component").Output, l => l.Contains("ShellHost", StringComparison.Ordinal));
    }
}
