using System.Collections.Concurrent;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>
/// Secrets (passwords, key passphrases) by reference (plan §14.1): an OS credential store where one exists, never
/// settings files, logs, or workspaces.
/// </summary>
public interface ISecretStore
{
    /// <summary>True when secrets survive restarts (an OS credential store); false for the session-only fallback.</summary>
    bool IsPersistent { get; }

    /// <summary>
    /// The saved secret, or null when there is none. The store may ask the person first (to unlock it, or to let FileCat
    /// read the item); when it then stays locked, <see cref="SecretStoreLockedException"/>.
    /// </summary>
    string? Read(string key);

    /// <summary>
    /// As <see cref="Read"/>, but nobody is asked anything: a store that would have to ask throws
    /// <see cref="SecretStoreLockedException"/> instead. The default suits a store that never asks.
    /// </summary>
    string? ReadWithoutAsking(string key) => Read(key);

    /// <summary>Saves or replaces a secret; <paramref name="label"/> is what the OS store shows the user.</summary>
    void Write(string key, string secret, string? label = null);

    void Delete(string key);
}

/// <summary>
/// The OS store is locked, or did not let FileCat read an item, and nobody was asked or the person declined. The message is
/// a sentence for them.
/// </summary>
public sealed class SecretStoreLockedException : IOException
{
    public SecretStoreLockedException(LocalizedText message) : base(message.ToString()) => Fault.Attach(this, message);
}

/// <summary>The fallback without an OS store: secrets live in memory until FileCat exits (no plaintext persistence).</summary>
public sealed class SessionSecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool IsPersistent => false;

    public string? Read(string key) => _secrets.TryGetValue(key, out var s) ? s : null;

    public void Write(string key, string secret, string? label = null) => _secrets[key] = secret;

    public void Delete(string key) => _secrets.TryRemove(key, out _);
}

/// <summary>A saved server connection. It holds no secret: a stored password or passphrase is referenced by <see cref="Id"/>.</summary>
public sealed class RemoteProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    /// <summary>"sftp" (default), "ftpes" (FTP with explicit TLS), "ftps" (implicit TLS), or "ftp" (unencrypted).</summary>
    public string Protocol { get; set; } = RemoteProtocols.Sftp;
    /// <summary>The user chose unencrypted FTP knowingly (in the connection dialog), so connecting does not ask again.</summary>
    public bool PlainTextAccepted { get; set; }
    public string User { get; set; } = string.Empty;
    /// <summary>"password", "key", "keyboard-interactive", or "agent" (keys held by an SSH agent).</summary>
    public string Auth { get; set; } = RemoteAuth.Password;
    /// <summary>Private key file for <see cref="RemoteAuth.Key"/> (OpenSSH, PuTTY, or PKCS#8 format).</summary>
    public string? KeyFile { get; set; }
    /// <summary>Folder opened after connecting; empty for the server's home folder.</summary>
    public string? InitialPath { get; set; }
    /// <summary>Whether the user chose to keep the password or passphrase in the OS secret store.</summary>
    public bool SaveSecret { get; set; }

    /// <summary>Not saved: connections typed as sftp:// addresses live for the session only.</summary>
    public bool Temporary { get; set; }

    [Technical]
    public string SecretKey => "FileCat/sftp/" + Id;

    public string Display => (User.Length > 0 ? User + "@" : "") + Host + (Port == RemoteProtocols.DefaultPort(Protocol) ? "" : ":" + Port);

    public bool IsFtp => RemoteProtocols.IsFtp(Protocol);
}

[Tokens]
public static class RemoteProtocols
{
    public const string Sftp = "sftp";
    /// <summary>FTP upgraded to TLS with AUTH TLS (FileZilla and WinSCP call this ftpes://).</summary>
    public const string FtpExplicitTls = "ftpes";
    /// <summary>FTP inside TLS from the first byte, usually on port 990 (ftps://).</summary>
    public const string FtpImplicitTls = "ftps";
    /// <summary>Unencrypted FTP: passwords and files travel in the clear, so it is only ever an explicit choice.</summary>
    public const string Ftp = "ftp";

    public static bool IsFtp(string protocol) => protocol is FtpExplicitTls or FtpImplicitTls or Ftp;

    public static int DefaultPort(string protocol) => protocol switch { FtpImplicitTls => 990, FtpExplicitTls or Ftp => 21, _ => 22 };

    /// <summary>What users read: "SFTP", "FTPS (explicit TLS)", "FTPS (implicit TLS)", "FTP (unencrypted)".</summary>
    public static LocalizedText Describe(string protocol) => protocol switch
    {
        FtpExplicitTls => StateMsg.FtpsExplicitTlsText,
        FtpImplicitTls => StateMsg.FtpsImplicitTlsText,
        Ftp => StateMsg.FtpUnencryptedText,
        _ => LocalizedText.Of(MessageArg.Code(ShortName(protocol))),
    };

    /// <summary>The protocol's name alone: "SFTP", "FTPS", "FTP".</summary>
    [FormatIdentifiers]
    public static string ShortName(string protocol) => protocol switch
    {
        FtpExplicitTls or FtpImplicitTls => "FTPS",
        Ftp => "FTP",
        _ => "SFTP",
    };
}

[Tokens]
public static class RemoteAuth
{
    public const string Password = "password";
    public const string Key = "key";
    public const string KeyboardInteractive = "keyboard-interactive";
    /// <summary>Keys held by an SSH agent (ssh-agent, the Windows OpenSSH agent service, Pageant, password managers).</summary>
    public const string Agent = "agent";
}
