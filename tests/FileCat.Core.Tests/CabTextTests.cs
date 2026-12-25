using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabConstantsTests
{
    [Fact]
    public void Constants_have_the_planned_values()
    {
        Assert.Equal((36, 0x7fff_ffff, 0x7fff_8000, 65535, 1024, 255, 32768),
            (CabFormat.HeaderBytes, CabFormat.MaxCabinetBytes, CabFormat.MaxFolderBytes, CabFormat.MaxFiles,
                CabFormat.MaxWritableFolders, CabFormat.MaxNameBytes, CabFormat.FrameBytes));
        Assert.Equal((32768, 32780, 38912, 43008, 65535), (CabFormat.MaxStoredBlock, CabFormat.MaxMszipBlock,
            CabFormat.MaxLzxBlock, CabFormat.MaxQuantumBlock, CabFormat.MaxReadBlock));
        Assert.Equal((60000, 255, 255, 65524, 1024, 4 << 20, 80), (CabFormat.MaxHeaderReserve, CabFormat.MaxFolderReserve,
            CabFormat.MaxDataReserve, CabFormat.ReadBufferBytes, CabHeader.CancelEveryEntries, CabSignatureLocator.MaxBytes, CabTexts.MaxNameChars));
        Assert.Equal((98306, 64, 4096), (CabMszipDecoder.ScratchBytes, CabLzxDecoder.MaxHeadersPerFrame, CabRules.CancelEveryRecords));
        Assert.Equal(32775, CabMszipEncoder.MaxBlock);
    }
}

public sealed partial class CabTextTests
{
    private const string HeaderDetail = "a neighbouring cabinet's name in its header has no end";

    [Fact]
    public void Every_text_of_CabTexts_equals_UI_TEXT()
    {
        string path = Path.Combine(CabUiText.RepositoryRoot, "src", "FileCat.Core", "Archives", "Cab", "CabTexts.cs");
        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(path))
        {
            var member = Regex.Match(line, @"\bLocalizedText (\w+)\b.*// (" + CabUiText.IdPattern + ")$");
            if (member.Success) Assert.True(members.TryAdd(member.Groups[2].Value, member.Groups[1].Value), line);
        }
        for (int i = 1; i <= 20; i++) Assert.Contains(FormattableString.Invariant($"CAB-RO-{i:D2}"), members.Keys);
        foreach (string id in new[] { "CAB-RO-NEXT", "CAB-E-ISCAB", "CAB-E-NOTCAB", "CAB-E-VERSION" }) Assert.Contains(id, members.Keys);

        var withValues = TextsWithValues().ToArray();
        foreach (var (id, shown, written) in withValues)
        {
            Assert.Contains(id, members.Keys);
            Assert.Equal(written, shown.ToString());
        }
        // Every other text is whole by itself.
        foreach (var (id, name) in members.Where(member => !withValues.Any(text => text.Id == member.Key)))
        {
            var property = typeof(CabTexts).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.True(property is not null, $"{name} takes values; add {id} to {nameof(TextsWithValues)}.");
            Assert.Equal(CabUiText.Text(id), property.GetValue(null)!.ToString());
        }
    }

    /// <summary>The texts of <see cref="CabTexts"/> that take values, each beside what UI_TEXT.md has under its ID with the same values.</summary>
    private static IEnumerable<(string Id, LocalizedText Shown, string Written)> TextsWithValues()
    {
        const string Name = "one.cab", Other = "folder/two.txt", Detail = "a detail";
        var detail = LocalizedText.Rendered(Detail);
        yield return Row("CAB-OP-01", CabTexts.TooManyFiles(70_000), ("count", 70_000));
        yield return Row("CAB-OP-02", CabTexts.NameTooLong(Other, 1_256), ("name", Other), ("count", 1_256));
        yield return Row("CAB-OP-03", CabTexts.FileTooLarge(Other), ("name", Other));
        yield return Row("CAB-OP-04", CabTexts.WorstCaseTooLarge(3 << 10), ("size", "3 KB"));
        yield return Row("CAB-OP-10a", CabTexts.PackingTooSlow(3 << 10), ("size", "3 KB"));
        yield return Row("CAB-OP-10b", CabTexts.ChangeTooSlow(3 << 10), ("size", "3 KB"));
        yield return Row("CAB-OP-11", CabTexts.FolderTooLarge(Other), ("name", Other));

        yield return Row("CAB-E-NOTCAB", CabTexts.NotCabinet(LocalizedText.Rendered(HeaderDetail)), ("detail", HeaderDetail));
        yield return Row("CAB-E-VERSION", CabTexts.BadVersion(255, 42), ("major", 255), ("minor", 42));
        yield return Row("CAB-E-DATA", CabTexts.DataError(1234, 65), ("block", 1234), ("folder", 65));
        yield return Row("CAB-E-BLOCK", CabTexts.BlockError(1234, 65), ("block", 1234), ("folder", 65));
        yield return Row("CAB-E-METHOD", CabTexts.UnsupportedMethod(CabTexts.Method(15)), ("method", "unknown method 15"));
        yield return Row("CAB-H-01", CabTexts.NoCabinetInside(Name), ("name", Name));

        yield return Row("CAB-N-01", CabTexts.CompleteSet(3), ("count", 3));
        yield return Row("CAB-N-02", CabTexts.IncompleteSet(detail, 3), ("reason", Detail), ("count", 3));
        yield return Row("CAB-N-02", CabTexts.IncompleteSet(detail, 1), ("reason", Detail), ("count", 1));
        yield return Row("CAB-N-07", CabTexts.FileTableWarning(detail), ("detail", Detail));
        yield return Row("CAB-N-08", CabTexts.LaterCabinet(Name), ("name", Name));
        yield return Row("CAB-N-10", CabTexts.MoreNotes(2_000), ("count", 2_000));
        yield return Row("CAB-N-10", CabTexts.MoreNotes(1), ("count", 1));
        yield return Row("CAB-D-10", CabTexts.MemberDetails(CabTexts.Method(1), 2, 3, CabTexts.Attributes(0x21)),
            ("method", "MSZIP"), ("n", 2), ("count", 3), ("attributes", "read-only, archive"));
        yield return Row("CAB-D-10x", CabTexts.InvalidFolderDetails(CabTexts.Attributes(0x60)), ("attributes", "archive, run after extraction"));
        yield return Row("CAB-D-21", CabTexts.SetFormat(2), ("count", 2));
        yield return Row("CAB-D-21", CabTexts.SetFormat(1), ("count", 1));

        yield return Row("CAB-T-02", CabTexts.TestWithoutChecksum(Name, 2), ("archive", Name), ("count", 2));
        yield return Row("CAB-T-02", CabTexts.TestWithoutChecksum(Name, 1), ("archive", Name), ("count", 1));
        yield return Row("CAB-T-04", CabTexts.TestTableDamage(Name, detail), ("archive", Name), ("detail", Detail));
        yield return Row("CAB-T-05", CabTexts.TestUnsupported(Other, CabTexts.Method(1)), ("name", Other), ("method", "MSZIP"));
        yield return Row("CAB-T-06", CabTexts.TestOversize(Name, 2), ("archive", Name), ("count", 2));
        yield return Row("CAB-T-06", CabTexts.TestOversize(Name, 1), ("archive", Name), ("count", 1));
        yield return Row("CAB-T-07", CabTexts.TestIncomplete(Name, detail, 1_000), ("archive", Name), ("reason", Detail), ("count", 1_000));
        yield return Row("CAB-T-08", CabTexts.TestEmpty(Name), ("archive", Name));
        yield return Row("CAB-T-09", CabTexts.TestOmitted(2), ("count", 2));
        yield return Row("CAB-T-09", CabTexts.TestOmitted(1), ("count", 1));
        yield return Row("CAB-T-11", CabTexts.TestRefusal(CabTexts.TrailingData), ("text", CabUiText.Text("CAB-RO-04")));
        yield return Row("CAB-T-13", CabTexts.TestSigned(Name), ("archive", Name));
        yield return Row("CAB-T-15", CabTexts.TestFolderDamage(Name, 2, detail), ("archive", Name), ("folder", 2), ("detail", Detail));
        // Two numbers: the first sentence follows the total, the second the number of files that passed.
        foreach (var (passed, total) in new[] { (3_000, 5_000), (1, 5), (1, 1) })
            yield return ("CAB-T-01", CabTexts.TestPassed(Name, passed, total), CabUiText.Fill("CAB-T-01",
                [new("archive", Name), new("passed", passed), new("total", total)], count: total, choice: passed == 1 ? "one" : "many"));

        static (string, LocalizedText, string) Row(string id, LocalizedText shown, params (string Key, object Value)[] values) =>
            (id, shown, CabUiText.Fill(id, values.Select(value => new KeyValuePair<string, object>(value.Key, value.Value)),
                values.FirstOrDefault(value => value.Key == "count").Value is int count ? count : null));
    }

    [Fact]
    public void Texts_fit_their_maximum()
    {
        var lengths = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["name"] = 80, ["archive"] = 80, ["count"] = 13, ["n"] = 13, ["m"] = 13, ["k"] = 13,
            ["passed"] = 13, ["affected"] = 13, ["total"] = 13, ["block"] = 13, ["folder"] = 13,
            ["files"] = 13 + " original files".Length, ["folders"] = 13 + " folders".Length, ["size"] = 12, ["major"] = 3, ["minor"] = 3,
            ["hexadecimal"] = 10, ["code"] = 10, ["method"] = 59, ["attributes"] = 56, ["bytes"] = 191, ["type"] = 80,
            ["language"] = 64, ["offset"] = 19, ["text"] = CabUiText.Text("CAB-RO-14").Length,
        };
        // Each text's {reason} at its longest alternative as UI_TEXT.md lists it, a name in it at 80 characters (CABE E-07).
        string name = new('x', 80);
        string[] setReasons =
        [
            $"“{name}” was not found", $"more than one file matches “{name}”",
            "the directory of the named cabinet could not be checked", $"“{name}” could not be opened as a regular file",
            $"“{name}” is not the cabinet the set expects", "the set names a neighbouring cabinet in a way FileCat does not follow",
            "the cabinets it names as earlier parts do not lead back to it", "the set has more than 1,024 cabinets",
            "the set has more entries than FileCat lists",
        ];
        string[] checkReasons =
        [
            "Windows did not answer in time.", "the file changed during the check, or another program was writing it.",
            "FileCat's helper for this check is not available.", "Windows does not treat this file as a cabinet.",
        ];
        var reasons = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["CAB-S-08"] = [CabUiText.Text("CAB-S-08a"), CabUiText.Text("CAB-S-08c"), CabUiText.Text("CAB-S-08d")],
            ["CAB-S-31"] = [.. checkReasons, "Windows might add a root certificate to this computer to check it.",
                "a certificate of the signature is distrusted on this computer."],
            ["CAB-S-37"] = [.. checkReasons, "Windows might add a root certificate to this computer to check it.",
                "a certificate of its signature is distrusted on this computer."],
            ["CAB-S-22"] =
            [
                "the cabinet is part of a set", "the header reserves other space as well",
                "the signature uses a hash FileCat does not compute", "the cabinet is larger than 128 MiB",
            ],
            ["CAB-N-02"] = setReasons,
            ["CAB-T-07"] = setReasons,
            ["CAB-H-06"] =
            [
                "the directory of the named cabinet could not be checked", "it was not found", "more than one file matches its name",
                "it could not be opened as a regular file", "it is not a cabinet", "its name is not one FileCat follows",
            ],
        };
        foreach (var (id, sentences, maximum) in CabUiText.WithMaximums)
        {
            // Each sentence in its longest form, and a space between two of them.
            int length = sentences.Sum(forms => forms.Max(form => WithLongestValues(id, form).Length)) + sentences.Count - 1;
            Assert.True(length <= maximum, $"{id} uses {length} units and allows {maximum}.");
        }
        Assert.InRange(CabTexts.NotCabinet(LocalizedText.Rendered(HeaderDetail)).ToString().Length, 1, 92);
        Assert.InRange(CabTexts.BadVersion(255, 255).ToString().Length, 1, 81);

        string WithLongestValues(string id, string form) => Regex.Replace(form, @"\{(\w+)\}", match => match.Groups[1].Value switch
        {
            "detail" => id switch
            {
                "CAB-E-NOTCAB" => HeaderDetail,
                "CAB-N-07" or "CAB-D-14" or "CAB-T-04" => "a file name is longer than 255 bytes",
                "CAB-T-03" or "CAB-T-15" => CabUiText.Fill("CAB-E-METHOD", new Dictionary<string, object> { ["method"] = new string('x', 59) })
                    + " " + CabUiText.Text("CAB-E-RESERVE"),
                _ => throw new KeyNotFoundException($"What is the longest detail of {id}?"),
            },
            "reason" => reasons[id].MaxBy(text => text.Length)!,
            var name => new string('x', lengths[name]),
        });
    }

    [Fact]
    public void ShortName_keeps_39_and_40_units_and_never_splits_a_surrogate_pair()
    {
        string left = new('a', 39), right = new('b', 40);
        Assert.Equal(left + "x" + right, CabTexts.ShortName(left + "x" + right));
        Assert.Equal(left + "…" + right, CabTexts.ShortName(left + "xx" + right));
        Assert.Equal(left[..38] + "…" + right, CabTexts.ShortName(left[..38] + "😀" + new string('x', 10) + right));
        Assert.Equal(left + "…" + right[1..], CabTexts.ShortName(left + new string('x', 10) + "😀" + right[1..]));
        Assert.Equal(left[..38] + "…" + right, CabTexts.ShortName(left[..38] + "\u202e" + right));
        Assert.Equal(left + "…" + right[5..], CabTexts.ShortName(left + new string('x', 10) + "\u2028" + right[5..]));
        Assert.Equal(@"a\u0001b\uD83Dc", CabTexts.ShortName("a\u0001b\ud83dc"));
        Assert.Equal("👩‍💻ب‌ت", CabTexts.ShortName("👩‍💻ب‌ت"));
    }

    [Fact]
    public void Sizes_use_the_application_s_wording_in_the_regional_format()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            long[] sizes = [0, 1, 1023, 1024, 1536, 999999, 1000000, 1048576, 13002342, 2147483647];
            Assert.Equal(["0 bytes", "1 byte", "1.023 bytes", "1 KB", "1,5 KB", "976,6 KB", "977 KB", "1,0 MB", "12,4 MB", "2,0 GB"],
                sizes.Select(size => Fmt.Size(size, SizeStyle.Unit)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void The_method_form_covers_every_value_of_typeCompress()
    {
        (ushort Value, string Text)[] examples = [(0, "stored"), (1, "MSZIP"), (0x0f03, "LZX 32 KiB"),
            (0x1403, "LZX 1 MiB"), (0x1503, "LZX 2 MiB"), (0x0e03, "LZX, window exponent 14"),
            (0x0a72, "Quantum, level 7, memory 1 KiB"), (0x1572, "Quantum, level 7, memory 2 MiB"),
            (0x0972, "Quantum, level 7, memory exponent 9"), (0x4001, "MSZIP, reserved bits 0x4000"),
            (0x8f03, "LZX 32 KiB, reserved bits 0x8000"), (15, "unknown method 15")];
        foreach (var example in examples) Assert.Equal(example.Text, CabTexts.Method(example.Value));
        for (int type = 0; type <= ushort.MaxValue; type++)
            Assert.InRange(CabTexts.Method((ushort)type).ToString().Length, 1, 59);
    }

    [Fact]
    public void No_source_line_cites_a_text_ID_that_UI_TEXT_does_not_assign()
    {
        var src = Path.Combine(CabUiText.RepositoryRoot, "src");
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            foreach (string line in File.ReadLines(file))
            {
                int marker = line.IndexOf("//", StringComparison.Ordinal);
                if (marker < 0) continue;
                foreach (Match match in Regex.Matches(line[marker..], @"(?<![-\w])" + CabUiText.IdPattern + @"\b"))
                    Assert.True(CabUiText.IsAssigned(match.Value), $"{file}: {match.Value}");
            }
        }
    }
}
