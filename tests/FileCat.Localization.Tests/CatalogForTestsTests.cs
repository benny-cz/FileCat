extern alias tool;

using FileCat.Core.Localization;
using FileCat.Tests;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The tests' reader of the source catalogs says what the tool's own reader says.</summary>
public sealed class CatalogForTestsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reader_agrees_with_the_tool(bool readsTheProduct)
    {
        using var fixture = new Support.FixtureRepository();
        string root = readsTheProduct ? CatalogForTests.Root : fixture.Root;
        var set = SourceSet.Read(new Repository(root), _ => true, new Findings());
        // The one component of the tool's list that is no product stands outside the two folders.
        var expected = set.Catalogs.Where(c => Repository.Components.ContainsKey(c.Component)).OrderBy(c => c.Component, StringComparer.Ordinal).ThenBy(c => c.Area, StringComparer.Ordinal).SelectMany(c => c.Messages);

        Assert.Equal(expected.Select(m => Facts(m.Id, m.Role, m.Reference, Math.Max(m.Steps, 1), m.Safety, m.Max, m.Cells, m.Plural?.Name, m.Args.Select(a => $"{a.Name}:{a.Kind}:{a.Style}:{a.Max}:{string.Join('/', a.Chords)}:{a.CommandId}"), m.Variants.Select(v => $"{v.Key}={v.Text.Raw}"))),
            CatalogForTests.Read(root).Select(m => Facts(m.Id, m.Role, m.Ref, m.Steps, m.Safety, m.Max, m.Cells, m.Plural?.Name, m.Placeholders.Select(p => $"{p.Name}:{p.Type.Kind}:{p.Style}:{p.Max}:{string.Join('/', p.Chords.Select(c => c.ToInvariantString()))}:{p.CommandId}"), m.Texts.Select(t => $"{t.Key}={t.Value}"))));

        static string Facts(string id, string role, string? reference, int steps, bool safety, int? max, int? cells, string? plural, IEnumerable<string> args, IEnumerable<string> texts) =>
            $"{id} {role} {reference} {steps} {safety} {max} {cells} {plural} ({string.Join(", ", args)}) {string.Join(" | ", texts)}";
    }

    [Fact]
    public void English_texts_are_given_by_ID_and_variant()
    {
        Assert.Equal("{count} bytes", CatalogForTests.English("Core.Units.Bytes"));
        Assert.Equal("{count} byte", CatalogForTests.English("Core.Units.Bytes#one"));
        Assert.Throws<ArgumentException>(() => CatalogForTests.English("Core.Units.Bytes@2"));
        Assert.Throws<ArgumentException>(() => CatalogForTests.English("Core.Units.NoSuchMessage"));
        Assert.Throws<ArgumentException>(() => CatalogForTests.EnglishByRef("CAB-RO-NONE"));
        Assert.Equal(LanguageRegistry.Shipped, CatalogForTests.Shipped);
    }

    /// <summary>Every message of FileCat.Core has a text for each variant with the sample values.</summary>
    [Fact]
    public void Samples_render()
    {
        foreach (var message in CatalogForTests.All("FileCat.Core"))
            foreach (string key in message.VariantKeys)
                for (int step = 1; step <= message.Steps; step++)
                {
                    string text = CatalogForTests.Sample(message, key, step).ToString()!;
                    Assert.False(message.Placeholders.Any(p => text.Contains($"{{{p.Name}}}", StringComparison.Ordinal)), text);
                }
        Assert.Equal("3 bytes", CatalogForTests.Sample(CatalogForTests.Find("Core.Units.Bytes"), "", 1));
        Assert.Equal("1 byte", CatalogForTests.Sample(CatalogForTests.Find("Core.Units.Bytes"), "", 1, count: 1));
        Assert.Throws<InvalidOperationException>(() => CatalogForTests.Sample(CatalogForTests.Find("Core.Units.Bytes"), "[none]", 1));
    }
}
