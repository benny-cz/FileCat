using System.Security.Cryptography;
using FileCat.Core.State;
using FileCat.Remote.Ftp;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>Opt-in FileCat client checks against a separately owned FTP/FTPS server fixture.</summary>
public sealed class ExternalFtpServerTests
{
    private sealed record Fixture(RemoteProfile Profile, string Root, string CertificateSha256);

    private static Fixture Configure()
    {
        string? host = Environment.GetEnvironmentVariable("FILECAT_TV12_FTP_HOST");
        if (string.IsNullOrWhiteSpace(host)) Assert.Skip("Set FILECAT_TV12_FTP_HOST for an owned external FTP fixture.");
        string portText = Require("FILECAT_TV12_FTP_PORT");
        Assert.True(int.TryParse(portText, out int port) && port is > 0 and <= 65535, "Invalid external FTP port.");
        string root = Require("FILECAT_TV12_FTP_ROOT");
        Assert.Matches("^/tmp/filecat-tv12-vsftpd-[A-Za-z0-9_]+/files/upload$", root);
        string protocol = Require("FILECAT_TV12_FTP_PROTOCOL");
        Assert.Contains(protocol, new[] { RemoteProtocols.Ftp, RemoteProtocols.FtpExplicitTls });
        string certificateSha256 = Environment.GetEnvironmentVariable("FILECAT_TV12_FTP_CERT_SHA256") ?? string.Empty;
        if (protocol == RemoteProtocols.FtpExplicitTls) Assert.Matches("^[0-9A-Fa-f]{64}$", certificateSha256);
        return new Fixture(new RemoteProfile
        {
            Name = "TV-12 external FTP", Host = host!, Port = port, User = "anonymous",
            Protocol = protocol, PlainTextAccepted = protocol == RemoteProtocols.Ftp, InitialPath = root,
        }, root, certificateSha256);
    }

    private static string Require(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value :
        throw new InvalidOperationException($"Set {name} with the external FTP fixture.");

    private static ConnectContext Context(Fixture fixture, bool acceptCertificate = true) => new()
    {
        ApproveHostKey = _ => false,
        ApproveCertificate = cert => acceptCertificate &&
            cert.Sha256.Equals(fixture.CertificateSha256, StringComparison.OrdinalIgnoreCase),
        GetSecret = _ => null,
        AnswerPrompts = (_, _) => null,
    };

    [Fact]
    public void External_server_round_trips_a_file_and_exact_entry()
    {
        var fixture = Configure();
        using var channel = new FluentFtpConnector().Connect(fixture.Profile, Context(fixture),
            TestContext.Current.CancellationToken);
        Assert.True(channel.IsConnected);
        Assert.NotNull(channel.List(fixture.Root, TestContext.Current.CancellationToken));
        string name = "filecat-tv12-probe-" + Guid.NewGuid().ToString("N");
        string original = RemotePath.Combine(fixture.Root, name);
        string renamed = original + "-renamed";
        byte[] payload = RandomNumberGenerator.GetBytes(129);
        try
        {
            using (var input = new MemoryStream(payload))
            {
                var uploaded = channel.UploadNewStated(input, original, () => null);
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
    public void External_server_rejects_an_unknown_login()
    {
        var fixture = Configure();
        var invalid = new RemoteProfile
        {
            Name = fixture.Profile.Name, Host = fixture.Profile.Host, Port = fixture.Profile.Port,
            Protocol = fixture.Profile.Protocol, User = "filecat-unknown-user",
        };
        var context = new ConnectContext
        {
            ApproveHostKey = _ => false,
            ApproveCertificate = cert => cert.Sha256.Equals(fixture.CertificateSha256, StringComparison.OrdinalIgnoreCase),
            GetSecret = _ => "wrong-password",
            AnswerPrompts = (_, _) => null,
        };
        Assert.Throws<RemoteAuthenticationException>(() => new FluentFtpConnector().Connect(invalid, context,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void External_ftps_rejects_an_unapproved_certificate()
    {
        var fixture = Configure();
        if (fixture.Profile.Protocol != RemoteProtocols.FtpExplicitTls) Assert.Skip("Requires an explicit FTPS fixture.");
        Assert.Throws<CertificateRejectedException>(() => new FluentFtpConnector().Connect(fixture.Profile,
            Context(fixture, acceptCertificate: false), TestContext.Current.CancellationToken));
    }
}
