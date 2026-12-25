using System.Globalization;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <param name="Text">The rule as CLDR writes it: a condition, then its samples.</param>
internal sealed partial record CldrRule(string Category, string Text)
{
    private const string IntegerMark = "@integer";

    /// <summary>Empty for <c>other</c>, which has no condition.</summary>
    public string Condition => (Text.IndexOf('@') is >= 0 and var samples ? Text[..samples] : Text).Trim();

    /// <summary>Some whole number belongs to the category.</summary>
    public bool HasIntegers => Text.Contains(IntegerMark, StringComparison.Ordinal);

    /// <summary>The whole numbers that CLDR gives as samples, as it writes them: <c>0, 2~16, 100, 1000, …</c>.</summary>
    public string Integers => Text.IndexOf(IntegerMark, StringComparison.Ordinal) is >= 0 and var start
        ? (Text.IndexOf("@decimal", start, StringComparison.Ordinal) is >= 0 and var end ? Text[(start + IntegerMark.Length)..end] : Text[(start + IntegerMark.Length)..]).Trim()
        : "";

    /// <summary>Exactly one whole number belongs to the category.</summary>
    public bool HasOneInteger => Integers is { Length: > 0 } integers && integers.All(char.IsAsciiDigit);

    public PluralCategory Code => Enum.Parse<PluralCategory>(Category, ignoreCase: true);

    /// <summary>The condition as the runtime evaluates it.</summary>
    /// <exception cref="FormatException">CLDR writes a form that the pinned file does not have.</exception>
    public PluralCondition Compile() =>
        new(Code, [.. Condition.Split(" or ").Select(relations => relations.Split(" and ").Select(CompileRelation).ToArray())]);

    private static PluralRelation CompileRelation(string text)
    {
        if (Relation.Match(text) is not { Success: true } match) throw new FormatException($"“{text}” is no relation of a plural rule that the tool knows.");
        var operand = match.Groups["operand"].Value is "c" ? PluralOperand.E : Enum.Parse<PluralOperand>(match.Groups["operand"].Value, ignoreCase: true);
        uint modulus = match.Groups["modulus"] is { Success: true } digits ? Number(digits.Value) : 0;
        var ranges = match.Groups["ranges"].Value.Split(',').Select(r => r.Split("..")).Select(ends => (Number(ends[0]), Number(ends[^1])));
        return new PluralRelation(operand, modulus, match.Groups["not"].Success, [.. ranges]);
    }

    private static uint Number(string digits) => uint.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<operand>[nivwftec])( % (?<modulus>\d+))? (?<not>!)?= (?<ranges>\d+(\.\.\d+)?(,\d+(\.\.\d+)?)*)\z", RegexOptions.ExplicitCapture)]
    private static partial Regex Relation { get; }
}

/// <summary>The cardinal plural rules of the pinned CLDR file.</summary>
internal sealed class CldrPlurals
{
    private const string Rule = "V-02";
    private const string CategoryPrefix = "pluralRule-count-";
    private readonly Dictionary<string, IReadOnlyList<CldrRule>> _locales = new(StringComparer.Ordinal);

    private CldrPlurals(string version) => Version = version;

    /// <summary>In CLDR's order, which is the order of a language's <c>plural</c> list.</summary>
    public static IReadOnlyList<string> Categories { get; } = ["zero", "one", "two", "few", "many", "other"];

    public string Version { get; }

    /// <summary>A locale's rules in the order of <see cref="Categories"/>; null when CLDR has none for it.</summary>
    public IReadOnlyList<CldrRule>? Rules(string locale) => _locales.GetValueOrDefault(locale);

    /// <summary>A locale's rules as the runtime evaluates them. <c>other</c> has no condition.</summary>
    public static PluralRule Compile(IEnumerable<CldrRule> rules) => new([.. rules.Where(r => r.Condition.Length > 0).Select(r => r.Compile())]);

    /// <summary>The categories that whole numbers reach under a locale's rules.</summary>
    public static IReadOnlyList<CldrRule> WithIntegers(IEnumerable<CldrRule> rules) => [.. rules.Where(r => r.HasIntegers)];

    /// <summary>For each plural form of a language: only one whole number has it.</summary>
    public static IReadOnlyList<bool> HaveOneNumber(CldrPlurals? plurals, Language language) =>
        [.. language.Plural.Select(c => plurals?.Rules(language.PluralRule)?.Any(r => r.Category == c && r.HasOneInteger) == true)];

    /// <summary>Null, with a finding, when the file is not there or is no CLDR file.</summary>
    public static CldrPlurals? Read(Repository repository, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.PluralRules, findings);
        if (source is null || root is null) return null;
        var data = root["supplemental"];
        if (data?["version"]?["_cldrVersion"] is not { Kind: JsonKind.String } version
            || data["plurals-type-cardinal"] is not { Kind: JsonKind.Object } locales)
        {
            findings.Error(source, 0, Rule, "the file holds no cardinal plural rules of CLDR");
            return null;
        }

        var plurals = new CldrPlurals(version.Text);
        foreach (var locale in locales.Members)
            plurals._locales[locale.Name] =
            [
                .. Categories.Select(c => (Category: c, Rule: locale.Value[CategoryPrefix + c])).Where(r => r.Rule is not null)
                    .Select(r => new CldrRule(r.Category, r.Rule!.Text)),
            ];
        return plurals;
    }
}
