using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Documents that are kept in English whatever the interface's language is.</summary>
public sealed class EnglishScopeTests
{
    private static readonly SampleMessages Sample = new("""
        "Copied": { "text": "Copied “{name}”, {size}", "args": { "name": "name", "size": "size" }, "deferred": true, "role": "status" }
        """, ("qps-ploc", "Copied", "[{size}: “{name}”]"));

    [Fact]
    public void Accessors_render_English_inside_the_scope()
    {
        using var language = SeedLanguages.Use("cs", "cs-CZ", isolation: true);
        Assert.Equal("1{00A0}234 more", TestRows.Cell(ListsMsg.CountMore(1234)));
        Assert.Equal("1,5{00A0}kB", TestRows.Cell(Fmt.Size(1536)));

        using (Loc.EnglishScope())
        {
            Assert.Equal("1,234 more", ListsMsg.CountMore(1234));
            Assert.Equal("Copied “א”, 1.5 KB", Sample.Text("Copied", MessageArg.Name("א"), MessageArg.Size(1536)));
            Assert.Same(LanguageRegistry.English, Loc.Language);
            Assert.False(Loc.IsolationEnabled);
        }
        Assert.Equal("cs", Loc.Language.Id);
        Assert.True(Loc.IsolationEnabled);
    }

    [Fact]
    public void Fmt_uses_invariant_formats_inside()
    {
        using var language = SeedLanguages.Use("ru", "ru-RU");
        using var english = Loc.EnglishScope();
        var moment = new DateTime(2026, 12, 21, 14, 5, 9);

        Assert.Equal(["1,234", "12.3 KB", "42 %", "1.5 MB/s", "2 min 30 s", "2026-12-21 14:05:09", "2026-12-21", "14:05:09", "2026-12-21 14:05"],
            new[] { Fmt.Count(1234), Fmt.Size(12_595), Fmt.Percent(0.42), Fmt.Rate(1_572_864), Fmt.Duration(TimeSpan.FromSeconds(150)), Fmt.DateAndTime(moment), Fmt.Date(moment, DateStyle.Column), Fmt.Time(moment),
                Fmt.DateAndTime(moment, DateStyle.ColumnMinutes) });
        Assert.Equal("Ctrl+Space", KeyNames.Display(KeyNames.Chord("Ctrl+Space")));
    }

    [Fact]
    public async Task Scope_does_not_leak_to_parallel_flows()
    {
        using var language = SeedLanguages.Use("de", "de-DE");
        var isEnglish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isChecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var document = Task.Run(async () =>
        {
            using (Loc.EnglishScope())
            {
                isEnglish.SetResult();
                await isChecked.Task;
                Assert.Equal("1,234", Fmt.Count(1234)); // the scope goes along to whatever thread continues
            }
            Assert.Equal("1.234", Fmt.Count(1234));
        }, TestContext.Current.CancellationToken);

        await isEnglish.Task;
        Assert.Equal("1.234", Fmt.Count(1234));
        await Task.Run(() => Assert.Equal("1.234", Fmt.Count(1234)), TestContext.Current.CancellationToken);
        isChecked.SetResult();
        await document;
    }

    [Fact]
    public void LocalizedText_cache_is_not_poisoned()
    {
        using var language = Loc.UseForTest(Sample.Language("qps-ploc"), regional: RegionalFormat.Invariant);
        var text = Sample.Text("Copied", MessageArg.Name("a"), MessageArg.Size(5));

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal($"[{Fmt.Size(5)}: “a”]", text);
            using (Loc.EnglishScope()) Assert.Equal("Copied “a”, 5 bytes", text);
            Assert.Equal("Copied “a”, 5 bytes", text.ToEnglish());
        }
    }

    /// <summary>A question about a language is asked in that language, with the numbers of the system.</summary>
    [Fact]
    public void LanguageScope_changes_the_language_alone()
    {
        using var language = SeedLanguages.Use("cs", "de-DE", isolation: true);
        using (Loc.LanguageScope(SeedLanguages.Of("ru")))
        {
            Assert.Equal("1.234{00A0}байта", TestRows.Cell(Fmt.Size(1234, SizeStyle.Exact)));
            Assert.True(Loc.IsolationEnabled);
        }
        Assert.Equal("1.234{00A0}bajtů", TestRows.Cell(Fmt.Size(1234, SizeStyle.Exact)));

        // Inside a document the question still has the system's formats, and the document goes on in English after it.
        using (Loc.EnglishScope())
        {
            using (Loc.LanguageScope(SeedLanguages.Of("ru"))) Assert.Equal("байт", Fmt.Size(5)[^4..]);
            Assert.Equal("5 bytes", Fmt.Size(5));
        }
    }
}
