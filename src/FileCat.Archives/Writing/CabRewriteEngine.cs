using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

/// <summary>Worker-only CAB transform. The worker derives its own plan from the strict source catalog.</summary>
internal static class CabRewriteEngine
{
    private static readonly string EmptySha256 = Convert.ToHexString(SHA256.HashData([]));

    internal static ArchiveWriteManifest Rebuild(Stream? original, string? expectedRevision, ArchiveWriteProfile profile,
        Stream stage, IReadOnlyList<ArchiveTransformEdit> edits, IReadOnlyList<ArchiveTransformAddition> additions,
        ArchiveTransformInput[] inputs, Func<int, Stream> open, CancellationToken ct,
        long retainedRequestBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(open);
        if (!stage.CanWrite || !stage.CanSeek || stage.Length != 0 || ReferenceEquals(stage, original)) throw Invalid();
        CabWriteCatalog? catalog = null;
        ArchiveAssessment? assessment = null;
        if (original is not null)
        {
            if (!original.CanRead || !original.CanSeek || expectedRevision is null) throw Invalid();
            ArchiveWritePolicy.ValidateDigest(expectedRevision);
            if (ArchiveAssessmentWorker.PhysicalDigest(original, ct) != expectedRevision) throw Changed();
            catalog = StrictCabCatalog.Read(original, expectedRevision, ct);
            assessment = new(StrictCabCatalog.Manifest(profile, catalog, ct), catalog.Revision, catalog.Length, catalog.Revision)
            { FolderWitnesses = catalog.Witnesses };
        }
        else if (expectedRevision is not null) throw Invalid();

        // The planner charges the catalog's figure from the assessment, as the parent's dry run does (W-06); anything
        // the catalog itself charged beyond that figure is added here, so the worker never charges less than it holds.
        long catalogExcess = catalog is null ? 0 : Math.Max(0, catalog.RetainedHeapBytes -
            ArchiveCabBudget.CatalogRetainedBytes(assessment!.Manifest.Members, assessment.Manifest.Features));
        var plan = ArchiveCabTransformPlan.CreateCaptured(profile, assessment, inputs, edits, additions,
            default, ct, retainedHeapBytes: checked(catalogExcess + retainedRequestBytes));
        var writer = new CabArchiveWriter(stage, plan.Header, plan.FolderEntries, plan.Entries, catalog?.Header, ct);
        writer.WriteTables();
        var grants = inputs.ToDictionary(input => input.Id);
        CabLzxEncoder? lzx = null;
        var decoders = new CabDecoderSet();
        // The first file entry of each source CAB folder, computed once (CABW W-07): the strict catalog keeps the files
        // of each CAB folder together and in folder order.
        int[] firstFiles = catalog is null ? [] : FirstFiles(catalog);
        for (int folderIndex = 0; folderIndex < plan.Folders.Count; folderIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var folder = plan.Folders[folderIndex];
            writer.BeginFolder(folderIndex);
            if (folder.Raw)
                CopyRawFolder(original!, catalog!, folder, writer, ct);
            else
            {
                using var cursor = folder.SourceFolder < 0 ? null : new SourceCursor(original!, catalog!, folder.SourceFolder,
                    firstFiles[folder.SourceFolder], firstFiles[folder.SourceFolder + 1], decoders);
                // A stored or MSZIP rewrite needs no LZX workspace. Touched LZX
                // folders share one bounded encoder, reset by BeginFolder.
                if (CabFormat.Method(folder.TypeCompress) == 3)
                    lzx ??= new CabLzxEncoder();
                var encoder = new FrameSink(writer, folder.TypeCompress, profile.CompressionLevel, lzx, ct);
                foreach (var file in folder.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var member = plan.Expected.Members[file.OutputMember];
                    string observed;
                    if (file.SourceMember >= 0)
                    {
                        if (cursor is null || !cursor.Holds(file.SourceMember))
                        {
                            // A source folder whose content was removed can leave zero-byte files, which
                            // rule 7 attaches to the last output folder: a new, synthesized or re-encoded
                            // one. Strict admission already verified their empty content; there is no
                            // source run to decode.
                            var sourceFile = catalog!.Files[file.SourceMember];
                            if (member.Length != 0 || sourceFile.Length != 0) throw Invalid();
                            observed = sourceFile.Sha256;
                        }
                        else observed = cursor.Copy(file.SourceMember, encoder, ct);
                    }
                    else
                        observed = CopyInput(grants[file.InputId], open, encoder, ct);
                    if (observed != member.Sha256) throw Changed();
                }
                cursor?.Finish(ct);
                encoder.Complete();
            }
            writer.EndFolder();
        }
        writer.Complete();
        return plan.Expected;
    }

    private static void CopyRawFolder(Stream original, CabWriteCatalog catalog, CabOutputFolder planned,
        CabArchiveWriter writer, CancellationToken ct)
    {
        int index = planned.SourceFolder;
        var folder = catalog.Header.Folders[index];
        var witness = catalog.Witnesses[index];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("FCCABW1"u8);
        Span<byte> identity = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.TypeCompress);
        BinaryPrimitives.WriteUInt16LittleEndian(identity[2..], folder.CCFData);
        hash.AppendData(identity);
        hash.AppendData(folder.Reserve.Span);
        long at = folder.CoffCabStart;
        var record = new byte[CabFormat.DataHeaderBytes + CabFormat.MaxDataReserve + CabFormat.MaxReadBlock];
        for (int block = 0; block < folder.CCFData; block++)
        {
            ct.ThrowIfCancellationRequested();
            int headerLength = CabFormat.DataHeaderBytes + catalog.Header.CbCFData;
            original.Position = at;
            ReadSource(original, record.AsSpan(0, headerLength));
            int packed = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(4));
            int length = checked(headerLength + packed);
            if (packed == 0 || length > record.Length || at + length > original.Length) throw Changed();
            ReadSource(original, record.AsSpan(headerLength, packed));
            hash.AppendData(record.AsSpan(0, length));
            writer.WriteRawRecord(record.AsSpan(0, length));
            at += length;
        }
        if (at - folder.CoffCabStart != witness.RunBytes ||
            Convert.ToHexString(hash.GetHashAndReset()) != witness.Sha256) throw Changed();
    }

    private static int[] FirstFiles(CabWriteCatalog catalog)
    {
        var first = new int[catalog.Header.Folders.Count + 1];
        foreach (var entry in catalog.Header.Files)
            if (entry.IFolder < catalog.Header.Folders.Count) first[entry.IFolder + 1]++;
        for (int i = 0; i < catalog.Header.Folders.Count; i++) first[i + 1] += first[i];
        return first;
    }

    /// <summary>
    /// Reads source bytes in step 4. The source was proven equal to the assessed revision in step 1; a source that ends
    /// early now has changed since (plan §5.7.3 step 4, CABW-Q5): <c>SourceChanged</c>, not a failed worker.
    /// </summary>
    private static void ReadSource(Stream original, Span<byte> bytes)
    {
        try { original.ReadExactly(bytes); }
        catch (EndOfStreamException) { throw Changed(); }
    }

    private static string CopyInput(ArchiveTransformInput input, Func<int, Stream> open,
        FrameSink encoder, CancellationToken ct)
    {
        using var source = open(input.Id);
        if (!source.CanRead || source.CanSeek && source.Length != input.Length) throw Changed();
        if (input.Length == 0)
        {
            if (source.ReadByte() != -1 || input.Sha256 != EmptySha256) throw Changed();
            return EmptySha256;
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[ArchiveIoAuthority.MaximumReadBytes];
        for (long left = input.Length; left > 0;)
        {
            ct.ThrowIfCancellationRequested();
            int count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (count == 0) throw Changed();
            hash.AppendData(buffer.AsSpan(0, count));
            encoder.Append(buffer.AsSpan(0, count));
            left -= count;
        }
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        if (digest != input.Sha256) throw Changed();
        return digest;
    }

    private sealed class FrameSink
    {
        private readonly CabArchiveWriter writer;
        private readonly ushort method;
        private readonly int level;
        private readonly CabLzxEncoder? lzx;
        private readonly CancellationToken ct;
        private readonly byte[] frame;
        private readonly byte[] payload = new byte[CabMszipEncoder.MaxBlock];
        private int filled;

        internal FrameSink(CabArchiveWriter writer, ushort method, int level, CabLzxEncoder? lzx, CancellationToken ct)
        {
            this.writer = writer; this.method = method; this.level = level; this.lzx = lzx; this.ct = ct;
            frame = new byte[CabFormat.Method(method) == 3 ? CabLzxEncoder.UnitFrames * CabFormat.FrameBytes : CabFormat.FrameBytes];
            if (CabFormat.Method(method) == 3) lzx!.BeginFolder(CabFormat.Window(method), (CabLzxLevel)level);
        }

        internal void Append(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                int take = Math.Min(bytes.Length, frame.Length - filled);
                bytes[..take].CopyTo(frame.AsSpan(filled));
                filled += take;
                bytes = bytes[take..];
                if (filled == frame.Length) Flush();
            }
        }

        internal void Complete()
        {
            if (filled != 0) Flush();
            if (CabFormat.Method(method) == 3)
                lzx!.Finish((data, plain) => writer.WriteBlock(data.Span, plain), ct);
        }

        private void Flush()
        {
            switch (CabFormat.Method(method))
            {
                case 0: writer.WriteBlock(frame.AsSpan(0, filled), filled); break;
                case 1:
                    int packed = CabMszipEncoder.EncodeFrame(frame.AsSpan(0, filled), level, payload);
                    writer.WriteBlock(payload.AsSpan(0, packed), filled);
                    break;
                case 3:
                    lzx!.EncodeUnit(frame.AsSpan(0, filled), (data, plain) => writer.WriteBlock(data.Span, plain), ct);
                    break;
                default:
                    throw new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature,
                        "Encoding this CAB compression method is not available.");
            }
            filled = 0;
        }
    }

    private sealed class SourceCursor : IDisposable
    {
        private readonly CabWriteCatalog catalog;
        private readonly int first, last;
        private readonly CabPhysicalBlockSource blocks;
        private readonly CabFolderDecoder decoder;
        private readonly byte[] frame = new byte[CabFormat.FrameBytes];
        private int file, at, available;

        internal SourceCursor(Stream original, CabWriteCatalog catalog, int folderIndex, int first, int last, CabDecoderSet decoders)
        {
            this.catalog = catalog;
            var folder = catalog.Header.Folders[folderIndex];
            this.first = first;
            this.last = last;
            file = first;
            blocks = new(new SeekSource(original), folder, catalog.Header.CbCFData,
                folder.CoffCabStart + catalog.Witnesses[folderIndex].RunBytes);
            decoder = new(folder.TypeCompress, blocks, folderIndex + 1, reuse: decoders);
        }

        internal bool Holds(int sourceMember) => sourceMember >= first && sourceMember < last;

        internal string Copy(int sourceMember, FrameSink sink, CancellationToken ct)
        {
            if (sourceMember < file || sourceMember >= last) throw Invalid();
            while (file < sourceMember) Skip(catalog.Files[file++].Length, ct);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Consume(catalog.Files[file].Length, span => { hash.AppendData(span); sink.Append(span); }, ct);
            file++;
            string digest = Convert.ToHexString(hash.GetHashAndReset());
            if (digest != catalog.Files[sourceMember].Sha256) throw Changed();
            return digest;
        }

        internal void Finish(CancellationToken ct)
        {
            while (file < last) Skip(catalog.Files[file++].Length, ct);
            if (at != available || NextBlock() != 0 || !blocks.AtEnd)
                throw Changed();
        }

        private void Skip(long length, CancellationToken ct) => Consume(length, _ => { }, ct);

        private delegate void ConsumeSpan(ReadOnlySpan<byte> bytes);

        private void Consume(long length, ConsumeSpan consume, CancellationToken ct)
        {
            for (long left = length; left > 0;)
            {
                ct.ThrowIfCancellationRequested();
                if (at == available)
                {
                    available = NextBlock();
                    at = 0;
                    if (available == 0) throw Changed();
                }
                int take = (int)Math.Min(left, available - at);
                consume(frame.AsSpan(at, take));
                at += take;
                left -= take;
            }
        }

        /// <summary>
        /// The next block of the source CAB folder. Step 1 decoded the same records without damage, so damage or an early
        /// end now means the source changed since (plan §5.7.3 step 4, CABW-Q5): <c>SourceChanged</c>.
        /// </summary>
        private int NextBlock()
        {
            try { return decoder.ReadBlock(frame); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { throw Changed(); }
        }

        public void Dispose() => decoder.Dispose();
    }

    private sealed class SeekSource(Stream source) : ICabSource
    {
        public long Length => source.Length;

        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > Length || destination.Length > Length - offset) throw new EndOfStreamException();
            source.Position = offset;
            source.ReadExactly(destination);
        }
    }

    private static ArchiveWriteException Invalid() => new(ArchiveWriteReason.InvalidRequest, "The CAB transform request is invalid.");
    private static ArchiveWriteException Changed() => new(ArchiveWriteReason.SourceChanged, "The reviewed CAB source or input changed.");
}
