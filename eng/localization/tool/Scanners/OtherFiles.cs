namespace FileCat.Localization.Tool;

/// <summary>The files with texts for people that are not C#, and the project that each one's texts are counted under.</summary>
internal static class OtherFiles
{
    // The components that the messages of these texts belong to; they are no .NET projects.
    public const string Native = "FileCat.Native";
    public const string Setup = "FileCat.Setup";
    public const string System = "FileCat.System";

    /// <summary>Scans every file, in ordinal order of the paths. The files that others are made from hold no count.</summary>
    public static IReadOnlyList<FileReport> Scan(Repository repository, PositionsFile lists, Glossary glossary)
    {
        var paths = ProductCode.FilesOnDisk(repository, [AxamlScanner.Ending, .. NativeScanner.Endings, ".policy", ".plist", ".desktop"])
            .Concat(ProductCode.FilesBelow(repository, "eng")).Where(p => !lists.Templates.Contains(p)).Order(StringComparer.Ordinal);
        return [.. paths.Select(p => Scan(repository, p, glossary)).OfType<FileReport>()];
    }

    /// <summary>Null for a file that no scanner reads.</summary>
    private static FileReport? Scan(Repository repository, string path, Glossary glossary)
    {
        ScannedFile file;
        if (ProductCode.ProjectOf(path) is { } project && path.EndsWith(AxamlScanner.Ending, StringComparison.Ordinal))
            AxamlScanner.Scan(file = ScannedFile.Read(repository, path, project));
        else if (ProductCode.ProjectOf(path) is not null && NativeScanner.Endings.Contains(Path.GetExtension(path)))
            NativeScanner.Scan(file = ScannedFile.Read(repository, path, Native, mayCoverFile: true));
        else if (path.StartsWith(InstallerScanner.Folder + "/", StringComparison.Ordinal) && path.EndsWith(InstallerScanner.Ending, StringComparison.Ordinal))
            InstallerScanner.Scan(file = ScannedFile.Read(repository, path, Setup), glossary);
        else if (SystemFileScanner.Reads(path))
            SystemFileScanner.Scan(file = ScannedFile.Read(repository, path, System));
        else return null;
        return file.Report;
    }
}
