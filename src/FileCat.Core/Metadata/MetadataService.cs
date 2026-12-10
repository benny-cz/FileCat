using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Verification;
using FileCat.Core.Threading;

namespace FileCat.Core.Metadata;

/// <summary>Cost classes (plan §10): visible-row work only for Cheap/Expensive; Analysis is always explicit.</summary>
public enum MetadataCost
{
    Immediate,
    Cheap,
    Expensive,
    Analysis,
}

public enum MetadataState
{
    NotRequested,
    Pending,
    Available,
    /// <summary>The item has no such value (e.g. a text file has no pixel dimensions).</summary>
    Absent,
    /// <summary>Not computed here (slow location, unsupported item kind).</summary>
    Unsupported,
    Failed,
    /// <summary>The system refused access to the requested metadata.</summary>
    Denied,
}

public enum MetadataObservation
{
    Current,
    LastKnown,
    Gone,
}

/// <summary>A link target shown with what it is (an app execution alias's program, a WSL link's Linux path).</summary>
public sealed record LinkTargetText(string Target, string Detail);

/// <summary>An Origin value with what it rests on (the zone and addresses a Zone.Identifier names; who quarantined a file).</summary>
public sealed record OriginMark(string Text, string Detail);

public readonly record struct MetadataValue(MetadataState State, object? Value = null, string? Detail = null,
    MetadataObservation Observation = MetadataObservation.Current)
{
    public static readonly MetadataValue Pending = new(MetadataState.Pending);
    public static readonly MetadataValue Absent = new(MetadataState.Absent);
}

/// <summary>
/// A metadata column's descriptor: stable id, cost class, applicability, producer, formatter, and sort key. Fields read for
/// files only unless <paramref name="Folders"/>; a value that can change without a new modification time (permissions)
/// is read again after <paramref name="RefreshAfter"/>, while the old one stays on screen. A value
/// <paramref name="Quiet"/> marks is real but unremarkable (Reparse type's "none"): the list draws it muted. With
/// <paramref name="DetailLines"/> the field's own detail is FileCat's text whose line feeds separate lines, so each line
/// is escaped on its own; any other detail is escaped whole, line feeds included.
/// </summary>
public sealed record MetadataField(
    string Id,
    string Title,
    MetadataCost Cost,
    Func<string, bool> AppliesToName,
    Func<string, CancellationToken, object?> Produce,
    Func<object?, string> Format,
    bool RightAlign = false,
    Func<object?, IComparable?>? SortKey = null,
    bool Folders = false,
    TimeSpan? RefreshAfter = null,
    Func<object?, string>? Detail = null,
    Func<object?, bool>? NeedsExplanation = null,
    bool ObservationLane = false,
    bool MetadataOnlyOnOffline = false,
    Func<EntryData, bool>? AppliesToEntry = null,
    Func<object?, bool>? Quiet = null,
    bool DetailLines = false)
{
    public IComparable? CaptureKey(MetadataValue value) => value.State == MetadataState.Available &&
        (!ObservationLane || value.Observation == MetadataObservation.Current)
            ? SortKey is { } select ? select(value.Value) : value.Value as IComparable
            : null;
}

/// <summary>
/// Demand-driven metadata (plan §10): values are produced for rows the user can see, bounded per device,
/// coalesced, cached by path + revision + field, and requests for rows scrolled away are dropped. Zero or
/// empty text is a real value; "pending", "absent", and "unsupported" are states, never fabricated values.
/// </summary>
public sealed partial class MetadataService : IDisposable
{
    private const int MaxCache = 50_000;
    private const int MaxOutstandingPerDevice = 4;
    private readonly DeviceIoScheduler _io;
    private readonly Func<long> _milliseconds;
    private readonly int _maxCache;
    private readonly bool _ownsNames;
    private bool _disposed;
    public PrincipalNames? Names { get; }
    private readonly ConcurrentDictionary<string, MetadataValue> _cache = new(StringComparer.Ordinal);
    private int _cacheCount; // All writes already hold _publicationLock; avoid acquiring every dictionary stripe per row.
    private readonly ConcurrentDictionary<string, long> _producedAt = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _outstanding = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MetadataField> _fields = new(StringComparer.Ordinal);
    private readonly object _publicationLock = new();
    private readonly HashSet<Production> _productions = [];
    private int _notifyPending;

    /// <summary>An invalidated producer may finish its current call, but must not republish its old value.</summary>
    private sealed class Production(string key, string fieldId, object? origin)
    {
        public string Key { get; } = key;
        public string FieldId { get; } = fieldId;
        public object? Origin { get; } = origin;
        public bool HadAvailableValue; // captured when production starts, under the publication lock
        public bool Current = true; // guarded with cache publication and invalidation
    }

    public MetadataService(DeviceIoScheduler io) : this(io, () => Environment.TickCount64) { }

    public MetadataService(DeviceIoScheduler io, IOwnership ownership, PrincipalNames names)
        : this(io, () => Environment.TickCount64, ownership: ownership, names: names) { }

    internal MetadataService(DeviceIoScheduler io, Func<long> milliseconds, int maxCache = MaxCache, int maxSnapshots = 64,
        IOwnership? ownership = null, PrincipalNames? names = null, Records.IFileRecords? fileRecords = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCache, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSnapshots, 1);
        _io = io;
        _milliseconds = milliseconds;
        _maxCache = maxCache;
        _maxSnapshots = maxSnapshots;
        foreach (var f in BuiltInFields.All) _fields[f.Id] = f;
        if (fileRecords is not null)
            foreach (var field in FileDetailsFields.Create(fileRecords, OperatingSystem.IsWindows())) Register(field);
        if (_fields.ContainsKey("owner") || ownership is not null || !OperatingSystem.IsWindows())
        {
            ownership ??= OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? new UnixOwnership() : new NoOwnership();
            Names = names ?? new PrincipalNames(ownership);
            _ownsNames = names is null;
            if (_fields.ContainsKey("owner")) Register(OwnershipFields.CreateOwner(ownership, Names));
            if (_fields.ContainsKey("group")) Register(OwnershipFields.CreateGroup(ownership, Names));
            Names.Changed += NotifyValuesChanged;
        }
    }

    /// <summary>Raised (throttled, on a pool thread) when new values are available.</summary>
    public event Action? ValuesChanged;

    public IReadOnlyCollection<MetadataField> Fields => _fields.Values;

    public MetadataField? Field(string id) => _fields.GetValueOrDefault(id);

    public void Register(MetadataField field) => _fields[field.Id] = field;

    private static string Key(string path, in EntryData e, string fieldId) => $"{fieldId}|{e.Modified}|{e.Size}|{path}";

    /// <summary>
    /// Returns the cached value or schedules its production. <paramref name="isStillWanted"/> lets queued work
    /// be skipped once rows scroll away.
    /// </summary>
    public MetadataValue Get(string fieldId, string path, in EntryData entry, string deviceKey, bool slowLocation, Func<bool>? isStillWanted = null)
    {
        var value = SelectCached(fieldId, path, entry, slowLocation, out var field, out var key);
        // Analysis fields are produced only by the explicit Compute path, including on local rows.
        // A retained result may still be displayed by Get without starting another read.
        if (key is null || field is null || field.Cost == MetadataCost.Analysis ||
            slowLocation && field.Cost >= MetadataCost.Expensive) return value;
        var refresh = EffectiveRefresh(field, slowLocation);
        if (value.State != MetadataState.NotRequested)
        {
            // Read again when due; the old value stays on screen until the new one arrives.
            if (AutomaticallyDue(key, value, refresh)) Schedule(key, field, path, deviceKey, refresh, isStillWanted);
            return value;
        }
        Schedule(key, field, path, deviceKey, refresh, isStillWanted);
        return MetadataValue.Pending;
    }

    /// <summary>Reads already produced metadata without requesting I/O, for bounded accessibility inspection.</summary>
    public MetadataValue Peek(string fieldId, string path, in EntryData entry)
    {
        string key = Key(path, entry, fieldId);
        return _cache.TryGetValue(key, out var value) ? _fields.TryGetValue(fieldId, out var field) ? QualifyCached(field, key, value, false) : value
            : new MetadataValue(MetadataState.NotRequested);
    }

    /// <summary>Memory-only selection with the same applicability, placeholder and slow-location gates as Get.</summary>
    public MetadataValue Peek(string fieldId, string path, in EntryData entry, bool slowLocation) =>
        SelectCached(fieldId, path, entry, slowLocation, out _, out _);

    private MetadataValue SelectCached(string fieldId, string path, in EntryData entry, bool slowLocation,
        out MetadataField? field, out string? key)
    {
        key = null;
        if (!TryEligibleField(fieldId, entry, out field, out var rejection)) return rejection;
        key = Key(path, entry, fieldId);
        if (_cache.TryGetValue(key, out var value)) return QualifyCached(field!, key, value, slowLocation);
        return slowLocation && field!.Cost == MetadataCost.Expensive
            ? new MetadataValue(MetadataState.Unsupported, Detail: "Not computed automatically on slow locations.")
            : _inFlight.ContainsKey(key) ? MetadataValue.Pending : new MetadataValue(MetadataState.NotRequested);
    }

    private bool TryEligibleField(string fieldId, in EntryData entry, out MetadataField? field, out MetadataValue rejection)
    {
        rejection = MetadataValue.Absent;
        if (Volatile.Read(ref _disposed)) { field = null; rejection = new(MetadataState.NotRequested); return false; }
        if (!_fields.TryGetValue(fieldId, out field))
            rejection = new MetadataValue(MetadataState.Unsupported, Detail: "Unknown field.");
        else if (!Applies(field, entry)) return false;
        else if (entry.Has(EntryFlags.Offline) && !field.MetadataOnlyOnOffline)
            rejection = new MetadataValue(MetadataState.Unsupported, Detail: "Not read for a detected cloud placeholder.");
        else return true;
        return false;
    }

    /// <summary>Why a cached observation-lane value is last known: it is older than its field's interval.</summary>
    public const string ExpiredDetail = "The observation interval expired; refresh is required for a current value.";

    private static TimeSpan? EffectiveRefresh(MetadataField field, bool slowLocation) =>
        field.RefreshAfter is { } refresh ? TimeSpan.FromTicks(refresh.Ticks * (slowLocation ? 6 : 1)) : null;

    private bool Fresh(string key, TimeSpan? refresh) => refresh is null ||
        _producedAt.TryGetValue(key, out var at) && at != long.MinValue && _milliseconds() - at < refresh.Value.TotalMilliseconds;

    private MetadataValue QualifyCached(MetadataField field, string key, MetadataValue value, bool slowLocation) =>
        field.ObservationLane && value.State == MetadataState.Available && !Fresh(key, EffectiveRefresh(field, slowLocation))
            ? value with { Observation = MetadataObservation.LastKnown, Detail = value.Detail ?? ExpiredDetail }
            : value;

    private bool AutomaticallyDue(string key, MetadataValue value, TimeSpan? refresh) =>
        refresh is not null && value.State is not (MetadataState.Denied or MetadataState.Unsupported) && !Fresh(key, refresh);

    public static bool Applies(MetadataField field, in EntryData entry) =>
        (entry.Kind == EntryKind.File || entry.Kind == EntryKind.Directory && field.Folders) && field.AppliesToName(entry.Name) &&
        (field.AppliesToEntry?.Invoke(entry) ?? true);

    /// <summary>Synchronous production for explicit analysis jobs (background threads only).</summary>
    public MetadataValue Compute(string fieldId, string path, in EntryData entry, CancellationToken ct,
        bool slowLocation = false, object? origin = null)
    {
        if (!TryEligibleField(fieldId, entry, out var field, out var rejection)) return rejection;
        if (ct.IsCancellationRequested) return new MetadataValue(MetadataState.NotRequested);
        if (field!.ObservationLane && Records.FileObservationRequests.HasAdmission && !AdmissionCovers(path))
            return new(MetadataState.Unsupported, Detail: "The observation admission belongs to a different device.");
        if (field!.ObservationLane && !Records.FileObservationRequests.HasAdmission)
        {
            if (DeviceIoScheduler.IsDeviceWorker) return new(MetadataState.Unsupported, Detail: "The native observation requires admission on the original device before entering a worker.");
            var captured = entry;
            return Records.FileObservationRequests.RunOwned(_io, PathUtil.GetDeviceKey(path), IoPriority.Background,
                token => Compute(fieldId, path, captured, token, slowLocation, origin), ct).GetAwaiter().GetResult();
        }
        if (ct.IsCancellationRequested) return new MetadataValue(MetadataState.NotRequested);
        var key = Key(path, entry, fieldId);
        if (_cache.TryGetValue(key, out var v) && v.State is MetadataState.Available or MetadataState.Absent &&
            Fresh(key, EffectiveRefresh(field!, slowLocation))) return v;
        var production = BeginProduction(key, fieldId, origin);
        try
        {
            var value = Produce(field!, path, ct);
            if (!Store(production, value, field!.RefreshAfter is not null, ct, out var stored, out bool changed))
                return new MetadataValue(MetadataState.NotRequested);
            if (changed) Notify();
            return stored;
        }
        finally
        {
            EndProduction(production);
            if (!IsCurrent(production)) Notify();
        }
    }

    /// <summary>
    /// Whether the observation admission this thread holds covers <paramref name="path"/>: it is the path's own device's,
    /// or that of the folder holding it. A row that is itself a mount point (a folder in /mnt or /Volumes; each mount is a
    /// device on Linux and macOS) is observed with the folder that lists it, as its listing read it; on Windows both are
    /// always the same volume.
    /// </summary>
    private static bool AdmissionCovers(string path) =>
        Records.FileObservationRequests.IsAdmittedFor(PathUtil.GetDeviceKey(path)) ||
        Path.GetDirectoryName(path) is { Length: > 0 } folder && Records.FileObservationRequests.IsAdmittedFor(PathUtil.GetDeviceKey(folder));

    private void Schedule(string key, MetadataField field, string path, string deviceKey, TimeSpan? refresh, Func<bool>? isStillWanted)
    {
        if (!_inFlight.TryAdd(key, 0)) return;
        // A previous producer may publish between Get's cache miss and this admission.
        // Recheck under the publication lock so a late caller cannot start a duplicate
        // producer after the first has already removed its in-flight record.
        lock (_publicationLock)
        {
            if (_cache.TryGetValue(key, out var cached) && !AutomaticallyDue(key, cached, refresh))
            {
                _inFlight.TryRemove(key, out _);
                return;
            }
        }
        int outstanding = _outstanding.AddOrUpdate(deviceKey, 1, (_, n) => n + 1);
        if (outstanding > MaxOutstandingPerDevice * 64)
        {
            // Backlog guard: drop instead of growing unbounded; the row asks again while visible.
            ReleaseOutstanding(deviceKey);
            _inFlight.TryRemove(key, out _);
            return;
        }
        var production = BeginProduction(key, field.Id);
        void Finished()
        {
            if (!EndProduction(production)) return;
            _inFlight.TryRemove(key, out _);
            ReleaseOutstanding(deviceKey);
            if (!IsCurrent(production)) Notify(); // visible rows can retry now that obsolete demand has ended
        }
        void Read(CancellationToken ct)
        {
            try
            {
                if (isStillWanted is not null && !isStillWanted() || !IsCurrent(production)) return;
                var value = Produce(field, path, ct);
                if (Store(production, value, field.RefreshAfter is not null, ct, out _, out bool changed) && changed) Notify();
            }
            finally
            {
                Finished();
            }
        }
        Task work;
        try
        {
            work = field.ObservationLane
                ? Records.FileObservationRequests.RunOwned(_io, deviceKey, IoPriority.Background, ct => { Read(ct); return true; })
                : _io.Run(deviceKey, IoPriority.Background, Read);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A worker-start/enqueue failure occurs before Read can retire its demand.
            // Keep the visible row informative and allow a later explicit refresh to retry.
            try
            {
                var failure = new MetadataValue(MetadataState.Failed, Detail: Sentence(ex.Message));
                if (Store(production, failure, field.RefreshAfter is not null, CancellationToken.None, out _, out bool changed) && changed) Notify();
            }
            finally { Finished(); }
            return;
        }
        // Shutdown cancels queued work without entering its callback; release its demand record in that case too.
        _ = work.ContinueWith(_ => Finished(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ReleaseOutstanding(string deviceKey)
    {
        int remaining = _outstanding.AddOrUpdate(deviceKey, 0, (_, n) => Math.Max(0, n - 1));
        if (remaining == 0)
            // Remove only the observed zero. A concurrent admission that changed it to one must survive.
            ((ICollection<KeyValuePair<string, int>>)_outstanding).Remove(new(deviceKey, 0));
    }

    private static MetadataValue Produce(MetadataField field, string path, CancellationToken ct)
    {
        try
        {
            var value = field.Produce(path, ct);
            ct.ThrowIfCancellationRequested();
            return value switch
            {
                MetadataValue structured => structured,
                null => MetadataValue.Absent,
                _ => new MetadataValue(MetadataState.Available, value),
            };
        }
        catch (OperationCanceledException)
        {
            return new MetadataValue(MetadataState.NotRequested);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new MetadataValue(MetadataState.Denied, Detail: Sentence(ex.Message));
        }
        catch (NotSupportedException ex)
        {
            return new MetadataValue(MetadataState.Unsupported, Detail: Sentence(ex.Message));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException)
        {
            return new MetadataValue(MetadataState.Failed, Detail: Sentence(ex.Message));
        }
    }

    private static string Sentence(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Could not be read just now.";
        string trimmed = text.TrimEnd();
        return trimmed[^1] is '.' or '!' or '?' ? trimmed : trimmed + ".";
    }

    private Production BeginProduction(string key, string fieldId, object? origin = null)
    {
        var production = new Production(key, fieldId, origin);
        lock (_publicationLock)
        {
            production.HadAvailableValue = _cache.TryGetValue(key, out var before) && before.State == MetadataState.Available;
            production.Current = !_disposed;
            _productions.Add(production);
        }
        return production;
    }

    private bool EndProduction(Production production)
    {
        lock (_publicationLock) return _productions.Remove(production);
    }

    private bool IsCurrent(Production production)
    {
        lock (_publicationLock) return production.Current;
    }

    private bool Store(Production production, MetadataValue value, bool refreshing, CancellationToken ct,
        out MetadataValue stored, out bool changed)
    {
        lock (_publicationLock)
        {
            changed = false;
            stored = new MetadataValue(MetadataState.NotRequested);
            if (!production.Current || ct.IsCancellationRequested || value.State == MetadataState.NotRequested) return false;
            string key = production.Key;
            bool hadValue = _cache.TryGetValue(key, out var before);
            if (refreshing && production.HadAvailableValue && value.State == MetadataState.Failed && hadValue && before.State == MetadataState.Available)
                value = new MetadataValue(MetadataState.Available, before.Value,
                    Sentence(value.Detail ?? "Could not be read just now.") + " Showing the last value read.", MetadataObservation.LastKnown);
            changed = !hadValue || !before.Equals(value);
            if (changed) RetireSnapshots(production.FieldId, key, production.Origin);
            if (_cache.TryAdd(key, value)) { _cacheCount++; _order.Enqueue(key); } // a value read again keeps its place
            else _cache[key] = value;
            if (refreshing && value.State is not (MetadataState.Denied or MetadataState.Unsupported)) _producedAt[key] = _milliseconds();
            else _producedAt.TryRemove(key, out _);
            stored = value;
            while (_cacheCount > _maxCache && _order.TryDequeue(out var old))
            {
                if (_cache.TryRemove(old, out _)) _cacheCount--;
                _producedAt.TryRemove(old, out _);
            }
            return true;
        }
    }

    private void Notify()
    {
        if (Volatile.Read(ref _disposed)) return;
        if (Interlocked.Exchange(ref _notifyPending, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(120);
            Interlocked.Exchange(ref _notifyPending, 0);
            lock (_publicationLock)
                if (!_disposed) ValuesChanged?.Invoke();
        });
    }

    /// <summary>Signals a memory-only presentation change, such as a completed principal-name lookup.</summary>
    public void NotifyValuesChanged() => Notify();

    /// <summary>Makes recorded refreshable values due and requests repaint; performs no production.</summary>
    public void ExpireRefreshable()
    {
        lock (_publicationLock)
            foreach (string key in _producedAt.Keys) _producedAt[key] = long.MinValue;
        Notify();
    }

    /// <summary>Forgets one field's values for one item (asked again when its row is drawn).</summary>
    public void Forget(string fieldId, string path)
    {
        string prefix = fieldId + "|", suffix = "|" + path;
        Forget(fieldId, key => key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(suffix, StringComparison.Ordinal));
    }

    /// <summary>Retires one producer family, including current generations, without invalidating unrelated fields.</summary>
    public void ForgetField(string fieldId)
    {
        string prefix = fieldId + "|";
        Forget(fieldId, key => key.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>Forgets one field's values for many items (the files a job just checked) in one pass over what is kept.</summary>
    public void Forget(string fieldId, IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        // A checksum file may spell a name in another letter case than the folder does: forgetting a namesake too only asks again.
        var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        string prefix = fieldId + "|";
        Forget(fieldId, key => key.StartsWith(prefix, StringComparison.Ordinal) && KeyPath(key) is { } path && wanted.Contains(path));
    }

    /// <summary>Retire one folder's row claims when its listing is refreshed, even if size and mtime were restored.</summary>
    public void ForgetFolder(string fieldId, string folder)
    {
        string prefix = fieldId + "|";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string normalized = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Forget(fieldId, key => key.StartsWith(prefix, StringComparison.Ordinal) &&
            KeyPath(key) is { } path && string.Equals(Path.GetDirectoryName(path)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), normalized, comparison), folder);
    }

    /// <summary>Show the result of an explicit completed check on a row until its next listing refresh.</summary>
    public void PublishFreshVerification(string path, in EntryData entry, VerificationResult result)
    {
        string key = Key(path, entry, "verified");
        lock (_publicationLock)
        {
            var value = new MetadataValue(MetadataState.Available, result);
            if (!_cache.TryGetValue(key, out var before) || before != value) RetireSnapshots("verified", key, null);
            foreach (var production in _productions)
                if (production.Key == key) production.Current = false;
            if (_cache.TryAdd(key, value)) { _cacheCount++; _order.Enqueue(key); }
            else _cache[key] = value;
            _producedAt.TryRemove(key, out _);
            while (_cacheCount > _maxCache && _order.TryDequeue(out var old))
            {
                if (_cache.TryRemove(old, out _)) _cacheCount--;
                _producedAt.TryRemove(old, out _);
            }
        }
        Notify();
    }

    private static string? KeyPath(string key)
    {
        int at = -1;
        for (int i = 0; i < 3; i++)
            if ((at = key.IndexOf('|', at + 1)) < 0) return null;
        return key[(at + 1)..];
    }

    private void Forget(string fieldId, Func<string, bool> matches, string? folder = null)
    {
        lock (_publicationLock)
        {
            RetireSnapshots(fieldId, null, null, folder);
            foreach (var production in _productions)
                if (matches(production.Key)) production.Current = false;
            foreach (string key in _cache.Keys)
                if (matches(key))
                {
                    if (_cache.TryRemove(key, out _)) _cacheCount--;
                    _producedAt.TryRemove(key, out _);
                }
            // Retire the ordering slots too: repeatedly forgetting one field must not accumulate old path keys.
            // Publication holds this same lock, so one pass preserves the order of every unrelated cached value.
            int ordered = _order.Count;
            while (ordered-- > 0 && _order.TryDequeue(out var old))
                if (!matches(old)) _order.Enqueue(old);
        }
        Notify();
    }

    /// <summary>Forgets every value (after a refresh or a change FileCat made, such as new permissions); shown rows ask again.</summary>
    public void Invalidate()
    {
        lock (_publicationLock)
        {
            RetireSnapshots(null, null, null);
            foreach (var production in _productions) production.Current = false;
            _cache.Clear();
            _cacheCount = 0;
            _producedAt.Clear();
            _order.Clear();
        }
        Notify();
    }

    public void Dispose()
    {
        lock (_publicationLock)
        {
            if (_disposed) return;
            _disposed = true;
            ValuesChanged = null;
            RetireSnapshots(null, null, null);
            foreach (var production in _productions) production.Current = false;
            _cache.Clear();
            _cacheCount = 0;
            _producedAt.Clear();
            _order.Clear();
        }
        if (Names is not null)
        {
            Names.Changed -= NotifyValuesChanged;
            if (_ownsNames) Names.Dispose();
        }
    }
}

/// <summary>First-party fields with bounded, managed parsing (no native parsers in-process; plan §6.2).</summary>
public static class BuiltInFields
{
    // No "msi": an installer package has no version resource (its ProductVersion lives in the package's database).
    private static readonly HashSet<string> VersionExt = new(StringComparer.OrdinalIgnoreCase) { "exe", "dll", "sys", "ocx", "cpl", "scr", "mui", "winmd" };
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "bmp", "webp", "ico" };

    public static readonly MetadataField Version = new("version", "Version", MetadataCost.Cheap,
        n => VersionExt.Contains(NameParts.GetExtension(n)),
        (p, _) =>
        {
            if (!OperatingSystem.IsWindows()) return null;
            var vi = FileVersionInfo.GetVersionInfo(p);
            return FileVersionText(vi.FileMajorPart, vi.FileMinorPart, vi.FileBuildPart, vi.FilePrivatePart, vi.FileVersion);
        },
        v => v as string ?? string.Empty,
        SortKey: v => v is string s && System.Version.TryParse(s, out var parsed) ? parsed : null);

    /// <summary>
    /// The Version column's text, as Explorer's "File version" reads it: the fixed version numbers when any is set; else
    /// the version string with comma separators as dots (the old Visual C++ template's "1, 0, 0, 1") and without a trailing
    /// build tag (" (WinBuild.160101.0800)"); null when neither holds a version.
    /// </summary>
    internal static string? FileVersionText(int major, int minor, int build, int revision, string? text)
    {
        if ((major | minor | build | revision) != 0) return $"{major}.{minor}.{build}.{revision}";
        if (string.IsNullOrWhiteSpace(text)) return null;
        return string.Join('.', text.Split(',', StringSplitOptions.TrimEntries)).Split([' ', '\t'], 2)[0];
    }

    public static readonly MetadataField Dimensions = new("dimensions", "Dimensions", MetadataCost.Expensive,
        n => ImageExt.Contains(NameParts.GetExtension(n)),
        (p, ct) => ImageHeader.TryRead(p, ct),
        v => v is (int w, int h) ? $"{w} × {h}" : string.Empty,
        RightAlign: true,
        SortKey: v => v is (int w, int h) ? (long)w * h : null);

    /// <summary>
    /// Where a link points: a symbolic link's or junction's stored target; on Windows also the program an app execution
    /// alias starts and a WSL symbolic link's Linux path, which .NET does not read. Those two are shown, never followed.
    /// </summary>
    public static readonly MetadataField LinkTarget = new("linkTarget", "Link target", MetadataCost.Cheap,
        _ => true,
        (p, _) => (object?)new FileInfo(p).LinkTarget ?? (OperatingSystem.IsWindows() ? DescriptiveLinkTarget(p) : null),
        v => v switch { string s => s, LinkTargetText t => t.Target, _ => string.Empty },
        SortKey: v => v switch { string s => s, LinkTargetText t => t.Target, _ => null },
        Folders: true,
        Detail: v => v is LinkTargetText t ? t.Detail : string.Empty,
        NeedsExplanation: v => v is LinkTargetText);

    /// <summary>An app execution alias's program or a WSL link's path, for an item .NET finds no link target in.</summary>
    private static LinkTargetText? DescriptiveLinkTarget(string path)
    {
        try
        {
            // Only a reparse point is opened a second time.
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) return null;
            return ReparseLinks.ReadPayload(path) switch
            {
                { State: ReparsePayloadState.Known, Alias: { } alias } => new(alias.Executable,
                    $"App execution alias: Windows starts this program for {alias.AppId}, from the package {alias.Package}. FileCat neither starts nor follows it."),
                { State: ReparsePayloadState.Known, WslTarget: { } wsl } => new(wsl,
                    "WSL symbolic link: programs in WSL follow this Linux path; Windows programs do not, and FileCat does not."),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Linux and macOS: permissions as ls prints them ("rwxr-xr-x"), for files and folders.</summary>
    public static readonly MetadataField Permissions = new("permissions", "Permissions", MetadataCost.Cheap,
        _ => true,
        (p, _) => UnixPermissions.Stat(p, out int error) is { } stat ? stat.Mode : PermissionsUnread(error),
        v => v is UnixFileMode m ? UnixPermissions.Format(m) : string.Empty,
        SortKey: v => v is UnixFileMode m ? (int)m : null,
        Folders: true, RefreshAfter: TimeSpan.FromSeconds(5),
        Detail: v => v is UnixFileMode mode ? $"Octal {UnixPermissions.Octal(mode)} · mode bits only; an ACL or the mount can allow or deny more." : string.Empty);

    /// <summary>Why an item's permissions could not be read, said in its cell ("no access", "error") rather than a blank.</summary>
    internal static MetadataValue PermissionsUnread(int error) => error switch
    {
        0 => new(MetadataState.Unsupported, Detail: "Permissions are read on Linux and macOS."),
        1 or 13 => new(MetadataState.Denied, Detail:
            "Its permissions cannot be read: a folder on the way does not let this user look items up in it (no search permission, x)."),
        2 => new(MetadataState.Failed, Detail: "The item is gone: it was removed or renamed after the list was read."),
        _ => new(MetadataState.Failed, Detail: $"Its permissions cannot be read: {System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(error)} (error {error})."),
    };

    public static readonly MetadataField Owner = new("owner", "Owner", MetadataCost.Cheap,
        _ => true,
        (_, _) => new MetadataValue(MetadataState.Unsupported, Detail: "An ownership source is required."),
        v => v is Principal p ? p.DisplayId : string.Empty,
        Folders: true, RefreshAfter: TimeSpan.FromSeconds(5));

    public static readonly MetadataField Group = new("group", "Group", MetadataCost.Cheap,
        _ => true,
        (_, _) => new MetadataValue(MetadataState.Unsupported, Detail: "An ownership source is required."),
        v => v is Principal p ? p.DisplayId : string.Empty,
        Folders: true, RefreshAfter: TimeSpan.FromSeconds(5));

    /// <summary>Where a file came from: Windows zones; the quarantine mark on macOS; a browser's origin URL on Linux.</summary>
    public static readonly MetadataField Zone = new("zone", "Origin", MetadataCost.Cheap,
        _ => true,
        (p, ct) =>
        {
            if (OperatingSystem.IsMacOS()) return Xattr.Get(p, UnixFileOperations.QuarantineAttribute) is { Length: > 0 } quarantine ? QuarantineMark(quarantine) : null;
            if (OperatingSystem.IsLinux())
                return Xattr.Get(p, UnixFileOperations.OriginAttribute) is { Length: > 0 } origin
                    ? new OriginMark("Internet", Lines(("Downloaded from: ", origin), ("Linked from: ", Referrer(p)))) : null;
            var ads = p + ":Zone.Identifier";
            const int maxMarkBytes = 64 * 1024;
            FileStream stream;
            try { stream = new FileStream(ads, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (FileNotFoundException) { return null; }
            // FAT32 and exFAT keep no alternate data streams: Windows refuses the stream's name (ERROR_INVALID_NAME, seen
            // on both), and no mark can be there. Every file on such a stick showed "error".
            catch (IOException ex) when (ex.HResult == unchecked((int)0x8007007B)) { return null; }
            using (stream)
            {
                // Origin is automatic visible-row metadata. A single newline-free ADS must not allocate
                // in proportion to its size, and a growing stream must not bypass the size precheck.
                long length = stream.Length;
                if (length > maxMarkBytes) return new OriginMark("Marked", TooLarge);
                // Ordinary marks are tiny; reserve only their observed size plus a growth sentinel.
                // A concurrent writer can still grow the stream, so keep the actual read bounded.
                var bytes = new byte[(int)Math.Min(maxMarkBytes + 1L, Math.Max(256L, length + 1))];
                int read = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = stream.Read(bytes, read, bytes.Length - read);
                    if (count == 0) break;
                    read += count;
                    if (read == bytes.Length)
                    {
                        if (bytes.Length == maxMarkBytes + 1) return new OriginMark("Marked", TooLarge);
                        Array.Resize(ref bytes, maxMarkBytes + 1);
                    }
                }
                using var reader = new StreamReader(new MemoryStream(bytes, 0, read, writable: false),
                    System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                int? zone = null;
                string? host = null, referrer = null;
                while ((line = reader.ReadLine()) is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (zone is null && line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(line.AsSpan(7), out var id)) zone = id;
                    else if (host is null && line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase)) host = line[8..];
                    else if (referrer is null && line.StartsWith("ReferrerUrl=", StringComparison.OrdinalIgnoreCase)) referrer = line[12..];
                }
                if (zone is not { } z)
                    return new OriginMark("Marked", Lines(("", "A Zone.Identifier stream is present but names no zone."), ("Downloaded from: ", host), ("Linked from: ", referrer)));
                var (text, meaning) = z switch
                {
                    0 => ("Local", "this computer"),
                    1 => ("Intranet", "the local intranet"),
                    2 => ("Trusted", "trusted sites"),
                    3 => ("Internet", "the Internet"),
                    4 => ("Restricted", "restricted sites"),
                    _ => ($"Zone {z}", "not one of Windows' zones (0 to 4)"),
                };
                return new OriginMark(text, Lines(("", $"Zone.Identifier: ZoneId={z}, {meaning}."), ("Downloaded from: ", host), ("Linked from: ", referrer)));
            }
        },
        v => v switch { string s => s, OriginMark m => m.Text, _ => string.Empty },
        SortKey: v => v switch { string s => s, OriginMark m => m.Text, _ => null },
        Detail: v => v is OriginMark m ? m.Detail : string.Empty,
        NeedsExplanation: v => v is OriginMark { Detail.Length: > 0 },
        DetailLines: true);

    private const string TooLarge = "A Zone.Identifier stream larger than 64 KiB is present; FileCat does not read it.";

    /// <summary>Origin's explanation lines: each labelled value that is there, an address cut to 400 characters.</summary>
    private static string Lines(params (string Label, string? Value)[] lines) => string.Join('\n', lines
        .Where(line => !string.IsNullOrWhiteSpace(line.Value))
        .Select(line => line.Label + (line.Value!.Length > 400 ? line.Value[..400] + "…" : line.Value)));

    /// <summary>Linux: the page a download was linked from, when the browser kept it; never a reason to fail.</summary>
    private static string? Referrer(string path)
    {
        try { return Xattr.Get(path, "user.xdg.referrer.url"); }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// macOS: com.apple.quarantine is "flags;time;agent;id", the time in hexadecimal seconds: who marked the file, and when.
    /// </summary>
    private static OriginMark QuarantineMark(string value)
    {
        string[] parts = value.Split(';');
        string? agent = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
        string? when = parts.Length > 1 && long.TryParse(parts[1], System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture, out long seconds) && seconds is > 0 and < 253_402_300_799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : null;
        return new OriginMark("Quarantined", Lines(("", "com.apple.quarantine: macOS checks this file when it is first opened."),
            ("Marked by: ", agent), ("Marked on: ", when)));
    }

    /// <summary>Where the column reads streams and attributes from: the platform's (set at start).</summary>
    public static HiddenData.IHiddenData? HiddenDataSource { get; set; }

    /// <summary>
    /// How many streams and attributes a file or folder carries beside its contents (D-55): alternate data streams and
    /// NTFS attributes on Windows, extended attributes on Linux and macOS. Alt+Shift+Enter lists them.
    /// </summary>
    public static readonly MetadataField Hidden = new("hidden", "Extra data", MetadataCost.Cheap,
        _ => true,
        (p, ct) =>
        {
            var inventory = HiddenDataSource is { IsSupported: true } source ? source.ReadInventory(p, new(), ct)
                : HiddenData.HiddenInventory.Unavailable(p, HiddenData.HiddenInventoryState.Unsupported, "A bounded inventory adapter is unavailable.");
            string[] inspectionSteps = inventory.Categories.Any(c => c.Kind == HiddenData.HiddenKind.NtfsAttribute &&
                c.State == HiddenData.HiddenInventoryState.NotInspected)
                ? ["Press Alt+Shift+Enter to open Streams and attributes.",
                   "Click Read extended attributes… and confirm.",
                   "Select an attribute and press F3 to view its value."]
                : [];
            return new FileDetailsFields.Cell(inventory.CountText, string.Join('\n', [.. inventory.DescriptionLines,
                .. inspectionSteps,
                "Observed " + inventory.ObservedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)]),
                inventory.ExactCount, !inventory.IsComplete);
        },
        v => (v as FileDetailsFields.Cell)?.Text ?? "Not inspected",
        RightAlign: true, SortKey: v => (v as FileDetailsFields.Cell)?.Key, Folders: true,
        RefreshAfter: TimeSpan.FromSeconds(20),
        Detail: v => (v as FileDetailsFields.Cell)?.Explanation ?? "Not inspected",
        NeedsExplanation: _ => true, ObservationLane: true, DetailLines: true);

    /// <summary>
    /// Whether the file matches the checksums and signatures beside it (D-57): empty when nothing covers it, "not checked"
    /// for large files and files on the network (checked on request), and a checksum file's own row says what it covers.
    /// </summary>
    public static readonly MetadataField Verified = new("verified", "Verified", MetadataCost.Cheap,
        _ => true,
        (p, ct) => Verification.VerificationService.Current?.Automatic(p, ct),
        v => v is Verification.VerificationResult r ? r.Text : string.Empty,
        SortKey: v => v is Verification.VerificationResult r ? (int)r.State : null);

    /// <summary>The fields this OS can fill: file versions on Windows; permissions and ownership on Linux and macOS.</summary>
    public static IReadOnlyList<MetadataField> All { get; } =
        OperatingSystem.IsWindows() ? [Version, Dimensions, LinkTarget, Zone, Hidden, Verified, Owner] : [Permissions, Owner, Group, Dimensions, LinkTarget, Zone, Hidden, Verified];
}

/// <summary>Reads image dimensions from bounded headers (never decodes pixels).</summary>
public static class ImageHeader
{
    /// <summary>Enough for every size <see cref="Parse"/> reads but a JPEG's (WebP's ends at byte 30); a JPEG is walked through the file.</summary>
    private const int HeadBytes = 32;
    /// <summary>A JPEG walk's bounds: its steps (segments, and runs of fill or stray bytes) and how far into the data a step may start.</summary>
    private const int MaxJpegSteps = 512;
    private const long MaxJpegOffset = 16L << 20;
    /// <summary>The bytes a JPEG walk step looks at: a frame header's size ends at its 9th byte.</summary>
    private const int JpegWindow = 64;

    public static (int Width, int Height)? TryRead(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
        Span<byte> head = stackalloc byte[HeadBytes];
        int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return n >= 2 && head[0] == 0xFF && head[1] == 0xD8 ? Jpeg([], fs, ct) : Parse(head[..n], ct);
    }

    public static (int Width, int Height)? Parse(ReadOnlySpan<byte> b, CancellationToken ct = default)
    {
        if (b.Length >= 24 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return (BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
        if (b.Length >= 10 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F')
            return (BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
        if (b.Length >= 26 && b[0] == 'B' && b[1] == 'M')
            return (BinaryPrimitives.ReadInt32LittleEndian(b[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(b[22..])));
        if (b.Length >= 30 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
        {
            var chunk = b[12..16];
            if (chunk.SequenceEqual("VP8 "u8) && b.Length >= 30) return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
            if (chunk.SequenceEqual("VP8L"u8) && b.Length >= 25)
            {
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }
            if (chunk.SequenceEqual("VP8X"u8) && b.Length >= 30)
                return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
        }
        if (b.Length >= 8 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0)
            return (b[6] == 0 ? 256 : b[6], b[7] == 0 ? 256 : b[7]); // ICO: first image
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8) return Jpeg(b, null, ct);
        return null;
    }

    /// <summary>
    /// The first JPEG frame header's size, found by walking segment headers from after SOI and skipping their payloads
    /// (EXIF, XMP, ICC and MPF segments can put it megabytes in): through <paramref name="file"/> when given, else in
    /// <paramref name="b"/>, the same bounded walk either way. Fill bytes, standalone markers and stray bytes between
    /// segments (libjpeg skips those too) are stepped over; SOS or EOI first, or a malformed length, gives null.
    /// </summary>
    private static (int Width, int Height)? Jpeg(ReadOnlySpan<byte> b, Stream? file, CancellationToken ct)
    {
        Span<byte> window = stackalloc byte[JpegWindow];
        long at = 2;
        for (int step = 0; step < MaxJpegSteps && at <= MaxJpegOffset; step++)
        {
            ct.ThrowIfCancellationRequested();
            scoped ReadOnlySpan<byte> h;
            if (file is null) h = at < b.Length ? b.Slice((int)at, (int)Math.Min(JpegWindow, b.Length - at)) : [];
            else
            {
                file.Position = at;
                h = window[..file.ReadAtLeast(window, window.Length, throwOnEndOfStream: false)];
            }
            if (h.Length < 2) return null;
            if (h[0] != 0xFF)
            {
                int next = h.IndexOf((byte)0xFF);
                at += next < 0 ? h.Length : next;
                continue;
            }
            int fill = h[1..].IndexOfAnyExcept((byte)0xFF);
            if (fill != 0)
            {
                at += fill < 0 ? h.Length - 1 : fill; // to the last fill byte, which then starts the marker
                continue;
            }
            byte marker = h[1];
            if (marker is 0xD8 or 0x01 or 0x00 || marker is >= 0xD0 and <= 0xD7) { at += 2; continue; } // no length; FF 00 is no marker
            if (marker is 0xD9 or 0xDA || h.Length < 4) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(h[2..]);
            if (length < 2) return null;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (length < 8 || h.Length < 9) return null;
                int height = BinaryPrimitives.ReadUInt16BigEndian(h[5..]), width = BinaryPrimitives.ReadUInt16BigEndian(h[7..]);
                return width > 0 && height > 0 ? (width, height) : null; // a zero height is only given later, by a DNL marker
            }
            at += 2 + length;
        }
        return null;
    }
}
