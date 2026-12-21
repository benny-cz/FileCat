namespace FileCat.App.Services;

internal static class DesktopReleaseFeatures
{
    internal static bool FlatpakBridgeQualification =>
#if FILECAT_FLATPAK_BRIDGE_QUALIFICATION
        true;
#else
        false;
#endif

    internal static bool FlatpakBridgeRoute =>
        OperatingSystem.IsLinux() && FlatpakBridgeQualification && File.Exists("/.flatpak-info");

    internal static bool DestinationPanelReview =>
#if FILECAT_DESTINATION_PANEL_REVIEW
        true;
#else
        false;
#endif

    internal static bool LinkedArchiveReview =>
#if FILECAT_LINKED_ARCHIVE_REVIEW
        true;
#else
        false;
#endif

    internal static bool UnixStartupAlert =>
#if FILECAT_UNIX_STARTUP_ALERT
        true;
#else
        false;
#endif

    internal static bool IndexedPathEntry =>
#if FILECAT_INDEXED_PATH_ENTRY
        true;
#else
        false;
#endif
}
