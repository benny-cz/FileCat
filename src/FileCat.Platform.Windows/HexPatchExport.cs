using System.Collections.Immutable;
using System.Text.Json;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

/// <summary>A parsed patch file: fixed-length ranges with the bytes they expect and the bytes they write.</summary>
public sealed record HexPatchFile(string SourcePath, string SourceIdentity, long SourceLength, IReadOnlyList<HexPatchRange> Ranges)
{
    public ImmutableArray<HexContentContributor> Contributors { get; init; } = [HexContentContributor.Unknown];
}

/// <summary>
/// Portable record of exact modified ranges. Export never changes the source; applying a patch only stages its
/// ranges in an editor's overlay after every expected original byte matches.
/// </summary>
public static class HexPatchExport
{
    [Technical]
    public const string Format = "FileCat fixed-length hex patch v1";
    private const long MaxPatchFileBytes = 64L * 1024 * 1024;

    public static void Export(ProtectedHexFile source, HexPatchOverlay overlay, string destination)
    {
        using var review = Prepare(source, overlay, destination);
        Export(review);
    }

    internal static HexOutputReview Prepare(ProtectedHexFile source, HexPatchOverlay overlay, string destination) =>
        HexOutputReview.Prepare(source, overlay, destination, HexOutputKind.Patch);

    internal static int Export(HexOutputReview review, CancellationToken ct = default)
    {
        review.Begin(HexOutputKind.Patch, ct);
        int Write(FileStream stream)
        {
            ct.ThrowIfCancellationRequested();
            review.RequireSourceProtection();
            JsonSerializer.Serialize(stream, new
            {
                format = Format,
                sourcePath = review.Source.LocalPath,
                sourceIdentity = review.Source.FileIdentity.ToString(),
                sourceLength = review.Source.Length,
                ranges = review.Ranges.Select(r => new { offset = r.Offset, originalBase64 = Convert.ToBase64String(r.Original),
                    replacementBase64 = Convert.ToBase64String(r.Replacement) }).ToArray(),
            }, new JsonSerializerOptions { WriteIndented = true });
            return review.Ranges.Count;
        }
        if (review.NeedsEfsConsent) return review.PublishBound(Write, ct);
        if (OperatingSystem.IsLinux())
        {
            LinuxReviewedTextOutput.SaveNewStage(review.Destination, output =>
            {
                using var stream = new FileStream(UnixArchiveNative.Duplicate(output), FileAccess.Write,
                    bufferSize: 64 * 1024, isAsync: false);
                Write(stream);
                stream.Flush(flushToDisk: true);
            }, () => ct.ThrowIfCancellationRequested(), () => { }, ct, review.ReviewedDestination,
                () => { ct.ThrowIfCancellationRequested(); review.RequireSourceProtection(); });
            return review.Ranges.Count;
        }
        bool created = false;
        try
        {
            using (var stream = new FileStream(review.Temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                created = true;
                Write(stream);
                stream.Flush(flushToDisk: true);
            }
            review.RequireSourceProtection();
            ct.ThrowIfCancellationRequested();
            File.Move(review.Temporary, review.Destination, overwrite: false);
            created = false;
            return review.Ranges.Count;
        }
        finally { if (created && File.Exists(review.Temporary)) File.Delete(review.Temporary); }
    }

    /// <summary>Parses and bounds-checks a patch file; content is untrusted input.</summary>
    public static HexPatchFile Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw Fault.Attach(new FileNotFoundException(WindowsMsg.PatchFileNoLongerExists, path), WindowsMsg.PatchFileNoLongerExistsText);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var before = ProtectedHexFile.CaptureHexOrigin(stream.SafeFileHandle, stream.Name);
        if (stream.Length > MaxPatchFileBytes) throw Fault.New<InvalidDataException>(WindowsMsg.PatchFileLargerThanSizeText(64L << 20));
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Fault.New<InvalidDataException>(WindowsMsg.PatchFileLargerThanSizeText(64L << 20));
        var after = ProtectedHexFile.CaptureHexOrigin(stream.SafeFileHandle, stream.Name);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.GetString() != Format)
            throw Fault.New<InvalidDataException>(WindowsMsg.ThisNotFileCatHexPatchFileText);
        long length = root.GetProperty("sourceLength").GetInt64();
        var ranges = new List<HexPatchRange>();
        long lastEnd = -1, total = 0;
        foreach (var item in root.GetProperty("ranges").EnumerateArray())
        {
            long offset = item.GetProperty("offset").GetInt64();
            var original = Convert.FromBase64String(item.GetProperty("originalBase64").GetString() ?? "");
            var replacement = Convert.FromBase64String(item.GetProperty("replacementBase64").GetString() ?? "");
            total += original.Length;
            if (original.Length == 0 || original.Length != replacement.Length || offset < lastEnd || offset < 0 ||
                offset > length - original.Length || total > HexPatchOverlay.MaxTouchedBytes)
                throw Fault.New<InvalidDataException>(WindowsMsg.PatchRangeInvalidText(offset));
            ranges.Add(new HexPatchRange(offset, original, replacement));
            lastEnd = offset + original.Length;
        }
        if (ranges.Count == 0) throw Fault.New<InvalidDataException>(WindowsMsg.PatchNoRangesText);
        return new HexPatchFile(root.GetProperty("sourcePath").GetString() ?? "", root.GetProperty("sourceIdentity").GetString() ?? "",
            length, ranges) { Contributors = before == after ? [before] : [before, after] };
    }

    /// <summary>
    /// Stages a patch in the overlay (unsaved) only if the file has the same length, every range currently holds its
    /// expected original bytes, and all of it fits within the touched-byte limit beside the edits already made. Ranges
    /// that already hold the replacement are skipped. Returns the staged count. Should reading the file fail part way, the
    /// ranges staged by then are named (<see cref="HexPatchPartlyAppliedException"/>).
    /// </summary>
    public static (int Staged, int AlreadyApplied) Apply(HexPatchFile patch, HexPatchOverlay overlay)
    {
        if (patch.SourceLength != overlay.Length)
            throw Fault.New<InvalidDataException>(WindowsMsg.PatchForAnotherSizeText(patch.SourceLength, overlay.Length));
        var pending = new List<HexPatchRange>();
        int already = 0;
        foreach (var range in patch.Ranges)
        {
            var current = new byte[range.Original.Length];
            if (overlay.Read(range.Offset, current) != current.Length) throw Fault.New<IOException>(WindowsMsg.FileNotReadableAtText(range.Offset));
            if (current.AsSpan().SequenceEqual(range.Replacement)) { already++; continue; }
            if (!current.AsSpan().SequenceEqual(range.Original))
                throw Fault.New<InvalidDataException>(WindowsMsg.BytesDifferFromPatchText(range.Offset));
            pending.Add(range);
        }
        if (overlay.TouchedBytes + overlay.NewlyTouched(pending) > HexPatchOverlay.MaxTouchedBytes)
            throw Fault.New<IOException>(WindowsMsg.PatchOverChangeLimitText(HexPatchOverlay.MaxTouchedBytes));
        const int MaxAction = 1024 * 1024;
        int staged = 0;
        bool partOfNext = false;
        if (pending.Count > 0)
        {
            var contributors = patch.Contributors.IsDefaultOrEmpty ? [HexContentContributor.Unknown] : patch.Contributors;
            foreach (var contributor in contributors) overlay.IncludeContributor(contributor);
        }
        try
        {
            foreach (var range in pending)
            {
                for (int at = 0; at < range.Replacement.Length; at += MaxAction)
                {
                    overlay.Write(range.Offset + at, range.Replacement.AsSpan(at, Math.Min(MaxAction, range.Replacement.Length - at)));
                    partOfNext = true;
                }
                staged++;
                partOfNext = false;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException && (staged > 0 || partOfNext))
        {
            throw new HexPatchPartlyAppliedException(staged, partOfNext, pending.Count, ex);
        }
        return (pending.Count, already);
    }
}

/// <summary>A patch stopped part way: what was staged before the error stays as unsaved edits, which Undo removes.</summary>
public sealed class HexPatchPartlyAppliedException : IOException
{
    public HexPatchPartlyAppliedException(int staged, bool partOfNext, int total, Exception inner)
        : this(partOfNext ? WindowsMsg.PatchPartlyAppliedAndPartOfNextText(staged, total, ErrorText.ForPeople(inner))
            : WindowsMsg.PatchPartlyAppliedText(staged, total, ErrorText.ForPeople(inner)), inner) { }

    private HexPatchPartlyAppliedException(LocalizedText text, Exception inner) : base(text.ToString(), inner) => Fault.Attach(this, text);
}
