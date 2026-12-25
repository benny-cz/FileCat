using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives.Cab;

internal readonly record struct CabRefusalExplanation(CabRefusal Rule, int Folder, int File, LocalizedText Text);

internal static partial class CabRules
{
    internal static CabRefusalExplanation? ExplainRefusal(Func<Stream> openReadView, ArchiveWriteReason reason,
        CancellationToken ct)
    {
        if (reason is not (ArchiveWriteReason.UnsupportedFeature or ArchiveWriteReason.InvalidArchive)) return null;
        ct.ThrowIfCancellationRequested();
        using var stream = openReadView();
        if (!stream.CanRead || !stream.CanSeek) throw Fault.New<IOException>(CabMsg.CabinetReadViewNotSeekableText);
        var source = new CabRefusalSource(stream);
        CabHeader header;
        try { header = CabHeader.Read(source, 0, source.Length, ct); }
        catch (InvalidDataException) { return Explain(new(CabRefusal.InvalidHeader, -1, -1)); }

        CabFinding? finding = ClassifyHeader(header, source.Length);
        finding ??= ClassifyBlocks(source, header, ct, out _);
        finding ??= new(reason == ArchiveWriteReason.InvalidArchive
            ? CabRefusal.InvalidArchive : CabRefusal.UnusedBlockBytes, -1, -1);
        return Explain(finding.Value);
    }

    private static CabRefusalExplanation Explain(CabFinding finding) =>
        new(finding.Rule, finding.Folder, finding.File, Fmt.Sentences(Text(finding.Rule), CabTexts.ReadOnlyNext));

    private sealed class CabRefusalSource(Stream stream) : ICabSource
    {
        public long Length => stream.Length;

        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > Length || destination.Length > Length - offset) throw new EndOfStreamException();
            stream.Position = offset;
            stream.ReadExactly(destination);
        }
    }
}
