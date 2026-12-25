using System.Runtime.InteropServices;
using FileCat.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

// TESTS.md §4.3: how a neighbour named in a header is found and opened (FORMAT.md A.8, the table "Reader validation of a
// set": name, location, lookup and case, file type).
public sealed partial class CabSetTests
{
    [Fact]
    public void A_neighbour_name_must_be_one_safe_path_segment()
    {
        // B:set-names: p.cab names its next or its previous cabinet with each name below; the directory also holds a
        // valid neighbour under the plain name x.cab. A byte row replaces the name's first byte ("x.cab" → "\u0001.cab").
        (string Name, byte? Byte)[] names =
        [
            (@"..\x.cab", null), (@"sub\x.cab", null), ("sub/x.cab", null), ("C:x.cab", null), ("x.cab:s", null),
            (".", null), ("..", null), ("NUL", null), ("x.cab.", null), ("x.cab ", null),
            ("x.cab", 0x01), ("x.cab", 0x7F), ("x.cab", 0x81), ("x.cab", 0x8D), ("x.cab", 0x8F), ("x.cab", 0x90), ("x.cab", 0x9D),
        ];
        foreach (bool previous in new[] { false, true })
            foreach (var (name, invalid) in names)
            {
                byte[][] parts = CabFixtures.SetUnsafeName(name, previous, invalid);
                var files = new MemorySet(("p.cab", parts[0]), ("x.cab", parts[1]));
                using var reader = Open(files, "p.cab");
                var warnings = new List<string>();
                Assert.Equal(["p.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NotFollowed, 1), Assert.Single(warnings));
                Assert.Equal([5], Read(reader, 0));
                // Neither the name nor x.cab was asked for: no open, no observation, not even the directory's names.
                Assert.Equal([("p.cab", true)], files.Opens);
                Assert.Empty(files.Observed);
                Assert.Equal(0, files.Listings);
            }
    }

    [Fact]
    public void Neighbours_are_looked_up_in_the_naming_cabinet_s_directory_only()
    {
        // B:set-two, opened through either cabinet from a directory two levels down.
        byte[][] parts = CabFixtures.SetTwo(1, "set-two");
        string directory = Path.Combine("volume", "cabinets");
        foreach (string opened in new[] { "set-two.1.cab", "set-two.2.cab" })
        {
            var files = Parts("set-two", parts);
            using (var reader = CabReader.Open(Path.Combine(directory, opened), files, Ct))
                _ = reader.List(_ => Assert.Fail("Unexpected warning."), Ct).ToArray();
            Assert.Equal((Path.Combine(directory, opened), true), files.Requests[0]);
            Assert.Equal([directory], files.Directories);
            var neighbours = files.Requests.Skip(1).ToArray();
            Assert.NotEmpty(neighbours);
            foreach (var (path, follow) in neighbours)
            {
                Assert.False(follow);
                string leaf = Path.GetFileName(path);
                Assert.Equal(Path.Combine(directory, leaf), path);
                Assert.Contains(leaf, new[] { "set-two.1.cab", "set-two.2.cab" });
                Assert.NotEqual(opened, leaf);
            }
        }

        // On disk: the second cabinet beside the first one's directory and in a folder below it is not looked up there.
        using var temp = new TempDir();
        string set = temp.Dir("set");
        File.WriteAllBytes(Path.Combine(set, "set-two.1.cab"), parts[0]);
        File.WriteAllBytes(Path.Combine(temp.Path, "set-two.2.cab"), parts[1]);
        File.WriteAllBytes(Path.Combine(temp.Dir(Path.Combine("set", "sub")), "set-two.2.cab"), parts[1]);
        var openedOnDisk = new List<string>();
        using var disk = CabReader.Open(Path.Combine(set, "set-two.1.cab"), (path, _) => openedOnDisk.Add(path), Ct, allowCabSiblings: true);
        var warnings = new List<string>();
        Assert.Equal(["x.txt", "y.txt"], disk.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
        Assert.Equal(Texts.Incomplete(Reason.NotFound("set-two.2.cab"), 1), Assert.Single(warnings));
        Assert.Equal([Path.Combine(set, "set-two.1.cab")], openedOnDisk);
    }

    [Fact]
    public void A_single_case_insensitive_match_is_taken_and_two_are_ambiguous()
    {
        // B:set-two in a case-sensitive directory in memory. A name that is no cabinet stands in for a wrong choice.
        byte[][] parts = CabFixtures.SetTwo(1, "set-two");
        byte[] text = "This is not a cabinet."u8.ToArray();

        // An exact name is taken, also beside a differently cased one.
        var exact = new MemorySet(("set-two.1.cab", parts[0]), ("SET-TWO.2.CAB", text), ("set-two.2.cab", parts[1]));
        CompleteThrough(exact, "set-two.2.cab");
        // Without an exact name, the one differently cased name is opened.
        var folded = new MemorySet(("set-two.1.cab", parts[0]), ("SET-TWO.2.CAB", parts[1]));
        CompleteThrough(folded, "SET-TWO.2.CAB");
        // Two differently cased names and no exact one: the reason for more than one match, and neither is opened.
        var two = new MemorySet(("set-two.1.cab", parts[0]), ("SET-TWO.2.CAB", parts[1]), ("Set-Two.2.Cab", parts[1]));
        IncompleteThrough(two, Reason.Ambiguous("set-two.2.cab"));
        // A name that ListNames does not give is never opened, although the file would open.
        var unlisted = new MemorySet(("set-two.1.cab", parts[0]), ("set-two.2.cab", parts[1])) { Names = ["set-two.1.cab"] };
        IncompleteThrough(unlisted, Reason.NotFound("set-two.2.cab"));
        Assert.Empty(unlisted.Observed);

        // M:SetMszip with its later cabinets renamed to capitals: a set of four cabinets is resolved with one ListNames,
        // each neighbour through its one case-insensitive match, from the first cabinet and from the last.
        var renamed = new MemorySet(Enumerable.Range(1, 4).Select(index => (index == 1 ? Name("Mszip", 1) : Name("Mszip", index).ToUpperInvariant(),
            File.ReadAllBytes(CabFixtures.Committed(Name("Mszip", index))))).ToArray());
        using (var reader = Open(renamed, Name("Mszip", 1)))
        {
            Assert.Equal(10, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(Texts.Complete(4), Assert.Single(reader.Notes));
            Assert.Equal(Enumerable.Range(2, 3).Select(index => (Name("Mszip", index).ToUpperInvariant(), false)), renamed.Opens.Skip(1));
            Assert.Equal(1, renamed.Listings);
        }
        var fromLast = new MemorySet(Enumerable.Range(1, 4).Select(index => (index == 1 ? Name("Mszip", 1) : Name("Mszip", index).ToUpperInvariant(),
            File.ReadAllBytes(CabFixtures.Committed(Name("Mszip", index))))).ToArray());
        using (var reader = Open(fromLast, Name("Mszip", 4).ToUpperInvariant()))
        {
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(Texts.Later(Name("Mszip", 1)), Assert.Single(reader.Notes));
            Assert.Equal(1, fromLast.Listings);
        }

        // ListNames fails: no sibling is opened, both walks of the second cabinet end with the directory-check reason, and
        // the names are not asked for a second time.
        foreach (Exception failure in new Exception[] { new IOException("The directory cannot be read."),
                     new UnauthorizedAccessException("The directory cannot be read.") })
        {
            var files = Committed("Mszip");
            files.ListFailure = failure;
            using var reader = Open(files, Name("Mszip", 2));
            var warnings = new List<string>();
            Assert.Equal(Enumerable.Range(2, 6).Select(index => $"f{index:D2}.txt"), reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.DirectoryUnchecked, 1), Assert.Single(warnings));
            Assert.Equal([(Name("Mszip", 2), true)], files.Opens);
            Assert.Equal(1, files.Listings);
        }

        // On disk: a single differently cased name on every platform; an exact name beside another and two folded names
        // where names differ by case only, on the Linux test machine.
        using var temp = new TempDir();
        OnDisk(temp.Dir("folded"), [("SET-TWO.2.CAB", parts[1])], expectOpened: "SET-TWO.2.CAB", reason: null);
        if (OperatingSystem.IsLinux())
        {
            OnDisk(temp.Dir("exact"), [("SET-TWO.2.CAB", text), ("set-two.2.cab", parts[1])], expectOpened: "set-two.2.cab", reason: null);
            OnDisk(temp.Dir("two"), [("SET-TWO.2.CAB", parts[1]), ("Set-Two.2.Cab", parts[1])], expectOpened: null,
                reason: Reason.Ambiguous("set-two.2.cab"));
        }

        static void CompleteThrough(MemorySet files, string taken)
        {
            using var reader = Open(files, "set-two.1.cab");
            Assert.Equal(3, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(Texts.Complete(2), Assert.Single(reader.Notes));
            Assert.Equal([("set-two.1.cab", true), (taken, false)], files.Opens);
            Assert.Equal([Fake("set-two.1.cab"), Fake(taken)], reader.VolumePaths);
            Assert.Equal(CabFixtureInputs.Lines(105000)[100000..], Read(reader, 2));
            Assert.Equal(1, files.Listings);
        }

        static void IncompleteThrough(MemorySet files, string reason)
        {
            using var reader = Open(files, "set-two.1.cab");
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(reason, 1), Assert.Single(warnings));
            Assert.Equal([("set-two.1.cab", true)], files.Opens);
            Assert.Equal(1, files.Listings);
        }

        void OnDisk(string directory, (string Name, byte[] Bytes)[] neighbours, string? expectOpened, string? reason)
        {
            string first = Path.Combine(directory, "set-two.1.cab");
            File.WriteAllBytes(first, parts[0]);
            foreach (var (name, bytes) in neighbours) File.WriteAllBytes(Path.Combine(directory, name), bytes);
            var opened = new List<string>();
            using var reader = CabReader.Open(first, (path, _) => opened.Add(path), Ct, allowCabSiblings: true);
            var warnings = new List<string>();
            var listed = reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path).ToArray();
            if (reason is null)
            {
                Assert.Empty(warnings);
                Assert.Equal(["x.txt", "y.txt", "z.txt"], listed);
                Assert.Equal([first, Path.Combine(directory, expectOpened!)], opened);
            }
            else
            {
                Assert.Equal(Texts.Incomplete(reason, 1), Assert.Single(warnings));
                Assert.Equal(["x.txt", "y.txt"], listed);
                Assert.Equal([first], opened);
            }
        }
    }

    [Fact]
    public void Links_directories_and_special_files_are_not_neighbours()
    {
        // B:set-two on disk. The neighbour's name is a directory everywhere; on Linux and macOS also a symbolic link to the
        // real second cabinet elsewhere, and a FIFO. A symbolic link to a file needs a privilege on Windows (TESTS.md U).
        byte[][] parts = CabFixtures.SetTwo(1, "set-two");
        string[] kinds = OperatingSystem.IsWindows() ? ["directory"] : ["link", "directory", "fifo"];
        foreach (string kind in kinds)
        {
            using var temp = new TemporaryLinkFixture();
            string directory = temp.Dir("set");
            string first = Path.Combine(directory, "set-two.1.cab"), neighbour = Path.Combine(directory, "set-two.2.cab");
            File.WriteAllBytes(first, parts[0]);
            string target = Path.Combine(temp.Dir("elsewhere"), "set-two.2.cab");
            File.WriteAllBytes(target, parts[1]);
            switch (kind)
            {
                case "link": temp.FileLink(neighbour, target); break;
                case "directory": Directory.CreateDirectory(neighbour); break;
                default: Assert.Equal(0, MakeFifo(neighbour, 0x180)); break;
            }
            var opened = new List<string>();
            using var reader = CabReader.Open(first, (path, _) => opened.Add(path), Ct, allowCabSiblings: true);
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotRegular("set-two.2.cab"), 1), Assert.Single(warnings));
            Assert.Equal(Texts.SetError, ReadError(reader, 0));
            Assert.Equal(Texts.SetError, ReadError(reader, 1));
            // Only the selected cabinet was opened: neither the link nor its target, the directory or the FIFO.
            Assert.Equal([first], opened);
            Assert.Equal([first], reader.VolumePaths);
        }
    }

    [Fact]
    public void A_neighbour_that_cannot_be_opened_makes_the_set_incomplete_and_never_fails_the_listing()
    {
        // B:set-two: the directory lists set-two.2.cab as a regular file, but opening it throws. The resolver does not tell
        // the causes apart; the walk ends there and the files of the cabinet already read stay listed.
        byte[][] parts = CabFixtures.SetTwo(1, "set-two");
        foreach (Exception failure in new Exception[] { new IOException("The file is in use."),
                     new UnauthorizedAccessException("Access is denied.") })
        {
            var files = Parts("set-two", parts);
            files.Failures["set-two.2.cab"] = failure;
            using (var reader = Open(files, "set-two.1.cab"))
            {
                var warnings = new List<string>();
                Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NotRegular("set-two.2.cab"), 1), Assert.Single(warnings));
                Assert.Equal(Texts.SetError, ReadError(reader, 0));
                Assert.Equal([("set-two.1.cab", true), ("set-two.2.cab", false)], files.Opens);
            }

            // The same when the walk back fails to open the first cabinet.
            var back = Parts("set-two", parts);
            back.Failures["set-two.1.cab"] = failure;
            using (var reader = Open(back, "set-two.2.cab"))
            {
                var warnings = new List<string>();
                Assert.Equal(["x.txt", "y.txt", "z.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NotRegular("set-two.1.cab"), 1), Assert.Single(warnings));
                Assert.Equal([("set-two.2.cab", true), ("set-two.1.cab", false)], back.Opens);
            }

            // M:SetMszip whose third cabinet cannot be opened: the files of the two cabinets read stay listed and read.
            var pins = Pinned("Mszip");
            var mszip = Committed("Mszip");
            mszip.Failures[Name("Mszip", 3)] = failure;
            using (var reader = Open(mszip, Name("Mszip", 1)))
            {
                var warnings = new List<string>();
                var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
                Assert.Equal(Enumerable.Range(0, 8).Select(index => $"f{index:D2}.txt"), members.Select(member => member.Path));
                Assert.Equal(Texts.Incomplete(Reason.NotRegular(Name("Mszip", 3)), 2), Assert.Single(warnings));
                for (int index = 0; index < 7; index++) Assert.Equal(pins[members[index].Path].Sha256, Sha(Read(reader, index)));
                Assert.Equal(Texts.SetError, ReadError(reader, 7));
            }
        }

        // A name the directory does not hold: the reason for a name that was not found, and no open is tried.
        var missing = new MemorySet(("set-two.1.cab", parts[0]));
        using (var reader = Open(missing, "set-two.1.cab"))
        {
            var warnings = new List<string>();
            Assert.Equal(["x.txt", "y.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Incomplete(Reason.NotFound("set-two.2.cab"), 1), Assert.Single(warnings));
            Assert.Equal([("set-two.1.cab", true)], missing.Opens);
        }
    }

    [LibraryImport("libc", EntryPoint = "mkfifo", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MakeFifo(string path, uint mode);
}
