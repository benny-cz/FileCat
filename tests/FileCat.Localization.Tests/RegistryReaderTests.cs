extern alias tool;

using System.Buffers.Binary;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledEntry = tool::FileCat.Core.Localization.RegistryEntry;
using CompiledState = tool::FileCat.Core.Localization.LanguageState;

namespace FileCat.Localization.Tests;

/// <summary>The language registry (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10.1), written by the tool and read by <c>FileCat.Core</c>.</summary>
public sealed class RegistryReaderTests : IDisposable
{
    private const int CountAt = 6;
    private const int LengthAt = 8;
    private const int Buffers = 10_000;

    private static readonly CompiledEntry English = new() { Id = "en", Name = "English", State = CompiledState.Source, Enabled = true };
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Reads_every_field()
    {
        _repository.Change(FixtureRepository.Languages, "\"state\": \"preview\", \"enabled\": false, \"match\": [\"fr\"]",
            "\"state\": \"reviewed\", \"enabled\": true, \"reviewers\": [\"Ana\", \"Ben\"], \"match\": [\"fr\"]");
        var release = new FixtureCatalogs(_repository, flavor: BuildFlavor.Release).Languages;
        var test = new FixtureCatalogs(_repository).Languages;

        Assert.Equal(["en", "cs", "de", "es", "fr", "pl", "pt-BR", "sk", "ru", "uk", "he", "zh-Hans"], release.Select(l => l.Id));
        Assert.Equal([.. release.Select(l => l.Id), "qps-ploc", "qps-ploca", "qps-plocm"], test.Select(l => l.Id));
        Assert.Equal(["en", "fr"], release.Where(l => l.Enabled).Select(l => l.Id));
        Assert.All(test, l => Assert.True(l.Enabled));

        var english = release[0];
        Assert.Equal(("English", "English", "Latn", LanguageState.Source, "en-US", "en"),
            (english.EnglishName, english.Endonym, english.Script, english.State, english.WindowsName, english.Culture.Name));
        Assert.Equal([PluralCategory.One, PluralCategory.Other], english.Categories);
        Assert.Equal((false, false, false, false, ""), (english.IsRightToLeft, english.HanSpacing, english.ApostropheBreaks, english.LatinAccessKeys, english.Sample));

        var czech = release[1];
        Assert.Equal(("Czech", "Čeština", LanguageState.Preview), (czech.EnglishName, czech.Endonym, czech.State));
        Assert.Equal(["např.", "tj."], czech.Abbreviations);
        Assert.Equal("abcdefghijklmnopqrstuvwxyzáčďéěíňóřšťúůýž", czech.TypedLetters);

        var french = release[4];
        Assert.Equal((LanguageState.Reviewed, true), (french.State, french.ApostropheBreaks));
        Assert.Equal(["Ana", "Ben"], french.Reviewers);

        var hebrew = release[10];
        Assert.Equal((true, "Hebr", "עברית"), (hebrew.IsRightToLeft, hebrew.Script, hebrew.Sample));
        Assert.Equal(["he", "iw"], hebrew.Match);
        Assert.Equal([PluralCategory.One, PluralCategory.Two, PluralCategory.Other], hebrew.Categories);
        Assert.Equal(24, hebrew.LayoutTwins.Length); // no Hebrew letter has a capital
        Assert.Contains(('ש', 'a'), hebrew.LayoutTwins);
        Assert.Contains(('ы', 's'), release[8].LayoutTwins);
        Assert.Contains(('Ы', 'S'), release[8].LayoutTwins);
        Assert.Empty(english.LayoutTwins);

        var chinese = release[11];
        Assert.Equal((true, true), (chinese.HanSpacing, chinese.LatinAccessKeys));
        Assert.Equal(["zh-Hant", "zh-TW", "zh-HK", "zh-MO"], chinese.Exclude);
        Assert.Equal([PluralCategory.Other], chinese.Categories);

        Assert.Equal((LanguageState.Test, null, ""), (test[^1].State, test[^1].WindowsName, test[^1].Culture.Name));
    }

    [Fact]
    public void Reads_the_key_names()
    {
        var entries = RegistryFormat.Read(new FixtureCatalogs(_repository).File(ComponentCompiler.RegistryName), out _)!;

        Assert.Equal(["Ctrl", "Alt", "Shift", "Meta", "Escape", "Back", "PageUp", "Add", "OemPeriod"], entries[0].KeyNames.Select(k => k.Key));
        Assert.Equal(new KeyNameEntry("Meta", "Meta") { MacOS = "Cmd", Spoken = "Windows key", SpokenMacOS = "Command" }, entries[0].KeyNames[3]);
        Assert.Equal(new KeyNameEntry("Back", "Backspace") { Terminal = "Bksp" }, entries[0].KeyNames[5]);
        Assert.Equal(new KeyNameEntry("Add", "Num+") { Windows = "Num +", Linux = "KP+", Spoken = "Numpad Plus" }, entries[0].KeyNames[7]);
        Assert.Equal("Umschalt", entries.Single(e => e.Id == "de").KeyNames[2].Name);
        Assert.Same(entries[0].KeyNames, entries[^1].KeyNames); // a test language uses the English names
    }

    [Theory]
    [InlineData("magic", 0, -1, "it is no language registry")]
    [InlineData("version", 4, 1, "its format has the version 2, not 1")]
    [InlineData("length", LengthAt, 1, "bytes, not")]
    [InlineData("no language", CountAt, -1, "it has 0 languages")]
    [InlineData("one language more", CountAt, 1, "language 1")]
    [InlineData("the plural rule before the parts", 0, -1, "the plural rule of language 0 lies outside its part")]
    [InlineData("the plural rule past the end", 0, 10_000, "the plural rule of language 0 lies outside its part")]
    [InlineData("the key names past the end", 1, 10_000, "the key-name table of language 0 lies outside its part")]
    [InlineData("the layout twins past the end", 2, 10_000, "the layout twins of language 0 lies outside its part")]
    public void Rejects_wrong_magic_version_length_count_or_offset(string field, int at, int difference, string reason)
    {
        byte[] registry = RegistryWriter.Write([English with
        {
            Plural = tool::FileCat.Core.Localization.PluralRule.English,
            KeyNames = [new("Ctrl", "Ctrl")],
            LayoutTwins = [('ы', 's')],
        }]);
        Assert.NotNull(RegistryFormat.Read(registry, out _));

        if (field.StartsWith("the ", StringComparison.Ordinal)) at = OffsetsIn(registry) + at * sizeof(int);
        BinaryPrimitives.WriteInt32LittleEndian(registry.AsSpan(at), BinaryPrimitives.ReadInt32LittleEndian(registry.AsSpan(at)) + difference);

        Assert.Null(RegistryFormat.Read(registry, out string? problem));
        Assert.Contains(reason, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_more_than_64_languages_or_64_KiB()
    {
        CompiledEntry[] most = [English, .. Enumerable.Range(1, 63).Select(i => Preview($"x{i}"))];
        Assert.Equal(64, RegistryFormat.Read(RegistryWriter.Write(most), out _)!.Length);
        Assert.Null(RegistryFormat.Read(RegistryWriter.Write([.. most, Preview("x64")]), out string? problem));
        Assert.Equal("it has 65 languages", problem);

        int rest = RegistryFormat.LargestResource - RegistryWriter.Write([English]).Length;
        Assert.NotNull(RegistryFormat.Read(RegistryWriter.Write([English with { Sample = new string('a', rest) }]), out _));
        Assert.Null(RegistryFormat.Read(RegistryWriter.Write([English with { Sample = new string('a', rest + 1) }]), out problem));
        Assert.Equal("it has 65537 bytes", problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("e_n")]
    [InlineData("é1")]
    [InlineData("../en")]
    [InlineData("abcdefgh-abcdefgh-abcdefgh")]
    public void Rejects_an_ID_outside_the_pattern(string id)
    {
        Assert.Null(RegistryFormat.Read(RegistryWriter.Write([English, Preview(id)]), out string? problem));
        Assert.Equal("language 1 has no valid ID", problem);
    }

    [Fact]
    public void Rejects_a_registry_without_the_source_language()
    {
        foreach (var entries in new CompiledEntry[][]
        {
            [English with { State = CompiledState.Reviewed }],
            [English with { Id = "de" }],
            [English, new CompiledEntry { Id = "de", State = CompiledState.Source }],
        })
        {
            Assert.Null(RegistryFormat.Read(RegistryWriter.Write(entries), out string? problem));
            Assert.Equal("en is not its one source language", problem);
        }
    }

    [Fact]
    public void Damaged_registry_is_English_alone_with_one_diagnostic_line()
    {
        using var scope = Loc.UseForTest(LanguageRegistry.English);

        var english = Assert.Single(LanguageRegistry.Parse([1, 2, 3]));

        Assert.Equal(("en", LanguageState.Source, true, false), (english.Id, english.State, english.Enabled, english.IsRightToLeft));
        Assert.Equal([1, 0, 1, 1], new long[] { 0, 1, 2, 21 }.Select(n => english.CategoryIndex(PluralOperands.From(n))));
        Assert.Equal(["Localization: the language registry was not used: it is no language registry"], Loc.PendingDiagnostics);
    }

    [Fact]
    public void Never_throws_on_random_bytes()
    {
        var random = new Random(20261222);
        byte[] good = new FixtureCatalogs(_repository).File(ComponentCompiler.RegistryName);
        for (int i = 0; i < Buffers; i++)
        {
            byte[] bytes = i % 4 == 0 ? new byte[random.Next(400)] : [.. good[..(i % 4 == 1 ? random.Next(good.Length) : good.Length)]];
            if (i % 4 == 0) random.NextBytes(bytes);
            else
                for (int changes = random.Next(1, 5); changes > 0 && bytes.Length > 0; changes--) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            if (bytes.Length >= RegistryFormat.HeaderLength)
            {
                // Without a right magic, version and length no other check would run.
                RegistryFormat.Magic.CopyTo(bytes);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), RegistryFormat.Version);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(LengthAt), bytes.Length);
            }

            var entries = RegistryFormat.Read(bytes, out string? problem);

            Assert.Equal(entries is null, problem is not null);
            foreach (var language in entries ?? []) new UiLanguage(language).CategoryIndex(PluralOperands.From(i));
        }
    }

    private static CompiledEntry Preview(string id) => new() { Id = id, State = CompiledState.Preview };

    // In a registry of one language the three offsets of its parts stand right before the first part, which the first of them names.
    private static int OffsetsIn(byte[] registry) =>
        Enumerable.Range(RegistryFormat.HeaderLength, registry.Length).First(at => BinaryPrimitives.ReadInt32LittleEndian(registry.AsSpan(at)) == at + 3 * sizeof(int));
}
