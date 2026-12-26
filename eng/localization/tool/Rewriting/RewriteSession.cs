namespace FileCat.Localization.Tool;

/// <summary>What one call of <c>rewrite</c> works with: the product's code, its catalogs, and the rules' lists.</summary>
internal sealed class RewriteSession
{
    public const string Rule = "L10N-REWRITE";

    private readonly Repository _repository;
    private readonly PartsFile _parts;
    private readonly TechnicalPositions _positions;
    private readonly CommandTable _commands;
    private readonly Lazy<TestLiterals> _tests;

    private RewriteSession(Repository repository, PartsFile parts, TechnicalPositions positions, CommandTable commands, IReadOnlyList<string> files, Rewriter rewriter)
    {
        (_repository, _parts, _positions, _commands, Files, Rewriter) = (repository, parts, positions, commands, files, rewriter);
        _tests = new Lazy<TestLiterals>(() => TestLiterals.Read(repository));
    }

    /// <summary>The C# and AXAML files of the product.</summary>
    public IReadOnlyList<string> Files { get; }

    public Rewriter Rewriter { get; }

    /// <summary>Null, with findings, when a data file has an error or the last build does not let the code be read.</summary>
    public static RewriteSession? Open(Repository repository, PartsFile parts, Findings findings)
    {
        var lists = PositionsFile.Read(repository, findings);
        var sources = SourceSet.Read(repository, _ => true, findings);
        var code = ProductCode.Read(repository, findings, isBeingEdited: true);
        if (findings.Errors > 0) return null;
        var positions = new TechnicalPositions(lists);
        var models = new SemanticModels();
        var producers = TextProducers.Of(code, positions, models.Of);
        var commands = CommandTable.Read(code);
        var planner = new SitePlanner(parts, positions, new RoleFinder(code, positions, models), commands, producers, NeededConstants.In(code));
        return new RewriteSession(repository, parts, positions, commands, [.. code.Files.Select(f => f.Path), .. ProductCode.FilesOnDisk(repository, AxamlScanner.Ending)], new Rewriter(ProductWorkspace.Of(repository, code), CatalogBook.Read(repository, sources), planner));
    }

    /// <summary>Converts the texts in the attributes of the AXAML files among some files.</summary>
    /// <returns>What was converted, and what a person has to do in the code-behind.</returns>
    public (IReadOnlyList<ConvertedSite> Converted, IReadOnlyList<SitePlan> ByHand) ConvertAxaml(IEnumerable<string> files)
    {
        var (converted, byHand) = (new List<ConvertedSite>(), new List<SitePlan>());
        foreach (string path in files.Where(f => f.EndsWith(AxamlScanner.Ending, StringComparison.Ordinal)))
        {
            string project = ProductCode.ProjectOf(path)!;
            if (Rewriter.Code.ProjectOf(project) is not { } compilation || AxamlFile.Read(ScannedFile.Read(_repository, path, project), _parts, _commands, compilation) is not { } file) continue;
            converted.AddRange(Rewriter.ConvertAxaml(file));
            byHand.AddRange(file.Texts.Select(t => t.Site).Where(s => s.Problems.Count > 0));
        }
        return (converted, byHand);
    }

    /// <summary>What is left in some files: the statements that a person can accept, and those that a person has to write.</summary>
    public (IReadOnlyList<Proposal> Proposals, IReadOnlyList<SitePlan> ByHand) Propose(IReadOnlyList<string> files)
    {
        var plans = Rewriter.Plan(files);
        // What a rule decides alone is only left when the compiler or a catalog rule refused it.
        foreach (var plan in plans.Where(p => p.IsMechanical)) plan.Doubt("C-01: the conversion as the rule has it is refused");
        var sites = RewriteReport.Ordered(plans.Where(p => p.Problems.Count == 0)).ToArray();
        var (converted, refused) = Rewriter.Preview(sites);
        return ([.. converted.Index().Select(c => new Proposal(c.Index + 1, c.Item, refused.GetValueOrDefault(c.Item.Site)))], [.. plans.Where(p => p.Problems.Count > 0)]);
    }

    /// <summary>
    /// Writes down what people decided in some files, each in the file of its part. What the files had there before is forgotten;
    /// a file that is as the commit has it keeps it.
    /// </summary>
    /// <param name="commit">The version that the conversion began with; null for the merge base with <c>main</c>.</param>
    public void Record(IReadOnlyList<string> files, string? commit, Findings findings, TextWriter output)
    {
        var git = new Git(_repository);
        var before = git.Files(commit ?? git.MergeBase(), files).Where(f => f.Text.ReplaceLineEndings("\n") != TextOf(f.Path).ReplaceLineEndings("\n")).ToArray();
        var conversions = new Recorder(Rewriter, _positions).Record(before, out var left);
        foreach (var (path, line) in left) findings.Warning(path, line, Rule, "the statement that stood here cannot be recorded; after a merge that replaces the file it is a proposal again, or is converted by hand");
        foreach (var part in before.Select(f => f.Path).GroupBy(f => _parts.PartsOf(f).FirstOrDefault()?.Id))
            if (part.Key is { } id) AcceptedFile.Replace(_repository, id, part.ToHashSet(StringComparer.Ordinal), [.. conversions.Where(c => part.Contains(c.File))], output);
            else findings.Error(part.First(), Rule, "the file belongs to no part of the conversion");
    }

    /// <summary>Writes what has changed. Sources keep their byte-order mark and their line ends.</summary>
    public void Save(TextWriter output)
    {
        foreach (var (path, text) in Rewriter.Changed.OrderBy(c => c.Key, StringComparer.Ordinal)) _repository.Write(path, text, output);
    }

    /// <summary>The SHA-256 of each file's text as the run leaves it.</summary>
    public IReadOnlyDictionary<string, string> HashesOf(IEnumerable<string> files) => files.ToDictionary(f => f, f => RewriteReport.Hash(TextOf(f)), StringComparer.Ordinal);

    public IEnumerable<string> TestsWith(string text) => _tests.Value.Holding(text).Select(t => $"{t.File}:{t.Line}");

    /// <summary>A file as the run leaves it.</summary>
    private string TextOf(string file) => Rewriter.Changed.GetValueOrDefault(file) ?? File.ReadAllText(_repository.Full(file));
}
