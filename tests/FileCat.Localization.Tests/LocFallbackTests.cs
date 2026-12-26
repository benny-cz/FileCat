extern alias tool;

using System.Text.RegularExpressions;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledState = tool::FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests;

/// <summary>What a text falls back to (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.4).</summary>
public sealed partial class LocFallbackTests : IDisposable
{
    private const string NoText = "FileCat cannot read its own text (FileCat.Core). Reinstall FileCat.";
    private readonly FixtureRepository _repository = new();
    private readonly FixtureCatalogs _catalogs;

    public LocFallbackTests()
    {
        _repository.WriteMessages("""
            "Plain": { "text": "Nothing to show", "role": "status" },
            "Items": { "text": { "one": "{count} item", "other": "{count} items" }, "args": { "count": "count" }, "plural": "count", "role": "status" },
            "Product": { "text": { "one": "{count} FileCat window", "other": "{count} FileCat windows" }, "args": { "count": "count" }, "plural": "count", "role": "status",
                         "english": true, "note": "Read by a script." }
            """);
        _catalogs = new FixtureCatalogs(_repository, translations: language => language == "cs" ? Partial : None);
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Missing_language_catalog_gives_English()
    {
        _catalogs.Catalogs.Remove("cs");
        using var scope = Loc.UseForTest(_catalogs.Language("cs"));

        Assert.Equal("Nothing to show", Plain(_catalogs.Table()));
        Assert.Equal(["Localization: catalog FileCat.Core/cs was not used: it is missing"], Loc.PendingDiagnostics);
    }

    [Fact]
    public void Rejected_catalog_gives_English_and_one_log_line()
    {
        _catalogs.Catalogs["cs"][0] = 0;
        _catalogs.Catalogs["ru"][0] = 0;
        var table = _catalogs.Table();
        using var scope = Loc.UseForTest(_catalogs.Language("cs"));

        Assert.Equal("Nothing to show", Plain(table));
        Assert.Equal("2 items", Items(table, 2));
        string[] expected = ["Localization: catalog FileCat.Core/cs was not used: it is no catalog"];
        Assert.Equal(expected, Loc.PendingDiagnostics);

        var log = new List<string>();
        Loc.FlushDiagnostics(log.Add);
        Assert.Equal(expected, log);
        Assert.Empty(Loc.PendingDiagnostics);
        Loc.Report("a later problem");
        Assert.Equal([.. expected, "Localization: a later problem"], log);

        // The component has its line, whatever other catalogs of it are damaged.
        using var other = Loc.UseForTest(_catalogs.Language("ru"));
        Assert.Equal("Nothing to show", Plain(table));
        Assert.Empty(Loc.PendingDiagnostics);
    }

    [Fact]
    public void Missing_English_catalog_gives_the_fixed_text()
    {
        using var scope = Loc.UseForTest(_catalogs.Language("cs"));

        Assert.Equal(NoText, Plain(_catalogs.Table(new Dictionary<string, byte[]>())));
        _catalogs.Catalogs.Remove("en");
        Assert.Equal("Není co zobrazit", Plain(_catalogs.Table()));
    }

    [Fact]
    public void Missing_slot_state_gives_English_text()
    {
        var table = _catalogs.Table();
        using (Loc.UseForTest(_catalogs.Language("cs")))
            Assert.Equal(["1 položka", "3 items", "5 items"], new[] { Items(table, 1), Items(table, 3), Items(table, 5) });

        // 21 is of the category "one" in Russian, whose text is missing; English says "21 items".
        using (Loc.UseForTest(_catalogs.Language("ru")))
            Assert.Equal(["1 item", "21 items", "5 items"], new[] { Items(table, 1), Items(table, 21), Items(table, 5) });
        Assert.Equal("Nothing to show", Plain(table));
    }

    [Fact]
    public void Message_marked_english_follows_the_English_rule()
    {
        var table = _catalogs.Table();
        using var scope = Loc.UseForTest(_catalogs.Language("ru"));

        Assert.Equal(["1 FileCat window", "21 FileCat windows"],
            new long[] { 1, 21 }.Select(n => Loc.Format(table, _catalogs.Message("Product"), 0, n, true, MessageArg.Count(n))));
    }

#if !DEBUG // A debug build fails an assertion instead, which tells the person who writes the code.
    [Fact]
    public void Missing_variant_takes_the_first_text_and_is_reported_once()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);
        var table = _catalogs.Table();

        Assert.Equal([0, 0], new[] { Loc.MissingVariant(table, 3), Loc.MissingVariant(table, 3) });
        Assert.Equal(["Localization: l10n-missing-variant Core, message 3"], Loc.PendingDiagnostics);
    }
#endif

    [Fact]
    public void No_result_is_a_message_ID()
    {
        byte[] damaged = FixtureCatalogs.With(_catalogs.Catalogs["cs"], 8, 0);
        IReadOnlyDictionary<string, byte[]>[] installations =
        [
            _catalogs.Catalogs,
            new Dictionary<string, byte[]> { ["en"] = _catalogs.Catalogs["en"] },
            new Dictionary<string, byte[]> { ["cs"] = _catalogs.Catalogs["cs"] },
            new Dictionary<string, byte[]> { ["cs"] = damaged },
            new Dictionary<string, byte[]>(),
        ];
        using var scope = Loc.UseForTest(_catalogs.Language("cs"));

        foreach (var catalogs in installations)
        {
            var table = _catalogs.Table(catalogs);
            foreach (var (index, message) in _catalogs.Index.Messages.Index())
                foreach (int variant in new[] { 0, 1, 7 })
                {
                    string text = Loc.Format(table, index, variant, 3, message.Plural is not null);
                    Assert.False(string.IsNullOrEmpty(text));
                    Assert.DoesNotMatch(MessageId, text);
                    Assert.DoesNotContain($"{message.Catalog.Area}.{message.Name}", text, StringComparison.Ordinal);
                }
        }
    }

    private string Plain(MessageTable table) => Loc.Text(table, _catalogs.Message("Plain"));

    private string Items(MessageTable table, long count) => Loc.Format(table, _catalogs.Message("Items"), 0, count, true, MessageArg.Count(count));

    private static (MessageText, CompiledState)? Partial(SourceMessage message, string? member, string? category, int? step) => (message.Name, category) switch
    {
        ("Plain", _) => (MessageText.Parse("Není co zobrazit"), CompiledState.Reviewed),
        ("Items", "one") => (MessageText.Parse("{count} položka"), CompiledState.Draft),
        _ => null,
    };

    private static (MessageText, CompiledState)? None(SourceMessage message, string? member, string? category, int? step) => null;

    [GeneratedRegex(@"^[A-Z][A-Za-z]*(\.[A-Z][A-Za-z0-9]*)*\.[A-Z][A-Za-z0-9]*\z")]
    private static partial Regex MessageId { get; }
}
