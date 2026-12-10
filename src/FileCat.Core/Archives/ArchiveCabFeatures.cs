using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Archives;

/// <summary>Canonical CAB header and per-folder facts bound into the manifest digest.</summary>
public static class ArchiveCabFeatures
{
    private static readonly byte[] EmptyReserveDigest = SHA256.HashData([]);

    public static byte[] Encode(bool carriesSignature, ushort flags, ushort setId, ushort iCabinet, ushort cbCFHeader,
        byte cbCFFolder, byte cbCFData, ReadOnlySpan<byte> headerReserve,
        IReadOnlyList<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)> folders)
    {
        if (headerReserve.Length != cbCFHeader) throw ArchiveManifestMember.Invalid();
        if (carriesSignature && (headerReserve.Length != 20 || headerReserve[12..20].IndexOfAnyExcept((byte)0) >= 0))
            throw ArchiveManifestMember.Invalid();
        return EncodeWithReserveDigest(carriesSignature, flags, setId, iCabinet, cbCFHeader, cbCFFolder, cbCFData,
            SHA256.HashData(headerReserve), folders);
    }

    internal static byte[] EncodeWithReserveDigest(bool carriesSignature, ushort flags, ushort setId, ushort iCabinet,
        ushort cbCFHeader, byte cbCFFolder, byte cbCFData, ReadOnlySpan<byte> headerReserveSha256,
        IReadOnlyList<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (headerReserveSha256.Length != 32 || folders.Count > CabFormat.MaxWritableFolders)
            throw ArchiveManifestMember.Invalid();
        byte[] value = new byte[46 + 10 * folders.Count];
        value[0] = 1;
        value[1] = carriesSignature ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(4), setId);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(6), iCabinet);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(8), cbCFHeader);
        value[10] = cbCFFolder;
        value[11] = cbCFData;
        headerReserveSha256.CopyTo(value.AsSpan(12));
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(44), (ushort)folders.Count);
        for (int i = 0; i < folders.Count; i++)
        {
            var folder = folders[i];
            Span<byte> entry = value.AsSpan(46 + 10 * i, 10);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, folder.TypeCompress);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], folder.CCFData);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], folder.Size);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], folder.Files);
        }
        Validate(value);
        return value;
    }

    public static void Validate(ReadOnlySpan<byte> features, int? memberCount = null)
    {
        if (features.Length < 46 || features[0] != 1 || (features[1] & ~1) != 0)
            throw ArchiveManifestMember.Invalid();
        int folders = BinaryPrimitives.ReadUInt16LittleEndian(features[44..]);
        if (folders > CabFormat.MaxWritableFolders || features.Length != 46 + 10 * folders ||
            memberCount is < 0 or > CabFormat.MaxFiles)
            throw ArchiveManifestMember.Invalid();
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(features[2..]);
        ushort cbCFHeader = BinaryPrimitives.ReadUInt16LittleEndian(features[8..]);
        byte cbCFFolder = features[10], cbCFData = features[11];
        if (flags is not (0 or CabFormat.HasReserve) ||
            flags == 0 && (cbCFHeader != 0 || cbCFFolder != 0 || cbCFData != 0) ||
            cbCFHeader > CabFormat.MaxHeaderReserve ||
            features[1] == 1 && (flags != CabFormat.HasReserve || cbCFHeader != 20 || cbCFFolder != 0 || cbCFData != 0) ||
            cbCFHeader == 0 && !features.Slice(12, 32).SequenceEqual(EmptyReserveDigest))
            throw ArchiveManifestMember.Invalid();
        int files = 0;
        for (int i = 0; i < folders; i++)
        {
            ReadOnlySpan<byte> folder = features.Slice(46 + 10 * i, 10);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(folder);
            int blocks = BinaryPrimitives.ReadUInt16LittleEndian(folder[2..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(folder[4..]);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(folder[8..]);
            files = checked(files + count);
            if (files > CabFormat.MaxFiles || size > CabFormat.MaxFolderBytes ||
                blocks != (size + CabFormat.FrameBytes - 1L) / CabFormat.FrameBytes ||
                size != 0 && count == 0 ||
                CabFormat.Method(method) is > 3 or 2 ||
                CabFormat.ReservedCompressionBits(method) != 0 ||
                CabFormat.Method(method) == 3 && CabFormat.Window(method) is < 15 or > 21)
                throw ArchiveManifestMember.Invalid();
        }
        if (memberCount is { } expected && files != expected) throw ArchiveManifestMember.Invalid();
    }

    public static bool CarriesSignature(ReadOnlySpan<byte> features)
    {
        Validate(features);
        return features[1] == 1;
    }

    public static int FolderCount(ReadOnlySpan<byte> features)
    {
        Validate(features);
        return BinaryPrimitives.ReadUInt16LittleEndian(features[44..]);
    }
}

public sealed record ArchiveCabFolderWitness(string Sha256, long RunBytes, int BlocksWithoutChecksum,
    int IncorrectZeroChecksums);
