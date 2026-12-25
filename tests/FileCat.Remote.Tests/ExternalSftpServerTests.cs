using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>
/// Opt-in real-server check. The caller provisions and later removes one private /tmp directory on the
/// external host; no test writes outside it. The known-hosts file must already pin that host's key.
/// </summary>
public sealed class ExternalSftpServerTests
{
    private sealed record Fixture(RemoteProfile Profile, string Root, IReadOnlyList<byte[]> HostKeys,
        bool RenamesLinksThemselves);

    private static Fixture Configure()
    {
        string? host = Environment.GetEnvironmentVariable("FILECAT_TV12_SFTP_HOST");
        if (string.IsNullOrWhiteSpace(host)) Assert.Skip("Set FILECAT_TV12_SFTP_HOST for an owned external SFTP fixture.");

        string user = Require("FILECAT_TV12_SFTP_USER");
        string keyFile = Require("FILECAT_TV12_SFTP_KEY_FILE");
        string knownHosts = Require("FILECAT_TV12_SFTP_KNOWN_HOSTS");
        string root = Require("FILECAT_TV12_SFTP_ROOT");
        Assert.Matches("^/tmp/filecat-tv12-(mac-[A-Za-z0-9]+|proftpd-[A-Za-z0-9_]+/files)$", root);
        Assert.True(File.Exists(keyFile), "The selected private key is absent.");
        Assert.True(File.Exists(knownHosts), "The selected known-hosts file is absent.");

        string portText = Environment.GetEnvironmentVariable("FILECAT_TV12_SFTP_PORT") ?? "22";
        Assert.True(int.TryParse(portText, out int port) && port is > 0 and <= 65535, "Invalid external SFTP port.");
        string address = port == 22 ? host! : $"[{host}]:{port}";
        var hostKeys = File.ReadLines(knownHosts)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields.Length >= 3 && fields[0].Split(',').Contains(address, StringComparer.Ordinal))
            .Select(fields => Convert.FromBase64String(fields[2]))
            .ToArray();
        Assert.NotEmpty(hostKeys);
        string renameText = Require("FILECAT_TV12_SFTP_RENAMES_LINKS");
        Assert.True(bool.TryParse(renameText, out bool renamesLinks), "Set the expected server link-rename behavior.");

        return new Fixture(new RemoteProfile
        {
            Name = "TV-12 external SFTP",
            Host = host!, Port = port, User = user, Auth = RemoteAuth.Key, KeyFile = keyFile,
            InitialPath = root,
        }, root, hostKeys, renamesLinks);
    }

    private static string Require(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value :
        throw new InvalidOperationException($"Set {name} with the external SFTP fixture.");

    private static ConnectContext Context(Fixture fixture, bool allowKey, Action<byte[]>? observed = null) => new()
    {
        ApproveHostKey = key =>
        {
            observed?.Invoke(key);
            return allowKey && fixture.HostKeys.Any(known => known.AsSpan().SequenceEqual(key));
        },
        GetSecret = _ => null,
        AnswerPrompts = (_, _) => null,
    };

    [Fact]
    public void Pinned_external_server_round_trips_a_file_and_exact_entry()
    {
        var fixture = Configure();
        string? acceptedKeySha256 = null;
        using var channel = new SshNetConnector().Connect(fixture.Profile,
            Context(fixture, allowKey: true, key => acceptedKeySha256 = Convert.ToHexString(SHA256.HashData(key))),
            TestContext.Current.CancellationToken);
        Assert.True(channel.IsConnected);
        Assert.NotNull(acceptedKeySha256);
        TestContext.Current.TestOutputHelper?.WriteLine("accepted_host_key_sha256=" + acceptedKeySha256);
        Assert.Equal(fixture.RenamesLinksThemselves, channel.RenamesLinksThemselves);
        Assert.True(channel.Stat(fixture.Root)?.IsDirectory);
        var rootSecurity = Assert.IsType<SshNetChannel>(channel).ReadExactSecurity(fixture.Root,
            TestContext.Current.CancellationToken);
        Assert.Equal(RemoteSecurityObservation.ExactLStat, rootSecurity.Observation);
        Assert.NotNull(rootSecurity.UserId);
        Assert.NotNull(rootSecurity.GroupId);

        string name = "filecat-tv12-probe-" + Guid.NewGuid().ToString("N");
        string original = RemotePath.Combine(fixture.Root, name);
        string renamed = original + "-renamed";
        byte[] payload = RandomNumberGenerator.GetBytes(129);
        try
        {
            using (var input = new MemoryStream(payload))
            {
                var uploaded = channel.UploadNewStated(input, original, () => DateTime.UtcNow.AddMinutes(-1));
                Assert.Equal(payload.Length, uploaded?.Size);
            }

            Assert.NotNull(channel.LookupExact(original, TestContext.Current.CancellationToken));
            var read = channel.OpenReadStated(original);
            Assert.Equal(payload.Length, read.Stat?.Size);
            using (var content = Assert.IsAssignableFrom<Stream>(read.Content))
            using (var copy = new MemoryStream())
            {
                content.CopyTo(copy);
                Assert.Equal(payload, copy.ToArray());
            }

            channel.Rename(original, renamed);
            Assert.Null(channel.LookupExact(original, TestContext.Current.CancellationToken));
            Assert.Contains(channel.List(fixture.Root, TestContext.Current.CancellationToken), entry =>
                entry.Name == name + "-renamed" && entry.Size == payload.Length && !entry.IsLink);
        }
        finally
        {
            foreach (var entry in channel.List(fixture.Root, TestContext.Current.CancellationToken))
                if (entry.Name == name || entry.Name == name + "-renamed") entry.Delete();
        }
        Assert.Null(channel.LookupExact(renamed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Rejected_external_host_key_prevents_connection()
    {
        var fixture = Configure();
        int reviews = 0;
        Assert.ThrowsAny<IOException>(() => new SshNetConnector().Connect(fixture.Profile,
            Context(fixture, allowKey: false, _ => Interlocked.Increment(ref reviews)),
            TestContext.Current.CancellationToken));
        Assert.Equal(1, reviews);
    }

    [Fact]
    public async Task Proftpd_link_rename_is_refused_without_touching_its_target()
    {
        var fixture = Configure();
        if (fixture.RenamesLinksThemselves)
            Assert.Skip("This check requires the private ProFTPD server's link-rename behavior.");
        Assert.StartsWith("/tmp/filecat-tv12-proftpd-", fixture.Root, StringComparison.Ordinal);
        Assert.EndsWith("/files", fixture.Root, StringComparison.Ordinal);
        Assert.True(Directory.Exists(fixture.Root));

        string name = "filecat-tv12-link-" + Guid.NewGuid().ToString("N");
        string target = Path.Combine(fixture.Root, name + "-target");
        string link = Path.Combine(fixture.Root, name);
        string renamed = Path.Combine(fixture.Root, name + "-renamed");
        string state = Path.Combine(Path.GetDirectoryName(fixture.Root)!, name + "-state");
        byte[] content = RandomNumberGenerator.GetBytes(41);
        try
        {
            File.WriteAllBytes(target, content);
            File.CreateSymbolicLink(link, Path.GetFileName(target));
            Directory.CreateDirectory(state);
            var interaction = new ScriptedInteraction { HostKeyAnswer = HostKeyDecision.Reject };
            using var connections = new SftpConnections(id => id == fixture.Profile.Id ? fixture.Profile : null,
                new SshNetConnector(), new HostKeyTrust(Path.Combine(state, "known_hosts"), [Require("FILECAT_TV12_SFTP_KNOWN_HOSTS")]),
                new SessionSecretStore(), interaction);
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            providers.Register(new SftpProvider(connections, () => [fixture.Profile], p => p));
            SftpJobs.Register();
            var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(state, "journal"));
            using (var lease = connections.Lease(fixture.Profile.Id, TestContext.Current.CancellationToken))
            {
                Assert.False(lease.Channel.RenamesLinksThemselves);
                Assert.True(lease.Channel.List(fixture.Root, TestContext.Current.CancellationToken)
                    .Single(entry => entry.Name == name).IsLink);
            }
            var job = jobs.Submit(new JobRequest
            {
                Kind = JobKind.Rename,
                Sources = [new ItemRef(SftpProvider.At(fixture.Profile, fixture.Root), name, EntryKind.File)],
                NewName = Path.GetFileName(renamed),
            });
            while (!job.State.IsFinished())
                await Task.Delay(20, TestContext.Current.CancellationToken);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("it is a link", StringComparison.Ordinal));
            Assert.Empty(interaction.HostKeyQuestions);
            Assert.Equal(content, File.ReadAllBytes(target));
            Assert.Equal(Path.GetFileName(target), new FileInfo(link).LinkTarget);
            Assert.False(File.Exists(renamed));
        }
        finally
        {
            if (File.Exists(link)) File.Delete(link);
            if (File.Exists(target)) File.Delete(target);
            if (Directory.Exists(state)) Directory.Delete(state, recursive: true);
        }
    }
}
