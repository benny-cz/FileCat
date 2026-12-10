namespace FileCat.Core.Archives;

// These are public intent/wire values, not a claim that a backend or platform has qualified them.
public enum ArchiveSevenZipCodec { Copy = 0, Lzma = 1, Lzma2 = 2, Bzip2 = 3, Deflate = 4, Zstandard = 5, Ppmd7 = 6 }
public enum ArchiveSevenZipFilter
{
    None = 0, Delta = 1, X86 = 2, Arm = 3, ArmThumb = 4, Arm64 = 5, Ppc = 6, Ia64 = 7,
    Sparc = 8, RiscV = 9, Swap2 = 10, Swap4 = 11, Bcj2 = 12,
}
public enum ArchiveSevenZipHeaderCompression { Raw = 0, Lzma2 = 1 }
public enum ArchiveRar5Compression { Store = 0, Fastest = 1, Fast = 2, Normal = 3, Good = 4, Best = 5 }
public enum ArchiveCabMethod { Stored = 0, Mszip = 1, Lzx = 3, Preserve = 255 }
public enum ArchiveEncryptionMode { None = 0, Data = 1, DataAndNames = 2 }

/// <summary>Only public cipher intent. Passwords, salts, IVs, derived keys and password checks never belong here.</summary>
public sealed record ArchiveEncryptionOptions
{
    public static ArchiveEncryptionOptions None { get; } = new(ArchiveEncryptionMode.None, 0);
    public ArchiveEncryptionMode Mode { get; }
    public int CountPower { get; }
    public ArchiveEncryptionOptions(ArchiveEncryptionMode mode, int countPower = 19)
    {
        if (!Enum.IsDefined(mode) || (mode == ArchiveEncryptionMode.None ? countPower != 0 : countPower is < 19 or > 24))
            throw Invalid();
        Mode = mode; CountPower = countPower;
    }
    internal static ArchiveWriteException Invalid() => new(ArchiveWriteReason.InvalidRequest,
        "These archive options are invalid, unsupported or have no effect in the selected profile.");
}

/// <summary>Bounded non-solid 7z encoder intent. Level and dictionary are the profile's existing common fields.</summary>
public sealed record ArchiveSevenZipOptions
{
    public ArchiveSevenZipCodec Codec { get; }
    public ArchiveSevenZipFilter Filter { get; }
    public int ModelOrder { get; }
    public int ModelMemoryBytes { get; }
    public int DeltaDistance { get; }
    public ArchiveSevenZipHeaderCompression HeaderCompression { get; }
    public ArchiveSevenZipOptions(ArchiveSevenZipCodec codec = ArchiveSevenZipCodec.Lzma2,
        ArchiveSevenZipFilter filter = ArchiveSevenZipFilter.None, int modelOrder = 0, int modelMemoryBytes = 0,
        int deltaDistance = 1, ArchiveSevenZipHeaderCompression headerCompression = ArchiveSevenZipHeaderCompression.Lzma2)
    {
        if (!Enum.IsDefined(codec) || !Enum.IsDefined(filter) || !Enum.IsDefined(headerCompression) ||
            deltaDistance is < 1 or > 256 || filter != ArchiveSevenZipFilter.Delta && deltaDistance != 1 ||
            (modelOrder == 0) != (modelMemoryBytes == 0) ||
            codec != ArchiveSevenZipCodec.Ppmd7 && (modelOrder != 0 || modelMemoryBytes != 0) ||
            modelOrder != 0 && (modelOrder is < 2 or > 64 || modelMemoryBytes < 1 << 11 || modelMemoryBytes > 32 << 20))
            throw ArchiveEncryptionOptions.Invalid();
        Codec = codec; Filter = filter; ModelOrder = modelOrder; ModelMemoryBytes = modelMemoryBytes;
        DeltaDistance = deltaDistance; HeaderCompression = headerCompression;
    }
}

/// <summary>Current independent RAR5 encoder: algorithm 0, non-solid, no write filter, 128 KiB dictionary.</summary>
public sealed record ArchiveRar5Options
{
    public int AlgorithmVersion { get; }
    public ArchiveRar5Options(int algorithmVersion = 0)
    {
        if (algorithmVersion != 0) throw ArchiveEncryptionOptions.Invalid();
        AlgorithmVersion = algorithmVersion;
    }
}

/// <summary>The CAB folder method requested by a creation or rewrite profile.</summary>
public sealed record ArchiveCabOptions
{
    public ArchiveCabMethod Method { get; }
    public ArchiveCabOptions(ArchiveCabMethod method)
    {
        if (!Enum.IsDefined(method)) throw ArchiveEncryptionOptions.Invalid();
        Method = method;
    }
}

/// <summary>
/// How many times a worker may read the source archive and each captured input, per format: the parent's I/O
/// allowance is these passes times the granted lengths. One table for the assessment and transform clients.
/// </summary>
internal static class ArchiveWorkerPasses
{
    internal static long AssessmentSource(ArchiveWriteFormat format) => format switch
    {
        ArchiveWriteFormat.SevenZip => 5,
        ArchiveWriteFormat.Cab => ArchiveCabBudget.AssessmentSourcePasses,
        ArchiveWriteFormat.Zip or ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or
            ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd or
            ArchiveWriteFormat.Rar5 => 4,
        _ => throw Unsupported(),
    };

    internal static long TransformSource(ArchiveWriteFormat format) => format switch
    {
        ArchiveWriteFormat.Tar => 3, ArchiveWriteFormat.SevenZip => 6, ArchiveWriteFormat.Cab => ArchiveCabBudget.TransformSourcePasses,
        ArchiveWriteFormat.Zip or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.TarZstd or
            ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd or ArchiveWriteFormat.Rar5 => 4,
        _ => throw Unsupported(),
    };

    internal static long TransformInput(ArchiveWriteFormat format, ArchiveSevenZipFilter? sevenZipFilter) => format switch
    {
        ArchiveWriteFormat.Cab => ArchiveCabBudget.InputPasses,
        ArchiveWriteFormat.Rar5 => 2,
        ArchiveWriteFormat.SevenZip => sevenZipFilter == ArchiveSevenZipFilter.Bcj2 ? 4 : 1,
        ArchiveWriteFormat.Zip or ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or
            ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd => 1,
        _ => throw Unsupported(),
    };

    private static ArchiveWriteException Unsupported() =>
        new(ArchiveWriteReason.InvalidRequest, "This archive format is not supported.");
}

/// <summary>Admission limits for a CAB worker, independent of values claimed in a cabinet.</summary>
public static class ArchiveCabBudget
{
    public const int AssessmentSourcePasses = 4;
    public const int TransformSourcePasses = 5;
    public const int InputPasses = 1;
    public const long MaxWorkerRetainedBytes = 256L << 20;
    public const long MaxLzxRetainedBytes = 80L << 20;

    /// <summary>
    /// What a worker's strict catalog keeps of the source cabinet while it plans and writes (plan §6.3): the tables as
    /// stored, 128 bytes for each file entry and 4 MiB, each file's name (two bytes a character), metadata and 512
    /// bytes, and the encoded features. <c>StrictCabCatalog.Read</c> charges this figure from the header; the planner
    /// charges it from the assessment, in the parent's dry run and in the worker alike, so the dry run refuses what
    /// the worker would (W-06).
    /// </summary>
    internal static long CatalogRetainedBytes(IReadOnlyList<ArchiveManifestMember> members, ReadOnlySpan<byte> features)
    {
        ArchiveCabFeatures.Validate(features, members.Count);
        long folders = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(features[44..]);
        long total = checked(folders * (Cab.CabFormat.FolderEntryBytes + features[10]) + (4L << 20) + features.Length);
        foreach (var member in members)
        {
            // A CAB member's metadata is 9 bytes and its stored name, which the file table holds with its 16 bytes and
            // a NUL.
            int nameBytes = member.Metadata.Length - 9;
            if (nameBytes < 1) throw ArchiveManifestMember.Invalid();
            total = checked(total + Cab.CabFormat.FileEntryBytes + nameBytes + 1 + 128L +
                2L * member.Name.Length + member.Metadata.Length + 512L);
        }
        return total;
    }
}
