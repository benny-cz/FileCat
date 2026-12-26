using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Lists of names and texts (<c>docs/design/localization/FORMATTING.md</c> §8.3).</summary>
public sealed class FmtListTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "lists", "joined", MemberType = typeof(TestRows))]
    public void And_or_and_plain_lists_per_language(string kind, string language, string items, string expected)
    {
        using var scope = SeedLanguages.Use(language, "en-US");

        Assert.Equal(expected, TestRows.Cell(Fmt.ListOfNames(items.Split('|'), Enum.Parse<ListKind>(kind, ignoreCase: true))!));
    }

    [Fact]
    public void Two_items()
    {
        using var scope = SeedLanguages.Use("en", "en-US");

        Assert.Equal("a.txt and 1.5 KB", Fmt.List([LocalizedText.Of(MessageArg.Name("a.txt")), LocalizedText.Of(MessageArg.Size(1536))], ListKind.And));
        Assert.Equal("", Fmt.List([], ListKind.And));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "lists", "capped", MemberType = typeof(TestRows))]
    public void Capped_list_ends_with_the_more_item_joined_like_a_last_item(string language, string items, string max, string more, string expected)
    {
        using var scope = SeedLanguages.Use(language, "en-US");

        Assert.Equal(expected, TestRows.Cell(Fmt.ListOfNames(items.Split('|'), ListKind.And, int.Parse(max, CultureInfo.InvariantCulture), long.Parse(more, CultureInfo.InvariantCulture))!));
    }

    [Fact]
    public void Hebrew_and_takes_a_hyphen_before_a_digit_or_foreign_text_only()
    {
        using var scope = SeedLanguages.Use("he", "he-IL");

        Assert.Equal("תיקיה אחת וקובץ אחד", And("תיקיה אחת", "קובץ אחד"));
        Assert.Equal("3 תיקיות ו-12 קבצים", And("3 תיקיות", "12 קבצים"));
        Assert.Equal("a.txt ו-b.txt", Fmt.ListOfNames(["a.txt", "b.txt"], ListKind.And));

        static string And(params string[] items) => Fmt.List(items.Select(LocalizedText.Rendered), ListKind.And)!;
    }

    /// <summary>The text of a list's last joint depends on the language that the list is shown in, not on the one it was made in.</summary>
    [Fact]
    public void Last_joint_is_chosen_when_the_list_is_rendered()
    {
        LocalizedText list;
        using (SeedLanguages.Use("en", "en-US")) list = Fmt.ListOfNames(["א", "ב"], ListKind.And);

        using var scope = SeedLanguages.Use("he", "he-IL");
        Assert.Equal("א וב", list);
        Assert.Equal("א and ב", list.ToEnglish());
    }

    [Fact]
    public void Items_are_isolated_in_a_right_to_left_language()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);

        Assert.Equal("{2068}a.txt{2069}, {2068}ב{2069} ו-{2066}7{2069}",
            TestRows.Cell(Fmt.List([LocalizedText.Of(MessageArg.Name("a.txt")), LocalizedText.Of(MessageArg.Name("ב")), LocalizedText.Of(MessageArg.Count(7))], ListKind.And)!));
    }

    /// <summary>The rest of a list stands inside its first joint. A list as long as a whole folder needs no deeper stack for it.</summary>
    [Fact]
    public void Long_list_is_written_compared_and_stored()
    {
        using var scope = SeedLanguages.Use("en", "en-US");
        string[] names = [.. Enumerable.Range(1, 100_000).Select(n => $"{n}.txt")];
        var (list, same) = (Fmt.ListOfNames(names, ListKind.And), Fmt.ListOfNames(names, ListKind.And));

        string text = list;
        Assert.StartsWith("1.txt, 2.txt, ", text, StringComparison.Ordinal);
        Assert.EndsWith(", 99999.txt, and 100000.txt", text, StringComparison.Ordinal);
        Assert.Equal(list, same);
        Assert.Equal(list.GetHashCode(), same.GetHashCode());
        Assert.Equal(text, list.ToSegments().ToString());
        Assert.StartsWith("{\"en\":\"1.txt, 2.txt, ", list.ToStored(), StringComparison.Ordinal);
    }
}
