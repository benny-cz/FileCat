using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.State;
using FileCat.Platform.Windows.Elevation;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>A durable journal of one in-place save: target identity, length, and original/replacement ranges.</summary>
/// <param name="WrittenRanges">Ranges the save recorded as written and flushed before it stopped (the next may be partial).</param>
public sealed record HexRecoveryRecord(string JournalPath, string TargetPath, FileIdentity Identity,
    long Length, IReadOnlyList<HexPatchRange> Ranges, int WrittenRanges, DateTime CreatedUtc)
{
    public ImmutableArray<HexContentContributor> Contributors { get; init; } = [HexContentContributor.Unknown];
    public ImmutableArray<HexContentContributor> JournalInputs { get; init; } = [HexContentContributor.Unknown];
    internal (long Length, string Sha256)? JournalRevision { get; init; }
    internal string? ProtectionProblem => new HexSaveSnapshot([], Contributors).UnprotectedOutputProblem("Recovery") ??
        new HexSaveSnapshot([], JournalInputs).UnprotectedOutputProblem("Recovery");
}

/// <summary>What the target holds now, compared with a journal. <see cref="Blocker"/> is set when recovery is unsafe.</summary>
public sealed record HexRecoveryInspection(int OriginalRanges, int ReplacedRanges, int MixedRanges, string? Blocker)
{
    public bool AlreadyFinished => Blocker is null && OriginalRanges == 0 && MixedRanges == 0;
    public bool AlreadyRolledBack => Blocker is null && ReplacedRanges == 0 && MixedRanges == 0;
}

/// <summary>An in-place save stopped after its journal became durable; the journal stays for guarded recovery.</summary>
public sealed class HexSaveInterruptedException(string journalPath, string message, Exception? inner = null)
    : IOException(message, inner)
{
    public string JournalPath { get; } = journalPath;
}

/// <summary>Durable original/replacement ranges for explicit, non-atomic in-place hex saves.</summary>
public static class HexSaveJournal
{
    private static readonly byte[] Magic = "FCHXJ003"u8.ToArray(), LegacyMagic = "FCHXJ002"u8.ToArray();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public const int MaxJournalBytes = 48 * 1024 * 1024;
    private const int RangeHeaderBytes = 12;
    private const string JournalChanged = "The hex recovery journal changed since it was read. The journal is retained for review.";
    private const string JournalEncrypted = "The hex recovery journal is EFS-encrypted. The journal is retained for review.";

    /// <summary>
    /// The journals waiting in <paramref name="directory"/>; none for an administrator window or root (I655), whose hex
    /// recovery folder may be the ordinary account's: a journal names a file and the bytes to write into it.
    /// </summary>
    public static IReadOnlyList<string> Pending(string directory) => !ProcessAuthority.IsElevatedOrRoot && Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, "hex-*.fcj", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).ToArray()
        : [];

    /// <summary>
    /// Writes the overlay's ranges in place. The journal is flushed before the first target write; after that any
    /// failure raises <see cref="HexSaveInterruptedException"/> and keeps the journal. <paramref name="afterDurableStep"/>
    /// is a test hook called after each durable step (0 = journal written, n = range n written).
    /// </summary>
    public static string Save(ProtectedHexFile file, HexPatchOverlay overlay, string journalDirectory,
        Action<int>? afterDurableStep = null)
    {
        RefuseElevatedJournal();
        overlay.IncludeContributor(file.CaptureHexOrigin());
        var snapshot = overlay.FreezeForPersistence(); var ranges = snapshot.Ranges;
        bool committed = false;
        try
        {
            if (ranges.Count == 0) { committed = true; return ""; }
            file.RequireUnencryptedJournalTarget();
            snapshot.RequireUnprotectedOutput("In-place saving");
            file.ValidateForSave(ranges);
            byte[] payload = Serialize(file, snapshot);
            file.RequireUnencryptedJournalTarget();
            Directory.CreateDirectory(journalDirectory);
            string journalPath = Path.Combine(journalDirectory, "hex-" + Guid.NewGuid().ToString("N") + ".fcj");
            FileStream stream;
            try
            {
                stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough);
                try
                {
                    Span<byte> size = stackalloc byte[4];
                    BitConverter.TryWriteBytes(size, payload.Length);
                    stream.Write(size);
                    stream.Write(payload);
                    stream.Write(SHA256.HashData(payload));
                    stream.Flush(flushToDisk: true);
                }
                catch { stream.Dispose(); throw; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The target is untouched while the journal is incomplete, so there is nothing to recover.
                TryDelete(journalPath);
                throw new IOException("The recovery journal could not be written, so the file was not changed. " + ex.Message, ex);
            }
            using (stream)
            {
                try
                {
                    afterDurableStep?.Invoke(0);
                    Span<byte> progress = stackalloc byte[5];
                    for (int i = 0; i < ranges.Count; i++)
                    {
                        file.Write(ranges[i].Offset, ranges[i].Replacement);
                        file.Flush();
                        progress[0] = (byte)'P';
                        BitConverter.TryWriteBytes(progress[1..], i + 1);
                        stream.Write(progress);
                        stream.Flush(flushToDisk: true);
                        afterDurableStep?.Invoke(i + 1);
                    }
                    VerifyReadBack(file, ranges, rollback: false);
                }
                catch (Exception ex) when (ex is not HexSaveInterruptedException)
                {
                    throw new HexSaveInterruptedException(journalPath,
                        "The save stopped after the recovery journal was written: " + ex.Message, ex);
                }
            }
            committed = true;
            // The target is complete and verified; a journal that cannot be removed is harmless (recovery sees
            // every range already replaced) and is reported there.
            TryDelete(journalPath);
            return journalPath;
        }
        finally
        {
            overlay.FinishSave(committed);
        }
    }

    public static HexRecoveryRecord Read(string journalPath)
    {
        RefuseElevatedJournal();
        // Open once: a journal may be replaced or grown after a pathname size query.
        // Never let ReadAllBytes allocate from a different, unbounded file.
        using var stream = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadOpenedJournal(stream.Name, stream);
    }

    private static HexRecoveryRecord ReadOpenedJournal(string journalPath, FileStream stream)
    {
        var beforeInput = ProtectedHexFile.CaptureHexOrigin(stream.SafeFileHandle, journalPath);
        long journalSize = stream.Length;
        if (journalSize < 44 || journalSize > MaxJournalBytes + 5L * (HexPatchOverlay.MaxTouchedBytes + 1))
            throw new InvalidDataException("Invalid hex journal size.");
        var bytes = new byte[checked((int)journalSize)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Hex journal grew while being read.");
        var afterInput = ProtectedHexFile.CaptureHexOrigin(stream.SafeFileHandle, journalPath);
        int payloadLength = BitConverter.ToInt32(bytes, 0);
        if (payloadLength < 0 || payloadLength > MaxJournalBytes - 36 || bytes.Length < payloadLength + 36)
            throw new InvalidDataException("Hex journal is truncated or oversized.");
        var payload = bytes.AsSpan(4, payloadLength);
        if (!SHA256.HashData(payload).AsSpan().SequenceEqual(bytes.AsSpan(4 + payloadLength, 32)))
            throw new InvalidDataException("Hex journal checksum failed.");
        using var reader = new BinaryReader(new MemoryStream(bytes, 4, payloadLength, writable: false), Encoding.UTF8);
        byte[] magic = reader.ReadBytes(8);
        bool hasOrigin = magic.AsSpan().SequenceEqual(Magic);
        if (!hasOrigin && !magic.AsSpan().SequenceEqual(LegacyMagic)) throw new InvalidDataException("Unknown hex journal format.");
        int pathLength = reader.ReadInt32();
        if (pathLength < 1 || pathLength > 32768) throw new InvalidDataException("Invalid hex journal path.");
        string target = ReadUtf8(reader, pathLength);
        var identity = new FileIdentity(reader.ReadUInt64(), Convert.ToHexString(reader.ReadBytes(16)));
        long length = reader.ReadInt64();
        int count = reader.ReadInt32();
        if (length < 0 || count < 0 || count > HexPatchOverlay.MaxTouchedBytes)
            throw new InvalidDataException("Invalid hex journal range count.");
        var ranges = new List<HexPatchRange>(Math.Min(count, 1024));
        long lastEnd = -1;
        int total = 0;
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64();
            int size = reader.ReadInt32();
            total = checked(total + size);
            if (size <= 0 || size > HexPatchOverlay.MaxTouchedBytes || total > HexPatchOverlay.MaxTouchedBytes ||
                offset < 0 || offset < lastEnd || offset > length || size > length - offset)
                throw new InvalidDataException("Invalid or overlapping hex journal ranges.");
            var old = reader.ReadBytes(size);
            var replacement = reader.ReadBytes(size);
            if (old.Length != size || replacement.Length != size)
                throw new InvalidDataException("Truncated hex journal range.");
            ranges.Add(new HexPatchRange(offset, old, replacement));
            lastEnd = offset + size;
        }
        var contributors = hasOrigin ? ReadContributors(reader) : ImmutableArray.Create(HexContentContributor.Unknown);
        if (reader.BaseStream.Position != payloadLength) throw new InvalidDataException("Unexpected hex journal data.");
        // Progress records follow the checksum; a torn final record (crash while appending) is ignored.
        int written = 0;
        for (int at = payloadLength + 36; at + 5 <= bytes.Length && bytes[at] == (byte)'P'; at += 5)
        {
            int step = BitConverter.ToInt32(bytes, at + 1);
            if (step != written + 1 || step > ranges.Count) break;
            written = step;
        }
        return new HexRecoveryRecord(journalPath, target, identity, length, ranges, written,
            File.GetCreationTimeUtc(stream.SafeFileHandle))
        {
            Contributors = contributors,
            JournalInputs = beforeInput == afterInput ? [beforeInput] : [beforeInput, afterInput],
            JournalRevision = (journalSize, Convert.ToHexString(SHA256.HashData(bytes))),
        };
    }

    /// <summary>
    /// Compares the target with the journal without changing anything. Opens the path with full sharing, so it also
    /// works while another program reads the file; recovery itself re-verifies under the protected handle. An editor
    /// that still has the file open passes it as <paramref name="openFile"/>, which reads what the save wrote.
    /// </summary>
    public static HexRecoveryInspection Inspect(HexRecoveryRecord record, ProtectedHexFile? openFile = null)
    {
        if (record.ProtectionProblem is { } originProblem) return new(0, 0, 0, originProblem + " The journal is retained for review.");
        try
        {
            using var journal = new FileStream(record.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            RequireCurrentJournal(record, journal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(0, 0, 0, error.Message);
        }
        if (openFile is not null)
        {
            if (openFile.FileIdentity != record.Identity)
                return new HexRecoveryInspection(0, 0, 0, "A different file now has this name, so the journal no longer applies to it.");
            if (openFile.Length != record.Length)
                return new HexRecoveryInspection(0, 0, 0, "The file's length changed after the save stopped, so another program modified it.");
            if (ProtectedHexFile.JournalProtectionProblem(openFile.Handle) is { } protection)
                return new HexRecoveryInspection(0, 0, 0, protection);
            return Compare(record.Ranges, (offset, buffer) => openFile.Read(offset, buffer));
        }
        string path;
        try { path = ProtectedHexFile.LocalFullPath(record.TargetPath); }
        catch (NotSupportedException ex) { return new HexRecoveryInspection(0, 0, 0, ex.Message); }
        if (!File.Exists(path)) return new HexRecoveryInspection(0, 0, 0, "The file no longer exists at this path.");
        SafeFileHandle handle;
        try { handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (IOException ex) when (ex is not FileNotFoundException)
        {
            return new HexRecoveryInspection(0, 0, 0, "Another program holds the file (a hex editor may have it open). Close it, then look again.");
        }
        using (handle)
        {
            if (ProtectedHexFile.Identity(handle) != record.Identity)
                return new HexRecoveryInspection(0, 0, 0, "A different file now has this name, so the journal no longer applies to it.");
            if (RandomAccess.GetLength(handle) != record.Length)
                return new HexRecoveryInspection(0, 0, 0, "The file's length changed after the save stopped, so another program modified it.");
            if (ProtectedHexFile.JournalProtectionProblem(handle) is { } protection)
                return new HexRecoveryInspection(0, 0, 0, protection);
            return Compare(record.Ranges, (offset, buffer) => RandomAccess.Read(handle, buffer, offset));
        }
    }

    /// <summary>
    /// Resumes (writes replacements) or rolls back (writes originals) only when the target is the journaled file and
    /// each current byte is one of the two journaled states; then flushes, reads back, and removes the journal.
    /// <paramref name="openFile"/> lets an editor that still holds the protected handle recover through it.
    /// </summary>
    public static void Recover(HexRecoveryRecord record, bool rollback, ProtectedHexFile? openFile = null,
        Action<int>? afterDurableStep = null)
    {
        RefuseElevatedJournal();
        if (record.ProtectionProblem is { } originProblem) throw new IOException(originProblem + " The journal is retained for review.");
        WorkspaceAutosaveSlot.WithShortWriterLock(RecoveryClaimPath(record.JournalPath), verify =>
        {
            verify();
            void CheckedStep(int step) { verify(); afterDurableStep?.Invoke(step); }
            using (var journal = new FileStream(record.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                RequireCurrentJournal(record, journal);
                if (OperatingSystem.IsWindows() && WindowsFileTransaction.CanEncrypt(journal.SafeFileHandle))
                {
                    using var transaction = new WindowsFileTransaction("FileCat hex journal recovery");
                    using var held = transaction.OpenExisting(WindowsFileTransaction.HeldPath(journal.SafeFileHandle),
                        NtFile.GenericRead | NtFile.Delete | NtFile.Synchronize, NtFile.ShareRead, "Hold the hex recovery journal");
                    WindowsFileTransaction.RequireOrdinaryFile(held, JournalEncrypted);
                    using var bytes = new FileStream(held, FileAccess.Read);
                    var current = ReadCurrentJournal(record, bytes);
                    // The transacted handle now owns the exact journal. Close the ordinary witness so retirement can commit.
                    journal.Dispose();
                    verify();
                    RecoverRanges(current, rollback, openFile, CheckedStep);
                    RequireCurrentJournal(record, bytes);
                    verify();
                    WindowsFileTransaction.RemoveOnClose(held);
                    bytes.Dispose();
                    transaction.Commit("Windows could not confirm removal of the reviewed hex recovery journal.");
                    return;
                }

                verify();
                RecoverRanges(ReadCurrentJournal(record, journal), rollback, openFile, CheckedStep);
                using var atName = new FileStream(record.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                RequireCurrentJournal(record, atName);
                verify();
            }
            File.Delete(record.JournalPath);
        });
    }

    private static void RequireCurrentJournal(HexRecoveryRecord record, FileStream journal)
    {
        var current = ProtectedHexFile.CaptureHexOrigin(journal.SafeFileHandle, record.JournalPath);
        if (current.Protection == HexEfsOriginState.Efs) throw new IOException(JournalEncrypted);
        if (current.Protection != HexEfsOriginState.NotEfs || current.Identity is null ||
            record.JournalInputs.Length != 1 || record.JournalInputs[0].Identity != current.Identity ||
            record.JournalRevision is not { } revision || journal.Length != revision.Length)
            throw new IOException(JournalChanged);
        try
        {
            if (ProtectedHexFile.PathIdentity(record.JournalPath)?.ToString() != current.Identity)
                throw new IOException(JournalChanged);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or NotSupportedException)
        { throw new IOException(JournalChanged, ex); }
    }

    private static HexRecoveryRecord ReadCurrentJournal(HexRecoveryRecord record, FileStream journal)
    {
        RequireCurrentJournal(record, journal);
        var current = ReadOpenedJournal(record.JournalPath, journal);
        if (current.ProtectionProblem is { } problem) throw new IOException(problem + " The journal is retained for review.");
        if (current.JournalRevision != record.JournalRevision) throw new IOException(JournalChanged);
        return current;
    }

    private static void RecoverRanges(HexRecoveryRecord record, bool rollback, ProtectedHexFile? openFile,
        Action<int>? afterDurableStep)
    {
        var owned = openFile is null ? new ProtectedHexFile(record.TargetPath) : null;
        var file = openFile ?? owned!;
        try
        {
            if (file.FileIdentity != record.Identity || file.Length != record.Length)
                throw new IOException("The file at this path is not the one that was being saved, or its length changed. Automatic recovery is blocked.");
            file.RequireUnencryptedJournalTarget();
            var state = Compare(record.Ranges, (offset, buffer) => file.Read(offset, buffer));
            if (state.Blocker is not null) throw new IOException(state.Blocker);
            for (int i = 0; i < record.Ranges.Count; i++)
            {
                var range = record.Ranges[i];
                file.Write(range.Offset, rollback ? range.Original : range.Replacement);
                file.Flush();
                afterDurableStep?.Invoke(i + 1);
            }
            VerifyReadBack(file, record.Ranges, rollback);
        }
        finally { owned?.Dispose(); }
    }

    /// <summary>Removes a journal without touching its target (the user accepts the file as it is).</summary>
    public static void Discard(HexRecoveryRecord record)
    {
        RefuseElevatedJournal();
        if (record.ProtectionProblem is { } problem) throw new IOException(problem + " The journal is retained for review.");
        WorkspaceAutosaveSlot.WithShortWriterLock(RecoveryClaimPath(record.JournalPath), verify =>
        {
            verify();
            using var journal = new FileStream(record.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            _ = ReadCurrentJournal(record, journal);
            if (OperatingSystem.IsWindows() && WindowsFileTransaction.CanEncrypt(journal.SafeFileHandle))
            {
                using var transaction = new WindowsFileTransaction("FileCat hex journal discard");
                using var held = transaction.OpenExisting(WindowsFileTransaction.HeldPath(journal.SafeFileHandle),
                    NtFile.GenericRead | NtFile.Delete | NtFile.Synchronize, NtFile.ShareRead, "Hold the hex recovery journal");
                WindowsFileTransaction.RequireOrdinaryFile(held, JournalEncrypted);
                using var bytes = new FileStream(held, FileAccess.Read);
                _ = ReadCurrentJournal(record, bytes);
                verify();
                journal.Dispose();
                WindowsFileTransaction.RemoveOnClose(held);
                bytes.Dispose();
                transaction.Commit("Windows could not confirm removal of the reviewed hex recovery journal.");
                return;
            }
            // A non-transactional volume keeps the cooperative claim and rechecks the pathname before deletion.
            // A changed journal is retained instead of deleting a different review's evidence.
            verify();
            journal.Dispose();
            File.Delete(record.JournalPath);
        });
    }

    private static string RecoveryClaimPath(string journalPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(journalPath))!, ".hex-recovery");

    private static void RefuseElevatedJournal()
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw new IOException($"FileCat does not save or apply user-profile hex recovery while running {ProcessAuthority.RunningAs}. " +
                $"{ProcessAuthority.UsualProcessAdvice}.");
    }

    private static HexRecoveryInspection Compare(IReadOnlyList<HexPatchRange> ranges, Func<long, byte[], int> read)
    {
        int original = 0, replaced = 0, mixed = 0;
        foreach (var range in ranges)
        {
            var current = new byte[range.Original.Length];
            if (read(range.Offset, current) != current.Length)
                return new HexRecoveryInspection(original, replaced, mixed, "The file could not be read completely.");
            bool isOriginal = true, isReplacement = true;
            for (int i = 0; i < current.Length; i++)
            {
                bool o = current[i] == range.Original[i], r = current[i] == range.Replacement[i];
                if (!o && !r)
                    return new HexRecoveryInspection(original, replaced, mixed,
                        $"The byte at 0x{range.Offset + i:X} is neither the original nor the saved value, so another program changed the file. Automatic recovery is blocked.");
                isOriginal &= o;
                isReplacement &= r;
            }
            if (isReplacement && !isOriginal) replaced++;
            else if (isOriginal) original++;
            else mixed++;
        }
        return new HexRecoveryInspection(original, replaced, mixed, null);
    }

    private static void VerifyReadBack(ProtectedHexFile file, IReadOnlyList<HexPatchRange> ranges, bool rollback)
    {
        file.RequireUnencryptedJournalTarget();
        foreach (var range in ranges)
        {
            var expected = rollback ? range.Original : range.Replacement;
            var actual = new byte[expected.Length];
            if (file.Read(range.Offset, actual) != actual.Length || !actual.AsSpan().SequenceEqual(expected))
                throw new IOException($"Written bytes at 0x{range.Offset:X} read back differently.");
        }
        file.RequireUnencryptedJournalTarget();
    }

    private static void TryDelete(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Delete(path); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Antivirus scanners briefly hold newly written files.
                if (attempt >= 4) return;
                Thread.Sleep(50 << attempt);
            }
        }
    }

    private static byte[] Serialize(ProtectedHexFile file, HexSaveSnapshot snapshot)
    {
        var ranges = snapshot.Ranges;
        var path = EncodeUtf8(file.LocalPath!);
        if (path.Length is < 1 or > 32768) throw new IOException("The target name exceeds the recovery journal's path limit.");
        byte[] provenance = WriteContributors(snapshot.Contributors);
        long estimate = 8 + 4 + path.Length + 8 + 16 + 8 + 4 + 36L + ranges.Sum(r => RangeHeaderBytes + 2L * r.Original.Length) + provenance.Length;
        if (estimate > MaxJournalBytes)
            throw new IOException($"These edits change too many scattered bytes for the {MaxJournalBytes / (1024 * 1024)} MiB recovery journal, so nothing was written. Use Save As or Export patch instead.");
        using var stream = new MemoryStream((int)estimate);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(path.Length);
        writer.Write(path);
        writer.Write(file.FileIdentity.VolumeSerial);
        writer.Write(Convert.FromHexString(file.FileIdentity.FileId));
        writer.Write(file.Length);
        writer.Write(ranges.Count);
        foreach (var range in ranges)
        {
            writer.Write(range.Offset);
            writer.Write(range.Original.Length);
            writer.Write(range.Original);
            writer.Write(range.Replacement);
        }
        writer.Write(provenance);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] WriteContributors(ImmutableArray<HexContentContributor> contributors)
    {
        if (contributors.IsDefaultOrEmpty || contributors.Length > HexPatchOverlay.MaxContributors) throw new IOException("The recovery input provenance is incomplete or over its limit.");
        using var bytes = new MemoryStream(); using var writer = new BinaryWriter(bytes, Utf8, leaveOpen: true);
        writer.Write(contributors.Length);
        foreach (var contributor in contributors)
        {
            if (contributor.Protection != HexEfsOriginState.NotEfs || string.IsNullOrEmpty(contributor.InputPath) || contributor.InputPath.Length > 32768 ||
                string.IsNullOrEmpty(contributor.Identity) || contributor.Identity.Length > 256) throw new IOException("The recovery input provenance is unqualified.");
            byte[] path = EncodeUtf8(contributor.InputPath), identity = EncodeUtf8(contributor.Identity);
            if (bytes.Length + 9L + path.Length + identity.Length > HexPatchOverlay.MaxContributorBytes) throw new IOException("The recovery input provenance exceeds its byte limit.");
            writer.Write(path.Length); writer.Write(path); writer.Write(identity.Length); writer.Write(identity); writer.Write((byte)contributor.Protection);
        }
        writer.Flush(); return bytes.ToArray();
    }

    private static ImmutableArray<HexContentContributor> ReadContributors(BinaryReader reader)
    {
        long start = reader.BaseStream.Position;
        int count = reader.ReadInt32();
        if (count is < 1 or > HexPatchOverlay.MaxContributors) throw new InvalidDataException("Invalid hex journal provenance count.");
        var result = ImmutableArray.CreateBuilder<HexContentContributor>(count);
        int managedBytes = 0;
        for (int i = 0; i < count; i++)
        {
            string path = ReadName(131072), identity = ReadName(1024);
            byte protection = reader.ReadByte();
            if (path.Length is < 1 or > 32768 || identity.Length is < 1 or > 256 || protection > (byte)HexEfsOriginState.Efs)
                throw new InvalidDataException("Invalid hex journal input provenance.");
            managedBytes = checked(managedBytes + 128 + 2 * (path.Length + identity.Length));
            if (managedBytes > HexPatchOverlay.MaxContributorBytes || reader.BaseStream.Position - start > HexPatchOverlay.MaxContributorBytes)
                throw new InvalidDataException("Oversized hex journal input provenance.");
            result.Add(new(path, identity, (HexEfsOriginState)protection));
        }
        return result.MoveToImmutable();

        string ReadName(int maximum)
        {
            int length = reader.ReadInt32();
            if (length < 1 || length > maximum || reader.BaseStream.Position - start + length > HexPatchOverlay.MaxContributorBytes)
                throw new InvalidDataException("Invalid hex journal provenance name length.");
            return ReadUtf8(reader, length);
        }
    }

    private static string ReadUtf8(BinaryReader reader, int length)
    {
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new InvalidDataException("Truncated hex journal name.");
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid UTF-8 in a hex journal name.", error); }
    }

    private static byte[] EncodeUtf8(string value)
    {
        try { return Utf8.GetBytes(value); }
        catch (EncoderFallbackException error) { throw new IOException("A file name cannot be recorded safely in the recovery journal.", error); }
    }
}
