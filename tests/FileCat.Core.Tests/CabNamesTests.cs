using System.Globalization;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Tests;

public sealed class CabNamesTests
{
    [Fact]
    public void Bytes_80_to_9F_map_by_the_fixed_table_and_the_rest_one_to_one()
    {
        int[] middle = [0x20ac, 0x81, 0x201a, 0x192, 0x201e, 0x2026, 0x2020, 0x2021, 0x2c6, 0x2030, 0x160, 0x2039, 0x152, 0x8d, 0x17d, 0x8f,
            0x90, 0x2018, 0x2019, 0x201c, 0x201d, 0x2022, 0x2013, 0x2014, 0x2dc, 0x2122, 0x161, 0x203a, 0x153, 0x9d, 0x17e, 0x178];
        var actual = Enumerable.Range(0, 256).Select(i => (int)CabNames.LegacyCharacter((byte)i)).ToArray();
        Assert.Equal(256, actual.Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 128), actual[..128]);
        Assert.Equal(middle, actual[128..160]);
        Assert.Equal(Enumerable.Range(160, 96), actual[160..]);
    }

    [Fact]
    public void Flagged_names_decode_as_standard_UTF_8_with_four_byte_sequences()
    {
        AssertDecoded("C59965C48D2DE697A5E69CAC2E747874", 0xa0, "řeč-日本.txt");
        AssertDecoded("736D696C652DF09F98802E747874", 0x80, "smile-😀.txt");
        AssertDecoded("636166C3A92E747874", 0xa0, "café.txt");
    }

    [Fact]
    public void Invalid_UTF_8_under_the_flag_falls_back_and_says_so()
    {
        foreach (string hex in new[] { "C0AF", "EDA080", "EDA0BDEDB880", "E697", "F4908080" })
        {
            byte[] bytes = Convert.FromHexString(hex);
            string expected = CabNames.Decode(bytes, 0, out _, out _);
            AssertDecoded(hex, 0x80, expected, invalid: true);
        }
    }

    [Fact]
    public void Unflagged_high_bytes_are_reported_as_legacy_bytes()
    {
        AssertDecoded("636166E9", 0, "café", legacy: true);
        AssertDecoded("9E656E61", 0x20, "žena", legacy: true);
        AssertDecoded("616263", 0, "abc");
    }

    [Fact]
    public void Backslashes_become_slashes_and_slashes_stay() => AssertDecoded("615C622F63", 0, "a/b/c");

    [Fact]
    public void Decoding_is_the_same_under_any_culture_and_without_code_page_providers()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "tr-TR", "ja-JP" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                AssertDecoded("9E656E615C636166E92E747874", 0, "žena/café.txt", legacy: true);
                AssertDecoded("61F09F98802E747874", 0xa0, "a😀.txt");
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Encoding_uses_ASCII_without_the_flag_and_UTF_8_with_it()
    {
        Assert.True(CabNames.TryEncode("dir/a.txt", out var ascii, out bool asciiFlag));
        Assert.Equal("dir\\a.txt"u8.ToArray(), ascii);
        Assert.False(asciiFlag);
        Assert.True(CabNames.TryEncode("café.txt", out var utf8, out bool utf8Flag));
        Assert.Equal("café.txt"u8.ToArray(), utf8);
        Assert.True(utf8Flag);
    }

    [Fact]
    public void A_name_of_255_bytes_encodes_and_one_of_256_does_not()
    {
        foreach (var (path, utf8) in new[] { (new string('a', 255), false), (new string('é', 127) + "a", true) })
        {
            Assert.True(CabNames.TryEncode(path, out var good, out var flag));
            Assert.Equal(255, good.Length);
            Assert.Equal(utf8, flag);
            Assert.False(CabNames.TryEncode(path + "a", out var tooLong, out _));
            Assert.Equal(256, tooLong.Length);
        }
    }

    [Fact]
    public void Encoding_then_decoding_returns_the_raw_path()
    {
        for (int i = 0; i < 40; i++)
        {
            string path = FormattableString.Invariant($"folder{i}/caf\u00e9/日本/tile😀-{i * 3}.txt");
            Assert.True(CabNames.TryEncode(path, out var name, out var utf8));
            Assert.True(utf8);
            Assert.Equal(path, CabNames.Decode(name, CabFormat.Utf8Name, out var invalid, out var legacy));
            Assert.False(invalid || legacy);
        }
    }

    [Fact]
    public void A_rename_keeps_the_bytes_of_every_segment_it_does_not_change()
    {
        Rename("6469725C612E747874", false, "dir/b.txt", "6469725C622E747874");
        Rename("6469722F612E747874", false, "dir/b.txt", "6469722F622E747874");
        Rename("636166E95C612E747874", false, "café/b.txt", "636166E95C622E747874");
        Rename("636166C3A95C612E747874", true, "café/b.txt", "636166C3A95C622E747874", utf8: true);
    }

    [Fact]
    public void A_rename_sets_or_drops_the_flag_by_what_the_name_then_holds()
    {
        Rename("6469725C612E747874", false, "dir/é.txt", "6469725CC3A92E747874", utf8: true);
        Rename("C3A92E747874", true, "e.txt", "652E747874");
        Rename("636166C3A95C612E747874", true, "café/ž.txt", "636166C3A95CC5BE2E747874", utf8: true);
    }

    [Fact]
    public void A_rename_that_would_mix_two_encodings_stores_the_whole_name_as_UTF_8()
    {
        Rename("636166E95C612E747874", false, "café/ž.txt", "636166C3A95CC5BE2E747874", utf8: true, reencoded: true);
        Rename("636166E92E747874", false, "d/café.txt", "645C636166C3A92E747874", utf8: true, reencoded: true);
        Rename("612E747874", false, "d/a.txt", "645C612E747874");
    }

    [Fact]
    public void A_renamed_name_longer_than_255_bytes_is_refused()
    {
        Assert.True(CabNames.TryRename("a.txt"u8, false, new string('x', 255), out var name, out _, out _));
        Assert.Equal(255, name.Length);
        Assert.False(CabNames.TryRename("a.txt"u8, false, new string('x', 256), out _, out _, out _));
        Assert.False(CabNames.TryRename([.. Enumerable.Repeat((byte)0xe9, 200), (byte)'\\', (byte)'a'], false,
            new string('é', 200) + "/ž", out _, out _, out var reencoded));
        Assert.True(reencoded);
    }

    [Fact]
    public void A_neighbour_name_is_one_safe_path_segment()
    {
        Assert.True(CabNames.IsNeighbourName("part2.cab"u8));
        Assert.True(CabNames.IsNeighbourName(new string('x', 255)));
        Assert.True(CabNames.IsNeighbourName([0xe9, 0x80, 0x9f]));
        foreach (string name in new[] { "", new string('x', 256), @"..\x.cab", @"sub\x.cab", "sub/x.cab", "C:x.cab", ".",
            "..", "c.cab ", "c.cab.", "CON.cab", "CON .cab", "NUL.cab", "con.x.cab", "COM¹.cab", "LPT9.cab", "CONIN$", "CONOUT$", "bad\ufffd.cab" })
            Assert.False(CabNames.IsNeighbourName(name), name);
        foreach (byte control in new byte[] { 0, 1, 0x7f, 0x81, 0x8d, 0x8f, 0x90, 0x9d })
            Assert.False(CabNames.IsNeighbourName([(byte)'a', control, (byte)'b']));
    }

    private static void AssertDecoded(string hex, ushort flags, string expected, bool invalid = false, bool legacy = false)
    {
        Assert.Equal(expected, CabNames.Decode(Convert.FromHexString(hex), flags, out bool actualInvalid, out bool actualLegacy));
        Assert.Equal((invalid, legacy), (actualInvalid, actualLegacy));
    }

    private static void Rename(string oldHex, bool oldFlag, string newName, string expectedHex, bool utf8 = false, bool reencoded = false)
    {
        Assert.True(CabNames.TryRename(Convert.FromHexString(oldHex), oldFlag, newName, out var name, out var flag, out var recoded));
        Assert.Equal(Convert.FromHexString(expectedHex), name);
        Assert.Equal((utf8, reencoded), (flag, recoded));
    }
}
