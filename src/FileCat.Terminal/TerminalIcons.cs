using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Nerd Font icons before the panels' names (I-15), opt-in with <c>FILECAT_ICONS=nerd</c>: only a Nerd Font draws these
/// Private Use Area code points (Font Awesome 4's, which every Nerd Fonts release keeps where they were), and any other font
/// shows a box, so they are never on by default. An icon is one character, and a space follows it; a terminal that draws
/// ambiguous characters wide counts it as two cells, as it counts every other such character.
/// </summary>
internal static class TerminalIcons
{
    /// <summary>Whether the panels show icons: <c>FILECAT_ICONS=nerd</c>; tests set it.</summary>
    internal static bool Enabled { get; set; } = Wanted(Environment.GetEnvironmentVariable);

    internal static bool Wanted(Func<string, string?> env) =>
        string.Equals(env("FILECAT_ICONS")?.Trim(), "nerd", StringComparison.OrdinalIgnoreCase);

    // Font Awesome 4 code points, as Nerd Fonts name them (nf-fa-…).
    internal const char Parent = (char)0xF148, Folder = (char)0xF07B, Link = (char)0xF0C1, Program = (char)0xF120,
        Archive = (char)0xF1C6, Image = (char)0xF1C5, Code = (char)0xF1C9, Document = (char)0xF0F6, Audio = (char)0xF1C7,
        Video = (char)0xF1C8, File = (char)0xF016, Drive = (char)0xF0A0, Server = (char)0xF233;

    [FormatIdentifiers]
    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "zip", "7z", "rar", "tar", "gz", "tgz", "bz2", "xz", "zst", "cab", "iso", "jar", "deb", "rpm", "apk", "whl", "nupkg" };
    [FormatIdentifiers]
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "png", "jpg", "jpeg", "gif", "bmp", "webp", "tif", "tiff", "ico", "svg", "heic", "avif", "raw", "psd" };
    [FormatIdentifiers]
    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs", "c", "h", "cpp", "hpp", "rs", "go", "py", "js", "ts", "tsx", "jsx", "java", "kt", "swift", "json", "xml", "yml",
        "yaml", "toml", "ini", "sql", "css", "scss", "html", "htm", "md", "sh", "bash", "zsh", "ps1", "psm1", "lua", "rb", "php",
        "csproj", "sln", "slnx", "props", "targets", "cmake", "mk", "dockerfile", "axaml", "xaml",
    };
    [FormatIdentifiers]
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "txt", "log", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "rtf", "csv", "tsv", "epub" };
    [FormatIdentifiers]
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma", "opus" };
    [FormatIdentifiers]
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "mpg", "mpeg" };

    /// <summary>The icon for a listed entry, from what the listing and its facts say (<paramref name="role"/>).</summary>
    internal static char For(in EntryData entry, TerminalRole role)
    {
        switch (entry.Kind)
        {
            case EntryKind.Parent: return Parent;
            case EntryKind.Drive: return Drive;
            case EntryKind.Server or EntryKind.Share: return Server;
        }
        if (role == TerminalRole.Link) return Link;
        if (role == TerminalRole.Folder) return Folder;
        if (role == TerminalRole.Program) return Program;
        if (entry.Has(EntryFlags.Container) || role == TerminalRole.Archive) return Archive;
        string extension = NameParts.GetExtension(entry.Name);
        return extension.Length == 0 ? File
            : ArchiveExtensions.Contains(extension) ? Archive
            : ImageExtensions.Contains(extension) ? Image
            : CodeExtensions.Contains(extension) ? Code
            : DocumentExtensions.Contains(extension) ? Document
            : AudioExtensions.Contains(extension) ? Audio
            : VideoExtensions.Contains(extension) ? Video
            : File;
    }
}
