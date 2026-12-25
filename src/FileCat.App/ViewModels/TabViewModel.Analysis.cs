using System.Globalization;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

/// <summary>Whose names an analysis could not find out: those of files' owners or of their groups.</summary>
internal enum PrincipalColumn { Owners, Groups }

/// <summary>What reading a value for a column gave.</summary>
internal enum ReadResultKind { Current, LastKnown, Absent, Gone, Denied, Placeholder, Unsupported, Failed }

/// <summary>What kept values out of an order: its rows, its characters, or the memory all orders share.</summary>
internal enum OrderLimit { Rows, Characters, SharedMemory }

public sealed partial class TabViewModel
{
    private readonly object _analysisGate = new();
    private RetainedAnalysis? _retainedAnalysis;
    private AnalysisCompletion? _analysisCompletion;
    private CancellationTokenSource? _nameWait;

    private sealed record RetainedAnalysis(EntryStore Store, int Count, string FieldId,
        MetadataOrderSnapshot Values, MetadataService.SnapshotClaim Claim) : IDisposable
    {
        public void Dispose() { Claim.Dispose(); Values.Dispose(); }
    }
    private sealed record AnalysisCompletion(RetainedAnalysis Retained, AnalysisCounts Counts, int Version,
        TaskCompletionSource<bool> Accepted);

    private sealed class AnalysisCounts
    {
        public int Completed, Considered, Current, LastKnown, Absent, Gone, Denied, Placeholder, Unsupported, Failed, Partial;
        public bool Prepared;
        public void Add(MetadataValue value, bool placeholder)
        {
            Completed++;
            if (value.State == MetadataState.Available)
            {
                if (value.Observation == MetadataObservation.LastKnown) LastKnown++; else Current++;
                if (value.Value is FileDetailsFields.Cell { Partial: true }) Partial++;
            }
            else if (value.State == MetadataState.Absent)
            { if (value.Observation == MetadataObservation.Gone) Gone++; else Absent++; }
            else if (value.State == MetadataState.Denied) Denied++;
            else if (value.State == MetadataState.Unsupported)
            { if (placeholder) Placeholder++; else Unsupported++; }
            else if (value.State == MetadataState.Failed) Failed++;
        }
    }

    private LocalizedText FieldTitle([Technical] string fieldId) =>
        Services.Metadata.Field(fieldId)?.Title ?? LocalizedText.Of(MessageArg.Code(fieldId));

    private string PartialMetadataOrder([Technical] string fieldId) => TabMsg.PartialOrder(FieldTitle(fieldId));

    private MetadataOrderSnapshot NewMetadataSnapshot(int? characters = null) => new(Services.ListingIndexes,
        Services.MetadataSnapshotMaxRows, characters ?? Services.MetadataSnapshotMaxCharacters);

    private MetadataOrderSnapshot CaptureMetadataOrder(EntryStore store, int count, string fieldId, CancellationToken ct)
    {
        if (Listing.MetadataKeys is { } input)
            return MetadataOrderSnapshot.Capture(store, count, fieldId, input, Services.ListingIndexes, ct);
        RetainedAnalysis? retained;
        IDisposable? lease = null;
        lock (_analysisGate)
        {
            retained = _retainedAnalysis;
            if (retained is not null && ReferenceEquals(retained.Store, store) && retained.FieldId == fieldId && retained.Claim.IsCurrent)
                lease = retained.Values.Lease();
            else retained = null;
        }
        try
        {
            var result = CaptureMetadataOrderCore(store, count, fieldId, retained, ct);
            if (retained is null || retained.Claim.TryPublish(() => { })) return result;
            result.Dispose(); // A fresh publication won the race; old retained owners cannot override it.
            return CaptureMetadataOrderCore(store, count, fieldId, null, ct);
        }
        finally { lease?.Dispose(); }
    }

    private MetadataOrderSnapshot CaptureMetadataOrderCore(EntryStore store, int count, string fieldId,
        RetainedAnalysis? retained, CancellationToken ct)
    {
        var field = Services.Metadata.Field(fieldId);
        var location = Location;
        var comparison = CultureInfo.CurrentCulture.CompareInfo;
        int remainingChars = Math.Max(0, Services.MetadataSnapshotMaxCharacters - (retained?.Values.RetainedCharacters ?? 0));
        bool principalField = fieldId is "owner" or "group", nameCharacterLimit = false;
        using var names = principalField ? Services.PrincipalNames.Capture(Services.ListingIndexes, remainingChars, out nameCharacterLimit) : null;
        var snapshot = NewMetadataSnapshot(remainingChars - (names?.Characters ?? 0));
        try
        {
            if (principalField && names is null)
            {
                snapshot.Limit(nameCharacterLimit ? MetadataCapacity.Characters : MetadataCapacity.SharedMemory);
                snapshot.Seal();
                return snapshot;
            }
            if (location is not null)
            {
                var provider = Services.Providers.For(location);
                bool slow = IsSlowLocation;
                using var scan = new EntryStore.Scan(store, count);
                for (int i = 0; i < count; i++)
                {
                    if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                    MetadataValue value = default;
                    if (retained is not null && !retained.Values.TryValue(i, out value)) continue;
                    var entry = scan.Materialize(i);
                    if (entry.Kind == EntryKind.Parent) continue;
                    IComparable? key = null;
                    if (fieldId == ColumnSpec.FolderSortKey)
                        value = new(MetadataState.Available, key = GetFolderText(entry));
                    else if (retained is not null)
                    {
                        if (!MetadataApplies(entry, fieldId) || entry.Has(EntryFlags.Offline) && field?.MetadataOnlyOnOffline != true)
                            value = Services.Metadata.Peek(fieldId, "", entry, slow);
                    }
                    else
                    {
                        if (field is null || !MetadataApplies(entry, fieldId) ||
                            field.ObservationLane && !HasFilesystemMetadataOrigin(location, entry) ||
                            provider.GetItemRef(location, entry).FileSystemPath is not { } path) continue;
                        value = Services.Metadata.Peek(fieldId, path, entry,
                            slow || field.ObservationLane && SlowMetadataOrigin(path, PathUtil.GetDeviceKey(path)));
                        if (value.State is MetadataState.NotRequested or MetadataState.Pending) continue;
                    }
                    PrincipalName? name = null;
                    if (value.State == MetadataState.Available)
                    {
                        if (value.Value is Principal p)
                            name = names?.Answers.GetValueOrDefault(p) ?? new PrincipalName(NameStatus.NotRequested);
                        else if (field?.ObservationLane != true || value.Observation == MetadataObservation.Current)
                            key ??= retained?.Values.Key(i) ?? field?.CaptureKey(value);
                    }
                    // A value the snapshot does not keep (a verification report; an Origin mark or a link target with
                    // its explanation) leaves the key taken from it above, as Analyze keeps it. Without a key it stays,
                    // so the snapshot refuses the row and the coverage says so.
                    if (key is not null && !MetadataOrderSnapshot.CanRetain(value.Value)) value = value with { Value = null };
                    if (!snapshot.TryAdd(i, value, key, name, comparison) && snapshot.IsStopped) break;
                }
            }
            // The retained analysis may have refused a mutable payload before the sort snapshot
            // was captured. Carry that reason into the applied coverage, not only the banner.
            if (retained is not null && retained.Values.Capacity != MetadataCapacity.None)
                snapshot.Limit(retained.Values.Capacity);
            snapshot.NameSummary = DescribeNames(snapshot.PrincipalNames, fieldId == "group" ? PrincipalColumn.Groups : PrincipalColumn.Owners);
            snapshot.Seal();
            return snapshot;
        }
        catch { snapshot.Dispose(); throw; }
    }

    private static LocalizedText? DescribeNames(IReadOnlyDictionary<Principal, (NameStatus Status, PrincipalOrderKey Key)>? names, PrincipalColumn column)
    {
        if (names is null) return null;
        var counts = new int[5];
        foreach (var answer in names.Values) counts[(int)answer.Status]++;
        var parts = new List<LocalizedText>();
        if (counts[(int)NameStatus.NotFound] is > 0 and var missing) parts.Add(TabMsg.NoNameHereText(column, missing));
        if (counts[(int)NameStatus.Unavailable] is > 0 and var unavailable) parts.Add(TabMsg.LookupsUnavailableText(unavailable));
        if (counts[(int)NameStatus.Pending] is > 0 and var pending) parts.Add(TabMsg.LookupsPendingText(pending));
        if (counts[(int)NameStatus.NotRequested] is > 0 and var unasked) parts.Add(TabMsg.NoCachedNameText(column, unasked));
        return parts.Count == 0 ? null : Fmt.Sentences([.. parts, TabMsg.OrderedByIdText(column)]);
    }

    private void RetireMetadataAnalysis(bool reportPartial = true)
    {
        bool active = _analysis is not null;
        _analysis?.Cancel();
        _analysis = null;
        _nameWait?.Cancel();
        AnalysisStatus = null;
        RetainedAnalysis? retained;
        lock (_analysisGate)
        {
            retained = _retainedAnalysis;
            _retainedAnalysis = null;
        }
        _analysisCompletion?.Accepted.TrySetResult(false);
        _analysisCompletion = null;
        retained?.Dispose();
        if (active || retained is not null)
            Banner = reportPartial && Listing.Sort is { Field: SortField.Metadata, MetadataId: { } id }
                ? PartialMetadataOrder(id) : null;
    }

    private void CheckMetadataAnalysis()
    {
        RetainedAnalysis? retained;
        lock (_analysisGate) retained = _retainedAnalysis;
        if (retained is null) return;
        if (!ReferenceEquals(retained.Store, Listing.Store) || !retained.Claim.IsCurrent ||
            Listing.Sort.Field != SortField.Metadata || Listing.Sort.MetadataId != retained.FieldId)
        {
            bool changed = !retained.Claim.IsCurrent;
            RetireMetadataAnalysis();
            if (changed) Banner = PartialMetadataOrder(retained.FieldId);
            return;
        }
        var completion = _analysisCompletion;
        if (retained.Store.Count != retained.Count)
        {
            _analysisCompletion = null;
            completion?.Accepted.TrySetResult(false);
            Banner = PartialMetadataOrder(retained.FieldId);
            return; // Previously retained observations remain usable; appended rows have fixed unknown keys.
        }
        if (completion is null) return;
        if (Listing.ViewSpecVersion != completion.Version)
        {
            _analysisCompletion = null;
            completion.Accepted.TrySetResult(false);
            Banner = PartialMetadataOrder(retained.FieldId);
            return;
        }
        if (Listing.AppliedViewSpecVersion != completion.Version) return;
        bool accepted = false;
        retained.Claim.TryPublish(() => retained.Store.TryAtCount(retained.Count, () =>
        {
            Banner = DescribeAnalysis(retained.FieldId, completion.Counts, Listing.AppliedMetadataCoverage);
            _analysisCompletion = null;
            accepted = true;
        }));
        completion.Accepted.TrySetResult(accepted);
        if (!accepted) CheckMetadataAnalysis();
    }

    private string DescribeAnalysis([Technical] string id, AnalysisCounts counts, MetadataOrderCoverage? coverage)
    {
        var results = new List<LocalizedText> { TabMsg.ReadResultText(ReadResultKind.Current, counts.Current) };
        void Tally(ReadResultKind result, int count) { if (count > 0) results.Add(TabMsg.ReadResultText(result, count)); }
        Tally(ReadResultKind.LastKnown, counts.LastKnown);
        int read = results.Count;
        Tally(ReadResultKind.Absent, counts.Absent);
        Tally(ReadResultKind.Gone, counts.Gone);
        Tally(ReadResultKind.Denied, counts.Denied);
        Tally(ReadResultKind.Placeholder, counts.Placeholder);
        Tally(ReadResultKind.Unsupported, counts.Unsupported);
        Tally(ReadResultKind.Failed, counts.Failed);
        bool unavailable = results.Count > read || counts.Partial > 0;
        var text = new List<LocalizedText> { TabMsg.AnalysisReadText(FieldTitle(id), counts.Completed, Fmt.List(results, ListKind.Plain)) };
        if (counts.Partial > 0) text.Add(TabMsg.IncompleteInventoriesText(counts.Partial));
        int r = coverage?.Count ?? 0;
        text.Add(r == counts.Completed ? TabMsg.OrderKeepsAllText(r) : TabMsg.OrderKeepsSomeText(r, counts.Completed));
        MetadataCapacity capacity = coverage?.Capacity ?? MetadataCapacity.SharedMemory;
        lock (_analysisGate)
            if (_retainedAnalysis is { } retained) capacity |= retained.Values.Capacity;
        if (capacity != MetadataCapacity.None)
        {
            if (capacity.HasFlag(MetadataCapacity.Rows)) text.Add(TabMsg.LimitReachedText(OrderLimit.Rows));
            if (capacity.HasFlag(MetadataCapacity.Characters)) text.Add(TabMsg.LimitReachedText(OrderLimit.Characters));
            if (capacity.HasFlag(MetadataCapacity.SharedMemory)) text.Add(TabMsg.LimitReachedText(OrderLimit.SharedMemory));
            if (capacity.HasFlag(MetadataCapacity.UnsupportedPayload)) text.Add(TabMsg.ValueNotKeptText);
            text.Add(TabMsg.UnretainedLastText);
        }
        else if (r < counts.Completed) text.Add(TabMsg.UnretainedLastText);
        else if (unavailable) text.Add(TabMsg.UnavailableLastText);
        if (coverage?.Names is { } names) text.Add(names);
        if (!Columns.Any(c => c.MetadataId == id)) text.Add(TabMsg.AddColumnText);
        return Fmt.Sentences([.. text]);
    }

    public async Task AnalyzeAsync(string fieldId)
    {
        if (Location is not { } location || !CanAnalyzeMetadata(fieldId) || Services.Metadata.Field(fieldId) is not { } field) return;
        bool originalDevices = field.ObservationLane && !location.IsFileSystem;
        RetireMetadataAnalysis();
        if (Listing.Sort.Field != SortField.Metadata || Listing.Sort.MetadataId != fieldId)
            ApplyExplicitSort(Listing.Sort with { Field = SortField.Metadata, MetadataId = fieldId, Descending = false });
        using var cts = new CancellationTokenSource();
        _analysis = cts;
        var provider = Services.Providers.For(location);
        var store = Listing.Store;
        int count = store.Count;
        bool slow = IsSlowLocation, left = false, metadataChanged = false, transferred = false;
        var origin = new object();
        var claim = Services.Metadata.TrackSnapshot(fieldId, origin, location.IsFileSystem ? location.Path : null);
        // Observations must leave room for copied key/name references in the final ordering snapshot.
        // Both shares remain below the same total character ceiling; neither is an allocation target.
        var values = NewMetadataSnapshot(Services.MetadataSnapshotMaxCharacters / 4);
        var retained = new RetainedAnalysis(store, count, fieldId, values, claim);
        var counts = new AnalysisCounts();
        AnalysisStatus = TabMsg.AnalyzingPreparing(field.Title);
        void Moved(object? sender, ListingChange change)
        {
            if (ReferenceEquals(store, Listing.Store) && Equals(location, Location) &&
                Listing.Sort.Field == SortField.Metadata && Listing.Sort.MetadataId == fieldId) return;
            left = true;
            cts.Cancel();
        }
        void ClosedTab() { left = true; cts.Cancel(); }
        Listing.Changed += Moved;
        Closed += ClosedTab;
        IDisposable? storeLease = null, workerLease = null;
        Task? work = null;
        try
        {
            storeLease = store.Lease();
            workerLease = values.Lease();
            bool Analyze(CancellationToken ct)
            {
                using var scan = new EntryStore.Scan(store, count);
                // The parent row is a navigation command, outside the folder's item inventory.
                counts.Considered = count - (count > 0 && store[0].Kind == EntryKind.Parent ? 1 : 0);
                counts.Prepared = true;
                long last = Environment.TickCount64;
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!claim.IsCurrent) { metadataChanged = true; throw new OperationCanceledException(); }
                    var e = scan.Materialize(i);
                    if (e.Kind == EntryKind.Parent) continue;
                    bool applicable = MetadataApplies(e, fieldId);
                    var path = applicable && (!originalDevices || HasFilesystemMetadataOrigin(location, e))
                        ? provider.GetItemRef(location, e).FileSystemPath : null;
                    // Inapplicability is a completed missing value, retained in the same order snapshot.
                    // It must not start a metadata read or disappear from the folder's result count.
                    var value = !applicable ? new MetadataValue(MetadataState.Absent)
                        : path is null ? new MetadataValue(MetadataState.Unsupported)
                        : Services.Metadata.Compute(fieldId, path, e, ct,
                            slow || originalDevices && SlowMetadataOrigin(path, PathUtil.GetDeviceKey(path)), origin);
                    ct.ThrowIfCancellationRequested();
                    if (value.State is MetadataState.NotRequested or MetadataState.Pending) throw new OperationCanceledException();
                    if (!claim.IsCurrent) { metadataChanged = true; throw new OperationCanceledException(); }
                    counts.Add(value, e.Has(EntryFlags.Offline));
                    // Sorting reads a result's state, observation and key: an observation's key is taken now, any other
                    // from the kept value when sorting. A value the snapshot does not keep (a verification report; an
                    // Origin mark or a link target with its explanation) is kept as its key, taken now. One without a
                    // key is refused, and the banner says a value could not be retained.
                    if (MetadataOrderSnapshot.CanRetain(value.Value))
                        values.TryAdd(i, value, field.ObservationLane ? field.CaptureKey(value) : null);
                    else if (field.CaptureKey(value) is { } key) values.TryAdd(i, value with { Value = null }, key);
                    else values.TryAdd(i, value);
                    if (Environment.TickCount64 - last >= 200)
                    {
                        last = Environment.TickCount64;
                        int completed = counts.Completed, considered = counts.Considered;
                        Services.Ui.Post(() =>
                        {
                            if (!left && ReferenceEquals(_analysis, cts)) AnalysisStatus = TabMsg.AnalyzingProgress(field.Title, completed, considered);
                        });
                    }
                }
                values.Seal();
                return true;
            }
            // A result container has no filesystem device. The coordinator stays outside the I/O workers;
            // Compute admits and owns each qualified row on the device of that row's captured path.
            if (originalDevices)
            {
                var token = cts.Token;
                work = Task.Run(() => Analyze(token), token);
            }
            else if (field.ObservationLane) work = Core.Records.FileObservationRequests.RunOwned(Services.Io,
                provider.GetDeviceKey(location), IoPriority.Background, Analyze, cts.Token);
            else work = Services.Io.RunOwned(provider.GetDeviceKey(location), IoPriority.Background, Analyze, cts.Token);
            var ownedStore = storeLease;
            var ownedValues = workerLease;
            storeLease = workerLease = null;
            _ = work.ContinueWith(_ => { ownedValues.Dispose(); ownedStore.Dispose(); }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await work.WaitAsync(cts.Token);
            if (fieldId is "owner" or "group")
            {
                AnalysisStatus = TabMsg.AnalyzingNames(field.Title);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                _nameWait = wait;
                try
                {
                    long started = Environment.TickCount64;
                    while (Environment.TickCount64 - started < 10_000 &&
                        !await Services.PrincipalNames.WhenIdle(TimeSpan.FromMilliseconds(100), wait.Token))
                    {
                        if (!claim.IsCurrent) { metadataChanged = true; throw new OperationCanceledException(); }
                    }
                }
                catch (OperationCanceledException) when (!cts.IsCancellationRequested) { }
                finally { if (ReferenceEquals(_nameWait, wait)) _nameWait = null; }
            }
            cts.Token.ThrowIfCancellationRequested();
            var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool attached = false;
            claim.TryPublish(() => store.TryAtCount(count, () =>
            {
                if (left || !ReferenceEquals(_analysis, cts) || !ReferenceEquals(store, Listing.Store) ||
                    Listing.Sort.Field != SortField.Metadata || Listing.Sort.MetadataId != fieldId) return;
                lock (_analysisGate) _retainedAnalysis = retained;
                _analysisCompletion = new(retained, counts, Listing.ViewSpecVersion + 1, accepted);
                transferred = attached = true;
                ExplicitSortRequested?.Invoke(Listing.ViewSpecVersion + 1);
                Listing.Resort();
            }));
            if (!attached)
            {
                metadataChanged = !claim.IsCurrent;
                throw new OperationCanceledException();
            }
            AnalysisStatus = TabMsg.AnalyzingSorting(field.Title);
            await accepted.Task.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!left && ReferenceEquals(_analysis, cts))
            {
                if (transferred) RetireMetadataAnalysis(reportPartial: false);
                Banner = metadataChanged || !claim.IsCurrent ? TabMsg.StoppedByMetadata :
                    store.Count != count ? TabMsg.StoppedByListing :
                    counts.Prepared ? TabMsg.Canceled(counts.Completed, counts.Considered) :
                    TabMsg.CanceledEarly(counts.Completed, Math.Max(0, count - (count > 0 && store[0].Kind == EntryKind.Parent ? 1 : 0)));
            }
        }
        finally
        {
            Listing.Changed -= Moved;
            Closed -= ClosedTab;
            storeLease?.Dispose(); workerLease?.Dispose();
            if (!transferred) retained.Dispose();
            if (ReferenceEquals(_analysis, cts)) { _analysis = null; AnalysisStatus = null; }
        }
    }

    public bool CancelAnalysis()
    {
        if (_analysis is null || AnalysisStatus is null) return false;
        if (_nameWait is { } wait) wait.Cancel(); else _analysis.Cancel();
        return true;
    }
}
