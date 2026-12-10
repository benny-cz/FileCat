using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Network;
using FileCat.Core.Resources;
using static FileCat.Platform.Windows.Native.NativeMethods;

namespace FileCat.Platform.Windows;

public sealed record ShareTag(string Server, string Share, string? Remark, bool IsSpecial);

/// <summary>
/// The Network (D-54): the computers and file servers on the local network (servers already reached first, then
/// those that answer discovery); share listing for <c>\\server</c> roots (which cannot be enumerated as
/// directories), credential prompts through the Windows networking UI, and connect/disconnect network drive dialogs
/// (plan §8.2, NET-004).
/// </summary>
public sealed class NetworkShareProvider : ResourceProvider
{
    /// <summary>How long the Network listing waits for answers.</summary>
    public static readonly TimeSpan DiscoveryWait = TimeSpan.FromSeconds(3);

    public override string Scheme => Schemes.Network;

    /// <summary>Servers already reached (history, mapped drives): listed at once, before discovery answers.</summary>
    public Func<IEnumerable<string>>? KnownServers { get; set; }

    // The app uses live multicast discovery; UI tests supply a controlled probe so a
    // host network's availability cannot decide whether navigation itself works.
    internal Func<Action<NetworkHost>, TimeSpan, CancellationToken, Task> Discover { get; set; } =
        (found, wait, ct) => NetworkDiscovery.DiscoverAsync(found, wait, ct);

    public static Location Root { get; } = new(Schemes.Network, string.Empty);

    public override string GetDisplayPath(Location location) => location.Path.Length == 0 ? "Network" : location.Path;

    public override string GetDisplayName(Location location) => location.Path.Length == 0 ? "Network" : location.Path.TrimStart('\\');

    public override Location? GetParent(Location location) => location.Path.Length == 0 ? null : Root;

    public override string? GetNameInParent(Location location) => location.Path.Length == 0 ? null : location.Path.TrimStart('\\');

    public override string GetDeviceKey(Location location) => PathUtil.GetDeviceKey(location.Path);

    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;

    public override bool TryParse(string text, Location? current, out Location? location)
    {
        location = null;
        var t = text.Trim();
        if (t.Equals("Network", StringComparison.OrdinalIgnoreCase) || t.Equals("network:", StringComparison.OrdinalIgnoreCase))
        {
            location = Root;
            return true;
        }
        if (!PathUtil.IsUncServerRoot(t)) return false;
        location = new Location(Schemes.Network, t.TrimEnd('\\', '/'));
        return true;
    }

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        if (location.Path.Length == 0) return EnumerateNetworkAsync(sink, ct);
        var server = location.Path.TrimEnd('\\');
        foreach (var share in WindowsNetwork.EnumerateShares(server))
        {
            ct.ThrowIfCancellationRequested();
            var e = new EntryData(share.Share, EntryKind.Share) { Tag = share };
            if (share.IsSpecial) e.Flags |= EntryFlags.Hidden;
            sink.AddBatch([e]);
        }
        return Task.CompletedTask;
    }

    public override Location? GetChildLocation(Location parent, in EntryData entry) => entry.Kind switch
    {
        EntryKind.Share => Location.FileSystem(parent.Path.TrimEnd('\\') + "\\" + entry.Name),
        EntryKind.Server when entry.Tag is NetworkHostTag host => new Location(Schemes.Network, "\\\\" + host.Host.Server),
        _ => null,
    };

    /// <summary>Servers already reached, then every computer and file server that answers within moments.</summary>
    private async Task EnumerateNetworkAsync(IEnumerationSink sink, CancellationToken ct)
    {
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(NetworkHost host)
        {
            lock (listed)
            {
                if (!listed.Add(host.Server)) return;
                sink.AddBatch([new EntryData(host.Name, EntryKind.Server) { Tag = new NetworkHostTag(host) }]);
            }
        }
        foreach (string server in KnownServers?.Invoke() ?? [])
            if (NetworkDiscovery.IsHostName(server)) Add(new NetworkHost(server, server, null, "known"));
        try { await Discover(Add, DiscoveryWait, ct).ConfigureAwait(false); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is (SocketException or NetworkInformationException
                                   or HttpRequestException or IOException or ObjectDisposedException or UnauthorizedAccessException))
        {
            // Discovery is optional. A broken interface or probe must not hide servers
            // already reached through history or mapped drives.
            sink.ReportIssue("Network discovery could not finish. Previously reached servers remain available.");
        }
        if (listed.Count == 0)
            sink.ReportIssue("No computer or file server answered on this network. Type \\\\server in the path to open one by its name: some devices do not announce themselves.");
    }
}

/// <summary>A computer or file server in the Network listing.</summary>
public sealed record NetworkHostTag(NetworkHost Host) : IDisplayDetails
{
    public string KindText => Host.Source switch
    {
        "WS-Discovery" => "Computer",
        "Bonjour" => "File server",
        _ => "Server",
    };

    public string DetailsText => string.Join(" · ", new[]
    {
        Host.Detail,
        Host.Address?.ToString(),
        Host.Source == "known" ? "reached before" : "announced by " + Host.Source,
    }.Where(s => !string.IsNullOrEmpty(s)));
}

/// <summary>
/// Thrown when a server or a share requires credentials; the UI offers the Windows credential prompt for
/// <see cref="Server"/>.
/// </summary>
public sealed class NetworkAuthenticationRequiredException(string server, int error)
    : UnauthorizedAccessException($"{server} requires credentials ({new Win32Exception(error).Message}). Press Enter to sign in.")
{
    /// <summary>The server (<c>\\server</c>) or share (<c>\\server\share</c>) to sign in to.</summary>
    public string Server { get; } = server;
}

public static unsafe class WindowsNetwork
{
    /// <summary>
    /// Whether Windows' error says that a server refused the logon itself, not what the user may do: signing in as someone
    /// else is the remedy (Windows' prompt). The current account's password, for one, is not the share's
    /// (ERROR_LOGON_FAILURE), or the account may not log on there (a blank password, its hours, disabled, locked out,
    /// expired).
    /// </summary>
    internal static bool RefusedLogon(int error) => error is
        86 // ERROR_INVALID_PASSWORD
        or ERROR_LOGON_FAILURE // 1326
        or 1327 // ERROR_ACCOUNT_RESTRICTION
        or 1328 // ERROR_INVALID_LOGON_HOURS
        or 1329 // ERROR_INVALID_WORKSTATION
        or 1330 // ERROR_PASSWORD_EXPIRED
        or 1331 // ERROR_ACCOUNT_DISABLED
        or 1385 // ERROR_LOGON_TYPE_NOT_GRANTED
        or 1793 // ERROR_ACCOUNT_EXPIRED
        or 1907 // ERROR_PASSWORD_MUST_CHANGE
        or 1909; // ERROR_ACCOUNT_LOCKED_OUT

    public static IReadOnlyList<ShareTag> EnumerateShares(string server)
    {
        var result = new List<ShareTag>();
        int resume = 0;
        int rc;
        do
        {
            rc = NetShareEnum(server, 1, out var buffer, MAX_PREFERRED_LENGTH, out int read, out _, ref resume);
            try
            {
                if (rc is not (NERR_Success or ERROR_MORE_DATA))
                {
                    if (rc == ERROR_ACCESS_DENIED || RefusedLogon(rc)) throw new NetworkAuthenticationRequiredException(server, rc);
                    if (rc == ERROR_BAD_NETPATH) throw new DirectoryNotFoundException($"The server {server} was not found or is not reachable.");
                    throw new IOException(new Win32Exception(rc).Message);
                }
                var size = Marshal.SizeOf<SHARE_INFO_1>();
                for (int i = 0; i < read; i++)
                {
                    var si = Marshal.PtrToStructure<SHARE_INFO_1>(buffer + i * size);
                    uint baseType = si.shi1_type & 0xFF;
                    if (baseType != STYPE_DISKTREE) continue;
                    var name = Marshal.PtrToStringUni(si.shi1_netname) ?? string.Empty;
                    var remark = Marshal.PtrToStringUni(si.shi1_remark);
                    result.Add(new ShareTag(server, name, string.IsNullOrEmpty(remark) ? null : remark, (si.shi1_type & STYPE_SPECIAL) != 0 || name.EndsWith('$')));
                }
            }
            finally
            {
                if (buffer != 0) NetApiBufferFree(buffer);
            }
        } while (rc == ERROR_MORE_DATA);
        return result;
    }

    /// <summary>Shows the Windows credential prompt for a server or share. Returns an error or null on success.</summary>
    public static string? ConnectInteractive(string remoteName, nint ownerWindow)
    {
        var remote = Marshal.StringToHGlobalUni(PathUtil.IsUncServerRoot(remoteName) ? remoteName.TrimEnd('\\') + "\\IPC$" : remoteName);
        try
        {
            var res = new NETRESOURCEW { dwType = RESOURCETYPE_DISK, lpRemoteName = remote };
            int rc = WNetAddConnection3(ownerWindow, ref res, 0, 0, CONNECT_INTERACTIVE | CONNECT_PROMPT | CONNECT_TEMPORARY);
            if (rc == 0) return null;
            if (rc == ERROR_CANCELLED) return "Sign-in was canceled.";
            if (res.dwType == RESOURCETYPE_DISK && PathUtil.IsUncServerRoot(remoteName))
            {
                // IPC$ may be disabled: retry against the server name itself.
                var plain = Marshal.StringToHGlobalUni(remoteName.TrimEnd('\\'));
                try
                {
                    var res2 = new NETRESOURCEW { dwType = RESOURCETYPE_DISK, lpRemoteName = plain };
                    int rc2 = WNetAddConnection3(ownerWindow, ref res2, 0, 0, CONNECT_INTERACTIVE | CONNECT_PROMPT | CONNECT_TEMPORARY);
                    if (rc2 == 0) return null;
                }
                finally
                {
                    Marshal.FreeHGlobal(plain);
                }
            }
            return new Win32Exception(rc).Message;
        }
        finally
        {
            Marshal.FreeHGlobal(remote);
        }
    }

    public static string? ShowConnectDriveDialog(nint owner)
    {
        int rc = WNetConnectionDialog(owner, RESOURCETYPE_DISK);
        return rc is 0 or -1 ? null : new Win32Exception(rc).Message;
    }

    public static string? ShowDisconnectDriveDialog(nint owner)
    {
        int rc = WNetDisconnectDialog(owner, RESOURCETYPE_DISK);
        return rc is 0 or -1 ? null : new Win32Exception(rc).Message;
    }

    /// <summary>UNC name behind a mapped drive letter ("Z:"), or null.</summary>
    public static string? GetRemoteName(string drive)
    {
        var buf = stackalloc char[520];
        int len = 520;
        return WNetGetConnection(drive, buf, ref len) == 0 ? new string(buf) : null;
    }
}
