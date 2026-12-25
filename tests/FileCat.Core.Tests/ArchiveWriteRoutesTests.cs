using FileCat.Core.Archives;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

// Plan §16.1/§16.3: production registers only qualified format/runtime/filesystem routes, each with its evidence.
public sealed class ArchiveWriteRoutesTests
{
    private static readonly ArchiveWriteRoutes.Route[] Example =
    [
        new(ArchiveWriteFormat.Tar, "win-x64", "NTFS", "evidence-a"),
        new(ArchiveWriteFormat.TarGzip, "linux-x64", "ext4", "evidence-b"),
    ];

    [Fact]
    public void This_build_lists_exactly_the_owner_s_routes()
    {
        // The owner's route decision of 12 November 2026, listed after the final independent review closed (ledger row 14),
        // for the ten formats, which cite their requalification on the CAB release candidate ("/r2"); then CAB on each
        // runtime the owner's CAB route decision of 2 December 2026 lists (ROUTE_DECISION.md: all three), citing that
        // route's own qualification ("/cab"). Adding or removing a route is a reviewed release decision: this list changes
        // with it, never as a side effect.
        ArchiveWriteFormat[] formats =
        [
            ArchiveWriteFormat.Zip, ArchiveWriteFormat.Tar, ArchiveWriteFormat.TarGzip, ArchiveWriteFormat.TarBzip2, ArchiveWriteFormat.TarZstd,
            ArchiveWriteFormat.SevenZip, ArchiveWriteFormat.Gzip, ArchiveWriteFormat.Bzip2, ArchiveWriteFormat.Zstd, ArchiveWriteFormat.Rar5,
        ];
        (string Runtime, string FileSystem, string Evidence)[] runtimes =
            [("win-x64", "NTFS", "AWQ-win-x64-NTFS"), ("linux-x64", "ext4", "AWQ-linux-x64-ext4"), ("osx-arm64", "apfs", "AWQ-osx-arm64-apfs")];
        var expected = runtimes.SelectMany(runtime => formats.Select(format =>
                new ArchiveWriteRoutes.Route(format, runtime.Runtime, runtime.FileSystem, runtime.Evidence + "/r2"))
            .Append(new ArchiveWriteRoutes.Route(ArchiveWriteFormat.Cab, runtime.Runtime, runtime.FileSystem, runtime.Evidence + "/cab")))
            .ToArray();
        Assert.Equal(33, expected.Length);
        Assert.Equal(expected, ArchiveWriteRoutes.Qualified);

        // Elsewhere ordinary startup composes nothing and asks nothing.
        foreach (string runtime in new[] { "win-arm64", "linux-arm64", "osx-x64", "linux-musl-x64" })
            Assert.Null(ArchiveWriteRoutes.Compose(ArchiveWriteRoutes.Qualified, runtime, _ => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException()));
        // A listed runtime registers eleven formats in that order, the ten and then CAB, each admitted only on its own file
        // system.
        foreach (var runtime in runtimes)
        {
            var created = new List<ArchiveWriteFormat>();
            Assert.NotNull(ArchiveWriteRoutes.Compose(ArchiveWriteRoutes.Qualified, runtime.Runtime,
                format => { created.Add(format); return new Ready(format); }, _ => throw new InvalidOperationException()));
            Assert.Equal([.. formats, ArchiveWriteFormat.Cab], created);
            Assert.Equal(ArchiveWriteRouteRefusal.None, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Rar5, runtime.Runtime, runtime.FileSystem));
            Assert.Equal(ArchiveWriteRouteRefusal.None, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, runtime.Runtime, runtime.FileSystem));
        }
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Zip, "win-x64", "FAT32"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Zip, "win-x64", "ReFS"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Tar, "linux-x64", "btrfs"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Tar, "linux-x64", "fuse.FileCat-1.0.0-x86_64.AppImage"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.SevenZip, "osx-arm64", "hfs"));
        Assert.Equal(ArchiveWriteRouteRefusal.RuntimeNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Zip, "win-arm64", "NTFS"));
        // CAB is refused wherever the ten formats are: other file systems, the mounted AppImage, unlisted runtimes.
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "win-x64", "FAT32"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "win-x64", "ReFS"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "linux-x64", "fuse.FileCat-1.0.0-x86_64.AppImage"));
        Assert.Equal(ArchiveWriteRouteRefusal.FileSystemNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "osx-arm64", "hfs"));
        Assert.Equal(ArchiveWriteRouteRefusal.RuntimeNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "win-arm64", "NTFS"));
        Assert.Equal(ArchiveWriteRouteRefusal.RuntimeNotQualified, ArchiveWriteRoutes.Check(ArchiveWriteRoutes.Qualified, ArchiveWriteFormat.Cab, "linux-arm64", "ext4"));
    }

    [Theory]
    [InlineData(ArchiveWriteFormat.Tar, "win-x64", "NTFS", ArchiveWriteRouteRefusal.None)]
    [InlineData(ArchiveWriteFormat.Tar, "win-x64", "ntfs", ArchiveWriteRouteRefusal.None)]
    [InlineData(ArchiveWriteFormat.Tar, "win-x64", "FAT32", ArchiveWriteRouteRefusal.FileSystemNotQualified)]
    [InlineData(ArchiveWriteFormat.Tar, "win-x64", null, ArchiveWriteRouteRefusal.FileSystemNotQualified)]
    [InlineData(ArchiveWriteFormat.Tar, "linux-x64", "ext4", ArchiveWriteRouteRefusal.RuntimeNotQualified)]
    [InlineData(ArchiveWriteFormat.Gzip, "win-x64", "NTFS", ArchiveWriteRouteRefusal.FormatNotQualified)]
    public void Each_refusal_is_typed_and_has_its_own_reason(ArchiveWriteFormat format, string runtime, string? fileSystem, ArchiveWriteRouteRefusal expected)
    {
        var refusal = ArchiveWriteRoutes.Check(Example, format, runtime, fileSystem);
        Assert.Equal(expected, refusal);
        if (refusal != ArchiveWriteRouteRefusal.None) Assert.EndsWith(".", ArchiveWriteRoutes.Reason(refusal));
    }

    [Fact]
    public void Only_the_runtime_s_qualified_formats_register_and_each_admits_only_its_filesystems()
    {
        // Native absolute paths on every test platform: only the folder's file system decides.
        string ntfs = Path.Combine(Path.GetTempPath(), "ntfs-volume"), stick = Path.Combine(Path.GetTempPath(), "fat-stick");
        var created = new List<ArchiveWriteFormat>(); var asked = new List<string>();
        var backends = ArchiveWriteRoutes.Compose(Example, "win-x64", format => { created.Add(format); return new Ready(format); },
            folder => { asked.Add(folder); return folder == ntfs ? "NTFS" : "FAT32"; });
        Assert.NotNull(backends); Assert.Equal(new[] { ArchiveWriteFormat.Tar }, created);
        Assert.True(backends.Availability(Plan(ArchiveWriteFormat.Tar, Path.Combine(ntfs, "a.tar"))).Available);
        var refused = backends.Availability(Plan(ArchiveWriteFormat.Tar, Path.Combine(stick, "a.tar")));
        Assert.False(refused.Available); Assert.Equal(ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.FileSystemNotQualified), refused.Reason);
        Assert.Same(ArchiveJobAvailability.Unqualified, backends.Availability(Plan(ArchiveWriteFormat.TarGzip, Path.Combine(ntfs, "a.tar.gz"))));
        Assert.Equal(new[] { ntfs, stick }, asked);
        // A relative path has no known folder: its file system is unknown, never guessed from the working directory.
        var relative = backends.Availability(Plan(ArchiveWriteFormat.Tar, "a.tar"));
        Assert.False(relative.Available); Assert.Equal(ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.FileSystemNotQualified), relative.Reason);
        Assert.Equal(2, asked.Count);
    }

    // ZIP design, Interface (review finding of 12 November 2026): a composed route covers its runtime's qualified
    // filesystems whether or not its worker can run now. Where it covers a ZIP, the ZIP is changed through the worker or
    // refused with the worker's reason (an AppImage, a framework-dependent build), never through the old route.
    [Fact]
    public void A_route_covers_its_qualified_filesystems_whether_or_not_its_worker_can_run()
    {
        string ntfs = Path.Combine(Path.GetTempPath(), "ntfs-volume"), stick = Path.Combine(Path.GetTempPath(), "fat-stick");
        ArchiveWriteRoutes.Route[] routes = [new(ArchiveWriteFormat.Zip, "linux-x64", "ext4", "evidence-zip")];
        const string why = "Archive writing is not available from the AppImage.";
        var backends = ArchiveWriteRoutes.Compose(routes, "linux-x64", format => new Refusing(format, why), folder => folder == ntfs ? "ext4" : "vfat")!;
        var covered = Plan(ArchiveWriteFormat.Zip, Path.Combine(ntfs, "a.zip"));
        Assert.True(backends.Covers(covered));
        Assert.Equal(new ArchiveJobAvailability(false, LocalizedText.Rendered(why)), backends.Availability(covered));
        Assert.False(backends.Covers(Plan(ArchiveWriteFormat.Zip, Path.Combine(stick, "a.zip"))));
        Assert.False(backends.Covers(Plan(ArchiveWriteFormat.Zip, "a.zip")));
        Assert.False(backends.Covers(Plan(ArchiveWriteFormat.Tar, Path.Combine(ntfs, "a.tar"))));
        Assert.False(backends.Covers(new ArchivePlan(Path.Combine(ntfs, "a.zip"), null, [])));
        Assert.False(ArchiveJobBackends.Empty.Covers(covered));
    }

    // Listing review of 12 November 2026: where the writer cannot write a target at all (a folder reached through a link or
    // cloud sync, an archive with other hard links, an elevated process), the route does not cover it: a ZIP keeps its old
    // route, and the other formats say why before anything starts. The file system is checked first; a target on another
    // one, a network drive among them, is never probed.
    [Fact]
    public void A_target_its_writer_cannot_write_is_not_covered_and_says_why()
    {
        string ntfs = Path.Combine(Path.GetTempPath(), "ntfs-volume"), share = Path.Combine(Path.GetTempPath(), "mapped-share");
        string linked = Path.Combine(ntfs, "OneDrive", "a.zip"), plain = Path.Combine(ntfs, "a.zip");
        const string why = "Archive writing is not available in this folder (test).";
        ArchiveWriteRoutes.Route[] routes = [new(ArchiveWriteFormat.Zip, "win-x64", "NTFS", "evidence"), new(ArchiveWriteFormat.Tar, "win-x64", "NTFS", "evidence")];
        var probed = new List<string>();
        var backends = ArchiveWriteRoutes.Compose(routes, "win-x64", format => new Ready(format), folder => folder.StartsWith(ntfs, StringComparison.Ordinal) ? "NTFS" : null,
            path => { probed.Add(path); return path == linked || path == Path.ChangeExtension(linked, ".tar") ? LocalizedText.Rendered(why) : null; })!;
        Assert.False(backends.Covers(Plan(ArchiveWriteFormat.Zip, linked)));
        Assert.Equal(new ArchiveJobAvailability(false, LocalizedText.Rendered(why)), backends.Availability(Plan(ArchiveWriteFormat.Tar, Path.ChangeExtension(linked, ".tar"))));
        Assert.True(backends.Covers(Plan(ArchiveWriteFormat.Zip, plain)));
        Assert.True(backends.Availability(Plan(ArchiveWriteFormat.Tar, Path.ChangeExtension(plain, ".tar"))).Available);
        int asked = probed.Count;
        Assert.False(backends.Covers(Plan(ArchiveWriteFormat.Zip, Path.Combine(share, "a.zip"))));
        Assert.Equal(ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.FileSystemNotQualified),
            backends.Availability(Plan(ArchiveWriteFormat.Tar, Path.Combine(share, "a.tar"))).Reason);
        Assert.Equal(asked, probed.Count);
    }

    private static ArchivePlan Plan(ArchiveWriteFormat format, string path) => new(path, null, [], Profile: new(format));

    private sealed class Ready(ArchiveWriteFormat format) : IArchiveJobBackend
    {
        public ArchiveWriteFormat Format => format;
        public ArchiveJobAvailability Availability(ArchivePlan plan) => ArchiveJobAvailability.Ready;
        public void Execute(ArchiveJobExecution execution) => throw new InvalidOperationException("Not executed in this test.");
    }

    private sealed class Refusing(ArchiveWriteFormat format, string reason) : IArchiveJobBackend
    {
        public ArchiveWriteFormat Format => format;
        public ArchiveJobAvailability Availability(ArchivePlan plan) => new(false, LocalizedText.Rendered(reason));
        public void Execute(ArchiveJobExecution execution) => throw new InvalidOperationException("Not executed in this test.");
    }
}
