using System.ComponentModel;
using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>A plan that retries a finished job's failed parts, with the items it covers (the new job's sources).</summary>
public sealed record ElevationRetry(ElevationPlan Plan, IReadOnlyList<ItemRef> Sources, Location? Destination);

/// <summary>
/// Builds the administrator retry of a finished job (plan §9.2, §12.3): only the roots that failed, resolved to
/// volume paths (files) or the requesting user's own hive (Registry), so the elevated run acts on exactly those.
/// </summary>
public static class ElevationPlanBuilder
{
    public static bool OffersRetry(Job job) =>
        job.State.IsFinished() && !job.RetriedAsAdministrator && job.Request.Kind is JobKind.Registry or JobKind.Delete or JobKind.Copy or JobKind.Move
            or JobKind.CreateDirectory or JobKind.Rename or JobKind.Attributes &&
        (job.Request.Kind != JobKind.Rename || job.Request.NewNames is null) &&
        job.Issues.Any(i => i.Cause == ErrorClass.Access.Token());

    public static ElevationRetry Build(Job job, int requesterProcessId)
    {
        if (!job.State.IsFinished()) throw Fault.New<InvalidOperationException>(ElevationMsg.RetryOperationRunningText);
        var request = job.Request;
        var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw Fault.New<InvalidOperationException>(ElevationMsg.RetryUserUnidentifiedText);
        var failed = job.FailedRootIndices;
        var steps = new List<ElevatedStep>();
        var sources = new List<ItemRef>();
        LocalizedText title;
        IEnumerable<ItemRef> FailedSources()
        {
            foreach (int i in failed)
                if (i < request.Sources.Count) yield return request.Sources[i];
        }
        string LocalPath(ItemRef item) => item.FileSystemPath ?? throw Fault.New<NotSupportedException>(ElevationMsg.RetryNotOnDriveText(item.Name));
        switch (request.Kind)
        {
            case JobKind.Registry:
            {
                var changes = request.RegistryChanges.Count > 0 ? request.RegistryChanges : request.Registry is { } single ? [single] : [];
                foreach (int i in failed)
                    if (i < changes.Count) steps.Add(new ElevatedStep(ElevatedVerb.Registry) { Registry = ElevationPlanCodec.FromChange(changes[i], sid) });
                title = steps.Count == 1 ? RegistryChangeRunner.Describe(changes[failed[0]]) : ElevationMsg.RegistryChangesTitleText(steps.Count);
                break;
            }
            case JobKind.Delete:
                foreach (var item in FailedSources())
                {
                    steps.Add(new ElevatedStep(ElevatedVerb.DeleteTree) { Path = ElevationPaths.ToVolumePath(LocalPath(item)) });
                    sources.Add(item);
                }
                title = ElevationMsg.DeleteItemsTitleText(steps.Count);
                break;
            case JobKind.Copy:
            case JobKind.Move:
            {
                var destination = request.Destination is { IsFileSystem: true } d ? d
                    : throw Fault.New<NotSupportedException>(ElevationMsg.RetryOnlyToFolderOnDriveText);
                var items = FailedSources().ToList();
                if (!request.Options.Flatten && items.Select(i => i.Parent).Distinct().Count() > 1)
                    throw Fault.New<NotSupportedException>(ElevationMsg.RetryOnlyFromOneFolderText);
                string target = ElevationPaths.ToVolumePath(destination.Path);
                foreach (var item in items)
                {
                    string source = ElevationPaths.ToVolumePath(LocalPath(item));
                    string name = request.Sources.Count == 1 && request.NewName is { } newName ? newName : item.Name;
                    if (request.Kind == JobKind.Move && !ElevationPaths.SameVolume(source, target))
                        throw Fault.New<NotSupportedException>(ElevationMsg.RetryNotBetweenDrivesText);
                    steps.Add(new ElevatedStep(request.Kind == JobKind.Copy ? ElevatedVerb.CopyTree : ElevatedVerb.MoveItem)
                    {
                        Path = source, Destination = target, Name = name,
                        ReplaceExisting = request.Kind == JobKind.Copy && request.Options.Conflicts == ConflictPolicy.Replace,
                    });
                    sources.Add(item);
                }
                var folder = PathValue.Local(destination.Path);
                title = request.Kind == JobKind.Copy ? ElevationMsg.CopyItemsTitleText(steps.Count, folder) : ElevationMsg.MoveItemsTitleText(steps.Count, folder);
                break;
            }
            case JobKind.CreateDirectory:
            {
                var destination = request.Destination is { IsFileSystem: true } d ? d : throw Fault.New<NotSupportedException>(ElevationMsg.RetryLocationNotOnDriveText);
                string name = request.NewName ?? throw Fault.New<InvalidOperationException>(ElevationMsg.RetryFolderNameMissingText);
                steps.Add(new ElevatedStep(ElevatedVerb.CreateDirectory) { Destination = ElevationPaths.ToVolumePath(destination.Path), Name = name });
                title = ElevationMsg.CreateFolderTitleText(name, PathValue.Local(destination.Path));
                break;
            }
            case JobKind.Rename:
            {
                var item = request.Sources.Count == 1 ? request.Sources[0] : throw Fault.New<NotSupportedException>(ElevationMsg.RetryOnlyOneRenameText);
                string name = request.NewName ?? throw Fault.New<InvalidOperationException>(ElevationMsg.RetryNewNameMissingText);
                steps.Add(new ElevatedStep(ElevatedVerb.Rename) { Path = ElevationPaths.ToVolumePath(LocalPath(item)), Name = name });
                sources.Add(item);
                title = ElevationMsg.RenameTitleText(item.Name, name);
                break;
            }
            case JobKind.Attributes:
            {
                var change = request.Attributes ?? throw Fault.New<InvalidOperationException>(ElevationMsg.RetryAttributesMissingText);
                if (change.Recursive || change.ModifiedUtc is not null || change.CreatedUtc is not null)
                    throw Fault.New<NotSupportedException>(ElevationMsg.RetryOnlyPlainAttributesText);
                foreach (var item in FailedSources())
                {
                    steps.Add(new ElevatedStep(ElevatedVerb.SetAttributes)
                    {
                        Path = ElevationPaths.ToVolumePath(LocalPath(item)), SetAttributes = change.Set, ClearAttributes = change.Clear,
                    });
                    sources.Add(item);
                }
                title = ElevationMsg.ChangeAttributesTitleText(steps.Count);
                break;
            }
            default:
                throw Fault.New<NotSupportedException>(ElevationMsg.RetryOperationUnsupportedText);
        }
        return new ElevationRetry(CheckedPlan(title, steps, requesterProcessId, identity), sources, request.Destination);
    }

    internal static ElevationPlan CreateFileRetryPlan(LocalizedText title, IReadOnlyList<ElevatedStep> steps)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return CheckedPlan(title, steps, Environment.ProcessId, identity);
    }

    private static ElevationPlan CheckedPlan(LocalizedText title, IReadOnlyList<ElevatedStep> steps, int requesterProcessId, WindowsIdentity identity)
    {
        if (steps.Count == 0) throw Fault.New<InvalidOperationException>(ElevationMsg.RetryNothingLeftText);
        // The title goes into a file, where it has no marks of direction.
        string plain = TextDirection.StripIsolates(title.ToString());
        var plan = new ElevationPlan
        {
            Nonce = ElevationPlanCodec.NewNonce(),
            CreatedUtc = DateTime.UtcNow,
            UserSid = identity.User?.Value ?? throw Fault.New<InvalidOperationException>(ElevationMsg.RetryUserUnidentifiedText),
            UserName = identity.Name,
            RequesterProcessId = requesterProcessId,
            Title = plain.Length > 300 ? plain[..297] + "…" : plain,
            TitleText = title,
            Steps = steps,
        };
        var problems = ElevationPlanCodec.Validate(plan, DateTime.UtcNow);
        if (problems.Count > 0) throw Fault.New<InvalidOperationException>(Fmt.Sentences([.. problems]));
        return plan;
    }

    /// <summary>Errors the builder reports to the user instead of offering a plan.</summary>
    public static bool IsExplainable(Exception ex) => ex is NotSupportedException or InvalidOperationException or IOException
        or UnauthorizedAccessException or Win32Exception or ArgumentException;
}
