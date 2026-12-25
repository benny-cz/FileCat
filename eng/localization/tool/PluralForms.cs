using System.Collections.Concurrent;
using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>
/// The <c>Plural-Forms</c> value of a language's translation files: how many texts a plural message has, and which of them a
/// number takes. Its expression has the part of C that <c>CATALOG_FORMAT.md</c> §7.3 names.
/// </summary>
internal sealed class PluralForms
{
    // It holds every last digit that a rule looks at, and the million that several languages count as "many".
    private const int LastProved = 1_000_100;

    // The proof takes a noticeable time, and several languages share a rule and an expression.
    private static readonly ConcurrentDictionary<(string Value, string Rules), string?> Proved = new();

    private readonly Func<long, long> _index;

    private PluralForms(int count, Func<long, long> index) => (Count, _index) = (count, index);

    public int Count { get; }

    /// <summary>The position of a number's text.</summary>
    public long Index(long number) => _index(number);

    /// <summary>What is wrong with a value for a language with these rules, or null when the two agree on every number up to 1,000,100.</summary>
    public static string? Problem(string value, IReadOnlyList<CldrRule> rules) =>
        Proved.GetOrAdd((value, string.Join('\n', rules.Select(r => $"{r.Category} {r.Condition}"))), _ => Prove(value, rules));

    /// <exception cref="FormatException">The value is not <c>nplurals=…; plural=…;</c>, or the expression holds something else.</exception>
    public static PluralForms Parse(string value)
    {
        var parser = new Parser(value);
        parser.Expect("nplurals");
        parser.Expect("=");
        long count = parser.Number() ?? throw parser.Unexpected("a number");
        parser.Expect(";");
        parser.Expect("plural");
        parser.Expect("=");
        var index = parser.Choice();
        parser.Expect(";");
        parser.ExpectEnd();
        return new PluralForms(checked((int)count), index);
    }

    private static string? Prove(string value, IReadOnlyList<CldrRule> rules)
    {
        PluralForms forms;
        try
        {
            forms = Parse(value);
        }
        catch (FormatException problem)
        {
            return problem.Message;
        }
        var categories = CldrPlurals.WithIntegers(rules).Select(r => r.Code).ToList();
        if (forms.Count != categories.Count) return Invariant($"it has {forms.Count} forms, but the language has {categories.Count} plural categories");
        var rule = CldrPlurals.Compile(rules);
        for (int number = 0; number <= LastProved; number++)
        {
            int expected = categories.IndexOf(rule.Select(PluralOperands.From(number)));
            if (forms.Index(number) is var index && index != expected)
                return Invariant($"it gives {number} the form {index}, but the language's rule gives it the form {expected}");
        }
        return null;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>A parser of the expression, one method per level of precedence. It makes a function of each part.</summary>
    private sealed class Parser(string text)
    {
        private int _at;

        public Func<long, long> Choice()
        {
            var condition = Either();
            if (!Takes("?")) return condition;
            var yes = Choice();
            Expect(":");
            var no = Choice();
            return n => condition(n) != 0 ? yes(n) : no(n);
        }

        public long? Number()
        {
            SkipSpaces();
            int start = _at;
            while (_at < text.Length && char.IsAsciiDigit(text[_at])) _at++;
            return _at > start && long.TryParse(text.AsSpan(start, _at - start), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : null;
        }

        public void Expect(string token)
        {
            if (!Takes(token)) throw Unexpected($"“{token}”");
        }

        public void ExpectEnd()
        {
            SkipSpaces();
            if (_at < text.Length) throw Unexpected("the end");
        }

        public FormatException Unexpected(string expected) =>
            new(Invariant($"{expected} is expected at character {_at + 1} of {Findings.Quote(text)}"));

        private Func<long, long> Either()
        {
            var left = Both();
            while (Takes("||")) left = Join(left, Both(), static (a, b, n) => a(n) != 0 || b(n) != 0);
            return left;
        }

        private Func<long, long> Both()
        {
            var left = Equality();
            while (Takes("&&")) left = Join(left, Equality(), static (a, b, n) => a(n) != 0 && b(n) != 0);
            return left;
        }

        private Func<long, long> Equality()
        {
            var left = Order();
            while (true)
            {
                if (Takes("==")) left = Join(left, Order(), static (a, b, n) => a(n) == b(n));
                else if (Takes("!=")) left = Join(left, Order(), static (a, b, n) => a(n) != b(n));
                else return left;
            }
        }

        private Func<long, long> Order()
        {
            var left = Remainder();
            while (true)
            {
                if (Takes("<=")) left = Join(left, Remainder(), static (a, b, n) => a(n) <= b(n));
                else if (Takes(">=")) left = Join(left, Remainder(), static (a, b, n) => a(n) >= b(n));
                else if (Takes("<")) left = Join(left, Remainder(), static (a, b, n) => a(n) < b(n));
                else if (Takes(">")) left = Join(left, Remainder(), static (a, b, n) => a(n) > b(n));
                else return left;
            }
        }

        // The divisor is a number of the expression, never 0, so that no number can make the evaluation fail.
        private Func<long, long> Remainder()
        {
            var left = Operand();
            while (Takes("%"))
            {
                var dividend = left;
                long divisor = Number() is > 0 and var number ? number : throw Unexpected("a number above 0");
                left = n => dividend(n) % divisor;
            }
            return left;
        }

        private Func<long, long> Operand()
        {
            if (Takes("!"))
            {
                var operand = Operand();
                return n => operand(n) == 0 ? 1 : 0;
            }
            if (Takes("("))
            {
                var inner = Choice();
                Expect(")");
                return inner;
            }
            if (Takes("n")) return static n => n;
            return Number() is { } number ? _ => number : throw Unexpected("“n”, a number or “(”");
        }

        private static Func<long, long> Join(Func<long, long> left, Func<long, long> right, Func<Func<long, long>, Func<long, long>, long, bool> holds) =>
            n => holds(left, right, n) ? 1 : 0;

        private bool Takes(string token)
        {
            SkipSpaces();
            if (string.CompareOrdinal(text, _at, token, 0, token.Length) != 0) return false;
            _at += token.Length;
            return true;
        }

        private void SkipSpaces()
        {
            while (_at < text.Length && text[_at] == ' ') _at++;
        }
    }
}
