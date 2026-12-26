using System.Runtime.CompilerServices;
using FileCat.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// What a CAB reader keeps for its CAB folders (plan §5.2.1), measured on the whole heap: these cases run alone, as any
/// test running alongside would be measured too.
/// </summary>
[Collection(nameof(AllocationMeasured))]
public sealed class CabLayoutMemoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_reader_keeps_at_most_its_estimate_and_the_archive_index_counts_it()
    {
        // The most CAB folders one cabinet holds, without data, and one empty file.
        const int Folders = 65535;
        var builder = new CabTestBuilder();
        for (int i = 0; i < Folders; i++) builder.AddFolder(0);
        byte[] bytes = builder.AddFile("one.txt", 0, 0, 0).Build();
        var files = new CabMemoryFiles(bytes);

        long before = Held();
        var reader = CabReader.Open("x.cab", files, Ct);
        long kept = Held() - before;
        long estimate = reader.RetainedBytes;
        long tables = reader.PrimaryVolume.Header.TableBytes;
        Assert.Equal(Folders, reader.Layout.FolderCount);
        Assert.Equal(Folders, reader.Layout.RunCount);
        reader.Dispose();
        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"{Folders:N0} CAB folders: the heap keeps {kept:N0} bytes, the estimate is {estimate:N0}, the tables {tables:N0}."));

        // The estimate covers what the heap keeps (1 MiB for what the runtime allocates on the side) ...
        Assert.True(kept <= estimate + (1 << 20),
            FormattableString.Invariant($"The reader keeps {kept:N0} bytes, its estimate is {estimate:N0}."));
        // ... and stays within the statement: the tables as stored, 24 bytes for each CAB folder entry and, for the
        // layout, one logical CAB folder object, its reference and one run of each (48 + 8 + 32 bytes), plus 64 KiB.
        long statement = tables + Folders * (24L + 48 + 8 + 32) + 40 + (64 << 10);
        Assert.True(estimate <= statement, FormattableString.Invariant($"The estimate is {estimate:N0}, the statement {statement:N0}."));

        // The sizes the plan's statement gives for a 64-bit runtime.
        Assert.Equal(32, Unsafe.SizeOf<CabPhysicalRun>());
        Assert.Equal(56, Unsafe.SizeOf<CabLogicalMember>());

        // The archive index of the same cabinet counts the reader's bytes in what the provider keeps.
        using var cabinet = new CabProviderFixture(bytes);
        Assert.Single(cabinet.List(cabinet.Root).Entries);
        Assert.True(cabinet.Archives.RetainedIndexBytes >= estimate,
            FormattableString.Invariant($"The provider counts {cabinet.Archives.RetainedIndexBytes:N0} bytes for an index whose reader keeps {estimate:N0}."));
    }

    /// <summary>
    /// The bytes of live objects after a full blocking collection, as the collector reports each generation: its size less
    /// its free space. GC.GetTotalMemory on macOS also counts the free space that the reader's growing lists leave among
    /// large objects (11,969,008 bytes there for the same 7,964,792 held), while on Windows it does not, and a compaction
    /// of the large objects does not reliably return it at once.
    /// </summary>
    private static long Held()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long live = 0;
        foreach (var generation in GC.GetGCMemoryInfo(GCKind.FullBlocking).GenerationInfo)
            live += generation.SizeAfterBytes - generation.FragmentationAfterBytes;
        return live;
    }
}
