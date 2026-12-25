using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabFragmentFixturesTests
{
    [Fact]
    public void Small_media_sets_match_their_independently_extracted_pins()
    {
        string root = CabFixtures.FixtureDirectory;
        using var pins = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "FileCat.Cab.Fragments.json")));
        var record = pins.RootElement;
        Assert.Equal("filecat-cab-fragments/1", record.GetProperty("schema").GetString());
        Assert.Equal("EX-ASTRA-1", record.GetProperty("experiment").GetString());
        Assert.Equal("random.Random(23245).randbytes(75000)", record.GetProperty("source").GetProperty("recipe").GetString());
        Assert.Equal(75000, record.GetProperty("source").GetProperty("length").GetInt32());
        Assert.Equal("0e78cdde542702e10646e9765aa0d7e597a268e8e56756c5974a38fafd5bf0ad",
            record.GetProperty("source").GetProperty("sha256").GetString());
        var tools = record.GetProperty("tools").EnumerateArray()
            .ToDictionary(item => item.GetProperty("file").GetString()!, item => item.GetProperty("sha256").GetString()!);
        Assert.Equal(CabFixtureRecipes.MakeCabHash, tools["makecab.exe"]);
        Assert.Equal(CabFixtureRecipes.CabinetDllHash, tools["cabinet.dll"]);
        Assert.Equal("cf20cf85335562d6d62ba191614393f8da80664d3d6126c9fbaec9c7caadaaa2", tools["7z.exe"]);

        string[] methods = ["Stored", "Mszip", "Lzx"];
        ushort[] methodIds = [0, 1, 0x1103];
        var sets = record.GetProperty("sets").EnumerateArray().ToArray();
        Assert.Equal(methods.Length, sets.Length);
        var listed = new List<string>();
        for (int method = 0; method < methods.Length; method++)
        {
            var set = sets[method];
            Assert.Equal(methods[method], set.GetProperty("method").GetString());
            Assert.Equal(methodIds[method], set.GetProperty("typeCompress").GetUInt16());
            Assert.Equal(75000, set.GetProperty("extractedLength").GetInt32());
            Assert.Equal(record.GetProperty("source").GetProperty("sha256").GetString(),
                set.GetProperty("extractedSha256").GetString());
            var parts = set.GetProperty("cabinets").EnumerateArray().ToArray();
            Assert.Equal(5, parts.Length);
            ushort? setId = null;
            for (int index = 0; index < parts.Length; index++)
            {
                var pin = parts[index];
                string relative = pin.GetProperty("path").GetString()!;
                Assert.Equal($"CabFragments/{methods[method]}/p{index + 1}.cab", relative);
                listed.Add(relative.Replace('/', Path.DirectorySeparatorChar));
                byte[] bytes = File.ReadAllBytes(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                Assert.Equal(pin.GetProperty("length").GetInt32(), bytes.Length);
                Assert.Equal(index == 4 ? bytes.Length : 16384, bytes.Length);
                Assert.Equal(pin.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
                var parsed = CabTestParser.Parse(bytes);
                Assert.Equal(bytes.Length, parsed.Header.CabinetLength);
                Assert.Equal(index, parsed.Header.Index);
                Assert.Equal(pin.GetProperty("index").GetInt32(), parsed.Header.Index);
                Assert.Equal(index == 0 ? 2 : index == 4 ? 1 : 3, parsed.Header.Flags);
                Assert.Equal(pin.GetProperty("flags").GetUInt16(), parsed.Header.Flags);
                setId ??= parsed.Header.SetId;
                Assert.Equal(setId, parsed.Header.SetId);
                Assert.Equal(pin.GetProperty("setId").GetUInt16(), parsed.Header.SetId);
                Assert.Equal(index == 0 ? null : "p1.cab", parsed.Header.Previous);
                Assert.Equal(index == 4 ? null : $"p{index + 2}.cab", parsed.Header.Next);
                Assert.Equal(pin.GetProperty("previous").GetString(), parsed.Header.Previous);
                Assert.Equal(pin.GetProperty("next").GetString(), parsed.Header.Next);
                var folder = Assert.Single(parsed.Folders);
                Assert.Equal(methodIds[method], folder.Method);
                Assert.Equal(pin.GetProperty("folderStart").GetInt32(), folder.Start);
                var entry = Assert.Single(parsed.Entries);
                Assert.Equal("data.bin", entry.TextName);
                Assert.Equal(75000u, entry.Length);
                Assert.Equal(index > 0, entry.FromPrevious);
                Assert.Equal(index < 4, entry.ToNext);
                var blocks = pin.GetProperty("blocks").EnumerateArray().ToArray();
                Assert.Equal(blocks.Length, folder.Blocks.Length);
                for (int blockIndex = 0; blockIndex < blocks.Length; blockIndex++)
                {
                    var block = folder.Blocks[blockIndex];
                    Assert.Equal(blocks[blockIndex].GetProperty("packed").GetInt32(), block.Packed);
                    Assert.Equal(blocks[blockIndex].GetProperty("plain").GetInt32(), block.Plain);
                    Assert.Equal(blocks[blockIndex].GetProperty("checksum").GetUInt32(), block.Checksum);
                    Assert.NotEqual(0u, block.Checksum);
                    Assert.Equal(block.Checksum,
                        CabTestBuilder.Checksum(block.Payload, bytes.AsSpan(block.Start + 4, 4)));
                }
            }
        }
        Assert.Equal(listed.Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(Path.Combine(root, "CabFragments"), "*.cab", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path)).Order(StringComparer.Ordinal));
    }
}
