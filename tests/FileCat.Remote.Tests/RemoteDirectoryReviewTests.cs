using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>
/// Before FileCat writes into a server folder, and before it saves an edited server file, every folder in the path must be
/// an ordinary one and no link. OpenSSH answers that for each folder by its path. Another SFTP server may look through a
/// link then, and FTP has no such request: there, only a listing of the folder above tells a link from what it points to.
/// </summary>
public sealed class RemoteDirectoryReviewTests : IDisposable
{
    private const string OpenSsh = "OpenSSH", OtherSftp = "other SFTP server", Ftp = "FTP server";

    private readonly string _state = Directory.CreateTempSubdirectory("filecat-folder-review-").FullName;
    private readonly FakeSftpServer _server = new();
    private readonly List<SftpConnections> _connections = [];
    private readonly RemoteProfile _sftp = new() { Host = "owned.invalid", User = "user" };
    private readonly RemoteProfile _ftp = new() { Host = "owned.invalid", User = "user", Protocol = RemoteProtocols.Ftp, PlainTextAccepted = true };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public RemoteDirectoryReviewTests()
    {
        _server.File("/data/site/notes.txt", "base");
        _server.Dir("/data/site/pages");
        _server.Link("/data/alias", "/data/site");
        _server.Link("/data/broken", "/nowhere");
    }

    public void Dispose()
    {
        foreach (var connections in _connections) connections.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    private SftpProvider Provider(RemoteProfile profile, ISftpConnector? connector = null)
    {
        var interaction = new ScriptedInteraction { HostKeyAnswer = HostKeyDecision.AcceptOnce };
        for (int i = 0; i < 8; i++) interaction.Secrets.Enqueue("secret");
        var connections = new SftpConnections(id => id == profile.Id ? profile : null, connector ?? new FakeConnector(_server),
            new HostKeyTrust(Path.Combine(_state, "known_hosts-" + _connections.Count)), new SessionSecretStore(), interaction);
        _connections.Add(connections);
        return new SftpProvider(connections, () => [profile], p => p);
    }

    private RemoteProfile Use(string server)
    {
        _server.LooksUpLinksThemselves = server == OpenSsh;
        return server == Ftp ? _ftp : _sftp;
    }

    private bool Ordinary(string server, string path)
    {
        var profile = Use(server);
        return Provider(profile).IsOrdinaryDestinationDirectory(SftpProvider.At(profile, path), Token);
    }

    private (ContentRevision? Revision, string? Sha256) Read(string server, string folder, string name)
    {
        var profile = Use(server);
        return RemoteEditRevision.Read(Provider(profile), SftpProvider.At(profile, folder), RemotePath.Combine(folder, name), Token);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_10.0p2 Debian-7", "1", true)]
    [InlineData("SSH-2.0-OpenSSH_for_Windows_9.5", "1", true)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.20", null, false)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.20", "2", false)]
    [InlineData("SSH-2.0-mod_sftp", "1", false)]
    [InlineData("SSH-2.0-Go", "1", false)]
    [InlineData(null, "1", false)]
    public void Only_OpenSSH_s_own_server_is_known_to_answer_as_it_lists(string? banner, string? fsync, bool known)
    {
        var extensions = new Dictionary<string, string> { ["posix-rename@openssh.com"] = "1", ["statvfs@openssh.com"] = "2" };
        if (fsync is not null) extensions["fsync@openssh.com"] = fsync;
        Assert.Equal(known, SftpServerQualification.LooksUpAsListed(banner, extensions));
    }

    [Fact]
    public void OpenSSH_is_asked_for_each_folder_and_lists_none()
    {
        Assert.True(Ordinary(OpenSsh, "/data/site/pages"));
        Assert.Equal(["/data", "/data/site", "/data/site/pages"], _server.Lookups);
        Assert.True(Ordinary(OpenSsh, "/"));
        Assert.Equal("/", _server.Lookups.Last());
        Assert.Empty(_server.Listings);
    }

    [Theory]
    [InlineData(OtherSftp)]
    [InlineData(Ftp)]
    public void Any_other_server_lists_the_folders(string server)
    {
        Assert.True(Ordinary(server, "/data/site/pages"));
        Assert.Equal(["/", "/data", "/data/site", "/data/site/pages"], _server.Listings.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(_server.Lookups);
    }

    public static TheoryData<string, string, bool> Paths
    {
        get
        {
            var paths = new TheoryData<string, string, bool>();
            foreach (string server in new[] { OpenSsh, OtherSftp, Ftp })
            {
                paths.Add(server, "/", true);
                paths.Add(server, "/data/site", true);
                paths.Add(server, "/data//site/", true);
                paths.Add(server, "/data/alias", false);
                paths.Add(server, "/data/alias/pages", false);
                paths.Add(server, "/data/broken", false);
                paths.Add(server, "/data/site/notes.txt", false);
                paths.Add(server, "/data/site/notes.txt/pages", false);
                paths.Add(server, "/data/none/pages", false);
                paths.Add(server, "/data/site/.", false);
                paths.Add(server, "/data/site/../site", false);
            }
            return paths;
        }
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public void Only_a_folder_reached_through_ordinary_folders_is_a_target(string server, string path, bool ordinary)
    {
        Assert.Equal(ordinary, Ordinary(server, path));
    }

    [Fact]
    public void A_folder_above_that_cannot_be_listed_stands_in_the_way_only_where_it_has_to_be_listed()
    {
        _server.Unlistable.Add("/data");
        Assert.True(Ordinary(OpenSsh, "/data/site"));
        Assert.Equal(Hash("base"), Read(OpenSsh, "/data/site", "notes.txt").Sha256);
        Assert.Throws<UnauthorizedAccessException>(() => Ordinary(OtherSftp, "/data/site"));
        Assert.Throws<UnauthorizedAccessException>(() => Ordinary(Ftp, "/data/site"));
    }

    /// <summary>Such a server would look through the link in "alias\pages" without a word about it.</summary>
    [Fact]
    public void On_a_Windows_server_a_link_cannot_hide_before_a_backslash()
    {
        _server.BackslashSeparates = true;
        Assert.False(Ordinary(OpenSsh, @"/data/alias\pages"));
        Assert.False(Ordinary(OpenSsh, @"/data/site\pages"));
        Assert.Equal((null, null), Read(OpenSsh, "/data", @"alias\notes.txt"));
        Assert.DoesNotContain(_server.Lookups, asked => asked.Contains('\\'));
    }

    [Fact]
    public void Elsewhere_a_name_may_hold_a_backslash()
    {
        _server.File(@"/data/odd\name/notes\1.txt", "odd");
        Assert.True(Ordinary(OpenSsh, @"/data/odd\name"));
        Assert.Equal(Hash("odd"), Read(OpenSsh, @"/data/odd\name", @"notes\1.txt").Sha256);
        _server.Link(@"/data/odd\link", "/data/site");
        Assert.False(Ordinary(OpenSsh, @"/data/odd\link"));
    }

    [Fact]
    public void A_stop_is_noticed_before_each_folder()
    {
        using var channel = new FakeChannel(_server);
        using var stop = new CancellationTokenSource();
        int checks = 0;
        Assert.Throws<OperationCanceledException>(() => RemoteDirectoryReview.IsOrdinary(channel, "/data/site/pages", stop.Token, () =>
        {
            if (++checks == 2) stop.Cancel();
        }));
        Assert.Equal(["/data"], _server.Lookups);
    }

    [Theory]
    [InlineData(OpenSsh)]
    [InlineData(OtherSftp)]
    [InlineData(Ftp)]
    public void An_edited_file_is_read_with_its_revision(string server)
    {
        var file = _server.Lookup("/data/site/notes.txt", followFinal: false)!;
        var (revision, sha256) = Read(server, "/data/site", "notes.txt");
        Assert.Equal(new ContentRevision(4, file.Modified.Ticks), revision);
        Assert.Equal(Hash("base"), sha256);
        Assert.Equal((null, null), Read(server, "/data/site", "gone.txt"));
        if (server == OpenSsh) Assert.Empty(_server.Listings);
        else Assert.Empty(_server.Lookups);
    }

    [Theory]
    [InlineData(OpenSsh, "file")]
    [InlineData(OpenSsh, "folder")]
    [InlineData(OpenSsh, "folder above")]
    [InlineData(OtherSftp, "file")]
    [InlineData(OtherSftp, "folder")]
    [InlineData(OtherSftp, "folder above")]
    [InlineData(Ftp, "file")]
    [InlineData(Ftp, "folder")]
    [InlineData(Ftp, "folder above")]
    public void An_edited_file_is_not_read_through_a_link_or_as_a_folder(string server, string changed)
    {
        _server.File("/other/site/notes.txt", "someone else's");
        var read = new List<string>();
        _server.OnRead = read.Add;
        switch (changed)
        {
            case "file": _server.Link("/data/site/notes.txt", "/other/site/notes.txt"); break;
            case "folder": _server.Dir("/data/site").Children.Remove("notes.txt"); _server.Dir("/data/site/notes.txt"); break;
            case "folder above": _server.Link("/data", "/other"); break;
        }
        var refused = Assert.Throws<IOException>(() => Read(server, "/data/site", "notes.txt"));
        Assert.Contains(changed == "folder above" ? "became a link" : "now a link or folder", refused.Message);
        Assert.Empty(read);
    }

    [Theory]
    [InlineData(OpenSsh)]
    [InlineData(OtherSftp)]
    [InlineData(Ftp)]
    public void A_file_that_changes_while_it_is_read_is_refused(string server)
    {
        _server.OnRead = path => _server.Lookup(path, followFinal: false)!.Modified += TimeSpan.FromSeconds(3);
        var refused = Assert.Throws<IOException>(() => Read(server, "/data/site", "notes.txt"));
        Assert.Contains("changed while its edit baseline was checked", refused.Message);
    }

    [Theory]
    [InlineData(OpenSsh, true)]
    [InlineData(OpenSsh, false)]
    [InlineData(OtherSftp, true)]
    [InlineData(Ftp, true)]
    public async Task Saving_an_edit_lists_no_folder_above_the_file_s_own_on_OpenSSH(string server, bool replacesInOneStep)
    {
        _server.PosixRename = replacesInOneStep;
        var job = await SaveAsync(server, "mine");
        Assert.Equal((JobState.Completed, "mine"), (job.State, _server.Read("/data/site/notes.txt")));
        string[] listed = [.. _server.Listings.Keys.Order(StringComparer.Ordinal)];
        Assert.Equal(server == OpenSsh ? ["/data/site"] : ["/", "/data", "/data/site"], listed);
    }

    [Theory]
    [InlineData(OpenSsh)]
    [InlineData(OtherSftp)]
    [InlineData(Ftp)]
    public async Task A_folder_above_that_becomes_a_link_during_the_save_stops_it(string server)
    {
        _server.File("/other/site/notes.txt", "base");
        var original = _server.Dir("/data/site");
        _server.DuringUpload = () => _server.Link("/data", "/other");
        var job = await SaveAsync(server, "mine");
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("base", _server.Read("/other/site/notes.txt"));
        Assert.Equal(["notes.txt"], _server.Dir("/other/site").Children.Keys);
        Assert.Contains(original.Children.Keys, name => name.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
    }

    /// <summary>The upload that saves an edited server file, as the edit session requests it.</summary>
    private async Task<Job> SaveAsync(string server, string text)
    {
        var profile = Use(server);
        var file = _server.Lookup("/data/site/notes.txt", followFinal: false)!;
        string working = Path.Combine(_state, "working.txt");
        File.WriteAllText(working, text);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        providers.Register(Provider(profile));
        SftpJobs.Register();
        var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(_state, "journal"));
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(working, EntryKind.File)],
            Destination = SftpProvider.At(profile, "/data/site"),
            NewName = "notes.txt",
            ExpectedTarget = new ContentRevision(file.Data.Length, file.Modified.Ticks),
            ExpectedTargetSha256 = Convert.ToHexString(SHA256.HashData(file.Data)),
            RequireRemoteDestinationDirectory = true,
            Options = new TransferOptions { Conflicts = ConflictPolicy.Skip },
        });
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!job.State.IsFinished() || jobs.HasActiveWork)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), $"The save is still {job.State}.");
            await Task.Delay(10, Token);
        }
        return job;
    }

    /// <summary>The same on a real server: OpenSSH's own answer for a link, and for a folder with no right to list it.</summary>
    [Fact]
    public void A_real_OpenSSH_server_tells_a_linked_folder_from_one_that_cannot_be_listed()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("The user-mode OpenSSH server needs Linux or macOS."); return; }
        using var sshd = TestSshd.TryStart();
        if (sshd is null) { Assert.Skip("No user-mode OpenSSH sshd is available on this platform."); return; }
        string passage = Path.Combine(sshd.Files, "passage"), pages = Path.Combine(passage, "pages");
        Directory.CreateDirectory(pages);
        File.WriteAllText(Path.Combine(pages, "notes.txt"), "base");
        Directory.CreateSymbolicLink(Path.Combine(sshd.Files, "alias"), passage);
        File.SetUnixFileMode(passage, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var profile = sshd.Profile;
            var provider = Provider(profile, new SshNetConnector());
            bool Reviewed(string path) => provider.IsOrdinaryDestinationDirectory(SftpProvider.At(profile, path), Token);
            using (var lease = _connections[^1].Lease(profile.Id, Token)) Assert.True(lease.Channel.LooksUpLinksThemselves);
            Assert.True(Reviewed(pages));
            Assert.False(Reviewed(Path.Combine(sshd.Files, "alias")));
            Assert.False(Reviewed(Path.Combine(sshd.Files, "alias", "pages")));
            Assert.False(Reviewed(Path.Combine(pages, "notes.txt")));
            Assert.False(Reviewed(Path.Combine(pages, "none")));
            Assert.False(Reviewed(pages + "/."));
            Assert.False(Reviewed(passage + "/../passage"));
            Assert.True(Reviewed("/"));
            Assert.Equal(Hash("base"), RemoteEditRevision.Read(provider, SftpProvider.At(profile, pages), pages + "/notes.txt", Token).Sha256);
            Assert.Throws<IOException>(() => RemoteEditRevision.Read(provider, SftpProvider.At(profile, sshd.Files + "/alias/pages"),
                sshd.Files + "/alias/pages/notes.txt", Token));
        }
        finally { File.SetUnixFileMode(passage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>
    /// sshd's banner does not say which program serves SFTP behind it. Without that program's own word its folders are listed:
    /// this one refuses to look anything up.
    /// </summary>
    [Fact]
    public void A_real_server_without_the_extension_lists_its_folders()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("The user-mode OpenSSH server needs Linux or macOS."); return; }
        using var sshd = TestSshd.TryStart(deniedRequests: "fsync,lstat");
        if (sshd is null) { Assert.Skip("No user-mode OpenSSH sshd is available on this platform."); return; }
        string pages = Path.Combine(sshd.Files, "pages");
        Directory.CreateDirectory(pages);
        Directory.CreateSymbolicLink(Path.Combine(sshd.Files, "alias"), pages);
        var profile = sshd.Profile;
        var provider = Provider(profile, new SshNetConnector());
        using (var lease = _connections[^1].Lease(profile.Id, Token)) Assert.False(lease.Channel.LooksUpLinksThemselves);
        Assert.True(provider.IsOrdinaryDestinationDirectory(SftpProvider.At(profile, pages), Token));
        Assert.False(provider.IsOrdinaryDestinationDirectory(SftpProvider.At(profile, sshd.Files + "/alias"), Token));
    }
}
