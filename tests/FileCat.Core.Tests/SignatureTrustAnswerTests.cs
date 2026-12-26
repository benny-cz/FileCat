using FileCat.Core.Inspect;

namespace FileCat.Core.Tests;

public sealed class SignatureTrustAnswerTests
{
    private const string Identity = "0123456789ABCDEF:00112233445566778899AABBCCDDEEFF";

    [Fact]
    public void Format_writes_the_line_of_the_helper()
    {
        var id = UInt128.Parse("00112233445566778899AABBCCDDEEFF", System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture);
        var noCatalog = new SignatureTrustAnswer(false, unchecked((int)0x800B0100), null, 0x0123456789ABCDEF, id);
        var catalog = noCatalog with { Catalog = 0 };
        var notCabinet = noCatalog with { NotACabinet = true, Embedded = 0 };
        Assert.Equal($"v1;800B0100;none;{Identity}", SignatureTrustAnswer.Format(noCatalog));
        Assert.Equal($"v1;800B0100;00000000;{Identity}", SignatureTrustAnswer.Format(catalog));
        Assert.Equal($"v1;notcab;none;{Identity}", SignatureTrustAnswer.Format(notCabinet));
        foreach (var value in new[] { noCatalog, catalog, notCabinet })
        {
            string line = SignatureTrustAnswer.Format(value);
            Assert.True(line.Length <= 80);
            Assert.True(SignatureTrustAnswer.TryParse(line, out var parsed));
            Assert.Equal(value, parsed);
            Assert.Equal(line, SignatureTrustAnswer.Format(parsed));
        }
    }

    [Fact]
    public void TryParse_accepts_exactly_that_shape()
    {
        const string valid = "v1;800B0100;none;" + Identity;
        string[] invalid =
        [
            valid.Replace("v1;", "v2;", StringComparison.Ordinal),
            valid.Replace("800B0100", "800b0100", StringComparison.Ordinal),
            valid.Replace("800B0100", "800B010", StringComparison.Ordinal),
            valid.Replace("800B0100", "0800B0100", StringComparison.Ordinal),
            valid.Replace("0123456789ABCDEF", "0123456789ABCDE", StringComparison.Ordinal),
            valid.Replace("00112233445566778899AABBCCDDEEFF", "00112233445566778899AABBCCDDEEF", StringComparison.Ordinal),
            valid.Replace(";none;", ";none;;", StringComparison.Ordinal),
            // Each field missing in turn: the version, the embedded result, the catalog result, the identity, and either
            // half of the identity.
            valid["v1;".Length..],
            valid.Replace("v1;800B0100;", "v1;", StringComparison.Ordinal),
            valid.Replace(";none;", ";", StringComparison.Ordinal),
            "v1;800B0100;none;",
            valid.Replace("0123456789ABCDEF:", ":", StringComparison.Ordinal),
            valid.Replace(":00112233445566778899AABBCCDDEEFF", ":", StringComparison.Ordinal),
            valid + " ",
            valid + "\n",
            " " + valid,
            "\n" + valid,
            valid.Replace(";none;", "; none;", StringComparison.Ordinal),
            valid.Replace(";none;", ";none;\n", StringComparison.Ordinal),
            "v1;notcab;00000000;" + Identity,
            "",
            valid + new string('A', 81 - valid.Length),
        ];
        Assert.True(SignatureTrustAnswer.TryParse(valid, out _));
        Assert.True(SignatureTrustAnswer.TryParse("v1;notcab;none;" + Identity, out _));
        foreach (string line in invalid) Assert.False(SignatureTrustAnswer.TryParse(line, out _));
    }
}
