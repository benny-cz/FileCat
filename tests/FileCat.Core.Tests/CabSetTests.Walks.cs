using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

// TESTS.md §4.3: the walks of FORMAT.md A.8 ("Which cabinet lists the set"), coherence, cycles and cancellation.
public sealed partial class CabSetTests
{
    [Fact]
    public void The_walk_back_follows_szCabinetPrev_also_where_it_skips_cabinets()
    {
        // M:SetStored: the sixth cabinet names the third as its previous one, which skips the fourth and the fifth.
        var stored = Committed("Stored");
        using (var reader = Open(stored, Name("Stored", 6)))
        {
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(Texts.Later(Name("Stored", 1)), Assert.Single(reader.Notes));
            // The walk back went from the sixth to the third, second and first cabinet; the forward walk from the first
            // confirmed it through the fourth and fifth, which it opened once each and does not keep.
            Assert.Equal(new[] { 6, 3, 2, 1 }.Select(index => Fake(Name("Stored", index))), reader.VolumePaths);
            Assert.Equal(new[] { 6, 3, 2, 1, 4, 5 }.Select(index => Name("Stored", index)), stored.Opens.Select(open => open.Name));
        }

        // B:set-three: the third cabinet's previous name is the first cabinet's; big.bin crosses the second whole.
        byte[][] three = CabFixtures.SetThree("set-three");
        var files = new MemorySet(("set-three.1.cab", three[0]), ("set-three.2.cab", three[1]), ("set-three.3.cab", three[2]));
        using (var reader = Open(files, "set-three.3.cab"))
        {
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(Texts.Later("set-three.1.cab"), Assert.Single(reader.Notes));
            Assert.Equal([Fake("set-three.3.cab"), Fake("set-three.1.cab")], reader.VolumePaths);
        }
        using (var reader = Open(files, "set-three.1.cab"))
        {
            Assert.Equal(["big.bin"], reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Complete(3), Assert.Single(reader.Notes));
            Assert.Equal(CabFixtureInputs.Lines(100000), Read(reader, 0));
        }
    }

    [Fact]
    public void An_earlier_cabinet_that_does_not_lead_back_makes_the_opened_cabinet_its_own_first()
    {
        // B:set-no-lead-back: y.cab names x.cab as its previous part, but x.cab names w.cab, which is absent, as its next.
        byte[][] parts = CabFixtures.SetNoLeadBack();
        var files = new MemorySet(("x.cab", parts[0]), ("y.cab", parts[1]));
        using (var reader = Open(files, "y.cab"))
        {
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt", "z.txt", "own.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NoLeadBack, 1), Assert.Single(warnings));
            Assert.Empty(reader.Notes);
            Assert.Equal(Texts.Format(1), reader.Format);
            Assert.Equal([9], Read(reader, 3));
            // The continued CAB folder holds the two continuation entries and z.txt: it starts in no cabinet found.
            for (int index = 0; index < 3; index++) Assert.Equal(Texts.SetError, ReadError(reader, index));
            Assert.Equal([Fake("y.cab")], reader.VolumePaths);
        }
        using (var reader = Open(files, "x.cab"))
        {
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotFound("w.cab"), 1), Assert.Single(warnings));
            Assert.Empty(reader.Notes);
            Assert.Equal(Texts.SetError, ReadError(reader, 0));
            Assert.Equal(Texts.SetError, ReadError(reader, 1));
        }
    }

    [Fact]
    public void A_cabinet_whose_previous_cabinet_is_missing_is_the_first_reachable_one()
    {
        var pins = Pinned("Mszip");
        // M:SetMszip without its first cabinet: the second lists its continuation entries (f02 to f04) once, and the files
        // that start in the cabinets found (f05 to f09). Its first CAB folder continues one from the missing cabinet.
        using (var reader = Open(Committed("Mszip", without: [1]), Name("Mszip", 2)))
        {
            var warnings = new List<string>();
            var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Equal(Enumerable.Range(2, 8).Select(index => $"f{index:D2}.txt"), members.Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotFound(Name("Mszip", 1)), 3), Assert.Single(warnings));
            Assert.Empty(reader.Notes);
            Assert.Equal(Texts.Format(3), reader.Format);
            for (int index = 0; index < 3; index++) Assert.Equal(Texts.SetError, ReadError(reader, index));
            for (int index = 3; index < members.Length; index++)
                Assert.Equal(pins[members[index].Path].Sha256, Sha(Read(reader, index)));
        }

        // Without the last cabinet as well, the forward walk fails too ("…4.cab" was not found), and the reason is still
        // that of the walk back. f07 now continues into the missing fourth cabinet.
        using (var reader = Open(Committed("Mszip", without: [1, 4]), Name("Mszip", 2)))
        {
            var warnings = new List<string>();
            var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Equal(Enumerable.Range(2, 6).Select(index => $"f{index:D2}.txt"), members.Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotFound(Name("Mszip", 1)), 2), Assert.Single(warnings));
            for (int index = 0; index < 3; index++) Assert.Equal(Texts.SetError, ReadError(reader, index));
            Assert.Equal(pins["f05.txt"].Sha256, Sha(Read(reader, 3)));
            Assert.Equal(pins["f06.txt"].Sha256, Sha(Read(reader, 4)));
            Assert.Equal(Texts.SetError, ReadError(reader, 5));
        }

        // B:set-two without its first cabinet: z.txt is a plain entry of the CAB folder that the continuation entries
        // continue, so it fails with them.
        byte[][] two = CabFixtures.SetTwo(1, "set-two");
        using (var reader = Open(new MemorySet(("set-two.2.cab", two[1])), "set-two.2.cab"))
        {
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt", "z.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotFound("set-two.1.cab"), 1), Assert.Single(warnings));
            for (int index = 0; index < 3; index++) Assert.Equal(Texts.SetError, ReadError(reader, index));
        }
    }

    [Fact]
    public void Every_cabinet_between_two_parts_of_a_file_is_needed()
    {
        // M:SetStored: f07.txt starts in the third cabinet, crosses the fourth and fifth whole and ends in the sixth.
        var pins = Pinned("Stored");
        foreach (int missing in new[] { 4, 5 })
        {
            var files = Committed("Stored", without: [missing]);
            using (var reader = Open(files, Name("Stored", 1)))
            {
                var warnings = new List<string>();
                var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
                Assert.Equal(Enumerable.Range(0, 8).Select(index => $"f{index:D2}.txt"), members.Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NotFound(Name("Stored", missing)), missing - 1), Assert.Single(warnings));
                for (int index = 0; index < 7; index++) Assert.Equal(pins[members[index].Path].Sha256, Sha(Read(reader, index)));
                Assert.Equal(Texts.SetError, ReadError(reader, 7));
            }

            // f07's first part (third cabinet) and last part (sixth) are present; the sixth cabinet, which no earlier
            // cabinet leads to now, lists itself, and f07 fails there too.
            using (var reader = Open(files, Name("Stored", 6)))
            {
                var warnings = new List<string>();
                var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
                Assert.Equal(["f07.txt", "f08.txt", "f09.txt"], members.Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NoLeadBack, 1), Assert.Single(warnings));
                Assert.Equal(Texts.SetError, ReadError(reader, 0));
                Assert.Equal(pins["f08.txt"].Sha256, Sha(Read(reader, 1)));
                Assert.Equal(pins["f09.txt"].Sha256, Sha(Read(reader, 2)));
            }
        }
    }

    [Fact]
    public void A_neighbour_with_another_setID_index_or_flag_is_not_the_expected_cabinet()
    {
        foreach (string variant in new[] { "other-id", "skip-index", "no-flag", "not-cabinet" })
        {
            string name = $"set-{variant}", second = $"{name}.2.cab";
            byte[][] parts = CabFixtures.SetTwoVariant(name, variant);
            var files = new MemorySet(($"{name}.1.cab", parts[0]), (second, parts[1]));
            using (var reader = Open(files, $"{name}.1.cab"))
            {
                var warnings = new List<string>();
                Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.Unexpected(second), 1), Assert.Single(warnings));
                Assert.Empty(reader.Notes);
                Assert.Equal(Texts.SetError, ReadError(reader, 0));
                Assert.Equal(Texts.SetError, ReadError(reader, 1));
                // The neighbour was opened once and judged; the listing did not fail.
                Assert.Equal([($"{name}.1.cab", true), (second, false)], files.Opens);
                Assert.All(files.Streams.Skip(1), stream => Assert.False(stream.CanRead));
            }
            // The text file's header throws InvalidDataException when it is opened by itself.
            if (variant == "not-cabinet")
                Assert.Throws<InvalidDataException>(() => Open(new MemorySet((second, parts[1])), second).Dispose());
        }
    }

    [Fact]
    public void A_cycle_ends_at_the_repeated_file_and_a_chain_of_1025_is_incomplete()
    {
        // B:set-cycle: a.cab names b.cab as its next cabinet and b.cab names a.cab. The resolution holds a.cab and judges
        // it again without opening it: it lacks flag 0x0001 and the index after b.cab's.
        byte[][] cycle = CabFixtures.SetCycle();
        var pair = new MemorySet(("a.cab", cycle[0]), ("b.cab", cycle[1]));
        using (var reader = Open(pair, "a.cab"))
        {
            var warnings = new List<string>();
            Assert.Equal(["a.txt", "b.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.Unexpected("a.cab"), 2), Assert.Single(warnings));
            Assert.Equal([5], Read(reader, 0));
            Assert.Equal([6], Read(reader, 1));
            Assert.Equal([("a.cab", true), ("b.cab", false)], pair.Opens);
        }

        // B:set-1025: one chain of 1,025 cabinets of one file each.
        byte[][] chain = CabFixtures.Set1025("set-1025");
        var files = new MemorySet(chain.Select((bytes, index) => ($"set-1025.{index + 1}.cab", bytes)).ToArray());
        using (var reader = Open(files, "set-1025.1.cab"))
        {
            var warnings = new List<string>();
            var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Equal(Enumerable.Range(0, 1024).Select(index => $"f{index:D4}.bin"), members.Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.TooManyCabinets, 1024), Assert.Single(warnings));
            for (int index = 0; index < members.Length; index++) Assert.Equal([(byte)index], Read(reader, index));
            Assert.Equal(Enumerable.Range(1, 1024).Select(index => $"set-1025.{index}.cab"), files.Opens.Select(open => open.Name));
            Assert.Equal(1024, reader.VolumePaths.Count);
        }
    }

    [Fact]
    public void Cancellation_is_seen_before_every_neighbour_is_opened()
    {
        // M:SetMszip asks for three neighbours through its first cabinet (the walk forward) and through its fourth (back
        // to the second and first, then forward to the third). The token is cancelled while the n-th is opened.
        foreach (int start in new[] { 1, 4 })
            for (int cancelAt = 1; cancelAt <= 3; cancelAt++)
            {
                var files = Committed("Mszip");
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                int neighbours = 0;
                files.BeforeOpen = (_, follow) =>
                {
                    if (!follow && ++neighbours == cancelAt) cancel.Cancel();
                };
                Assert.Throws<OperationCanceledException>(() => CabReader.Open(Fake(Name("Mszip", start)), files, cancel.Token).Dispose());
                Assert.Equal(cancelAt, files.Opens.Count(open => !open.Follow));
                Assert.Equal(cancelAt + 1, files.Streams.Count);
                Assert.All(files.Streams, stream => Assert.False(stream.CanRead));
            }

        // Cancelled while the directory's names are given for the first neighbour: no neighbour is opened at all.
        var listing = Committed("Mszip");
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        listing.BeforeList = _ => cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => CabReader.Open(Fake(Name("Mszip", 1)), listing, cancelled.Token).Dispose());
        Assert.Equal([(Name("Mszip", 1), true)], listing.Opens);
        Assert.Equal(1, listing.Listings);
        Assert.False(Assert.Single(listing.Streams).CanRead);
    }

    private static string Name(string method, int index) => FormattableString.Invariant($"FileCat.CabSet.{method}.{index}.cab");

    /// <summary>The path under which <see cref="Open(MemorySet, string)"/> opens a cabinet of a memory set.</summary>
    private static string Fake(string name) => Path.Combine("fake", name);

    /// <summary>A committed set (M:SetStored, M:SetMszip or M:SetLzx) in memory under its own names, without some cabinets.</summary>
    private static MemorySet Committed(string method, int[]? without = null)
    {
        var parts = new List<(string Name, byte[] Bytes)>();
        for (int index = 1; File.Exists(CabFixtures.Committed(Name(method, index))); index++)
            if (without?.Contains(index) != true)
                parts.Add((Name(method, index), File.ReadAllBytes(CabFixtures.Committed(Name(method, index)))));
        return new MemorySet(parts.ToArray());
    }

    /// <summary>The length and SHA-256 of every file of a committed set, by name, from the fixture pins.</summary>
    private static Dictionary<string, (long Length, string Sha256)> Pinned(string method)
    {
        using var pins = CabFixtures.Pins();
        var files = new Dictionary<string, (long Length, string Sha256)>(StringComparer.Ordinal);
        foreach (var cabinet in pins.RootElement.GetProperty("cabinets").EnumerateArray())
        {
            if (!cabinet.GetProperty("name").GetString()!.StartsWith($"FileCat.CabSet.{method}.", StringComparison.Ordinal)) continue;
            foreach (var file in cabinet.GetProperty("files").EnumerateArray())
            {
                string name = Encoding.ASCII.GetString(Convert.FromHexString(file.GetProperty("nameBytes").GetString()!));
                var pin = (file.GetProperty("length").GetInt64(), file.GetProperty("sha256").GetString()!);
                // A file listed in several cabinets has the same pin in each.
                if (!files.TryAdd(name, pin)) Assert.Equal(files[name], pin);
            }
        }
        Assert.Equal(10, files.Count);
        return files;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string ReadError(CabReader reader, int index) =>
        Assert.Throws<InvalidDataException>(() => Read(reader, index)).Message;

    /// <summary>The texts of the set as UI_TEXT.md writes them (§4 CAB-D-21, §8.1, §8.2), filled through <see cref="CabUiText"/>.</summary>
    private static class Texts
    {
        internal static string Complete(int count) => Fill("CAB-N-01", null, ("count", count));
        internal static string Incomplete(string reason, int count) => Fill("CAB-N-02", count, ("reason", reason), ("count", count));
        internal static string Later(string name) => Fill("CAB-N-08", null, ("name", name));
        internal static string SetError => CabTestReportText.SetError;
        internal static string Format(int count) => Fill("CAB-D-21", count, ("count", count));

        private static string Fill(string id, long? count, params (string Key, object Value)[] values) =>
            CabUiText.Fill(id, values.Select(value => new KeyValuePair<string, object>(value.Key, value.Value)), count);
    }

    /// <summary>The reasons of CAB-N-02 (UI_TEXT.md §8.1), each checked to be written there.</summary>
    private static class Reason
    {
        internal static string NotFound(string name) => Named("“{name}” was not found", name);
        internal static string Ambiguous(string name) => Named("more than one file matches “{name}”", name);
        internal static string NotRegular(string name) => Named("“{name}” could not be opened as a regular file", name);
        internal static string Unexpected(string name) => Named("“{name}” is not the cabinet the set expects", name);
        internal static string DirectoryUnchecked => CabTestReportText.Prose("the directory of the named cabinet could not be checked");
        internal static string NotFollowed => CabTestReportText.Prose("the set names a neighbouring cabinet in a way FileCat does not follow");
        internal static string NoLeadBack => CabTestReportText.Prose("the cabinets it names as earlier parts do not lead back to it");
        internal static string TooManyCabinets => CabTestReportText.Prose("the set has more than 1,024 cabinets");
        internal static string TooManyEntries => CabTestReportText.Prose("the set has more entries than FileCat lists");

        private static string Named(string text, string name) =>
            CabTestReportText.Prose(text).Replace("{name}", name, StringComparison.Ordinal);
    }
}
