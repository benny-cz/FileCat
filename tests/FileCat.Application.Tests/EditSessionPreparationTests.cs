using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Edits;

namespace FileCat.Application.Tests;

public sealed class EditSessionPreparationTests
{
    [Fact]
    public void Private_creation_reads_one_source_and_reuses_the_record_after_the_mutation_owner_is_held()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-edit-preparation-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new EditSessionStore(root, new PortableFileOperations());
            var provider = new ContentProvider();
            int admissions = 0, releases = 0, creations = 0;
            EditPreparationResult Prepare() => EditSessionPreparation.Prepare(provider,
                () => store.FindRemote("qa", "/notes.txt"),
                (source, stop) =>
                {
                    creations++;
                    return store.CreateRemoteFrom("qa", "Test server", "/notes.txt", source, default!, null, stop);
                },
                () => { admissions++; return new CallbackOwner(() => releases++); },
                () => { }, CancellationToken.None);

            var first = Prepare();
            Assert.True(first.Created);
            Assert.Equal("private edit\n", File.ReadAllText(first.Session.WorkingPath));
            Assert.Throws<ObjectDisposedException>(() => provider.LastSource!.Read(0, new byte[1]));
            Assert.Equal(1, admissions);
            Assert.Equal(1, releases);
            Assert.Equal(1, creations);

            var second = Prepare();
            Assert.False(second.Created);
            Assert.Equal(first.Session.Id, second.Session.Id);
            Assert.Equal(1, admissions);
            Assert.Equal(1, creations);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void A_stopped_preparation_disposes_the_source_and_mutation_owner_before_publishing_a_session()
    {
        var provider = new ContentProvider();
        int checks = 0, releases = 0;
        Assert.Throws<OperationCanceledException>(() => EditSessionPreparation.Prepare(provider, () => null,
            (source, stop) =>
            {
                using var content = source.OpenContent(default!)!;
                content.Read(0, new byte[1]);
                return new EditSessionRecord { Id = "unreachable" };
            },
            () => new CallbackOwner(() => releases++),
            () => { if (++checks == 6) throw new OperationCanceledException(); }, CancellationToken.None));
        Assert.Equal(1, releases);
        Assert.NotNull(provider.LastSource);
        Assert.Throws<ObjectDisposedException>(() => provider.LastSource!.Read(0, new byte[1]));
    }

    [Fact]
    public void A_discard_uses_the_confirmed_hash_and_keeps_a_working_copy_that_changed_during_confirmation()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-edit-discard-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new EditSessionStore(root, new PortableFileOperations());
            using var source = new MemoryContentSource("notes.txt", "base\n"u8.ToArray());
            var session = store.CreateRemote("qa", "Test server", "/notes.txt", source, source.GetRevision()!.Value,
                null, TestContext.Current.CancellationToken);
            var local = new LocalFileSystemProvider();
            var draft = new EditDiscardReview(session, store.ReviewWorking(session, local));
            File.WriteAllText(session.WorkingPath, "new editor save\n");
            Assert.Null(draft.Execute(store, local, stop: TestContext.Current.CancellationToken));
            Assert.Equal("new editor save\n", File.ReadAllText(session.WorkingPath));
            Assert.Single(store.LoadAll());

            var current = new EditDiscardReview(session, store.ReviewWorking(session, local));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Assert.Throws<OperationCanceledException>(() => current.Execute(store, local, stop: canceled.Token));
            Assert.True(File.Exists(session.WorkingPath));
            Assert.True(current.Execute(store, local, stop: TestContext.Current.CancellationToken)!.Complete);
            Assert.False(File.Exists(session.WorkingPath));
            Assert.Empty(store.LoadAll());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class CallbackOwner(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    private sealed class ContentProvider : ResourceProvider
    {
        internal MemoryContentSource? LastSource;
        public override string Scheme => "test";
        public override string GetDisplayPath(Location location) => location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location location, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.ReadContent;
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.CompletedTask;
        public override IContentSource OpenContent(ItemRef item) => LastSource = new MemoryContentSource("notes.txt", "private edit\n"u8.ToArray());
    }
}
