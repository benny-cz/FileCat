using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Messages;

namespace FileCat.Remote.Ftp;

public enum CertificateStatus
{
    /// <summary>The OS validates it for this host: accepted like a browser would.</summary>
    Valid,
    /// <summary>Not valid for the OS, but the user pinned exactly this certificate for this server.</summary>
    Pinned,
    /// <summary>Not valid for the OS and never seen: the user decides, Cancel by default.</summary>
    Unknown,
    /// <summary>Not valid for the OS and different from the one the user pinned: possibly an impostor.</summary>
    Changed,
}

public sealed record CertificateCheck(string Host, int Port, CertificateInfo Certificate, CertificateStatus Status, string? PinnedSha256);

/// <summary>
/// FTPS certificates the user chose to trust although the OS does not (self-signed NAS and home servers), pinned by
/// SHA-256 per host and port in a small text file beside FileCat's state. A certificate the OS validates needs no pin.
/// </summary>
public sealed class CertificateTrust(string path, AccountMutationCoordinator? mutationCoordinator = null)
{
    private const int MaxPinsBytes = 1024 * 1024;
    private readonly object _lock = new();

    public CertificateCheck Check(string host, int port, CertificateInfo certificate)
    {
        if (certificate.Problems.Count == 0) return new CertificateCheck(host, port, certificate, CertificateStatus.Valid, null);
        // The pins are the ordinary account's: an administrator window, or root (I655), trusts none of them.
        if (ProcessAuthority.IsElevatedOrRoot)
            return new CertificateCheck(host, port, certificate, CertificateStatus.Unknown, null);
        var pinned = Pins().Entries.Where(p => p.Key == Key(host, port)).Select(p => p.Sha256).ToList();
        if (pinned.Contains(certificate.Sha256, StringComparer.OrdinalIgnoreCase)) return new CertificateCheck(host, port, certificate, CertificateStatus.Pinned, certificate.Sha256);
        return new CertificateCheck(host, port, certificate, pinned.Count > 0 ? CertificateStatus.Changed : CertificateStatus.Unknown, pinned.FirstOrDefault());
    }

    /// <summary>Pins the certificate for the server, replacing any earlier pin.</summary>
    public void Remember(string host, int port, string sha256)
        => RememberCore(host, port, sha256, approved: null);

    /// <summary>Persist only the certificate pin the person approved; a changed pin needs new consent.</summary>
    public void Remember(CertificateCheck approved)
    {
        ArgumentNullException.ThrowIfNull(approved);
        if (approved.Status is not (CertificateStatus.Unknown or CertificateStatus.Changed))
            throw Fault.New<IOException>(FtpMsg.CertificateQuestionNotPersistedText);
        RememberCore(approved.Host, approved.Port, approved.Certificate.Sha256, approved);
    }

    private void RememberCore(string host, int port, string sha256, CertificateCheck? approved)
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw Fault.New<IOException>(FtpMsg.CertificateTrustNotSavedWhileElevatedText(ProcessAuthority.Account));
        lock (_lock)
        {
            try
            {
                using var owner = mutationCoordinator?.TryAcquire();
                if (mutationCoordinator is not null && owner is null)
                    throw Fault.New<IOException>(FtpMsg.CertificateTrustOwnedByAnotherSessionText);
                owner?.Verify();
                SharedTrustWriter.WithClaim(path, verify =>
                {
                    if (approved is not null)
                    {
                        CertificateCheck current = Check(host, port, approved.Certificate);
                        if (current.Status == CertificateStatus.Pinned) return;
                        if (current.Status != approved.Status || current.PinnedSha256 != approved.PinnedSha256)
                            throw Fault.New<IOException>(FtpMsg.CertificateTrustChangedInAnotherSessionText);
                    }
                    var existing = Pins();
                    if (!existing.Readable)
                    {
                        if (approved is not null) throw Fault.New<IOException>(FtpMsg.CertificatePinsNotReadText);
                        return;
                    }
                    // l10n: stored-form (the first line of the file with the pins)
                    var lines = existing.Entries.Where(p => p.Key != Key(host, port)).Select(p => $"{p.Key} {p.Sha256}")
                        .Prepend("# FTPS certificates trusted in FileCat: host:port SHA-256")
                        .Append($"{Key(host, port)} {sha256}");
                    SharedTrustWriter.ReplaceLines(path, lines, MaxPinsBytes, () =>
                    {
                        owner?.Verify();
                        verify();
                    });
                });
                owner?.Verify();
            }
            catch (Exception ex) when (approved is null && (ex is IOException or UnauthorizedAccessException))
            {
                AppLog.Warn("Could not save a trusted certificate", ex);
            }
        }
    }

    private static string Key(string host, int port) => $"{host.ToLowerInvariant()}:{port}";

    private (bool Readable, List<(string Key, string Sha256)> Entries) Pins()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(path)) return (true, []);
                var lines = BoundedTrustText.ReadLines(path, MaxPinsBytes);
                if (lines is null)
                {
                    AppLog.Warn("Trusted certificate file exceeds its input budget; existing pins were left untouched.");
                    return (false, []);
                }
                return (true, lines
                    .Where(l => l.Length > 0 && !l.StartsWith('#'))
                    .Select(l => l.Split(' ', 2, StringSplitOptions.TrimEntries))
                    .Where(p => p.Length == 2 && p[1].Length == 64)
                    .Select(p => (p[0].ToLowerInvariant(), p[1]))
                    .ToList());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Could not read trusted certificates", ex);
                return (false, []);
            }
        }
    }
}
