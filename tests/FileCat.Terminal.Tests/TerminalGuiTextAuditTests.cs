using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using FileCat.Terminal;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Terminal.Gui has English texts of its own in its dialogs, menus and status lines. filecat-tui uses none of them, so everything it
/// shows is its own and can be translated (<c>UI_AND_PLATFORMS.md</c> §4.3).
/// </summary>
public sealed class TerminalGuiTextAuditTests
{
    private const string Library = "Terminal.Gui";
    private static readonly string[] s_withTexts = ["Dialog", "MessageBox", "FileDialog", "OpenDialog", "SaveDialog", "Wizard", "MenuBar", "StatusBar"];

    /// <summary>A base class and an argument of a generic type are references too. There is no list of exceptions.</summary>
    [Fact]
    public void No_Terminal_Gui_dialog_types_are_referenced()
    {
        string session = typeof(LocalTerminalSession).Assembly.Location;
        // The names are those of this version of the library, and the reading works: the session uses other types of it.
        Assert.Empty(s_withTexts.Except(Read(Path.Join(AppContext.BaseDirectory, Library + ".dll"), DefinedTypes)));
        Assert.NotEmpty(Read(session, ReferencedTypes));

        string[] assemblies =
        [
            session, PrivateHostPty.HostDll(), PrivateHostPty.HostDll("FileCat.Terminal.CompatHost", "FileCat.dll"),
            PrivateHostPty.HostDll("FileCat.Terminal.WindowsHost", "FileCat.dll"),
        ];
        foreach (string assembly in assemblies)
        {
            string[] found = [.. Read(assembly, ReferencedTypes).Intersect(s_withTexts)];
            Assert.True(found.Length == 0, $"{assembly} uses {string.Join(", ", found)} of {Library}, which have English texts of their own.");
        }
    }

    private static string[] Read(string assembly, Func<MetadataReader, IEnumerable<string>> names)
    {
        using var file = new PEReader(File.OpenRead(assembly));
        return [.. names(file.GetMetadataReader())];
    }

    private static IEnumerable<string> DefinedTypes(MetadataReader reader) =>
        reader.TypeDefinitions.Select(handle => WithoutArity(reader.GetString(reader.GetTypeDefinition(handle).Name)));

    private static IEnumerable<string> ReferencedTypes(MetadataReader reader) =>
        from type in reader.TypeReferences.Select(reader.GetTypeReference)
        where type.ResolutionScope.Kind == HandleKind.AssemblyReference
            && reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) == Library
        select WithoutArity(reader.GetString(type.Name));

    private static string WithoutArity(string name) => name.Split('`')[0];
}
