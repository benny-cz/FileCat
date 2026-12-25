// Frozen copy of src/FileCat.Core/Verification/VerificationService.cs at 52f172d05. Do not edit.
// l10n-file: technical (frozen baseline copy)
using System.Text;

namespace FileCat.Tests.Baseline;

/// <summary>The key under which FileCat 1.2.0 keeps a file's result: <c>VerificationCache.KeyOf</c> and nothing else.</summary>
internal static class VerificationCache
{
    public static string KeyOf(string path, long size, long modified, IEnumerable<(string Name, long Size, long Modified)> sources) =>
        KeyOf(path, size, modified, sources.Select(s => (s.Name, s.Size, s.Modified, "")));

    public static string KeyOf(string path, long size, long modified, IEnumerable<(string Name, long Size, long Modified, string Fingerprint)> sources)
    {
        // Names on Unix may contain the separators used by earlier cache keys. Length-prefix every untrusted
        // string so a single sidecar cannot masquerade as two different sidecars with the same metadata.
        var key = new StringBuilder("6|");
        static void Name(StringBuilder key, string value) => key.Append(value.Length).Append(':').Append(value);
        Name(key, path);
        key.Append('|').Append(size).Append('|').Append(modified);
        foreach (var source in sources.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            key.Append('|');
            Name(key, source.Name);
            key.Append(':').Append(source.Size).Append(':').Append(source.Modified).Append(':');
            Name(key, source.Fingerprint);
        }
        return key.ToString();
    }
}
