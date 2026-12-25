using System.IO.Compression;
using FileCat.Core.Archives;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §2.27 (WP-W8), plan §5.8.4: <see cref="IArchiveFolderRecovery"/> names the nearest folder that the archive's
/// complete index still has, for a folder that index no longer has, through the cabinet provider and the ZIP provider.
/// </summary>
public sealed class ArchiveVanishedFolderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The files this test adds to <c>B1</c> and to the ZIP: a/b/c holds one, a/b another, a a third.</summary>
    private static readonly string[] Added = ["a/b/c/deep.txt", "a/b/other.txt", "a/keep.txt"];

    /// <summary>The members of <c>B1</c>, which the ZIP holds as well.</summary>
    private static readonly string[] B1Members =
        ["m/one.txt", "m/two.txt", "m/three.txt", "l/one.bin", "l/two.bin", "s/one.txt", "s/two.txt"];

    [Fact]
    public void NearestExistingFolder_is_the_longest_prefix_the_index_still_has()
    {
        // A cabinet: B1 with the added files in a CAB folder of their own.
        using var holder = new CabProviderFixture(Cabinet(Added));
        Check(holder, holder.Archives, holder.Root, remaining => File.WriteAllBytes(holder.Path, Cabinet(remaining)));

        // A ZIP, through the separate ZIP provider.
        string zip = holder.FileAt("folders.zip");
        File.WriteAllBytes(zip, Zip(Added));
        Check(holder, holder.Zip, ZipProvider.ForFile(zip), remaining => File.WriteAllBytes(zip, Zip(remaining)));

        // An index that is not complete names no folder: the ordinary refresh warning stays.
        using var damaged = new CabProviderFixture(CabFixtures.TableCut());
        Assert.Null(damaged.Archives.TryNearestExistingFolder(damaged.Root.WithPath("gone"), Ct));
    }

    /// <param name="rewrite">Writes the archive again with <c>B1</c>'s members and the given ones of <see cref="Added"/>.</param>
    private static void Check(CabProviderFixture holder, IArchiveFolderRecovery recovery, Location root, Action<string[]> rewrite)
    {
        var c = root.WithPath("a/b/c");
        Assert.Equal("deep.txt", Assert.Single(holder.List(c).Entries, row => row.Kind != EntryKind.Parent).Name);
        // A folder that exists: nothing vanished, so no folder is named, and a tab neither moves nor shows CAB-N-09.
        foreach (string folder in new[] { "a/b/c", "a/b", "a", "s" })
            Assert.Null(recovery.TryNearestExistingFolder(root.WithPath(folder), Ct));
        Assert.Null(recovery.TryNearestExistingFolder(root, Ct));

        // The last files below a/b removed: a.
        rewrite(["a/keep.txt"]);
        Assert.Equal(root.WithPath("a"), recovery.TryNearestExistingFolder(c, Ct));
        Assert.Equal(root.WithPath("a"), recovery.TryNearestExistingFolder(root.WithPath("a/b"), Ct));
        Assert.Null(recovery.TryNearestExistingFolder(root.WithPath("a"), Ct));

        // Nothing of a left: the root.
        rewrite([]);
        Assert.Equal(root, recovery.TryNearestExistingFolder(c, Ct));
        Assert.Equal(root, recovery.TryNearestExistingFolder(root.WithPath("a"), Ct));
        Assert.Null(recovery.TryNearestExistingFolder(root.WithPath("s"), Ct));
        Assert.Equal(["l", "m", "s"], holder.List(root).Entries.Where(row => row.Kind != EntryKind.Parent)
            .Select(row => row.Name).Order(StringComparer.Ordinal));
    }

    private static byte[] Cabinet(string[] added)
    {
        var builder = CabFixtures.B1();
        if (added.Length == 0) return builder.Build();
        builder.AddFolder(0, Block.Stored(added.Select((_, i) => (byte)(i + 1)).ToArray()));
        for (int i = 0; i < added.Length; i++) builder.AddFile(added[i].Replace('/', '\\'), 3, (uint)i, 1);
        return builder.Build();
    }

    private static byte[] Zip(string[] added)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string member in B1Members.Concat(added))
            {
                using var content = zip.CreateEntry(member).Open();
                content.WriteByte(1);
            }
        return bytes.ToArray();
    }
}
