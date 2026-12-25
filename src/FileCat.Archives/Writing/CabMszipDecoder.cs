using System.Buffers.Binary;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;
using SharpCompress.Compressors.Deflate;

namespace FileCat.Archives.Writing;

internal sealed class CabMszipDecoder
{
    internal const int ScratchBytes = 98306; // C-MSZIP-SCRATCH
    private readonly byte[] history = new byte[CabFormat.FrameBytes];
    private readonly byte[] scratch = new byte[ScratchBytes];
    private readonly byte[] inflated = new byte[2 * CabFormat.FrameBytes + 1];
    private readonly ZlibCodec codec = new();
    private int historyLength;

    internal int LastConsumed { get; private set; }

    /// <summary>Starts a new CAB folder: no history from an earlier block (CABR-Q4, the decoder is reused).</summary>
    internal void Reset()
    {
        historyLength = 0;
        LastConsumed = 0;
    }

    internal void DecodeBlock(ReadOnlySpan<byte> payload, Span<byte> output)
    {
        if (!payload.StartsWith("CK"u8)) throw Fault.New<InvalidDataException>(CabTexts.MszipSignature);
        if (payload.Length > CabFormat.MaxReadBlock || output.Length is < 1 or > CabFormat.FrameBytes)
            throw Fault.New<InvalidDataException>(CabTexts.MszipData);
        int prefix = 0;
        if (historyLength != 0)
        {
            scratch[0] = 0; // Non-final stored deflate block supplying the last output as history.
            BinaryPrimitives.WriteUInt16LittleEndian(scratch.AsSpan(1), (ushort)historyLength);
            BinaryPrimitives.WriteUInt16LittleEndian(scratch.AsSpan(3), (ushort)~historyLength);
            history.AsSpan(0, historyLength).CopyTo(scratch.AsSpan(5));
            prefix = 5 + historyLength;
        }
        payload[2..].CopyTo(scratch.AsSpan(prefix));
        int expected = historyLength + output.Length;
        try
        {
            if (codec.InitializeInflate(expectRfc1950Header: false) != ZlibConstants.Z_OK) throw Invalid();
            codec.InputBuffer = scratch;
            codec.NextIn = 0;
            codec.AvailableBytesIn = prefix + payload.Length - 2;
            codec.OutputBuffer = inflated;
            codec.NextOut = 0;
            codec.AvailableBytesOut = expected + 1;
            while (true)
            {
                long beforeIn = codec.TotalBytesIn, beforeOut = codec.TotalBytesOut;
                int result = codec.Inflate(FlushType.None);
                if (result == ZlibConstants.Z_STREAM_END) break;
                if (result is not (ZlibConstants.Z_OK or ZlibConstants.Z_BUF_ERROR) ||
                    codec.TotalBytesOut > expected || codec.TotalBytesIn == beforeIn && codec.TotalBytesOut == beforeOut)
                    throw Invalid();
            }
            if (codec.TotalBytesOut != expected || codec.TotalBytesIn < prefix) throw Invalid();
            LastConsumed = 2 + (int)(codec.TotalBytesIn - prefix);
        }
        catch (ZlibException error) { throw Invalid(error); }
        finally { if (codec.istate is not null) codec.EndInflate(); }
        inflated.AsSpan(historyLength, output.Length).CopyTo(output);
        historyLength = Math.Min(history.Length, expected);
        inflated.AsSpan(expected - historyLength, historyLength).CopyTo(history);
    }

    private static InvalidDataException Invalid(Exception? error = null) => Fault.New<InvalidDataException>(CabTexts.MszipData, error);
}
