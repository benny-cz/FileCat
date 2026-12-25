namespace FileCat.Core.Localization;

/// <summary>The plural categories of CLDR, in its order. The values are the codes of the language registry.</summary>
public enum PluralCategory { Zero, One, Two, Few, Many, Other }

/// <summary>
/// What a plural rule reads from a number: the operands of UTS #35. The localization tool compiles this file too, so it uses
/// nothing outside the base class library.
/// </summary>
internal readonly struct PluralOperands
{
    // The rules compare small numbers and last digits, so a number with more digits than this keeps only its last ones.
    private const int MostDigits = 18;
    private const ulong DigitsLimit = 1_000_000_000_000_000_000;

    private PluralOperands(ulong i, int v, int w, ulong f, ulong t) => (I, V, W, F, T) = (i, v, w, f, t);

    /// <summary>The digits before the decimal mark.</summary>
    public ulong I { get; }

    /// <summary>How many digits stand after the decimal mark.</summary>
    public int V { get; }

    /// <summary><see cref="V"/> without the zeros at the end.</summary>
    public int W { get; }

    /// <summary>The digits after the decimal mark, as a whole number.</summary>
    public ulong F { get; }

    /// <summary><see cref="F"/> without the zeros at the end.</summary>
    public ulong T { get; }

    /// <summary>The exponent of a compact form such as "1M", which FileCat never writes.</summary>
    public int E => 0;

    /// <summary>The number itself, without its sign, is a whole number (the operand n).</summary>
    public bool IsWhole => T == 0;

    public static PluralOperands From(long value) => new(value < 0 ? unchecked(0UL - (ulong)value) : (ulong)value, 0, 0, 0, 0);

    /// <param name="visibleFractionDigits">How many digits the number is shown with after the decimal mark, up to 18.</param>
    public static PluralOperands From(decimal value, int visibleFractionDigits)
    {
        int v = Math.Clamp(visibleFractionDigits, 0, MostDigits);
        value = Math.Abs(decimal.Round(value, v, MidpointRounding.AwayFromZero));
        decimal whole = decimal.Truncate(value);
        ulong f = (ulong)((value - whole) * Power(v)), t = f;
        int w = v;
        for (; w > 0 && t % 10 == 0; w--) t /= 10;
        ulong i = whole < DigitsLimit ? (ulong)whole : DigitsLimit + (ulong)(whole % DigitsLimit);
        return new PluralOperands(i, v, w, f, t);
    }

    private static decimal Power(int exponent)
    {
        decimal power = 1;
        for (; exponent > 0; exponent--) power *= 10;
        return power;
    }
}

/// <summary>The operand codes of the language registry. <c>c</c>, a synonym of <c>e</c>, has its code.</summary>
internal enum PluralOperand : byte { N, I, V, W, F, T, E }

/// <summary>One comparison of a rule, for example "i % 100 != 12..14".</summary>
/// <param name="Modulus">What the operand is divided by before its remainder is compared; 0 for none.</param>
/// <param name="Ranges">The numbers it is compared with; a single one has equal ends.</param>
internal sealed record PluralRelation(PluralOperand Operand, uint Modulus, bool IsNegated, (uint Low, uint High)[] Ranges)
{
    public bool Holds(in PluralOperands number)
    {
        ulong value = Operand switch
        {
            PluralOperand.V => (ulong)number.V,
            PluralOperand.W => (ulong)number.W,
            PluralOperand.F => number.F,
            PluralOperand.T => number.T,
            PluralOperand.E => (ulong)number.E,
            _ => number.I,
        };
        if (Modulus != 0) value %= Modulus;
        bool isListed = false;
        // A number with a fraction equals no whole number, and neither does its remainder.
        if (Operand != PluralOperand.N || number.IsWhole)
            foreach (var (low, high) in Ranges)
                isListed |= low <= value && value <= high;
        return isListed != IsNegated;
    }
}

/// <summary>When a number belongs to a category: every relation of one of the alternatives holds.</summary>
internal sealed record PluralCondition(PluralCategory Category, PluralRelation[][] Alternatives)
{
    public bool Holds(in PluralOperands number)
    {
        foreach (var relations in Alternatives)
        {
            bool holds = true;
            foreach (var relation in relations) holds = holds && relation.Holds(number);
            if (holds) return true;
        }
        return false;
    }
}

/// <summary>A language's cardinal rule. A number that meets no condition belongs to <see cref="PluralCategory.Other"/>.</summary>
internal sealed class PluralRule(IReadOnlyList<PluralCondition> conditions)
{
    /// <summary>"one": i = 1 and v = 0. It serves when the language registry cannot be read.</summary>
    public static PluralRule English { get; } = new(
        [new(PluralCategory.One, [[new(PluralOperand.I, 0, false, [(1, 1)]), new(PluralOperand.V, 0, false, [(0, 0)])]])]);

    /// <summary>In CLDR's order.</summary>
    public IReadOnlyList<PluralCondition> Conditions { get; } = conditions;

    public PluralCategory Select(PluralOperands number)
    {
        foreach (var condition in Conditions)
            if (condition.Holds(number)) return condition.Category;
        return PluralCategory.Other;
    }
}
