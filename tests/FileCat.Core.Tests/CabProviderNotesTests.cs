using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §2.26 (WP-W7): the provider reports CAB-N-06w in place of CAB-N-06 for a signed cabinet it would let the user
/// change, and CAB-N-06 for every other signed cabinet (<c>UI_TEXT.md</c> §3).
/// </summary>
public sealed class CabProviderNotesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Signed => CabUiText.Text("CAB-N-06");
    private static string Writable => CabUiText.Text("CAB-N-06w");

    [Fact]
    public void A_signed_cabinet_that_can_be_changed_gets_CAB_N_06w_and_any_other_CAB_N_06()
    {
        // S:structural with a composed route: the provider grants TransferTarget and its sink receives CAB-N-06w alone.
        byte[] structural = CabFixtures.Signed();
        using (var holder = new CabProviderFixture(structural))
        {
            holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
            var sink = holder.List(holder.Root);
            Assert.True(holder.Archives.GetCapabilities(holder.Root).HasFlag(LocationCapabilities.TransferTarget));
            Assert.Equal([(true, Writable)], sink.Reports);
            // The index the provider listed, and a reader and an index of the same bytes, still hold CAB-N-06: the provider
            // substitutes the text as it reports.
            var cache = (ConcurrentDictionary<string, ArchiveIndex>)typeof(ArchiveProvider)
                .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(holder.Archives)!;
            Assert.Equal([Signed], Assert.Single(cache.Values, index => index.ContainerLocation == holder.Root).Notes.Shown());
            var reader = CabReader.Open("x.cab", new CabMemoryFiles(structural), Ct);
            using var built = ArchiveIndex.Build(reader, structural.Length, Ct);
            Assert.Equal([Signed], reader.Notes.Shown());
            Assert.Equal([Signed], built.Notes.Shown());
        }

        // Without a route, the same cabinet: CAB-N-06.
        using (var holder = new CabProviderFixture(structural))
        {
            Assert.Equal([(true, Signed)], holder.List(holder.Root).Reports);
            Assert.False(holder.Archives.GetCapabilities(holder.Root).HasFlag(LocationCapabilities.TransferTarget));
        }

        foreach (bool route in new[] { true, false })
        {
            // A signed cabinet that is a set member: B:set-notes, listed through its first cabinet (CAB-RO-01).
            byte[][] set = CabFixtures.SetNotes("set-notes");
            using (var holder = new CabProviderFixture(set[0], name: "set-notes.1.cab"))
            {
                File.WriteAllBytes(holder.FileAt("set-notes.2.cab"), set[1]);
                if (route) holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
                var sink = holder.List(holder.Root);
                Assert.Equal([CabUiText.Fill("CAB-N-01", [new("count", 2)]), CabUiText.Text("CAB-N-03"), CabUiText.Text("CAB-N-05"), Signed],
                    sink.Notes);
                Assert.Empty(sink.Issues);
                ReadOnly(holder, holder.Root, route, CabUiText.Text("CAB-RO-01"));
            }

            // A signed cabinet nested in a ZIP: read through a private spool, which an ordinary FileCat has.
            using (ProcessAuthorityScopes.Ordinary())
            using (var holder = new CabProviderFixture(CabFixtures.B0().Build()))
            {
                if (route) holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
                string zip = holder.FileAt("outer.zip");
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                using (var entry = archive.CreateEntry("inner.cab").Open())
                    entry.Write(structural);
                var outer = ZipProvider.ForFile(zip);
                var nested = holder.Zip.GetChildLocation(outer, Assert.Single(holder.List(outer).Entries))!;
                Assert.Equal(Schemes.Archive, nested.Scheme);
                Assert.Equal([(true, Signed)], holder.List(nested).Reports);
                ReadOnly(holder, nested, route, "Archives inside other archives are read-only.");
            }

            // A signed cabinet whose listing has a write refusal: R:ro14a (CAB-RO-14).
            byte[] ro14a = CabRefusalFixtures.All().Single(row => row.Name == "R:ro14a").Bytes;
            using (var holder = new CabProviderFixture(ro14a))
            {
                if (route) holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
                var sink = holder.List(holder.Root);
                Assert.Contains(Signed, sink.Notes);
                Assert.DoesNotContain(Writable, sink.Notes);
                ReadOnly(holder, holder.Root, route, CabUiText.Text("CAB-RO-14"));
            }
        }
    }

    /// <summary>The provider grants no TransferTarget there; with a route, it says why with <paramref name="reason"/>.</summary>
    private static void ReadOnly(CabProviderFixture holder, Location location, bool route, string reason)
    {
        Assert.False(holder.Archives.GetCapabilities(location).HasFlag(LocationCapabilities.TransferTarget));
        if (route)
            Assert.StartsWith(reason, holder.Archives.ExplainUnavailable(location, LocationCapabilities.TransferTarget).ToString(), StringComparison.Ordinal);
    }
}
