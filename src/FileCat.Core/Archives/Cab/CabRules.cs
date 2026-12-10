namespace FileCat.Core.Archives.Cab;

internal enum CabRefusal
{
    InvalidHeader, SetMember, UnknownHeaderFlags, ReservedFieldInUse, BrokenSignatureReference,
    SignedWithExtraReserve, TrailingData, TooManyCabFolders, UnknownCompressionMethod, UnknownCompressionBits,
    QuantumUnavailable, NonStandardLayout, InvalidArchive, UnknownAttributes, NameNotUtf8, UnsafeName,
    NameClash, OverlappingFiles, UnownedBytes, OversizedBlock, UnusedBlockBytes,
}

internal readonly record struct CabFinding(CabRefusal Rule, int Folder, int File);

internal static partial class CabRules
{
    internal static bool[] DamagedRuns(CabHeader header, long limit) => DamagedRuns(header, limit, out _);

    internal static bool[] DamagedRuns(CabHeader header, long limit, out long[] runEnds)
    {
        var damaged = new bool[header.Folders.Count];
        runEnds = new long[damaged.Length];
        var order = Enumerable.Range(0, damaged.Length).Where(index => header.Folders[index].CCFData != 0)
            .OrderBy(index => header.Folders[index].CoffCabStart).ToArray();
        int recordWidth = CabFormat.DataHeaderBytes + header.CbCFData;
        for (int position = 0; position < order.Length;)
        {
            int first = position++;
            long start = header.Folders[order[first]].CoffCabStart;
            while (position < order.Length && header.Folders[order[position]].CoffCabStart == start) position++;
            long end = position < order.Length ? Math.Min(limit, header.Folders[order[position]].CoffCabStart) : limit;
            for (int i = first; i < position; i++)
            {
                int folder = order[i];
                runEnds[folder] = end;
                damaged[folder] = position - first > 1 || start < header.FileTableEnd ||
                    (long)header.Folders[folder].CCFData * recordWidth > end - start;
            }
        }
        return damaged;
    }

    // The first matching rule in the level-H table decides. Indexes retain original table order.
    internal static CabFinding? ClassifyHeader(CabHeader header, long fileLength)
    {
        var folders = header.Folders;
        var files = header.Files;
        if (header.FileTableDamage is not null || header.CbCabinet > fileLength || header.CbCFHeader > CabFormat.MaxHeaderReserve)
            return Header(CabRefusal.InvalidHeader);
        if ((header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) != 0)
            return Header(CabRefusal.SetMember);
        if (FirstFile(static entry => entry.IFolder >= CabFormat.FromPrevious) is int setMarker)
            return File(CabRefusal.SetMember, setMarker);
        if ((header.Flags & ~7) != 0)
            return Header(CabRefusal.UnknownHeaderFlags);
        if ((header.Reserved1 | header.Reserved2 | header.Reserved3) != 0)
            return Header(CabRefusal.ReservedFieldInUse);

        CabSignatureArea? signature = CabSignatureLocator.Find(header, fileLength, out bool broken);
        if (broken) return Header(CabRefusal.BrokenSignatureReference);
        if (signature is not null && (header.CbCFHeader != 20 || header.CbCFFolder != 0 || header.CbCFData != 0 ||
            header.HeaderReserve.Span[12..20].IndexOfAnyExcept((byte)0) >= 0))
            return Header(CabRefusal.SignedWithExtraReserve);
        if (signature is null && header.CbCabinet < fileLength)
            return Header(CabRefusal.TrailingData);
        if (folders.Count > CabFormat.MaxWritableFolders)
            return Header(CabRefusal.TooManyCabFolders);
        if (FirstFolder(static entry => CabFormat.Method(entry.TypeCompress) > 3) is int unknown)
            return new(CabRefusal.UnknownCompressionMethod, unknown, -1);
        if (FirstFolder(static entry => HasUnknownCompressionBits(entry.TypeCompress)) is int bits)
            return new(CabRefusal.UnknownCompressionBits, bits, -1);
        // FileCat reads no Quantum data (the owner's decision of 1 December 2026): such a cabinet is never changed.
        if (FirstFolder(static entry => CabFormat.Method(entry.TypeCompress) == 2) is int quantum)
            return new(CabRefusal.QuantumUnavailable, quantum, -1);
        if (header.CoffFiles != header.FolderTableEnd || folders.Count != 0 && folders[0].CoffCabStart != header.FileTableEnd)
            return Header(CabRefusal.NonStandardLayout);
        for (int i = 1; i < files.Count; i++)
        {
            var previous = files[i - 1];
            var next = files[i];
            if (next.IFolder < previous.IFolder || next.IFolder == previous.IFolder && next.UoffFolderStart < previous.UoffFolderStart)
                return File(CabRefusal.NonStandardLayout, i);
        }
        if (FirstFile(entry => entry.IFolder >= folders.Count) is int folder)
            return File(CabRefusal.InvalidArchive, folder);
        if (FirstFile(static entry => (entry.Attribs & ~CabFormat.KnownAttributes) != 0) is int attributes)
            return File(CabRefusal.UnknownAttributes, attributes);

        var paths = new string[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            var entry = files[i];
            paths[i] = CabNames.Decode(entry.NameBytes.Span, entry.Attribs, out bool invalidUtf8, out _);
            if (invalidUtf8) return File(CabRefusal.NameNotUtf8, i);
        }
        var occurrences = new Dictionary<string, int>(files.Count, StringComparer.Ordinal);
        for (int i = 0; i < files.Count; i++)
        {
            try { ArchiveWritePolicy.ValidateName(paths[i]); }
            catch (ArchiveWriteException) { return File(CabRefusal.UnsafeName, i); }
            occurrences.TryAdd(paths[i], i);
        }
        int clash = files.Count;
        foreach (string path in paths)
        {
            for (int slash = path.LastIndexOf('/'); slash >= 0; slash = path.AsSpan(0, slash).LastIndexOf('/'))
                if (occurrences.TryGetValue(path[..slash], out int index) && index < clash) clash = index;
        }
        if (clash != files.Count) return File(CabRefusal.NameClash, clash);

        int gap = -1, previousFolder = -1;
        long end = 0;
        for (int i = 0; i < files.Count; i++)
        {
            var entry = files[i];
            if (entry.IFolder != previousFolder) { end = 0; previousFolder = entry.IFolder; }
            if (entry.UoffFolderStart < end) return File(CabRefusal.OverlappingFiles, i);
            if (gap < 0 && entry.UoffFolderStart > end) gap = i;
            end = (long)entry.UoffFolderStart + entry.CbFile;
        }
        return gap < 0 ? null : File(CabRefusal.UnownedBytes, gap);

        int? FirstFolder(Func<CabFolderEntry, bool> test)
        {
            for (int i = 0; i < folders.Count; i++)
                if (test(folders[i])) return i;
            return null;
        }

        int? FirstFile(Func<CabFileEntry, bool> test)
        {
            for (int i = 0; i < files.Count; i++)
                if (test(files[i])) return i;
            return null;
        }

        CabFinding File(CabRefusal rule, int index) =>
            new(rule, files[index].IFolder < folders.Count ? files[index].IFolder : -1, index);
    }

    private static CabFinding Header(CabRefusal rule) => new(rule, -1, -1);

    private static bool HasUnknownCompressionBits(ushort value) => CabFormat.ReservedCompressionBits(value) != 0 ||
        (CabFormat.Method(value) switch
        {
            2 => CabFormat.Window(value) is < 10 or > 21 || CabFormat.QuantumLevel(value) is < 1 or > 7,
            3 => CabFormat.Window(value) is < 15 or > 21,
            _ => false,
        });

    internal static ArchiveWriteReason WireReason(CabRefusal rule) => rule switch
    {
        CabRefusal.InvalidHeader or CabRefusal.InvalidArchive => ArchiveWriteReason.InvalidArchive,
        CabRefusal.SetMember or CabRefusal.UnknownHeaderFlags or CabRefusal.ReservedFieldInUse or CabRefusal.BrokenSignatureReference or
            CabRefusal.SignedWithExtraReserve or CabRefusal.TrailingData or CabRefusal.TooManyCabFolders or CabRefusal.UnknownCompressionMethod or
            CabRefusal.UnknownCompressionBits or CabRefusal.QuantumUnavailable or CabRefusal.NonStandardLayout or CabRefusal.UnknownAttributes or
            CabRefusal.NameNotUtf8 or CabRefusal.UnsafeName or CabRefusal.NameClash or CabRefusal.OverlappingFiles or CabRefusal.UnownedBytes or
            CabRefusal.OversizedBlock or CabRefusal.UnusedBlockBytes => ArchiveWriteReason.UnsupportedFeature,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    internal static string Text(CabRefusal rule) => rule switch
    {
        CabRefusal.InvalidHeader or CabRefusal.InvalidArchive => CabTexts.InvalidArchive,
        CabRefusal.SetMember => CabTexts.SetMember,
        CabRefusal.UnknownHeaderFlags => CabTexts.UnknownFlags,
        CabRefusal.ReservedFieldInUse => CabTexts.ReservedFields,
        CabRefusal.BrokenSignatureReference => CabTexts.BrokenSignatureReference,
        CabRefusal.SignedWithExtraReserve => CabTexts.SignedWithExtraReserve,
        CabRefusal.TrailingData => CabTexts.TrailingData,
        CabRefusal.TooManyCabFolders => CabTexts.TooManyFolders,
        CabRefusal.UnknownCompressionMethod => CabTexts.UnknownMethod,
        CabRefusal.UnknownCompressionBits => CabTexts.UnknownCompressionBits,
        CabRefusal.QuantumUnavailable => CabTexts.QuantumUnavailable,
        CabRefusal.NonStandardLayout => CabTexts.NonStandardLayout,
        CabRefusal.UnknownAttributes => CabTexts.UnknownAttributes,
        CabRefusal.NameNotUtf8 => CabTexts.NameNotUtf8,
        CabRefusal.UnsafeName => CabTexts.UnsafeName,
        CabRefusal.NameClash => CabTexts.NameClash,
        CabRefusal.OverlappingFiles => CabTexts.OverlappingFiles,
        CabRefusal.UnownedBytes => CabTexts.UnownedBytes,
        CabRefusal.OversizedBlock => CabTexts.OversizedBlock,
        CabRefusal.UnusedBlockBytes => CabTexts.UnusedBlockBytes,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };
}
