using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabFixtureInputsTests
{
    [Fact]
    public void Inputs_have_their_recorded_lengths_and_hashes()
    {
        int[] lengths = [200000, 131072, 65536, 100000, 100000, 32768, 45113, 0, 3149824, 45,
            90000, 5000, 400000, 30, 250000, 0, 120000, 700000, 64, 200000, 45, 45, 45, 45, 45];
        using var pins = CabFixtures.Pins();
        var records = pins.RootElement.GetProperty("inputs").EnumerateArray().ToArray();
        var built = CabFixtureInputs.All();
        Assert.Equal(lengths.Length, records.Length);
        Assert.Equal(lengths, built.Select(input => input.Bytes.Length));
        for (int i = 0; i < lengths.Length; i++)
        {
            Assert.Equal($"I{i + 1}", records[i].GetProperty("id").GetString());
            Assert.Equal(lengths[i], records[i].GetProperty("length").GetInt32());
            Assert.Equal(built[i].Name, records[i].GetProperty("name").GetString());
            Assert.Equal(built[i].Sha256, records[i].GetProperty("sha256").GetString());
        }
    }

    [Fact]
    public void A_line_of_Lines_is_55_bytes()
    {
        Assert.Equal("FileCat cabinet fixture line 0000000 45a360fdc9122f51\r\n"u8.ToArray(), CabFixtureInputs.Lines(55));
    }

    [Fact]
    public void The_sparse_generator_reproduces_corpus_item_C6()
    {
        Assert.Equal("b00e86a6e3125196bb5a39e98d1d46126aedaee3e384c6812d8957035bb944d9",
            Convert.ToHexStringLower(SHA256.HashData(CabFixtureInputs.Sparse(4194304, 0x46434142))));
    }
}

public sealed class CabFixturesTests
{
    [Fact]
    public void Every_committed_cabinet_matches_its_record()
    {
        using var pins = CabFixtures.Pins();
        Assert.Equal("filecat-cab-fixtures/1", pins.RootElement.GetProperty("schema").GetString());
        Assert.Equal("10.0.26320.10022", pins.RootElement.GetProperty("windowsBuild").GetString());
        var cabinets = pins.RootElement.GetProperty("cabinets").EnumerateArray().ToArray();
        Assert.Equal(28, cabinets.Length);
        foreach (var entry in cabinets)
        {
            using var file = File.OpenRead(CabFixtures.Committed(Name(entry)));
            Assert.Equal(Number(entry, "length"), file.Length);
            Assert.Equal(entry.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(file)));
        }
        Assert.Equal(cabinets.Select(Name).Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "FileCat.Cab*.cab").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var tools = pins.RootElement.GetProperty("tools").EnumerateArray()
            .ToDictionary(NameFromFile, tool => tool.GetProperty("sha256").GetString(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(CabFixtureRecipes.MakeCabHash, tools["makecab.exe"]);
        Assert.Equal(CabFixtureRecipes.CabinetDllHash, tools["cabinet.dll"]);
        Assert.Equal(64, tools["expand.exe"]!.Length);

        static string NameFromFile(JsonElement value) => value.GetProperty("file").GetString()!;
    }

    [Fact]
    public void The_record_s_structure_equals_a_fresh_parse()
    {
        using var document = CabFixtures.Pins();
        var pins = document.RootElement.GetProperty("cabinets").EnumerateArray();
        var inputs = CabFixtureInputs.All().ToDictionary(input => input.Name, StringComparer.Ordinal);
        var recipes = CabFixtureRecipes.All().ToDictionary(recipe => recipe.Id, StringComparer.Ordinal);
        foreach (var pin in pins)
        {
            var actual = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed(Name(pin))));
            var header = JsonSerializer.SerializeToElement(actual.Header, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Assert.True(JsonElement.DeepEquals(pin.GetProperty("header"), header), Name(pin));
            Assert.Equal(Number(pin, "tablesBytes"), actual.TablesBytes);
            var folders = pin.GetProperty("folders").EnumerateArray().ToArray();
            Assert.Equal(actual.Folders.Length, folders.Length);
            for (int i = 0; i < folders.Length; i++)
            {
                var folder = actual.Folders[i];
                Assert.Equal(Number(folders[i], "start"), folder.Start);
                Assert.Equal(Number(folders[i], "typeCompress"), folder.Method);
                Assert.Equal(Number(folders[i], "blockCount"), folder.Blocks.Length);
                Assert.Equal(Number(folders[i], "plainBytes"), folder.Blocks.Sum(block => block.Plain));
                Assert.Equal(Number(folders[i], "dataBytes"), folder.Blocks.Sum(block => block.TotalBytes));
                Assert.Equal(Number(folders[i], "payloadBytes"), folder.Blocks.Sum(block => block.Packed));
                Assert.Equal(Number(folders[i], "zeroChecksums"), folder.Blocks.Count(block => block.Checksum == 0));
            }
            var recipe = recipes[pin.GetProperty("recipe").GetString()!];
            var placements = recipe.Files.OfType<CabFixtureRecipes.Placement>().ToArray();
            var files = pin.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(actual.Entries.Length, files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                var file = actual.Entries[i];
                Assert.Equal(Convert.FromHexString(files[i].GetProperty("nameBytes").GetString()!), file.Name);
                Assert.Equal(Number(files[i], "length"), file.Length);
                Assert.Equal(Number(files[i], "offset"), file.Offset);
                Assert.Equal(Number(files[i], "folder"), file.Folder);
                Assert.Equal(Number(files[i], "date"), file.Date);
                Assert.Equal(Number(files[i], "time"), file.Time);
                Assert.Equal(Number(files[i], "attributes"), file.Attributes);
                var placement = recipe.IsSet ? placements.Single(item => item.Name == file.TextName) : placements[i];
                Assert.Equal(inputs[placement.Input].Sha256, files[i].GetProperty("sha256").GetString());
            }
        }
    }

    [Fact]
    public void The_committed_cabinets_have_the_properties_their_tests_rely_on()
    {
        foreach (var recipe in CabFixtureRecipes.All())
        {
            var candidates = Enumerable.Range(1, recipe.Cabinets).Select(recipe.FileName)
                .Select(name => CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed(name)))).ToArray();
            CabFixtureRecipes.ValidateLayout(recipe, candidates);
        }
    }

    private static long Number(JsonElement element, string key) => element.GetProperty(key).GetInt64();
    private static string Name(JsonElement element) => element.GetProperty("name").GetString()!;
}
