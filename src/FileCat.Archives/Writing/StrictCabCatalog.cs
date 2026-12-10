using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;

namespace FileCat.Archives.Writing;

internal sealed record CabCatalogFile(string Name, long Length, string Sha256, byte[] Metadata);
internal sealed record CabWriteCatalog(string Revision, long Length, CabHeader Header,
    IReadOnlyList<CabCatalogFile> Files, byte[] Features, IReadOnlyList<ArchiveCabFolderWitness> Witnesses,
    long RetainedHeapBytes);

/// <summary>Strict single-cabinet admission. Tables, block records and decoded bytes are checked before any member is reported.</summary>
internal static class StrictCabCatalog
{
    internal static CabWriteCatalog Read(Stream source, string revision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArchiveWritePolicy.ValidateDigest(revision);
        ct.ThrowIfCancellationRequested();
        if (!source.CanRead || !source.CanSeek)
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, CabTexts.InvalidArchive);
        long length = source.Length;
        if (length > ArchiveWritePolicy.MaxPhysicalBytes) throw ArchiveWriteBudget.Limit();

        CabHeader header;
        CabBlockFacts blocks;
        try
        {
            var tableSource = new ForwardCabSource(source, length, ct);
            header = CabHeader.Read(tableSource, 0, length, ct);
            if (header.FileTableDamage is not null)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, CabTexts.InvalidArchive);
            Refuse(CabRules.ClassifyHeader(header, length));
            Refuse(CabRules.ClassifyBlocks(tableSource, header, ct, out blocks));
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        {
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, CabTexts.InvalidArchive);
        }

        var budget = new ArchiveWriteBudget(ArchiveCabBudget.MaxWorkerRetainedBytes);
        if (header.Files.Count > CabFormat.MaxFiles) throw ArchiveWriteBudget.Limit();
        budget.AddAggregateMetadata(0, checked(header.TableBytes + header.Files.Count * 128L + (4L << 20)));
        var files = new CabCatalogFile[header.Files.Count];
        for (int i = 0; i < files.Length; i++)
        {
            if (i % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var entry = header.Files[i];
            string name = CabNames.Decode(entry.NameBytes.Span, entry.Attribs, out _, out _);
            byte[] metadata = ArchiveCabMetadata.Encode(entry.Attribs, entry.Date, entry.Time, entry.NameBytes.Span);
            ArchiveWriteManifest.Reserve(budget, name.Length, ArchiveWritePolicy.Utf8.GetByteCount(name), metadata.Length, entry.CbFile);
            files[i] = new(name, entry.CbFile, string.Empty, metadata);
        }
        for (int i = 0; i < blocks.FolderUncompressed.Count; i++)
            if (blocks.FolderUncompressed[i] > CabFormat.MaxFolderBytes) throw ArchiveWriteBudget.Limit();

        var witness = new ArchiveCabFolderWitness[header.Folders.Count];
        var features = new (ushort TypeCompress, ushort CCFData, uint Size, ushort Files)[header.Folders.Count];
        var dataSource = new ForwardCabSource(source, length, ct);
        byte[] frame = new byte[CabFormat.FrameBytes];
        // One decoder at a time, reused for every CAB folder (CABR-Q4).
        var decoders = new CabDecoderSet();
        Span<byte> identity = stackalloc byte[4];
        int nextFile = 0;
        for (int i = 0; i < header.Folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var folder = header.Folders[i];
            int firstFile = nextFile;
            while (nextFile < header.Files.Count && header.Files[nextFile].IFolder == i) nextFile++;
            features[i] = (folder.TypeCompress, folder.CCFData, checked((uint)blocks.FolderUncompressed[i]),
                checked((ushort)(nextFile - firstFile)));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData("FCCABW1"u8);
            BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.TypeCompress);
            BinaryPrimitives.WriteUInt16LittleEndian(identity[2..], folder.CCFData);
            hash.AppendData(identity);
            hash.AppendData(folder.Reserve.Span);
            var blockSource = new StrictCabBlockSource(dataSource, folder, header.CbCFData,
                folder.CoffCabStart + blocks.FolderDataBytes[i], hash, ct);
            using var decoder = new CabFolderDecoder(folder.TypeCompress, blockSource, i + 1, reuse: decoders);
            int file = firstFile;
            long withinFile = 0;
            IncrementalHash? fileHash = null;
            try
            {
                FinishEmptyFiles();
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = decoder.ReadBlock(frame);
                    if (count == 0) break;
                    if (decoder.LastConsumed != decoder.LastPayloadLength &&
                        !(blockSource.AtEnd && decoder.PadPending && decoder.LastConsumed + 1 == decoder.LastPayloadLength))
                        Refuse(new(CabRefusal.UnusedBlockBytes, i, -1));
                    if (decoder.Produced > blocks.FolderUncompressed[i])
                        throw new InvalidDataException(CabTexts.InvalidArchive);
                    int at = 0;
                    while (at < count)
                    {
                        FinishEmptyFiles();
                        if (file >= nextFile) throw new InvalidDataException(CabTexts.InvalidArchive);
                        fileHash ??= IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        int take = (int)Math.Min(count - at, files[file].Length - withinFile);
                        fileHash.AppendData(frame.AsSpan(at, take));
                        at += take;
                        withinFile += take;
                        if (withinFile == files[file].Length) FinishFile();
                    }
                }
                FinishEmptyFiles();
                if (!blockSource.AtEnd || decoder.Produced != blocks.FolderUncompressed[i] ||
                    blockSource.PhysicalBytes != blocks.FolderDataBytes[i] || file != nextFile)
                    throw new InvalidDataException(CabTexts.InvalidArchive);
            }
            catch (InvalidDataException error) when (error.Message == MemberLimits.ExpansionRatioText)
            {
                throw new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, MemberLimits.ExpansionRatioText);
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, CabTexts.InvalidArchive);
            }
            finally { fileHash?.Dispose(); }
            witness[i] = new(Convert.ToHexString(hash.GetHashAndReset()), blockSource.PhysicalBytes,
                blockSource.BlocksWithoutChecksum, blockSource.IncorrectZeroChecksums);

            void FinishEmptyFiles()
            {
                while (file < nextFile && files[file].Length == 0)
                {
                    files[file] = files[file] with { Sha256 = Convert.ToHexString(SHA256.HashData([])) };
                    file++;
                }
            }
            void FinishFile()
            {
                files[file] = files[file] with { Sha256 = Convert.ToHexString(fileHash!.GetHashAndReset()) };
                fileHash.Dispose();
                fileHash = null;
                withinFile = 0;
                file++;
            }
        }
        if (nextFile != header.Files.Count) throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, CabTexts.InvalidArchive);
        bool signed = CabSignatureLocator.Find(header, length, out _) is not null;
        byte[] encodedFeatures = ArchiveCabFeatures.Encode(signed, header.Flags, header.SetId, header.ICabinet,
            header.CbCFHeader, header.CbCFFolder, header.CbCFData, header.HeaderReserve.Span, features);
        budget.AddAggregateMetadata(0, encodedFeatures.Length);
        return new(revision, length, header, Array.AsReadOnly(files), encodedFeatures,
            Array.AsReadOnly(witness), budget.RetainedHeapBytes);
    }

    internal static ArchiveWriteManifest Manifest(ArchiveWriteProfile profile, CabWriteCatalog catalog, CancellationToken ct)
    {
        long manifestBytes = catalog.Features.Length + catalog.Files.Sum(file => 128L + file.Metadata.Length);
        ArchiveWriteBudget.Reserve(catalog.RetainedHeapBytes, manifestBytes,
            ArchiveCabBudget.MaxWorkerRetainedBytes);
        var members = new ArchiveManifestMember[catalog.Files.Count];
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < members.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = catalog.Files[i];
            int occurrence = occurrences.GetValueOrDefault(file.Name);
            occurrences[file.Name] = occurrence + 1;
            members[i] = new ArchiveManifestMember(file.Name, ArchiveMemberType.File, occurrence,
                file.Length, file.Sha256, file.Metadata);
        }
        return new ArchiveWriteManifest(profile, members, catalog.Features);
    }

    private static void Refuse(CabFinding? finding)
    {
        if (finding is not { } issue) return;
        throw new ArchiveWriteException(CabRules.WireReason(issue.Rule), CabRules.Text(issue.Rule));
    }

    /// <summary>One forward cache survives the whole table or data phase, including across file and folder boundaries.</summary>
    private sealed class ForwardCabSource(Stream source, long length, CancellationToken ct) : ICabSource
    {
        private readonly byte[] buffer = new byte[CabFormat.ReadBufferBytes];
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
                    source.Position = offset;
                    start = offset;
                    int refill = (int)Math.Min(buffer.Length, length - offset);
                    source.ReadExactly(buffer.AsSpan(0, refill));
                    end = start + refill;
                }
                int take = Math.Min(destination.Length, (int)(end - offset));
                buffer.AsSpan((int)(offset - start), take).CopyTo(destination);
                destination = destination[take..];
                offset += take;
            }
        }
    }

    private sealed class StrictCabBlockSource(ICabSource source, CabFolderEntry folder, byte dataReserve,
        long end, IncrementalHash hash, CancellationToken ct) : ICabBlockSource
    {
        private long at = folder.CoffCabStart;
        private int blocks;
        internal bool AtEnd => blocks == folder.CCFData;
        internal long PhysicalBytes => at - folder.CoffCabStart;
        internal int BlocksWithoutChecksum { get; private set; }
        internal int IncorrectZeroChecksums { get; private set; }

        public bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check)
        {
            cbData = cbUncomp = 0;
            check = default;
            if (AtEnd) return false;
            ct.ThrowIfCancellationRequested();
            int headerBytes = CabFormat.DataHeaderBytes + dataReserve;
            if (headerBytes > end - at) throw new InvalidDataException(CabTexts.RunError);
            Span<byte> header = stackalloc byte[CabFormat.DataHeaderBytes + CabFormat.MaxDataReserve];
            source.ReadExactly(at, header[..headerBytes]);
            var block = CabBlockHeader.Read(header);
            int recordBytes = headerBytes + block.Packed;
            if (recordBytes > end - at || block.Packed > payload.Length)
                throw new InvalidDataException(CabTexts.RunError);
            source.ReadExactly(at + headerBytes, payload[..block.Packed]);
            hash.AppendData(header[..headerBytes]);
            hash.AppendData(payload[..block.Packed]);
            uint recomputed = CabChecksum.Compute(header.Slice(4, headerBytes - 4), payload[..block.Packed]);
            if (block.Checksum == 0)
            {
                BlocksWithoutChecksum++;
                if (recomputed != 0) IncorrectZeroChecksums++;
            }
            check = block.Checksum == 0 ? CabBlockCheck.NotSupplied
                : block.Checksum == recomputed ? CabBlockCheck.Matches : CabBlockCheck.Mismatch;
            cbData = block.Packed;
            cbUncomp = block.Plain;
            at += recordBytes;
            blocks++;
            return true;
        }
    }
}
