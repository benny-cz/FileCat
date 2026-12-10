using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Cab;

internal sealed class CabSetBlocks(CabLogicalFolder folder, Action checkCancellation,
    Action<long, int, long, int>? beforeRecord = null) : ICabBlockSource
{
    private int part, block;
    private long plainAt, physicalAt;
    private CabPhysicalBlockSource? records;

    public bool UsesUnsignedReserve { get; private set; }

    public bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check)
    {
        cbData = cbUncomp = 0;
        check = CabBlockCheck.Matches;
        bool pending = false, hasReserve = false;
        while (part < folder.Runs.Count)
        {
            checkCancellation();
            var run = folder.Runs[part];
            if (records is null)
            {
                if (run.Damaged) throw new InvalidDataException(CabTexts.RunError);
                if (pending && run.Entry.CCFData == 0) throw SizeError();
                records = new CabPhysicalBlockSource(run.Source, run.Entry, run.Reserve, run.End,
                    beforeRecord is null ? null : Charge, SizeError);
            }
            if (!records.TryNext(payload[cbData..], out int bytes, out cbUncomp, out var partCheck))
            {
                AdvanceRun();
                continue;
            }
            hasReserve |= run.UnsignedReserve;
            UsesUnsignedReserve = hasReserve;
            cbData += bytes;
            if (partCheck == CabBlockCheck.Mismatch)
            {
                check = partCheck;
                return true;
            }
            if (partCheck == CabBlockCheck.NotSupplied) check = partCheck;
            if (cbUncomp != 0)
            {
                block++;
                return true;
            }
            if (!records.AtEnd || !run.CanSplit || part + 1 == folder.Runs.Count && !folder.MissingEnd)
                throw SizeError();
            pending = true;
            AdvanceRun();
        }
        if (folder.MissingEnd) throw new InvalidDataException(CabTexts.SetError);
        return false;
    }

    private void AdvanceRun()
    {
        physicalAt = checked(physicalAt + records!.PhysicalBytes);
        plainAt = checked(plainAt + records.PlainBytes);
        records = null;
        part++;
    }

    private void Charge(long plain, int plainBytes, long physical, int physicalBytes) =>
        beforeRecord!(checked(plainAt + plain), plainBytes, checked(physicalAt + physical), physicalBytes);

    private InvalidDataException SizeError() => new(CabTexts.BlockError(block + 1, folder.Number + 1));
}
