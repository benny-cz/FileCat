using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Metadata;

/// <summary>Instance fields capture their source and resolver; the static catalogue owns neither.</summary>
public static class OwnershipFields
{
    public static MetadataField CreateOwner(IOwnership source, PrincipalNames names) => Create(source, names, false);
    public static MetadataField CreateGroup(IOwnership source, PrincipalNames names) => Create(source, names, true);

    private static MetadataField Create(IOwnership source, PrincipalNames names, bool group) => new(
        group ? "group" : "owner", group ? MetadataMsg.GroupText : MetadataMsg.OwnerText, MetadataCost.Cheap, _ => true,
        (path, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var read = group ? source.ReadGroup(path) : source.ReadOwner(path);
            ct.ThrowIfCancellationRequested();
            if (read.Status == OwnerReadStatus.Ok && read.Principal is { } principal)
            {
                names.Request(principal);
                return new MetadataValue(MetadataState.Available, principal, read.Reason);
            }
            return new MetadataValue(read.Status switch
            {
                OwnerReadStatus.Denied => MetadataState.Denied,
                OwnerReadStatus.Unsupported => MetadataState.Unsupported,
                OwnerReadStatus.Gone => MetadataState.Absent,
                _ => MetadataState.Failed,
            }, Detail: read.Reason, Observation: read.Status == OwnerReadStatus.Gone ? MetadataObservation.Gone : MetadataObservation.Current);
        },
        value => value is Principal p ? Format(p, names.Peek(p)) : string.Empty,
        SortKey: value => value is Principal p ? new PrincipalOrderKey(p, names.Peek(p), CultureInfo.CurrentCulture.CompareInfo) : null,
        Folders: true, RefreshAfter: TimeSpan.FromSeconds(5),
        Detail: value => value is Principal p ? Detail(p, names.Peek(p)) : string.Empty,
        NeedsExplanation: value => value is Principal p && names.Peek(p).Status != NameStatus.Resolved);

    public static string Format(Principal principal, PrincipalName name) =>
        name.Status == NameStatus.Resolved && !string.IsNullOrEmpty(name.Name) ? name.Name : principal.DisplayId;

    public static string Detail(Principal principal, PrincipalName name)
    {
        var id = principal.Kind switch
        {
            PrincipalKind.UnixUser => MetadataMsg.UserIdText(principal.Id),
            PrincipalKind.UnixGroup => MetadataMsg.GroupIdText(principal.Id),
            _ => LocalizedText.Of(MessageArg.Code(principal.Id)),
        };
        if (name.Status == NameStatus.Resolved)
            return Fmt.Parts(name.Type, id).ToString();
        var reason = name.Status switch
        {
            NameStatus.Pending => MetadataMsg.NameLookupRunningText,
            NameStatus.NotFound => principal.Kind switch
            {
                PrincipalKind.UnixUser => MetadataMsg.NoUserNameText(id),
                PrincipalKind.UnixGroup => MetadataMsg.NoGroupNameText(id),
                _ => MetadataMsg.NoAccountNameText,
            },
            NameStatus.Unavailable => MetadataMsg.NameUnavailableText,
            _ => MetadataMsg.NameNotCachedText,
        };
        return Fmt.Parts(id, reason).ToString();
    }
}
