using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Messages;

namespace FileCat.Remote.Sftp;

public enum HostKeyStatus
{
    /// <summary>The key matches a remembered or OpenSSH known_hosts entry.</summary>
    Trusted,
    /// <summary>No key of this type is known for the server: first contact, or a new key type.</summary>
    Unknown,
    /// <summary>A different key of the same type is known: possibly an attack. Never accepted automatically.</summary>
    Changed,
    /// <summary>The key is marked @revoked in known_hosts.</summary>
    Revoked,
    /// <summary>A configured trust file could not be inspected; no key may be silently trusted.</summary>
    Unavailable,
}

/// <param name="Fingerprint">"SHA256:…" as OpenSSH prints it.</param>
/// <param name="KnownFingerprint">For <see cref="HostKeyStatus.Changed"/>: the fingerprint that was expected.</param>
/// <param name="Source">Where the matching or conflicting entry came from.</param>
/// <param name="OtherTypesKnown">For <see cref="HostKeyStatus.Unknown"/>: keys of other types are known for the server.</param>
/// <param name="Problem">For <see cref="HostKeyStatus.Unavailable"/>: why, as sentences for the user.</param>
public sealed record HostKeyCheck(HostKeyStatus Status, string Host, int Port, string KeyType, string Fingerprint, string? KnownFingerprint,
    string? Source, bool OtherTypesKnown = false, LocalizedText? Problem = null);

/// <summary>
/// Host-key trust (plan §14.1): FileCat's own known_hosts file (read and written), seeded read-only by the user's
/// OpenSSH known_hosts (plain and hashed hosts, [host]:port, wildcards, negation, @revoked). A changed key is a
/// security decision the user makes explicitly; FileCat never edits OpenSSH's files.
/// </summary>
public sealed class HostKeyTrust
{
    /// <summary>FileCat's own file, which <see cref="Remember"/> rewrites whole.</summary>
    private const int MaxKnownHostsBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Checking reads each file a line at a time and keeps only the server's entries, so a long known_hosts (an
    /// organisation's) is read, not refused for every server (review finding R-M14); a runaway one still is.
    /// </summary>
    private const long MaxCheckedBytes = 64L << 20;
    private const int MaxLineChars = 64 << 10, MaxEntriesPerServer = 1024;
    private readonly string _ownFile;
    private readonly IReadOnlyList<string> _seedFiles;
    private readonly AccountMutationCoordinator? _mutationCoordinator;
    private readonly object _lock = new();

    public HostKeyTrust(string ownFile, IReadOnlyList<string>? seedFiles = null,
        AccountMutationCoordinator? mutationCoordinator = null)
    {
        _ownFile = ownFile;
        _seedFiles = seedFiles ?? DefaultSeedFiles();
        _mutationCoordinator = mutationCoordinator;
    }

    public static IReadOnlyList<string> DefaultSeedFiles()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return [Path.Combine(home, ".ssh", "known_hosts"), Path.Combine(home, ".ssh", "known_hosts2")];
    }

    /// <summary>The key type from the key blob ("ssh-ed25519", "ssh-rsa"…), the name known_hosts uses.</summary>
    [return: Technical]
    public static string KeyTypeOf(byte[] keyBlob)
    {
        if (keyBlob.Length < 4) return "unknown";
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(keyBlob);
        return length > 0 && length <= keyBlob.Length - 4 ? Encoding.ASCII.GetString(keyBlob, 4, length) : "unknown";
    }

    [return: Technical]
    public static string Fingerprint(byte[] keyBlob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(keyBlob)).TrimEnd('=');

    public HostKeyCheck Check(string host, int port, byte[] keyBlob)
    {
        string type = KeyTypeOf(keyBlob);
        string fingerprint = Fingerprint(keyBlob);
        // The known hosts are the ordinary account's (FileCat's own and OpenSSH's in HOME): an administrator window, or root
        // (I655), trusts none of them.
        if (ProcessAuthority.IsElevatedOrRoot)
            return new HostKeyCheck(HostKeyStatus.Unavailable, host, port, type, fingerprint, null, _ownFile,
                Problem: SftpMsg.HostKeyTrustNotReadWhileElevatedText(ProcessAuthority.Account));
        var sources = new List<(string File, List<KnownHostEntry> Matching)>();
        foreach (var file in new[] { _ownFile }.Concat(_seedFiles))
        {
            // A file that cannot be read whole might hold this key's revocation: no key is trusted past it.
            if (!TryReadEntries(file, host, port, out var matching, out LocalizedText? problem))
                return new HostKeyCheck(HostKeyStatus.Unavailable, host, port, type, fingerprint, null, file, Problem: problem);
            sources.Add((file, matching));
        }
        // An exact revocation in any configured file vetoes earlier positive pins.
        foreach (var (file, lines) in sources)
            if (lines.Any(e => e.Revoked && e.Key.AsSpan().SequenceEqual(keyBlob)))
                return new HostKeyCheck(HostKeyStatus.Revoked, host, port, type, fingerprint, null, file);

        // Without a revocation, FileCat's own decisions still take precedence over OpenSSH seeds.
        foreach (var (file, lines) in sources)
        {
            var sameType = lines.Where(e => !e.Revoked && e.KeyType == type).ToList();
            if (sameType.Any(e => e.Key.AsSpan().SequenceEqual(keyBlob)))
                return new HostKeyCheck(HostKeyStatus.Trusted, host, port, type, fingerprint, null, file);
            if (sameType.Count > 0)
                return new HostKeyCheck(HostKeyStatus.Changed, host, port, type, fingerprint, Fingerprint(sameType[0].Key), file);
        }
        bool others = sources.Any(source => source.Matching.Any(e => !e.Revoked));
        return new HostKeyCheck(HostKeyStatus.Unknown, host, port, type, fingerprint, null, null, others);
    }

    /// <summary>Remembers the key in FileCat's own file, replacing any earlier key of the same type for the server.</summary>
    public void Remember(string host, int port, byte[] keyBlob)
        => RememberCore(host, port, keyBlob, approved: null);

    /// <summary>Persist only the exact trust question the person approved; a changed question needs new consent.</summary>
    public void Remember(HostKeyCheck approved, byte[] keyBlob)
    {
        ArgumentNullException.ThrowIfNull(approved);
        if (approved.Status is not (HostKeyStatus.Unknown or HostKeyStatus.Changed) ||
            approved.KeyType != KeyTypeOf(keyBlob) || approved.Fingerprint != Fingerprint(keyBlob))
            throw Fault.New<IOException>(SftpMsg.HostKeyQuestionDiffersText);
        RememberCore(approved.Host, approved.Port, keyBlob, approved);
    }

    private void RememberCore(string host, int port, byte[] keyBlob, HostKeyCheck? approved)
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw Fault.New<IOException>(SftpMsg.HostKeyTrustNotUsedWhileElevatedText(ProcessAuthority.Account));
        string type = KeyTypeOf(keyBlob);
        string pattern = port == 22 ? host : $"[{host}]:{port}";
        lock (_lock)
        {
            using var owner = _mutationCoordinator?.TryAcquire();
            if (_mutationCoordinator is not null && owner is null)
                throw Fault.New<IOException>(SftpMsg.HostKeyTrustOwnedByAnotherSessionText);
            owner?.Verify();
            SharedTrustWriter.WithClaim(_ownFile, verify =>
            {
                if (approved is not null)
                {
                    HostKeyCheck current = Check(host, port, keyBlob);
                    if (current.Status == HostKeyStatus.Trusted) return;
                    if (current != approved)
                        throw Fault.New<IOException>(SftpMsg.HostKeyTrustChangedInAnotherSessionText);
                }
                var keep = new List<string>();
                if (File.Exists(_ownFile))
                {
                    var lines = BoundedTrustText.ReadLines(_ownFile, MaxKnownHostsBytes);
                    if (lines is null)
                    {
                        if (approved is not null)
                            throw Fault.New<IOException>(SftpMsg.KnownHostsExceedsInputBudgetText);
                        AppLog.Warn("FileCat's known-hosts file exceeds its input budget; existing trust entries were left untouched.");
                        return;
                    }
                    foreach (var line in lines)
                    {
                        var entry = KnownHostEntry.Parse(line);
                        if (entry is not null && !entry.Revoked && entry.KeyType == type && entry.Matches(host, port)) continue;
                        keep.Add(line);
                    }
                }
                keep.Add($"{pattern} {type} {Convert.ToBase64String(keyBlob)}");
                SharedTrustWriter.ReplaceLines(_ownFile, keep, MaxKnownHostsBytes, () =>
                {
                    owner?.Verify();
                    verify();
                });
            });
            owner?.Verify();
        }
    }

    /// <summary>The server's entries in one trust file; false, with why as a sentence, when the file cannot be read to its end.</summary>
    private static bool TryReadEntries(string file, string host, int port, out List<KnownHostEntry> matching, out LocalizedText? problem)
    {
        var found = new List<KnownHostEntry>();
        matching = found;
        problem = null;
        try
        {
            var past = BoundedTrustText.ForEachLine(file, MaxCheckedBytes, MaxLineChars, line =>
            {
                if (KnownHostEntry.Parse(line) is not { } entry || !entry.Matches(host, port)) return;
                if (found.Count == MaxEntriesPerServer)
                    throw Fault.New<InvalidDataException>(SftpMsg.KnownHostsTooManyEntriesText(PathValue.Local(file), MaxEntriesPerServer));
                found.Add(entry);
            });
            if (past is null) return true;
            problem = past == TrustFileBound.Size
                ? SftpMsg.KnownHostsFileTooLargeText(PathValue.Local(file), MaxCheckedBytes)
                : SftpMsg.KnownHostsLineTooLongText(PathValue.Local(file), MaxLineChars);
            AppLog.Warn($"Trust file {AppLog.P(file)} {(past == TrustFileBound.Size
                ? $"is larger than {MaxCheckedBytes >> 20} MiB"
                : $"has a line longer than {MaxLineChars >> 10} KiB")}; host-key trust was not granted.");
        }
        catch (InvalidDataException ex)
        {
            problem = ErrorText.ForPeople(ex);
            AppLog.Warn($"Trust file {AppLog.P(file)} has more than {MaxEntriesPerServer} entries for this server; host-key trust was not granted.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = SftpMsg.KnownHostsNotReadText(PathValue.Local(file), ErrorText.ForPeople(ex));
            AppLog.Warn($"Trust file {AppLog.P(file)} could not be read ({Fault.English(ex).TrimEnd('.')}); host-key trust was not granted.");
        }
        return false;
    }
}

/// <summary>One known_hosts line.</summary>
internal sealed class KnownHostEntry
{
    private KnownHostEntry(string[] patterns, string keyType, byte[] key, bool revoked)
    {
        Patterns = patterns;
        KeyType = keyType;
        Key = key;
        Revoked = revoked;
    }

    public string[] Patterns { get; }
    public string KeyType { get; }
    public byte[] Key { get; }
    public bool Revoked { get; }

    public static KnownHostEntry? Parse(string line)
    {
        var text = line.Trim();
        if (text.Length == 0 || text.StartsWith('#')) return null;
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool revoked = false;
        int at = 0;
        if (parts[0].StartsWith('@'))
        {
            // Certificate authorities vouch for other keys; FileCat does not use host certificates.
            if (parts[0] != "@revoked") return null;
            revoked = true;
            at = 1;
        }
        if (parts.Length < at + 3) return null;
        try
        {
            return new KnownHostEntry(parts[at].Split(','), parts[at + 1], Convert.FromBase64String(parts[at + 2]), revoked);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public bool Matches(string host, int port)
    {
        string name = port == 22 ? host : $"[{host}]:{port}";
        bool matched = false;
        foreach (var raw in Patterns)
        {
            bool negated = raw.StartsWith('!');
            string pattern = negated ? raw[1..] : raw;
            bool hit = pattern.StartsWith("|1|", StringComparison.Ordinal) ? HashedMatch(pattern, name) : WildcardMatch(pattern, name);
            if (hit && negated) return false;
            matched |= hit;
        }
        return matched;
    }

    private static bool HashedMatch(string pattern, string name)
    {
        var fields = pattern.Split('|');
        if (fields.Length != 4) return false;
        try
        {
            var salt = Convert.FromBase64String(fields[2]);
            var expected = Convert.FromBase64String(fields[3]);
            return CryptographicOperations.FixedTimeEquals(HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(name)), expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>OpenSSH patterns: '*' any run, '?' one character; host names compare case-insensitively.</summary>
    private static bool WildcardMatch(string pattern, string text)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?')) return string.Equals(pattern, text, StringComparison.OrdinalIgnoreCase);
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
