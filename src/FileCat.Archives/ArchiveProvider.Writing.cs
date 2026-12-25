using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Archives;

public sealed partial class ArchiveProvider
{
    private sealed record DirectoryRevision(string? ArchiveRevision, LocalizedText? ArchiveMutationProblem) : IArchiveMemberRevision;
    private static readonly IReadOnlyDictionary<ArchiveKind, ArchiveWriteProfile> WriteProfiles =
        new Dictionary<ArchiveKind, ArchiveWriteProfile>
        {
            [ArchiveKind.Tar] = new(ArchiveWriteFormat.Tar), [ArchiveKind.TarGzip] = new(ArchiveWriteFormat.TarGzip),
            [ArchiveKind.TarBzip2] = new(ArchiveWriteFormat.TarBzip2), [ArchiveKind.TarZstd] = new(ArchiveWriteFormat.TarZstd),
            [ArchiveKind.Rar] = ArchiveWriteProfile.ForRar5(), [ArchiveKind.SevenZip] = ArchiveWriteProfile.ForSevenZip(new(ArchiveSevenZipCodec.Lzma2), compressionLevel: 3),
            [ArchiveKind.Cab] = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            // AW7: one payload per standalone stream. The profile is only a request; assessment admits the actual wrapper.
            [ArchiveKind.Gzip] = new(ArchiveWriteFormat.Gzip), [ArchiveKind.Bzip2] = new(ArchiveWriteFormat.Bzip2), [ArchiveKind.Zstd] = new(ArchiveWriteFormat.Zstd),
        };

    /// <summary>
    /// Whether <paramref name="location"/> is inside a standalone .gz/.bz2/.zst file FileCat could write (AW7): its one virtual
    /// member is replaced or edited only as a whole, and it has no folders or other members.
    /// </summary>
    public bool IsStandaloneTarget(Location location) =>
        TryGetWriteTarget(location, out _, out var profile) && ArchiveStandalone.IsStandalone(profile.Format);

    /// <summary>The name shown for a standalone file's one member: the outer name without its suffix (display only).</summary>
    public static string StandaloneMemberDisplayName(string archivePath, ArchiveWriteFormat format)
    {
        string name = Path.GetFileName(archivePath), suffix = ArchiveStandalone.Suffix(format);
        // l10n: technical (the end of a member's file name)
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name[..^suffix.Length] : name + ".data";
    }

    // Trusted composition supplies a cheap capability probe. Actual bytes require a fresh complete native review.
    internal Func<ArchivePlan, ArchiveJobAvailability>? MutationAvailability { get; set; }

    /// <summary>Listings of archives up to this size read their revision in the background as soon as they are shown.</summary>
    internal long RevisionReadLimit { get; set; } = ArchiveListingRevision.DefaultBackgroundLimit;

    // Revisions already read, by listing token, so rows still on screen resolve after their index left the cache.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _resolvedRevisions = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _resolvedOrder = new();
    private void RememberRevision(string token, string revision)
    {
        if (!_resolvedRevisions.TryAdd(token, revision)) return;
        _resolvedOrder.Enqueue(token);
        while (_resolvedOrder.Count > 256 && _resolvedOrder.TryDequeue(out var oldest)) _resolvedRevisions.TryRemove(oldest, out _);
    }

    internal bool TryGetWriteTarget(Location location, out string path, out ArchiveWriteProfile profile)
    {
        path = string.Empty; profile = null!;
        if (location.Scheme != Schemes.Archive || location.Container is not { IsFileSystem: true } container ||
            !Path.IsPathFullyQualified(container.Path)) return false;
        if (OperatingSystem.IsWindows() && (PathUtil.IsUncPath(container.Path) ||
            container.Path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))) return false;
        var kind = ArchiveFormats.KindOf(location.Session, Path.GetFileName(container.Path));
        if (kind is null || !WriteProfiles.TryGetValue(kind.Value, out var selected)) return false;
        path = container.Path; profile = selected; return true;
    }

    /// <summary>Why this archive cannot be changed here, specifically (plan §11.6), without reading the archive.</summary>
    internal LocalizedText ReadOnlyReason(Location location)
    {
        if (location.Scheme == Schemes.Archive && location.Container is { IsFileSystem: false })
            return FormatsMsg.ArchivesInsideOtherArchivesReadOnlyText;
        if (location.Scheme == Schemes.Archive && location.Session == nameof(ArchiveKind.EmbeddedCabinets))
            return Cab.EmbeddedCabinetHostReader.ReadOnlyText;
        if (location.Container is { IsFileSystem: true } container && OperatingSystem.IsWindows() &&
            (PathUtil.IsUncPath(container.Path) || container.Path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)))
            return FormatsMsg.ArchivesNetworkSharesReadOnlySafeText;
        if (!TryGetWriteTarget(location, out _, out _)) return FormatsMsg.FileCatCannotWriteThisArchiveFormatText;
        if (IsStandaloneTarget(location) && !MutationState(location).Available)
            return FormatsMsg.ReplacingCompressedContentsNotAvailableHereText;
        var state = MutationState(location);
        if (state.Available) return CachedWriteRefusal(location) ?? FormatsMsg.ThisArchiveCantChangedRightNowText;
        return ReferenceEquals(state, ArchiveJobAvailability.Unqualified) || state.Reason is null
            ? FormatsMsg.WritingThisArchiveFormatNotAvailableText
            : state.Reason;
    }

    private ArchiveJobAvailability MutationState(Location location) =>
        TryGetWriteTarget(location, out string path, out var profile)
            ? MutationAvailability?.Invoke(new(path, null, [], Profile: profile)) ?? ArchiveJobAvailability.Unqualified
            : ArchiveJobAvailability.Unqualified;

    private LocalizedText? MemberMutationProblem(Location location)
    {
        foreach (var index in _cache.Values)
        {
            if (!string.Equals(index.ContainerPath, location.Container?.Path, StringComparison.Ordinal) || index.ContainerSession != location.Session) continue;
            if (index.Revision is not { } revision) return FormatsMsg.RefreshThisArchiveBeforeChangingItsText;
            return revision.Problem;
        }
        return null;
    }

    private LocalizedText? CachedWriteRefusal(Location location)
    {
        foreach (var index in _cache.Values)
            if (string.Equals(index.ContainerPath, location.Container?.Path, StringComparison.Ordinal) &&
                index.ContainerSession == location.Session)
                return index.WriteRefusal;
        return null;
    }

    private static bool IsCabinet(Location location) => location.Scheme == Schemes.Archive &&
        ArchiveFormats.KindOf(location.Session, Path.GetFileName(location.Container?.Path ?? string.Empty)) == ArchiveKind.Cab;

    // Provisional UI hint only: no parsing or filesystem calls. Strict command-time review resolves stale/hidden data.
    internal bool? CachedDirectoryHint(Location location)
    {
        if (location.Path.Length == 0) return true;
        foreach (var index in _cache.Values)
        {
            if (!string.Equals(index.ContainerPath, location.Container?.Path, StringComparison.Ordinal) || index.ContainerSession != location.Session) continue;
            if (index.Children.ContainsKey(location.Path)) return true;
            return index.Warnings.Count == 0 ? false : null;
        }
        return null;
    }

}
