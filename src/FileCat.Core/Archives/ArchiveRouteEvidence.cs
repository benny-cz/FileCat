using FileCat.Core.Localization;

namespace FileCat.Core.Archives;

/// <summary>
/// The evidence IDs of the listed archive-writing routes (plan §16.1; CAB plan §9). Each runtime's route has one ID, and
/// what was qualified on it is carried below that ID, each part under an ID of its own, so that the release manifest's
/// refusal of a listed route without evidence binds for each part instead of collapsing into the route's:
/// <see cref="Requalification"/> for the ten formats requalified on the CAB release candidate, <see cref="Cab"/> for
/// the CAB route the owner listed, and <see cref="Edit"/> for native edit storage.
/// </summary>
[Tokens]
internal static class ArchiveRouteEvidence
{
    internal const string Windows = "AWQ-win-x64-NTFS";
    internal const string Linux = "AWQ-linux-x64-ext4";
    internal const string MacOS = "AWQ-osx-arm64-apfs";

    /// <summary>
    /// The ten formats' requalification on the CAB release candidate (gate G-REQUAL): the route's
    /// <c>filecat-archive-requal/1</c> bundle, below that route's ID.
    /// </summary>
    [return: Technical]
    internal static string Requalification(string route) => route + "/r2";

    /// <summary>The CAB route's own qualification (ROUTE-&lt;rid&gt;): its <c>filecat-cab-route/1</c> bundle, below that route's ID.</summary>
    [return: Technical]
    internal static string Cab(string route) => route + "/cab";

    /// <summary>The native edit storage qualification of one route: its own ID, below that route's.</summary>
    [return: Technical]
    internal static string Edit(string route) => route + "/edit";
}
