using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary><c>rewrite</c>: moves the texts of source files into the catalogs (<c>CONVERSION_RULES.md</c> §8.3).</summary>
internal static class RewriteVerb
{
    private const string ReportOption = "--report", AcceptOption = "--accept", BaseOption = "--base";
    private const string DryRunSwitch = "--dry-run", ChangedSwitch = "--changed", RecordSwitch = "--record";

    public static Verb Verb { get; } = new("rewrite",
        $"({FileSelection.PartOption} <part> | {FileSelection.FilesOption} <glob>… | {ChangedSwitch}) [{ReportOption} <file>] [{DryRunSwitch}]\n"
            + $"  rewrite {AcceptOption} <report> <number or range>… [{BaseOption} <commit>]\n"
            + $"  rewrite {RecordSwitch} ({FileSelection.PartOption} <part> | <glob>…) [{BaseOption} <commit>]",
        [FileSelection.PartOption, FileSelection.FilesOption, ReportOption, AcceptOption, BaseOption], [ChangedSwitch, DryRunSwitch, RecordSwitch], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        SdkCompiler.Load(repository);
        return options.One(AcceptOption) is { } report ? Accept(repository, options, report, output)
            : options.Has(RecordSwitch) ? Record(repository, options, output)
            : Convert(repository, options, output);
    }

    /// <summary>Converts what the rules decide, and what was accepted before, and reports the rest.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Convert(Repository repository, Options options, TextWriter output)
    {
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var selection = FileSelection.Of(options, parts);
        bool isChanged = options.Has(ChangedSwitch);
        if (selection.IsAll != isChanged) throw new UsageException($"rewrite needs one of {FileSelection.PartOption}, {FileSelection.FilesOption} and {ChangedSwitch}");
        var changed = isChanged ? new Git(repository) is var git ? git.Changed(git.MergeBase()).ToHashSet(StringComparer.Ordinal) : null : null;
        var session = RewriteSession.Open(repository, parts, findings);
        if (session is null) return ToolMain.Report(findings, output);
        string[] files = [.. session.Files.Where(f => changed?.Contains(f) ?? selection.Contains(f))];

        var known = files.ToHashSet(StringComparer.Ordinal);
        var again = session.Rewriter.Replay([.. AcceptedFile.ReadAll(repository, findings).Where(a => known.Contains(a.File))], out var refused);
        foreach (var (conversion, line, reason) in refused) findings.Warning(conversion.File, line, RewriteSession.Rule, $"the accepted conversion of the statement is not possible any more: {reason}");
        var (inAxaml, setInCode) = session.ConvertAxaml(files);
        IReadOnlyList<ConvertedSite> converted = [.. session.Rewriter.ConvertMechanical(files), .. inAxaml];
        var (proposals, inCode) = session.Propose(files);
        IReadOnlyList<SitePlan> byHand = [.. inCode, .. setInCode];
        if (!options.Has(DryRunSwitch)) session.Save(output);
        string title = selection.Part?.Id ?? (isChanged ? "changed files" : string.Join(' ', selection.Globs));
        if (options.One(ReportOption) is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, RewriteReport.Write(title, session.HashesOf(files), again, converted, proposals, byHand, session.TestsWith), new UTF8Encoding(false));
        }
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{files.Length} files: {again.Count} statements converted as before, {converted.Count} converted by the rules ({converted.Sum(c => c.Site.Texts.Count)} texts), "
            + $"{proposals.Count} proposals ({proposals.Sum(p => p.Site.Texts.Count)} texts, {proposals.Count(p => p.Refused is not null)} refused), {byHand.Count} by hand ({byHand.Sum(s => s.Texts.Count)} texts)"));
        return ToolMain.Report(findings, output);
    }

    /// <summary>Converts the statements of some proposals as a report shows them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Accept(Repository repository, Options options, string path, TextWriter output)
    {
        if (!File.Exists(path)) throw new UsageException($"there is no report {path}");
        var report = RewriteReport.Read(File.ReadAllText(path));
        var numbers = NumbersOf(options.Plain, report.Proposals.Count);
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var session = RewriteSession.Open(repository, parts, findings);
        if (session is null) return ToolMain.Report(findings, output);

        string[] files = [.. report.Files.Keys];
        const string another = "; write a new report";
        foreach (string file in files.Except(session.Files)) findings.Error(file, RewriteSession.Rule, "the file is gone since the report was written" + another);
        if (findings.Errors == 0)
            foreach (var (file, hash) in session.HashesOf(files))
                if (report.Files[file] != hash) findings.Error(file, RewriteSession.Rule, "the file has changed since the report was written" + another);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var converted = session.Rewriter.Accept([.. numbers.Select(n => report.Proposals[n - 1])], out var refused);
        foreach (int number in numbers)
            if (refused.TryGetValue(report.Proposals[number - 1], out string? reason))
                findings.Warning(report.Proposals[number - 1].File, 1, RewriteSession.Rule, string.Create(CultureInfo.InvariantCulture, $"proposal {number} is not converted: {reason}"));
        string[] changed = [.. converted.Select(c => c.File).Distinct(StringComparer.Ordinal)];
        // A value that stood in the text can hold texts of its own.
        var more = session.Rewriter.ConvertMechanical(changed);
        session.Save(output);
        session.Record(changed, options.One(BaseOption), findings, output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{converted.Count} of {numbers.Count} proposals converted, and {more.Count} statements after them"));
        return ToolMain.Report(findings, output);
    }

    /// <summary>Writes down the conversions of some files that people made or accepted.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Record(Repository repository, Options options, TextWriter output)
    {
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var part = options.One(FileSelection.PartOption) is { } id ? parts.Part(id) : null;
        if (part is null == (options.Plain.Count == 0)) throw new UsageException($"{RecordSwitch} needs files, or {FileSelection.PartOption} and a part");
        var globs = new FileSet(options.Plain);
        var session = RewriteSession.Open(repository, parts, findings);
        if (session is null) return ToolMain.Report(findings, output);
        session.Record([.. session.Files.Where(f => part is null ? globs.Contains(f) : parts.IsIn(part, f))], options.One(BaseOption), findings, output);
        return ToolMain.Report(findings, output);
    }

    /// <summary>The numbers of a command line: <c>3</c>, <c>5-9</c>, several of them with commas or spaces between them.</summary>
    /// <exception cref="UsageException">There is none, or one that no proposal has.</exception>
    private static IReadOnlyList<int> NumbersOf(IEnumerable<string> arguments, int count)
    {
        var numbers = new SortedSet<int>();
        foreach (string item in arguments.SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries)))
        {
            string[] ends = item.Split('-');
            if (ends.Length > 2 || !int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first) || !int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int last)
                || first < 1 || last < first || last > count) throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{item} names no proposal of the report, which has {count}"));
            numbers.UnionWith(Enumerable.Range(first, last - first + 1));
        }
        return numbers.Count > 0 ? [.. numbers] : throw new UsageException($"{AcceptOption} needs the numbers of proposals");
    }
}
