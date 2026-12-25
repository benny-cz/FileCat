using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

public enum FactState { Known, NotInspected, NotApplicable, Unsupported, Denied, Missing, Changed, Partial, Failed }

public static class FactStateText
{
    /// <summary>How far FileCat got with one value, in a word or two.</summary>
    public static LocalizedText DisplayName(this FactState state) => NamesMsg.FactStateNameText(state);
}

public enum FactScope { Entry, MainData, NamedStream, AllForks, DirectoryPolicy, Namespace, Dataset, Volume, ExtentSample }

public static class FactScopeText
{
    /// <summary>What a value is about, in a word or two.</summary>
    public static LocalizedText DisplayName(this FactScope scope) => NamesMsg.FactScopeNameText(scope);
}

public enum FileObjectKind { Unknown, File, Directory, SymbolicLink, Fifo, Socket, CharacterDevice, BlockDevice }

public static class FileObjectKindText
{
    /// <summary>What an item is, in a word or two.</summary>
    public static LocalizedText DisplayName(this FileObjectKind kind) => NamesMsg.FileObjectKindNameText(kind);
}

public enum ReportContentKind { Unknown, MetadataOnly, Payload }
public enum FileDetailsPolicy { MetadataOnly }

/// <param name="Source">Where the value was read: the system's own name of a call, a function or a file, and what has to be known about it.</param>
/// <param name="Reason">Why there is no value, where the state alone does not say it.</param>
public sealed record ObservedFact<T>(FactState State, T? Value, FactScope Scope, LocalizedText Source, LocalizedText? Reason = null)
{
    public static ObservedFact<T> Known(T value, FactScope scope, LocalizedText source) => new(FactState.Known, value, scope, source);
    public static ObservedFact<T> Unavailable(FactState state, FactScope scope, LocalizedText source, LocalizedText reason) => new(state, default, scope, source, reason);

    /// <summary>The value as <paramref name="format"/> writes it, or why there is none.</summary>
    public LocalizedText Describe(Func<T, LocalizedText> format) => State == FactState.Known && Value is { } value ? format(value)
        : Reason is { IsEmpty: false } reason ? Fmt.LabelValue(State.DisplayName(), reason) : State.DisplayName();
}

/// <summary>Detached evidence, never a lifetime pin or permission to mutate.</summary>
public sealed record DetailsIdentity(string Device, string Object)
{
    /// <summary>Windows returned it for the held object (FileIdInfo): the volume's 64 bits and the file's 128 bits, both in hexadecimal digits.</summary>
    public bool WindowsFileId { get; init; }
}

/// <summary>An explicit destination check, recorded independently of the source link snapshot.</summary>
public sealed record FileDetailsTargetCheck(string? ResolvedPath, DateTimeOffset CheckedAt, ObservedFact<FileObjectKind> Kind);

public sealed record FileDetailsSnapshot(string Path, DateTimeOffset ObservedAt, Guid Revision)
{
    public FileObjectKind Kind { get; init; }
    public ObservedFact<DetailsIdentity> Identity { get; init; } = Unknown<DetailsIdentity>(FactScope.Entry);
    public ObservedFact<string> FileSystem { get; init; } = Unknown<string>(FactScope.Volume);
    public ObservedFact<long> LogicalSize { get; init; } = Unknown<long>(FactScope.MainData);
    public ObservedFact<long> Allocated { get; init; } = Unknown<long>(FactScope.Entry);
    public ObservedFact<uint> LinkCount { get; init; } = Unknown<uint>(FactScope.Entry);
    public ObservedFact<ulong> NativeAttributes { get; init; } = Unknown<ulong>(FactScope.Entry);

    /// <summary>Windows: the item is a reparse point, also when the query that names its type failed (<see cref="ReparseTag"/>).</summary>
    public bool ReparsePoint { get; init; }
    public ObservedFact<uint> ReparseTag { get; init; } = Unknown<uint>(FactScope.Entry);
    public ObservedFact<StoredLinkTarget> Target { get; init; } = Unknown<StoredLinkTarget>(FactScope.Entry);
    public ObservedFact<bool> Compression { get; init; } = Unknown<bool>(FactScope.MainData);
    public ObservedFact<bool> FileEncryption { get; init; } = Unknown<bool>(FactScope.Entry);
    public ObservedFact<bool> Sparse { get; init; } = Unknown<bool>(FactScope.MainData);
    public LocalizedText CompressionLabel { get; init; } = RecordsMsg.RecordedCompressionFlagText;
    public LocalizedText EncryptionLabel { get; init; } = RecordsMsg.RecordedFileEncryptionFlagText;
    public ObservedFact<LocalizedText> Restrictions { get; init; } = Unknown<LocalizedText>(FactScope.Entry);
    public ObservedFact<CloudObservation> Cloud { get; init; } = Unknown<CloudObservation>(FactScope.Entry);
    public ObservedFact<uint> UnixMode { get; init; } = Unknown<uint>(FactScope.Entry);
    public ObservedFact<uint> Owner { get; init; } = Unknown<uint>(FactScope.Entry);
    public ObservedFact<uint> Group { get; init; } = Unknown<uint>(FactScope.Entry);

    /// <summary>
    /// Linux (I612): the item is the root of a mount that does not show the whole of its source file system (a bind mount of
    /// a folder, a Btrfs subvolume), and this is the part it shows: mountinfo's root field, as findmnt's FSROOT. Null for
    /// every other item.
    /// </summary>
    public ObservedFact<string>? SourceRoot { get; init; }
    public ImmutableArray<LocalizedText> Notes { get; init; } = [];

    public static ObservedFact<T> Unknown<T>(FactScope scope, LocalizedText? reason = null) =>
        ObservedFact<T>.Unavailable(FactState.NotInspected, scope, ReportValues.Code("FileCat"), reason ?? RecordsMsg.NoQualifiedObservationRequestedText);

    public InspectionReport ToReport() => ToReport(null);

    public InspectionReport ToReport(FileDetailsTargetCheck? targetCheck)
    {
        var kind = ReparseTag.State == FactState.Known ? ReparsePresentation.Describe(ReparseTag.Value).Label
            : ReparsePoint ? RecordsMsg.ReparsePointTypeUnavailableText : Kind.DisplayName();
        var item = new List<InspectionField> { (RecordsMsg.PathText, ReportValues.LocalPath(Path)), (RecordsMsg.KindText, kind),
            (RecordsMsg.ObservedText, Stamp(ObservedAt)), (RecordsMsg.ScopeText, RecordsMsg.FocusedItemOnlyText),
            (RecordsMsg.FileSystemText, FileSystem.Describe(ReportValues.Outside)) };
        if (SourceRoot is { } sourceRoot) item.Add((RecordsMsg.SourceRootText, sourceRoot.Describe(RecordText.Shown)));
        var sections = new List<InspectionSection> { new(RecordsMsg.ItemText, item) };
        if (Target.State == FactState.Known && Target.Value is { } target)
        {
            string? calculated = targetCheck?.ResolvedPath
                ?? (FileDetailsTargets.TryResolve(this, OperatingSystem.IsWindows(), out string path, out _) ? path : null);
            var fields = new List<InspectionField> { (RecordsMsg.StoredPathText, ReportValues.Outside(target.SubstituteName)),
                (RecordsMsg.PrintNameText, ReportValues.Outside(target.PrintName)),
                (RecordsMsg.RelativeText, target.Relative ? RecordsMsg.YesText : RecordsMsg.NoText),
                (RecordsMsg.CalculatedPathText, calculated is null ? RecordsMsg.UnavailableText : ReportValues.LocalPath(calculated)),
                (RecordsMsg.ObservationText, Target.Source),
                (RecordsMsg.TargetStatusText, targetCheck?.Kind.Describe(FileObjectKindText.DisplayName) ?? RecordsMsg.NotCheckedText) };
            if (targetCheck is not null) fields.Add((RecordsMsg.TargetCheckedText, Stamp(targetCheck.CheckedAt)));
            sections.Add(new(RecordsMsg.TargetText, fields) { Lines = [RecordsMsg.LinkObjectInspectedTargetNotReadText] });
        }
        else if (Kind == FileObjectKind.SymbolicLink || ReparseTag.State == FactState.Known && ReparseTag.Value == ReparseLinks.MountPointTag)
            sections.Add(new(RecordsMsg.TargetText, [(RecordsMsg.StoredPathText, Target.Describe(t => ReportValues.Outside(t.SubstituteName))),
                (RecordsMsg.CalculatedPathText, RecordsMsg.UnavailableText), (RecordsMsg.ObservationText, Target.Source),
                (RecordsMsg.TargetStatusText, RecordsMsg.NotCheckedText)]));
        sections.Add(new(RecordsMsg.StorageText, [(RecordsMsg.LogicalSizeText, LogicalSize.Describe(RecordText.Bytes)),
            (RecordsMsg.AllocatedText, Fmt.Parts(Allocated.Describe(RecordText.Bytes), Allocated.Scope.DisplayName(), Allocated.Source)),
            (FlagLabel(CompressionLabel, Compression), Compression.Describe(OnOff)),
            (FlagLabel(EncryptionLabel, FileEncryption), FileEncryption.Describe(OnOff)),
            (RecordsMsg.SparseIndicationText, Sparse.Describe(OnOff))])
            { Lines = [Kind == FileObjectKind.Directory ? RecordsMsg.AllocationBelongsToDirectoryObjectText : RecordsMsg.AllocatedSpaceNotDeletionSavingText] });
        sections.Add(new(RecordsMsg.SharingText, [
            (Kind == FileObjectKind.File ? RecordsMsg.NamesForThisFileText : RecordsMsg.NativeLinkCountText, LinkCount.Describe(links => ReportValues.Count(links))),
            (RecordsMsg.ExtentSharingText, RecordsMsg.NotInspectedText)]));
        bool hasUnixMode = UnixMode.State == FactState.Known;
        var access = new List<LocalizedText> { hasUnixMode ? RecordsMsg.AclsAffectEffectiveAccessText : RecordsMsg.RecordedAttributesNotAccessDecisionText };
        if (hasUnixMode && Kind is FileObjectKind.File or FileObjectKind.Directory)
        {
            var mode = (UnixFileMode)UnixMode.Value;
            if ((mode & UnixFileMode.OtherWrite) != 0) access.Add(RecordsMsg.OtherUserWriteBitSetText);
            if (Kind == FileObjectKind.Directory && (mode & UnixFileMode.StickyBit) != 0)
                access.Add(UnixPermissions.StickyDirectoryRestriction);
            if (Kind == FileObjectKind.File && (mode & (UnixFileMode.SetUser | UnixFileMode.SetGroup)) != 0)
            {
                if ((mode & UnixFileMode.SetUser) != 0) access.Add(RecordsMsg.RecordedSetUserIdAttributeText);
                if ((mode & UnixFileMode.SetGroup) != 0) access.Add(RecordsMsg.RecordedSetGroupIdAttributeText);
                access.Add(UnixPermissions.SetIdSuppression);
            }
        }
        sections.Add(new(RecordsMsg.AccessText, [(RecordsMsg.RecordedModeText, UnixMode.Describe(v => ReportValues.Code(UnixPermissions.Octal((UnixFileMode)v)))),
            (RecordsMsg.OwnerIdText, Owner.Describe(id => ReportValues.Plain(id))), (RecordsMsg.GroupIdText, Group.Describe(id => ReportValues.Plain(id))),
            (RecordsMsg.RecordedRestrictionsText, Restrictions.Describe(words => words))])
            { Lines = access });
        sections.Add(new(RecordsMsg.ExtraDataText, [(RecordsMsg.StreamsEasXattrsAndForksText, RecordsMsg.NotInspectedText)]));
        if (Cloud.State == FactState.Known && Cloud.Value is { } cloud)
            sections.Add(new(RecordsMsg.ProviderManagementText, [(RecordsMsg.PinPolicyText, cloud.PinPolicy),
                (RecordsMsg.LocalContentText, cloud.LocalContent),
                (RecordsMsg.SynchronizationText, cloud.Synchronization), (RecordsMsg.ProviderIdentityText, RecordsMsg.NotInspectedText)]));
        sections.Add(new(RecordsMsg.LocationText, [(RecordsMsg.VolumeDatasetEncryptionText, RecordsMsg.NotInspectedText),
            (RecordsMsg.IdentityEvidenceText, Identity.Describe(v => ReportValues.Code($"{v.Device} / {v.Object}")))])
            { Lines = [RecordsMsg.FileCatRequestsMetadataNotContentText, RecordsMsg.OnlyFinalComponentInspectedText, .. Notes] });
        return new(RecordsMsg.FileSystemDetailsText, sections.ToImmutableArray(), []);
    }

    private static LocalizedText OnOff(bool value) => value ? RecordsMsg.OnText : RecordsMsg.OffText;

    /// <summary>The name of a flag; on a folder it may say what new items in it get.</summary>
    private static LocalizedText FlagLabel(LocalizedText label, ObservedFact<bool> flag) =>
        flag.Scope == FactScope.DirectoryPolicy ? RecordsMsg.LabelCreationDefaultText(label) : label;

    private static LocalizedText Stamp(DateTimeOffset time) => ReportValues.Code(time.ToString("O", CultureInfo.InvariantCulture));
}

/// <summary>A paired basic/full observation. Unqualified payload and raw-volume acquisition are omitted before reading.</summary>
public sealed record FileDetailsReport(FileDetailsSnapshot Summary, InspectionReport Technical, ReportContentKind ContentKind)
{
    /// <summary>The names by which code finds the item's four times in <see cref="Technical"/>; nobody sees them.</summary>
    [Tokens]
    public static class Keys
    {
        public const string Created = "Created";
        public const string Accessed = "Accessed";
        public const string Modified = "Modified";
        public const string Changed = "Changed";
    }

    public static LocalizedText OmissionNotice => RecordsMsg.OmissionNoticeText;
    public string ToText() => ToText(null);
    public string ToText(FileDetailsTargetCheck? targetCheck) => Summary.ToReport(targetCheck).ToText() + Environment.NewLine + Technical.ToText();
    public static FileDetailsReport Metadata(FileDetailsSnapshot summary, params InspectionSection[] sections) => new(summary,
        new InspectionReport(RecordsMsg.FullRecordMetadataOnlyText, sections.ToImmutableArray(), [OmissionNotice]), ReportContentKind.MetadataOnly);
}
