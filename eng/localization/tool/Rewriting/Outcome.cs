using Microsoft.CodeAnalysis;

namespace FileCat.Localization.Tool;

/// <summary>What code decides before a text is whole. Two decisions with one key are the same one.</summary>
internal abstract record Decision(string Key);

/// <summary>A number is 1 (arm 0) or not (arm 1).</summary>
internal sealed record CountDecision(CodeValue Number) : Decision("count:" + Number.BareCode);

/// <summary>A condition holds (arm 0) or not (arm 1).</summary>
internal sealed record ConditionDecision(string Condition) : Decision(Condition);

/// <param name="Throw">The <c>throw</c> expression of an arm that gives no text.</param>
internal sealed record SwitchArm(string Pattern, string? Throw);

/// <summary>A <c>switch</c> takes one of its arms.</summary>
internal sealed record SwitchDecision(string Subject, IReadOnlyList<SwitchArm> Arms) : Decision($"{Subject} switch {string.Join("; ", Arms.Select(a => a.Pattern))}");

/// <summary>An enum has one of some members. What is chosen is a set of members, not an arm.</summary>
/// <param name="Subject">The code that gives the enum's value.</param>
/// <param name="Enum">The enum's full name.</param>
/// <param name="Members">All its members, in the enum's order.</param>
internal sealed record MemberDecision(string Subject, string Enum, IReadOnlyList<string> Members) : Decision("member:" + Subject)
{
    /// <summary>The name of the value in the code; null when it has none that fits a placeholder.</summary>
    public string? Name { get; init; }

    /// <summary>The enum can be named in an accessor.</summary>
    public bool IsVisible { get; init; } = true;

    /// <summary>What the <c>switch</c> does for the members that it has no text for.</summary>
    public string? Throw { get; init; }
}

/// <summary>How a decision fell.</summary>
/// <param name="Members">For a <see cref="MemberDecision"/>, the members for which the text is this one.</param>
internal sealed record Choice(Decision Decision, int Arm, IReadOnlyList<string>? Members = null)
{
    /// <summary>Both ways at once; null when they exclude each other.</summary>
    public Choice? And(Choice other)
    {
        if (Members is null) return Arm == other.Arm ? this : null;
        string[] both = [.. Members.Where(other.Members!.Contains)];
        return both.Length == 0 ? null : this with { Members = both };
    }
}

/// <summary>Words of a text, or a value that stands in it.</summary>
internal readonly record struct OutcomePart(string? Words, CodeValue? Value, string? Format = null);

/// <summary>One way in which a text turns out: what was decided, and the words and values that this gives.</summary>
internal sealed record Outcome(IReadOnlyList<Choice> Choices, IReadOnlyList<OutcomePart> Parts)
{
    public static Outcome Of(string words) => new([], words.Length == 0 ? [] : [new OutcomePart(words, null)]);

    /// <summary>This text followed by the other; null when the two decide the same differently.</summary>
    public Outcome? Then(Outcome next)
    {
        var choices = new List<Choice>(Choices);
        foreach (var choice in next.Choices)
        {
            int known = choices.FindIndex(c => c.Decision.Key == choice.Decision.Key);
            if (known < 0) choices.Add(choice);
            else if (choices[known].And(choice) is { } both) choices[known] = both;
            else return null;
        }
        var parts = new List<OutcomePart>(Parts);
        foreach (var part in next.Parts)
            if (part.Words is not null && parts.Count > 0 && parts[^1].Words is { } before) parts[^1] = new OutcomePart(before + part.Words, null);
            else parts.Add(part);
        return new Outcome(choices, parts);
    }

    public Choice? ChoiceOf(Decision decision) => Choices.FirstOrDefault(c => c.Decision.Key == decision.Key);

    /// <summary>The same text without a decision, which the code or the message makes elsewhere.</summary>
    public Outcome Without(Decision decision) => this with { Choices = [.. Choices.Where(c => c.Decision.Key != decision.Key)] };
}
