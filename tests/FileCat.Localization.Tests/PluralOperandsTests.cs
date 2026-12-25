using FileCat.Core.Localization;

namespace FileCat.Localization.Tests;

/// <summary>The operands of UTS #35, part 3, "Operands".</summary>
public sealed class PluralOperandsTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(11, 11)]
    [InlineData(21, 21)]
    [InlineData(1_000_000, 1_000_000)]
    [InlineData(-3, 3)]
    [InlineData(long.MinValue, 9_223_372_036_854_775_808)]
    public void Integer_operands(long value, ulong i)
    {
        var operands = PluralOperands.From(value);

        Assert.Equal((true, i, 0, 0, 0UL, 0UL), (operands.IsWhole, operands.I, operands.V, operands.W, operands.F, operands.T));
    }

    [Theory]
    [InlineData("1", 0, true, 1, 0, 0, 0)]
    [InlineData("1", 1, true, 1, 1, 0, 0)]
    [InlineData("1.5", 2, false, 1, 2, 50, 5)]
    [InlineData("0.5", 1, false, 0, 1, 5, 5)]
    [InlineData("1.03", 2, false, 1, 2, 3, 3)]
    [InlineData("1.230", 3, false, 1, 3, 230, 23)]
    [InlineData("-2.5", 1, false, 2, 1, 5, 5)]
    [InlineData("1.96", 1, true, 2, 1, 0, 0)] // shown as 2.0
    public void Fraction_operands_keep_trailing_zeros(string value, int visibleDigits, bool isWhole, ulong i, int v, ulong f, ulong t)
    {
        var operands = PluralOperands.From(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), visibleDigits);

        Assert.Equal((isWhole, i, v, f, t), (operands.IsWhole, operands.I, operands.V, operands.F, operands.T));
        Assert.Equal(t == 0 ? 0 : t.ToString(System.Globalization.CultureInfo.InvariantCulture).Length + (v - f.ToString(System.Globalization.CultureInfo.InvariantCulture).Length), operands.W);
    }

    [Fact]
    public void Exponent_is_always_zero()
    {
        Assert.Equal(0, PluralOperands.From(1_000_000).E);
        Assert.Equal(0, PluralOperands.From(1.5m, 1).E);
    }

    [Theory]
    [InlineData("79228162514264337593543950335", 0)]
    [InlineData("79228162514264337593543950335", 18)]
    [InlineData("0.0000000000000000000000000001", 28)]
    public void Largest_and_smallest_values_do_not_overflow(string value, int visibleDigits) =>
        Assert.InRange(PluralOperands.From(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), visibleDigits).V, 0, 18);
}
