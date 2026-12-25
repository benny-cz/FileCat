using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using PDFtoImage.Exceptions;
using SkiaSharp;

namespace FileCat.App.Tests;

/// <summary>
/// The picture worker knows no language: its reply names the reason why it shows no picture with a code, and the window that
/// asked puts the code into words (<c>CONVERSION_RULES.md</c> §5.1, T-59).
/// </summary>
public sealed class PictureWorkerReasonTests
{
    private const string Pseudo = "qps-ploc";
    private const string General = "it could not be decoded.";

    /// <summary>A reply line for every code, and what the window says for it in English.</summary>
    private static readonly (string Line, string English)[] Reasons =
    [
        ("too-large:64", "it is larger than 64 MiB, which is more than FileCat shows."),
        ("no-pdf-header", "it has no PDF header."),
        ("page-unavailable", "the requested PDF page is unavailable."),
        ("page-size", "the PDF page declares an invalid size."),
        ("rights", "The picture worker could not verify that it gave up elevated user and group rights."),
        ("unsupported-kind", "FileCat does not show this kind of picture."),
        ("damaged", "it is damaged or not a picture."),
        ("no-size", "it declares no size."),
        ("too-many-pixels:20000x10001", "at 20,000 × 10,001 pixels it is larger than FileCat shows (100 megapixels)."),
        ("undecodable:InvalidScale", "it could not be decoded (InvalidScale)."),
        ("failed", General),
    ];

    /// <summary>The failure that the window makes of a reply line, through the bytes that the worker writes.</summary>
    private static InvalidDataException Failure(string line)
    {
        using var reply = new MemoryStream();
        PictureWorker.Fail(reply, line);
        reply.Position = 0;
        return Assert.Throws<InvalidDataException>(() => PictureDecoder.Read(reply, 100));
    }

    private static LocalizedText Shown(string line) => ErrorText.ForPeople(Failure(line));

    private static string CodeOf(string line) => line.Split(':')[0];

    [Fact]
    public void Every_reason_code_has_a_message()
    {
        string[] codes = [.. typeof(PictureRefusal).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string)).Select(field => (string)field.GetRawConstantValue()!)];
        // The argument of "decoder" is the message of another program: it is shown as it is (the next test).
        Assert.Equal(codes.Where(code => code != PictureRefusal.Decoder).Order(StringComparer.Ordinal),
            Reasons.Select(reason => CodeOf(reason.Line)).Order(StringComparer.Ordinal));

        using var language = Loc.UseForTest(Pseudo);
        foreach (var (line, english) in Reasons)
        {
            var shown = Shown(line);
            Assert.Equal(english, shown.ToEnglish());
            Assert.Matches(@"^\[.+\]$", shown.ToString());
        }
    }

    [Fact]
    public void Code_with_an_argument_round_trips()
    {
        Assert.Equal("too-large:256", PictureRefusal.Line(PictureRefusal.TooLarge, "256"));
        Assert.Equal("it is larger than 256 MiB, which is more than FileCat shows.", Shown("too-large:256").ToEnglish());
        Assert.Equal("at 12,345 × 98,765 pixels it is larger than FileCat shows (100 megapixels).",
            Shown(PictureRefusal.Line(PictureRefusal.TooManyPixels, "12345x98765")).ToEnglish());
        Assert.Equal("it could not be decoded (ErrorInInput).", Shown(PictureRefusal.Line(PictureRefusal.Undecodable, "ErrorInInput")).ToEnglish());

        // The decoder's own words come back as they were, with a colon in them too.
        const string Words = "Cannot read “naïve.png”: bad marker 0xFF";
        Assert.Equal(Words, Failure(PictureRefusal.Line(new IOException(Words))).Message);

        // A line break in them becomes a space, and words that are too long are cut between two characters.
        string line = PictureRefusal.Line(new IOException("first\r\nsecond" + (char)0x2028 + "third " + string.Concat(Enumerable.Repeat("é🐈", 200))));
        Assert.StartsWith("decoder:first  second third é🐈", line, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(line), PictureRefusal.MaxBytes - 3, PictureRefusal.MaxBytes);
        Assert.DoesNotContain((char)0xFFFD, line);
        Assert.Equal(line["decoder:".Length..], Failure(line).Message);
    }

    [Fact]
    public void Unknown_code_gives_the_general_message()
    {
        using var language = Loc.UseForTest(Pseudo);
        foreach (string line in new[]
                 {
                     "", "sideways", "sideways:64", "too-large", "too-large:", "too-large:many", "too-large:-1", "too-large:99999999999999999999",
                     "too-many-pixels", "too-many-pixels:20000", "too-many-pixels:20000x", "too-many-pixels:1x2x3", "undecodable", "undecodable:",
                     "decoder", "decoder:", "decoder: ", "failed:64",
                 })
            Assert.Equal((line, General), (line, Shown(line).ToEnglish()));
    }

    /// <summary>What the worker writes for content that it does not decode, read back from the bytes of its reply.</summary>
    private static string ReplyLine(Action<Stream> decode)
    {
        using var reply = new MemoryStream();
        // The same failures as the worker's own entry point answers.
        var failure = Assert.ThrowsAny<Exception>(() => decode(reply));
        Assert.True(failure is PictureRefusedException or InvalidDataException or IOException or ArgumentException or OutOfMemoryException or PdfException, failure.ToString());
        reply.SetLength(0);
        PictureWorker.Fail(reply, PictureRefusal.Line(failure));

        byte[] bytes = reply.ToArray();
        Assert.True(bytes.AsSpan().StartsWith(PictureWorker.FailureMagic));
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
        Assert.Equal(bytes.Length - 8, length);
        Assert.InRange(length, 1, PictureRefusal.MaxBytes);
        return Encoding.UTF8.GetString(bytes, 8, length);
    }

    /// <summary>Hostile and damaged content, with the code that the worker answers.</summary>
    private static IEnumerable<(string Code, string Line)> RefusedDecodes()
    {
        var noise = new byte[5000];
        new Random(1).NextBytes(noise);
        yield return ("unsupported-kind", Picture(noise));
        yield return ("unsupported-kind", Picture([]));

        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 95);
        byte[] png = encoded.ToArray();
        yield return ("damaged", Picture(png[..12]));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 20_000);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 20_000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32.HashToUInt32(png.AsSpan(12, 17)));
        yield return ("too-many-pixels", Picture(png));

        yield return ("no-pdf-header", Pdf(noise, 0));
        yield return ("decoder", Pdf("%PDF-1.4\nbroken"u8.ToArray(), 0));
        yield return ("decoder", Pdf(Viewer("owned-encrypted.pdf"), 0));
        yield return ("page-unavailable", Pdf(Viewer("owned-one-page.pdf"), 1));
        yield return ("page-unavailable", Pdf(Viewer("owned-one-page.pdf"), -1));

        static string Picture(byte[] bytes) => ReplyLine(reply => PictureWorker.Decode(bytes, 100, reply));
        static string Pdf(byte[] bytes, int page) => ReplyLine(reply => PictureWorker.DecodePdf(new ArraySegment<byte>(bytes), 100, page, reply));
        static byte[] Viewer(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Viewer", name));
    }

    [Fact]
    public void Reply_line_is_a_code_of_the_grammar()
    {
        var grammar = new Regex(@"^(too-large:\d+|no-pdf-header|page-unavailable|page-size|rights|unsupported-kind|damaged|no-size|" +
            @"too-many-pixels:\d+x\d+|undecodable:[A-Za-z]+|decoder:.+|failed)$", RegexOptions.CultureInvariant);
        foreach (var (code, line) in RefusedDecodes())
        {
            Assert.Matches(grammar, line);
            Assert.Equal((line, code), (line, CodeOf(line)));
        }
        Assert.All(Reasons, reason => Assert.Matches(grammar, reason.Line));
    }

    [Fact]
    public void Worker_writes_no_catalog_text()
    {
        string[] english = [.. RefusedDecodes().Select(reply => reply.Line)];
        using var language = Loc.UseForTest(Pseudo);
        string[] lines = [.. RefusedDecodes().Select(reply => reply.Line)];
        Assert.Equal(english, lines);
        Assert.All(lines, line => Assert.DoesNotContain('[', line));
    }
}
