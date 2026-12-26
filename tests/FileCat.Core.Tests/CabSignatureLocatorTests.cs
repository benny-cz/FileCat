using System.Buffers.Binary;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabSignatureLocatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_layout_of_FORMAT_A_9_is_found_when_every_field_agrees()
    {
        byte[] bytes = CabFixtures.Signed();
        var header = CabTestSource.Header(bytes, Ct);
        Assert.Equal(new CabSignatureArea(header.CbCabinet, bytes.Length - (int)header.CbCabinet),
            CabSignatureLocator.Find(header, bytes.Length, out bool unreadable));
        Assert.False(unreadable);
        foreach (int length in new[] { 2, 4 << 20 })
        {
            var sample = SignatureHeader(20, 36, length);
            Assert.Equal(new CabSignatureArea(36, length), CabSignatureLocator.Find(sample, 36 + length, out unreadable));
            Assert.False(unreadable);
        }
    }

    [Fact]
    public void A_broken_signature_reference_is_reported_unreadable()
    {
        foreach (var (offset, length, end) in new[] { (37, 16, 53), (36, 16, 53), (36, 1, 37), (36, (4 << 20) + 8, 44 + (4 << 20)) })
        {
            Assert.Null(CabSignatureLocator.Find(SignatureHeader(20, offset, length), end, out bool unreadable));
            Assert.True(unreadable);
        }
    }

    [Fact]
    public void Other_reserves_are_not_signatures()
    {
        var sample = SignatureHeader(20, 36, 30);
        foreach (var other in new[] { sample with { Flags = 0 }, sample with { HeaderReserve = new byte[20] },
            sample with { HeaderReserve = sample.HeaderReserve[..19] }, sample with { HeaderReserve = new byte[] { 0, 1, 16, 0 }.Concat(new byte[16]).ToArray() } })
        {
            Assert.Null(CabSignatureLocator.Find(other, 66, out bool unreadable));
            Assert.False(unreadable);
        }
    }

    [Fact]
    public void A_longer_reserve_that_begins_with_0_and_16_still_refers_to_a_signature()
    {
        Assert.Equal(new CabSignatureArea(36, 8), CabSignatureLocator.Find(SignatureHeader(24, 36, 8), 44, out bool unreadable));
        Assert.False(unreadable);
    }

    internal static CabHeader SignatureHeader(ushort size, int offset, int length)
    {
        byte[] reserve = new byte[size];
        reserve[2] = 16;
        BinaryPrimitives.WriteInt32LittleEndian(reserve.AsSpan(4), offset);
        BinaryPrimitives.WriteInt32LittleEndian(reserve.AsSpan(8), length);
        var header = CabTestSource.Header(new CabTestBuilder().Reserve(size, 0, 0, reserve).Build(), Ct);
        return header with { CbCabinet = 36 };
    }
}
