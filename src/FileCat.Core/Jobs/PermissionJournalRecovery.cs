using System.Collections.Immutable;
using System.Text.Json.Nodes;
using FileCat.Core.Analysis;
using FileCat.Core.Permissions;

namespace FileCat.Core.Jobs;

public sealed record InterruptedPermissionCall(int Step, int Target, string IdentityDigest, PermissionSections Section, PermissionVerdict? Outcome,
    string Before, string Expected, string? Observed, int? NativeError);
public sealed record InterruptedPermissionReview(IReadOnlyList<InterruptedPermissionCall> Calls,
    IReadOnlyDictionary<int, PermissionVerdict> ObjectVerdicts, bool Damaged)
{
    public PermissionScope? Scope { get; init; } = PermissionScope.Objects;
    public bool ServerPath { get; init; }
    internal PermissionTreeSummary? Tree { get; init; }
    internal string? TreeTemplate { get; init; }
}

/// <summary>A fresh read of a retained permission path; the path may now name a different object.</summary>
public sealed record PermissionCurrentObservation(string Path, ushort? Mode, PermissionIdentity? Identity,
    bool? SameReviewedObject, string? Problem)
{
    public PermissionReadStatus? AccessStatus { get; init; }
    public ImmutableArray<PosixAclEntry> AccessEntries { get; init; } = [];
    public ImmutableArray<DarwinAce> DarwinAccessEntries { get; init; } = [];
    public PermissionReadStatus? DefaultStatus { get; init; }
    public ImmutableArray<PosixAclEntry> DefaultEntries { get; init; } = [];
    public WindowsDaclForm? WindowsAclForm { get; init; }
    public ImmutableArray<WindowsAce> WindowsAccessEntries { get; init; } = [];
    public string? OwnerId { get; init; }
    public string? SecurityRevisionRelation { get; init; }
}

public static class PermissionJournalRecovery
{
    /// <summary>Read the Unix account's private permission journals for interrupted or uncertain changes.</summary>
    public static IReadOnlyList<InterruptedJob> ScanUnix(string journalDirectory, CancellationToken cancellation = default)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Unix permission history requires a Unix host.");
        string path = Path.Combine(journalDirectory, PermissionJournalNames.Directory);
        if (!Directory.Exists(path)) return [];
        using var directory = UnixAnalysisPrivateDirectory.OpenPermissionJournalDirectory(journalDirectory);
        return Scan(directory, path, cancellation);
    }

    /// <summary>Bind the path afresh and compare its native identity with an interrupted local permission intent.</summary>
    public static PermissionCurrentObservation InspectCurrentUnix(InterruptedJob job, int sourceIndex,
        CancellationToken cancellation = default)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Bound current-state inspection requires Linux or macOS.");
        if (!job.IsPermissions || job.PermissionReview is not { ServerPath: false } review ||
            sourceIndex < 0 || sourceIndex >= job.Sources.Count)
            throw new ArgumentException("Select a retained local permissions source.", nameof(job));
        if (OperatingSystem.IsMacOS()) return InspectCurrentDarwin(job, sourceIndex, review, cancellation);
        string path = job.Sources[sourceIndex];
        var subject = new PermissionSubject(FileCat.Core.Resources.Location.FileSystem(path), path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0), PermissionObjectKind.Unknown,
            PermissionLinkPolicy.NoFollow);
        using var inspection = new LinuxPermissionService().Inspect(subject,
            PermissionSections.Ordinary, cancellation);
        var snapshot = inspection.Snapshot;
        var access = snapshot.Access;
        var rows = access.Value?.Acl is PosixAcl acl ? acl.Entries : ImmutableArray<PosixAclEntry>.Empty;
        var defaults = snapshot.Defaults.Value?.Acl is PosixAcl defaultAcl ? defaultAcl.Entries : ImmutableArray<PosixAclEntry>.Empty;
        if (snapshot.Binding is not { } binding)
            return new(path, snapshot.Mode.Value, null, null,
                snapshot.BindingProblem ?? snapshot.Mode.Reason ?? "The current path could not be bound.")
            { AccessStatus = access.Status, AccessEntries = rows,
                DefaultStatus = snapshot.Defaults.Status, DefaultEntries = defaults };
        var calls = review.Calls.Where(call => call.Target == sourceIndex).OrderBy(call => call.Step).ToArray();
        string[] retained = calls
            .Select(call => call.IdentityDigest).Distinct(StringComparer.Ordinal).ToArray();
        bool? same = retained.Length == 1 ? retained[0] == PermissionJournalNames.IdentityDigest(binding.Identity) : null;
        string? revisionRelation = null;
        if (same == true && calls.LastOrDefault(call => call.Section is PermissionSections.Mode or PermissionSections.Access) is { } security)
        {
            PermissionSections sections = PermissionSections.Owner | PermissionSections.Group | PermissionSections.Mode;
            if (!binding.PosixAclDisabled) sections |= PermissionSections.Access;
            if (!binding.PosixAclDisabled && binding.Identity.Kind == PermissionObjectKind.Directory)
                sections |= PermissionSections.Defaults;
            string? digest = PermissionRevision.Read(snapshot, sections)?.Digest;
            revisionRelation = digest is null ? "Current security revision is unavailable" :
                digest == security.Expected ? "Matches the last retained expected security revision" :
                digest == security.Observed ? "Matches the last retained observed security revision" :
                digest == security.Before ? "Matches the last retained before security revision" :
                "Differs from the last retained before and expected security revisions";
        }
        return new(path, snapshot.Mode.Value, binding.Identity, same,
            retained.Length > 1 ? "The retained calls disagree on the original identity." : null)
        { AccessStatus = access.Status, AccessEntries = rows,
            DefaultStatus = snapshot.Defaults.Status, DefaultEntries = defaults,
            SecurityRevisionRelation = revisionRelation };
    }

    private static PermissionCurrentObservation InspectCurrentDarwin(InterruptedJob job, int sourceIndex,
        InterruptedPermissionReview review, CancellationToken cancellation)
    {
        string path = job.Sources[sourceIndex];
        var subject = new PermissionSubject(FileCat.Core.Resources.Location.FileSystem(path), path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0), PermissionObjectKind.Unknown,
            PermissionLinkPolicy.NoFollow);
        const PermissionSections sections = PermissionSections.Owner | PermissionSections.Group |
            PermissionSections.Mode | PermissionSections.Access | PermissionSections.Flags;
        using var inspection = new DarwinPermissionService().Inspect(subject, sections, cancellation);
        var snapshot = inspection.Snapshot;
        var access = snapshot.Access;
        var rows = access.Value?.Acl is DarwinAcl acl ? acl.Entries : ImmutableArray<DarwinAce>.Empty;
        if (snapshot.Binding is not { } binding)
            return new(path, snapshot.Mode.Value, null, null,
                snapshot.BindingProblem ?? snapshot.Mode.Reason ?? "The current path could not be bound.")
            { AccessStatus = access.Status, DarwinAccessEntries = rows, OwnerId = snapshot.Owner.Value?.Id };
        var calls = review.Calls.Where(call => call.Target == sourceIndex).OrderBy(call => call.Step).ToArray();
        string[] retained = calls.Select(call => call.IdentityDigest).Distinct(StringComparer.Ordinal).ToArray();
        bool? same = retained.Length == 1 ? retained[0] == PermissionJournalNames.IdentityDigest(binding.Identity) : null;
        string? revisionRelation = null;
        if (same == true && calls.LastOrDefault(call => call.Section is PermissionSections.Mode or PermissionSections.Access) is { } security)
        {
            string? digest = PermissionRevision.Read(snapshot, sections)?.Digest;
            revisionRelation = digest is null ? "Current security revision is unavailable" :
                digest == security.Expected ? "Matches the last retained expected security revision" :
                digest == security.Observed ? "Matches the last retained observed security revision" :
                digest == security.Before ? "Matches the last retained before security revision" :
                "Differs from the last retained before and expected security revisions";
        }
        return new(path, snapshot.Mode.Value, binding.Identity, same,
            retained.Length > 1 ? "The retained calls disagree on the original identity." : null)
        { AccessStatus = access.Status, DarwinAccessEntries = rows,
            OwnerId = snapshot.Owner.Value?.Id, SecurityRevisionRelation = revisionRelation };
    }

    internal static IReadOnlyList<InterruptedJob> Scan(AnalysisPrivateDirectory directory, string path, CancellationToken cancellation,
        int keepFinished = 200, TimeSpan? maximumAge = null, bool pruneFinished = true)
    {
        var pending = new List<InterruptedJob>();
        DateTime cutoff = DateTime.UtcNow - (maximumAge ?? TimeSpan.FromDays(30));
        long budget = 64 * 1024 * 1024;
        int inspected = 0, finished = 0;
        foreach (string name in directory.Entries(cancellation).Where(n => PermissionJournalNames.TryParse(n, out _, out _))
            .OrderDescending(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            if (pending.Count == 200 || ++inspected > 512 || budget <= 0) break;
            try
            {
                string child = Path.Combine(path, name);
                InterruptedJob? receipt;
                using (var file = directory.OpenPermissionJournal(name))
                {
                    if (file.Stream.Length > budget) break;
                    budget -= file.Stream.Length;
                    receipt = Read(file.Stream, child);
                    file.Verify();
                    directory.Verify();
                }
                if (receipt is not null) pending.Add(receipt);
                else if (pruneFinished && (++finished > keepFinished ||
                    PermissionJournalNames.TryParse(name, out DateTime created, out _) && created < cutoff))
                {
                    // Reopen with exclusive native maintenance ownership. Only a still-complete journal can be pruned.
                    using var file = directory.OpenPermissionJournalMaintenance(name);
                    if (file.Stream.Length > budget) break;
                    budget -= file.Stream.Length;
                    if (Read(file.Stream, child) is null) file.RemoveOwned();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { /* A retained writer, changed name or non-private file cannot supply recovery evidence. */ }
        }
        return pending;
    }

    internal static InterruptedJob? Read(Stream stream, string path)
    {
        if (!PermissionJournalNames.TryParse(Path.GetFileName(path), out DateTime created, out var request)) return null;
        var sources = new List<string>();
        var calls = new List<InterruptedPermissionCall>();
        var objects = new Dictionary<int, PermissionVerdict>();
        var expectedId = request.ToString("N");
        int count = 0;
        PermissionScope? scope = null;
        PermissionTreeSummary? tree = null;
        string? treeTemplate = null;
        bool damaged = false, header = false, ended = false, serverPath = false;
        try
        {
            foreach (var record in JobJournal.ReadPermissionRecords(stream, () => damaged = true))
            {
                if (ended) { damaged = true; break; }
                if (!header)
                {
                    if (record.Type != "begin" || record.Get("kind") != nameof(JobKind.Permissions) || record.Get("id") != expectedId ||
                        Number(record.Node, "version") != JobJournal.PermissionJournalVersion ||
                        Number(record.Node, "sourceCount") is not (>= 1 and <= ReviewedPermissionOperation.TargetLimit) ||
                        record.Node["sources"] is not JsonArray { Count: <= 64 } listed)
                    { damaged = true; break; }
                    count = Number(record.Node, "sourceCount")!.Value;
                    scope = record.Node.TryGetPropertyValue("scope", out var scopeValue)
                        ? ReadScope(scopeValue) : PermissionScope.Objects;
                    if (scope is null || scope == PermissionScope.NativePropagation && count != 1)
                    { damaged = true; break; }
                    if (record.Node.TryGetPropertyValue("serverPath", out var pathValue))
                    {
                        serverPath = true;
                        if (pathValue is not JsonValue pathFlag || !pathFlag.TryGetValue<bool>(out bool isServer) || !isServer ||
                            scope != PermissionScope.Objects || listed.Count != 0)
                        { damaged = true; break; }
                    }
                    if (scope is PermissionScope.ReviewedTree or PermissionScope.ResetTree)
                    {
                        tree = ReadTree(record.Node["tree"], count);
                        if (tree is null) { damaged = true; break; }
                    }
                    if (scope == PermissionScope.ResetTree || record.Node.ContainsKey("template") || record.Node.ContainsKey("templateRevision"))
                    {
                        treeTemplate = record.Get("template");
                        if (scope is not (PermissionScope.ReviewedTree or PermissionScope.ResetTree) || tree is not { Roots: 1 } ||
                            treeTemplate is not { Length: > 0 and <= ReviewedPermissionOperation.LocatorLimit } ||
                            treeTemplate.Contains('\0') || !Digest(record.Get("templateRevision")))
                        { damaged = true; break; }
                    }
                    header = true;
                    foreach (var entry in listed)
                    {
                        if (entry is not JsonValue value || !value.TryGetValue<string>(out var locator) ||
                            locator.Length is 0 or > ReviewedPermissionOperation.LocatorLimit || locator.Contains('\0') || sources.Count == count)
                        { damaged = true; break; }
                        sources.Add(locator);
                    }
                    continue;
                }
                if (record.Type == "end") { ended = true; continue; }
                if (record.Get("id") != expectedId || Number(record.Node, "v") != JobJournal.PermissionJournalVersion)
                { damaged = true; break; }
                switch (record.Type)
                {
                    case "permission-intent":
                        if (calls.Count >= count * ReviewedPermissionOperation.ComponentLimit || record.Step != calls.Count + 1 ||
                            calls.Count > 0 && calls[^1].Outcome is null || Number(record.Node, "target") is not int target ||
                            target < 0 || target >= count || objects.ContainsKey(target) || Number(record.Node, "section") is not int section ||
                            section <= 0 || (section & (section - 1)) != 0 || section > (int)PermissionSections.Times ||
                            scope == PermissionScope.NativePropagation && (calls.Count != 0 || section != (int)PermissionSections.Access) ||
                            serverPath && section is not ((int)PermissionSections.Mode or (int)PermissionSections.Group) ||
                            !Digest(record.Get("before")) || !Digest(record.Get("expected")) || !Digest(record.Get("identity")))
                        { damaged = true; break; }
                        calls.Add(new(record.Step, target, record.Get("identity")!, (PermissionSections)section, null,
                            record.Get("before")!, record.Get("expected")!, null, null));
                        break;
                    case "permission-outcome":
                        string? observed = record.Get("observed");
                        if (calls.Count == 0 || record.Step != calls.Count || calls[^1].Outcome is not null ||
                            ReadVerdict(record.Get("verdict")) is not { } outcome || observed is not null && !Digest(observed))
                        { damaged = true; break; }
                        calls[^1] = calls[^1] with { Outcome = outcome, Observed = observed, NativeError = Number(record.Node, "error") };
                        break;
                    case "permission-object":
                        if (Number(record.Node, "target") is not int index || index < 0 || index >= count ||
                            calls.Count > 0 && calls[^1].Outcome is null || ReadVerdict(record.Get("verdict")) is not { } final ||
                            !Digest(record.Get("expected")) || !objects.TryAdd(index, final)) damaged = true;
                        break;
                    default: damaged = true; break;
                }
                if (damaged) break;
            }
        }
        catch (IOException) { damaged = true; }
        damaged |= !header;
        if (ended && !damaged && !calls.Any(call => call.Outcome is null or PermissionVerdict.Uncertain) &&
            !objects.Values.Any(verdict => verdict is PermissionVerdict.Partial or PermissionVerdict.Uncertain)) return null;
        return new InterruptedJob(path, nameof(JobKind.Permissions), "Permissions and ownership", created,
            sources.AsReadOnly(), null, [], [], objects.Count, count)
        {
            PermissionReview = new(calls.AsReadOnly(), new System.Collections.ObjectModel.ReadOnlyDictionary<int, PermissionVerdict>(objects), damaged)
                { Scope = scope, Tree = tree, TreeTemplate = treeTemplate, ServerPath = serverPath }
        };
    }

    private static PermissionTreeSummary? ReadTree(JsonNode? value, int count)
    {
        if (value is not JsonObject node || Number(node, "roots") is not int roots || roots < 1 || roots > count) return null;
        int? inaccessible = Number(node, "inaccessible"), excluded = Number(node, "excluded"), aliases = Number(node, "aliases");
        int? protectedEntries = node.ContainsKey("protected") ? Number(node, "protected") : 0;
        if (inaccessible is not (>= 0 and <= PermissionTreeManifest.EntryLimit) ||
            excluded is not (>= 0 and <= PermissionTreeManifest.EntryLimit) || aliases is not (>= 0 and <= PermissionTreeManifest.EntryLimit) ||
            protectedEntries is not (>= 0 and <= PermissionTreeManifest.EntryLimit)) return null;
        return new(roots, inaccessible.Value, excluded.Value, aliases.Value, protectedEntries.Value);
    }

    private static int? Number(JsonObject node, string key) => node[key] is JsonValue value && value.TryGetValue<int>(out int number) ? number : null;
    private static PermissionScope? ReadScope(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out string? scope)
        ? scope switch
        {
            nameof(PermissionScope.Objects) => PermissionScope.Objects,
            nameof(PermissionScope.DefaultsForNewChildren) => PermissionScope.DefaultsForNewChildren,
            nameof(PermissionScope.NativePropagation) => PermissionScope.NativePropagation,
            nameof(PermissionScope.ReviewedTree) => PermissionScope.ReviewedTree,
            nameof(PermissionScope.ResetTree) => PermissionScope.ResetTree,
            _ => null
        }
        : null;
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    private static PermissionVerdict? ReadVerdict(string? value) => Enum.TryParse<PermissionVerdict>(value, out var verdict) && value == verdict.ToString() ? verdict : null;
}
