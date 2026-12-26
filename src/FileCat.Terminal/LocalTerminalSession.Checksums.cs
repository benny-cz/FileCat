using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Checksums (H): the marked files, or the focused one, hashed from a held no-follow handle and refused if they changed
/// since they were listed. Typing or pasting an expected value compares it with every row. Verify (V) checks a focused
/// checksum manifest (SHA256SUMS, *.sha256, *.md5, *.sfv…) as a read-only job in Operations.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class HashFile(string path, string display, long size, long modified)
    {
        internal string Path { get; } = path;
        internal string Display { get; } = display;
        internal long Size { get; } = size;
        internal long Modified { get; } = modified;
        internal IReadOnlyDictionary<ChecksumKind, string>? Hashes;
        internal LocalizedText? Problem;
    }

    private sealed class HashRun(IReadOnlyList<HashFile> files, ChecksumKind[] kinds, LocalizedText? skipped)
    {
        internal IReadOnlyList<HashFile> Files { get; } = files;
        internal ChecksumKind[] Kinds { get; } = kinds;
        internal LocalizedText? Skipped { get; } = skipped;
        internal CancellationTokenSource Stop { get; } = new();
        internal int Current;
        internal long CurrentBytes;
        internal volatile bool Finished;
        internal int Offset;
        internal Timer? Refresh;
        // The picked hash (M-50), counted over the values shown so far: Up/Down move it and F5 copies it.
        internal int Pick;
        internal bool FollowPick;
    }

    /// <summary>The outcome of the last F5 copy, in place of the verdict until the next key. Evidence already (H-17): the
    /// clipboard's report escapes a refusal and a failure once, and the row draws it as it is.</summary>
    private LocalizedText? _hashMessage;

    /// <summary>How many hashes the page shows so far: Up and Down move the pick among them (M-50).</summary>
    private static int HashValueCount(HashRun run)
    {
        int hashed = 0;
        lock (run)
            foreach (var file in run.Files)
                if (file.Problem is null && file.Hashes is not null) hashed++;
        return hashed * run.Kinds.Length;
    }

    /// <summary>The picked hash as the page shows it, its kind's name with it; a pick past the end is the last one.</summary>
    private static (string Kind, string Value)? PickedHash(HashRun run)
    {
        lock (run)
        {
            int index = 0, pick = Math.Max(0, run.Pick);
            (string Kind, string Value)? last = null;
            foreach (var file in run.Files)
            {
                if (file.Problem is not null || file.Hashes is not { } hashes) continue;
                if (pick < index + run.Kinds.Length)
                {
                    var kind = run.Kinds[pick - index];
                    return (Checksums.Name(kind), hashes[kind]);
                }
                index += run.Kinds.Length;
                last = (Checksums.Name(run.Kinds[^1]), hashes[run.Kinds[^1]]);
            }
            return last;
        }
    }

    /// <summary>F5: the picked hash goes to the system clipboard, exactly as the page shows it (M-50).</summary>
    private void CopyPickedHash(HashRun run)
    {
        if (PickedHash(run) is not { } picked) { _hashMessage = OperationsMsg.NoHashToCopyYetText; return; }
        CopyToSystemClipboard(CopiedText.Hash, picked.Value, TerminalText.Evidence, message => _hashMessage = message, picked.Kind);
    }

    /// <summary>
    /// The most files one Checksums page takes (M-70), as Bulk Rename caps its rows: a larger set is refused at once, before
    /// any of it is read.
    /// </summary>
    private const int MaxHashFiles = 10_000;

    /// <summary>What a hash row's label has behind its verdict, "MATCH SHA-256 ": the kind's name in seven cells between two spaces.</summary>
    private const int HashNameWidth = 9;

    private static readonly ChecksumKind[] DefaultHashKinds = [ChecksumKind.Sha256];
    // Every kind a pasted value can name, SHA-384 included (M-51): the verdict sends a pasted SHA-384 value here.
    private static readonly ChecksumKind[] AllHashKinds =
        [ChecksumKind.Crc32, ChecksumKind.Md5, ChecksumKind.Sha1, ChecksumKind.Sha256, ChecksumKind.Sha384, ChecksumKind.Sha512];
    private HashRun? _hashes;
    private readonly TerminalTextField _hashField = new();

    private void OpenChecksums(ChecksumKind[]? kinds = null)
    {
        if (RefuseInArchive()) return;
        var refused = OperationsMsg.OpenOrdinaryLocalFolderToHashText;
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } location) { _status = refused; return; }
        if (Active.MarkedCount > MaxHashFiles)
        {
            _status = Fmt.Clauses(OperationsMsg.HashAtMostFilesText(MaxHashFiles), OperationsMsg.ItemsAreMarkedText(Active.MarkedCount));
            return;
        }
        var files = new List<HashFile>();
        int folders = 0, links = 0;
        foreach (var item in Active.GetSelection(includeHiddenMarks: false))
        {
            if (item.Kind != EntryKind.File) { folders++; continue; }
            if (item.Flags.HasFlag(EntryFlags.Link)) { links++; continue; }
            files.Add(new HashFile(Path.Join(item.Parent.Path, item.Name), item.Name, item.Size, item.Modified));
        }
        List<LocalizedText> others = [];
        if (folders > 0) others.Add(OperationsMsg.FoldersInFoldersText(folders));
        if (links > 0) others.Add(OperationsMsg.LinksInFoldersText(links));
        var skipped = others.Count == 0 ? null : OperationsMsg.NotHashedItemsText(Fmt.List(others, ListKind.Plain));
        if (files.Count == 0) { _status = Fmt.Sentences(OperationsMsg.MarkFilesToHashText, skipped); return; }
        // The refusal stats every folder on the path: it is read off the loop, and H goes on when it comes (review round 2, #3).
        WhenPanelPathAllowed(location.Path, () => HashFiles(files, kinds, skipped), refused);
    }

    private void HashFiles(List<HashFile> files, ChecksumKind[]? kinds, LocalizedText? skipped)
    {
        if (_exitWhenIdle) { _status = OperationsMsg.OpenOrdinaryLocalFolderToHashText; return; }
        StopHashing();
        var run = _hashes = new HashRun(files, kinds ?? DefaultHashKinds, skipped);
        // A value typed for other files is not compared with these (the third review); Tab keeps it for the same files.
        _hashField.Set("");
        _hashPasteProblem = null;
        _page = Page.Checksums;
        run.Refresh = new Timer(_ => _owner.Post(() => { if (!_disposed && _hashes == run) Changed?.Invoke(); }), null, 200, 200);
        _ = Task.Factory.StartNew(() => HashAll(run), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void HashAll(HashRun run)
    {
        var buffer = new byte[1 << 20];
        try
        {
            for (int i = 0; i < run.Files.Count && !run.Stop.IsCancellationRequested; i++)
            {
                var file = run.Files[i];
                Volatile.Write(ref run.Current, i);
                Interlocked.Exchange(ref run.CurrentBytes, 0);
                try
                {
                    if (_paths.Refusal(file.Path) is { } refusal) throw Fault.New<IOException>(refusal);
                    using var source = HeldContentSource.Open(file.Path);
                    var revision = source.GetRevision() ?? throw Fault.New<IOException>(OperationsMsg.FileRevisionUnavailableText);
                    if (file.Size >= 0 && revision.Length != file.Size || file.Modified > 0 && revision.ModifiedTicks != file.Modified)
                        throw Fault.New<IOException>(OperationsMsg.ItChangedSinceItListedRefreshText);
                    lock (run) file.Hashes = Hash(source, run.Kinds, buffer, run);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                { lock (run) file.Problem = ErrorText.ForPeople(ex); }
            }
        }
        finally
        {
            run.Finished = true;
            _owner.Post(() =>
            {
                run.Refresh?.Dispose();
                run.Refresh = null;
                if (!_disposed && _hashes == run) Changed?.Invoke();
            });
        }
    }

    private static Dictionary<ChecksumKind, string> Hash(IHeldContentSource source, ChecksumKind[] kinds, byte[] buffer, HashRun run)
    {
        var hashes = kinds.Where(k => k != ChecksumKind.Crc32).ToDictionary(k => k, k => IncrementalHash.CreateHash(k switch
        {
            ChecksumKind.Md5 => HashAlgorithmName.MD5,
            ChecksumKind.Sha1 => HashAlgorithmName.SHA1,
            ChecksumKind.Sha384 => HashAlgorithmName.SHA384,
            ChecksumKind.Sha512 => HashAlgorithmName.SHA512,
            _ => HashAlgorithmName.SHA256,
        }));
        bool crc = kinds.Contains(ChecksumKind.Crc32);
        uint crcValue = 0;
        try
        {
            long offset = 0;
            int read;
            while ((read = source.Read(offset, buffer)) > 0)
            {
                run.Stop.Token.ThrowIfCancellationRequested();
                foreach (var hash in hashes.Values) hash.AppendData(buffer, 0, read);
                if (crc) crcValue = Crc32.Append(crcValue, buffer.AsSpan(0, read));
                offset += read;
                Interlocked.Exchange(ref run.CurrentBytes, offset);
            }
            if (source.GetRevision() is not { } after || after.Length != offset)
                throw Fault.New<IOException>(OperationsMsg.FileChangedWhileItReadText);
            var result = hashes.ToDictionary(pair => pair.Key, pair => Convert.ToHexStringLower(pair.Value.GetHashAndReset()));
            if (crc) result[ChecksumKind.Crc32] = crcValue.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
            return result;
        }
        finally
        {
            foreach (var hash in hashes.Values) hash.Dispose();
        }
    }

    private void StopHashing()
    {
        if (_hashes is not { } run) return;
        run.Stop.Cancel();
        run.Refresh?.Dispose();
        run.Refresh = null;
    }

    private void ChecksumsKey(KeyChord key, string? text)
    {
        if (_hashes is not { } run) { _page = Page.Panels; return; }
        _hashMessage = null;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (!run.Finished) _status = OperationsMsg.HashingStoppedText;
            StopHashing();
            _page = Page.Panels;
            return;
        }
        // Tab (plain, for terminals that lose Alt) or Alt+A: every kind, or back to SHA-256.
        if (key == new KeyChord("A", KeyMods.Alt) || key == new KeyChord("Tab", KeyMods.None))
        {
            var kinds = run.Kinds.Length == 1 ? AllHashKinds : DefaultHashKinds;
            StopHashing();
            var again = run.Files.Select(file => new HashFile(file.Path, file.Display, file.Size, file.Modified)).ToArray();
            var next = _hashes = new HashRun(again, kinds, run.Skipped);
            next.Refresh = new Timer(_ => _owner.Post(() => { if (!_disposed && _hashes == next) Changed?.Invoke(); }), null, 200, 200);
            _ = Task.Factory.StartNew(() => HashAll(next), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return;
        }
        if (key == new KeyChord("F5", KeyMods.None)) { CopyPickedHash(run); return; }
        // Up/Down pick a hash once there is one (M-50), and the list follows the pick; before that they scroll.
        int count = HashValueCount(run), page = Math.Max(1, (_height - 8) / 2);
        int? step = key.Mods != KeyMods.None ? null : key.Key switch
        {
            "Down" => 1, "Up" => -1, "PageDown" => page, "PageUp" => -page, _ => null,
        };
        if (step is { } by)
        {
            if (count > 0) { run.Pick = Math.Clamp(run.Pick + by, 0, count - 1); run.FollowPick = true; }
            else run.Offset = Math.Max(0, run.Offset + (Math.Abs(by) == 1 ? by : Math.Sign(by) * Math.Max(1, _height - 8)));
            return;
        }
        // The expected value edits like every other prompt (readline keys, a real cursor).
        if (_hashField.Edit(key, text) == TerminalTextField.Result.Changed) _hashPasteProblem = null;
    }

    /// <summary>Why the last paste into the Expected field was not taken; cleared by the next edit.</summary>
    private LocalizedText? _hashPasteProblem;

    private void ChecksumsPaste(string value) => _hashPasteProblem = _hashField.PasteLine(value);

    private void DrawChecksums(TerminalFrame frame)
    {
        if (_hashes is not { } run) return;
        string kinds = string.Join(", ", run.Kinds.Select(Checksums.Name));
        frame.PutTitle(Fmt.Gap(Fmt.Gap(OperationsMsg.ChecksumsTitleText, OperationsMsg.FilesInFoldersText(run.Files.Count)), TerminalText.Code(kinds)));
        // Each file's result, copied by reference under the hashing lock; the rows are built outside it, and only the ones
        // on screen (M-70). The files above and below the window are counted, not drawn.
        var states = new (IReadOnlyDictionary<ChecksumKind, string>? Hashes, LocalizedText? Problem)[run.Files.Count];
        lock (run)
            for (int i = 0; i < states.Length; i++) states[i] = (run.Files[i].Hashes, run.Files[i].Problem);
        int done = 0, failed = 0;
        foreach (var (hashes, problem) in states)
        {
            if (hashes is not null) done++;
            if (problem is not null) failed++;
        }
        if (!run.Finished)
        {
            var current = run.Files[Math.Clamp(Volatile.Read(ref run.Current), 0, run.Files.Count - 1)];
            long bytes = Interlocked.Read(ref run.CurrentBytes);
            // The share keeps its place while it grows, and only a file that was read to its end shows 100 percent.
            TerminalLine share = current.Size <= 0 ? default : LocalizedText.Of(MessageArg.Percent(Math.Min(100, 100 * bytes / current.Size) / 100.0));
            if (share.Text is not null) share = share.PadStart(TerminalText.Width(Fmt.Percent(1)));
            frame.Put(1, 0, TerminalText.InRow(2, TerminalText.InRow(1, OperationsMsg.HashingFilePositionText(done + failed + 1, run.Files.Count), share),
                TerminalText.Evidence(current.Display)), tone: FrameTone.Muted);
        }
        else
        {
            bool stopped = run.Stop.IsCancellationRequested;
            var counts = OperationsMsg.CountHashedText(done);
            if (stopped || failed > 0) counts = Fmt.List([counts, OperationsMsg.CountHashFailedText(failed)], ListKind.Plain);
            frame.Put(1, 0, OperationsMsg.HashingEndedText(stopped ? HashingEnd.Stopped : HashingEnd.Done, counts),
                tone: failed > 0 ? FrameTone.Warning : FrameTone.Success);
        }
        var expected = Checksums.ParseExpected(_hashField.Text);
        // The verdict leads each hash row so that a SHA-256 stays on one line at 80 columns (to copy it whole); a longer
        // value goes on in rows of this width.
        LocalizedText match = OperationsMsg.HashMatchesText, diff = OperationsMsg.HashDiffersText;
        int verdictWidth = Widest(match, diff), room = Math.Max(16, _width - verdictWidth - HashNameWidth);
        int Chunks(string value) => Math.Max(1, (value.Length + room - 1) / room);
        bool Hashed(int i) => states[i].Problem is null && states[i].Hashes is not null;
        // Where each file's rows and hashes start, counted without building a row.
        var lineStart = new int[states.Length];
        var valueStart = new int[states.Length];
        int total = 0, values = 0;
        for (int i = 0; i < states.Length; i++)
        {
            lineStart[i] = total;
            valueStart[i] = values;
            total += 1 + (Hashed(i) ? run.Kinds.Sum(kind => Chunks(states[i].Hashes![kind])) : 1);
            if (Hashed(i)) values += run.Kinds.Length;
        }
        int top = 3, rows = Math.Max(1, _height - 7);
        run.Pick = Math.Clamp(run.Pick, 0, Math.Max(0, values - 1));
        // The picked hash's rows: after its file's row and the file's earlier hashes.
        int first = -1, last = -1, pickFile = -1;
        for (int i = 0; i < states.Length && values > 0; i++)
        {
            if (!Hashed(i) || run.Pick >= valueStart[i] + run.Kinds.Length) continue;
            pickFile = i;
            first = lineStart[i] + 1;
            for (int k = 0; k < run.Pick - valueStart[i]; k++) first += Chunks(states[i].Hashes![run.Kinds[k]]);
            last = first + Chunks(states[i].Hashes![run.Kinds[run.Pick - valueStart[i]]]) - 1;
            break;
        }
        if (run.FollowPick && first >= 0)
        {
            // The file's own row stays in view above its first hash.
            int start = run.Pick == valueStart[pickFile] ? first - 1 : first;
            if (start < run.Offset) run.Offset = start;
            else if (last >= run.Offset + rows) run.Offset = last - rows + 1;
        }
        run.Offset = Math.Clamp(run.Offset, 0, Math.Max(0, total - rows));
        // File rows are path lines and MATCH rows success text, neither a cursor bar (M-37, L-45): the picked hash is the
        // page's one bar (M-50).
        int row = 0;
        int fileIndex = Array.BinarySearch(lineStart, run.Offset);
        if (fileIndex < 0) fileIndex = ~fileIndex - 1;
        for (; fileIndex >= 0 && fileIndex < states.Length && row < rows; fileIndex++)
        {
            var file = run.Files[fileIndex];
            var fileLines = new List<(TerminalLine Text, FrameTone Tone, bool Path, int Value)>
            {
                (TerminalText.InRow(2, TerminalText.Evidence(file.Display),
                    file.Size >= 0 ? LocalizedText.Of(MessageArg.Size(file.Size, SizeStyle.Binary)) : null), FrameTone.Target, true, -1),
            };
            if (states[fileIndex].Problem is { } problem) fileLines.Add((((TerminalLine)problem).Indent(2), FrameTone.Warning, false, -1));
            else if (states[fileIndex].Hashes is { } hashes)
                for (int k = 0; k < run.Kinds.Length; k++)
                {
                    var kind = run.Kinds[k];
                    string value = hashes[kind];
                    bool matches = expected is { } e && e.Kind == kind && e.Hex == value;
                    bool differs = expected is { } d && d.Kind == kind && d.Hex != value;
                    var label = TerminalText.Row(new TerminalCell(matches ? match : differs ? diff : null, verdictWidth + 1),
                        new TerminalCell(Checksums.Name(kind), HashNameWidth - 1));
                    for (int at = 0; at < value.Length; at += room)
                        fileLines.Add(((at == 0 ? label : new string(' ', verdictWidth + HashNameWidth)) + value.Substring(at, Math.Min(room, value.Length - at)),
                            matches ? FrameTone.Success : differs ? FrameTone.Warning : FrameTone.Default, false, valueStart[fileIndex] + k));
                }
            else fileLines.Add((((TerminalLine)OperationsMsg.HashWaitingText).Indent(2), FrameTone.Muted, false, -1));
            for (int n = Math.Max(0, run.Offset - lineStart[fileIndex]); n < fileLines.Count && row < rows; n++, row++)
            {
                var (textLine, tone, path, value) = fileLines[n];
                bool picked = values > 0 && value == run.Pick;
                // The picked hash is the cursor bar, with the cursor at its first row (M-50, M-65).
                if (picked && lineStart[fileIndex] + n == first) frame.Focus = (0, top + row);
                frame.Put(top + row, 0, textLine, picked, tone: picked ? FrameTone.Default : tone, role: path ? TerminalRole.Path : null);
            }
        }
        if (run.Skipped is { } skipped) frame.Put(_height - 4, 0, skipped, tone: FrameTone.Muted);
        var verdict = _hashMessage ?? _hashPasteProblem ?? (_hashField.Text.Length == 0 ? OperationsMsg.TypeExpectedHashText :
            expected is null ? OperationsMsg.NotAKnownHashText("CRC-32, MD5, SHA-1, SHA-256, SHA-384", "SHA-512") :
            run.Kinds.Contains(expected.Value.Kind) ? OperationsMsg.HashExpectedText(Checksums.Name(expected.Value.Kind)) :
            OperationsMsg.HashNotComputedHereText(Checksums.Name(expected.Value.Kind)));
        frame.Put(_height - 3, 0, verdict, limit: _width,
            tone: _hashMessage is null && _hashPasteProblem is not null ? FrameTone.Warning : FrameTone.Muted);
        PutField(frame, _height - 2, OperationsMsg.ExpectedHashFieldText, field: _hashField);
        frame.Put(_height - 1, 0, values > 0
            ? FitKeys(_width,
                OperationsMsg.TabAltAAllKindsSha256())
            : FitKeys(_width,
                OperationsMsg.TabAltAAllKindsSha256Up()), tone: FrameTone.Accent);
    }

    /// <summary>Verify the focused checksum manifest: a read-only job whose mismatches and missing files are its issues.</summary>
    /// <summary>Whether V verifies the focused item: an ordinary local file with a checksum file's name.</summary>
    private bool FocusedManifest(out EntryData manifest) =>
        Active.TryGetFocused(out manifest) && Active.Location is { IsFileSystem: true } && manifest.Kind == EntryKind.File &&
        !manifest.Has(EntryFlags.Link) && ChecksumManifests.IsManifestName(manifest.Name);

    private void VerifyFocusedManifest()
    {
        if (RefuseInArchive()) return;
        if (_exitWhenIdle || !FocusedManifest(out var entry) || Active.Location is not { } location)
        {
            _status = OperationsMsg.FocusChecksumFileText("SHA256SUMS, *.sha256, *.sha1, *.md5, *.sfv");
            return;
        }
        string path = Path.Join(location.Path, entry.Name);
        // The refusal stats every folder on the path: read off the loop, V goes on when it comes (review round 2, #3).
        var item = new ItemRef(location, entry.Name, EntryKind.File, entry.Size, entry.Modified);
        string name = entry.Name;
        WhenPanelPathAllowed(path, () => SubmitManifestVerify(item, name));
    }

    private void SubmitManifestVerify(ItemRef item, string name)
    {
        if (_exitWhenIdle) { _status = OperationsMsg.FileCatExitingWhenIdleNothingVerifiedText; return; }
        try
        {
            var job = _jobs.Submit(new JobRequest
            {
                Kind = JobKind.VerifyChecksums,
                Sources = [item],
                Description = OperationsMsg.VerifyFilesListedNameText(name),
            });
            // A name shown alone, as NameEvidence writes it (H-12, H-17; review round 2, nit 16).
            _status = OperationsMsg.IdVerifiesNameF12ShowsResultText(job.ShortId, TerminalEvidence.Name(name));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        { _status = OperationsMsg.VerifyUnavailableDetailText(ErrorText.ForPeople(ex)); }
    }

    private void DisposeChecksums()
    {
        StopHashing();
        _hashes = null;
    }
}
