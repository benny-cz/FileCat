using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.Screenshots;

/// <summary>
/// Which font draws which letters, for gate G-EX4-FONTS (docs/design/localization/TESTS.md §12): lines in the languages of the
/// translations, in every list of fonts that a theme has and at FileCat's sizes. It writes fonts.tsv, a picture for each list,
/// and what FileCat itself says about the languages that it knows.
/// </summary>
internal static class FontReport
{
    private static readonly double[] s_sizes = [11, 12, 13, 16];

    private static readonly (string Id, string Text)[] s_samples =
    [
        ("latin", "Hamburgefonstiv Ag 0123 (file).txt"),
        ("de", "Rechtsschutzversicherungsgesellschaften Übergrößenträger"),
        ("fr", "Sélectionnez l’élément à déplacer : œuvre, façade"),
        ("cs", "Příliš žluťoučký kůň úpěl ďábelské ódy"),
        ("sk", "Kŕdeľ šťastných ďatľov učí pri ústí Váhu mĺkveho koňa"),
        ("pl", "Zażółć gęślą jaźń"),
        ("uk", "Чуєш їх, доцю, га? Кумедна ж ти, прощайся без ґольфів!"),
        ("ru", "Съешь же ещё этих мягких французских булок"),
        ("he", "שלום עולם קובץ תיקייה"),
        ("he-points", "שָׁלוֹם עוֹלָם"),
        ("zh", "复制文件夹 删除 取消 确定"),
        ("zh-forms", "直 骨 角 海 门 画 写 令 今 化"), // Chinese and Japanese fonts draw these differently.
    ];

    internal static int Run(string output, string[] themes, Action<Window, string> save)
    {
        if (themes.Length == 0) themes = [.. ThemePalette.All.Select(palette => palette.Name)];
        var lines = new List<string> { "fonts\tused by\tsize\tsample\tdrawn by\tglyphs\tmissing\theight over latin" };
        var stacks = new Dictionary<string, (FontFamily Family, List<string> Users)>(StringComparer.Ordinal);
        foreach (string theme in themes)
        {
            ThemeManager.Apply(theme);
            foreach (string key in new[] { "FcFontFamily", "FcListFontFamily", "FcContentFontFamily" })
            {
                if (!Avalonia.Application.Current!.TryFindResource(key, out object? value) || value is not FontFamily family) continue;
                string names = string.Join(", ", family.FamilyNames);
                if (!stacks.TryGetValue(names, out var stack)) stacks[names] = stack = (family, []);
                stack.Users.Add($"{theme}:{key[2..^10]}");
            }
        }
        foreach (var (names, (family, users)) in stacks)
        {
            var typeface = new Typeface(family);
            var rows = new StackPanel { Margin = new Thickness(12), Spacing = 1, Children = { new TextBlock { Text = names, TextWrapping = TextWrapping.Wrap } } };
            foreach (double size in s_sizes)
            {
                using var latin = new TextLayout(s_samples[0].Text, typeface, size, Brushes.Black);
                foreach (var (id, text) in s_samples)
                {
                    using var layout = new TextLayout(text, typeface, size, Brushes.Black);
                    var runs = layout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToList();
                    int glyphs = runs.Sum(run => run.ShapedBuffer.Length);
                    int missing = runs.Sum(run => Enumerable.Range(0, run.ShapedBuffer.Length).Count(i => run.ShapedBuffer[i].GlyphIndex == 0));
                    string families = string.Join(", ", runs.Select(run => run.GlyphRun.GlyphTypeface.FamilyName).Distinct());
                    lines.Add(string.Join('\t', names, string.Join(", ", users), size.ToString(CultureInfo.InvariantCulture), id, families, glyphs.ToString(CultureInfo.InvariantCulture),
                        missing.ToString(CultureInfo.InvariantCulture), (layout.Height - latin.Height).ToString("0.00", CultureInfo.InvariantCulture)));
                    rows.Children.Add(new TextBlock { Text = text, FontFamily = family, FontSize = size });
                }
            }
            var window = new Window { Content = rows, Width = 640, Height = 1000 };
            window.Show();
            save(window, $"fonts-{stacks.Keys.ToList().IndexOf(names) + 1}.png");
            window.Close();
        }
        File.WriteAllLines(Path.Combine(output, "fonts.tsv"), lines);
        Console.WriteLine($"language {Loc.Language.Id}; default family {FontManager.Current.DefaultFontFamily.Name}; {FontManager.Current.SystemFonts.Count} families; {stacks.Count} lists of fonts");
        foreach (var fallback in LocalizedApplication.FontOptions(Loc.Decision, Loc.Host).FontFallbacks ?? []) Console.WriteLine($"registered: {fallback.FontFamily.Name}");
        foreach (var language in LanguageRegistry.All)
            Console.WriteLine($"{language.Id}: {(FontCoverage.Covers(language) ? "covered" : "not covered; " + (FontCoverage.NoticeFor(language)?.ToString() ?? "no notice"))}");
        return 0;
    }
}
