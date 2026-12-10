using System.Buffers.Binary;
using System.Security.Cryptography;

namespace FileCat.Core.Archives.Cab;

internal sealed record CabPhysicalObservation(CabHeader Header, IReadOnlyList<ArchiveCabFolderWitness> Witnesses,
    IReadOnlyList<(long Offset, long Length)> Runs);

/// <summary>Parent-only bounded inspection of retained CAB bytes. It does not decode content or use the worker's witness code.</summary>
internal static class CabPhysicalVerification
{
    internal static CabPhysicalObservation Inspect(Stream stream, ArchiveWriteManifest manifest,
        IReadOnlyList<ArchiveCabFolderWitness> witnesses, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(witnesses);
        ct.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek || manifest.Profile.Format != ArchiveWriteFormat.Cab)
            throw Invalid();
        try { return Scan(); }
        catch (ArchiveWriteException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged,
                "The held cabinet could not be reread for physical verification.", error);
        }

        CabPhysicalObservation Scan()
        {
            long length = stream.Length;
            var source = new ForwardSource(stream, length, ct);
            CabHeader header;
            try { header = CabHeader.Read(source, 0, length, ct); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { throw Invalid(); }
            if (CabRules.ClassifyHeader(header, length) is not null || header.FileTableDamage is not null ||
                header.Folders.Count != witnesses.Count || header.Files.Count != manifest.Members.Count ||
                header.CoffFiles != header.FolderTableEnd || header.FileTableEnd > header.CbCabinet)
                throw Invalid();
            ReadOnlySpan<byte> features = manifest.Features;
            try { ArchiveCabFeatures.Validate(features, manifest.Members.Count); }
            catch (ArchiveWriteException) { throw Invalid(); }
            bool signed = CabSignatureLocator.Find(header, length, out bool broken) is not null;
            if (broken || features[1] != (signed ? 1 : 0) ||
                BinaryPrimitives.ReadUInt16LittleEndian(features[2..]) != header.Flags ||
                BinaryPrimitives.ReadUInt16LittleEndian(features[4..]) != header.SetId ||
                BinaryPrimitives.ReadUInt16LittleEndian(features[6..]) != header.ICabinet ||
                BinaryPrimitives.ReadUInt16LittleEndian(features[8..]) != header.CbCFHeader ||
                features[10] != header.CbCFFolder || features[11] != header.CbCFData ||
                !features.Slice(12, 32).SequenceEqual(SHA256.HashData(header.HeaderReserve.Span)) ||
                BinaryPrimitives.ReadUInt16LittleEndian(features[44..]) != header.Folders.Count)
                throw Invalid();

            int nextFile = 0;
            long position = header.FileTableEnd;
            var observed = new ArchiveCabFolderWitness[header.Folders.Count];
            var runs = new (long Offset, long Length)[header.Folders.Count];
            byte[] payload = new byte[CabFormat.MaxReadBlock];
            Span<byte> recordHead = stackalloc byte[CabFormat.DataHeaderBytes + CabFormat.MaxDataReserve];
            Span<byte> identity = stackalloc byte[4];
            for (int i = 0; i < header.Folders.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var folder = header.Folders[i];
                ReadOnlySpan<byte> feature = features.Slice(46 + 10 * i, 10);
                int declaredBlocks = BinaryPrimitives.ReadUInt16LittleEndian(feature[2..]);
                uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(feature[4..]);
                int declaredFiles = BinaryPrimitives.ReadUInt16LittleEndian(feature[8..]);
                if (folder.CoffCabStart != position ||
                    BinaryPrimitives.ReadUInt16LittleEndian(feature) != folder.TypeCompress ||
                    declaredBlocks != folder.CCFData ||
                    declaredFiles > header.Files.Count - nextFile)
                    throw Invalid();
                long fileOffset = 0;
                for (int j = 0; j < declaredFiles; j++)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = header.Files[nextFile];
                    var member = manifest.Members[nextFile++];
                    if (member.Type != ArchiveMemberType.File || entry.IFolder != i ||
                        entry.UoffFolderStart != fileOffset || entry.CbFile != member.Length)
                        throw Invalid();
                    (ushort attribs, ushort date, ushort time, byte[] name) metadata;
                    try { metadata = ArchiveCabMetadata.Decode(member.Metadata, member.Name); }
                    catch (ArchiveWriteException) { throw Invalid(); }
                    if (metadata.attribs != entry.Attribs || metadata.date != entry.Date ||
                        metadata.time != entry.Time || !metadata.name.AsSpan().SequenceEqual(entry.NameBytes.Span))
                        throw Invalid();
                    fileOffset += entry.CbFile;
                    if (fileOffset > declaredSize) throw Invalid();
                }
                if (fileOffset != declaredSize) throw Invalid();

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData("FCCABW1"u8);
                BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.TypeCompress);
                BinaryPrimitives.WriteUInt16LittleEndian(identity[2..], folder.CCFData);
                hash.AppendData(identity);
                hash.AppendData(folder.Reserve.Span);
                long runStart = position, plain = 0;
                int noChecksum = 0, wrongZero = 0;
                int fdiLimit = CabFormat.FdiBlockLimit(folder.TypeCompress);
                int headBytes = CabFormat.DataHeaderBytes + header.CbCFData;
                for (int block = 0; block < folder.CCFData; block++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (headBytes > header.CbCabinet - position) throw Invalid();
                    source.ReadExactly(position, recordHead[..headBytes]);
                    var fields = CabBlockHeader.Read(recordHead);
                    int recordBytes = headBytes + fields.Packed;
                    if (recordBytes > header.CbCabinet - position || fields.Packed is < 1 ||
                        fields.Packed > fdiLimit || fields.Plain is < 1 or > CabFormat.FrameBytes ||
                        block < folder.CCFData - 1 && fields.Plain != CabFormat.FrameBytes ||
                        CabFormat.Method(folder.TypeCompress) == 0 && fields.Packed != fields.Plain)
                        throw Invalid();
                    source.ReadExactly(position + headBytes, payload.AsSpan(0, fields.Packed));
                    hash.AppendData(recordHead[..headBytes]);
                    hash.AppendData(payload.AsSpan(0, fields.Packed));
                    uint computed = CabChecksum.Compute(recordHead.Slice(4, headBytes - 4), payload.AsSpan(0, fields.Packed));
                    if (fields.Checksum == 0)
                    {
                        noChecksum++;
                        if (computed != 0) wrongZero++;
                    }
                    else if (fields.Checksum != computed) throw Invalid();
                    position += recordBytes;
                    plain += fields.Plain;
                }
                if (plain != declaredSize) throw Invalid();
                string digest = Convert.ToHexString(hash.GetHashAndReset());
                long runLength = position - runStart;
                observed[i] = new(digest, runLength, noChecksum, wrongZero);
                runs[i] = (runStart, runLength);
                if (observed[i] != witnesses[i]) throw Invalid();
            }
            if (nextFile != header.Files.Count || position != header.CbCabinet) throw Invalid();
            return new(header, Array.AsReadOnly(observed), Array.AsReadOnly(runs));
        }
    }

    internal static void CompareRaw(Stream original, Stream stage, CabPhysicalObservation output,
        IReadOnlyList<(int Output, int Source)> rawMap, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(rawMap);
        try
        {
            var source = new ForwardSource(original, original.Length, ct);
            var sealedView = new ForwardSource(stage, stage.Length, ct);
            CabHeader header = CabHeader.Read(source, 0, source.Length, ct);
            if (CabRules.ClassifyHeader(header, source.Length) is not null || header.FileTableDamage is not null ||
                header.CbCFData != output.Header.CbCFData)
                throw RawMismatch();
            var targets = new Dictionary<int, int>(rawMap.Count);
            foreach (var (target, ordinal) in rawMap)
            {
                if (ordinal < 0 || ordinal >= header.Folders.Count || !targets.TryAdd(ordinal, target)) throw RawMismatch();
            }
            byte[] first = new byte[CabFormat.ReadBufferBytes], second = new byte[CabFormat.ReadBufferBytes];
            Span<byte> record = stackalloc byte[CabFormat.DataHeaderBytes];
            long position = header.FileTableEnd;
            for (int i = 0; i < header.Folders.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var folder = header.Folders[i];
                if (folder.CoffCabStart != position) throw RawMismatch();
                long runStart = position;
                long stageStart = 0;
                if (targets.TryGetValue(i, out int outputIndex))
                {
                    var compared = output.Header.Folders[outputIndex];
                    if (compared.TypeCompress != folder.TypeCompress || compared.CCFData != folder.CCFData ||
                        !compared.Reserve.Span.SequenceEqual(folder.Reserve.Span)) throw RawMismatch();
                    stageStart = output.Runs[outputIndex].Offset;
                }
                for (int block = 0; block < folder.CCFData; block++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (CabFormat.DataHeaderBytes + header.CbCFData > header.CbCabinet - position) throw RawMismatch();
                    source.ReadExactly(position, record);
                    var fields = CabBlockHeader.Read(record);
                    int bytes = CabFormat.DataHeaderBytes + header.CbCFData + fields.Packed;
                    if (fields.Packed is < 1 || fields.Packed > CabFormat.FdiBlockLimit(folder.TypeCompress) ||
                        bytes > header.CbCabinet - position) throw RawMismatch();
                    if (targets.ContainsKey(i))
                    {
                        int done = 0;
                        while (done < bytes)
                        {
                            ct.ThrowIfCancellationRequested();
                            int take = Math.Min(first.Length, bytes - done);
                            source.ReadExactly(position + done, first.AsSpan(0, take));
                            sealedView.ReadExactly(stageStart + position - runStart + done, second.AsSpan(0, take));
                            if (!first.AsSpan(0, take).SequenceEqual(second.AsSpan(0, take))) throw RawMismatch();
                            done += take;
                        }
                    }
                    position += bytes;
                }
                if (targets.TryGetValue(i, out int target) && position - runStart != output.Runs[target].Length)
                    throw RawMismatch();
            }
            if (position != header.CbCabinet) throw RawMismatch();
        }
        catch (ArchiveWriteException) { throw; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw RawMismatch();
        }
    }

    internal static int SourceFolderCount(Stream original, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!original.CanRead || !original.CanSeek) throw RawMismatch();
        try
        {
            var source = new ForwardSource(original, original.Length, ct);
            var header = CabHeader.Read(source, 0, source.Length, ct);
            if (CabRules.ClassifyHeader(header, source.Length) is not null || header.FileTableDamage is not null)
                throw RawMismatch();
            return header.Folders.Count;
        }
        catch (ArchiveWriteException) { throw; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw RawMismatch();
        }
    }

    /// <summary>
    /// Classify a checksum refusal from a fresh worker without trusting its explanation. In the CAB folders of
    /// <paramref name="encoded"/>, a stored zero whose record computes to another value is also bad (plan §5.6).
    /// </summary>
    internal static int? FirstBadChecksum(Stream stage, ReadOnlySpan<byte> expectedFeatures, CancellationToken ct,
        IReadOnlyCollection<int>? encoded = null)
    {
        try
        {
            var source = new ForwardSource(stage, stage.Length, ct);
            var header = CabHeader.Read(source, 0, source.Length, ct);
            if (header.FileTableDamage is not null || header.Folders.Count != ArchiveCabFeatures.FolderCount(expectedFeatures) ||
                header.FileTableEnd > header.CbCabinet) return null;
            byte[] payload = new byte[CabFormat.MaxReadBlock];
            Span<byte> row = stackalloc byte[CabFormat.DataHeaderBytes + CabFormat.MaxDataReserve];
            long position = header.FileTableEnd;
            for (int i = 0; i < header.Folders.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var folder = header.Folders[i];
                if (folder.CoffCabStart != position ||
                    folder.TypeCompress != BinaryPrimitives.ReadUInt16LittleEndian(expectedFeatures.Slice(46 + 10 * i)) ||
                    folder.CCFData != BinaryPrimitives.ReadUInt16LittleEndian(expectedFeatures.Slice(48 + 10 * i)))
                    return null;
                int head = CabFormat.DataHeaderBytes + header.CbCFData;
                for (int block = 0; block < folder.CCFData; block++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (head > header.CbCabinet - position) return null;
                    source.ReadExactly(position, row[..head]);
                    var fields = CabBlockHeader.Read(row);
                    if (fields.Packed > CabFormat.FdiBlockLimit(folder.TypeCompress) ||
                        head + fields.Packed > header.CbCabinet - position) return null;
                    source.ReadExactly(position + head, payload.AsSpan(0, fields.Packed));
                    uint computed = CabChecksum.Compute(row.Slice(4, head - 4), payload.AsSpan(0, fields.Packed));
                    if (fields.Checksum != 0 && fields.Checksum != computed) return i;
                    if (fields.Checksum == 0 && computed != 0 && encoded?.Contains(i) == true) return i;
                    position += head + fields.Packed;
                }
            }
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArchiveWriteException)
        { return null; }
    }

    internal static ArchiveWriteException RawMismatch()
    {
        var error = new ArchiveWriteException(ArchiveWriteReason.VerificationFailed, CabTexts.VerificationRaw);
        error.Data[ArchiveWriteMessages.UserMessageKey] = CabTexts.VerificationRaw;
        error.Data[CabTexts.RefusalIdKey] = "CAB-V-01";
        return error;
    }

    internal static ArchiveWriteException ChecksumMismatch()
    {
        var error = new ArchiveWriteException(ArchiveWriteReason.VerificationFailed, CabTexts.VerificationChecksum);
        error.Data[ArchiveWriteMessages.UserMessageKey] = CabTexts.VerificationChecksum;
        error.Data[CabTexts.RefusalIdKey] = "CAB-V-02";
        return error;
    }

    private static ArchiveWriteException Invalid() => new(ArchiveWriteReason.ProtocolViolation,
        "The CAB worker's manifest or witness disagrees with the retained physical cabinet.");

    private sealed class ForwardSource(Stream stream, long length, CancellationToken ct) : ICabSource
    {
        private readonly byte[] cache = new byte[CabFormat.ReadBufferBytes];
        private long start = -1, end;
        public long Length => length;
        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > length || destination.Length > length - offset) throw new EndOfStreamException();
            while (!destination.IsEmpty)
            {
                ct.ThrowIfCancellationRequested();
                if (offset < start || offset >= end)
                {
                    stream.Position = offset;
                    start = offset;
                    int refill = (int)Math.Min(cache.Length, length - offset);
                    stream.ReadExactly(cache.AsSpan(0, refill));
                    end = start + refill;
                }
                int take = Math.Min(destination.Length, (int)(end - offset));
                cache.AsSpan((int)(offset - start), take).CopyTo(destination);
                destination = destination[take..];
                offset += take;
            }
        }
    }
}
