using System.Runtime.CompilerServices;

namespace FileCat.Localization.Tool;

/// <summary>What the analyzer has found in the whole product, and what it was found with.</summary>
internal sealed class ProductScan
{
    public required ProductCode Code { get; init; }
    public required PositionsFile Lists { get; init; }

    /// <summary>One report for each file, in ordinal order of the paths.</summary>
    public required IReadOnlyList<FileReport> Files { get; init; }

    /// <summary>Null, with findings, when a data file has an error or the last build does not let the code be read.</summary>
    /// <exception cref="ToolFailure">The compiler of the pinned SDK cannot be found or loaded.</exception>
    public static ProductScan? Read(Repository repository, Findings findings)
    {
        SdkCompiler.Load(repository);
        return Analyze(repository, findings);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ProductScan? Analyze(Repository repository, Findings findings)
    {
        var lists = PositionsFile.Read(repository, findings);
        var glossary = Glossary.Read(repository, languages: null, findings);
        var code = ProductCode.Read(repository, findings);
        if (findings.Errors > 0) return null;
        // What a message or a component is wrong in is for the verb validate.
        var messages = new AccessorMessages(SourceSet.Read(repository, _ => false, new Findings()));
        var files = new CodeAnalyzer(lists, messages).Run(code.Files).Concat(OtherFiles.Scan(repository, lists, glossary));
        return new ProductScan { Code = code, Lists = lists, Files = [.. files.OrderBy(f => f.Path, StringComparer.Ordinal)] };
    }
}
