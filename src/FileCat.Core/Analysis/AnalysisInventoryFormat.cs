using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>An inert inventory and its bounded import-memory reservation. No live binding is created by loading it.</summary>
public sealed class AnalysisInventory : IDisposable
{
    private sealed class State(AnalysisSnapshot snapshot, long reservation)
    {
        public AnalysisSnapshot? Snapshot = snapshot;
        public long Reservation = reservation;
        public int References = 1;
        public int Consumers;
    }
    private State? _state;
    public Guid InventoryId { get; }
    public AnalysisSnapshot Snapshot
    {
        get
        {
            var state = Volatile.Read(ref _state) ?? throw new ObjectDisposedException(nameof(AnalysisInventory));
            lock (state) return state.Snapshot ?? throw new ObjectDisposedException(nameof(AnalysisInventory));
        }
    }
    internal AnalysisInventory(Guid id, AnalysisSnapshot snapshot, long reservation)
    { InventoryId = id; _state = new(snapshot, reservation); }
    /// <summary>Retains only inert data and its import-memory reservation, never a live source or approval.</summary>
    public AnalysisSnapshotLease Retain() => Retain(Volatile.Read(ref _state) ?? throw new ObjectDisposedException(nameof(AnalysisInventory)));
    private static AnalysisSnapshotLease Retain(State state)
    {
        lock (state)
        {
            if (state.Snapshot is not { } snapshot) throw new ObjectDisposedException(nameof(AnalysisInventory));
            if (state.Consumers >= AnalysisLimits.SnapshotConsumers) throw Fault.New<InvalidOperationException>(AnalysisMsg.ThisInventoryAlreadyHasEightRetainedText);
            state.References++; state.Consumers++;
            return new(snapshot, () => Release(state, consumer: true), () => Retain(state));
        }
    }
    private static void Release(State state, bool consumer = false)
    {
        lock (state)
        {
            if (consumer) state.Consumers--;
            if (--state.References != 0) return;
            state.Snapshot = null;
            AnalysisInventoryFormat.Release(state.Reservation); state.Reservation = 0;
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _state, null) is { } state) Release(state);
    }
}

/// <summary>Schema-1 data-only JSONL codec. The caller owns destination guarding, publication and stream lifetime.</summary>
public static partial class AnalysisInventoryFormat
{
    [Technical]
    private const string Producer = "FileCat/disk-space-1";
    private const long ImportMemory = AnalysisLimits.MemoryBytes / 4;
    private static long s_importReserved;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly byte[] Lf = [(byte)'\n'];
    [Technical]
    private static readonly string[] Kinds = ["manifest", "object", "path-node", "storage-fact", "issue", "coverage"];
    internal static void Release(long bytes) => Interlocked.Add(ref s_importReserved, -bytes);
    internal static void Reserve(long bytes, ref long reservation)
    {
        while (true)
        {
            long current = Volatile.Read(ref s_importReserved);
            if (bytes > ImportMemory - current) throw Invalid(AnalysisMsg.InventoryExceedsSharedImportMemoryBudgetText);
            if (Interlocked.CompareExchange(ref s_importReserved, current + bytes, current) != current) continue;
            reservation += bytes; return;
        }
    }

    public static void Write(Stream destination, AnalysisSnapshot snapshot, Guid inventoryId, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite || inventoryId == Guid.Empty) throw Fault.New<ArgumentException>(AnalysisMsg.WritablePrivateStreamInventoryIdRequiredText);
        AnalysisValidation.Validate(snapshot, cancellation);
        CheckText(snapshot.Identity.HostProfile, snapshot.Identity.TimeZoneId);
        foreach (var r in snapshot.Roots) CheckText(r.Id, r.Scheme, r.SourceIdentity, r.TraversalBoundary, r.ConnectionIdentityReference, r.CoveredByRootId, r.ObservedObjectIdentity);
        foreach (var o in snapshot.Objects) CheckText(o.Id, o.VerifiedIdentity, o.VersionEvidence);
        foreach (var n in snapshot.Nodes) CheckText(n.RootId, n.ObjectId, n.ObservedIdentity, n.NameEncoding);
        foreach (var f in snapshot.Facts) { CheckText(f.Id, f.ObjectId, f.ComponentId, f.BasisId, f.Method); CheckText(f.Includes.ToArray()); }
        foreach (var i in snapshot.Issues) CheckText(i.Code, i.RootId);
        CheckText(snapshot.Policy.AnalysisMode, snapshot.Policy.ComponentPreset, snapshot.Policy.MountPolicy, snapshot.Policy.PackagePolicy, snapshot.Policy.CloudPolicy);
        CheckText(snapshot.Policy.BasisIds.ToArray()); CheckText(snapshot.Policy.Exclusions.ToArray()); CheckText(snapshot.Policy.Limits.Keys.ToArray());
        var roots = snapshot.Roots.Select((r, i) => (r.Id, WireId: Decimal((ulong)i + 1))).ToDictionary(p => p.Id, p => p.WireId, StringComparer.Ordinal);
        var objects = snapshot.Objects.Select((o, i) => (o.Id, WireId: Decimal((ulong)i + 1))).ToDictionary(p => p.Id, p => p.WireId, StringComparer.Ordinal);
        var counts = new ulong[Kinds.Length]; long bytes = 0; ulong records = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Record(0, w => WriteManifest(w, snapshot, inventoryId, id => roots[id]));
        foreach (var o in snapshot.Objects) Record(1, w => WriteObject(w, o, objects[o.Id]));
        foreach (var n in snapshot.Nodes) Record(2, w => WritePath(w, n, id => roots[id], id => objects[id]));
        ulong factId = 0;
        foreach (var f in snapshot.Facts) Record(3, w => WriteFact(w, f, ++factId, id => objects[id]));
        foreach (var issue in snapshot.Issues) Record(4, w => WriteIssue(w, issue, id => roots[id]));
        var coverage = snapshot.CoverageDetails ?? AnalysisCoverage.Create(snapshot);
        Record(5, w => WriteCoverage(w, coverage, snapshot.IssueTotals.Count > 0 ? snapshot.IssueTotals :
            snapshot.Issues.GroupBy(i => i.State).ToImmutableDictionary(g => g.Key, g => (ulong)g.Count()), id => roots[id]));
        string digest = Convert.ToHexStringLower(hash.GetHashAndReset());
        Emit(w =>
        {
            w.WriteString("kind", "trailer"); w.WriteStartObject("counts");
            for (int i = 0; i < Kinds.Length; i++) Number(w, Kinds[i], counts[i]);
            w.WriteEndObject(); w.WriteString("sha256", digest);
        }, hashed: false);

        void Record(int kind, Action<Utf8JsonWriter> write)
        {
            counts[kind]++; Emit(w => { w.WriteString("kind", Kinds[kind]); write(w); }, hashed: true);
        }
        void Emit(Action<Utf8JsonWriter> write, bool hashed)
        {
            cancellation.ThrowIfCancellationRequested();
            using var buffer = new RecordBuffer();
            using (var w = new Utf8JsonWriter(buffer)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
            var line = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
            ValidateJson(line); // apply the same structural bound to generated records
            if (++records > AnalysisLimits.InventoryRecords || line.Length + 1L > AnalysisLimits.InventoryBytes - bytes) throw Invalid(AnalysisMsg.InventorySizeLimitReachedText);
            destination.Write(line); destination.Write(Lf); bytes += line.Length + 1L;
            if (hashed) { hash.AppendData(line); hash.AppendData(Lf); }
        }
    }

    private static string Decimal(ulong value) => value.ToString(CultureInfo.InvariantCulture);
    private static void CheckText(params string?[] values)
    {
        try { foreach (string? value in values) if (value is not null) _ = StrictUtf8.GetByteCount(value); }
        catch (EncoderFallbackException ex) { throw Fault.New<InvalidDataException>(AnalysisMsg.NonUnicodeTextMustUseTaggedText, ex); }
    }
    private static void Number(Utf8JsonWriter w, string key, ulong value) => w.WriteString(key, Decimal(value));
    private static void NullableNumber(Utf8JsonWriter w, ulong? value) { if (value.HasValue) w.WriteStringValue(Decimal(value.Value)); else w.WriteNullValue(); }
    private static void NullableBoolean(Utf8JsonWriter w, string key, bool? value) { if (value.HasValue) w.WriteBoolean(key, value.Value); else w.WriteNull(key); }
    private static void Date(Utf8JsonWriter w, string key, DateTimeOffset? value) { w.WritePropertyName(key); DateValue(w, value); }
    private static void DateValue(Utf8JsonWriter w, DateTimeOffset? value) => w.WriteStringValue(value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    private static void TaggedText(Utf8JsonWriter w, string value)
    {
        byte[] raw = new byte[checked(value.Length * 2)];
        for (int i = 0; i < value.Length; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i * 2), value[i]);
        w.WriteStartArray(); w.WriteStringValue("utf16le"); w.WriteBase64StringValue(raw); w.WriteEndArray();
    }
    private static void Measurement(Utf8JsonWriter w, string key, AnalysisMeasurement measurement)
    {
        w.WriteStartArray(key); w.WriteStringValue(measurement.State.ToString());
        w.WriteStringValue(measurement.Value?.ToString(CultureInfo.InvariantCulture)); w.WriteEndArray();
    }
    private static void StateCounts(Utf8JsonWriter w, string key, ImmutableDictionary<MeasurementState, ulong> values)
    {
        w.WriteStartArray(key);
        foreach (var pair in values.OrderBy(p => p.Key)) { w.WriteStartArray(); w.WriteStringValue(pair.Key.ToString()); w.WriteStringValue(Decimal(pair.Value)); w.WriteEndArray(); }
        w.WriteEndArray();
    }
    private sealed class RecordBuffer : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > AnalysisLimits.RecordBytes - Length) throw Invalid(AnalysisMsg.InventoryRecordExceedsSizeText(AnalysisLimits.RecordBytes));
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > AnalysisLimits.RecordBytes - Length) throw Invalid(AnalysisMsg.InventoryRecordExceedsSizeText(AnalysisLimits.RecordBytes));
            base.Write(buffer);
        }
    }
    private static InvalidDataException Invalid() => Invalid(AnalysisMsg.InvalidAnalysisInventoryText);
    private static InvalidDataException Invalid(LocalizedText message) => Fault.New<InvalidDataException>(message);
}
