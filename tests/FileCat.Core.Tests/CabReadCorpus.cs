using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Tests;

// Corpus R expectations come from the makecab fixture pins and the inputs of owned recipes.
internal static class CabReadCorpus
{
    internal sealed record Member(string Name, long Bytes, string? Sha256, string? Error = null);
    internal sealed record Case(string Id, string Path, IReadOnlyList<Member> Members, string[] Notes, string[] Warnings,
        string? OpenError = null);
    internal sealed record CabinetResult(string Id, string File, long Bytes, string Sha256,
        Member[] Members, string[] Notes, string[] Warnings, string Result, string? OpenError);

    private sealed record Part(string Path, CabTestParser.Cabinet Structure, Member[] Members);

    internal static IEnumerable<Case> Cases(string fixtureDirectory, string work)
    {
        using var pins = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDirectory, "FileCat.Cab.json")));
        int single = 0, set = 0;
        var rows = pins.RootElement.GetProperty("cabinets").EnumerateArray().ToArray();
        foreach (var row in rows.Where(row => !Name(row).StartsWith("FileCat.CabSet.", StringComparison.Ordinal)))
        {
            var part = Load(row);
            string[] notes = Name(row) == "FileCat.Cab.Names1252.cab" ? [CabTexts.LegacyNames] : [];
            string[] warnings = Name(row) == "FileCat.Cab.Names.cab" ? ["The archive contains duplicate names; each copy is listed separately."] : [];
            yield return new($"R-{++single:00}", part.Path, part.Members, notes, warnings);
        }
        foreach (var group in rows.Where(row => Name(row).StartsWith("FileCat.CabSet.", StringComparison.Ordinal))
                     .GroupBy(row => row.GetProperty("recipe").GetString(), StringComparer.Ordinal))
        {
            Part[] parts = group.OrderBy(Name, StringComparer.Ordinal).Select(Load).ToArray();
            string id = $"R-{15 + set++:00}";
            var members = SetMembers(parts, start: 0, end: parts.Length);
            yield return new(id, parts[0].Path, members, [CabTexts.CompleteSet(parts.Length)], []);
            foreach (var part in parts.Skip(1))
                yield return new(id, part.Path, [], [CabTexts.LaterCabinet(Path.GetFileName(parts[0].Path))], []);

            for (int missing = 0; missing < parts.Length; missing++)
            {
                string directory = Directory.CreateDirectory(Path.Combine(work, $"{group.Key}-without-{missing + 1}")).FullName;
                for (int index = 0; index < parts.Length; index++)
                {
                    if (missing == index) continue;
                    File.Copy(parts[index].Path, Path.Combine(directory, Path.GetFileName(parts[index].Path)));
                }
                int start = missing == 0 ? 1 : 0, end = missing == 0 ? parts.Length : missing;
                string missingName = Path.GetFileName(parts[missing].Path);
                string path = Path.Combine(directory, Path.GetFileName(parts[start].Path));
                yield return new("R-18", path, SetMembers(parts, start, end), [],
                    [CabTexts.IncompleteSet(LocalizedText.Rendered($"“{missingName}” was not found"), end - start)]);
            }
        }

        using var fragmentPins = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDirectory, "FileCat.Cab.Fragments.json")));
        var fragmentSource = fragmentPins.RootElement.GetProperty("source");
        foreach (var setRow in fragmentPins.RootElement.GetProperty("sets").EnumerateArray())
        {
            var partRows = setRow.GetProperty("cabinets").EnumerateArray().ToArray();
            var paths = partRows.Select(row => Path.Combine(fixtureDirectory,
                row.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar))).ToArray();
            byte[][] original = paths.Select(File.ReadAllBytes).ToArray();
            for (int index = 0; index < paths.Length; index++)
                if (Hash(original[index]) != partRows[index].GetProperty("sha256").GetString())
                    throw new InvalidDataException($"The committed fragment {paths[index]} differs from its pin.");
            var sourceMember = new Member("data.bin", fragmentSource.GetProperty("length").GetInt64(),
                fragmentSource.GetProperty("sha256").GetString());
            yield return new("R-19", paths[0],
                [sourceMember], [CabTexts.CompleteSet(paths.Length)], []);
            foreach (string path in paths.Skip(1))
                yield return new("R-19", path, [], [CabTexts.LaterCabinet(Path.GetFileName(paths[0]))], []);

            string method = setRow.GetProperty("method").GetString()!.ToLowerInvariant();
            int middleBlock = CabTestParser.Parse(original[1]).Folders[0].Blocks[0].Start;
            byte[][] noChecksum = original.Select(part => part.ToArray()).ToArray();
            Array.Clear(noChecksum[1], middleBlock, 4);
            foreach (var item in FragmentVariant($"set-fragments-{method}-zero", noChecksum, sourceMember)) yield return item;
            byte[][] damaged = original.Select(part => part.ToArray()).ToArray();
            damaged[1][middleBlock + 8] ^= 1;
            foreach (var item in FragmentVariant($"set-fragments-{method}-bad", damaged,
                         sourceMember with { Sha256 = null, Error = CabTexts.DataError(1, 1) })) yield return item;
            foreach (var item in FragmentVariant($"set-fragments-{method}-missing", original,
                         sourceMember with { Sha256 = null, Error = CabTexts.SetError }, missingMiddle: true)) yield return item;
        }

        byte[] text = CabFixtureInputs.Lines(40000);
        Member[] simple = [FromBytes("a.txt", text), FromBytes("b.txt", "bravo"u8)];
        yield return Build("R-19", "B0", CabFixtures.B0().Build(), simple);
        yield return Build("R-19", "B1", CabFixtures.B1().Build(),
        [
            FromBytes("m/one.txt", CabFixtureInputs.Lines(50000, 101)),
            FromBytes("m/two.txt", CabFixtureInputs.Lines(10, 102)),
            FromBytes("m/three.txt", CabFixtureInputs.Lines(20000, 103)),
            FromBytes("l/one.bin", CabFixtureInputs.Lines(70000, 104)),
            FromBytes("l/two.bin", CabFixtureInputs.Lines(5, 105)),
            FromBytes("s/one.txt", CabFixtureInputs.Lines(5, 106)),
            FromBytes("s/two.txt", CabFixtureInputs.Lines(40000, 107)),
        ]);
        yield return Build("R-19", "zero-csum", CabFixtures.ZeroChecksums(), simple);
        yield return Build("R-19", "zero-csum-2", CabFixtures.ZeroChecksums(secondOnly: true), simple);
        yield return Build("R-19", "csum-computes-zero", CabFixtures.ChecksumComputesZero(),
            [FromBytes("z.bin", [4, 0, 4, 0])]);
        yield return Build("R-19", "bad-csum-2", CabFixtures.BadChecksum2(),
            simple.Select(file => file with { Sha256 = null, Error = CabTexts.DataError(2, 1) }).ToArray());
        Member[] frames = Enumerable.Range(0, 3).Select(i => FromBytes($"f{i}", CabFixtureInputs.Lines(32768))).ToArray();
        foreach (var (name, method) in new (string, ushort)[] { ("mszip-bad-2", 1), ("lzx-bad-2", 0x0f03) })
            yield return Build("R-19", name, CabFixtures.DamagedBlocks(method),
                [frames[0], .. frames.Skip(1).Select(file => file with { Sha256 = null, Error = CabTexts.DataError(2, 1) })]);
        byte[] fourData = CabFixtureInputs.Lines(90000);
        Member[] four = [FromBytes("one.txt", fourData.AsSpan(0, 20000)),
            FromBytes("two.txt", fourData.AsSpan(20000, 30000)),
            FromBytes("three.txt", fourData.AsSpan(50000, 20000)),
            FromBytes("four.txt", fourData.AsSpan(70000, 20000))];
        yield return Build("R-19", "stored-4-bad-2", CabFixtures.StoredFourBad2(),
            [four[0], .. four.Skip(1).Select(file => file with { Sha256 = null, Error = CabTexts.DataError(2, 1) })]);
        yield return Build("R-19", "stored-4-zero-2", CabFixtures.StoredFourBad2(withoutChecksum: true), four);
        yield return Build("R-19", "table-cut", CabFixtures.TableCut(), simple,
            warnings: [CabTexts.FileTableWarning(LocalizedText.Rendered("an entry lies outside the file"))]);
        yield return Build("R-19", "name-256", CabFixtures.Name256(), simple,
            warnings: [CabTexts.FileTableWarning(LocalizedText.Rendered("a file name is longer than 255 bytes"))]);
        yield return Build("R-19", "name-empty", CabFixtures.NameEmpty(), simple,
            warnings: [CabTexts.FileTableWarning(LocalizedText.Rendered("a file name is empty"))]);
        yield return Build("R-19", "empty36", new CabTestBuilder().Build(), []);
        yield return Build("R-19", "isc", CabFixtures.InstallShield(), [], openError: CabTexts.InstallShield);
        yield return Build("R-19", "bad-utf8", CabFixtures.BadUtf8(),
            [simple[0], FromBytes(CabTestParser.Cp1252.GetString([0xC0, 0xAF, 0x2E, 0x74, 0x78, 0x74]), "bravo"u8)],
            notes: [CabTexts.InvalidUtf8]);
        yield return Build("R-19", "control-names", CabFixtures.ControlNames(),
            [.. simple, FromBytes("c\u007f.txt", text.AsSpan(0, 1)), FromBytes("c\u0081.txt", text.AsSpan(1, 1))],
            notes: [CabTexts.LegacyNames]);
        yield return Build("R-19", "notes-all", CabFixtures.NotesAll(),
            [FromBytes("caf\u00e9.txt", [5]), FromBytes("\u00c0\u00af.txt", [6]),
                FromBytes("d/one", [7]), FromBytes("d/two", [8])],
            notes: [CabTexts.LegacyNames, CabTexts.InvalidUtf8, CabTexts.SignedNote]);
        yield return Build("R-19", "unsafe-names", CabFixtures.UnsafeNames(),
            new[] { @"\abs.txt", @"..\escape.txt", @"C:\abs.txt", "a.txt:stream", "ctl\u0001.txt",
                "CON", "dot.", "space ", "safe.txt" }
            .Select((name, index) => index switch
            {
                0 or 2 => new Member(name.Replace('\\', '/'), 1, null, "This member has an unsafe name: absolute path"),
                1 => new Member(name.Replace('\\', '/'), 1, null, "This member has an unsafe name: \"..\" path traversal"),
                3 => new Member(name, 1, null,
                    "This member has an unsafe name: the name contains ':' (alternate data streams or drive references are not extracted)."),
                4 when OperatingSystem.IsWindows() => new Member(name, 1, null,
                    "This member has an unsafe name: The name cannot contain control characters."),
                5 when OperatingSystem.IsWindows() => new Member(name, 1, null,
                    "This member has an unsafe name: “CON” is a reserved device name on Windows."),
                6 or 7 when OperatingSystem.IsWindows() => new Member(name, 1, null,
                    "This member has an unsafe name: On Windows a name cannot end with a space or a dot."),
                _ => FromBytes(name, [7]),
            }).ToArray());
        yield return Build("R-19", "slash", CabFixtures.Slash(),
            [simple[0] with { Name = "dir/a.txt" }, simple[1]]);
        yield return Build("R-19", "overlap-gap-overlap", CabFixtures.OverlapGap("overlap"),
            [simple[0], FromBytes("b.txt", text.AsSpan(39995, 5))]);
        yield return Build("R-19", "overlap-gap-gap", CabFixtures.OverlapGap("gap"), simple);
        yield return Build("R-19", "overlap-gap-unknown-bits", CabFixtures.OverlapGap("unknown-bits"), simple);
        yield return Build("R-19", "trailing-16", CabFixtures.B0().Trailing(new byte[16]).Build(), simple);
        foreach (int change in new[] { 100, -100, int.MinValue })
            yield return Build("R-19", $"cbcabinet-{change}", CabFixtures.CabinetLength(change), simple);
        yield return Build("R-19", "short-frames", CabFixtures.ShortFrames(), simple);
        byte[] trailingPlain = CabFixtureInputs.Lines(50000);
        yield return Build("R-19", "mszip-trailing", CabFixtures.MszipTrailing(),
            [FromBytes("first.bin", trailingPlain.AsSpan(0, 32768)),
                FromBytes("second.bin", trailingPlain.AsSpan(32768))]);
        yield return Build("R-19", "oversized-mszip", CabFixtures.Oversized(1),
            [FromBytes("data", CabFixtureInputs.Lines(32768))]);
        yield return Build("R-19", "oversized-lzx", CabFixtures.Oversized(0x0f03),
            [FromBytes("data", "abc"u8)]);
        byte[] oddPlain = new byte[65536];
        new Random(23).NextBytes(oddPlain);
        foreach (string variant in new[] { "sound", "early", "none" })
            yield return Build("R-19", $"lzx-odd-at-frame-end-{variant}", CabFixtures.LzxOddFrame(variant),
                [FromBytes("a.bin", oddPlain.AsSpan(0, 32768)), variant == "sound"
                    ? FromBytes("b.bin", oddPlain.AsSpan(32768))
                    : new("b.bin", 32768, null, CabTexts.LzxBlock)]);
        yield return Build("R-19", "block-40000", CabFixtures.Block40000(),
            [new("data", 40000, null, CabTexts.BlockError(1, 1))]);
        yield return Build("R-19", "block-zero", CabFixtures.BlockZero(),
            [FromBytes("one", [1]), new("two", 1, null, CabTexts.BlockError(2, 1))]);
        foreach (bool badChecksum in new[] { false, true })
        {
            string detail = (badChecksum ? CabTexts.DataError(1, 1) : CabTexts.MszipData) + " " + CabTexts.ReserveHint;
            yield return Build("R-19", badChecksum ? "reserve-garbage-bad-csum" : "reserve-garbage",
                CabFixtures.ReserveGarbage(badChecksum),
                [new("a.txt", 40000, null, detail), new("b.txt", 5, null, detail)]);
        }
        byte[] shortPlain = CabFixtureInputs.Lines(90000);
        foreach (bool badLast in new[] { false, true })
            yield return Build("R-19", badLast ? "cache-short-bad" : "cache-short", CabFixtures.CacheShort(badLast),
                [FromBytes("first.bin", shortPlain.AsSpan(0, 20000)),
                    FromBytes("second.bin", shortPlain.AsSpan(20000, 20000))]);
        yield return Build("R-19", "cache-claim", CabFixtures.CacheClaim(),
            [simple[0], new("b.txt", 5, null, CabTexts.RangeError)]);
        foreach (string variant in new[] { "plain", "zero-length", "large-length", "reserve" })
            yield return Build("R-19", $"single-file-folders-{variant}", CabFixtures.SingleFileFolders(variant),
                [FromBytes("m.bin", [5]), FromBytes("l.bin", [6]), FromBytes("s.bin", [7])]);
        byte[] reversePlain = CabFixtureInputs.Lines(100000);
        yield return Build("R-19", "cache-reverse", CabFixtures.CacheReverse(),
            Enumerable.Range(0, 1000).Select(i => FromBytes($"f{i:D4}.bin",
                reversePlain.AsSpan((999 - i) * 100, 100))).ToArray());
        foreach (var (name, atLimit, badBlock) in new (string, bool, bool)[] {
            ("cache-over", false, false), ("cache-at", true, false), ("cache-over-bad", false, true) })
            yield return Build("R-19", name, CabFixtures.CacheOver(atLimit, badBlock),
                [FromBytes("first.bin", new byte[100]), badBlock
                    ? new("last.bin", 100, null, CabTexts.DataError(300, 1))
                    : FromBytes("last.bin", new byte[100])]);
        yield return Build("R-19", "damaged-250", CabFixtures.Damaged250(),
            Enumerable.Range(0, 250).Select(i => new Member($"f{i:D3}.bin", 1, null,
                CabTexts.DataError(1, i + 1))).ToArray());
        yield return Build("R-19", "run-overlap", CabFixtures.RunOutOfBounds(pastEnd: false),
            [new("one", 1000, null, CabTexts.RunError), FromBytes("two", Enumerable.Repeat((byte)7, 1000).ToArray())]);
        yield return Build("R-19", "run-past-end", CabFixtures.RunOutOfBounds(pastEnd: true),
            [FromBytes("one", new byte[1000]), new("two", 1000, null, CabTexts.RunError)]);
        yield return Build("R-19", "run-overlap-reserved", CabFixtures.RunOutOfBounds(pastEnd: false, reserved: true),
            [new("one", 1000, null, CabTexts.RunError), FromBytes("two", Enumerable.Repeat((byte)7, 1000).ToArray())]);
        yield return Build("R-19", "run-past-end-reserved", CabFixtures.RunOutOfBounds(pastEnd: true, reserved: true),
            [FromBytes("one", new byte[1000]), new("two", 1000, null, CabTexts.RunError)]);
        yield return Build("R-19", "run-shared", CabFixtures.RunShared(),
            [.. Enumerable.Range(0, 4096).Select(i => new Member($"bad{i:D4}.bin", 1000, null, CabTexts.RunError)),
                FromBytes("ok.txt", [7])]);
        foreach (var (name, method) in new (string, ushort)[] {
            ("method-4", 4), ("method-15", 15), ("lzx-w14", 0x0e03), ("lzx-w22", 0x1603) })
            yield return Build("R-19", name, CabFixtures.UnsupportedMethod(method),
                [new("data", 1, null, CabTexts.UnsupportedMethod(CabTexts.Method(method))), FromBytes("empty", [])]);
        foreach (var (name, folder) in new (string, ushort)[] {
            ("range-past", 0), ("folder-index", 1), ("marker-no-flag", 0xfffe) })
            yield return Build("R-19", name, CabFixtures.BadRange(folder),
                [FromBytes("a.txt", [1, 2]), new("b.txt", 2, null, CabTexts.RangeError)]);
        yield return Build("R-19", "quantum-q", CabFixtures.QuantumUnavailable(),
            [new("q.bin", 1, null, CabTexts.NoQuantum), FromBytes("s.txt", [6])]);
        byte[] setPlain = CabFixtureInputs.Lines(105000);
        Member[] setMembers = [FromBytes("x.txt", setPlain.AsSpan(0, 60000)),
            FromBytes("y.txt", setPlain.AsSpan(60000, 40000)), FromBytes("z.txt", setPlain.AsSpan(100000, 5000))];
        foreach (var (name, method) in new (string, ushort)[] {
            ("set-two-stored", 0), ("set-two-mszip", 1), ("set-two-lzx", 0x0f03) })
            foreach (var item in BuildSet(name, CabFixtures.SetTwo(method, name), setMembers)) yield return item;
        foreach (string variant in new[] { "split-zero", "split-bad" })
        {
            string name = $"set-{variant}";
            Member[] expected = variant == "split-zero" ? setMembers :
                setMembers.Select(file => file with { Sha256 = null, Error = CabTexts.DataError(2, 1) }).ToArray();
            foreach (var item in BuildSet(name, CabFixtures.SetTwoVariant(name, variant), expected)) yield return item;
        }
        foreach (string variant in new[] { "other-method", "other-entry-name", "other-entry-size",
                     "other-entry-offset", "other-entry-date", "other-entry-time", "other-entry-attributes", "order" })
        {
            string name = $"set-{variant}";
            Member[] damaged = setMembers.Select(file => file with { Sha256 = null, Error = CabTexts.SetError }).ToArray();
            foreach (var item in BuildSet(name, CabFixtures.SetTwoVariant(name, variant), damaged)) yield return item;
        }
        foreach (var item in BuildSet("set-count", CabFixtures.SetCount("set-count"),
                     setMembers.Select(file => file with { Sha256 = null, Error = CabTexts.SetError }).ToArray()))
            yield return item;
        byte[] threePlain = CabFixtureInputs.Lines(100000);
        foreach (var item in BuildSet("set-three", CabFixtures.SetThree("set-three"),
                     [FromBytes("big.bin", threePlain)])) yield return item;
        foreach (string variant in new[] { "other-id", "skip-index", "no-flag", "not-cabinet" })
        {
            string name = $"set-{variant}";
            string second = $"{name}.2.cab";
            yield return BuildBrokenSetFirst(name, CabFixtures.SetTwoVariant(name, variant),
                setMembers[..2].Select(file => file with { Sha256 = null, Error = CabTexts.SetError }).ToArray(),
                CabTexts.IncompleteSet(LocalizedText.Rendered($"“{second}” is not the cabinet the set expects"), 1));
        }
        byte[][] noLeadParts = CabFixtures.SetNoLeadBack();
        string noLeadDirectory = Directory.CreateDirectory(Path.Combine(work, "set-no-lead-back")).FullName;
        string xPath = Path.Combine(noLeadDirectory, "x.cab"), yPath = Path.Combine(noLeadDirectory, "y.cab");
        File.WriteAllBytes(xPath, noLeadParts[0]);
        File.WriteAllBytes(yPath, noLeadParts[1]);
        yield return new("R-19", xPath,
            setMembers[..2].Select(file => file with { Sha256 = null, Error = CabTexts.SetError }).ToArray(), [],
            [CabTexts.IncompleteSet(LocalizedText.Rendered("“w.cab” was not found"), 1)]);
        yield return new("R-19", yPath,
            [.. setMembers.Select(file => file with { Sha256 = null, Error = CabTexts.SetError }), FromBytes("own.txt", [9])],
            [], [CabTexts.IncompleteSet(LocalizedText.Rendered("the cabinets it names as earlier parts do not lead back to it"), 1)]);
        var unsafeNeighbours = new (string Token, string Name, byte? Byte)[] {
            ("parent", @"..\x.cab", null), ("sub-backslash", @"sub\x.cab", null),
            ("sub-slash", "sub/x.cab", null), ("drive", "C:x.cab", null),
            ("stream", "x.cab:s", null), ("dot", ".", null), ("dotdot", "..", null),
            ("device", "NUL", null), ("trailing-dot", "x.cab.", null),
            ("trailing-space", "x.cab ", null), ("byte-01", "x.cab", 0x01),
            ("byte-7f", "x.cab", 0x7f), ("byte-81", "x.cab", 0x81),
            ("byte-8d", "x.cab", 0x8d), ("byte-8f", "x.cab", 0x8f),
            ("byte-90", "x.cab", 0x90), ("byte-9d", "x.cab", 0x9d),
        };
        foreach (bool previous in new[] { false, true })
            foreach (var (token, invalidName, invalidByte) in unsafeNeighbours)
            {
                string name = $"set-names-{(previous ? "previous" : "next")}-{token}";
                string directory = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
                byte[][] parts = CabFixtures.SetUnsafeName(invalidName, previous, invalidByte);
                string selected = Path.Combine(directory, "p.cab");
                File.WriteAllBytes(selected, parts[0]);
                File.WriteAllBytes(Path.Combine(directory, "x.cab"), parts[1]);
                // p.cab has no continuation entry, so its CAB folder 0 continues nothing and reads whole, also when
                // it names an earlier cabinet (FORMAT.md A.8, the first reachable cabinet; review finding R-02).
                yield return new("R-19", selected,
                    [FromBytes("p.txt", [5])], [],
                    [CabTexts.IncompleteSet(LocalizedText.Rendered("the set names a neighbouring cabinet in a way FileCat does not follow"), 1)]);
            }
        byte[][] cycle = CabFixtures.SetCycle();
        string cycleDirectory = Directory.CreateDirectory(Path.Combine(work, "set-cycle")).FullName;
        string aPath = Path.Combine(cycleDirectory, "a.cab"), bPath = Path.Combine(cycleDirectory, "b.cab");
        File.WriteAllBytes(aPath, cycle[0]);
        File.WriteAllBytes(bPath, cycle[1]);
        yield return new("R-19", aPath, [FromBytes("a.txt", [5]), FromBytes("b.txt", [6])], [],
            [CabTexts.IncompleteSet(LocalizedText.Rendered("“a.cab” is not the cabinet the set expects"), 2)]);
        yield return new("R-19", bPath, [], [CabTexts.LaterCabinet("a.cab")], []);
        byte[][] manyParts = CabFixtures.Set1025("set-1025");
        yield return BuildBrokenSetFirst("set-1025", manyParts,
            Enumerable.Range(0, 1024).Select(i => FromBytes($"f{i:D4}.bin", [(byte)i])).ToArray(),
            CabTexts.IncompleteSet(LocalizedText.Rendered("the set has more than 1,024 cabinets"), 1024));
        foreach (var item in BuildSet("set-join-big", CabFixtures.SetJoinBig("set-join-big"),
                     setMembers.Select(file => file with { Sha256 = null, Error = CabTexts.BlockError(2, 1) }).ToArray()))
            yield return item;
        foreach (var item in BuildSet("set-oversized-mszip-fragments",
                     CabFixtures.SetOversizedMszip("set-oversized-mszip-fragments"),
                     [FromBytes("data", CabFixtureInputs.Lines(32768))]))
            yield return item;
        foreach (var item in BuildSet("set-notes", CabFixtures.SetNotes("set-notes"),
                     [FromBytes("caf\u00e9.txt", [5]), FromBytes("\u00c0\u00af.txt", [6]),
                         FromBytes("d/one", [7]), FromBytes("d/two", [8])],
                     [CabTexts.LegacyNames, CabTexts.InvalidUtf8, CabTexts.SignedNote], signedLater: true))
            yield return item;
        foreach (var item in BuildSet("set-many-blocks", CabFixtures.SetManyBlocks("set-many-blocks"),
                     [FromBytes("all.bin", Enumerable.Repeat((byte)0x61, 65537).ToArray())]))
            yield return item;
        foreach (var item in BuildSet("set-length", CabFixtures.SetLength("set-length"),
                     [new Member("big.bin", 73400320,
                         "d563c767a739c2a9066a2668341a473c4cb0dcbc106c2d533133ad8311c3c007")]))
            yield return item;
        yield return Build("R-20", "structural", CabFixtures.Signed(), simple, notes: [CabTexts.SignedNote]);

        Part Load(JsonElement row)
        {
            string path = Path.Combine(fixtureDirectory, Name(row));
            byte[] bytes = File.ReadAllBytes(path);
            if (Hash(bytes) != row.GetProperty("sha256").GetString())
                throw new InvalidDataException($"The committed fixture {Name(row)} differs from its pin.");
            var layout = CabTestParser.Parse(bytes);
            var fileRows = row.GetProperty("files").EnumerateArray().ToArray();
            if (fileRows.Length != layout.Entries.Length) throw new InvalidDataException("The fixture entry count differs from its pin.");
            var members = fileRows.Select((file, index) =>
            {
                var actual = layout.Entries[index];
                long length = file.GetProperty("length").GetInt64();
                if (length != actual.Length || !actual.Name.AsSpan().SequenceEqual(Convert.FromHexString(file.GetProperty("nameBytes").GetString()!)))
                    throw new InvalidDataException("The fixture name or size differs from its pin.");
                return new Member(actual.TextName.Replace('\\', '/'), length, file.GetProperty("sha256").GetString());
            }).ToArray();
            return new(path, layout, members);
        }

        Case Build(string id, string name, byte[] bytes, Member[] members, string[]? notes = null,
            string[]? warnings = null, string? openError = null)
        {
            string path = Path.Combine(work, name + ".cab");
            File.WriteAllBytes(path, bytes);
            return new(id, path, members, notes ?? [], warnings ?? [], openError);
        }

        IEnumerable<Case> BuildSet(string name, byte[][] parts, Member[] members,
            string[]? extraNotes = null, bool signedLater = false)
        {
            string directory = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
            for (int index = 0; index < parts.Length; index++)
                File.WriteAllBytes(Path.Combine(directory, $"{name}.{index + 1}.cab"), parts[index]);
            string first = Path.Combine(directory, $"{name}.1.cab");
            yield return new("R-19", first, members, [CabTexts.CompleteSet(parts.Length), .. (extraNotes ?? [])], []);
            for (int index = 1; index < parts.Length; index++)
                yield return new("R-19", Path.Combine(directory, $"{name}.{index + 1}.cab"), [],
                    signedLater ? [CabTexts.LaterCabinet(Path.GetFileName(first)), CabTexts.SignedNote]
                        : [CabTexts.LaterCabinet(Path.GetFileName(first))], []);
        }

        IEnumerable<Case> FragmentVariant(string name, byte[][] parts, Member member, bool missingMiddle = false)
        {
            string directory = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
            for (int index = 0; index < parts.Length; index++)
                if (!missingMiddle || index != 1)
                    File.WriteAllBytes(Path.Combine(directory, $"p{index + 1}.cab"), parts[index]);
            string first = Path.Combine(directory, "p1.cab");
            yield return new("R-19", first, [member], missingMiddle ? [] : [CabTexts.CompleteSet(parts.Length)],
                missingMiddle ? [CabTexts.IncompleteSet(LocalizedText.Rendered("“p2.cab” was not found"), 1)] : []);
            if (!missingMiddle)
                for (int index = 1; index < parts.Length; index++)
                    yield return new("R-19", Path.Combine(directory, $"p{index + 1}.cab"), [],
                        [CabTexts.LaterCabinet("p1.cab")], []);
        }

        Case BuildBrokenSetFirst(string name, byte[][] parts, Member[] members, string warning)
        {
            string directory = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
            for (int index = 0; index < parts.Length; index++)
                File.WriteAllBytes(Path.Combine(directory, $"{name}.{index + 1}.cab"), parts[index]);
            return new("R-19", Path.Combine(directory, $"{name}.1.cab"), members, [], [warning]);
        }
    }

    private static Member[] SetMembers(Part[] parts, int start, int end)
    {
        var sizeByFolder = new List<long>();
        var missingStart = new HashSet<int>();
        var entries = new List<(int Folder, long End, Member File)>();
        for (int index = start; index < end; index++)
        {
            var part = parts[index];
            var cabinet = part.Structure;
            bool continues = cabinet.Entries.Any(entry => entry.FromPrevious);
            int first = sizeByFolder.Count - (index != start && continues ? 1 : 0);
            for (int folder = 0; folder < cabinet.Folders.Length; folder++)
            {
                long plain = cabinet.Folders[folder].Blocks.Sum(block => (long)block.Plain);
                int logical = first + folder;
                if (logical == sizeByFolder.Count) sizeByFolder.Add(plain);
                else sizeByFolder[logical] += plain;
                if (index == start && start != 0 && folder == 0 && continues) missingStart.Add(logical);
            }
            for (int i = 0; i < cabinet.Entries.Length; i++)
            {
                var entry = cabinet.Entries[i];
                if (entry.FromPrevious && index != start) continue;
                int folder = entry.FromPrevious ? 0 : entry.ToNext ? cabinet.Folders.Length - 1 : entry.Folder;
                entries.Add((first + folder, (long)entry.Offset + entry.Length, part.Members[i]));
            }
        }
        return entries.Select(entry => missingStart.Contains(entry.Folder) || entry.End > sizeByFolder[entry.Folder]
            ? entry.File with { Sha256 = null, Error = CabTexts.SetError } : entry.File).ToArray();
    }

    internal static CabinetResult Read(Case test, string work, CancellationToken ct, Action<ArchiveProvider>? configure = null)
    {
        var providers = new ProviderRegistry();
        var archives = new ArchiveProvider(Path.Combine(work, "spool"), providers);
        configure?.Invoke(archives);
        providers.Register(archives);
        var root = ArchiveProvider.ForFile(test.Path, ArchiveKind.Cab);
        var warnings = new List<string>();
        var notes = new List<string>();
        var items = new List<(Location Parent, EntryData Data, ArchiveMemberTag Tag)>();
        var pending = new Stack<Location>();
        pending.Push(root);
        try
        {
            while (pending.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                var sink = new Collector(warnings, notes);
                archives.EnumerateAsync(folder, sink, ct).GetAwaiter().GetResult();
                foreach (var entry in sink.Entries)
                {
                    if (entry.Kind == EntryKind.File && entry.Tag is ArchiveMemberTag tag) items.Add((folder, entry, tag));
                    if (entry.Kind == EntryKind.Directory && archives.GetChildLocation(folder, entry) is { } child) pending.Push(child);
                }
            }
            var members = new List<Member>(items.Count);
            var operation = new ArchiveReadOperation(ct);
            byte[] buffer = new byte[32768];
            foreach (var (parent, data, tag) in items.OrderBy(item => item.Tag.Index))
            {
                ct.ThrowIfCancellationRequested();
                var item = archives.GetItemRef(parent, data);
                try
                {
                    using var source = ProgressiveContent.Sequential(ArchiveReadOperation.OpenContent(archives, item, operation, null, out _))
                        ?? throw new InvalidDataException("No cabinet content.");
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long offset = 0;
                    for (int count; (count = source.Read(offset, buffer)) != 0;)
                    {
                        ct.ThrowIfCancellationRequested();
                        offset += count;
                        if (offset > data.Size) throw new InvalidDataException("The content is longer than the listed member.");
                        hash.AppendData(buffer, 0, count);
                    }
                    if (offset != data.Size) throw new InvalidDataException("The content is shorter than the listed member.");
                    members.Add(new(tag.FullName, offset, Convert.ToHexStringLower(hash.GetHashAndReset())));
                }
                catch (InvalidDataException error) { members.Add(new(tag.FullName, data.Size, null, error.Message)); }
            }
            // Enumeration visits each directory. Archive-level diagnostics can be repeated on
            // those visits; the corpus records each distinct diagnostic once per cabinet.
            string[] distinctNotes = notes.Distinct(StringComparer.Ordinal).ToArray();
            string[] distinctWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
            bool passed = test.OpenError is null && members.SequenceEqual(test.Members) && distinctNotes.SequenceEqual(test.Notes) &&
                distinctWarnings.SequenceEqual(test.Warnings);
            using var file = ArchiveFormats.OpenShared(test.Path);
            return new(test.Id, Path.GetFileName(test.Path), file.Length, Convert.ToHexStringLower(SHA256.HashData(file)),
                members.ToArray(), distinctNotes, distinctWarnings, passed ? "passed" : "failed", null);
        }
        catch (InvalidDataException error)
        {
            using var file = ArchiveFormats.OpenShared(test.Path);
            return new(test.Id, Path.GetFileName(test.Path), file.Length, Convert.ToHexStringLower(SHA256.HashData(file)),
                [], [], [], error.Message == test.OpenError ? "passed" : "failed", error.Message);
        }
        finally { archives.Release(test.Path); }
    }

    private static string Name(JsonElement cabinet) => cabinet.GetProperty("name").GetString()!;
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static Member FromBytes(string name, ReadOnlySpan<byte> content) => new(name, content.Length, Hash(content));

    private sealed class Collector(List<string> warnings, List<string> notes) : IEnumerationSink
    {
        internal List<EntryData> Entries { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var entry in entries) Entries.Add(entry);
        }
        public void ReportIssue(LocalizedText message) => warnings.Add(message);
        public void ReportNote(LocalizedText message) => notes.Add(message);
    }
}
