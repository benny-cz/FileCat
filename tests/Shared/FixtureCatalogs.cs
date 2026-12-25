using System.Text.Json;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>
/// A few texts with their translations, compiled, for the test projects that do not have the tool. The localization tests keep
/// their source and say when a file here is out of date (<c>SharedFixtureTests</c>); <c>eng/localization/Update-TestFixtures.ps1</c>
/// writes the files again.
/// </summary>
internal static class FixtureCatalogs
{
    public const string Component = "FileCat.Core", Ending = ".fcat", Registry = "languages.bin", ShapeFile = "shape.json";

    public static string Folder { get; } = Path.Combine(CatalogForTests.Root, "tests", "Shared", "Catalogs");

    /// <summary>The messages, whose names are their English texts.</summary>
    public static readonly string[] MenuNames = ["File", "Edit", "Exit"];

    private static readonly Lazy<IReadOnlyList<UiLanguage>> s_languages = new(() => LanguageRegistry.Parse(File.ReadAllBytes(Path.Combine(Folder, Registry))));
    private static readonly Lazy<Shape> s_shape = new(() => JsonSerializer.Deserialize<Shape>(File.ReadAllBytes(Path.Combine(Folder, ShapeFile)))!);
    private static readonly Lazy<MessageTable> s_table = new(() => MessageTable.ForTest(Component,
        Directory.EnumerateFiles(Folder, "*" + Ending).ToDictionary(file => Path.GetFileNameWithoutExtension(file), File.ReadAllBytes),
        s_shape.Value.Hash, s_shape.Value.Layouts, s_shape.Value.Descriptors));

    /// <summary>What a table needs to know of its messages, and where each stands.</summary>
    internal sealed record Shape(byte[] Hash, byte[] Layouts, byte[] Descriptors, Dictionary<string, int> Positions);

    /// <summary>One of the languages of the first translation, as the registry describes it. It has texts here when a catalog does.</summary>
    public static UiLanguage Language(string id) => s_languages.Value.Single(language => language.Id == id);

    public static LocalizedText Text(string name) => Loc.Defer(s_table.Value, s_shape.Value.Positions[name], 0, 0, false, 0, []);

    /// <summary>The titles of a menu, each with its access key.</summary>
    public static IEnumerable<string> MenuTexts() => MenuNames.Select(name => Text(name).ToString());
}
