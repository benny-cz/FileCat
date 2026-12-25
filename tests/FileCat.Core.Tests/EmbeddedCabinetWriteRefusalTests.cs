using FileCat.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class EmbeddedCabinetWriteRefusalTests
{
    [Fact]
    public void No_location_of_either_kind_offers_a_write_capability()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        const LocationCapabilities forbidden = LocationCapabilities.Delete | LocationCapabilities.TransferTarget |
            LocationCapabilities.Rename | LocationCapabilities.CreateDirectory | LocationCapabilities.MoveSource |
            LocationCapabilities.ExternalEdit;
        foreach ((string name, byte[] bytes) in new[]
                 {
                     ("host.exe", PeTestBuilder.Build(resourceCabinet: cabinet).Bytes),
                     ("package.msi", new CompoundFileTestWriter().AddStream("internal.cab", cabinet).Build()),
                 })
        {
            using var fixture = new CabProviderFixture(bytes, name);
            Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
            var member = Assert.Single(fixture.List(host).Entries);
            Location nested = fixture.Archives.GetChildLocation(host, member)!;
            Location[] places = [host, host.WithPath(member.Name), nested, nested.WithPath("a.txt")];
            foreach (Location place in places)
            {
                Assert.Equal(LocationCapabilities.None, fixture.Archives.GetCapabilities(place) & forbidden);
                Assert.False(fixture.Archives.TryGetWriteTarget(place, out _, out _));
            }
        }
    }

    [Fact]
    public void The_reasons_are_CAB_H_08_for_the_host_and_the_existing_one_inside()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        foreach ((string name, byte[] bytes) in new[]
                 {
                     ("host.exe", PeTestBuilder.Build(resourceCabinet: cabinet).Bytes),
                     ("package.msi", new CompoundFileTestWriter().AddStream("internal.cab", cabinet).Build()),
                 })
        {
            using var fixture = new CabProviderFixture(bytes, name);
            Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
            var member = Assert.Single(fixture.List(host).Entries);
            Location nested = fixture.Archives.GetChildLocation(host, member)!;
            Assert.Equal("Cabinets inside a program or installer package are read-only: FileCat never changes those files.",
                fixture.Archives.ReadOnlyReason(host));
            Assert.Equal("Archives inside other archives are read-only.", fixture.Archives.ReadOnlyReason(nested));
            // F7 inside the embedded cabinet gives the cabinet reason (CAB-OP-08), as in every other cabinet.
            Assert.Equal(CabTexts.NoEmptyFolder, fixture.Archives.ExplainUnavailable(nested, LocationCapabilities.CreateDirectory).ToString());
        }
    }

    [Fact]
    public void The_host_kind_has_no_write_profile_and_no_format_maps_to_it()
    {
        using var fixture = new CabProviderFixture(PeTestBuilder.Build(resourceCabinet: CabFixtures.B0().Build()).Bytes, "host.exe");
        Location host = ArchiveProvider.ForFile(fixture.Path, ArchiveKind.EmbeddedCabinets);
        Assert.False(fixture.Archives.TryGetWriteTarget(host, out _, out _));
        Assert.Equal(LocationCapabilities.None,
            fixture.Archives.GetCapabilities(host) & LocationCapabilities.TransferTarget);
    }
}
