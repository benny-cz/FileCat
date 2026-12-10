using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Ftp;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

/// <summary>Session-only remote profiles, memory-only credentials and the desktop's protocol providers.</summary>
internal sealed class TerminalRemoteHost : IDisposable
{
    private readonly ConcurrentDictionary<string, RemoteProfile> _profiles = new(StringComparer.Ordinal);

    internal TerminalRemoteHost(ITerminalSessionPaths paths, OwnerDispatcher owner, Func<bool> canAsk,
        Action<TerminalRemoteQuestion> show, Action<string> inform, ISftpConnector? connector = null,
        Action? questionSettled = null)
    {
        Interaction = new TerminalRemoteInteraction(owner, canAsk, show, inform, questionSettled);
        string state = Path.GetDirectoryName(paths.Journals) ?? throw new IOException("No remote trust state directory exists.");
        Connections = new SftpConnections(id => _profiles.GetValueOrDefault(id),
            connector ?? new ProtocolConnector(new SshNetConnector(), new FluentFtpConnector()),
            new HostKeyTrust(Path.Join(state, "known_hosts"), mutationCoordinator: paths.MutationOwner),
            new SessionSecretStore(), Interaction,
            new CertificateTrust(Path.Join(state, "trusted_certificates"), paths.MutationOwner));
        // The terminal has only typed, session-only connections. Passing them as saved profiles
        // would make a later address with no user silently borrow another user's connection.
        Provider = new SftpProvider(Connections, () => [], profile =>
        {
            // Typed connections have no saved profile, but retained edits must find the same
            // connection after a restart. Bind the ID to the complete endpoint identity;
            // credentials and trust decisions remain separate from this public identifier.
            profile.Id = StableProfileId(profile);
            if (_profiles.TryGetValue(profile.Id, out var existing)) return existing;
            if (_profiles.Count >= 128)
                throw new IOException("This terminal session has 128 remote connections. Restart it before adding another server.");
            _profiles[profile.Id] = profile;
            return profile;
        });
        SftpJobs.Register();
    }

    internal TerminalRemoteInteraction Interaction { get; }
    internal SftpConnections Connections { get; }
    internal SftpProvider Provider { get; }

    internal static string StableProfileId(RemoteProfile profile)
    {
        string identity = JsonSerializer.Serialize(new[]
        {
            profile.Protocol, profile.Host.ToLowerInvariant(), profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), profile.User,
        });
        return "terminal-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal bool Owns(Location location) => location.Scheme == Schemes.Sftp &&
        location.Session is { } id && _profiles.ContainsKey(id);

    /// <summary>
    /// A typed sftp+agent:// address chooses keys already held by SSH_AUTH_SOCK. The provider still sees a
    /// standard SFTP location, so stored references and transfers retain the same endpoint identity.
    /// </summary>
    internal bool TryParse(string address, Location? current, out Location? location)
    {
        const string agentPrefix = "sftp+agent://";
        string candidate = address.Trim();
        bool agent = candidate.StartsWith(agentPrefix, StringComparison.OrdinalIgnoreCase);
        string normalized = agent ? "sftp://" + candidate[agentPrefix.Length..] : candidate;
        if (!Provider.TryParse(normalized, current, out location) || location is null) return false;
        if (location.Scheme != Schemes.Sftp || location.Session is not { } id ||
            !_profiles.TryGetValue(id, out var profile)) return true;
        string selected = agent ? RemoteAuth.Agent : RemoteAuth.Password;
        if (profile.Auth == selected) return true;
        // A newly selected sign-in route cannot borrow an idle connection or the previous password.
        Connections.Disconnect(id);
        Connections.ForgetSecret(profile);
        profile.Auth = selected;
        return true;
    }

    public void Dispose()
    {
        Interaction.Dispose();
        Connections.Dispose();
        _profiles.Clear();
    }
}
