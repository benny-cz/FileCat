using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>An English text that a rule of §6 changed.</summary>
internal sealed record EnglishChange(string Rules, string Before, string After);

/// <summary>
/// Writes the texts of one message: values, numbers and names of keys become placeholders, which all its texts share.
/// </summary>
/// <param name="counted">The numbers that the text's wording depends on.</param>
internal sealed partial class TextComposer(PlaceholderRules rules, CommandTable? commands, string context, bool isHint, IReadOnlyList<CodeValue> counted)
{
    private readonly List<PlaceholderDraft> _drafts = [];
    private readonly string[] _counted = [.. counted.Select(PlaceholderRules.NumberCode)];

    public List<string> Doubts { get; } = [];
    public List<EnglishChange> Changes { get; } = [];

    /// <summary>Words that could name a key and were left as words.</summary>
    public List<KeyToken> Words { get; } = [];

    /// <summary>Why the text cannot be a message as it is; null when it can.</summary>
    public string? Problem { get; private set; }

    /// <summary>The text with a character for each placeholder (<see cref="EnglishRules.Mark"/>).</summary>
    public string Compose(Outcome outcome)
    {
        var text = new StringBuilder();
        var before = new StringBuilder(); // the text as it is today
        for (int i = 0; i < outcome.Parts.Count; i++)
        {
            var part = outcome.Parts[i];
            if (part.Value is not { } value)
            {
                text.Append(part.Words);
                before.Append(part.Words);
                continue;
            }
            string next = i + 1 < outcome.Parts.Count ? outcome.Parts[i + 1].Words ?? "" : "";
            var draft = rules.Of(value, part.Format, text.ToString(), next);
            // The number that chooses the wording is a count, whatever stands before it.
            if (_counted.Contains(draft.Code) && draft.Type is "ordinal" or "number") draft = draft with { Type = "count", Name = "count", Style = null, Doubt = null };
            Problem ??= draft.Problem;
            if (draft.Doubt is not null) Doubt(draft.Doubt);
            text.Length -= draft.Before;
            if (draft.After > 0) outcome = outcome with { Parts = [.. outcome.Parts.Take(i + 1), new OutcomePart(next[draft.After..], null), .. outcome.Parts.Skip(i + 2)] };
            int index = Add(draft with { Before = 0, After = 0, Doubt = null });
            text.Append(EnglishRules.Mark(index));
            before.Append(EnglishRules.Mark(index)).Append(next.AsSpan(0, draft.After));
        }
        var applied = new List<string>();
        string composed = WithoutNumbers(EnglishRules.Apply(text.ToString(), isHint, applied));
        if (applied.Contains("E-02")) Doubt("E-02: the text has a doubled space");
        if (applied.Count > 0) Changes.Add(new EnglishChange(string.Join(", ", applied), before.ToString(), composed));
        return WithoutKeys(composed);
    }

    /// <summary>
    /// Puts the count in place of the "1" that the text for one thing writes out. False when the text shows no number.
    /// </summary>
    public bool TryShowCount(CodeValue number, ref string text)
    {
        if (PlaceholderOf(number) is not { } count) return false;
        if (text.Contains(EnglishRules.Mark(count))) return true;
        if (One().Matches(text) is not [var one]) return false;
        text = string.Concat(text.AsSpan(0, one.Index), EnglishRules.Mark(count).ToString(), text.AsSpan(one.Index + 1));
        return true;
    }

    /// <summary>The placeholder that shows a counted number; null when no text does.</summary>
    public int? PlaceholderOf(CodeValue number) =>
        _drafts.FindIndex(d => d.Type is "count" or "size" && d.Code == PlaceholderRules.NumberCode(number)) is >= 0 and var at ? at : null;

    /// <summary>The placeholders of a text, in its order.</summary>
    public IEnumerable<PlaceholderDraft> DraftsIn(string text) => text.Select(EnglishRules.ValueOf).OfType<int>().Distinct().Select(i => _drafts[i]);

    /// <summary>
    /// The counts of a text that have a word after them which other languages make agree with the number: "{count} files",
    /// "{count} skipped". A number that is always the same needs one form only, which the translator writes.
    /// </summary>
    public IReadOnlyList<int> AgreeingCounts(string text) =>
        [.. AfterValue().Matches(text).Where(m => !PlaceholderRules.IsJoiningWord(m.Groups["word"].Value))
            .Select(m => EnglishRules.ValueOf(m.Value[0])!.Value).Where(i => _drafts[i] is { Type: "count", Code: { } code } && !code.All(c => char.IsAsciiDigit(c) || c == '_')).Distinct()];

    /// <summary>The names of the placeholders that the texts hold, in the order in which the first of them does.</summary>
    public IReadOnlyList<(string Name, PlaceholderDraft Draft)> Named(IEnumerable<string> texts, PlaceholderDraft? select, out Func<string, string> write)
    {
        int[] order = [.. texts.SelectMany(t => t.Select(EnglishRules.ValueOf)).OfType<int>().Distinct()];
        var names = new Dictionary<int, string>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (select is not null) taken.Add(select.Name);
        foreach (int index in order)
        {
            var draft = _drafts[index];
            bool isShared = order.Any(other => other != index && _drafts[other].Name == draft.Name);
            string name = isShared && draft.OwnName is not null && !taken.Contains(draft.OwnName) ? draft.OwnName : draft.Name;
            for (int number = 2; !taken.Add(name); number++) name = draft.Name + number.ToString(CultureInfo.InvariantCulture);
            names[index] = name;
        }
        write = text => string.Concat(text.Select(c => EnglishRules.ValueOf(c) is { } index ? $"{{{names[index]}}}" : c is '{' or '}' ? new string(c, 2) : c.ToString()));
        return [.. select is null ? [] : new[] { (select.Name, select) }, .. order.Select(i => (names[i], _drafts[i]))];
    }

    public string NameOf(int placeholder, IReadOnlyList<(string Name, PlaceholderDraft Draft)> named) => named.First(n => n.Draft == _drafts[placeholder]).Name;

    /// <summary>The text for the report, with the code of each value in braces.</summary>
    public string Shown(string text) => string.Concat(text.Select(c => EnglishRules.ValueOf(c) is { } index ? $"{{{_drafts[index].Code ?? _drafts[index].Name}}}" : c.ToString()));

    private void Doubt(string doubt)
    {
        if (!Doubts.Contains(doubt)) Doubts.Add(doubt);
    }

    private int Add(PlaceholderDraft draft)
    {
        int known = _drafts.FindIndex(d => d.Type == draft.Type && d.Code == draft.Code && d.Style == draft.Style && d.Chord == draft.Chord && d.CommandId == draft.CommandId);
        if (known >= 0) return known;
        _drafts.Add(draft);
        return _drafts.Count - 1;
    }

    /// <summary>A number of four or more digits that the text groups becomes a value, so that each language groups it in its way (C-02).</summary>
    private string WithoutNumbers(string text)
    {
        text = GroupedNumber().Replace(text, m =>
        {
            string code = m.Groups["number"].Value.Replace(',', '_');
            bool isBytes = m.Groups["bytes"].Success;
            return EnglishRules.Mark(Add(isBytes ? new PlaceholderDraft("size", "size", code, "a size") { Style = "exact" } : new PlaceholderDraft("count", "limit", code, "a fixed number"))).ToString();
        });
        return WrittenSize().Replace(text, m =>
        {
            string unit = m.Groups["unit"].Value;
            if (unit is not ("KB" or "KiB" or "MiB" or "GiB" or "TiB"))
            {
                Doubt($"C-02: the text keeps “{m.Value}”, which no style of a size writes");
                return m.Value;
            }
            int shift = unit[0] switch { 'K' => 10, 'M' => 20, 'G' => 30, _ => 40 };
            string code = $"{m.Groups["number"].Value}L << {shift}";
            return EnglishRules.Mark(Add(new PlaceholderDraft("size", "size", code, "a size") { Style = unit == "KB" ? null : "binaryWhole" })).ToString();
        });
    }

    /// <summary>The names of keys become placeholders (C-08).</summary>
    private string WithoutKeys(string text)
    {
        var tokens = KeyTokens.Find(text, isHint);
        var result = new StringBuilder(text);
        foreach (var token in tokens.Reverse())
        {
            if (token.Decision == KeyDecision.Ambiguous) Doubt($"C-08: “{token.Text}” may name a key");
            if (token.Decision != KeyDecision.Key)
            {
                if (token.Text.Length > 1) Words.Add(token);
                continue;
            }
            string chord = KeyTokens.ChordOf(token.Text);
            var draft = commands?.Of(chord, context) is { } command
                ? new PlaceholderDraft("command", char.ToLowerInvariant(command.Constant[0]) + command.Constant[1..], null, $"the key of the command “{command.Title}”") { CommandId = command.Id }
                : new PlaceholderDraft("key", KeyTokens.NameOf(token.Text), null, "a key") { Chord = chord };
            result.Remove(token.Start, token.Text.Length).Insert(token.Start, EnglishRules.Mark(Add(draft)));
        }
        return result.ToString();
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,_-])(?<number>\d{1,3}(?:,\d{3})+)(?![\p{N}]|[.,]\d)(?<bytes> bytes)?")]
    private static partial Regex GroupedNumber();

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,_-])(?<number>\d+) (?<unit>[KMGT]i?B)(?![\p{L}\p{N}/])")]
    private static partial Regex WrittenSize();

    [GeneratedRegex(@"[\uE000-\uE7FF] (?<word>\p{Ll}+)")]
    private static partial Regex AfterValue();

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,])1(?![\p{L}\p{N}%]|[.,]\d)")]
    private static partial Regex One();
}
