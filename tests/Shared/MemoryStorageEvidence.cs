using FileCat.Core.Jobs;

namespace FileCat.Tests;

/// <summary>
/// A storage change's journal with the reports and acknowledgments beside it, all in memory. It checks that its owner holds it
/// during every step, that one artifact is open at a time, and that a published name is never used twice.
/// </summary>
internal sealed class MemoryStorageEvidence(byte[] journal, string leaf) : StorageReviewEvidence
{
    /// <summary>One file of the store.</summary>
    internal sealed class Blob(byte[] bytes)
    {
        internal string Identity = Guid.NewGuid().ToString("N");
        internal MemoryStream Bytes = Make(bytes);
        internal void Replace(byte[] bytes) { Bytes.Dispose(); Bytes = Make(bytes); }
        private static MemoryStream Make(byte[] bytes) { var value = new MemoryStream(); value.Write(bytes); value.Position = 0; return value; }
    }

    private readonly Blob _journal = new(journal);
    internal readonly Dictionary<string, Blob> Files = new(StringComparer.Ordinal);
    internal readonly List<string> Events = [], Opened = [];
    /// <summary>Called at every step, for a test that stops at one.</summary>
    internal Action<string>? At { get; set; }
    internal bool Owned = true, JournalDeleted;
    internal int Created, OpenArtifacts, MaximumOpenArtifacts;
    internal override string DirectoryIdentity => "private-directory-identity";
    internal override string JournalLeaf => leaf;
    internal override string JournalIdentity => _journal.Identity;
    internal override Stream Journal => _journal.Bytes;
    internal override bool IsOwned => Owned && !JournalDeleted;
    private void Event(string phase) { Assert.True(Owned); Events.Add(phase + " owned"); At?.Invoke(phase); }
    internal override IReadOnlyList<StorageReviewArtifactInfo> Artifacts(Guid association, int maximum, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); return Files.Select(p => new StorageReviewArtifactInfo(p.Key, p.Value.Identity, p.Value.Bytes.Length)).Take(maximum + 1).ToArray(); }
    internal override StorageReviewArtifact OpenArtifact(StorageReviewArtifactInfo expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Opened.Add(expected.Leaf);
        if (!Files.TryGetValue(expected.Leaf, out var blob) || blob.Identity != expected.Identity || blob.Bytes.Length != expected.ByteLength) throw new IOException("Artifact identity/length mismatch.");
        blob.Bytes.Position = 0; return Open(expected.Leaf, blob);
    }
    internal override StorageReviewArtifact CreateArtifact(string temporaryLeaf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.True(StorageReviewNames.TryParse(temporaryLeaf, out _, out var kind, out _, out var temporary)); Assert.True(temporary);
        Event("create-" + kind); var blob = new Blob([]); Files.Add(temporaryLeaf, blob); Created++; return Open(temporaryLeaf, blob);
    }
    private Artifact Open(string name, Blob blob)
    { OpenArtifacts++; MaximumOpenArtifacts = Math.Max(MaximumOpenArtifacts, OpenArtifacts); Assert.Equal(1, OpenArtifacts); return new(this, name, blob); }
    internal override void PublishNew(StorageReviewArtifact artifact, string publishedLeaf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var owned = Assert.IsType<Artifact>(artifact);
        Assert.True(StorageReviewNames.TryParse(publishedLeaf, out _, out var kind, out _, out var temporary)); Assert.False(temporary);
        Event("publish-" + kind); Assert.False(Files.ContainsKey(publishedLeaf)); Files.Add(publishedLeaf, owned.Blob); Files.Remove(owned.Name); owned.Name = publishedLeaf;
        Event("published-" + kind);
    }
    internal override void DeleteArtifact(StorageReviewArtifact artifact, StorageEvidenceVersion expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Event("delete-artifact");
        Assert.Equal(expected, JournalRecovery.InspectStorageEvidence(artifact.Stream, () => artifact.Identity, ct));
        Assert.True(Files.Remove(artifact.Leaf));
    }
    internal override void DeleteJournal(StorageEvidenceVersion expected, CancellationToken ct)
    { Event("delete-journal"); Assert.Equal(expected, JournalRecovery.InspectStorageEvidence(Journal, () => JournalIdentity, ct)); JournalDeleted = true; }
    public override void Dispose() { Owned = false; _journal.Bytes.Dispose(); foreach (var blob in Files.Values) blob.Bytes.Dispose(); }
    private sealed class Artifact(MemoryStorageEvidence owner, string name, Blob blob) : StorageReviewArtifact
    {
        internal string Name = name;
        internal Blob Blob => blob;
        private bool _closed;
        internal override string Leaf => Name;
        internal override string Identity => blob.Identity;
        internal override Stream Stream => blob.Bytes;
        internal override void FlushDurable(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Assert.True(StorageReviewNames.TryParse(Name, out _, out var kind, out _, out _)); owner.Event("flush-" + kind); }
        public override void Dispose() { if (!_closed) { _closed = true; owner.OpenArtifacts--; } }
    }
}
