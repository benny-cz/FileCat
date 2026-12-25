using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.HiddenData;

public static class HiddenSearch
{
    [Technical]
    public static string ScopeId => OperatingSystem.IsWindows() ? "windows-ads-v1" : OperatingSystem.IsMacOS() ? "darwin-ordinary-xattrs-v1" : "linux-visible-xattrs-v1";
    public static LocalizedText Label => HiddenDataMsg.SearchLabelText(Loc.Host);
    public static LocalizedText Help => HiddenDataMsg.SearchHelpText(Loc.Host);
    public static bool Includes(HiddenKind kind) => OperatingSystem.IsWindows() ? kind == HiddenKind.Stream
        : OperatingSystem.IsMacOS() ? kind is HiddenKind.Attribute or HiddenKind.ResourceFork : kind == HiddenKind.Attribute;

    // The criterion describes inventory presence, while Role qualifies mutation.
    // A visible managed item is still a positive even when its value/delete route is refused.
    public static bool IsPositiveInOrdinaryView(HiddenItem item) => Includes(item.Kind) &&
        !DownloadMarks.IsDownloadMark(item, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());

    public static bool HasCompleteScope(HiddenInventory inventory)
    {
        bool stream = false, attribute = false, fork = false;
        foreach (var category in inventory.Categories)
        {
            if (!Includes(category.Kind)) continue;
            if (category.State != HiddenInventoryState.Complete) return false;
            switch (category.Kind)
            {
                case HiddenKind.Stream: stream = true; break;
                case HiddenKind.Attribute: attribute = true; break;
                case HiddenKind.ResourceFork: fork = true; break;
            }
        }
        return OperatingSystem.IsWindows() ? stream : OperatingSystem.IsMacOS() ? attribute && fork : attribute;
    }
}
