using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;

namespace FileCat.Archives.Writing;

// Reads the physical records of one bounded run, in order.
internal sealed class CabPhysicalBlockSource(ICabSource source, CabFolderEntry folder, int dataReserve, long end,
    Action<long, int, long, int>? beforeRecord = null, Func<InvalidDataException>? sizeOverflow = null) : ICabBlockSource
{
    private long at = folder.CoffCabStart;
    private int blocks;
    private long plainAt;
    internal bool AtEnd => blocks == folder.CCFData;
    internal long PhysicalBytes => at - folder.CoffCabStart;
    internal long PlainBytes => plainAt;

    public bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check)
    {
        cbData = cbUncomp = 0;
        check = default;
        if (AtEnd) return false;
        int headerBytes = CabFormat.DataHeaderBytes + dataReserve;
        if (headerBytes > end - at) throw Fault.New<InvalidDataException>(CabTexts.RunError);

        Span<byte> header = stackalloc byte[headerBytes];
        long physicalAt = at - folder.CoffCabStart;
        beforeRecord?.Invoke(plainAt, 0, physicalAt, CabFormat.DataHeaderBytes);
        source.ReadExactly(at, header[..CabFormat.DataHeaderBytes]);
        var record = CabBlockHeader.Read(header);
        int recordBytes = headerBytes + record.Packed;
        if (recordBytes > end - at) throw Fault.New<InvalidDataException>(CabTexts.RunError);
        if (record.Packed > payload.Length)
        {
            if (sizeOverflow is not null) throw sizeOverflow();
            throw Fault.Attach(new ArgumentException(WritingMsg.CabPayloadDestinationTooShort, nameof(payload)), WritingMsg.CabPayloadDestinationTooShortText);
        }
        beforeRecord?.Invoke(plainAt, record.Plain, physicalAt + CabFormat.DataHeaderBytes, recordBytes - CabFormat.DataHeaderBytes);
        if (dataReserve != 0) source.ReadExactly(at + CabFormat.DataHeaderBytes, header[CabFormat.DataHeaderBytes..]);
        int first = Math.Min((int)record.Packed, CabFormat.ReadBufferBytes);
        if (first != 0) source.ReadExactly(at + headerBytes, payload[..first]);
        if (first < record.Packed) source.ReadExactly(at + headerBytes + first, payload[first..record.Packed]);
        cbData = record.Packed;
        cbUncomp = record.Plain;
        check = record.Checksum == 0 ? CabBlockCheck.NotSupplied
            : record.Checksum == CabChecksum.Compute(header[sizeof(uint)..], payload[..cbData]) ? CabBlockCheck.Matches
            : CabBlockCheck.Mismatch;
        at += recordBytes;
        plainAt += cbUncomp;
        blocks++;
        return true;
    }
}
