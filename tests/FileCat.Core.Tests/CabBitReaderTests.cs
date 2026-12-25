using FileCat.Archives.Writing;

namespace FileCat.Core.Tests;

public sealed class CabBitReaderTests
{
    [Fact]
    public void Words_mode_reads_16_bit_little_endian_words_most_significant_bit_first()
    {
        var reader = new CabBitReader([0x5b, 0x80, 0x80, 0x8d], 0, words: true);
        Assert.Equal(1u, reader.Read(1));
        Assert.Equal(0xb7u, reader.Read(16));
        Assert.Equal(0xd80u, reader.Read(15));
        Assert.False(reader.Overrun);
    }

    [Fact]
    public void Bytes_mode_reads_each_byte_most_significant_bit_first()
    {
        var reader = new CabBitReader([0xd1, 0x23, 0xc0], 0, words: false);
        Assert.Equal(0xd123u, reader.Read(16));
        Assert.Equal(0xc0u, reader.Read(8));
    }

    [Fact]
    public void Peek_does_not_consume_and_bits_beyond_the_payload_read_as_zero()
    {
        var reader = new CabBitReader([0x23, 0x81], 0, words: true);
        Assert.Equal(0x8123u, reader.Peek(16));
        Assert.Equal(0x8123u, reader.Peek(16));
        Assert.Equal(0, reader.Position);
        reader.Skip(16);
        Assert.Equal(0u, reader.Peek(16));
        Assert.False(reader.Overrun);
        reader.Skip(1);
        Assert.True(reader.Overrun);
    }

    [Fact]
    public void A_word_counts_only_when_both_of_its_bytes_are_in_the_payload()
    {
        var reader = new CabBitReader([1, 2, 3], 0, words: true);
        Assert.Equal(0x0201u, reader.Read(16));
        Assert.Equal(0u, reader.Read(1));
        Assert.True(reader.Overrun);
    }

    [Fact]
    public void Position_counts_whole_words_from_the_start_and_AlignWord_skips_to_the_boundary()
    {
        var reader = new CabBitReader([0, 0, 0, 0, 0, 0x12, 0x34, 0x56, 0x78], 5, words: true);
        reader.Skip(1);
        Assert.Equal(7, reader.Position);
        reader.AlignWord();
        reader.AlignWord();
        Assert.Equal(7, reader.Position);
        Assert.Equal(0x7856u, reader.Read(16));
    }

    [Fact]
    public void Read_takes_0_to_32_bits_in_steps_of_at_most_16()
    {
        var reader = new CabBitReader([0x5b, 0x80, 0x80, 0x8d], 0, words: true);
        Assert.Equal(0u, reader.Read(0));
        Assert.Equal(0x805b8d80u, reader.Read(32));
        Assert.False(reader.Overrun);
    }
}
