extern alias tool;

using System.Text;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>The fixture repository with an area <c>Core.Sample</c> of the test's own messages, and the translation files that <c>sync</c> makes of it.</summary>
internal sealed class TranslationFixture : IDisposable
{
    public const string Component = "FileCat.Core", Area = "Sample";
    public const string Reviewer = "a-reviewer", MergeRequest = "!1", ReviewDate = "2027-01-31";

    /// <param name="files">A repository that the test has already; without it the fixture has its own.</param>
    public TranslationFixture(string messages = "", FixtureRepository? files = null)
    {
        Files = files ?? new FixtureRepository();
        if (messages.Length > 0) SetMessages(messages);
    }

    public FixtureRepository Files { get; }

    public void Dispose() => Files.Dispose();

    public void SetMessages(string messages) => Files.WriteMessages(messages, area: Area);

    /// <summary>Runs <c>sync</c>, which has to succeed, and gives the paths of the files that it wrote and removed.</summary>
    public IReadOnlyList<string> Sync(params string[] options)
    {
        var run = Run("sync", options);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        return [.. run.Output.Where(l => l.StartsWith("written: ", StringComparison.Ordinal) || l.StartsWith("removed: ", StringComparison.Ordinal))];
    }

    /// <summary>Runs a verb of one or two words.</summary>
    public ToolRun Run(string verb, params string[] options) => FixtureRepository.Run([.. verb.Split(' '), "--root", Files.Root, .. options]);

    public static string PathOf(string language, string component = Component, string area = Area) => TranslationFile.PathOf(language, component, area);

    public string Text(string path) => File.ReadAllText(Files.Full(path));

    public PoFile Read(string path)
    {
        var findings = new Findings();
        var file = PoReader.Read(SourceText.Of(path, File.ReadAllBytes(Files.Full(path)), findings)!, findings);
        Assert.Empty(findings.All);
        return file!;
    }

    /// <summary>An entry of the area <c>Core.Sample</c>, by what follows the area in its ID: <c>Deleted[trash]@2</c>.</summary>
    public PoEntry Entry(string language, string name) => Assert.Single(Read(PathOf(language)).Entries, e => e.Id == $"Core.{Area}.{name}" && !e.IsObsolete);

    /// <summary>Changes an entry of the area as a translator's editor would.</summary>
    public void Change(string language, string name, Func<PoEntry, PoEntry> change) => Change(language, [name], change);

    public void Change(string language, IEnumerable<string> names, Func<PoEntry, PoEntry> change)
    {
        var file = Read(PathOf(language));
        var ids = names.Select(n => $"Core.{Area}.{n}").ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ids.Count, file.Entries.Count(e => ids.Contains(e.Id) && !e.IsObsolete));
        Files.Write(PathOf(language), Encoding.UTF8.GetBytes(PoWriter.Write(file with { Entries = [.. file.Entries.Select(e => ids.Contains(e.Id) && !e.IsObsolete ? change(e) : e)] })));
    }

    /// <summary>Gives an entry a draft: one text, or one per plural category.</summary>
    public void Draft(string language, string name, params string[] texts) =>
        Change(language, name, e => e with { Texts = texts, Flags = [PoEntry.Fuzzy, .. e.Flags.Where(f => f != PoEntry.Fuzzy)] });

    /// <summary>Takes away the mark of an entry that nobody has approved, as a reviewer's editor does.</summary>
    public void Approve(string language, string name) => Change(language, name, e => e with { Flags = [.. e.Flags.Where(f => f != PoEntry.Fuzzy)], Previous = null });

    /// <summary>Gives an entry these texts and a line of the review ledger for them.</summary>
    public void Review(string language, string name, params string[] texts)
    {
        Draft(language, name, texts);
        Review(language, [name]);
    }

    /// <summary>Approves entries as they stand, and records it.</summary>
    public void Review(string language, IReadOnlyCollection<string> names)
    {
        Change(language, names, e => e with { Flags = [.. e.Flags.Where(f => f != PoEntry.Fuzzy)], Previous = null });
        var ledger = Ledger(language);
        foreach (var entry in Read(PathOf(language)).Entries.Where(e => !e.IsObsolete && names.Contains(e.Id[$"Core.{Area}.".Length..])))
            ledger.Set(new ReviewLine(entry.Id, EntryNotes.ContractOf(entry)!, Fingerprint.Of(entry.Texts), Reviewer, ReviewDate, MergeRequest, ""));
        Files.Write(ReviewLedger.PathOf(language), ledger.Text);
    }

    public ReviewLedger Ledger(string language)
    {
        var findings = new Findings();
        var ledger = ReviewLedger.Read(new Repository(Files.Root), language, findings);
        Assert.Empty(findings.All);
        return ledger;
    }
}
