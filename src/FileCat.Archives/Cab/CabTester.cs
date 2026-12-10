using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Jobs;

namespace FileCat.Archives.Cab;

internal static class CabTester
{
    internal const int MaxDetailLines = 200; // C-CAB-TEST-LINES
    private readonly record struct MemberDetail(int Index, bool Unsupported, string Detail);
    private readonly record struct FolderDetail(int Number, string Detail);

    internal static ArchiveTestReport Run(string path, ICabFileAccess files, IProgress<long>? progress, CancellationToken ct,
        bool canWrite = false)
    {
        using var reader = CabReader.Open(path, files, ct);
        if (reader.CoveredBy is { } covering)
        {
            _ = reader.Rediscover();
            return new(0, 0, 0, 0, 0, covering, []) { Volumes = reader.TestVolumes };
        }

        var layout = reader.Layout;
        var groups = new List<int>?[layout.FolderCount];
        int passed = 0, decodedOnly = 0, damaged = 0, notChecked = 0, unavailable = 0, eligibleDetails = 0;
        long progressBytes = 0, oversized = 0;
        bool archiveError = layout.TableDamage.Length != 0 || reader.IncompleteReason is not null;
        // The strict catalog's last level is decoding: a block that holds bytes its compression does not use, met
        // before any damage, is a rule that the note for changes names (CAB-RO-17).
        bool decodingFailed = false, unusedBytes = false;
        var memberDetails = new PriorityQueue<MemberDetail, int>();
        var folderDetails = new List<FolderDetail>(MaxDetailLines);
        // A CAB folder with a set-unavailable member: the missing part of the set that its decoding meets is that
        // member's failure (CAB-E-SET), not data that belongs to no file.
        var setOwned = new bool[layout.FolderCount];
        for (int i = 0; i < layout.Members.Length; i++)
        {
            if (i % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var member = layout.Members[i];
            if (member.SetUnavailable)
            {
                FailMember(i, CabTexts.SetError);
                if (member.Folder is { } owner) setOwned[owner.Number] = true;
            }
            else if (member.Folder is null) FailMember(i, CabTexts.RangeError);
            else (groups[member.Folder.Number] ??= []).Add(i);
        }

        byte[] frame = new byte[CabFormat.FrameBytes];
        var decoders = new CabDecoderSet();
        foreach (var folder in layout.Folders)
        {
            ct.ThrowIfCancellationRequested();
            if (folder.MissingStart) continue;
            var members = groups[folder.Number] ?? [];
            ushort method = folder.Compression;
            // A CAB folder whose method FileCat does not decode is still walked (D-R13): its records' sizes, runs and
            // checksums are checked, the sum of their uncompressed sizes is its extent, and every file range is checked
            // against that extent. Its files with bytes stay not checked (CAB-T-05) unless damage or the range fails them.
            string? unsupported = null;
            try { _ = CabFolderDecoder.CheckMethod(method); }
            catch (InvalidDataException) { unsupported = CabTexts.Method(method); }
            // A CAB folder without data records (and without a part in a missing cabinet) decodes nothing: only its
            // members' ranges are checked, without allocating a decoder's window for it.
            bool hasRecords = folder.MissingEnd || folder.Runs.Any(run => run.CCFData != 0);
            if (!hasRecords && members.Count == 0) continue;
            members.Sort((a, b) => End(a).CompareTo(End(b)));
            int next = 0, withoutChecksum = 0, declaredFrame = 0;
            long produced = 0, lastUncheckedEnd = 0;
            int fdi = CabFormat.FdiBlockLimit(method);
            bool sharedHistory = CabFormat.Method(method) != 0;
            var blocks = new CabSetBlocks(folder, ct.ThrowIfCancellationRequested, (_, plain, _, _) => declaredFrame = plain);
            using var decoder = !hasRecords ? null
                : unsupported is null ? new CabFolderDecoder(method, blocks, folder.Number + 1, reuse: decoders)
                : CabFolderDecoder.Walk(blocks, folder.Number + 1, decoders);
            InvalidDataException? damage = null;
            bool padPending = false;
            CheckCompleteMembers();
            while (decoder is not null)
            {
                ct.ThrowIfCancellationRequested();
                declaredFrame = 0;
                int count;
                try { count = decoder.ReadBlock(frame); }
                catch (InvalidDataException error) { damage = error; break; }
                if (count == 0) break;
                // As StrictCabCatalog: only the padding byte of an odd LZX block that ends its CAB folder may stay unused.
                bool unused = decoder.LastConsumed != decoder.LastPayloadLength;
                unusedBytes |= padPending && !decodingFailed;
                padPending = unused && decoder.PadPending && decoder.LastConsumed + 1 == decoder.LastPayloadLength;
                unusedBytes |= unused && !padPending && !decodingFailed;
                produced = checked(produced + count);
                if (unsupported is null)
                {
                    // Progress counts decoded bytes; a walked block decodes nothing.
                    progressBytes = checked(progressBytes + count);
                    progress?.Report(progressBytes);
                }
                if (decoder.LastPayloadLength > fdi) oversized++;
                if (decoder.BlocksWithoutChecksum != withoutChecksum)
                {
                    withoutChecksum = decoder.BlocksWithoutChecksum;
                    lastUncheckedEnd = produced;
                }
                CheckCompleteMembers();
            }
            if (damage is not null)
            {
                unusedBytes |= padPending && !decodingFailed;
                decodingFailed = true;
            }
            bool ownsDamage = false;
            long lastAffected = declaredFrame == 0 ? long.MaxValue : checked(produced + declaredFrame);
            for (; next < members.Count; next++)
            {
                int index = members[next];
                var entry = layout.Members[index].Entry;
                ownsDamage |= entry.CbFile != 0 && entry.UoffFolderStart < lastAffected;
                FailMember(index, damage?.Message ?? CabTexts.RangeError);
            }
            ownsDamage |= setOwned[folder.Number] && damage?.Message == CabTexts.SetError;
            if (damage is not null && !ownsDamage && (reader.IncompleteReason is null || damage.Message != CabTexts.SetError))
            {
                archiveError = true;
                eligibleDetails++;
                if (folderDetails.Count < MaxDetailLines) folderDetails.Add(new(folder.Number + 1, damage.Message));
            }

            void CheckCompleteMembers()
            {
                while (next < members.Count && End(members[next]) <= produced)
                {
                    int index = members[next++];
                    var entry = layout.Members[index].Entry;
                    if (entry.CbFile == 0) passed++;
                    else if (unsupported is not null)
                    {
                        notChecked++;
                        Keep(index, unsupported: true, unsupported);
                    }
                    else if (lastUncheckedEnd == 0 || !sharedHistory && entry.UoffFolderStart >= lastUncheckedEnd) passed++;
                    else decodedOnly++;
                }
            }
        }

        string archive = CabTexts.ShortName(Path.GetFileName(path));
        var lines = new List<ArchiveTestLine>();
        int filesCount = layout.Members.Length;
        if (filesCount == 0 && !archiveError) Info(CabTexts.TestEmpty(archive));
        if (passed != 0) Info(CabTexts.TestPassed(archive, passed, filesCount));
        if (decodedOnly != 0) lines.Add(new(IssueSeverity.Warning, null, CabTexts.TestWithoutChecksum(archive, decodedOnly)));
        var selected = memberDetails.UnorderedItems.Select(item => item.Element).OrderBy(detail => detail.Index).ToArray();
        foreach (var detail in selected.Where(detail => !detail.Unsupported))
        {
            string raw = Name(detail.Index);
            lines.Add(new(IssueSeverity.Error, raw, ArchiveTestTexts.SourceFailed(raw, detail.Detail)));
        }
        int shownFolders = Math.Min(folderDetails.Count, MaxDetailLines - selected.Length);
        for (int i = 0; i < shownFolders; i++)
        {
            var detail = folderDetails[i];
            lines.Add(new(IssueSeverity.Error, null, CabTexts.TestFolderDamage(archive, detail.Number, detail.Detail)));
        }
        foreach (string table in layout.TableDamage) lines.Add(new(IssueSeverity.Error, null, CabTexts.TestTableDamage(archive, table)));
        foreach (var detail in selected.Where(detail => detail.Unsupported))
        {
            string raw = Name(detail.Index);
            lines.Add(new(IssueSeverity.Warning, raw, CabTexts.TestUnsupported(CabTexts.ShortName(raw), detail.Detail)));
        }
        if (oversized != 0) Info(CabTexts.TestOversize(archive, oversized));
        if (reader.IncompleteReason is { } reason) lines.Add(new(IssueSeverity.Error, null, CabTexts.TestIncomplete(archive, reason, unavailable)));
        if (reader.Signed) Info(CabTexts.TestSigned(archive));
        if (canWrite && !reader.IsSet)
        {
            var volume = reader.PrimaryVolume;
            var source = new CabStreamSource(volume.Stream);
            var finding = CabRules.ClassifyHeader(volume.Header, source.Length) ??
                CabRules.ClassifyBlocks(source, volume.Header, ct, out _) ??
                // The strict catalog's decoding level: unused bytes met first (CAB-RO-17), or damage, which the strict
                // rules refuse as an inconsistent cabinet: its note is the fixed sentence (UI_TEXT §8.3, CAB-T-11).
                (unusedBytes ? new CabFinding(CabRefusal.UnusedBlockBytes, -1, -1)
                    : decodingFailed ? new CabFinding(CabRefusal.InvalidArchive, -1, -1) : (CabFinding?)null);
            if (finding is { } refusal)
                Info(CabTexts.TestRefusal(refusal.Rule is CabRefusal.InvalidArchive or CabRefusal.InvalidHeader
                    ? "FileCat does not change this cabinet, because of the damage reported above."
                    : CabRules.Text(refusal.Rule)));
        }
        int omitted = eligibleDetails - selected.Length - shownFolders;
        if (omitted > 0) Info(CabTexts.TestOmitted(omitted));
        _ = reader.Rediscover();
        return new(filesCount, passed, decodedOnly, damaged, notChecked, null, lines, archiveError) { Volumes = reader.TestVolumes };

        long End(int index)
        {
            var entry = layout.Members[index].Entry;
            return (long)entry.UoffFolderStart + entry.CbFile;
        }

        string Name(int index)
        {
            var entry = layout.Members[index].Entry;
            return CabNames.Decode(entry.NameBytes.Span, entry.Attribs, out _, out _);
        }

        void FailMember(int index, string error)
        {
            if (reader.IncompleteReason is not null && error == CabTexts.SetError) { notChecked++; unavailable++; }
            else { damaged++; Keep(index, unsupported: false, error); }
        }

        void Keep(int index, bool unsupported, string detail)
        {
            eligibleDetails++;
            if (memberDetails.Count < MaxDetailLines) memberDetails.Enqueue(new(index, unsupported, detail), -index);
            else if (memberDetails.TryPeek(out _, out int last) && -index > last)
                memberDetails.EnqueueDequeue(new(index, unsupported, detail), -index);
        }

        void Info(string text) => lines.Add(new(IssueSeverity.Info, null, text));
    }
}
