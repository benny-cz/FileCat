using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Records;
using FileCat.Core.Resources;

namespace FileCat.Core.Metadata;

/// <summary>Optional native columns. Each producer uses the qualified metadata-only summary on the original subject.</summary>
public static class FileDetailsFields
{
    [Technical]
    public const string Allocated = "allocated", HardLinks = "hard-links", ReparseType = "reparse-type";
    /// <summary>A column value. A quiet one (Reparse type's "none") is a real value the list draws in muted text.</summary>
    /// <param name="Lines">
    /// What the value means, then any tag line ("Tag 0x…") or note, then where and when it was read ("Scope: …"). Tooltips
    /// lay the lines out by their kinds, and the inspection report indents them.
    /// </param>
    public sealed record Cell(string Text, IReadOnlyList<TipLine> Lines, IComparable? Key, bool Partial = false, bool Quiet = false)
    {
        /// <summary>The explanation as plain text, a line each.</summary>
        // l10n: technical (finished lines, each on a line of its own)
        public string Explanation => string.Join('\n', Lines.Select(line => line.Text));

        // A second read that says the same is the same value (MetadataService.Store tells a change by it).
        public bool Equals(Cell? other) => other is not null && Text == other.Text && Equals(Key, other.Key) &&
            Partial == other.Partial && Quiet == other.Quiet && Lines.SequenceEqual(other.Lines);

        public override int GetHashCode() => HashCode.Combine(Text, Key, Partial, Quiet);
    }

    /// <summary>What the Reparse type column shows for an ordinary item.</summary>
    public static LocalizedText NoReparseType => MetadataMsg.NoReparseTypeText;

    /// <summary>The title of the Reparse type column.</summary>
    public static LocalizedText ReparseTypeTitle => MetadataMsg.ReparseTypeText;

    public static IReadOnlyList<MetadataField> Create(IFileRecords records, bool windows)
    {
        MetadataField Field([Technical] string id, LocalizedText title, bool folders, Func<FileDetailsSnapshot, MetadataValue> select) =>
            new(id, title, MetadataCost.Cheap, _ => true,
                (path, ct) => Read(records, path, ct, select),
                value => (value as Cell)?.Text ?? "", RightAlign: id != ReparseType, SortKey: value => (value as Cell)?.Key, Folders: folders,
                RefreshAfter: TimeSpan.FromSeconds(20),
                NeedsExplanation: _ => true, ObservationLane: true, MetadataOnlyOnOffline: true, Quiet: value => (value as Cell)?.Quiet == true,
                Lines: value => (value as Cell)?.Lines ?? []);

        var fields = new List<MetadataField>
        {
            // As the Size column shows sizes, so the two compare at a glance and a large value keeps its unit in a narrow
            // column (exact bytes were cut to their leading digits); the tooltip gives the exact bytes.
            Field(Allocated, MetadataMsg.AllocatedText, true, snapshot => Value(snapshot, snapshot.Allocated,
                value => Fmt.Size(value, SizeStyle.Compact), value => value >= 0 ? value : null,
                snapshot.Kind == FileObjectKind.Directory
                    ? MetadataMsg.ThisDirectoryObjectsAllocationContentsNot
                    : MetadataMsg.FilesystemServerReportedAllocationNotExclusive,
                value => [Fmt.Size(value, SizeStyle.Exact)])),
            Field(HardLinks, MetadataMsg.HardLinksText, false, snapshot => snapshot.Kind == FileObjectKind.File && (!windows || FileDetailsTargets.IsOrdinaryWindowsEntry(snapshot))
                ? Value(snapshot, snapshot.LinkCount, value => Fmt.Count((long)value), value => value,
                    MetadataMsg.NamesThisRegularFileSharingExtents)
                : new(MetadataState.Unsupported, Detail: MetadataMsg.HardLinkCountsShownOnlyQualified)),
        };
        if (windows) fields.Add(Field(ReparseType, ReparseTypeTitle, true, ReparseValue));
        return fields;
    }

    /// <summary>
    /// A reparse point shows its type, explained with its tag; an item observed without one shows a quiet "none", so the
    /// column is never blank beside another column's numbers. "none" sorts before every type: a descending sort brings
    /// the reparse points to the top, while unknown tags and failed reads still sort last both ways.
    /// </summary>
    private static MetadataValue ReparseValue(FileDetailsSnapshot snapshot) => snapshot.ReparseTag.State == FactState.NotApplicable
        ? new(MetadataState.Available, new Cell(NoReparseType,
            [MetadataMsg.NoReparsePointObserved, MetadataMsg.WofHidesItsTag, Source(snapshot, snapshot.ReparseTag)], "", Quiet: true))
        : Value(snapshot, snapshot.ReparseTag, tag => ReparsePresentation.Describe(tag).Label,
            tag => ReparsePresentation.Describe(tag) is { Kind: not (ReparseKind.Unavailable or ReparseKind.Unknown) } known ? known.Label.ToString() : null,
            scope: null, ReparsePresentation.Explain);

    /// <summary>Where and when the value was read: its explanation's last line. A reader's source stays on one line.</summary>
    private static TipLine Source<T>(FileDetailsSnapshot snapshot, ObservedFact<T> fact) =>
        new(MetadataMsg.ValueSource(fact.Scope.DisplayName(), fact.Source, snapshot.ObservedAt.LocalDateTime), TipLineKind.Source);

    private static IReadOnlyList<TipLine> Lines(IEnumerable<TipLine> meaning, string? note, TipLine source) =>
        [.. meaning, .. string.IsNullOrWhiteSpace(note) ? [] : new TipLine[] { note }, source];

    private static MetadataValue Read(IFileRecords records, string path, CancellationToken ct, Func<FileDetailsSnapshot, MetadataValue> select)
    {
        if (!records.IsSupported) return new(MetadataState.Unsupported, Detail: MetadataMsg.QualifiedFilesystemMetadataReaderUnavailable);
        try { return select(records.ReadSummary(path, ct)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(MetadataState.Absent, Detail: MetadataMsg.OriginalFilesystemItemNoLongerAvailable, Observation: MetadataObservation.Gone);
        }
    }

    private static LocalizedText? Part([DisplayText] string? text) => string.IsNullOrWhiteSpace(text) ? null : LocalizedText.Rendered(text);

    private static MetadataValue Value<T>(FileDetailsSnapshot snapshot, ObservedFact<T> fact, Func<T, string> format,
        Func<T, IComparable?> key, string? scope, Func<T, IReadOnlyList<TipLine>>? explain = null)
    {
        var source = Source(snapshot, fact);
        if (fact.State == FactState.Known && fact.Value is { } value)
        {
            if (value is long length && length < 0) return new(MetadataState.Failed, Detail: MetadataMsg.NativeAllocationNegativeNoNumericValue);
            return new(MetadataState.Available, new Cell(format(value), Lines(explain?.Invoke(value) ?? [], scope, source), key(value)));
        }
        string? reason = fact.Reason?.ToString().ReplaceLineEndings(" ");
        // Without a value the detail reaches the list as one escaped text, so it stays on one line.
        string detail = Fmt.Sentences(Part(scope), Part(reason), Part(source.Text)).ToString();
        return fact.State switch
        {
            FactState.NotApplicable => new(MetadataState.Absent, Detail: detail),
            FactState.Missing => new(MetadataState.Absent, Detail: detail, Observation: MetadataObservation.Gone),
            FactState.Denied => new(MetadataState.Denied, Detail: detail),
            FactState.Failed or FactState.Changed => new(MetadataState.Failed, Detail: detail),
            FactState.Partial => new(MetadataState.Available, new Cell(MetadataMsg.Partial,
                Lines(string.IsNullOrWhiteSpace(scope) ? [] : [scope], reason, source), null, Partial: true)),
            _ => new(MetadataState.Unsupported, Detail: detail),
        };
    }
}
