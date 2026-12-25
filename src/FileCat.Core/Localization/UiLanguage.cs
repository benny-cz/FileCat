using System.Globalization;

namespace FileCat.Core.Localization;

/// <summary>A language that this build of FileCat registers.</summary>
public sealed class UiLanguage
{
    private CultureInfo? _culture;
    private DateTimeFormatInfo? _dateNames;

    internal UiLanguage(RegistryEntry entry)
    {
        Id = entry.Id;
        EnglishName = entry.Name;
        Endonym = entry.Endonym;
        IsRightToLeft = entry.RightToLeft;
        State = entry.State;
        Enabled = entry.Enabled;
        Script = entry.Script;
        Sample = entry.Sample;
        WindowsName = entry.Windows.Length == 0 ? null : entry.Windows;
        Reviewers = entry.Reviewers;
        Match = entry.Match;
        Exclude = entry.Exclude;
        HanSpacing = entry.HanSpacing;
        ApostropheBreaks = entry.ApostropheBreaks;
        LatinAccessKeys = entry.LatinAccessKeys;
        TypedLetters = entry.TypedLetters;
        Abbreviations = entry.Abbreviations;
        Categories = entry.Categories;
        Plural = entry.Plural;
        KeyNames = new KeyNameTable(entry.KeyNames);
        LayoutTwins = entry.LayoutTwins;
    }

    /// <summary>The language's BCP 47 tag, for example "pt-BR". It names the language's catalogs and is what FileCat stores.</summary>
    public string Id { get; }

    public string EnglishName { get; }

    /// <summary>The language's own name, which the language list shows.</summary>
    public string Endonym { get; }

    public bool IsRightToLeft { get; }
    public LanguageState State { get; }

    /// <summary>False for a language that the build knows but has no texts for.</summary>
    public bool Enabled { get; }

    /// <summary>The ISO 15924 code of the script that the language's texts are written in.</summary>
    public string Script { get; }

    /// <summary>Letters that a font for the language has to have; empty for a language in Latin letters.</summary>
    public string Sample { get; }

    /// <summary>The language's name for Windows. A test language has none.</summary>
    public string? WindowsName { get; }

    /// <summary>
    /// The culture of <see cref="Id"/>. It is the invariant one for a test language, and in a process whose runtime has no
    /// cultures.
    /// </summary>
    public CultureInfo Culture => _culture ??= MakeCulture();

    /// <summary>
    /// The language's names of the months and the days, and the invariant culture's everything else: for a date format that a
    /// person has written for one of FileCat's columns.
    /// </summary>
    internal DateTimeFormatInfo DateNames => _dateNames ??= MakeDateNames();

    /// <summary>What stands before and after the number of a size; <see cref="Fmt"/> reads it from the catalog once.</summary>
    internal (string Before, string After)[]? SizeUnits { get; set; }

    /// <summary>The people who reviewed the texts.</summary>
    public IReadOnlyList<string> Reviewers { get; }

    /// <summary>The tags that select the language, the most specific first, and those that never do.</summary>
    internal IReadOnlyList<string> Match { get; }
    internal IReadOnlyList<string> Exclude { get; }

    /// <summary>A space stands where a placeholder's value of Latin letters or digits meets a Han character.</summary>
    internal bool HanSpacing { get; }

    /// <summary>An apostrophe ends a word, as in French, so the command search splits a text there.</summary>
    internal bool ApostropheBreaks { get; }

    /// <summary>An access key is a Latin capital in parentheses after the text.</summary>
    internal bool LatinAccessKeys { get; }

    /// <summary>The letters that the language's standard keyboard layout types.</summary>
    internal string TypedLetters { get; }

    /// <summary>The abbreviations whose period ends no sentence.</summary>
    internal IReadOnlyList<string> Abbreviations { get; }

    /// <summary>The plural categories that whole numbers reach. A plural message has a text for each, in this order.</summary>
    internal PluralCategory[] Categories { get; }

    internal PluralRule Plural { get; }

    internal KeyNameTable KeyNames { get; }

    /// <summary>The Latin letter on the key that types each letter of the language's keyboard layout.</summary>
    internal (char Typed, char Latin)[] LayoutTwins { get; }

    /// <summary>
    /// The Latin letter on the key that types a letter in the language's keyboard layout, or null where the layout has Latin
    /// letters itself or no letter on that key.
    /// </summary>
    public char? LatinLetterOf(char typed)
    {
        foreach (var (letter, latin) in LayoutTwins)
            if (letter == typed) return latin;
        return null;
    }

    /// <summary>
    /// Which of the texts of a plural message fits a number. Only a number with a fraction can be of a category that has no
    /// text; it takes the one of <see cref="PluralCategory.Other"/>, or the last where there is none.
    /// </summary>
    internal int CategoryIndex(PluralOperands number)
    {
        var category = Plural.Select(number);
        int other = Categories.Length - 1;
        for (int i = 0; i < Categories.Length; i++)
        {
            if (Categories[i] == category) return i;
            if (Categories[i] == PluralCategory.Other) other = i;
        }
        return other;
    }

    public override string ToString() => Id;

    private CultureInfo MakeCulture()
    {
        if (State == LanguageState.Test) return CultureInfo.InvariantCulture;
        try
        {
            return CultureInfo.GetCultureInfo(Id);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private DateTimeFormatInfo MakeDateNames()
    {
        if (State == LanguageState.Source) return DateTimeFormatInfo.InvariantInfo;
        var (names, own) = ((DateTimeFormatInfo)DateTimeFormatInfo.InvariantInfo.Clone(), Culture.DateTimeFormat);
        names.MonthNames = own.MonthNames;
        names.MonthGenitiveNames = own.MonthGenitiveNames; // "21. prosince 2026", but "prosinec 2026"
        names.AbbreviatedMonthNames = own.AbbreviatedMonthNames;
        names.AbbreviatedMonthGenitiveNames = own.AbbreviatedMonthGenitiveNames;
        names.DayNames = own.DayNames;
        names.AbbreviatedDayNames = own.AbbreviatedDayNames;
        names.ShortestDayNames = own.ShortestDayNames;
        names.AMDesignator = own.AMDesignator;
        names.PMDesignator = own.PMDesignator;
        return DateTimeFormatInfo.ReadOnly(names);
    }
}
