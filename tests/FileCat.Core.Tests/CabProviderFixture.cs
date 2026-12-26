using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Core.Tests;

internal sealed class CabProviderFixture : IDisposable
{
    private readonly TempDir directory = new();
    internal CabProviderFixture(byte[] bytes, string name = "x.cab")
    {
        Path = directory.File(name);
        File.WriteAllBytes(Path, bytes);
        Root = ArchiveProvider.ForFile(Path, ArchiveKind.Cab);
        Files = new IdentityAwareTestFiles();
        Archives = new ArchiveProvider(System.IO.Path.Combine(directory.Path, "spool"), Providers)
            { GetSourceIdentity = Files.GetFileIdentity, GetOpenedSourceIdentity = Files.GetHandleIdentity };
        Zip = new ZipProvider(System.IO.Path.Combine(directory.Path, "spool"))
            { OtherArchives = Archives, GetSourceIdentity = Files.GetFileIdentity, GetOpenedSourceIdentity = Files.GetHandleIdentity };
        Local = new LocalFileSystemProvider { ContainerDetector = new ContainerDetectors(Zip, Archives) };
        Results = new ResultSetProvider(Providers, Files);
        Providers.Register(Local);
        Providers.Register(Zip);
        Providers.Register(Archives);
        Providers.Register(Results);
    }

    internal string Path { get; }
    internal string Folder => directory.Path;
    internal string FileAt(string name) => System.IO.Path.Combine(Folder, name);
    internal Location Root { get; }
    internal ProviderRegistry Providers { get; } = new();
    internal ArchiveProvider Archives { get; }
    internal ZipProvider Zip { get; }
    internal LocalFileSystemProvider Local { get; }
    internal ResultSetProvider Results { get; }
    internal IdentityAwareTestFiles Files { get; }
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal Sink List(Location at)
    {
        var sink = new Sink();
        Providers.For(at).EnumerateAsync(at, sink, Ct).GetAwaiter().GetResult();
        return sink;
    }

    /// <summary>A member read through the provider's own <c>OpenContent</c>, outside any read operation.</summary>
    internal byte[] ReadWithoutOperation(Location at, string name)
    {
        var item = new ItemRef(at, name, EntryKind.File);
        using var source = ProgressiveContent.Sequential(Providers.For(at).OpenContent(item)) ?? throw new InvalidDataException("No test content.");
        using var bytes = new MemoryStream();
        var buffer = new byte[32768];
        long offset = 0;
        for (int count; (count = source.Read(offset, buffer)) > 0; offset += count) bytes.Write(buffer, 0, count);
        return bytes.ToArray();
    }

    internal byte[] Read(Location at, string name, int ordinal = 0, ArchiveReadOperation? operation = null)
    {
        var provider = Providers.For(at);
        var item = new ItemRef(at, name, EntryKind.File) { Ordinal = ordinal };
        using var source = ProgressiveContent.Sequential(ArchiveReadOperation.OpenContent(provider, item,
            operation ?? new ArchiveReadOperation(Ct), null, out _)) ?? throw new InvalidDataException("No test content.");
        using var bytes = new MemoryStream();
        var buffer = new byte[32768];
        long offset = 0;
        int count;
        while ((count = source.Read(offset, buffer)) > 0)
        {
            bytes.Write(buffer, 0, count);
            offset += count;
        }
        return bytes.ToArray();
    }

    public void Dispose()
    {
        foreach (string name in Directory.EnumerateFiles(Folder))
        {
            Archives.Release(name);
            Zip.Release(name);
        }
        directory.Dispose();
    }

    internal sealed class Sink : IEnumerationSink
    {
        internal List<EntryData> Entries { get; } = [];
        internal List<string> Issues { get; } = [];
        internal List<string> Notes { get; } = [];
        internal List<(bool IsNote, string Message)> Reports { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var entry in entries) Entries.Add(entry);
        }
        public void ReportIssue(LocalizedText message) { Issues.Add(message); Reports.Add((false, message)); }
        public void ReportNote(LocalizedText message) { Notes.Add(message); Reports.Add((true, message)); }
    }
}
