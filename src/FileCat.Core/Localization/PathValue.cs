namespace FileCat.Core.Localization;

/// <summary>What separates the parts of a path.</summary>
public enum PathSyntax
{
    /// <summary>A backslash or a slash, after a drive or a server and its share.</summary>
    Windows,

    /// <summary>A slash alone: a path of a Unix system, of a server or inside an archive.</summary>
    Slash,
}

/// <summary>
/// A path as it is stored, with what separates its parts. A backslash in a name does not tell: on Linux it is a character of
/// the name.
/// </summary>
public readonly record struct PathValue(string? Text, PathSyntax Syntax)
{
    /// <summary>A path of the system that FileCat runs on.</summary>
    public static PathValue Local(string? text) => new(text, OperatingSystem.IsWindows() ? PathSyntax.Windows : PathSyntax.Slash);

    /// <summary>A location as its provider shows it: a folder on disk or a Registry key on Windows, or one with slashes (a server, an archive).</summary>
    public static PathValue Shown(string? text) =>
        new(text, OperatingSystem.IsWindows() && text?.Contains('\\') == true ? PathSyntax.Windows : PathSyntax.Slash);
}
