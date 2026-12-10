using System.Security.Cryptography;

namespace FileCat.Core.Archives.Cab;

internal static class CabAuthenticodeDigest
{
    internal const int MaxBytes = 128 * 1024 * 1024; // C-SIG-DIGEST-MAX

    internal static string? NotComparedReason(CabHeader header, HashAlgorithmName? algorithm)
    {
        if (header.ICabinet != 0 || (header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) != 0)
            return "the cabinet is part of a set";
        var reserve = header.HeaderReserve.Span;
        if ((header.Flags & CabFormat.HasReserve) == 0 || header.CbCFHeader != 20 || reserve.Length != 20 ||
            header.CbCFFolder != 0 || header.CbCFData != 0 ||
            !reserve[..4].SequenceEqual("\0\0\u0010\0"u8) || reserve[12..].ContainsAnyExcept((byte)0))
            return "the header reserves other space as well";
        if (algorithm != HashAlgorithmName.SHA1 && algorithm != HashAlgorithmName.SHA256 &&
            algorithm != HashAlgorithmName.SHA384 && algorithm != HashAlgorithmName.SHA512)
            return "the signature uses a hash FileCat does not compute";
        return header.CbCabinet > MaxBytes ? "the cabinet is larger than 128 MiB" : null;
    }

    internal static byte[] Compute(ICabSource source, CabHeader header, HashAlgorithmName algorithm, CancellationToken ct)
    {
        if (NotComparedReason(header, algorithm) is { } reason) throw new ArgumentException(reason, nameof(header));
        if (header.HeaderEnd != 60 || header.CbCabinet < header.HeaderEnd || header.CbCabinet > source.Length)
            throw new ArgumentException("The cabinet's digest range is outside the file.", nameof(header));
        ct.ThrowIfCancellationRequested();
        using var digest = IncrementalHash.CreateHash(algorithm);
        Span<byte> prefix = stackalloc byte[42];
        source.ReadExactly(0, prefix);
        digest.AppendData(prefix[..4]);
        digest.AppendData(prefix[8..36]);
        digest.AppendData(prefix[40..42]);
        byte[] buffer = new byte[64 * 1024];
        for (long offset = header.HeaderEnd; offset < header.CbCabinet;)
        {
            ct.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, header.CbCabinet - offset);
            source.ReadExactly(offset, buffer.AsSpan(0, count));
            digest.AppendData(buffer, 0, count);
            offset += count;
        }
        ct.ThrowIfCancellationRequested();
        return digest.GetHashAndReset();
    }
}
