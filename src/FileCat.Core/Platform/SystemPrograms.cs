using FileCat.Core.Localization;

namespace FileCat.Core.Platform;

/// <summary>
/// The operating system's own Unix programs (git, gsettings, ssh, xdg-open, gpg, the terminals, pkexec), looked up only
/// where the OS keeps them and never through a writable PATH entry. NixOS keeps the system's programs in its root-owned
/// system profile, /run/current-system/sw/bin (its /usr/bin holds only env), and its set-user-ID helpers in
/// /run/wrappers/bin, so FileCat looked for them in vain there (release finding F22).
/// </summary>
public static class SystemPrograms
{
    /// <summary>Where the OS keeps its programs, in the order they are looked up.</summary>
    [Technical]
    public static readonly IReadOnlyList<string> Directories = ["/usr/bin", "/bin", "/usr/sbin", "/sbin", "/run/current-system/sw/bin"];

    /// <summary>
    /// Where the OS keeps set-user-ID helpers such as pkexec and sudo. NixOS's copies in its system profile are not
    /// set-user-ID; its wrappers are.
    /// </summary>
    [Technical]
    public static readonly IReadOnlyList<string> SetuidDirectories = ["/usr/bin", "/bin", "/run/wrappers/bin"];

    /// <summary>The first existing program <paramref name="name"/> in <see cref="Directories"/>, or null.</summary>
    public static string? Find([Technical] string name, Func<string, bool>? exists = null) => FindIn(Directories, name, exists);

    /// <summary>The first existing set-user-ID helper <paramref name="name"/> in <see cref="SetuidDirectories"/>, or null.</summary>
    public static string? FindSetuid([Technical] string name, Func<string, bool>? exists = null) => FindIn(SetuidDirectories, name, exists);

    private static string? FindIn(IReadOnlyList<string> directories, string name, Func<string, bool>? exists)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') || name is "." or "..") return null;
        exists ??= File.Exists;
        foreach (string directory in directories)
        {
            string candidate = directory + "/" + name;
            if (exists(candidate)) return candidate;
        }
        return null;
    }
}
