using System.Buffers.Binary;
using FileCat.Archives.Writing;

namespace FileCat.Tests;

internal sealed class CabTestBlocks : ICabBlockSource
{
    internal readonly record struct Block(byte[] Payload, int Plain, CabBlockCheck Check = CabBlockCheck.Matches);
    private readonly IEnumerator<Block> records;

    internal CabTestBlocks(params Block[] blocks) => records = ((IEnumerable<Block>)blocks).GetEnumerator();

    internal CabTestBlocks(CabTestParser.Folder folder) => records = folder.Blocks.Select(FromRecord).GetEnumerator();

    private static Block FromRecord(CabTestParser.Block block)
    {
        if (block.Checksum == 0) return new(block.Payload, block.Plain, CabBlockCheck.NotSupplied);
        Span<byte> fields = stackalloc byte[4 + block.Reserve.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(fields, block.Packed);
        BinaryPrimitives.WriteUInt16LittleEndian(fields[2..], block.Plain);
        block.Reserve.CopyTo(fields[4..]);
        return new(block.Payload, block.Plain,
            CabTestBuilder.Checksum(block.Payload, fields) == block.Checksum ? CabBlockCheck.Matches : CabBlockCheck.Mismatch);
    }

    public bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check)
    {
        if (!records.MoveNext())
        {
            cbData = cbUncomp = 0;
            check = default;
            return false;
        }
        var block = records.Current;
        block.Payload.CopyTo(payload);
        cbData = block.Payload.Length;
        cbUncomp = block.Plain;
        check = block.Check;
        return true;
    }
}
