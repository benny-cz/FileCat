extern alias tool;

using System.Xml.Linq;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The assemblies that hold English alone by design (main plan §4.11, §4.16.4).</summary>
public sealed class EnglishOnlyTests
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");

    private static PartsFile Parts()
    {
        var findings = new Findings();
        var parts = PartsFile.Read(new Repository(Root), findings);
        Assert.Empty(findings.All);
        return parts;
    }

    [Fact]
    public void Lists_equal_the_projects_that_build_English_only()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(file => (Assembly: Path.GetFileNameWithoutExtension(file), Properties: XDocument.Load(file).Descendants("PropertyGroup").Elements().ToLookup(p => p.Name.LocalName, p => p.Value)))
            .Where(p => p.Properties["FileCatComponent"].Any())
            .Select(p => (Assembly: p.Properties["AssemblyName"].FirstOrDefault() ?? p.Assembly, Component: p.Properties["FileCatComponent"].Single(), IsEnglishOnly: p.Properties["FileCatLocalizedCatalogs"].Contains("false")))
            .ToList();
        Assert.Contains(projects, p => p.IsEnglishOnly);

        Assert.Equal(projects.Where(p => p.IsEnglishOnly).Select(p => p.Assembly).Order(StringComparer.Ordinal), Parts().EnglishOnlyAssemblies.Order(StringComparer.Ordinal));
        Assert.Equal(projects.GroupBy(p => p.Component).Where(c => c.All(p => p.IsEnglishOnly)).Select(c => c.Key).Order(StringComparer.Ordinal), Parts().EnglishOnlyComponents.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void No_translation_file_exists_for_an_English_only_component()
    {
        var folders = Directory.EnumerateDirectories(Path.Combine(Root, "lang")).SelectMany(Directory.EnumerateDirectories).Select(f => Path.GetFileName(f)!);
        Assert.Empty(folders.Intersect(Parts().EnglishOnlyComponents));
    }
}
