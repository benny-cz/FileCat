using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Platform;

/// <summary>
/// Whether FileCat runs as its own Flatpak. There the files outside the folders Flatpak reserves are the system's own,
/// but programs, accounts and the reserved folders (/usr, /etc and others) are the sandbox's, so whatever needs the
/// system's goes through the desktop's portals or says that this package cannot do it. The desktop app sets it once as
/// it starts; nothing else, a FileCat in someone else's Flatpak included, takes this route.
/// </summary>
public static class FlatpakSandbox
{
    private static readonly AsyncLocal<bool?> Assumed = new();
    private static volatile bool _active;

    public static bool IsActive => Assumed.Value ?? _active;

    /// <summary>The desktop app's Flatpak build, once it has found itself in the sandbox.</summary>
    public static void Activate() => _active = true;

    /// <summary>Why a command that needs a program of the system is off, as a sentence.</summary>
    public static LocalizedText NoHostPrograms(HostProgramUse use) => PlatformMsg.FlatpakStartsNoHostProgramsText(use);

    /// <summary>
    /// XDG_DATA_HOME and XDG_CONFIG_HOME as the desktop has them, unset ones included. Flatpak points the two into the
    /// app's own folder and passes the desktop's own values on under these names.
    /// </summary>
    public static string? DesktopDataHome => Environment.GetEnvironmentVariable(IsActive ? "HOST_XDG_DATA_HOME" : "XDG_DATA_HOME");
    public static string? DesktopConfigHome => Environment.GetEnvironmentVariable(IsActive ? "HOST_XDG_CONFIG_HOME" : "XDG_CONFIG_HOME");

    /// <summary>
    /// The folder every running copy of this Flatpak shares; each has a /tmp and a runtime folder of its own. Null outside
    /// the Flatpak, or where Flatpak did not make it.
    /// </summary>
    public static string? SharedRuntimeFolder => IsActive ? FindSharedRuntimeFolder(Environment.GetEnvironmentVariable) : null;

    internal static string? FindSharedRuntimeFolder(Func<string, string?> variable) =>
        variable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && Path.IsPathFullyQualified(runtime) &&
        variable("FLATPAK_ID") is { Length: > 0 } id && Path.Join(runtime, "app", id) is var folder && Directory.Exists(folder) ? folder : null;

    // The names in / that Flatpak keeps for the sandbox whatever file access the app was given.
    [Technical]
    private static readonly string[] OwnFolders =
        ["app", "bin", "dev", "etc", "lib", "lib32", "lib64", "proc", "run", "sbin", "sys", "tmp", "usr", "var"];

    /// <summary>
    /// A note for a folder that is the sandbox's own, not the system's; null for any other. The system's own files are
    /// below some of these names all the same: a home folder in /var/home, removable media, shares and shared documents.
    /// </summary>
    public static LocalizedText? OwnFolderNote(string path) =>
        OwnFolderNote(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), FileSystem.MountPoints.Containing);

    internal static LocalizedText? OwnFolderNote(string path, string home, Func<string, string?> mountOf)
    {
        if (!IsActive || path.Length < 2 || path[0] != '/') return null;
        string first = path[1..].Split('/', 2)[0];
        if (!OwnFolders.Contains(first) || IsBelow(path, home) || IsBelow(path, "/run/media") || IsBelow(path, "/run/host")) return null;
        string[] names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (names is ["run", "user", _, "gvfs" or "doc", ..]) return null;
        // Image-based systems keep /mnt and others in /var, and Flatpak mounts them there beside the sandbox's own folders.
        if (names is ["var", not ("cache" or "config" or "data" or "lib" or "tmp"), ..] && mountOf(path) is { } mount &&
            mount != "/var" && IsBelow(mount, "/var")) return null;
        return PlatformMsg.FolderIsFlatpaksOwnText("/" + first);

        static bool IsBelow(string path, [Technical] string folder) =>
            folder.Length > 1 && path.StartsWith(folder, StringComparison.Ordinal) && (path.Length == folder.Length || path[folder.Length] == '/');
    }

    /// <summary>
    /// The desktop's own folder for documents or for what lies on the desktop, as <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/>
    /// gives it: empty when it does not exist. .NET reads user-dirs.dirs below XDG_CONFIG_HOME, which Flatpak moved.
    /// </summary>
    public static string UserFolder(Environment.SpecialFolder folder)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // l10n: technical (names of folders and of their settings)
        var (key, usual) = folder switch
        {
            Environment.SpecialFolder.DesktopDirectory => ("XDG_DESKTOP_DIR", "Desktop"),
            Environment.SpecialFolder.MyDocuments => ("XDG_DOCUMENTS_DIR", "Documents"),
            _ => ("", ""),
        };
        if (!IsActive || key.Length == 0 || home.Length == 0) return Environment.GetFolderPath(folder);
        string found = Path.Join(home, usual);
        try
        {
            foreach (string line in File.ReadLines(Path.Join(DesktopConfigHome is { Length: > 0 } config ? config : Path.Join(home, ".config"), "user-dirs.dirs")).Take(1000))
            {
                if (line.Split('=', 2) is not [var name, var value] || name.Trim() != key) continue;
                value = value.Trim().Trim('"');
                if (value.StartsWith("$HOME/", StringComparison.Ordinal)) value = Path.Join(home, value[6..]);
                if (Path.IsPathFullyQualified(value)) found = value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Directory.Exists(found) ? found : "";
    }

    /// <summary>Tests: within this asynchronous flow, until disposed, take the process to run as the Flatpak, or not.</summary>
    internal static IDisposable Assume(bool active)
    {
        bool? previous = Assumed.Value;
        Assumed.Value = active;
        return new Restore(previous);
    }

    private sealed class Restore(bool? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Assumed.Value = previous;
        }
    }
}
