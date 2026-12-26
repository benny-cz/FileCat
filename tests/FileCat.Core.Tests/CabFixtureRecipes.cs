using System.Globalization;
using System.Text;
using Cabinet = FileCat.Tests.CabTestParser.Cabinet;
using Entry = FileCat.Tests.CabTestParser.Entry;

namespace FileCat.Tests;

// The pinned Windows fixture recipes from TESTS.md §3.1.
internal static class CabFixtureRecipes
{
    internal const string MakeCabHash = "0580e09a7c12f3144fcef1eea64067b5ba36a2070d31db01b697cac1ca64d369";
    internal const string CabinetDllHash = "5a40a149fa96a2788ba281e2e964ac983de3c6ea931e9df44b6693f1fae10edf";

    internal sealed record Placement(string Input, string Name);
    internal sealed record Recipe(string Id, string Template, ushort Method, Placement?[] Files, int Cabinets = 1,
        Encoding? FileEncoding = null, string[]? Extra = null)
    {
        internal bool IsSet => Cabinets > 1;
        internal string FileName(int index) => Template.Replace("*", index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        internal string Directive(string input, string output)
        {
            List<string> lines =
            [
                $".Set DiskDirectoryTemplate={Quote(output)}", $".Set SourceDir={Quote(input)}",
                ".Set RptFileName=nul", ".Set InfFileName=nul", ".Set Cabinet=ON",
                $".Set MaxDiskSize={(IsSet ? 307200 : 0)}", ".Set MaxCabinetSize=0",
                $".Set FolderSizeThreshold={(IsSet ? 900000 : 0)}", ".Set UniqueFiles=OFF",
                $".Set CabinetNameTemplate={Template}", Method == 0 ? ".Set Compress=OFF" : ".Set Compress=ON",
            ];
            if (IsSet) lines.Add(".Set DiskLabelTemplate=Disk*");
            if (Method == 1) lines.Add(".Set CompressionType=MSZIP");
            if ((Method & 15) == 3)
            {
                lines.Add(".Set CompressionType=LZX");
                lines.Add($".Set CompressionMemory={Method >> 8}");
            }
            if (Extra is not null) lines.AddRange(Extra);
            lines.AddRange(Files.Select(file => file is null ? ".New Folder" : $"{Quote(file.Input)} {Quote(file.Name)}"));
            return string.Join("\r\n", lines) + "\r\n";
        }
    }

    internal static Recipe[] All()
    {
        Placement?[] mix = [P("text.txt"), P("small.txt"), P("code.bin", @"bin\code.bin"), P("random.bin", @"bin\random.bin"), null,
            P("repeat.txt", @"deep\d1\d2\d3\keep.txt"), P("sparse.bin"), P("empty.txt"), P("exact.bin"), P("odd.bin")];
        Placement[] set = Enumerable.Range(0, 10).Select(i => P(FormattableString.Invariant($"f{i:D2}.txt"))).ToArray();
        List<Recipe> recipes = [Single("Stored", 0, mix), Single("Mszip", 1, mix)];
        for (int window = 15; window <= 21; window++)
            recipes.Add(Single($"Lzx{window}", (ushort)((window << 8) | 3), [.. mix, null, P("ladder.bin")]));
        recipes.Add(Single("Names", 1,
            [P("small.txt", "plain.txt"), P("small.txt", "café.txt"), P("small.txt", "řeč-日本.txt"), P("small.txt", "smile-😀.txt"),
                P("small.txt", "UPPER and lower.TXT"), P("small.txt", "dup.txt"), P("exact.bin", "dup.txt"),
                P("attr-ra.txt", @"props\P-ra.txt"), P("attr-ha.txt", @"props\P-ha.txt"), P("attr-sa.txt", @"props\P-sa.txt"),
                P("attr-rhs.txt", @"props\P-rhs.txt"), P("attr-none.txt", @"props\P-none.txt"),
                P("small.txt", new string('n', 250) + ".txt"), P("small.txt", new string('m', 251) + ".txt")],
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
        recipes.Add(Single("Names1252", 1, [P("small.txt", "café.txt"), P("small.txt", "žena.txt")], CabTestParser.Cp1252));
        recipes.Add(Single("EmptyFolder", 1,
            [P("text.txt"), null, P("empty.txt", @"only-empty\e1.txt"), P("empty.txt", @"only-empty\e2.txt"), null, P("small.txt", "after.txt")]));
        recipes.Add(Single("OnlyEmpty", 1, [P("empty.txt")]));
        recipes.Add(Single("Reserve", 1, [P("text.txt"), P("small.txt", "one.txt"), null, P("small.txt", "a.txt"), P("small.txt", "b.txt")],
            extra: [".Set ReservePerCabinetSize=40", ".Set ReservePerFolderSize=3", ".Set ReservePerDataBlockSize=5"]));
        recipes.Add(new("SetStored", "FileCat.CabSet.Stored.*.cab", 0, set, 6));
        recipes.Add(new("SetMszip", "FileCat.CabSet.Mszip.*.cab", 1, set, 4));
        recipes.Add(new("SetLzx", "FileCat.CabSet.Lzx.*.cab", 0x1103, set, 4));
        return recipes.ToArray();
    }

    internal static void ValidateLayout(Recipe recipe, Cabinet[] cabinets)
    {
        foreach (var cabinet in cabinets)
        {
            Expect(cabinet.Folders.All(folder => folder.Method == recipe.Method), "Wrong compression method.");
            if (cabinet.Folders.Length == 0)
                throw Refusal(recipe, "No folder table.");
            if (cabinet.Entries.Any(entry => entry.Folder < 0xfffd && entry.Folder >= cabinet.Folders.Length))
                throw Refusal(recipe, "A file names a nonexistent folder.");
        }

        var first = cabinets[0];
        if (recipe.IsSet)
        {
            Expect(cabinets.Length == recipe.Cabinets && cabinets.Length >= 3, "Wrong number of set cabinets.");
            Expect(cabinets.Take(cabinets.Length - 1).All(cabinet => cabinet.Header.CabinetLength == 307200), "Unexpected set cabinet length.");
            Expect(cabinets.Select((cabinet, index) => cabinet.Header.Index == index && cabinet.Header.SetId == first.Header.SetId &&
                cabinet.Header.Flags == (index == 0 ? 2 : index == cabinets.Length - 1 ? 1 : 3)).All(value => value), "Set headers disagree.");
            Expect(cabinets.SelectMany(cabinet => cabinet.Folders).SelectMany(folder => folder.Blocks).Any(block => block.Plain == 0),
                "The set has no split record.");
            Expect(cabinets.SelectMany(cabinet => cabinet.Entries).Any(entry => entry.Folder == 0xffff), "The set has no doubly continued entry.");
            Expect(cabinets.Skip(1).Select((cabinet, index) => cabinet.Header.Previous != recipe.FileName(index + 1)).Any(value => value),
                "The set has no previous-cabinet link that skips a cabinet.");
            for (int i = 1; i < cabinets.Length; i++)
            {
                var left = cabinets[i - 1].Entries.Where(entry => entry.ToNext).Select(Continued);
                var right = cabinets[i].Entries.Where(entry => entry.FromPrevious).Select(Continued);
                Expect(left.SequenceEqual(right), $"Continued entries disagree at cabinet {i + 1}.");
            }
        }
        else if (recipe.Id is "Stored" or "Mszip")
        {
            Expect(first.Folders.Length == 2, "Expected two compression folders.");
            Expect(first.Folders.All(folder => folder.Blocks.SkipLast(1).All(block => block.Plain == 32768) &&
                folder.Blocks.All(block => block.Checksum != 0)), "Unexpected block size or absent checksum.");
            if (recipe.Id == "Mszip")
                Expect(first.Folders.SelectMany(folder => folder.Blocks).Any(block => block.Packed == 32775), "Missing the incompressible MSZIP frame.");
        }
        else if (recipe.Id.StartsWith("Lzx", StringComparison.Ordinal))
            Expect(first.Folders.Length == 3, "Expected three LZX compression folders.");
        else if (recipe.Id == "EmptyFolder")
            Expect(first.Folders.Length == 3 && first.Folders[1].Blocks.Length == 0 &&
                first.Folders[1].Start == first.Folders[2].Start, "The empty folder was not retained.");
        else if (recipe.Id == "OnlyEmpty")
            Expect(first.Header.CabinetLength == 70 && first.Folders is [{ Start: 70, Blocks.Length: 0 }], "Unexpected empty-file cabinet layout.");
        else if (recipe.Id == "Reserve")
        {
            Expect(first.Header.Flags == 4 && first.Header.HeaderReserve.Length == 40 && first.Header.FolderReserve == 3 &&
                first.Header.DataReserve == 5, "Unexpected reserve sizes.");
            Expect(IsZero(first.Header.HeaderReserve) && first.Folders.All(folder => IsZero(folder.Reserve) &&
                folder.Blocks.All(block => IsZero(block.Reserve))), "Fixture reserves contain nonzero bytes.");
        }
        else if (recipe.Id == "Names")
        {
            ushort[] attributes = [0x20, 0xa0, 0xa0, 0xa0, 0x20, 0x20, 0x20, 0x21, 0x22, 0x24, 0x07, 0x00, 0x20, 0x20];
            Expect(first.Entries.Select(entry => entry.Attributes).SequenceEqual(attributes), "Unexpected attributes or UTF-8 marks.");
            foreach (var entry in first.Entries.Skip(1).Take(3))
                Expect(entry.Name.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(entry.TextName)), "A UTF-8 name has the wrong bytes.");
            Expect(first.Entries.TakeLast(2).Select(entry => entry.Name.Length).SequenceEqual([254, 255]), "Wrong long-name lengths.");
        }
        else if (recipe.Id == "Names1252")
        {
            Expect(first.Entries.Select(entry => Convert.ToHexString(entry.Name)).SequenceEqual(["636166E92E747874", "9E656E612E747874"]) &&
                first.Entries.All(entry => entry.Attributes == 0x20), "Wrong CP1252 name bytes or attributes.");
        }

        void Expect(bool condition, string problem)
        {
            if (!condition) throw Refusal(recipe, problem);
        }
    }

    private static (string, uint, uint, ushort, ushort, ushort) Continued(Entry entry)
        => (Convert.ToHexString(entry.Name), entry.Length, entry.Offset, entry.Date, entry.Time, entry.Attributes);

    private static bool IsZero(byte[] bytes) => bytes.AsSpan().IndexOfAnyExcept((byte)0) < 0;
    private static InvalidDataException Refusal(Recipe recipe, string message) => new($"M:{recipe.Id} {message}");

    private static Placement P(string input, string? name = null) => new(input, name ?? input);
    private static Recipe Single(string name, ushort method, Placement?[] files, Encoding? encoding = null, string[]? extra = null)
        => new(name, $"FileCat.Cab.{name}.cab", method, files, FileEncoding: encoding, Extra: extra);
    private static string Quote(string value) => $"\"{value}\"";
}
