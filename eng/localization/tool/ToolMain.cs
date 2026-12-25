using System.Runtime.InteropServices;

namespace FileCat.Localization.Tool;

/// <summary>
/// One verb: its name, which may have two words (<c>draft export</c>), its line in the usage text, the options it takes
/// besides <c>--root</c>, and its code.
/// </summary>
internal sealed record Verb(string Name, string Usage, IReadOnlyCollection<string> Values, IReadOnlyCollection<string> Switches,
    Func<Repository, Options, TextWriter, int> Run)
{
    public string[] Words { get; } = Name.Split(' ');

    public bool IsNamedBy(string[] arguments) => arguments.Length >= Words.Length && arguments.AsSpan(0, Words.Length).SequenceEqual(Words);
}

/// <summary>
/// The dispatcher (<c>docs/design/localization/CONVERSION_RULES.md</c> §8.1). Tests call <see cref="Run"/> in their own process.
/// </summary>
internal static class ToolMain
{
    public const int Success = 0;
    public const int CheckFailed = 1;
    public const int WrongUsage = 2;
    public const int InternalError = 3;

    /// <summary>The version of the files the tool writes; a translation file's header carries it too.</summary>
    public const int FormatVersion = 1;

    public const string Name = "filecat-l10n";

    private const string RootOption = "--root";

    private static readonly Verb[] Verbs =
    [
        CheckVerb.Verb, CompileVerb.Verb, DocsVerb.Verb, DraftExport.Verb, DraftImport.Verb, GenerateVerb.Verb, InventoryVerb.Verb, LanguageAddVerb.Verb, NameVerb.Verb, NativeVerb.Verb, PayloadVerb.Verb, PseudoVerb.Verb, RatchetVerb.Verb, RenameVerb.Verb, ReviewVerbs.Record, ReviewVerbs.Carry, RewriteVerb.Verb,
        SecondPassVerbs.Export, SecondPassVerbs.Record, SetupVerb.Verb, StatsVerb.Verb, SyncVerb.Verb, SystemVerb.Verb, ValidateVerb.Verb,
    ];

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args is ["--version"])
            {
                output.WriteLine($"{Name} {FormatVersion} {RuntimeInformation.FrameworkDescription}");
                return Success;
            }
            if (args is ["--help"])
            {
                WriteUsage(output);
                return Success;
            }
            if (args.Length == 0) throw new UsageException("a verb is missing");
            var verb = Verbs.FirstOrDefault(v => v.IsNamedBy(args)) ?? throw new UsageException($"unknown verb {args[0]}");
            var options = Options.Parse(args.AsSpan(verb.Words.Length), [RootOption, .. verb.Values], verb.Switches);
            string root = options.One(RootOption) ?? Repository.FindRoot(Directory.GetCurrentDirectory())
                ?? throw new UsageException($"no parent folder holds {Repository.Solution}; name the repository with {RootOption}");
            if (!Directory.Exists(root)) throw new UsageException($"{RootOption} names no folder: {root}");
            return verb.Run(new Repository(root), options, output);
        }
        catch (UsageException problem)
        {
            error.WriteLine($"{Name}: {problem.Message}");
            WriteUsage(error);
            return WrongUsage;
        }
        catch (ToolFailure problem)
        {
            error.WriteLine(problem.Message);
            return InternalError;
        }
        catch (Exception problem)
        {
            error.WriteLine($"{Name}: {problem}");
            return InternalError;
        }
    }

    /// <summary>Prints a verb's findings and their number.</summary>
    /// <returns>The verb's exit code.</returns>
    public static int Report(Findings findings, TextWriter output)
    {
        findings.WriteTo(output);
        output.WriteLine(findings.Summary);
        return findings.Errors == 0 ? Success : CheckFailed;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine($"usage: {Name} <verb> [{RootOption} <repository root>] [options]");
        foreach (var verb in Verbs) writer.WriteLine($"  {verb.Name} {verb.Usage}");
        writer.WriteLine("  --version");
    }
}
