using FileCat.Core.State;

namespace FileCat.App;

/// <summary>Desktop compatibility surface for the common Linux process-visibility check.</summary>
public static partial class SingleInstance
{
    internal static string? LinuxProcessListingLimit() => LinuxProcessVisibility.ListingLimit();

    internal static string? LinuxProcessListingLimit(string? mountInfo, string? status,
        string? pidNamespace, string? userNamespace) =>
        LinuxProcessVisibility.ListingLimit(mountInfo, status, pidNamespace, userNamespace);
}
