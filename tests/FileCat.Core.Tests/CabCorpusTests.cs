using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FileCat.Core.Tests;

public sealed class CabCorpusTests
{
    private const string Commit = "1ec1207f5fe26d10be806a4896ab0cad49ff0af5";
    private const string PinnedRecordHash = "91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0";

    [Fact]
    public void Corpus_record_is_unchanged()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(File.ReadAllText(LocateRecord()).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(PinnedRecordHash, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Fact]
    public void Corpus_record_names_the_items_of_the_plan()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(LocateRecord()));
        var record = document.RootElement;
        Assert.Equal("filecat-cab-corpus/1", Text(record, "schema"));
        Assert.Equal(Commit, Text(record, "commit"));
        Assert.Equal("10.0.101", Text(record, "sdk"));
        Assert.Equal(new[]
        {
            $"git -c core.autocrlf=true archive {Commit} | tar -x -C <export>",
            "cd <export>", @"dotnet publish src\FileCat.Core\FileCat.Core.csproj -c Release -r win-x64 --self-contained false",
            "    -p:PublishReadyToRun=true -p:DebugType=none -p:ContinuousIntegrationBuild=true -p:Deterministic=true",
            "    -p:PathMap=<export>=/_/ -nodeReuse:false -o <out>", @"C3 = <out>\FileCat.Core.dll"
        }, record.GetProperty("c3Command").EnumerateArray().Select(command => command.GetString()));
        (string Id, string File, int Bytes, string Hash)[] expected =
        [
            ("C1", "text-source.txt", 6291456, "a048b2550c3c41ba3415a72e9581c86ceec7fc091d17dfe60afff2fe93675a45"),
            ("C2", "text-docs.txt", 2713735, "6dad7bfc0bdfe056fa3dd2682499775ccb080dbefe39b8fa4862441e73f538cd"),
            ("C3", "code-x64.bin", 16297984, "569a79b55140bc74306fcfb3162da5c1ecda686af646608e1a172b43c7e2e0aa"),
            ("C4", "compressed.bin", 4508265, "a182664e3936e03966bc6f810b0bf794b4c6806977b23cf1beb7656b6bb10745"),
            ("C5", "repetitive.bin", 4194304, "eb1ca052cc19c47bf401bb350c8eb44a68fa717aa6905cec4ed2e7d50ee9c919"),
            ("C6", "sparse.bin", 4194304, "b00e86a6e3125196bb5a39e98d1d46126aedaee3e384c6812d8957035bb944d9"),
        ];
        Assert.Equal(expected, record.GetProperty("items").EnumerateArray().Select(item =>
            (Text(item, "id"), Text(item, "file"), item.GetProperty("bytes").GetInt32(), Text(item, "sha256"))));
        Assert.Equal(JsonValueKind.Null, record.GetProperty("x86Contingency").ValueKind);
    }

    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private static string LocateRecord()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FileCat.slnx"))) directory = directory.Parent;
        if (directory is null) throw new FileNotFoundException("The checkout is required to verify the frozen CAB corpus.");
        return Path.Combine(directory.FullName, "docs", "validation", "cab-archive", "CORPUS.json");
    }
}
