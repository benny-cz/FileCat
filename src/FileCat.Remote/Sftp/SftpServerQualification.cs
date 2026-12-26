using FileCat.Core.Localization;
using FileCat.Remote.Messages;

namespace FileCat.Remote.Sftp;

internal static class SftpServerQualification
{
    [Technical] private const string OpenSsh = "SSH-2.0-OpenSSH_";
    [Technical] internal const string LSetStat = "lsetstat@openssh.com";
    internal static LocalizedText EditorRefusal => SftpMsg.ServerAwaitsQualificationText;

    /// <summary>
    /// OpenSSH's own SFTP server answers LSTAT with the lstat that also describes each name of a listing (sftp-server.c,
    /// process_do_stat and process_readdir; the same in Microsoft's port). Others may differ: a server built on Go's pkg/sftp
    /// can answer LSTAT as STAT, through links. The banner names only sshd, and another program may serve SFTP behind it, so
    /// fsync@openssh.com, which OpenSSH's has offered since 6.5, has to speak for that one.
    /// </summary>
    internal static bool LooksUpAsListed(string? banner, IReadOnlyDictionary<string, string> extensions) =>
        banner?.StartsWith(OpenSsh, StringComparison.Ordinal) == true && extensions.GetValueOrDefault("fsync@openssh.com") == "1";

    internal static bool SupportsUnchangedUid(string? banner) => banner == "SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.20";

    // OpenSSH portable V_9_6_P1, sftp-server.c: process_init. The SSH banner describes sshd;
    // the complete versioned extension set also corroborates the SFTP subsystem.
    internal static IReadOnlyDictionary<string, string> PortableOpenSsh96 { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["posix-rename@openssh.com"] = "1",
            ["statvfs@openssh.com"] = "2",
            ["fstatvfs@openssh.com"] = "2",
            ["hardlink@openssh.com"] = "1",
            ["fsync@openssh.com"] = "1",
            [LSetStat] = "1",
            ["limits@openssh.com"] = "1",
            ["expand-path@openssh.com"] = "1",
            ["copy-data"] = "1",
            ["home-directory"] = "1",
            ["users-groups-by-id@openssh.com"] = "1"
        });

    internal static LocalizedText? Refusal(string? banner, IReadOnlyDictionary<string, string> extensions)
    {
        if (banner?.Contains("_for_Windows", StringComparison.OrdinalIgnoreCase) == true)
            return SftpMsg.WindowsServerInspectionOnlyText;
        if (extensions.GetValueOrDefault(LSetStat) != "1")
            return SftpMsg.NoFollowExtensionMissingText;
        if (banner is null || !banner.StartsWith(OpenSsh, StringComparison.Ordinal))
            return SftpMsg.NoIdentifiedOpenSshReleaseText;
        int comment = banner.IndexOf(' ');
        string release = comment < 0 ? banner[OpenSsh.Length..] : banner[OpenSsh.Length..comment];
        var expected = release switch
        {
            "9.6p1" => PortableOpenSsh96,
            _ => null
        };
        if (expected is null)
            return SftpMsg.ReleaseAwaitsQualificationText;
        return extensions.Count == expected.Count && expected.All(pair => extensions.GetValueOrDefault(pair.Key) == pair.Value)
            ? null : SftpMsg.SubsystemDiffersFromReleaseText;
    }
}
