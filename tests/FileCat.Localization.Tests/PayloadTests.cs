extern alias tool;

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary><c>payload</c>: the languages of a published folder (<c>CONVERSION_RULES.md</c> §8.2).</summary>
public sealed class PayloadTests : IDisposable
{
    private const string Core = "FileCat.Core", Published = "published", Marker = "EnglishOnly";
    private readonly FixtureRepository _files = new();

    /// <summary>German can be chosen; the other languages of the fixture are switched off.</summary>
    public PayloadTests()
    {
        _files.Change(FixtureRepository.Languages, "\"enabled\": false, \"match\": [\"de\"]", "\"enabled\": true, \"match\": [\"de\"]");
        WriteLists([], []);
        Assert.Equal(0, FixtureRepository.Run("generate", "--root", _files.Root).ExitCode);
        Assert.Equal(0, FixtureRepository.Run("sync", "--root", _files.Root).ExitCode);
    }

    public void Dispose() => _files.Dispose();

    private void WriteLists(string[] components, string[] assemblies) => _files.Write("eng/localization/parts.json", $$"""
        { "version": 1, "extraComponents": [], "englishOnlyComponents": [{{List(components)}}], "englishOnlyAssemblies": [{{List(assemblies)}}], "areas": [], "parts": [] }
        """);

    private static string List(string[] names) => string.Join(", ", names.Select(n => $"\"{n}\""));

    /// <summary>What a build compiles for <c>FileCat.Core</c>, by the names of the resources.</summary>
    private Dictionary<string, byte[]> Resources(params string[] options)
    {
        string folder = _files.Full("compiled/" + string.Join('-', options));
        Assert.Equal(0, FixtureRepository.Run(["compile", "--root", _files.Root, "--component", Core, "--out", folder, .. options]).ExitCode);
        return Directory.EnumerateFiles(folder).Where(f => !f.EndsWith(".cs", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetExtension(f) == ".bin" ? Path.GetFileNameWithoutExtension(f) : "FileCat.Catalog." + Path.GetFileNameWithoutExtension(f), File.ReadAllBytes);
    }

    /// <summary>Writes an assembly that holds nothing but resources, and one empty type where a namespace is given.</summary>
    private void Publish(string path, IEnumerable<KeyValuePair<string, byte[]>> resources, string? typeIn = null)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0), default, default, 0, AssemblyHashAlgorithm.None);
        AddType(null, "<Module>");
        if (typeIn is not null) AddType(typeIn, "Program");
        var data = new BlobBuilder();
        foreach (var (resource, content) in resources)
        {
            data.Align(8);
            metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(resource), default, (uint)data.Count);
            data.WriteInt32(content.Length);
            data.WriteBytes(content);
        }
        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder(), managedResources: data).Serialize(image);
        string file = _files.Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [.. image.ToImmutableArray()]);

        void AddType(string? space, string type) => metadata.AddTypeDefinition(
            default, space is null ? default : metadata.GetOrAddString(space), metadata.GetOrAddString(type), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
    }

    private static Dictionary<string, byte[]> Catalogs(params string[] languages) => languages.ToDictionary(l => "FileCat.Catalog." + l, l => l == Marker ? [] : new byte[] { 1, 2, 3 });

    private ToolRun Payload(params string[] options) => FixtureRepository.Run(["payload", "--root", _files.Root, _files.Full(Published), .. options]);

    private static string[] Problems(ToolRun run) => [.. run.Findings.Select(f => $"{f.File}: {f.Message}")];

    [Fact]
    public void Release_folder_has_a_catalog_of_each_enabled_language()
    {
        Publish(Published + "/FileCat.Core.dll", Resources());
        Publish(Published + "/FileCat.dll", Catalogs("en", "de"));
        Publish(Published + "/Avalonia.dll", Catalogs("fr")); // nobody asks what others put into their assemblies
        Publish(Published + "/FileCat.Rendering.dll", []);
        var run = Payload();
        Assert.Empty(run.Findings);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, Payload("--baseline", _files.Full(Published)).ExitCode);

        _files.Write(Published + "/FileCat.Remote.dll", "a download that broke off");
        Assert.Equal("FileCat.Remote.dll: the file is damaged: it is no program file", Assert.Single(Problems(Payload())));
    }

    [Fact]
    public void Reports_a_test_language()
    {
        Publish(Published + "/FileCat.Core.dll", Resources("--test-languages"));
        var run = Payload();
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(new[] { "qps-ploc", "qps-ploca", "qps-plocm" }.Select(l => $"FileCat.Core.dll: the registry has the test language {l}; publish with -p:FileCatTestLanguages=false"), Problems(run));
    }

    [Fact]
    public void Reports_a_missing_catalog()
    {
        var core = Resources();
        Publish(Published + "/FileCat.Core.dll", core.Where(r => !r.Key.EndsWith(".de", StringComparison.Ordinal)));
        Publish(Published + "/FileCat.dll", [], "FileCat.App.Views");
        Publish(Published + "/sub/FileCat.Remote.dll", Catalogs("en", "de", "fr", "nn"));
        Assert.Equal(
            [
                "FileCat.Core.dll: it has no catalog of the language de",
                "FileCat.dll: it has no catalog of the language de",
                "FileCat.dll: it has no catalog of the language en",
                "sub/FileCat.Remote.dll: it has a catalog of the language fr, which it should not have", // it is switched off
                "sub/FileCat.Remote.dll: it has a catalog of the language nn, which it should not have",
            ],
            Problems(Payload()));

        Publish(Published + "/FileCat.Core.dll", core.Where(r => r.Key != "FileCat.Languages"));
        Assert.Contains("FileCat.Core.dll: the folder has no assembly with the language registry", Problems(Payload()));
        core["FileCat.Languages"] = [1, 2, 3];
        Publish(Published + "/FileCat.Core.dll", core);
        Assert.Contains("FileCat.Core.dll: the language registry cannot be read: it is no language registry", Problems(Payload()));
        Publish(Published + "/sub/FileCat.Core.dll", Resources());
        Assert.Contains("sub/FileCat.Core.dll: its language registry is another one than that of FileCat.Core.dll", Problems(Payload()));
    }

    [Theory]
    [InlineData("FileCat.App", true)]
    [InlineData("FileCat.App.Messages", true)]
    [InlineData("FileCat.Application", false)]
    [InlineData("FileCat.Terminal.WindowsHost", false)]
    [InlineData(null, false)]
    public void The_terminal_starts_from_a_program_of_the_same_name_that_has_no_message(string? typeIn, bool isApplication)
    {
        Publish(Published + "/FileCat.Core.dll", Resources());
        Publish(Published + "/FileCat.Terminal.dll", Catalogs("en", "de"));
        Publish(Published + "/FileCat.dll", [], typeIn);
        Assert.Equal(isApplication ? ["FileCat.dll: it has no catalog of the language de", "FileCat.dll: it has no catalog of the language en"] : [], Problems(Payload()));
    }

    [Fact]
    public void Listed_English_only_assembly_with_its_marker_is_no_finding()
    {
        WriteLists(["FileCat.ShellHost"], ["FileCat.ShellHost", "FileCat.Archives.Writing"]);
        Publish(Published + "/FileCat.Core.dll", Resources());
        Publish(Published + "/FileCat.ShellHost.dll", Catalogs("en", Marker));
        Publish(Published + "/FileCat.Archives.Writing.dll", Catalogs("en", Marker));
        Assert.Empty(Payload().Findings);
    }

    [Fact]
    public void Marker_without_a_list_entry_and_list_entry_without_a_marker_are_findings()
    {
        WriteLists([], ["FileCat.Archives.Writing"]);
        Publish(Published + "/FileCat.Core.dll", Resources());
        Publish(Published + "/FileCat.Remote.dll", Catalogs("en", Marker));
        Publish(Published + "/FileCat.Archives.Writing.dll", Catalogs("en", "de"));
        Assert.Equal(
            [
                "FileCat.Archives.Writing.dll: eng/localization/parts.json lists it as English only, but it is not built so",
                "FileCat.Archives.Writing.dll: it has a catalog of the language de, which it should not have",
                "FileCat.Remote.dll: it is built in English alone, but eng/localization/parts.json does not list it",
            ],
            Problems(Payload()));
    }

    [Fact]
    public void English_only_option_wants_the_marker_everywhere()
    {
        Publish(Published + "/FileCat.Core.dll", Resources("--english-only"));
        Publish(Published + "/FileCat.dll", Catalogs("en", Marker));
        Assert.Empty(Payload("--english-only").Findings);
        Assert.Equal(1, Payload().ExitCode); // and is no ordinary package

        Publish(Published + "/FileCat.dll", Catalogs("en", "de"));
        Publish(Published + "/FileCat.Core.dll", Resources());
        var problems = Problems(Payload("--english-only"));
        Assert.Contains("FileCat.dll: it is not built in English alone", problems);
        Assert.Contains("FileCat.dll: it has a catalog of the language de, which it should not have", problems);
        Assert.Contains("FileCat.Core.dll: it is not built in English alone", problems);
        Assert.Contains("FileCat.Core.dll: the registry of an English-only build has the language de", problems);
    }

    [Fact]
    public void Reports_sizes_per_language_raw_and_deflated()
    {
        var core = Resources();
        byte[] text = new byte[10_000], noise = RandomNumberGenerator.GetBytes(500);
        Publish(Published + "/FileCat.Core.dll", core);
        Publish(Published + "/FileCat.dll", new Dictionary<string, byte[]> { ["FileCat.Catalog.en"] = noise, ["FileCat.Catalog.de"] = text });
        var rows = Payload().Output.Where(l => l.StartsWith('|')).Select(l => l.Split('|', StringSplitOptions.TrimEntries)[1..^1]).ToList();

        Assert.Equal(["Language", "Catalogs", "Bytes", "Deflated"], rows[0]);
        var german = rows.Single(r => r[0] == "de");
        Assert.Equal(["2", (core["FileCat.Catalog.de"].Length + text.Length).ToString()], german[1..3]);
        Assert.InRange(int.Parse(german[3]), 20, core["FileCat.Catalog.de"].Length + 60);
        Assert.InRange(int.Parse(rows.Single(r => r[0] == "en")[3]), 500, 500 + 20 + core["FileCat.Catalog.en"].Length);
        Assert.Equal(["0", "0", "0"], rows.Single(r => r[0] == "fr")[1..]);
        for (int column = 1; column < 4; column++) Assert.Equal(rows[2..^1].Sum(r => int.Parse(r[column])), int.Parse(rows[^1][column]));
        Assert.Equal("all", rows[^1][0]);
    }

    [Fact]
    public void Baseline_gives_the_difference_and_the_verdict_line()
    {
        const string English = "english";
        Publish(Published + "/FileCat.Core.dll", Resources());
        Publish(English + "/FileCat.Core.dll", Resources("--english-only"));
        WriteLarge(Published + "/data/large.bin", 30.4);
        WriteLarge(English + "/large.bin", 3);
        Assert.Equal((0, "installed: +27.4 MB (budget 30 MB): pass"), Verdict());

        WriteLarge(Published + "/data/large.bin", 33.2);
        Assert.Equal((1, "installed: +30.2 MB (budget 30 MB): fail"), Verdict());
        Assert.Equal("the folder is larger than the English-only one by more than the budget", Assert.Single(Payload("--baseline", _files.Full(English)).Findings).Message);

        WriteLarge(Published + "/data/large.bin", 1);
        Assert.Equal((0, "installed: -2.0 MB (budget 30 MB): pass"), Verdict());

        (int, string) Verdict()
        {
            var run = Payload("--baseline", _files.Full(English));
            return (run.ExitCode, run.Output.Single(l => l.StartsWith("installed", StringComparison.Ordinal)));
        }

        void WriteLarge(string path, double megaBytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_files.Full(path))!);
            using var file = File.Create(_files.Full(path));
            file.SetLength((long)(megaBytes * 1024 * 1024));
        }
    }

    [Fact]
    public void Wrong_options_are_a_usage_error()
    {
        Assert.Equal(2, Payload().ExitCode); // there is no such folder
        Assert.Equal(2, FixtureRepository.Run("payload", "--root", _files.Root).ExitCode);
        Directory.CreateDirectory(_files.Full(Published));
        Assert.Equal(2, Payload("--baseline", _files.Full("none")).ExitCode);
        Assert.Equal(1, Payload().ExitCode); // it is empty
    }
}
