using System.Globalization;
using System.IO.Compression;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>payload</c>: checks which languages a published folder holds, and how many bytes they take. Every packaging script runs
/// it on the folder that it packs.
/// </summary>
internal static class PayloadVerb
{
    private const string Baseline = "--baseline", EnglishOnly = "--english-only", Rule = "L10N-PAYLOAD";
    private const long MegaByte = 1024 * 1024, Budget = 30 * MegaByte;

    public static Verb Verb { get; } = new("payload", $"<published folder> [{Baseline} <published folder of the English-only build>] [{EnglishOnly}]", [Baseline], [EnglishOnly], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain is not [var folder]) throw new UsageException("payload needs one published folder");
        string? baseline = options.One(Baseline);
        foreach (string? given in new[] { folder, baseline })
            if (given is not null && !Directory.Exists(given)) throw new UsageException($"there is no folder {given}");

        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var assemblies = PayloadAssembly.In(folder, Rule, findings);
        var languages = LanguagesOf(assemblies, findings);
        foreach (var language in languages)
            if (language.State == LanguageState.Test) Error(ComponentCompiler.RegistryComponent, $"the registry has the test language {language.Id}; publish with -p:FileCatTestLanguages=false");
            else if (options.Has(EnglishOnly) && language.State != LanguageState.Source) Error(ComponentCompiler.RegistryComponent, $"the registry of an English-only build has the language {language.Id}");
        foreach (var assembly in assemblies) Check(assembly, languages, parts, options.Has(EnglishOnly), findings);

        WriteSizes(assemblies, languages, output);
        if (baseline is not null)
        {
            long difference = PayloadAssembly.SizeOf(folder) - PayloadAssembly.SizeOf(baseline);
            bool isWithin = difference <= Budget;
            output.WriteLine($"installed: {string.Create(CultureInfo.InvariantCulture, $"{(double)difference / MegaByte:+0.0;-0.0;+0.0}")} MB (budget {Budget / MegaByte} MB): {(isWithin ? "pass" : "fail")}");
            if (!isWithin) findings.Error(repository.Relative(folder), Rule, "the folder is larger than the English-only one by more than the budget");
        }
        return ToolMain.Report(findings, output);

        void Error(string file, string message) => findings.Error(file + ".dll", Rule, message);
    }

    /// <summary>The registered languages. None, with a finding, when the folder has no registry that can be read.</summary>
    private static IReadOnlyList<RegistryEntry> LanguagesOf(IReadOnlyList<PayloadAssembly> assemblies, Findings findings)
    {
        var holders = assemblies.Where(a => a.Registry is not null).ToList();
        if (holders.Count == 0) findings.Error(ComponentCompiler.RegistryComponent + ".dll", Rule, "the folder has no assembly with the language registry");
        foreach (var other in holders.Skip(1).Where(a => !a.Registry!.SequenceEqual(holders[0].Registry!))) findings.Error(other.Path, Rule, $"its language registry is another one than that of {holders[0].Path}");
        if (holders.Count == 0) return [];
        if (RegistryFormat.Read(holders[0].Registry, out string? problem) is { } languages) return languages;
        findings.Error(holders[0].Path, Rule, $"the language registry cannot be read: {problem}");
        return [];
    }

    private static void Check(PayloadAssembly assembly, IReadOnlyList<RegistryEntry> languages, PartsFile parts, bool isEnglishBuild, Findings findings)
    {
        bool isListed = parts.EnglishOnlyAssemblies.Contains(assembly.Name);
        bool hasMessages = assembly.Component is not null || assembly.Catalogs.Count > 0 || isListed;
        if (assembly.IsEnglishOnly && !isListed && !isEnglishBuild) Error($"it is built in English alone, but {Repository.Parts} does not list it");
        if (!assembly.IsEnglishOnly && hasMessages && (isListed || isEnglishBuild)) Error(isListed ? $"{Repository.Parts} lists it as English only, but it is not built so" : "it is not built in English alone");

        bool isLocalized = !assembly.IsEnglishOnly && !isListed && !isEnglishBuild;
        var expected = !hasMessages ? [] : languages.Where(l => l.State == LanguageState.Source || isLocalized && l.Enabled).Select(l => l.Id).ToList();
        foreach (string missing in expected.Except(assembly.Catalogs.Keys)) Error($"it has no catalog of the language {missing}");
        if (languages.Count > 0)
            foreach (string other in assembly.Catalogs.Keys.Except(expected)) Error($"it has a catalog of the language {other}, which it should not have");

        void Error(string message) => findings.Error(assembly.Path, Rule, message);
    }

    /// <summary>The catalogs of each language: how many there are, their bytes, and their bytes in a compressed package.</summary>
    private static void WriteSizes(IReadOnlyList<PayloadAssembly> assemblies, IReadOnlyList<RegistryEntry> languages, TextWriter output)
    {
        var catalogs = assemblies.SelectMany(a => a.Catalogs).AsParallel().Select(c => (Language: c.Key, Bytes: (long)c.Value.Length, Deflated: Deflated(c.Value))).ToLookup(c => c.Language);
        output.WriteLine("| Language | Catalogs | Bytes | Deflated |");
        output.WriteLine("|---|---|---|---|");
        foreach (string language in languages.Select(l => l.Id).Concat(catalogs.Select(c => c.Key).Order(StringComparer.Ordinal)).Distinct()) Write(language, [.. catalogs[language]]);
        Write("all", [.. catalogs.SelectMany(c => c)]);

        void Write(string name, IReadOnlyList<(string, long Bytes, long Deflated)> of) =>
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {of.Count} | {of.Sum(c => c.Bytes)} | {of.Sum(c => c.Deflated)} |"));
    }

    private static long Deflated(byte[] bytes)
    {
        using var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) deflate.Write(bytes);
        return compressed.Length;
    }
}
