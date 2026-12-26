using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

public sealed class MessageTableTests : IDisposable
{
    private const int Threads = 16;
    private readonly FixtureRepository _repository = new();
    private readonly FixtureCatalogs _catalogs;

    public MessageTableTests()
    {
        _repository.WriteMessages("""
            "Plain": { "text": "Nothing to show", "role": "status" },
            "Items": { "text": { "one": "{count} item", "other": "{count} items" }, "args": { "count": "count" }, "plural": "count", "role": "status" }
            """);
        _catalogs = new FixtureCatalogs(_repository);
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Opens_catalogs_on_first_use()
    {
        var catalogs = new Recorded(_catalogs.Catalogs);
        var table = _catalogs.Table(catalogs);
        Assert.Empty(catalogs.Opened);

        using (Loc.UseForTest(_catalogs.Language("en")))
        {
            Assert.Equal("Nothing to show", Loc.Text(table, _catalogs.Message("Plain")));
            Loc.Text(table, _catalogs.Message("Plain"));
        }
        Assert.Equal(["en"], catalogs.Opened);

        using (Loc.UseForTest(_catalogs.Language("de"))) Loc.Text(table, _catalogs.Message("Plain"));
        Assert.Equal(["en", "de"], catalogs.Opened);
    }

    // The descriptors are the largest part of an index: a start that copied them made .NET collect its garbage in the middle of
    // the first window.
    [Fact]
    public void Asks_for_the_descriptors_once_and_only_for_a_stored_text()
    {
        int asked = 0;
        var index = _catalogs.Index;
        var table = new MessageTable(typeof(MessageTable).Assembly, index.Component, index.ShapeHash, index.Layouts, () =>
        {
            asked++;
            return index.Descriptors;
        });
        Assert.Equal(0, asked);

        Assert.Null(table.Describe("Core.Sample.Nothing"));
        Assert.Null(table.Describe("Core.Sample.Nothing"));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Returns_the_same_instance_for_a_cached_text()
    {
        var table = _catalogs.Table();
        int plain = _catalogs.Message("Plain");
        using var scope = Loc.UseForTest(_catalogs.Language("de"));

        Assert.Same(Loc.Text(table, plain), Loc.Text(table, plain));
    }

    [Fact]
    public void Race_stores_equal_values()
    {
        var table = _catalogs.Table();
        using var start = new Barrier(Threads);
        var results = new string[Threads][];
        var threads = Enumerable.Range(0, Threads).Select(i => new Thread(() =>
        {
            start.SignalAndWait();
            results[i] = [.. _catalogs.Languages.SelectMany(TextsIn)];
        })).ToList();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();

        string[] expected = [.. _catalogs.Languages.SelectMany(_ => new[] { "Nothing to show", "1 item", "2 items" })];
        Assert.All(results, texts => Assert.Equal(expected, texts));

        IEnumerable<string> TextsIn(UiLanguage language)
        {
            using var scope = Loc.UseForTest(language);
            return
            [
                Loc.Text(table, _catalogs.Message("Plain")),
                Loc.Format(table, _catalogs.Message("Items"), 0, 1, true, MessageArg.Count(1)),
                Loc.Format(table, _catalogs.Message("Items"), 0, 2, true, MessageArg.Count(2)),
            ];
        }
    }

    /// <summary>Notes which catalogs a table asks for.</summary>
    private sealed class Recorded(Dictionary<string, byte[]> catalogs) : Dictionary<string, byte[]>(catalogs), IReadOnlyDictionary<string, byte[]>
    {
        public List<string> Opened { get; } = [];

        bool IReadOnlyDictionary<string, byte[]>.TryGetValue(string key, out byte[] value)
        {
            Opened.Add(key);
            return TryGetValue(key, out value!);
        }
    }
}
