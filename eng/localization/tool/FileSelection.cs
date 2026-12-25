namespace FileCat.Localization.Tool;

/// <summary>The files that a command line asks for: those of a part of the conversion, those of some globs, or all.</summary>
internal sealed class FileSelection
{
    public const string PartOption = "--package";
    public const string FilesOption = "--files";

    private readonly PartsFile _parts;
    private readonly FileSet _files;

    private FileSelection(PartsFile parts, ConversionPart? part, IReadOnlyList<string> globs) => (_parts, Part, Globs, _files) = (parts, part, globs, new FileSet(globs));

    public ConversionPart? Part { get; }

    public IReadOnlyList<string> Globs { get; }

    public bool IsAll => Part is null && Globs.Count == 0;

    /// <exception cref="UsageException">The part is unknown, both options are given, or something belongs to neither.</exception>
    public static FileSelection Of(Options options, PartsFile parts)
    {
        var part = options.One(PartOption) is { } id ? parts.Part(id) : null;
        var files = options.All(FilesOption);
        if (part is not null && files.Count > 0) throw new UsageException($"{PartOption} and {FilesOption} exclude each other");
        if (files.Count == 0 && options.Plain.Count > 0) throw new UsageException($"unknown argument {options.Plain[0]}");
        return new FileSelection(parts, part, [.. files, .. options.Plain]);
    }

    public bool Contains(string path) => Part is not null ? _parts.IsIn(Part, path) : IsAll || _files.Contains(path);
}
