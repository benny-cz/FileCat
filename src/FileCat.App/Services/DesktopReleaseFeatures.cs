namespace FileCat.App.Services;

internal static class DesktopReleaseFeatures
{
    /// <summary>Built as FileCat's Flatpak (eng/flatpak), which no other package is.</summary>
    internal static bool FlatpakBuild =>
#if FILECAT_FLATPAK
        true;
#else
        false;
#endif

    /// <summary>
    /// FileCat's Flatpak running as one. The file chooses the route only: what may start is the host service's decision.
    /// </summary>
    internal static bool FlatpakRoute => OperatingSystem.IsLinux() && FlatpakBuild && File.Exists("/.flatpak-info");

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
