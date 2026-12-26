using System.Xml.Linq;
using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabWorkerPlacementTests
{
    private static string SourceDirectory => Path.Combine(CabUiText.RepositoryRoot, "src");
    private static string WritingDirectory => Path.Combine(SourceDirectory, "FileCat.Archives", "Writing");

    [Fact]
    public void The_worker_project_compiles_no_file_of_the_browsing_folder()
    {
        string worker = Path.Combine(SourceDirectory, "FileCat.Archives.Writing", "FileCat.Archives.Writing.csproj");
        var includes = XDocument.Load(worker).Descendants("Compile").Select(item => (string?)item.Attribute("Include")).ToArray();
        Assert.Contains("../FileCat.Archives/Writing/*.cs", includes);
        Assert.DoesNotContain(includes, include => include?.Replace('\\', '/').Contains("../FileCat.Archives/Cab/", StringComparison.Ordinal) == true);
        foreach (string name in new[] { "CabBitReader", "CabFolderDecoder", "CabMszipDecoder", "CabLzxDecoder" })
            Assert.True(File.Exists(Path.Combine(WritingDirectory, name + ".cs")), name);
    }

    [Fact]
    public void Worker_side_CAB_files_use_no_path_probing_and_no_host_or_signature_code()
    {
        string[] disallowed = ["FileCat.Archives.Cab", "System.IO.File", "System.IO.Directory", "ICabFileAccess",
            "CabDiskFiles", "PeCabinetLocator", "CompoundFileReader", "MsiCabinetIndex", "HostBudget",
            "AuthenticodeSignature", "CabAuthenticodeDigest", "ISignatureTrustVerifier"];
        string[] candidates = Directory.EnumerateFiles(WritingDirectory, "*.cs")
            .Where(file => Path.GetFileName(file).StartsWith("Cab", StringComparison.Ordinal) || Path.GetFileName(file) == "StrictCabCatalog.cs")
            .ToArray();
        Assert.NotEmpty(candidates);
        foreach (string file in candidates)
        {
            string code = File.ReadAllText(file);
            foreach (string name in disallowed) Assert.DoesNotContain(name, code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Validation_console_and_harness_access_is_explicit_and_buildable()
    {
        const string console = "FileCat.CabInterop";
        AssertFriend(Path.Combine(SourceDirectory, "FileCat.Core", "FileCat.Core.csproj"), console);
        AssertFriend(Path.Combine(SourceDirectory, "FileCat.Archives", "FileCat.Archives.csproj"), console);
        string project = Path.Combine(CabUiText.RepositoryRoot, "eng", "validation", "cab-archive", "CabInterop", "CabInterop.csproj");
        Assert.Equal(console, XDocument.Load(project).Descendants("AssemblyName").Single().Value);
        Assert.Equal("FileCat.Core", typeof(CabFormat).Assembly.GetName().Name);
        Assert.Equal("FileCat.Archives", typeof(CabLzxDecoder).Assembly.GetName().Name);

        static void AssertFriend(string file, string assembly) =>
            Assert.Single(XDocument.Load(file).Descendants("InternalsVisibleTo"), element => (string?)element.Attribute("Include") == assembly);
    }

    [Fact]
    public void FileCat_Archives_grants_its_internals_to_the_fuzz_harness_and_to_no_other_new_assembly()
    {
        string project = Path.Combine(SourceDirectory, "FileCat.Archives", "FileCat.Archives.csproj");
        string[] friends = XDocument.Load(project).Descendants("InternalsVisibleTo")
            .Select(item => (string?)item.Attribute("Include") ?? "").Order(StringComparer.Ordinal).ToArray();
        // The terminal host and its tests use the archive writer's internals by design (the terminal frontend branch).
        Assert.Equal(new[] { "FileCat", "FileCat.App.Tests", "FileCat.ArchiveFuzzHarness",
            "FileCat.CabInterop", "FileCat.Core.Tests", "FileCat.Terminal", "FileCat.Terminal.Tests" }, friends);
    }
}
