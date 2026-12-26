using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Makes the messages of a text, and the code that stands in its place (<c>CONVERSION_RULES.md</c> §3).</summary>
internal sealed partial class TextPlanner(PlaceholderRules rules, CommandTable? commands)
{
    // More messages than this for one text are no conversion that a person can judge in a report.
    private const int MostMessages = 12;

    private static readonly string[] s_oneOrMany = ["one", "many"];

    /// <summary>One way in which a text turns out, with a character for each value; one text for each width.</summary>
    private sealed record Wording(IReadOnlyList<Choice> Choices, IReadOnlyList<string> Steps)
    {
        public bool IsEmpty => Steps.All(s => s.Length == 0);

        public Choice? ChoiceOf(Decision decision) => Choices.FirstOrDefault(c => c.Decision.Key == decision.Key);

        public Wording Without(Decision decision) => this with { Choices = [.. Choices.Where(c => c.Decision.Key != decision.Key)] };
    }

    /// <summary>The tool cannot make a message of the text.</summary>
    private sealed class ByHandException(string reason) : Exception(reason);

    /// <summary>What is made for one section of a text.</summary>
    private sealed record Section(TextPlan Plan, TextComposer Composer, TextContext Context, bool IsJoined);

    /// <param name="steps">The text; for a row that is written in several widths, the text for each, the widest first.</param>
    public TextPlan Plan(IReadOnlyList<CodeValue> steps, TextContext context)
    {
        var plan = new TextPlan();
        try
        {
            plan.Code = steps is [var text] && context.Role != "hint" ? OfText(text, context, plan) : OfRow(steps, context, plan);
            if (plan.Messages.Count() > MostMessages) throw new ByHandException($"C-04: the text has more than {MostMessages} forms");
        }
        catch (ByHandException reason)
        {
            plan.Code = null;
            plan.Problem = reason.Message;
        }
        return plan;
    }

    private NewCode OfText(CodeValue text, TextContext context, TextPlan plan)
    {
        var pieces = new List<IReadOnlyList<Outcome>>();
        foreach (var piece in TextOutcomes.OfPieces(text)) pieces.Add(piece ?? throw TooMany());
        AddRules(text, plan);
        // Without a choice, a gap or a second number the sentences of a text stay one message.
        bool isWhole = pieces.All(p => p is [{ Choices.Count: 0 }]);
        if (isWhole)
        {
            var whole = TextOutcomes.Joined(pieces) ?? throw TooMany();
            var composer = new TextComposer(rules, commands, context.Area.Context, isHint: false, []);
            string composed = composer.Compose(whole[0]);
            isWhole = !HasGap(whole[0]) && composer.AgreeingCounts(composed).Count < 2;
        }
        var root = isWhole ? new TextSection(null, [], TextOutcomes.Joined(pieces)) : TextSections.Of(pieces);
        return OfSection(root, context, plan, isJoined: false);
    }

    /// <summary>A row of keys and what they do, or a text in several widths.</summary>
    private NewCode OfRow(IReadOnlyList<CodeValue> steps, TextContext context, TextPlan plan)
    {
        plan.Rules.Add("C-15");
        IReadOnlyList<(IReadOnlyList<Choice> Choices, IReadOnlyList<Outcome> Steps)> rows = [([], [])];
        foreach (var step in steps)
        {
            var outcomes = TextOutcomes.Of(step) ?? throw TooMany();
            rows = [.. rows.SelectMany(r => outcomes.Select(o => (Row: r, Next: o, Both: new Outcome(r.Choices, []).Then(o with { Parts = [] }))))
                .Where(r => r.Both is not null).Select(r => (r.Both!.Choices, (IReadOnlyList<Outcome>)[.. r.Row.Steps, r.Next]))];
            if (rows.Count > MostMessages * CatalogSchema.MostVariants) throw TooMany();
        }
        var composer = Composer(rows.SelectMany(r => r.Choices), context, isHint: context.Role == "hint");
        var wordings = rows.Select(r => new Wording(r.Choices, [.. r.Steps.Select(composer.Compose)])).ToArray();
        return OfWordings(wordings, new Section(plan, composer, context, IsJoined: false));
    }

    private NewCode OfSection(TextSection section, TextContext context, TextPlan plan, bool isJoined)
    {
        if (section.Joint is not { } joint)
        {
            var outcomes = section.Outcomes ?? throw TooMany();
            var composer = Composer(outcomes.SelectMany(o => o.Choices), context, isHint: false);
            return OfWordings([.. outcomes.Select(o => new Wording(o.Choices, [composer.Compose(o)]))], new Section(plan, composer, context, isJoined));
        }
        if (context.IsException) throw new ByHandException("C-03: an exception's message has sections that code joins");
        plan.Rules.Add("C-03");
        plan.Doubt("C-03: the text is cut where one section does not need the other");
        if (section.HasWideGap) plan.Doubt("C-14: a gap with more than two spaces places a text; put it at a column of its own");
        NewCode[] codes = [.. section.Sections.Select(s => OfSection(s, context, plan, isJoined: true))];
        return joint == Joint.Gap ? codes.Aggregate((left, right) => new JoinedCode("Gap", [left, right]))
            : new JoinedCode(joint switch { Joint.Sentence => "Sentences", Joint.Dot => "Parts", _ => "Lines" }, codes);
    }

    private TextComposer Composer(IEnumerable<Choice> choices, TextContext context, bool isHint) =>
        new(rules, commands, context.Area.Context, isHint, [.. choices.Select(c => c.Decision).OfType<CountDecision>().DistinctBy(d => d.Key).Select(d => d.Number)]);

    private NewCode OfWordings(IReadOnlyList<Wording> wordings, Section section)
    {
        if (section.Composer.Problem is { } problem) throw new ByHandException(problem);
        foreach (string doubt in section.Composer.Doubts) section.Plan.Doubt(doubt);
        section.Plan.Changes.AddRange(section.Composer.Changes.Select(c => c with { Before = section.Composer.Shown(c.Before), After = section.Composer.Shown(c.After) }));
        section.Plan.KeyWords.AddRange(section.Composer.Words.Select(w => w.Text));
        if (section.Context.Role == "hint") return Chosen(wordings, section);

        // Spaces at an end place the text; the code adds them.
        var spaces = wordings.Where(w => !w.IsEmpty).SelectMany(w => w.Steps).Select(t => (Before: t[..^t.TrimStart(' ').Length], After: t[t.TrimEnd(' ').Length..])).Distinct().ToArray();
        if (spaces is [("", "")]) return Chosen(wordings, section);
        if (spaces is not [var (before, after)] || section.IsJoined || section.Context.IsException || section.Context.IsDeferred)
            throw new ByHandException("C-03: a space at an end of the text places it, or joins it to another");
        section.Plan.Rules.Add("C-03");
        section.Plan.Doubt("C-03: a space at an end of the text places it, or joins it to another");
        return new SpacedCode(before, Chosen([.. wordings.Select(w => w with { Steps = [.. w.Steps.Select(s => s.Trim(' '))] })], section), after);
    }

    /// <summary>Makes the choices that stay in the code.</summary>
    private NewCode Chosen(IReadOnlyList<Wording> wordings, Section section)
    {
        if (wordings.All(w => w.Steps.SequenceEqual(wordings[0].Steps))) return OfOne(wordings[0], section);
        var decision = wordings.SelectMany(w => w.Choices).Select(c => c.Decision).FirstOrDefault(d => d is ConditionDecision or SwitchDecision);
        if (decision is null) return OfVariants(wordings, section);
        section.Plan.Rules.Add("C-04");
        section.Plan.Doubt("C-04: the text is written out for each case");
        if (decision is ConditionDecision condition) return new ChoiceCode(condition.Condition, For(0), For(1));
        var choice = (SwitchDecision)decision;
        return new SwitchCode(choice.Subject, [.. choice.Arms.Index().Select(a => (a.Item.Pattern, a.Item.Throw is null ? For(a.Index) : null, a.Item.Throw))]);

        NewCode For(int arm) => Chosen([.. wordings.Where(w => w.ChoiceOf(decision) is not { } made || made.Arm == arm).Select(w => w.Without(decision))], section);
    }

    /// <summary>The numbers and the enums that are left choose between the texts of a message.</summary>
    private NewCode OfVariants(IReadOnlyList<Wording> wordings, Section section)
    {
        var decisions = wordings.SelectMany(w => w.Choices).Select(c => c.Decision).DistinctBy(d => d.Key).ToArray();
        var (counts, members) = (decisions.OfType<CountDecision>().ToArray(), decisions.OfType<MemberDecision>().ToArray());
        if (counts.Length > 1) throw new ByHandException("C-06: the wording depends on two numbers; write a sentence for each");
        if (wordings.Any(w => w.IsEmpty)) return InCode(decisions[0]);
        if (members.Length > 1 || members is [var only] && !CanSelect(only)) return InCode(members[0]);
        var select = members is [var member] ? SelectorOf(member, wordings) : null;

        if (counts is not [var count])
        {
            section.Plan.Rules.Add("C-17");
            section.Plan.Doubt("C-04: the message has a text for each case of an enum");
            return Message([.. TextsOf(wordings, null)], section, null, select);
        }

        // A message that counts shows its number in both texts.
        var shown = wordings.Select(w => (Wording: w, Steps: w.Steps.Select(s => (IsShown: section.Composer.TryShowCount(count.Number, ref s), Text: s)).ToArray())).ToArray();
        bool isShown = shown.All(w => w.Steps.All(s => s.IsShown)), isHidden = !shown.Any(w => w.Steps.Any(s => s.IsShown));
        if (isShown && HaveSameValues([.. shown.Select(w => w.Wording with { Steps = [.. w.Steps.Select(s => s.Text)] })], section))
        {
            section.Plan.Rules.Add("C-05");
            if (select is not null) section.Plan.Doubt("C-04: the message has a text for each case of an enum");
            return Message([.. TextsOf([.. shown.Select(w => w.Wording with { Steps = [.. w.Steps.Select(s => s.Text)] })], count)], section, count.Number, select);
        }
        if (!isHidden || select is not null || !HaveSameValues(wordings, section)) return InCode(count);
        section.Plan.Rules.Add("C-06");
        section.Plan.Doubt("C-06: the text depends on a number that it does not show");
        var number = new PlaceholderDraft("enum", "howMany", $"{section.Context.ClassName("Count")}.OneOrMany({PlaceholderRules.NumberCode(count.Number)})", "") { EnumType = DisplayText.Runtime + ".OneOrMany", Members = s_oneOrMany, Namespace = DisplayText.Runtime };
        return Message([.. wordings.SelectMany(w => Texts(s_oneOrMany[w.ChoiceOf(count)!.Arm], null, w.Steps)).OrderBy(t => t.Member == "one" ? 0 : 1)], section, null, number);

        // One message cannot hold the choice.
        NewCode InCode(Decision decision)
        {
            section.Plan.Rules.Add("C-04");
            section.Plan.Doubt("C-04: the text is written out for each case");
            if (decision is CountDecision number)
                return new ChoiceCode($"{number.Number.BareCode} == 1", For(c => c.Arm == 0), For(c => c.Arm == 1));
            var enumeration = (MemberDecision)decision;
            string type = enumeration.Enum[(enumeration.Enum.LastIndexOf('.') + 1)..];
            var arms = wordings.Select(w => w.ChoiceOf(enumeration)?.Members ?? []).DistinctBy(m => string.Join(' ', m)).Where(m => m.Count > 0)
                .Select(m => (string.Join(" or ", m.Select(name => $"{type}.{name}")), (NewCode?)For(c => c.Members!.Contains(m[0])), (string?)null));
            return new SwitchCode(enumeration.Subject, [.. arms, .. enumeration.Throw is null ? [] : new[] { ("_", (NewCode?)null, (string?)enumeration.Throw) }]);

            NewCode For(Func<Choice, bool> holds) => Chosen([.. wordings.Where(w => w.ChoiceOf(decision) is not { } made || holds(made)).Select(w => w.Without(decision))], section);
        }

        bool CanSelect(MemberDecision decision) => decision.IsVisible && HaveSameValues(wordings, section)
            && wordings.Select(w => w.ChoiceOf(decision)).All(c => c is not null) && MembersIn(decision, wordings).Count * (counts.Length + 1) <= CatalogSchema.MostVariants;

        IEnumerable<TextDraft> TextsOf(IReadOnlyList<Wording> all, CountDecision? counted) => members is [var chosen]
            ? MembersIn(chosen, all).SelectMany(m => all.Where(w => w.ChoiceOf(chosen)!.Members!.Contains(m)).OrderBy(w => counted is null ? 0 : w.ChoiceOf(counted)!.Arm)
                .SelectMany(w => Texts(KeyOf(m), CategoryOf(w), w.Steps)))
            : all.OrderBy(w => counted is null ? 0 : w.ChoiceOf(counted)!.Arm).SelectMany(w => Texts(null, CategoryOf(w), w.Steps));

        string? CategoryOf(Wording wording) => counts is [var c] ? wording.ChoiceOf(c)!.Arm == 0 ? MessageDraft.One : MessageDraft.Other : null;
    }

    /// <summary>One text for every case.</summary>
    private NewCode OfOne(Wording wording, Section section)
    {
        if (wording.IsEmpty) return new NoCode();
        string text = wording.Steps[0];
        if (!text.Any(char.IsLetter))
        {
            if (section.IsJoined && section.Composer.DraftsIn(text).ToArray() is [{ AsText: { } value }] && text.Length == 1) return new ValueCode(value);
            if (section.IsJoined && !text.Any(c => EnglishRules.ValueOf(c) is not null)) return new ValueCode($"LocalizedText.Rendered({Generated.Literal(text)})");
        }
        if (section.Context.Role != "hint" && (Continues().IsMatch(text) || Unfinished().IsMatch(text)))
            throw new ByHandException("C-03: the text continues another one, or another one continues it");
        if (Markup().IsMatch(text)) section.Plan.Doubt("C-01: the text has markup; take the words out of it");
        if (Identifier().IsMatch(text) || !text.Any(char.IsWhiteSpace) && text.Any(char.IsLetter) && text.Any(c => EnglishRules.ValueOf(c) is not null))
            section.Plan.Doubt("C-01: the text has the form of an identifier; if it is one, mark it");
        else if (LowerCaseWord().IsMatch(text)) section.Plan.Doubt("C-01: one word in lower case may be a name in code; if it is one, mark it");
        else if (WordInCapitals().IsMatch(text)) section.Plan.Doubt("C-09: one word in capitals may be a name that is defined outside FileCat; if it is one, mark it");
        if (text.Length == 1 && EnglishRules.ValueOf(text[0]) is not null) section.Plan.Doubt("C-08: the text is the name of a key and nothing else");

        // A count with a word that agrees with it needs a text for each of a language's plural forms.
        var agreeing = wording.Steps.SelectMany(section.Composer.AgreeingCounts).Distinct().ToArray();
        if (agreeing.Length > 1) throw new ByHandException("C-06: the text has two counts with words that agree with them; write a sentence for each");
        if (agreeing is not [var count]) return Message([.. Texts(null, null, wording.Steps)], section, null, null);
        section.Plan.Rules.Add("C-06");
        section.Plan.Doubt("C-06: the code has one wording for every number");
        return Message([.. Texts(null, MessageDraft.One, wording.Steps), .. Texts(null, MessageDraft.Other, wording.Steps)], section, null, null, count);
    }

    private static IEnumerable<TextDraft> Texts(string? member, string? category, IReadOnlyList<string> steps) => steps.Select((text, i) => new TextDraft(member, category, i + 1, text));

    private static MessageCode Message(IReadOnlyList<TextDraft> texts, Section section, CodeValue? counted, PlaceholderDraft? select, int? count = null)
    {
        var (composer, context) = (section.Composer, section.Context);
        count ??= counted is null ? null : composer.PlaceholderOf(counted);
        var placeholders = composer.Named(texts.Select(t => t.Text), select, out var write);
        var written = texts.Select(t => t with { Text = write(t.Text) }).ToArray();
        bool hasMarker = CatalogSchema.AccessKeyRoles.Contains(context.Role) && written.Any(t => AccessKey().IsMatch(t.Text));
        if (hasMarker && context.Mnemonics is null) section.Plan.Doubt("§8.3: the text has an access key, and its group is not known");
        if (select is not null) section.Plan.Rules.Add("C-04");
        return new MessageCode(new MessageDraft
        {
            Area = context.Area,
            Role = context.Role == "dialogBody" && written.All(t => t.Text.EndsWith('?')) ? "question" : context.Role,
            IsRoleKnown = context.IsRoleKnown,
            Texts = written,
            Placeholders = placeholders,
            Plural = count is { } index ? composer.NameOf(index, placeholders) : null,
            Select = select is null ? null : placeholders[0].Name,
            IsDeferred = context.IsDeferred || section.IsJoined,
            MemberName = context.MemberName,
            Mnemonics = hasMarker ? context.Mnemonics : null,
        });
    }

    /// <summary>Every case shows the same values, or values that the code can read in every case.</summary>
    private static bool HaveSameValues(IReadOnlyList<Wording> wordings, Section section)
    {
        var values = wordings.Select(w => w.Steps.SelectMany(section.Composer.DraftsIn).Select(d => d.Code).OfType<string>().ToHashSet(StringComparer.Ordinal)).ToArray();
        return values.SelectMany(v => v).Distinct(StringComparer.Ordinal).All(code => values.All(v => v.Contains(code)) || code.All(c => char.IsLetterOrDigit(c) || c == '_'));
    }

    private static IReadOnlyList<string> MembersIn(MemberDecision decision, IReadOnlyList<Wording> wordings) =>
        [.. decision.Members.Where(m => wordings.Any(w => w.ChoiceOf(decision)?.Members?.Contains(m) == true))];

    private static PlaceholderDraft SelectorOf(MemberDecision decision, IReadOnlyList<Wording> wordings) =>
        new("enum", decision.Name ?? "kind", decision.Subject, "") { EnumType = decision.Enum, Members = [.. MembersIn(decision, wordings).Select(KeyOf)], Namespace = decision.Enum[..decision.Enum.LastIndexOf('.')] };

    /// <summary>An enum member as a catalog spells it.</summary>
    private static string KeyOf(string member) => char.ToLowerInvariant(member[0]) + member[1..];

    private static bool HasGap(Outcome outcome) => outcome.Parts.Any(p => p.Words is { } words && Gap().IsMatch(words));

    private static void AddRules(CodeValue text, TextPlan plan)
    {
        plan.Rules.Add(text.Node is LiteralExpressionSyntax ? "C-01" : "C-02");
        if (text.Node is not BinaryExpressionSyntax sum || TextShape.Operands(sum, text.Model).All(o => TextShape.Bare(o) is LiteralExpressionSyntax)) return;
        plan.Rules.Add("C-03");
        plan.Doubt("C-03: the pieces that code joins become one text");
    }

    private static ByHandException TooMany() => new("C-04: the text has more forms than a table could hold");

    [GeneratedRegex(@"\S  +\S")]
    private static partial Regex Gap();

    /// <summary>Punctuation at the start that belongs to a text before it.</summary>
    [GeneratedRegex(@"\A(?:[,;:.)\]”](?!\w)|[·—–-] |\((?![^()]*\)))")]
    private static partial Regex Continues();

    /// <summary>An end that waits for a text after it.</summary>
    [GeneratedRegex(@"(?:[,(\[“]| [·—–-]|\n)\z")]
    private static partial Regex Unfinished();

    /// <summary>One word in the spelling of code: "diskSpace.filter", "pageUp", "copy_name", "PageDown".</summary>
    [GeneratedRegex(@"\A(?=\S*\p{L})(?:(?=\S*(?:[._:/][\p{L}\p{N}]|\p{Lu}))[\p{Ll}\p{N}][\p{L}\p{N}._:/-]*|(?:\p{Lu}[\p{Ll}\p{N}]+){2,})\z")]
    private static partial Regex Identifier();

    /// <summary>A tag of HTML or XML.</summary>
    [GeneratedRegex(@"</?[A-Za-z][A-Za-z0-9]*(?:\s[^<>]*)?/?>")]
    private static partial Regex Markup();

    /// <summary>"files", but also "manifest", "win-x64", "utf16le".</summary>
    [GeneratedRegex(@"\A\p{Ll}[\p{Ll}\p{N}]*(?:-[\p{Ll}\p{N}]+)*\z")]
    private static partial Regex LowerCaseWord();

    /// <summary>"MSZIP", "ARM64", but also "OK" and "FILE".</summary>
    [GeneratedRegex(@"\A\p{Lu}[\p{Lu}\p{N}]+\z")]
    private static partial Regex WordInCapitals();

    [GeneratedRegex(@"(?<!_)(?:__)*_(?=[\p{L}\p{N}])")]
    private static partial Regex AccessKey();
}
