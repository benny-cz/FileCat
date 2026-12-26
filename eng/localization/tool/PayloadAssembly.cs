using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace FileCat.Localization.Tool;

/// <summary>What an assembly of a published folder holds for FileCat's languages. It is read as a file and never loaded.</summary>
/// <param name="Path">From the published folder, written with "/".</param>
/// <param name="Component">The component that the assembly is built from, when it is one whose every assembly has messages.</param>
/// <param name="Catalogs">The catalogs by the language's ID.</param>
/// <param name="IsEnglishOnly">The assembly carries the marker of one that was built in English alone.</param>
/// <param name="Registry">The language registry, which one assembly has.</param>
internal sealed record PayloadAssembly(string Path, string Name, string? Component, IReadOnlyDictionary<string, byte[]> Catalogs, bool IsEnglishOnly, byte[]? Registry)
{
    /// <summary>The marker is an empty resource whose name ends so, where a catalog's ends with a language's ID.</summary>
    public const string EnglishOnlyMarker = "EnglishOnly";

    /// <summary>
    /// The application's own assembly has the product's name. So have the small programs that start the terminal, which hold no
    /// message: the application is the one with types in its component's namespace.
    /// </summary>
    private const string Product = "FileCat", Application = "FileCat.App";

    /// <summary>The assemblies of FileCat's own in a folder and its subfolders.</summary>
    /// <param name="findings">Takes the files that cannot be read.</param>
    public static IReadOnlyList<PayloadAssembly> In(string folder, string rule, Findings findings)
    {
        var assemblies = new List<PayloadAssembly>();
        foreach (var file in FilesIn(folder).Where(f => f.Name.StartsWith(Product, StringComparison.Ordinal) && f.Extension == ".dll"))
        {
            string path = System.IO.Path.GetRelativePath(folder, file.FullName).Replace(System.IO.Path.DirectorySeparatorChar, '/');
            try
            {
                if (Read(file.FullName, path) is { } assembly) assemblies.Add(assembly);
            }
            catch (BadImageFormatException)
            {
                findings.Error(path, rule, "the file is damaged: it is no program file");
            }
        }
        return assemblies;
    }

    /// <summary>The bytes of all files in a folder and its subfolders. What a symbolic link points to is not counted.</summary>
    public static long SizeOf(string folder) => FilesIn(folder).Sum(f => f.Length);

    private static IEnumerable<FileInfo> FilesIn(string folder) => new DirectoryInfo(folder)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }).OrderBy(f => f.FullName, StringComparer.Ordinal);

    /// <summary>Null for a library that is no .NET assembly.</summary>
    private static PayloadAssembly? Read(string file, string path)
    {
        using var image = new PEReader(File.OpenRead(file));
        if (!image.HasMetadata) return null;
        var metadata = image.GetMetadataReader();
        if (!metadata.IsAssembly) return null;
        var catalogs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        bool isEnglishOnly = false;
        byte[]? registry = null;
        foreach (var resource in metadata.ManifestResources.Select(metadata.GetManifestResource).Where(r => r.Implementation.IsNil))
        {
            string name = metadata.GetString(resource.Name);
            if (name == RegistryFormat.ResourceName) registry = Content(image, resource);
            else if (!name.StartsWith(CatalogFormat.ResourcePrefix, StringComparison.Ordinal)) continue;
            else if (name[CatalogFormat.ResourcePrefix.Length..] is var language && language == EnglishOnlyMarker) isEnglishOnly = true;
            else catalogs.Add(language, Content(image, resource));
        }
        string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        return new PayloadAssembly(path, assembly, ComponentOf(assembly, metadata), catalogs, isEnglishOnly, registry);
    }

    private static string? ComponentOf(string assembly, MetadataReader metadata) =>
        assembly == Product ? HasTypesOf(Application, metadata) ? Application : null
        : Repository.Components.TryGetValue(assembly, out var kind) && kind == ComponentKind.Managed ? assembly : null;

    private static bool HasTypesOf(string component, MetadataReader metadata) => metadata.TypeDefinitions.Select(t => metadata.GetString(metadata.GetTypeDefinition(t).Namespace))
        .Any(n => n == component || n.StartsWith(component + ".", StringComparison.Ordinal));

    private static byte[] Content(PEReader image, ManifestResource resource)
    {
        var reader = image.GetSectionData(image.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress).GetReader();
        reader.Offset = checked((int)resource.Offset);
        return reader.ReadBytes(reader.ReadInt32());
    }
}
