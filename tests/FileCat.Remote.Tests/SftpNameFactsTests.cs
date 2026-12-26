using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>
/// Name equivalence in server folders (C-02): an SFTP folder is outside the known classes, each folder is probed, the
/// lookup asks for exactly the name, and with no file IDs a pair is confirmed by type, size and modification time. A
/// comparison of a local folder with a server folder that keeps NFC and NFD apart flags both names.
/// </summary>
public sealed class SftpNameFactsTests : IDisposable
{
    private readonly string _state = Directory.CreateTempSubdirectory("filecat-c02-sftp-").FullName;
    private readonly FakeSftpServer _server = new();
    private readonly RemoteProfile _profile = new() { Name = "C-02", Host = "names.invalid", User = "user", Protocol = RemoteProtocols.Sftp };
    private readonly SftpConnections _connections;
    private readonly SftpProvider _provider;

    public SftpNameFactsTests()
    {
        var interaction = new ScriptedInteraction { HostKeyAnswer = HostKeyDecision.AcceptOnce };
        for (int i = 0; i < 8; i++) interaction.Secrets.Enqueue("secret");
        _connections = new SftpConnections(id => id == _profile.Id ? _profile : null, new FakeConnector(_server),
            new HostKeyTrust(Path.Combine(_state, "known_hosts")), new SessionSecretStore(), interaction);
        _provider = new SftpProvider(_connections, () => [_profile], p => p);
    }

    public void Dispose()
    {
        _connections.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    [Fact]
    public void A_server_folder_is_probed_looked_up_by_exact_name_and_has_no_file_IDs()
    {
        _server.File("/data/report.txt", "abc");
        var folder = SftpProvider.At(_profile, "/data");
        var facts = Assert.IsAssignableFrom<IFolderNameFacts>(_provider.NameFacts);
        var described = facts.Describe(folder, TestContext.Current.CancellationToken);
        Assert.Equal((FolderClass.Unknown, true, false, false, "SFTP"),
            (described.Class, described.Network, described.FileIdsCount, described.OneCaseRule, described.TypeName));
        Assert.Null(NameEquivalence.KnownKey(described));
        using (var lookups = facts.OpenLookups(folder, TestContext.Current.CancellationToken))
        {
            var found = lookups.Lookup("report.txt", TestContext.Current.CancellationToken);
            Assert.Equal((NameLookupOutcome.Found, 3L, false, (string?)null), (found.Outcome, found.Size, found.IsDirectory, found.FileId));
            Assert.Equal(NameLookupOutcome.NotFound, lookups.Lookup("REPORT.TXT", TestContext.Current.CancellationToken).Outcome);
            Assert.Equal(NameLookupOutcome.NotFound, lookups.Lookup("missing.txt", TestContext.Current.CancellationToken).Outcome);
        }
        foreach (var name in new[] { "a/b", "..", ".", "", "x" + (char)0xFFFD, "y" + (char)0xD800 }) Assert.NotNull(facts.RefuseName(name));
        Assert.Null(facts.RefuseName("ok:name\\with*chars"));
    }

    [Fact]
    public void A_compare_against_a_server_that_keeps_NFC_and_NFD_apart_flags_both_rows()
    {
        string nfc = "caf" + (char)0xE9 + ".txt", nfd = "cafe" + (char)0x301 + ".txt";
        string local = Directory.CreateDirectory(Path.Combine(_state, "local")).FullName;
        File.WriteAllText(Path.Combine(local, nfc), "abc");
        _server.File("/data/" + nfd, "abc");
        _server.File("/data/Makefile", "all:");
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        providers.Register(_provider);
        var result = TreeCompare.Compare(providers, Location.FileSystem(local), SftpProvider.At(_profile, "/data"),
            CompareCriteria.Size, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var rows = result.Entries.Where(e => e.RelativePath is not "Makefile").ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
        if (OperatingSystem.IsMacOS())
        {
            // APFS on the left confirms the two spellings as one file the other way: one paired row.
            Assert.Equal(nfd, Assert.Single(rows.Values).RightName);
            return;
        }
        Assert.Equal(2, rows.Count);
        Assert.All(rows.Values, row => Assert.Equal(NameVerdictKind.Unconfirmed, row.IntoRight?.Kind));
        Assert.All(rows.Values, row => Assert.Contains("into the right: Not synchronized:", row.Note));
    }
}
