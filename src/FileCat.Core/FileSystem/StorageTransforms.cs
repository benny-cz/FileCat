using System.Collections.Immutable;
using System.Text.Json.Serialization;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.FileSystem;

public enum StorageAction { Compress, RemoveCompression, EncryptEfs, DecryptEfs }
public enum StorageScope { SelectedItems, ExistingDescendants }
public enum StorageObservationState { Enabled, Disabled, Unknown, Unsupported }
public enum StorageReasonKind { WindowsLimitation, FileCatBoundary, PermissionOrPolicy, TransientFailure, IdentityChanged, Unknown }
public enum StorageEffect { Changed, AlreadySatisfied, Skipped, Failed, Uncertain, NotProcessed }

public static class StorageFactText
{
    public static LocalizedText DisplayName(this StorageObservationState state) => NamesMsg.StorageObservationStateNameText(state);
    public static LocalizedText DisplayName(this StorageReasonKind kind) => NamesMsg.StorageReasonKindNameText(kind);
    public static LocalizedText DisplayName(this StorageEffect effect) => NamesMsg.StorageEffectNameText(effect);
}

/// <summary>
/// Why a storage change is not possible or did not happen: a stable code and a sentence. Journals and reports keep the
/// sentence in English (<see cref="Message"/>); windows show it in the language of the interface (<see cref="Text"/>).
/// </summary>
public sealed record StorageProblem
{
    /// <summary>This system or build has no EFS at all. Its commands are not listed; for any other problem they are, dimmed, and say it.</summary>
    [Technical]
    internal const string NoEfsCode = "efs-unavailable";

    /// <summary>The longest sentence that a journal keeps, in UTF-16 units.</summary>
    private const int MaxMessage = 2000;

    private readonly LocalizedText? _text;

    public StorageProblem(StorageReasonKind kind, [Technical] string code, LocalizedText text, bool isError)
        : this(isError, kind, code, Bounded(text.ToEnglish())) => _text = text;

    /// <summary>A problem as a journal recorded it.</summary>
    [JsonConstructor]
    private StorageProblem(bool isError, StorageReasonKind kind, [Technical] string code, [Technical] string message) =>
        (Kind, Code, Message, IsError) = (kind, code, message, isError);

    public StorageReasonKind Kind { get; }
    [Technical]
    public string Code { get; }
    /// <summary>The sentence in English, as journals and reports keep it.</summary>
    [Technical]
    public string Message { get; }
    public bool IsError { get; }

    /// <summary>The sentence for people. Of a problem that was read from a journal it is the English one.</summary>
    [JsonIgnore]
    public LocalizedText Text => _text ?? LocalizedText.FromStored(null, Message);

    /// <summary>Equal problems have equal records; the language of the interface plays no part.</summary>
    public bool Equals(StorageProblem? other) =>
        other is not null && Kind == other.Kind && Code == other.Code && Message == other.Message && IsError == other.IsError;

    public override int GetHashCode() => HashCode.Combine(Kind, Code, Message, IsError);

    private static string Bounded(string message) => message.Length <= MaxMessage ? message
        : message[..(char.IsHighSurrogate(message[MaxMessage - 1]) ? MaxMessage - 1 : MaxMessage)];
}

public sealed class StorageInspectionException : IOException
{
    public StorageInspectionException(StorageProblem problem, Exception? inner = null) : base(problem.Text.ToString(), inner)
    {
        Problem = problem;
        Fault.Attach(this, problem.Text);
    }

    public StorageProblem Problem { get; }
}

/// <summary>Preparation found that the item's key cannot be reached now, though its provider might still answer if
/// Windows is allowed to wait for it (a removed smart card, for example). The job asks before letting Windows wait.</summary>
internal sealed class StorageKeyWaitException : IOException
{
    private readonly Action _proceed;

    internal StorageKeyWaitException(StorageProblem problem, Action proceed) : base(problem.Text.ToString())
    {
        (Problem, _proceed) = (problem, proceed);
        Fault.Attach(this, problem.Text);
    }

    internal StorageProblem Problem { get; }

    /// <summary>Lets the same held item's next preparation go on to the step that makes Windows wait for the key.</summary>
    internal void Proceed() => _proceed();
}
public sealed record StorageObjectIdentity(ulong Volume, string ObjectId)
{
    /// <summary>Verified native volume binding. Serial numbers alone may collide between cloned volumes.</summary>
    public string? VolumeBinding { get; init; }
}
public sealed record StorageObservation(StorageObservationState Compression, StorageObservationState Efs,
    StorageObjectIdentity Identity, bool IsDirectory, StorageProblem? Ineligible);
public sealed record StorageMutationResult(StorageObservation Before, StorageObservation? After, StorageEffect Effect, StorageProblem? Problem)
{
    public bool NativeCallAttempted { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StorageEfsResultKeys? EfsKeys { get; init; }
}
public sealed record StorageTarget(ItemRef Source, string Path);

/// <summary>Native lifetime pin. Portable callers never receive a Windows handle.</summary>
public interface IStorageReviewLease : IDisposable
{
    StorageTarget Target { get; }
    StorageObservation Observation { get; }
    bool IsAlive { get; }
}

/// <summary>Platform-owned held traversal; each acquired object is observed/mutated through its own held lease.</summary>
public interface IStorageTraversal : IDisposable
{
    IStorageObjectLease Root { get; }
    /// <summary>Current verified held ancestors of Root, in outermost-to-parent order. The root itself is excluded.</summary>
    IReadOnlyList<StorageObjectIdentity> RootAncestors(CancellationToken ct);
    IEnumerable<IStorageObjectLease> Children(IStorageObjectLease directory, CancellationToken ct);
    /// <summary>Per-child failures preserve cursor progress. A retry remains bound to the live parent and original
    /// cursor entry; it never resolves a new standalone pathname.</summary>
    IEnumerable<StorageTraversalEntry> Entries(IStorageObjectLease directory, CancellationToken ct)
    {
        foreach (var child in Children(directory, ct)) yield return new(child.Path, null, child, null);
    }
}

public sealed record StorageTraversalEntry(string Path, bool? IsDirectory, IStorageObjectLease? Object, StorageProblem? Problem)
{
    public Func<CancellationToken, StorageTraversalEntry>? Retry { get; init; }
}

public interface IStorageObjectLease : IDisposable
{
    string Path { get; }
    /// <summary>Identity captured when this exact held object was admitted. It grants no authority after disposal.</summary>
    StorageObjectIdentity Identity { get; }
    StorageObservation Observe(CancellationToken ct);
    /// <summary>Acquires and validates any required mutation handle before durable intent/call admission.</summary>
    StorageObservation PrepareMutation(StorageAction action, CancellationToken ct);
    /// <summary>After durable intent and atomic job admission; no cancellation throw may bypass its postcondition.</summary>
    StorageMutationResult ApplyAdmitted(StorageAction action);
    /// <summary>
    /// The file bytes <paramref name="action"/> rewrites in this object, by the facts observed when it was admitted: its
    /// data length when the action would change it, else 0 (a folder, an item already in that state, or one the action
    /// leaves alone). Only the job's time estimate uses it, against <see cref="IStorageTransforms.StartScopeCount"/>.
    /// </summary>
    long RewrittenBytes(StorageAction action) => 0;
}

/// <summary>Where an adapter's advisory scope count goes: a time estimate's denominator, never an outcome.</summary>
public interface IStorageScopeCountSink
{
    /// <summary>More of the scope was found: items, and the file bytes the action rewrites in them.</summary>
    void Add(long items, long rewrittenBytes);
    /// <summary>The count ended: <paramref name="complete"/> when every root was counted, false when it was abandoned.</summary>
    void End(bool complete);
    /// <summary>Called between listings: blocks while the job is paused, so a paused job leaves the drive alone.</summary>
    void WaitWhilePaused(CancellationToken ct);
}

public interface IStorageTransforms
{
    StorageProblem? Unavailable(StorageAction action);
    IStorageReviewLease InspectRoot(StorageTarget target, StorageAction? action, CancellationToken ct);
    /// <summary>Pure eligibility from retained bound observations; null requests fresh inspection. No native I/O.</summary>
    StorageObservation? EvaluatePinnedRoot(IStorageReviewLease root, StorageAction? action) => null;
    /// <summary>Refresh the original live pin. Never acquire a replacement pin for a previously bound root.</summary>
    StorageObservation InspectPinnedRoot(IStorageReviewLease root, StorageAction? action, CancellationToken ct) =>
        throw Fault.New<NotSupportedException>(FileSystemMsg.PinnedRootReinspectionUnavailableThisAdapterText);
    IStorageTraversal OpenReviewedRoot(IStorageReviewLease root, StorageAction action, CancellationToken ct);
    /// <summary>
    /// Starts an advisory count of an approved scope beside the job's held walk: its items, and the file bytes the action
    /// rewrites in them, as <see cref="IStorageObjectLease.RewrittenBytes"/> measures them. It reads directory listings
    /// only, follows no reparse point and decides nothing; the held walk decides every outcome. Disposing the returned
    /// owner stops the count and waits briefly for it. Null when this adapter does not count: the job then claims no time.
    /// </summary>
    IDisposable? StartScopeCount(IReadOnlyList<IStorageReviewLease> roots, StorageAction action, StorageScope scope,
        IStorageScopeCountSink sink) => null;
}

/// <summary>No storage adapter: every action is unavailable, with the composition's specific reason when it gives one.</summary>
/// <param name="efs">Why FileCat does not change EFS, on a Windows that has it.</param>
public sealed class NoStorageTransforms(StorageProblem? reason = null, StorageProblem? efs = null) : IStorageTransforms
{
    internal StorageProblem? EfsReason => efs;
    public StorageProblem Unavailable(StorageAction action) =>
        (action is StorageAction.EncryptEfs or StorageAction.DecryptEfs ? efs : null) ?? reason ?? (OperatingSystem.IsWindows()
        ? new(StorageReasonKind.FileCatBoundary, "build-unqualified", FileSystemMsg.NtfsStorageChangesNotEnabledThisText, false)
        : new(StorageReasonKind.WindowsLimitation, "platform", FileSystemMsg.NtfsCompressionRequiresQualifiedWindowsNtfsText, false));
    public IStorageReviewLease InspectRoot(StorageTarget target, StorageAction? action, CancellationToken ct) => throw Fault.New<NotSupportedException>(FileSystemMsg.StorageTransformationsUnsupportedThisPlatformText);
    public IStorageTraversal OpenReviewedRoot(IStorageReviewLease root, StorageAction action, CancellationToken ct) => throw Fault.New<NotSupportedException>(Unavailable(action).Text);
}

/// <summary>Lexical unnamed-stream admission before any pin, deduplication, review handoff or mutation.</summary>
public static class StoragePaths
{
    public static bool IsOrdinaryLocalPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\0') || path.Contains('/') || path.Length > 32767) return false;
        ReadOnlySpan<char> value = path.AsSpan();
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value[4..];
        int root;
        if (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\') root = 3;
        else if (value.Length >= 45 && value.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) && value[43] == '}' && value[44] == '\\'
            && path.StartsWith(@"\\?\", StringComparison.Ordinal) && Guid.TryParse(value.Slice(6, 38), out _)) root = 45;
        else return false;
        if (value[root..].Contains(':')) return false;
        var tail = value[root..];
        while (!tail.IsEmpty)
        {
            int slash = tail.IndexOf('\\');
            var component = slash < 0 ? tail : tail[..slash];
            if (!IsChildName(component)) return false;
            if (slash < 0) break;
            tail = tail[(slash + 1)..];
        }
        return true;
    }

    public static bool IsChildName(ReadOnlySpan<char> name) => !name.IsEmpty && !name.SequenceEqual(".") && !name.SequenceEqual("..")
        && name.IndexOfAny('\\', '/', ':') < 0 && name.IndexOfAny('\0', '*', '?') < 0;

    /// <summary>Pure captured-reference validation. No provider resolution or filesystem access.</summary>
    public static StorageProblem? SourceProblem(ItemRef? source) => SourceProblem(source, StorageFeature.NtfsCompression);

    internal static StorageProblem? SourceProblem(ItemRef? source, StorageFeature feature)
    {
        var text = source switch
        {
            null => FileSystemMsg.CapturedItemUnavailableText,
            { Kind: not (EntryKind.File or EntryKind.Directory) } => FileSystemMsg.ItemKindCannotUseFeatureText(feature),
            _ when !source.Parent.IsFileSystem || source.Parent.Container is not null || source.Parent.Session is not null =>
                FileSystemMsg.ItemNotOrdinaryLocalOriginalText(feature),
            _ when !IsChildName(source.Name) => FileSystemMsg.CapturedNameHasPathSyntaxText,
            _ when !IsOrdinaryLocalPath(source.Parent.Path) => FileSystemMsg.LocationNotOrdinaryWindowsPathText,
            _ when !IsOrdinaryLocalPath(source.Parent.Path.TrimEnd('\\') + "\\" + source.Name) => FileSystemMsg.StoragePathInvalidOrTooLongText,
            _ => null,
        };
        return text is null ? null : new(StorageReasonKind.FileCatBoundary, "source-path", text, false);
    }

    public static ImmutableArray<StorageTarget> Capture(IReadOnlyList<ItemRef> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count is < 1 or > 64) throw Fault.Attach(new ArgumentException(FileSystemMsg.SelectBetween164Roots, nameof(sources)), FileSystemMsg.SelectBetween164RootsText);
        var result = ImmutableArray.CreateBuilder<StorageTarget>(sources.Count);
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (SourceProblem(source) is { } problem) throw Fault.Attach(new ArgumentException(problem.Text.ToString(), nameof(sources)), problem.Text);
            // This is the Windows target grammar, even in portable fake tests. Host Path.Join would change the spelling
            // on Unix. Keep only the bounded original filesystem reference, without unrelated provider payloads.
            string path = source.Parent.Path.TrimEnd('\\') + "\\" + source.Name;
            if (!IsOrdinaryLocalPath(path)) throw Fault.Attach(new ArgumentException(FileSystemMsg.CapturedStoragePathInvalid, nameof(sources)), FileSystemMsg.CapturedStoragePathInvalidText);
            var captured = new ItemRef(Location.FileSystem(source.Parent.Path), source.Name, source.Kind, source.Size, source.Modified)
            { Flags = source.Flags, NativeAttributes = source.NativeAttributes, NativeReparseTag = source.NativeReparseTag };
            result.Add(new(captured, path));
        }
        return result.MoveToImmutable();
    }
}
