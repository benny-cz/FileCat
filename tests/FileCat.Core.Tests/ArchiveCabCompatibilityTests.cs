using System.Text.Json;
using FileCat.Archives;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class ArchiveCabCompatibilityTests
{
    [Fact]
    public void A_location_with_the_session_Cab_or_EmbeddedCabinets_keeps_it_in_JSON()
    {
        foreach (var kind in new[] { ArchiveKind.Cab, ArchiveKind.EmbeddedCabinets })
        {
            var location = ArchiveProvider.ForFile("container.bin", kind).WithPath("folder");
            string json = JsonSerializer.Serialize(location);
            Assert.Contains($"\"v\":\"{kind}\"", json);
            Assert.Equal(location, JsonSerializer.Deserialize<Location>(json));
        }
    }

    [Fact]
    public void An_unknown_session_name_falls_back_to_the_file_name_and_changes_nothing()
    {
        foreach (string name in new[] { "x.cab", "x.bin" })
        {
            byte[] bytes = CabFixtures.B0().Build();
            using var fixture = new CabProviderFixture(bytes, name);
            var stamp = File.GetLastWriteTimeUtc(fixture.Path);
            var unknown = new Location(Schemes.Archive, "", fixture.Root.Container, "FutureKind");
            if (name == "x.cab")
                Assert.Equal(["a.txt", "b.txt"], fixture.List(unknown).Entries.Select(row => row.Name).Order());
            else
                Assert.Equal("This file is not in an archive format FileCat reads.",
                    Assert.Throws<InvalidDataException>(() => fixture.List(unknown)).Message);
            Assert.Equal(bytes, File.ReadAllBytes(fixture.Path));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(fixture.Path));
        }
    }

    [Fact]
    public void Locations_written_before_CAB_open_as_before()
    {
        byte[] bytes = File.ReadAllBytes(CabFixtures.Committed("7Zip.LZMA2.7z"));
        using var fixture = new CabProviderFixture(bytes, "existing.7z");
        string path = JsonSerializer.Serialize(fixture.Path);
        var prior = JsonSerializer.Deserialize<Location>("{\"s\":\"arc\",\"p\":\"exe\",\"v\":\"SevenZip\",\"c\":{\"s\":\"fs\",\"p\":" + path + "}}")!;
        Assert.Equal("test.exe", Assert.Single(fixture.List(prior).Entries).Name);
        var nested = JsonSerializer.Deserialize<Location>("{\"s\":\"arc\",\"p\":\"\",\"c\":{\"s\":\"arc\",\"p\":\"d/a.7z\",\"c\":{\"s\":\"fs\",\"p\":" + path + "}}}")!;
        Assert.Null(nested.Session);
        Assert.Equal("d/a.7z", nested.Container!.Path);
    }
}
