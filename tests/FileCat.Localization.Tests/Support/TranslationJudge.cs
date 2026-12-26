extern alias tool;

using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>Asks the rules about translations of one message into one language. The translations need no file.</summary>
internal sealed class TranslationJudge
{
    private readonly SourceEntry _source;
    private readonly TranslationRules _rules;
    private readonly string[] _comments;

    /// <param name="body">The message, which is <c>Core.Sample.Case</c> then.</param>
    /// <param name="entry">What follows the message's name in the entry's ID.</param>
    /// <param name="id">Another entry of the repository that the translations are for.</param>
    public TranslationJudge(FixtureRepository files, string language, string body, string entry = "", string? id = null)
    {
        files.WriteMessages($"\"Case\": {body}");
        var findings = new Findings();
        var repository = new Repository(files.Root);
        var set = SourceSet.Read(repository, _ => true, findings);
        var rules = set.Rules(findings);
        foreach (var catalog in set.Catalogs) rules.Check(catalog);
        var own = TranslationSet.Read(repository, set, set.Languages!.Find(language)!, _ => true, findings);
        Assert.True(findings.Errors == 0, string.Join('\n', findings.All.Select(f => f.Message)));
        (_source, _rules, _comments) = (set.FindEntry(id ?? "Core.Sample.Case" + entry)!, new TranslationRules(set, own, new TermFinder(set.Glossary)), []);
    }

    private TranslationJudge(TranslationJudge other, string[] comments) => (_source, _rules, _comments) = (other._source, other._rules, comments);

    /// <summary>The same for entries with a translator's comments.</summary>
    public TranslationJudge With(params string[] comments) => new(this, comments);

    /// <summary>Nothing is wrong with a translation.</summary>
    public void Accepts(params string[] texts)
    {
        var problems = Check(texts);
        Assert.True(problems.Count == 0, Told(texts, problems));
    }

    /// <summary>No build accepts the translation.</summary>
    public void Refuses(string rule, string words, params string[] texts) => HasOne(rule, words, FindingLevel.Error, FindingLevel.Error, texts);

    /// <summary>A draft can be so, an approved translation not.</summary>
    public void Doubts(string rule, string words, params string[] texts) => HasOne(rule, words, FindingLevel.Warning, FindingLevel.Error, texts);

    /// <summary>A person has to look at the translation.</summary>
    public void Warns(string rule, string words, params string[] texts) => HasOne(rule, words, FindingLevel.Warning, FindingLevel.Warning, texts);

    private void HasOne(string rule, string words, FindingLevel inDraft, FindingLevel inReviewed, string[] texts)
    {
        var problems = Check(texts);
        Assert.True(problems.Count == 1, Told(texts, problems));
        Assert.Equal((rule, inDraft, inReviewed), (problems[0].Rule, problems[0].InDraft, problems[0].InReviewed));
        Assert.Contains(words, problems[0].Message, StringComparison.Ordinal);
    }

    private IReadOnlyList<EntryProblem> Check(string[] texts) => _rules.Check(_source, new PoEntry { Id = _source.Id, English = _source.English, Texts = texts, Comments = _comments });

    private static string Told(string[] texts, IEnumerable<EntryProblem> problems) => string.Join('\n', texts.Concat(problems.Select(p => $"{p.Rule}: {p.Message}")));
}
