using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

/// <summary>A reviewed root as the scope count reads it: only its path and kind.</summary>
internal sealed class StorageCountRoot(string path, bool directory) : IStorageReviewLease
{
    public StorageTarget Target { get; } = new(ItemRef.ForFileSystemPath(path, directory ? EntryKind.Directory : EntryKind.File), path);
    public StorageObservation Observation { get; } = new(StorageObservationState.Disabled, StorageObservationState.Disabled, new(1, path), directory, null);
    public bool IsAlive => true;
    public void Dispose() { }
}

internal sealed class StorageCountSink : IStorageScopeCountSink
{
    internal long Items, Bytes;
    internal bool? Complete;
    internal readonly ManualResetEventSlim Ended = new(), Running = new(true), Waiting = new();
    public void Add(long items, long rewrittenBytes) { Interlocked.Add(ref Items, items); Interlocked.Add(ref Bytes, rewrittenBytes); }
    public void End(bool complete) { Complete = complete; Ended.Set(); }
    public void WaitWhilePaused(CancellationToken ct) { Waiting.Set(); Running.Wait(ct); }

    /// <summary>Runs one count to its end: (items, rewritten bytes, whether it completed).</summary>
    internal static (long Items, long Bytes, bool Complete) Count(StorageAction action, StorageScope scope, params (string Path, bool IsDirectory)[] roots)
    {
        var sink = new StorageCountSink();
        using (new WindowsStorageTransforms().StartScopeCount([.. roots.Select(root => new StorageCountRoot(root.Path, root.IsDirectory))], action, scope, sink))
            Assert.True(sink.Ended.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        return (Interlocked.Read(ref sink.Items), Interlocked.Read(ref sink.Bytes), sink.Complete == true);
    }
}

/// <summary>
/// The advisory scope count behind a storage job's time estimate (plan §6.4.1, amended 2026-12-08): it lists what the
/// engine's held walk will reach, measures the bytes the action rewrites by the engine's own rule, and decides nothing.
/// </summary>
public sealed class WindowsStorageScopeCountTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(StorageAction.Compress, 0x20u, 100L, 100L)]
    [InlineData(StorageAction.Compress, 0x800u, 100L, 0L)] // already compressed
    [InlineData(StorageAction.Compress, 0x4000u, 100L, 0L)] // EFS: refused for compression
    [InlineData(StorageAction.Compress, 0x21u, 100L, 0L)] // read-only: its attributes are never cleared
    [InlineData(StorageAction.Compress, 0x24u, 100L, 0L)] // System
    [InlineData(StorageAction.Compress, 0x420u, 100L, 0L)] // reparse point
    [InlineData(StorageAction.Compress, 0x400020u, 100L, 0L)] // recalled from the cloud on access
    [InlineData(StorageAction.Compress, 0x1020u, 100L, 0L)] // offline
    [InlineData(StorageAction.Compress, 0x10u, 100L, 0L)] // a folder has no data to rewrite
    [InlineData(StorageAction.Compress, 0x20u, 30_000_000_001L, 0L)] // past the qualified enable limit
    [InlineData(StorageAction.Compress, 0x40020u, 100L, 100L)] // a queried 0x40000 is an EA, which refuses nothing
    [InlineData(StorageAction.Compress, 0x20u, 0L, 0L)]
    [InlineData(StorageAction.RemoveCompression, 0x820u, 100L, 100L)]
    [InlineData(StorageAction.RemoveCompression, 0x20u, 100L, 0L)]
    [InlineData(StorageAction.RemoveCompression, 0xA20u, 30_000_000_001L, 0L)] // large sparse removal is refused
    [InlineData(StorageAction.EncryptEfs, 0x20u, 100L, 100L)]
    [InlineData(StorageAction.EncryptEfs, 0x4020u, 100L, 0L)]
    [InlineData(StorageAction.DecryptEfs, 0x4020u, 100L, 100L)]
    [InlineData(StorageAction.DecryptEfs, 0x20u, 100L, 0L)]
    public void Rewrite_length_follows_the_action_and_the_engines_refusals(StorageAction action, uint attributes, long length, long expected) =>
        Assert.Equal(expected, WindowsStorageTransforms.RewriteLength(action, attributes, length));

    [Fact]
    public void The_count_lists_what_the_engine_walks_and_follows_no_reparse_point()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows storage scope counting requires Windows.");
        string temp = Directory.CreateTempSubdirectory("filecat-storage-count-").FullName;
        string? readOnly = null;
        try
        {
            string root = Directory.CreateDirectory(Path.Join(temp, "root")).FullName;
            string outside = Directory.CreateDirectory(Path.Join(temp, "outside")).FullName;
            File.WriteAllBytes(Path.Join(outside, "x.bin"), new byte[7000]);
            string a = Path.Join(root, "a.bin"); File.WriteAllBytes(a, new byte[1000]);
            readOnly = Path.Join(root, "ro.bin"); File.WriteAllBytes(readOnly, new byte[500]); File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            string sub = Directory.CreateDirectory(Path.Join(root, "sub")).FullName;
            File.WriteAllBytes(Path.Join(sub, "b.bin"), new byte[2000]);
            string deep = Directory.CreateDirectory(Path.Join(sub, "deep")).FullName;
            File.WriteAllBytes(Path.Join(deep, "c.bin"), new byte[3000]);
            var system = Directory.CreateDirectory(Path.Join(root, "sys"));
            File.WriteAllBytes(Path.Join(system.FullName, "s.bin"), new byte[9000]);
            system.Attributes |= FileAttributes.System;
            Directory.CreateSymbolicLink(Path.Join(root, "link"), outside);

            // root, a, ro, sub, b, deep, c, sys and link: the System folder and the link are single items the engine
            // refuses, so their contents are never listed; the read-only file is an item with nothing to rewrite.
            Assert.Equal((9L, 6000L, true), StorageCountSink.Count(StorageAction.Compress, StorageScope.ExistingDescendants, (root, true)));
            Assert.Equal((9L, 0L, true), StorageCountSink.Count(StorageAction.RemoveCompression, StorageScope.ExistingDescendants, (root, true)));
            // Overlapping roots are counted once, at the folder that contains them.
            Assert.Equal((9L, 6000L, true), StorageCountSink.Count(StorageAction.Compress, StorageScope.ExistingDescendants,
                (sub, true), (root.ToUpperInvariant(), true), (a, false), (root, true)));
            // Selected items only: just the items themselves.
            Assert.Equal((2L, 1000L, true), StorageCountSink.Count(StorageAction.Compress, StorageScope.SelectedItems, (root, true), (a, false)));
            // A root that is gone abandons the count: no denominator is claimed.
            Assert.Equal((0L, 0L, false), StorageCountSink.Count(StorageAction.Compress, StorageScope.ExistingDescendants, (Path.Join(temp, "gone"), true)));
        }
        finally
        {
            if (readOnly is not null && File.Exists(readOnly)) File.SetAttributes(readOnly, FileAttributes.Normal);
            Directory.Delete(temp, true);
        }
    }

    [Fact]
    public void Stopping_a_paused_count_abandons_it_at_once()
    {
        string temp = Directory.CreateTempSubdirectory("filecat-storage-count-pause-").FullName;
        try
        {
            File.WriteAllBytes(Path.Join(temp, "a.bin"), new byte[10]);
            var sink = new StorageCountSink();
            sink.Running.Reset();
            var owner = new WindowsStorageTransforms().StartScopeCount([new StorageCountRoot(temp, true)], StorageAction.Compress, StorageScope.ExistingDescendants, sink);
            Assert.NotNull(owner);
            Assert.True(sink.Waiting.Wait(TimeSpan.FromSeconds(30), Stop));
            Assert.False(sink.Ended.IsSet);
            owner.Dispose();
            Assert.True(sink.Ended.Wait(TimeSpan.FromSeconds(10), Stop));
            Assert.False(sink.Complete); Assert.Equal(0, Interlocked.Read(ref sink.Items));
        }
        finally { Directory.Delete(temp, true); }
    }
}
