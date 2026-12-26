using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

public sealed class CommandSearchMatcherTests
{
    [Theory]
    [InlineData("Soubory", "soubory")]
    [InlineData("Příliš ŽLUŤOUČKÝ kůň", "prilis zlutoucky kun")]
    [InlineData("Sélectionner l’élément", "selectionner lelement")]
    [InlineData("Ёлка, їжак", "елка, іжак")]
    [InlineData("שָׁלוֹם", "שלום")] // Points are marks too.
    [InlineData("文件夹", "文件夹")]
    [InlineData("ﬁle Ｎａｍｅ…", "file name...")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Fold_removes_marks_and_case(string? text, string folded)
    {
        Assert.Equal(folded, CommandSearchMatcher.Fold(text));
        Assert.Equal(folded, CommandSearchMatcher.Fold(text?.Normalize(System.Text.NormalizationForm.FormD))); // However the letters were typed.
        Assert.Equal(folded, CommandSearchMatcher.Fold(folded));
    }

    [Fact]
    public void Fold_treats_a_no_break_space_as_a_space() =>
        Assert.Equal("10 mib of 20", CommandSearchMatcher.Fold("10" + (char)0x00A0 + "MiB" + (char)0x202F + "of 20"));

    [Fact]
    public void Fold_maps_the_Polish_l_and_the_German_sharp_s()
    {
        foreach (var language in new[] { LanguageRegistry.English, Language("pl"), Language("de") })
        {
            using var scope = Loc.UseForTest(language);
            Assert.Equal("zolc, lodz", CommandSearchMatcher.Fold("Żółć, ŁÓDŹ"));
            Assert.Equal("grosse, gross", CommandSearchMatcher.Fold("Größe, GRO" + (char)0x1E9E));
        }
    }

    [Fact]
    public void Fold_removes_apostrophes_or_breaks_at_them_by_the_UI_language()
    {
        string[] ukrainian = ["об'єкт", "об" + (char)0x2019 + "єкт", "об" + (char)0x02BC + "єкт", "обєкт"];
        foreach (string text in ukrainian) Assert.Equal("обєкт", CommandSearchMatcher.Fold(text));
        Assert.Equal(["annuler", "laction"], CommandSearchMatcher.Words("Annuler l’action"));

        using var scope = Loc.UseForTest(Language("fr", apostropheBreaks: true));
        Assert.Equal(["annuler", "l", "action"], CommandSearchMatcher.Words("Annuler l’action"));
        Assert.Equal(["annuler", "l", "action"], CommandSearchMatcher.Words("annuler l'action"));
    }

    [Fact]
    public void Fold_can_keep_the_case_and_then_has_the_same_length()
    {
        foreach (string text in new[] { "KeyCapture Žluť", "ŁÓDŹ GRO" + (char)0x1E9E, "об’ЄКТ" })
        {
            string kept = CommandSearchMatcher.Fold(text, keepCase: true);
            Assert.Equal(CommandSearchMatcher.Fold(text), kept.ToLowerInvariant());
            Assert.NotEqual(kept, kept.ToLowerInvariant());
        }
    }

    [Fact]
    public void Fold_takes_half_of_a_character() => // A paste can bring it, and it cannot be normalized.
        Assert.Equal(["e", "x"], CommandSearchMatcher.Words("é" + (char)0xD842 + "X"));

    [Theory]
    [InlineData("Ctrl+Shift+P", "ctrl", "shift", "p")]
    [InlineData("  Disk usage… (F7)", "disk", "usage", "f7")]
    [InlineData("Datei_umbenennen/Ordner", "datei", "umbenennen", "ordner")]
    [InlineData("复制文件(C)", "复制文件", "c")]
    [InlineData(" … ")]
    [InlineData(null)]
    public void Words_splits_folded_text_at_everything_but_letters_and_digits(string? text, params string[] words) => Assert.Equal(words, CommandSearchMatcher.Words(text));

    [Theory]
    [InlineData("复制", true)]
    [InlineData("x复", true)]
    [InlineData("𠮷", true)] // two code units
    [InlineData("קובץ", true)]
    [InlineData("copy", false)]
    [InlineData("файл", false)]
    [InlineData("ファイル", false)]
    [InlineData("2026", false)]
    [InlineData("", false)]
    public void MatchesAnywhere_is_true_for_Han_and_Hebrew_letters_only(string word, bool expected) => Assert.Equal(expected, CommandSearchMatcher.MatchesAnywhere(word));

    private static UiLanguage Language(string id, bool apostropheBreaks = false) => new(new RegistryEntry
    {
        Id = id, Name = id, Endonym = id, Script = "Latn", State = LanguageState.Reviewed, Enabled = true, Match = [id], ApostropheBreaks = apostropheBreaks,
    });
}
