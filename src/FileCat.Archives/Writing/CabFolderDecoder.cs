using System.Runtime.ExceptionServices;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Archives.Writing;

internal enum CabBlockCheck { Matches, NotSupplied, Mismatch }

internal interface ICabBlockSource
{
    bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check);
    bool UsesUnsignedReserve => false;
}

/// <summary>
/// The decoder states and the payload buffer that one reader, one Test run or one strict catalog reuses for every CAB
/// folder it decodes in turn (CABR-Q4): a cabinet of many small CAB folders costs what their data costs, not a new LZX
/// window, decode tables and buffers for each. One <see cref="CabFolderDecoder"/> at a time may use a set: creating the
/// next one retires the previous, whose further use throws.
/// </summary>
internal sealed class CabDecoderSet
{
    private CabLzxDecoder? lzx;
    private CabMszipDecoder? mszip;
    private byte[]? payload;

    internal object? Owner { get; set; }
    internal byte[] Payload => payload ??= new byte[CabFormat.MaxReadBlock];

    internal CabLzxDecoder Lzx(int windowBits)
    {
        if (lzx is null) lzx = new CabLzxDecoder(windowBits);
        else lzx.Reset(windowBits);
        return lzx;
    }

    internal CabMszipDecoder Mszip()
    {
        if (mszip is null) mszip = new CabMszipDecoder();
        else mszip.Reset();
        return mszip;
    }
}

internal sealed class CabFolderDecoder : IDisposable
{
    private readonly int folderNumber;
    private readonly ICabBlockSource source;
    private readonly bool reserveHint;
    private readonly byte[] payload;
    private readonly CabMszipDecoder? mszip;
    private readonly CabLzxDecoder? lzx;
    private readonly bool walkOnly;
    private readonly CabDecoderSet? reuse;
    private ExceptionDispatchInfo? failure;
    private bool ended, disposed;

    // The method is checked before anything is allocated: a method FileCat cannot decode costs no buffer or window.
    internal CabFolderDecoder(ushort compression, ICabBlockSource source, int folderNumber, bool reserveHint = false,
        CabDecoderSet? reuse = null)
        : this(source, folderNumber, reserveHint, walkOnly: false, reuse, CheckMethod(compression))
    {
        switch (CabFormat.Method(compression))
        {
            case 1: mszip = reuse?.Mszip() ?? new CabMszipDecoder(); break;
            case 3: lzx = reuse?.Lzx(CabFormat.Window(compression)) ?? new CabLzxDecoder(CabFormat.Window(compression)); break;
        }
    }

    private CabFolderDecoder(ICabBlockSource source, int folderNumber, bool reserveHint, bool walkOnly, CabDecoderSet? reuse = null,
        int checkedMethod = -1)
    {
        _ = checkedMethod;
        this.source = source;
        this.folderNumber = folderNumber;
        this.reserveHint = reserveHint;
        this.walkOnly = walkOnly;
        this.reuse = reuse;
        if (reuse is not null) reuse.Owner = this;
        payload = reuse?.Payload ?? new byte[CabFormat.MaxReadBlock];
    }

    /// <summary>
    /// Walks the records of a CAB folder whose method FileCat does not decode (D-R13): every block's sizes, run and
    /// supplied checksum are checked as for a decoded folder, and <see cref="ReadBlock"/> returns the block's declared
    /// uncompressed size without writing any output, so the folder's extent is the sum of what it returns.
    /// </summary>
    internal static CabFolderDecoder Walk(ICabBlockSource source, int folderNumber, CabDecoderSet? reuse = null) =>
        new(source, folderNumber, reserveHint: false, walkOnly: true, reuse);

    internal static int CheckMethod(ushort compression) => CabFormat.Method(compression) switch
    {
        0 => 0,
        1 => 1,
        2 when CabFormat.Window(compression) is >= 10 and <= 21 => throw Fault.New<InvalidDataException>(CabTexts.NoQuantum),
        3 when CabFormat.Window(compression) is >= 15 and <= 21 => 3,
        _ => throw Fault.New<InvalidDataException>(CabTexts.UnsupportedMethod(CabTexts.Method(compression))),
    };

    internal long Produced { get; private set; }
    internal long Consumed { get; private set; }
    internal int LastConsumed { get; private set; }
    internal int LastPayloadLength { get; private set; }
    internal bool PadPending => lzx?.PadPending == true;
    internal int BlocksWithoutChecksum { get; private set; }
    internal int Blocks { get; private set; }

    internal int ReadBlock(Span<byte> output)
    {
        ObjectDisposedException.ThrowIf(disposed || reuse is not null && !ReferenceEquals(reuse.Owner, this), this);
        failure?.Throw();
        if (ended) return 0;
        try
        {
            if (!source.TryNext(payload, out int packed, out int plain, out var check))
            {
                try { lzx?.FinishFolder(); }
                catch (InvalidDataException error) when (HasReserveHint) { throw WithReserve(ErrorText.ForPeople(error), error); }
                ended = true;
                return 0;
            }
            int number = Blocks + 1;
            if (packed is < 1 or > CabFormat.MaxReadBlock) throw Fault.New<InvalidDataException>(CabTexts.BlockError(number, folderNumber));
            if (check == CabBlockCheck.Mismatch) throw WithReserve(CabTexts.DataError(number, folderNumber));
            if (plain is < 1 or > CabFormat.FrameBytes || !walkOnly && mszip is null && lzx is null && packed != plain)
                throw Fault.New<InvalidDataException>(CabTexts.BlockError(number, folderNumber));
            if (walkOnly)
            {
                Produced += plain;
                Consumed += packed;
                LastPayloadLength = LastConsumed = packed;
                Blocks++;
                if (check == CabBlockCheck.NotSupplied) BlocksWithoutChecksum++;
                return plain;
            }
            if (output.Length < plain) throw Fault.Attach(new ArgumentException(WritingMsg.CabFrameDestinationTooShort, nameof(output)), WritingMsg.CabFrameDestinationTooShortText);

            var frame = output[..plain];
            var bytes = payload.AsSpan(0, packed);
            try
            {
                if (mszip is not null) mszip.DecodeBlock(bytes, frame);
                else if (lzx is not null) lzx.DecodeBlock(bytes, frame);
                else bytes.CopyTo(frame);
            }
            catch (InvalidDataException error) when (HasReserveHint) { throw WithReserve(ErrorText.ForPeople(error), error); }
            Produced += plain;
            Consumed += packed;
            if (Produced > MemberLimits.RatioAfter && Produced / Consumed > 1000)
                throw MemberLimits.ExpansionRatioExceeded();
            LastPayloadLength = packed;
            LastConsumed = mszip?.LastConsumed ?? lzx?.LastConsumed ?? packed;
            Blocks++;
            if (check == CabBlockCheck.NotSupplied) BlocksWithoutChecksum++;
            return plain;
        }
        catch (Exception error)
        {
            failure = ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }

    public void Dispose() => disposed = true;

    private bool HasReserveHint => reserveHint || source.UsesUnsignedReserve;

    private InvalidDataException WithReserve(LocalizedText text, Exception? inner = null) =>
        Fault.New<InvalidDataException>(HasReserveHint ? Fmt.Sentences(text, CabTexts.ReserveHint) : text, inner);
}
