using System.Collections.Concurrent;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Core.Tests;

public sealed class ArchiveVolumeRediscoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void RAR_volume_sets_are_rediscovered_exactly_as_before()
    {
        // The texts the RAR path gives on the baseline commit (before the CAB work generalized rediscovery, TESTS.md
        // ArchiveVolumeRediscoveryTests): a listing that a removed or added volume or a replaced one refuses to reuse, and
        // the warning of the listing made anew.
        const string SetChanged = "The set of archive volumes changed since its catalog was built.";
        const string VolumeChanged = "An archive volume changed since its catalog was built.";
        const string MissingVolumes = "Some volumes of this archive are missing; members that continue in them cannot be extracted.";
        using var directory = new TempDir();
        string Part(int number) => Path.Combine(directory.Path, $"Rar5.multi.part{number:00}.rar");
        static string Fixture(int number) => Path.Combine(AppContext.BaseDirectory, "TestData", "Archives", $"Rar5.multi.part{number:00}.rar");
        for (int number = 1; number <= 6; number++) File.Copy(Fixture(number), Part(number));
        string archive = PathUtil.WithDiskCase(Part(1));

        var providers = new ProviderRegistry();
        string scratch = Path.Combine(directory.Path, "scratch");
        var archives = new ArchiveProvider(scratch, providers);
        var zip = new ZipProvider(scratch) { OtherArchives = archives };
        providers.Register(archives);
        providers.Register(zip);
        providers.Register(new LocalFileSystemProvider { ContainerDetector = new ContainerDetectors(zip, archives) });
        var files = new IdentityAwareTestFiles();
        int opened = 0;
        archives.GetSourceIdentity = files.GetFileIdentity;
        archives.GetOpenedSourceIdentity = handle =>
        {
            Interlocked.Increment(ref opened);
            return files.GetHandleIdentity(handle);
        };
        var cache = (ConcurrentDictionary<string, ArchiveIndex>)typeof(ArchiveProvider)
            .GetField("_cache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(archives)!;
        var members = new ProviderArchiveMembers(providers);
        try
        {
            List<string> Listed()
            {
                var warnings = new List<string>();
                var items = members.List(archive, text => warnings.Add(text.ToString()), Ct).ToList();
                Assert.Equal(3, items.Count(item => !item.IsContainer));
                // Every folder of the archive that Find lists reports the archive's warnings again.
                var distinct = warnings.Distinct(StringComparer.Ordinal).ToList();
                Assert.Equal((1 + items.Count(item => item.IsContainer)) * distinct.Count, warnings.Count);
                return distinct;
            }

            Assert.Empty(Listed());
            var index = Assert.Single(cache.Values);
            int opens = opened;
            Assert.True(opens >= 6);
            Assert.True(index.CanReuse);
            index.VerifyVolumePaths();
            Assert.Empty(Listed());
            Assert.Equal(opens, opened);

            // Removing a volume.
            File.Delete(Part(3));
            Assert.Equal(SetChanged, Assert.Throws<IOException>(index.VerifyVolumePaths).Message);
            Assert.Equal([MissingVolumes], Listed());
            Assert.True(opened > opens);
            index = Assert.Single(cache.Values);
            opens = opened;

            // Adding one.
            File.Copy(Fixture(3), Part(3));
            Assert.Equal(SetChanged, Assert.Throws<IOException>(index.VerifyVolumePaths).Message);
            Assert.Empty(Listed());
            Assert.True(opened > opens);
            index = Assert.Single(cache.Values);
            opens = opened;

            // Replacing one: another file under the same name, with the same bytes.
            File.Delete(Part(2));
            File.Copy(Fixture(2), Part(2));
            Assert.Equal(VolumeChanged, Assert.Throws<IOException>(index.VerifyVolumePaths).Message);
            Assert.Empty(Listed());
            Assert.True(opened > opens);
        }
        finally { archives.Release(archive); }
    }

    [Fact]
    public void A_reader_with_IVolumeRediscovery_is_asked_and_one_without_is_not()
    {
        using var ordinary = new Reader();
        using var rediscovering = new RediscoveringReader();
        foreach (var reader in new[] { ordinary, rediscovering })
        {
            using var index = ArchiveIndex.Build(reader, 32, Ct);
            index.KeepVolumes([], _ => null, reader is IVolumeRediscovery volumes ? volumes.Rediscover : null);
            index.VerifyVolumePaths();
            index.VerifyVolumePaths();
        }
        Assert.Equal(2, rediscovering.Calls);
    }

    [Fact]
    public void Rediscovered_paths_are_compared_by_the_safety_comparer_and_tokens_still_count()
    {
        using var fixture = new TempDir();
        string path = fixture.File("volume.cab");
        File.WriteAllText(path, "original");
        using var stream = ArchiveFormats.OpenShared(path);
        string token = Assert.IsType<string>(SourceChangeToken.FromHandle(stream.SafeFileHandle));
        using var index = ArchiveIndex.Build(new Reader(), stream.Length, Ct);
        string rediscovered = Path.Combine(fixture.Path, "VOLUME.CAB");
        index.KeepVolumes([new(stream, path, token, "identity")], _ => "identity", () => [rediscovered]);
        if (PathUtil.SafetyComparer.Equals(path, rediscovered))
            index.VerifyVolumePaths();
        else
            Assert.Equal("The set of archive volumes changed since its catalog was built.",
                Assert.Throws<IOException>(index.VerifyVolumePaths).Message);
        rediscovered = path;
        index.VerifyVolumePaths();
        File.AppendAllText(path, " longer");
        Assert.Equal("An archive volume changed since its catalog was built.",
            Assert.Throws<IOException>(index.VerifyVolumePaths).Message);
    }

    private class Reader : IMemberReader
    {
        public LocalizedText Format => LocalizedText.Rendered("test");
        public bool SharesCursor => false;
        public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct) => [];
        public Stream Open(int index, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class RediscoveringReader : Reader, IVolumeRediscovery
    {
        internal int Calls { get; private set; }
        public IReadOnlyList<string> Rediscover()
        {
            Calls++;
            return [];
        }
    }
}
