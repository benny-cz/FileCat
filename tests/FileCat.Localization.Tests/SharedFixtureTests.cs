using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using FileCat.Tests;
using Shared = FileCat.Tests.FixtureCatalogs;

namespace FileCat.Localization.Tests;

/// <summary>The source of the compiled catalogs in <c>tests/Shared/Catalogs</c>, which the other test projects read.</summary>
public sealed class SharedFixtureTests : IDisposable
{
    private static readonly string[] s_translated = ["de", "ru", "zh-Hans"];
    private readonly FixtureRepository _repository = new();
    private readonly Support.FixtureCatalogs _catalogs;

    public SharedFixtureTests()
    {
        _repository.RemoveCatalogs();
        _repository.WriteMessages("""
            "File": { "text": "_File", "role": "menuHeader", "mnemonics": "menu", "deferred": true, "note": "The menu with the commands for files." },
            "Edit": { "text": "_Edit", "role": "menuHeader", "mnemonics": "menu", "deferred": true, "note": "The menu with the commands that change a text." },
            "Exit": { "text": "E_xit", "role": "menuHeader", "mnemonics": "menu", "deferred": true, "note": "Closes the program." }
            """);
        _catalogs = new Support.FixtureCatalogs(_repository, translations: new TestTranslations(
        [
            ("de", "Sample.File", "_Datei"), ("de", "Sample.Edit", "_Bearbeiten"), ("de", "Sample.Exit", "B_eenden"),
            ("ru", "Sample.File", "_Файл"), ("ru", "Sample.Edit", "_Правка"), ("ru", "Sample.Exit", "_Выход"),
            ("zh-Hans", "Sample.File", "文件(_F)"), ("zh-Hans", "Sample.Edit", "编辑(_E)"), ("zh-Hans", "Sample.Exit", "退出(_X)"),
        ]).Of);
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Checked_in_catalogs_are_what_the_tool_compiles()
    {
        var files = s_translated.Prepend("en").ToDictionary(id => id + Shared.Ending, id => _catalogs.Catalogs[id]);
        files.Add(Shared.Registry, _catalogs.File(RegistryFormat.ResourceName + ".bin"));
        files.Add(Shared.ShapeFile, JsonSerializer.SerializeToUtf8Bytes(new Shared.Shape(_catalogs.Index.ShapeHash, _catalogs.Index.Layouts, _catalogs.Index.Descriptors,
            Shared.MenuNames.ToDictionary(name => name, _catalogs.Message))));
        if (BaselineFile.IsWritten)
        {
            Directory.CreateDirectory(Shared.Folder);
            foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(Shared.Folder, name), bytes);
        }
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), Directory.EnumerateFiles(Shared.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var (name, bytes) in files)
            Assert.True(File.ReadAllBytes(Path.Combine(Shared.Folder, name)).AsSpan().SequenceEqual(bytes), $"{name} is out of date. Run eng/localization/Update-TestFixtures.ps1.");
    }

    /// <summary>The other test projects get these texts. A window's control reads the mark of the access key, and nothing else does.</summary>
    [Fact]
    public void Texts_are_served_in_their_languages()
    {
        Assert.Equal(["File", "Edit", "Exit"], In("de", isolation: false).Select(text => text.English));
        Assert.Equal(["Datei", "Bearbeiten", "Beenden"], In("de", isolation: false).Select(text => text.Shown));
        Assert.Equal(["_Datei", "_Bearbeiten", "B_eenden"], In("de", isolation: true).Select(text => text.Shown));
        Assert.Equal(["_Файл", "_Правка", "_Выход"], In("ru", isolation: true).Select(text => text.Shown));
        // macOS has no access keys, so there the letter in parentheses would mean nothing.
        Assert.Equal(OperatingSystem.IsMacOS() ? ["文件", "编辑", "退出"] : ["文件(_F)", "编辑(_E)", "退出(_X)"], In("zh-Hans", isolation: true).Select(text => text.Shown));
        Assert.Equal(["文件", "编辑", "退出"], In("zh-Hans", isolation: false).Select(text => text.Shown));

        // Inside another text the mark would be a letter of the text.
        using var scope = Loc.UseForTest(Shared.Language("de"), isolation: true);
        Assert.Equal("Datei · Beenden", Fmt.Parts(Shared.Text("File"), Shared.Text("Exit")).ToString());

        static (string Shown, string English)[] In(string language, bool isolation)
        {
            using var scope = Loc.UseForTest(Shared.Language(language), isolation);
            return [.. Shared.MenuNames.Select(Shared.Text).Select(text => (text.ToString(), text.ToEnglish()))];
        }
    }
}
