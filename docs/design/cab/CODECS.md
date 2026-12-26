# FileCat CAB support: codec specifications

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`. It specifies the MSZIP and LZX decoders and
the MSZIP and LZX encoders. FileCat does not decode Quantum (§6). `FORMAT.md` gives the cabinet structures around the payloads. Sources are named as in
`SOURCES.md` (S-…), experiments as in `EXPERIMENTS.md` (EX…), constants as in the main plan's table (C-…), owner
decisions as OD-n.

Every statement about a bit stream below was checked in one of two ways: the scratch decoder built from it reproduces
`makecab`'s output at every window size (EX2-13, EX5-14), or Windows' own decoder accepts or rejects streams built to
test it (EX5, EX10, EX12, EX14). Where the two published documents disagree, EX5-14 says which one is right. A rule
that is FileCat's own decision, covered by no source and no experiment, is marked "FileCat's rule".

## 1. Common rules

**Units.** A *block* comprises the payload of one or more consecutive physical `CFDATA` records and the final
record's nonzero `cbUncomp`. Join fragments at cabinet boundaries first (`FORMAT.md` A.8). A *frame* is the uncompressed data of one block. In a cabinet FileCat
writes, every frame except a CAB folder's last is 32,768 bytes (C-CAB-FRAME). A reader accepts any frame of 1 to
32,768 bytes (EX4-3, EX5-5).

**State.** All decoder and encoder state belongs to one CAB folder. It is created empty at the CAB folder's first
block and discarded after its last block; nothing carries from one CAB folder to the next (S-SDK: "Whenever a cabinet
folder boundary is reached, the compression history is discarded").

**Decoder types.** `CabMszipDecoder()` and `CabLzxDecoder(int windowExponent)` (15 to 21); a constructor given
another value throws
`ArgumentOutOfRangeException` (the caller has checked `typeCompress` first). Stored data has no decoder class: the
caller copies the payload. One instance decodes one CAB folder, from its first block, and is not reused.

Each has one operation, `void DecodeBlock(ReadOnlySpan<byte> payload, Span<byte> output)`, where `output.Length` is the
block's `cbUncomp`. It either fills `output` completely or throws `InvalidDataException` with one of the texts of
`UI_TEXT.md` §8.2 (the tables below give the key for each condition). It never reads outside `payload` and never
writes outside `output` and its own buffers. The LZX decoder allocates nothing after construction; the
MSZIP decoder allocates only what the vendored inflater allocates when it is initialized for a block (§2.2).

After a successful call the property `int LastConsumed` holds the number of payload bytes the block needed:

| Method | `LastConsumed` |
|---|---|
| MSZIP | 2 plus the bytes the inflater consumed up to the end of the final deflate block (§2.2) |
| LZX | The byte position reached by §4.2 |

The strict catalog compares it with `payload.Length` (`UnusedBlockBytes`, `FORMAT.md` A.7). The browsing reader does
not, because Windows ignores payload bytes a block does not need (EX14-4, EX12-6).

**Bit reader.** The LZX decoder reads through one type, in `CabBitReader.cs`. Its bytes mode was written for the
Quantum decoder that was removed (§6); it stays as a tested mode of the reader, and no product decoder uses it:

```
internal ref struct CabBitReader
    CabBitReader(ReadOnlySpan<byte> payload, int start, bool words)
        // words = true:  16-bit little-endian words counted from `start`, most significant bit first (LZX, §3.2)
        // words = false: bytes from `start`, most significant bit of each byte first (unused by the product)
    uint Peek(int count)       // 1 to 16 bits, not consumed; a bit that is not in the payload reads as 0
    void Skip(int count)       // consumes `count` bits; sets Overrun when a consumed bit is not in the payload
    uint Read(int count)       // 0 to 32 bits, most significant first: Peek and Skip in steps of at most 16
    void AlignWord()           // words mode only: consumes the 0 to 15 bits up to the next word boundary
    int Position { get; }      // payload index of the first byte in which no consumed bit lies
    bool Overrun { get; }
```

In words mode a word is in the payload only when both of its bytes are, and `Position` counts whole words: it is
`start` plus two times the number of words from which a bit was consumed. A decoder checks `Overrun` after every token
and at the end of a block and fails with its "ends early" error; it never acts on bits that were not in the payload,
because a token whose bits were partly invented is rejected before its output is kept.

**Cancellation.** Decoders do not take a token: one block is at most 32,768 output bytes and at most 65,535 input
bytes, and the work of one call is bounded for each decoder (MSZIP §2.2, LZX §4.5; together these are
C-CODEC-BLOCK-WORK). The caller checks its token between blocks. The LZX encoder checks its token as §5.11 says.

**Errors.** A decoder error means "this CAB folder is damaged from this block on". The browsing reader reports the
files that lie wholly before the block as readable and the others as damaged (main plan D-R07); the strict catalog
reports `InvalidArchive`.

**Expansion.** One block expands at most 32,768 bytes from at least 1 byte of payload, a ratio of 32,768:1 per block.
The ADR-07 expansion rule is applied per CAB folder by the caller, as for a solid 7z folder (main plan D-R06), not
inside a codec.

## 2. MSZIP

### 2.1 Format (S-MCI; S-SDK "MSZIP Data Compression Format"; S-RFC1951)

A block's payload is the two bytes `43 4B` ("CK") followed by one complete raw deflate stream: one or more deflate
blocks, the last with its final bit set. Deflate uses its three block types and nothing else. A back-reference may
reach into the output of earlier blocks of the same CAB folder: the 32,768 bytes of output that precede the block are
its history. `makecab` uses that (six of seven blocks in EX4-1 need it).

Bytes of the payload after the end of the deflate stream are ignored by Windows (EX14-4: one, two and four zero
bytes and the byte `FF` after the first block's stream, and two zero bytes after the last block's, are all accepted).
`makecab` writes none: the scratch decoder of EX2-13 fails on any byte after the stream and reproduces every `makecab`
cabinet.

### 2.2 Decoder (`CabMszipDecoder`)

State: `history`, 32,768 bytes holding the last `historyLength` (0 to 32,768) bytes of the CAB folder's output;
`scratch`, C-MSZIP-SCRATCH (98,306) bytes; `inflated`, 65,537 bytes; one
`SharpCompress.Compressors.Deflate.ZlibCodec` (the vendored inflater that `StrictDeflateReadStream` in
`src/FileCat.Archives/Writing/StrictDeflateStream.cs` already drives).

FileCat neither writes a new inflater nor changes the vendored one. The inflater is given the history as data (RFC
1951 section 3.2: a distance "may cross one or more block boundaries", and a stored block is a block):

```
DecodeBlock(payload, output):
    if payload.Length < 2 or payload[0] ≠ 0x43 or payload[1] ≠ 0x4B: fail(CAB-E-MSZIP-SIG)
    prefix ← 0
    if historyLength > 0:
        scratch[0 .. 5) ← byte 0x00                      // deflate block header: not final, type 00 (stored)
                          ‖ u16le(historyLength) ‖ u16le(historyLength XOR 0xFFFF)
        scratch[5 .. 5 + historyLength) ← history[0 .. historyLength)
        prefix ← 5 + historyLength
    scratch[prefix .. prefix + payload.Length − 2) ← payload[2 ..]
    expected ← historyLength + output.Length
    try:
        require codec.InitializeInflate(false) == Z_OK          // raw deflate, no zlib header
        codec.InputBuffer ← scratch;   codec.NextIn ← 0;   codec.AvailableBytesIn ← prefix + payload.Length − 2
        codec.OutputBuffer ← inflated; codec.NextOut ← 0;  codec.AvailableBytesOut ← expected + 1
        repeat:
            beforeIn ← codec.TotalBytesIn; beforeOut ← codec.TotalBytesOut
            result ← codec.Inflate(FlushType.None)
            if result == Z_STREAM_END: leave the loop
            if result is neither Z_OK nor Z_BUF_ERROR: fail(CAB-E-MSZIP-DATA)
            if codec.TotalBytesOut > expected: fail(CAB-E-MSZIP-DATA)
            if codec.TotalBytesIn == beforeIn and codec.TotalBytesOut == beforeOut: fail(CAB-E-MSZIP-DATA)   // the stream is cut short
        if codec.TotalBytesOut ≠ expected: fail(CAB-E-MSZIP-DATA)
        LastConsumed ← 2 + (codec.TotalBytesIn − prefix)
    finally:
        if codec.istate is not null: codec.EndInflate()          // returns the inflater's window to its pool
    copy inflated[historyLength .. expected) to output
    append output to history, keeping only the last 32,768 bytes
```

- A `ZlibException` thrown by the inflater is the same failure, CAB-E-MSZIP-DATA.
- When `historyLength` is 32,768 the stored block's length field is 0x8000; that is within the format's 65,535 limit.
- `scratch` holds 5 + 32,768 + 65,533 bytes: the caller never passes a payload above C-CAB-BLOCK-READ (65,535) bytes,
  joined split blocks included (`FORMAT.md` A.8).
- A reference that reaches before the start of the history is an inflater error, as it should be: for the first block
  of a CAB folder there is no history.
- Bytes after the final deflate block are not read and not an error here (§2.1); `LastConsumed` lets the strict
  catalog refuse them.
- Memory: 32,768 + 98,306 + 65,537 bytes of own buffers. `InitializeInflate` allocates the vendored inflater's state
  for each block (its code tables, and a 32 KiB window taken from its pool); the vendored code has no public reset,
  and FileCat does not add one. This is the one allocation after construction among the decoders.
- Work per block: the inflater's linear pass over at most 98,306 input bytes and 65,537 output bytes.
- Because the inflater is the one FileCat already ships for ZIP and 7z verification, no third-party file changes and
  no licence record changes (the planning prompt's alternative of changing the vendored `Inflate.cs` is not taken).

### 2.3 Encoder (`CabMszipEncoder`)

`static int EncodeFrame(ReadOnlySpan<byte> frame, int level, Span<byte> payload)` returns the payload length; `payload`
has at least 32,775 bytes. Each frame is deflated on its own, with no reference to earlier frames. Windows' three
extractors accept that (EX4-2). Independent blocks cost a few percent of size against `makecab` on text (EX4-2:
120,915 against 114,579 bytes for 200,000 bytes of source text) and need no deflater with a preset dictionary, which
.NET does not offer.

```
EncodeFrame(frame, level) → payload:                  // frame.Length is 1 to 32,768
    deflated ← the output of System.IO.Compression.DeflateStream(memory, CompressionLevel(level), leaveOpen: true)
               after Write(frame) and Dispose
    if deflated.Length ≥ frame.Length + 5:
        deflated ← byte 0x01 ‖ u16le(frame.Length) ‖ u16le(frame.Length XOR 0xFFFF) ‖ frame   // one final stored block
    return 0x43 0x4B ‖ deflated
```

- `CompressionLevel(level)`: profile level 1 → `Fastest`, 2 → `Optimal`, 3 → `SmallestSize` (C-MSZIP-LEVELS).
- **Worst case:** `2 + 5 + 32,768 = 32,775` bytes (C-CAB-BLOCK-MSZIP-W), by the stored fallback, whatever the
  runtime's deflater does. That is below FDI's limit of 32,780 (EX5-1). A unit test feeds 32,768 bytes of each of
  five incompressible seeds and asserts `payload.Length ≤ 32,775`.
- A frame of 0 bytes never occurs: a CAB folder with no data has no block.
- Output is not guaranteed identical across .NET versions or platforms, because the runtime's deflater may change.
  Nothing depends on it: the manifest binds content, not compressed bytes (main plan D-W12).

### 2.4 Test vector

Input, 45 bytes: `hello cabinet, hello cabinet, hello cabinet\r\n`
(hex `68656c6c6f20636162696e65742c2068656c6c6f20636162696e65742c2068656c6c6f20636162696e65740d0a`).

`makecab` MSZIP payload, 23 bytes (EX12-2): `434bcb48cdc9c957484e4ccacc4b2dd151c0c7e5e50200`. Block checksum
0xE16C454C with `cbData` 23 and `cbUncomp` 45. The decoder must return the input with `LastConsumed` 23. A decoder
test also feeds the block with its first byte changed to `44` (expect CAB-E-MSZIP-SIG), with its last byte removed
(expect CAB-E-MSZIP-DATA), and with the two bytes `00 00` appended (expect the input, `LastConsumed` 23).

## 3. LZX as used in cabinets: the format

This section restates the format in one place, corrected. Sources: S-SDK "LZX Data Compression Format" for the
concepts and tables; S-PATCH sections 2.1 to 2.7 where it corrects S-SDK; the experiments named.

### 3.1 Parameters and constants

| Name | Value | Source |
|---|---|---|
| Window exponent `w` | 15 to 21, from `typeCompress` bits 8–12; never stored in the stream | S-SDK; EX5-7 |
| Window size `W` | 2^w | S-SDK |
| Position slots `S(w)` | w=15: 30; 16: 32; 17: 34; 18: 36; 19: 38; 20: 42; 21: 50 | S-SDK for 15 to 19; S-PATCH 2.1.6 for 20 and 21 (S-SDK's 40 and 42 are wrong, EX5-14) |
| Main tree elements | 256 + 8 × S(w): 496, 512, 528, 544, 560, 592, 656 | S-SDK |
| Length tree elements | 249 | S-SDK |
| Aligned offset tree elements | 8 | S-SDK |
| Pretree elements | 20 | S-SDK |
| Longest code | 16 bits (main, length); 7 bits (aligned, 3-bit lengths); 15 bits (pretree, 4-bit lengths) | S-SDK |
| Match length | 2 to 257 | S-SDK |
| Match offset | 1 to W − 3, and never more than the bytes already produced in the CAB folder | S-PATCH 2.6.1; EX14-7; EX10-11 (S-SDK's text says W − 4, its table W − 3) |
| Repeat offsets R0, R1, R2 | Start at 1, 1, 1 | S-SDK |

Position slot table, for slot `s` from 0: `footerBits(s)` = 0 for s < 4; otherwise `min(17, s/2 − 1)` (integer
division); `base(0) = 0`, `base(s+1) = base(s) + 2^footerBits(s)`. That gives bases 0, 1, 2, 3, 4, 6, 8, 12, 16, 24,
32, 48, 64, 96, 128, 192, 256, 384, 512, 768, 1024, 1536, 2048, 3072, 4096, 6144, 8192, 12288, 16384, 24576, 32768,
49152, 65536, 98304, 131072, 196608, 262144, 393216, 524288, 655360, 786432, 917504, 1048576, 1179648, 1310720,
1441792, 1572864, 1703936, 1835008, 1966080 for slots 0 to 49 (S-SDK "Position Slot Table").

### 3.2 Bit stream

The stream is a sequence of 16-bit little-endian words. Bits are taken from the most significant bit of each word
down (S-SDK "Bitstream"; S-PATCH 2.1.1). `bits(n)` reads `n` bits as an unsigned number whose first bit read is the
most significant. Words are counted from a *word origin*. The word origin of a frame is byte 0 of its payload,
unless the frame begins inside an uncompressed LZX block or directly after one; §3.4 and §4.2 say where bit mode
starts then.

A prefix code is canonical: codes are assigned in order of increasing length and, within one length, increasing
element number; the first code is all zeros; each next code is the previous plus one, shifted left when the length
grows (the construction of RFC 1951 section 3.2.2). A code is read bit by bit from the stream, first bit most
significant. This assignment decodes every `makecab` stream (EX5-14).

**A code set must be complete or empty**: either every length is 0, and then no element may be read from it, or the
lengths satisfy Σ 2^(−length) = 1 exactly. Windows rejects a set with one code, an over-full set (EX5-6) and an
incomplete set of several codes (EX14-5), and accepts an empty set from which nothing is read (EX5-6). FileCat does
the same.

### 3.3 Stream header

At the start of a CAB folder's first block: `bits(1)`. If it is 1, `bits(16)` then `bits(16)` give the high and low
halves of the 32-bit *translation size* and E8 translation is on for this CAB folder (§3.8). `makecab` always writes 1
and the size 12,000,000 (EX2-11).

### 3.4 LZX blocks

An LZX block is independent of `CFDATA` blocks: it can cover many frames or part of one (EX2-11). Each begins with:

| Bits | Field | Rule |
|---|---|---|
| 3 | Type | 1 verbatim, 2 aligned offset, 3 uncompressed; anything else is an error |
| 24 | Size | Uncompressed bytes the LZX block covers, 1 to 2^24 − 1. 0 is an error: Windows rejects a zero size field in an uncompressed and in a verbatim block, also when the CAB folder holds exactly 2^24 bytes, and accepts 0xFFFFFF (EX14-2) |

**Verbatim (1):** main tree lengths for elements 0 to 255; main tree lengths for elements 256 and up; length tree
lengths (each by §3.5); then tokens.

**Aligned offset (2):** eight 3-bit lengths of the aligned offset tree **first**; then exactly as verbatim, including
the length tree (S-PATCH 2.3.2.3; EX5-14).

**Uncompressed (3):** skip to the next word boundary, and if the stream is already on one, skip 16 bits (the padding
is 1 to 16 bits; EX5-4). Then, as plain bytes: R0, R1, R2 as three little-endian unsigned 32-bit values, then `Size`
data bytes.

- The three values replace the current repeat offsets. Any value is accepted at this point; a value is checked only
  when a match uses it (§3.6). Windows behaves so: the values 0, 0xFFFFFFFF and 0x7FFFFFFF are accepted when no match
  uses them (EX14-14), and a repeat match through a header value that is larger than the bytes produced is rejected
  (EX14-13). `makecab` writes its parser's state here, which can exceed the bytes produced so far: vector 1 of §4.6
  has R0 = 15 at the start of a CAB folder.
- The data bytes continue across frame boundaries without padding: when a frame ends inside the LZX block, the next
  block's payload continues with data bytes (EX2-11).
- **Padding byte.** If `Size` is odd, one padding byte follows the LZX block (S-PATCH 2.3.2.1; EX5-14). It belongs to
  no frame. A decoder consumes it immediately before it reads the next LZX block header, from the payload in which
  that header starts. So when the block's data ends inside a frame, the byte follows the data in the same payload;
  when the data ends exactly at a frame's end, the byte is the **first byte of the next payload**. Windows accepts
  only that placement: with the byte at the end of the earlier payload, or with no byte, it rejects the CAB folder
  (EX14-1). When no LZX block follows because the CAB folder ends, no byte is needed, and Windows accepts the CAB
  folder with or without one after the data (EX5-17); `makecab` writes one (vector 1 of §4.6).
- Bit mode resumes at the byte after the last data byte or, for an odd size, after the padding byte. That byte is a
  new word origin (§3.2); it can lie at an odd offset of a payload (EX14-1).

### 3.5 Tree lengths

For a range of elements `[first, last)` of a tree, with `len[]` holding the lengths this tree had after the previous
LZX block of the CAB folder (all zero at the start of the CAB folder; an uncompressed block leaves them unchanged):

```
ReadLengths(len, first, last):
    pre[0..19] ← 20 times bits(4)
    preCode ← canonical code of pre            // must be complete
    i ← first
    while i < last:
        c ← next element by preCode
        if c == 17: run ← 4 + bits(4);  value ← 0
        elif c == 18: run ← 20 + bits(5); value ← 0
        elif c == 19: run ← 4 + bits(1)
                      c2 ← next element by preCode; if c2 > 16: error
                      value ← (len[i] − c2 + 17) mod 17
        else: run ← 1; value ← (len[i] − c + 17) mod 17
        if i + run > last: error
        len[i .. i+run) ← value
        i ← i + run
```

The difference is **old minus code** (S-PATCH 2.5; S-SDK's "plus" is wrong, EX5-14). For code 19 the value is
computed once, from the old length of the run's first element. The main tree is sent in two ranges, `[0, 256)` and
`[256, 256 + 8·S)`, each with its own pretree. The checks `i + run > last` and `c2 > 16` are FileCat's rules for a
malformed stream; no source states them and Windows was not probed with such streams.

### 3.6 Tokens

Until the LZX block's `Size` bytes are produced:

```
e ← next element by the main tree
if e < 256: output byte e
else:
    e ← e − 256;  h ← e & 7;  slot ← e >> 3
    length ← (h == 7) ? (next element by the length tree) + 9 : h + 2
    if slot == 0: offset ← R0
    elif slot == 1: offset ← R1; swap R0, R1
    elif slot == 2: offset ← R2; swap R0, R2
    else:
        f ← footerBits(slot)
        if type is aligned and f ≥ 3:
            formatted ← base(slot) + (bits(f − 3) << 3) + (next element by the aligned offset tree)
        else:
            formatted ← base(slot) + bits(f)
        offset ← formatted − 2
        R2 ← R1; R1 ← R0; R0 ← offset
    copy `length` bytes from `offset` back, one byte at a time (the ranges may overlap)
```

The aligned element is used when the footer has **3 or more** bits (the prose of both documents; their pseudocode's
"more than 3" is wrong, EX5-14). A slot above `S(w) − 1` cannot occur, because the main tree has no element for it.

Constraints, each an error when broken:

- a match must not extend past the end of the current frame (S-SDK states it for the compressor; Windows rejects a
  stream that does it, EX14-6);
- a match must not extend past the end of the LZX block (FileCat's rule; a block's size is the count of its bytes);
- the offset, an unsigned number, must be at most W − 3 (S-PATCH 2.6.1; Windows accepts W − 3, EX14-7) and at most
  the number of bytes produced so far in the CAB folder, **including** the bytes already decoded in the current frame
  (EX10-11, EX14-13). This is checked for every match, whether the offset is explicit, comes from an earlier match or
  was read from an uncompressed block's header;
- the offset must be at least 1. This is FileCat's rule. An explicit offset is never 0, because slots 0 to 2 are the
  repeat offsets; a 0 can only come from an uncompressed block's header. Windows does not reject it: it copies the
  bytes that lie in its window at the write position, which are zeros at the start of a CAB folder (EX14-13). The
  documented range starts at 1, no encoder writes 0, and FileCat refuses the stream instead of reproducing that
  reading of unwritten window bytes.

### 3.7 Frames

A frame that ends in bit mode (inside or at the end of a verbatim or aligned offset block) is followed by 0 to 15
padding bits, up to the next word boundary counted from the current word origin (S-SDK "Cab Block Size"). A frame that
ends in the data of an uncompressed LZX block, or exactly at the end of one, has no such padding. The next frame
begins at the first byte of the next block's payload.

Bytes left in a payload after its frame is complete are ignored by Windows (EX12-6); FileCat's reader ignores them
too. The strict catalog refuses them (`UnusedBlockBytes`), with one exception: exactly one byte after the data of an
odd uncompressed LZX block in the last payload of a CAB folder is that block's padding byte.

### 3.8 E8 translation

On when the header bit is 1. It is applied to a frame's bytes after decoding them (and by an encoder before
compressing them). The window always holds the translated form, which is what matches refer to.

```
Untranslate(frame, frameOffset, blockIndex, size):       // frame: this block's bytes; size: unsigned 32-bit
    if blockIndex ≥ 32768 or frame.Length ≤ 10: return
    i ← 0
    while i < frame.Length − 10:
        if frame[i] ≠ 0xE8: i ← i + 1; continue
        value ← signed 32-bit little-endian at frame[i+1 .. i+5)
        cur ← frameOffset + i                             // 64-bit arithmetic
        if value ≥ −cur and value < size:
            rel ← (value ≥ 0) ? value − cur : value + size
            store the low 32 bits of rel at frame[i+1 .. i+5)
        i ← i + 5
```

In code the two routines are `internal static void CabLzxDecoder.Untranslate(Span<byte> frame, long frameOffset,
int blockIndex, uint size)` and `internal static void CabLzxEncoder.Translate(Span<byte> frame, long frameOffset,
int blockIndex, uint size)`; their tests call them directly.

`frameOffset` is the number of uncompressed bytes of the CAB folder before this frame. `blockIndex` is the number of
blocks of the CAB folder before this one: Windows counts **blocks**, not bytes (EX12-8: with 16,384-byte frames the
block with index 32,768 is not translated although its offset is only 0x20000000). For 32,768-byte frames the two
readings agree (EX5-12). The last 10 bytes of a frame are never the start of a translated sequence, and a frame of 10
bytes or fewer is not translated (S-PATCH 2.2.2; EX5-12; S-SDK's "6" is wrong). The size is compared as an unsigned
number (EX12-7).

The forward direction, used by the encoder:

```
Translate(frame, frameOffset, blockIndex, size):
    same loop, with:
        rel ← signed 32-bit at frame[i+1 .. i+5)
        if rel ≥ −cur and rel < size − cur: store rel + cur
        elif rel ≥ size − cur and rel < size: store rel − size
```

## 4. LZX decoder (`CabLzxDecoder`)

### 4.1 State

| Field | Size | Initial value |
|---|---|---|
| `window` | 2^w bytes; one array per reader, Test run or strict catalog, kept across its CAB folders and replaced only by a larger one; never shared between readers | Not read before it is written in the current CAB folder (the offset checks of §3.6 guarantee it), so a reused window is not cleared |
| `position` | Index into `window` | 0 |
| `produced` | 64-bit count of bytes produced in the CAB folder, advanced with every byte | 0 |
| `blocks` | Count of blocks decoded | 0 |
| `r0`, `r1`, `r2` | Unsigned 32-bit | 1, 1, 1 |
| `mainLen[656]`, `lengthLen[249]`, `alignedLen[8]` | bytes | 0 |
| Decode tables for the three trees and one pretree | See §4.3 | Empty |
| `lzxType`, `lzxRemaining`, `lzxSize` | Current LZX block | 0 (none) |
| `padPending` | An odd uncompressed LZX block has ended and its padding byte has not been consumed | false |
| `headerRead`, `e8`, `e8Size` | | false |

Memory at w = 21: the window (2,097,152 bytes), the three length arrays, and the decode tables (65,536 16-bit
entries for the main tree, 65,536 for the length tree, 32,768 for the pretree in use, 128 for the aligned tree):
about 2.4 MiB (C-LZX-DEC-MEM).

A reader, a Test run and the strict catalog each keep one LZX decoder, one MSZIP decoder and one payload buffer
(`CabDecoderSet`) and use them for every CAB folder they decode in turn: `Reset(w)` starts a new CAB folder with the
initial values above, the length arrays cleared and the window kept when it is large enough. A cabinet of many small
CAB folders then costs what their data costs, not 2.4 MiB of allocation and clearing for each CAB folder (65,535 per
cabinet, 1,048,576 per set). One decoder of a set is in use at a time; making the next one retires the previous, whose
further use throws.

### 4.2 Algorithm

```
DecodeBlock(payload, output):                      // output.Length = n, 1 to 32,768
    reader ← CabBitReader(payload, 0, words: true)
    headers ← 0
    if not headerRead:
        headerRead ← true
        e8 ← bits(1) == 1
        if e8: e8Size ← bits(16) << 16 | bits(16)
    done ← 0
    while done < n:
        if lzxRemaining == 0:
            if padPending: take one payload byte at the reader's position; restart the reader after it; padPending ← false
            headers ← headers + 1; if headers > C-LZX-HEADERS-PER-FRAME: error
            ReadLzxBlockHeader()                   // §3.4; for type 3 this also reads R0..R2 as bytes
        take ← min(lzxRemaining, n − done)
        if lzxType == 3:
            copy `take` raw bytes from the payload to output and to the window; restart the reader after them
            lzxRemaining −= take; done += take; produced += take
            if lzxRemaining == 0: padPending ← lzxSize is odd
        else:
            decode tokens (§3.6) until `take` more bytes are produced, advancing `produced` with every byte;
                a match longer than what is left of `take` is an error
            lzxRemaining −= take; done += take
    if the last thing decoded was a token: reader.AlignWord()
    LastConsumed ← reader.Position
    if e8: Untranslate(output, produced − n, blocks, e8Size)      // on output only, never on the window
    blocks += 1
```

Reading rules:

- "Restart the reader after byte b" means `reader ← CabBitReader(payload, b + 1, words: true)`: the next byte is a new
  word origin. A raw byte or a padding byte that is not in the payload is the error CAB-E-LZX-SHORT, as is an
  `Overrun` of the reader (§1).
- For type 3, `ReadLzxBlockHeader` reads the 27 header bits, skips the 1 to 16 padding bits, takes the 12 bytes of R0
  to R2 from `reader.Position`, and restarts the reader after them. The data bytes follow.
- A frame that starts while an uncompressed LZX block's data is unfinished continues copying raw bytes from byte 0 of
  its payload.
- A table-driven decoder looks ahead up to 16 bits (`Peek`); bits beyond the payload read as zero for look-ahead only.
- The window is circular: a match source is `(position − offset) mod W`.
- After the last block of a CAB folder `padPending` may be true; the property `bool PadPending` lets the strict catalog
  apply the exception of §3.7.
- On confirmed end of the complete logical CAB folder, `FinishFolder()` requires `lzxRemaining == 0` or throws
  CAB-E-LZX-SHORT. A full last frame can still have fewer bytes than its LZX block declared (§3.4). A missing
  continuation reports CAB-E-SET first. A member read stopping at its own end can return already decoded bytes.
  Test and strict admission must finalize the folder, including when the last member ended on that frame.

### 4.3 Decode tables

For each tree, after its lengths are read: verify completeness (§3.2: the sum of `2^(16 − length)` over non-zero
lengths must be 65,536, or all lengths must be zero); build a table indexed by the next `maxLength` bits that gives
the element and its length (65,536 entries for main and for length, 128 for aligned, 32,768 for a pretree). Building
is linear in the table size. One LZX block header builds at most the main table, the length table, three pretree
tables and the aligned table: 2 × 65,536 + 3 × 32,768 + 128 = 229,504 table writes.

### 4.4 Errors

| Condition | Message key (`UI_TEXT.md` §8.2) |
|---|---|
| LZX block type not 1, 2 or 3; size 0; more than C-LZX-HEADERS-PER-FRAME LZX block headers in one frame | CAB-E-LZX-BLOCK |
| A code set that is neither complete nor empty; an element read from an empty code set; a run that overflows its tree; code 19 followed by a code above 16 | CAB-E-LZX-TREE |
| A match offset of 0, greater than the bytes produced so far, or greater than W − 3; a match past the frame or the LZX block | CAB-E-LZX-MATCH |
| A bit or byte needed beyond the payload | CAB-E-LZX-SHORT |

### 4.5 Work bound

Per block: at most 32,768 tokens; each token reads at most 16 + 16 + 17 + 7 bits; at most C-LZX-HEADERS-PER-FRAME
(64) LZX block headers, each costing at most the 229,504 table writes of §4.3. `makecab` output has at most a few
block headers per megabyte (EX2-11), and FileCat's encoder at most one per frame. The limit of 64 is FileCat's rule,
a bound on work; a conforming stream with more headers in one frame would be refused, and none was seen. This is the
LZX part of C-CODEC-BLOCK-WORK.

### 4.6 Test vectors

`typeCompress` is 0x0F03 (window 15) for all of them. "Checksum" is the block checksum of `FORMAT.md` A.7 for a record
without reserve.

1. `makecab`, the 45-byte input of §2.4 (EX12-3). Payload, 66 bytes:
   `5b80808d0030d0020f0000000100000001000000` followed by the 45 input bytes and `00`. Reading: the words are
   0x805B, 0x8D80, 0x3000, 0x02D0; header bit 1; size 0x00B71B00 = 12,000,000; type 3; block size 45; 4 padding
   bits; R0 = 15, R1 = 1, R2 = 1 (`makecab` writes its parser's state); 45 data bytes; one padding byte, which is the
   one byte the strict catalog's exception of §3.7 allows (`LastConsumed` is 65, `PadPending` true). Checksum
   0xD7459366.
2. The uncompressed block of S-PATCH section 3 without its chunk prefix: payload, 20 bytes,
   `0030300001000000010000000100000061626300` decodes to `abc` at any window; Windows accepts it (EX12-4).
3. `makecab`, a verbatim block (EX14-8). Input, 312 bytes: the 52 ASCII bytes
   `FileCat CAB test vector: abcabcabcabc abcabcabcabc. ` six times (SHA-256
   `6189b587bab65e536181d9a2e174085af2fdc488a19a6b4a62229c0b5bcca72d`). Payload, 90 bytes, checksum 0x1FFDB5A9:
   `5b80808d0010811300000000520000450e44fb5b6b0f152d7161635922e2172bbf7f10ce00000000900101000d90e601463eaf51aadf00100000000001000898bb6abeef56fa6c9d5c516424e71c8bbef13db4005f6e873f6cfb`.
   Reading: header bit 1, size 12,000,000; one verbatim block of 312 bytes starting at bit 33; 28 literals and 5
   matches, one of them through R0, the longest 257 bytes, offsets 3 to 52.
4. A verbatim block that Windows accepts (EX14-8), header bit 0. Input, 47 bytes:
   `abcabcabcabcabcabcabcabc-xyzxyzxyzxyz-abcabcabc`. Payload, 58 bytes, checksum 0x24B2FB9E:
   `0010f00200000000000000220601ea77f7022cdf00000000000080004308b938f739ccdf000000000000000042887ddedff737333ca614a60040`.
   Tokens: `a`, `b`, `c`, match (21, offset 3), `-`, `x`, `y`, `z`, match (9, offset 3, coded through R0), `-`, match
   (9, offset 23).
5. The same input and tokens as an aligned offset block (EX14-8). Payload, 60 bytes, checksum 0x6E36841A:
   `0020f202004000000000000022000100770602eadff7002c0000000000000880384339b9dff700cc0000000000008800de42f77d33dfa637a63c0015`.
6. An uncompressed block of one byte followed by a verbatim block (EX14-13), header bit 0. Payload, 64 bytes,
   checksum 0xD47F488E, decodes to `aaaa`:
   `0030100001000000010000000100000061000020600000000000000002000f02ffffc8ff00000000000008002d04dff7e07c00000000000001000301ffff78ff`.
   Reading: an uncompressed block of size 1 with R0 = R1 = R2 = 1, the byte `61`, its padding byte, then a verbatim
   block of size 3 whose one token is a match of 3 bytes through R0.
7. Refusals. From vector 2: type bits changed to 0 (first byte pair `0000`) → CAB-E-LZX-BLOCK; size field 0 (bytes
   `00300000…`) → CAB-E-LZX-BLOCK; payload cut to 12 bytes → CAB-E-LZX-SHORT. From vector 6: byte 4 changed to `00`
   (R0 = 0) → CAB-E-LZX-MATCH (Windows extracts `61 00 00 00`, EX14-13); byte 4 changed to `02` (R0 = 2, one more
   than the bytes produced) → CAB-E-LZX-MATCH (Windows rejects it too). A code set that is not complete →
   CAB-E-LZX-TREE, built by the test stream writer of `TESTS.md` §1.1.
8. Differential vectors come from the fixtures of `TESTS.md` §3 (`makecab` output at every window for the corpus
   files), where the expected output is the corpus file itself.

Vectors 3 to 6 pin the tree path: the pretree delta, the order of the trees in an aligned offset block, the
repeat-offset handling and the padding byte inside a frame. A decoder that follows a wrong reading of any of them
does not reproduce the inputs. They do not pin the rule for a footer of exactly three bits in an aligned offset
block: the one such footer, the last match of vector 5, copies the same bytes under both readings (offset 23
through the aligned tree, offset 26 as three plain bits, both inside the run of `abc`). EX5-14 decided that rule on
`makecab`'s output. The tests pin it with a stream of the test writer whose bytes differ under the other reading,
and Windows extracts a cabinet with such a match in the FDI lane (`TESTS.md` §2.4 and §2.33).

## 5. LZX encoder (`CabLzxEncoder`)

FileCat's own code (MIT), written from §3 and from general compression literature (`SOURCES.md` §7). No other LZX
encoder is a source. The design below is complete: the implementer builds it as written. Package WP-L5 tries the ordered production tuples of §5.10 against the gates of §7.3. The final values are recorded in the main plan's constants table and
pinned by a test. Anything else that has to change to pass a gate is a plan revision (main plan §8, stop conditions).

### 5.1 Interface

```
internal enum CabLzxLevel { Normal = 2, Best = 3 }       // the profile's level numbers; "Best" is the dialog's "Smaller"

internal enum CabLzxParse { Optimal, Greedy, Literals }  // Greedy and Literals: for tests and the fuzz target only

internal sealed class CabLzxEncoder
    CabLzxEncoder(int unitFrames = UnitFrames, int blockUnits = BlockUnits)
                                                        // tests may select other unit geometry; product uses the first passing tuple
    void Encode(int windowExponent, CabLzxLevel level, Stream input, long length,
                Action<ReadOnlyMemory<byte>, int> writeBlock, CancellationToken ct)
    internal CabLzxParse Parse { get; set; }             // Optimal unless a test sets it; the product never sets it
    internal int FrameGuardCount { get; }                // how often the frame guard of §5.6 acted in the last Encode
```

`Parse` selects where the tokens come from. `Optimal` is the parser of §5.5. `Literals` makes every byte a literal
token. `Greedy` takes, at each position, the longest match the match finder of §5.4 returns and otherwise a literal.
On a tied length take the smallest offset. Emit the first matching repeat index (0, 1, 2) when possible, otherwise
an explicit offset. Advance the repeat state exactly as §3.6 specifies; literals leave it alone.
The two test parsers are the ones packages WP-L1 and WP-L2 build first; they stay in the code because they give the
block, code and guard logic predictable tokens (§5.9) and let the fuzz target `cab-lzx-roundtrip` reach token streams
the cost-based parser never produces. Everything after the parser (§5.6 to §5.8) is the same code for all three.

`Encode` first resets all state (§5.11), then reads exactly `length` bytes from `input` and calls
`writeBlock(payload, cbUncomp)` once per frame, in order; the memory it passes is valid only during the call.
`windowExponent` is 15 to 21 and `length` is 1 to 0x7FFF8000; other values throw `ArgumentOutOfRangeException`. An
`input` that ends early throws `EndOfStreamException`; the caller's own length check turns a short or long input into
`SourceChanged`, as for every other method. One instance serves every encoded CAB folder of a job, one `Encode` call
after another; it is not used from two threads.

### 5.2 Positions, buffer and units

- A *position* is the absolute offset of a byte in the CAB folder's uncompressed data. It fits a signed 32-bit
  integer because a CAB folder holds at most 0x7FFF8000 bytes. −1 means "none".
- A *unit* is C-LZX-UNIT-FRAMES consecutive frames (selected value 4), `U` = this count × 32,768, or what is left of the CAB folder. Units
  are the granularity of parsing statistics and of LZX block boundaries: every LZX block FileCat writes starts and
  ends on a unit boundary, so it starts and ends on a frame boundary.
- The data buffer holds the current unit and at least `H = max(W, (C-LZX-BLOCK-UNITS − 1) × U)` bytes before it:
  matches need the last `W` bytes, and the frame guard of §5.6 needs the bytes of the open block. Its capacity is
  `2 × 2,097,152 + U` bytes at every window (4,325,376 with the selected unit); when the next unit does not fit, the last `H` bytes move to
  the front. All tables hold absolute positions, so nothing is rebased; a buffer index is the position minus the
  position of the buffer's first byte.

Per unit, in this order: read; translate (§5.3); find matches (§5.4); parse (§5.5); decide blocks and emit what
closed (§5.6, §5.8).

### 5.3 E8 translation

Always on. The stream header carries the bit 1 and the size 12,000,000 (C-LZX-E8-SIZE), the value `makecab` writes
for every kind of data (EX2-11), and every frame whose block index is below 32,768 is passed through `Translate`
(§3.8) in the buffer before match finding.

FileCat does not decide per CAB folder whether to translate. Such a decision would have to be taken from the first
bytes of a CAB folder, before anything is written, and the measurements speak against it (EX14-10): machine code
compiled for x64 has few call-like sequences (one per 6,241 bytes at the start of corpus item C3, against one per 19
bytes in generated x86-like code), so a density test cannot tell code from data; and a CAB folder that begins with
text and continues with code, as the solid layout of §7.3 does, would lose translation for the code. Translation
changes a byte sequence only where `E8` is followed by a 32-bit value between minus the position and 12,000,000;
EX14-10 found no such sequence in the first 131,072 bytes of C1 and of C2. Leaving it on therefore costs the 32 bits
of the header field, and it keeps the size comparison with `makecab` a comparison of the encoders alone.

### 5.4 Match finder

Two structures, both over the translated buffer. `maxOffset` is `W − 4`: the largest offset the encoder writes, one
less than the decoder's limit, so that it satisfies the text of S-SDK as well as S-PATCH (§3.1).

**Two-byte table.** `last2[65,536]`: the most recent position whose two bytes have this value, −1 at first. For
position `p` with at least 2 bytes left in its frame: candidate `(2, p − last2[key])` if `last2[key] ≥ 0` and that
offset is at most `maxOffset`; then `last2[key] ← p`.

**Binary trees.** `root[2^18]` (C-LZX-HASH-BITS; hash of three bytes: `((b0 << 10) XOR (b1 << 5) XOR b2) & 0x3FFFF`),
−1 at first, and two links per window position, `lower[p & (W−1)]` and `higher[p & (W−1)]`. For position `p` whose
frame has at least 3 bytes left, with `limit = min(257, frameEnd − p)`:

```
InsertAndFind(p, limit, depth) → matches:
    cur ← root[h]; root[h] ← p
    lowSlot ← &lower[p]; highSlot ← &higher[p]        // where the next smaller / larger node will hang
    best ← 2
    loop:
        if cur < 0 or p − cur > maxOffset or depth == 0:
            *lowSlot ← −1; *highSlot ← −1; return
        depth ← depth − 1
        len ← 0                         // verify this candidate from its first byte
        while len < limit and buf[cur + len] == buf[p + len]: len ← len + 1
        if len > best: report (len, p − cur); best ← len
        if len == limit:
            *lowSlot ← lower[cur]; *highSlot ← higher[cur]; return
        if buf[cur + len] < buf[p + len]:
            *lowSlot ← cur; lowSlot ← &higher[cur]; cur ← higher[cur]
        else:
            *highSlot ← cur; highSlot ← &lower[cur]; cur ← lower[cur]
```

`&lower[x]` and `&higher[x]` stand for the link entries of position `x`, at index `x & (W−1)`. Every reported match
is verified from byte zero. A shorter comparison near a frame boundary can replace a node and retain its children.
Subsequent searches cannot infer a common prefix from ancestor lengths (EX-ASTRA-2). The binary tree skips the
last two positions of a frame. The two-byte table still accepts the penultimate position. A link is read only from a node reached from `root`, and such a
node is at most `maxOffset` behind `p`, so its links were written when it was inserted in this `Encode` call.

**Match list for the parser.** From the reports (lengths strictly increasing) and the two-byte candidate: going from
the longest to the shortest, replace each offset by the smallest offset of any equal or longer match; drop an entry
whose offset equals that of the next longer entry. If more than C-LZX-CACHE (32) entries remain, keep the shorter
half and the longer half of the limit (the shortest `floor(limit/2)` and longest `limit − floor(limit/2)` entries). An entry is a 32-bit offset and a 16-bit
length, stored in 8 bytes. The lists of one unit are kept in a match cache until the unit's parsing is done.

### 5.5 Parser

A shortest-path search over each frame, with bit costs taken from *price tables* `mainPrice[]` and `lengthPrice[]`
(integers, in bits).

`price(len, choice)`, where `choice` is a repeat index k (0, 1 or 2) or an explicit offset q:

- repeat k: `mainPrice[256 + 8·k + min(len − 2, 7)] + (len ≥ 9 ? lengthPrice[len − 9] : 0)`;
- explicit q, with `s` the slot of `q + 2`:
  `mainPrice[256 + 8·s + min(len − 2, 7)] + (len ≥ 9 ? lengthPrice[len − 9] : 0) + footerBits(s)`.

```
ParseFrame(n, frameStart, start state (r0, r1, r2)) → tokens, end state:
    cost[0] ← 0; cost[1..n] ← ∞; state[0] ← (r0, r1, r2); next ← 0
    for i from 0 to n − 1, when cost[i] < ∞ and i ≥ next:
        (r0, r1, r2) ← state[i];  limit ← min(257, n − i);  pos ← frameStart + i
        for k in 0, 1, 2:
            L[k] ← 0 when r_k > pos, when r_k > maxOffset, or when r_k equals r_j for a j < k;
                   otherwise the common length at offset r_k from i, up to limit (0 when it is below 2)
        F. if limit == 257 and (L[0], L[1] or L[2] is 257, or the longest cached match of i whose offset is none of
               r0, r1, r2 has length 257):
               among those candidates of length 257, in the order k = 0, 1, 2, cached match, take the first with the
                   lowest price(257, choice)
               relax(i + 257, cost[i] + that price, the state after that choice)
               next ← i + 257
               continue with the next i
        A. relax(i + 1, cost[i] + mainPrice[byte at i], state[i])                                    // literal
        B. for k in 0, 1, 2 with L[k] ≥ 2:
               for len from 2 to L[k]: relax(i + len, cost[i] + price(len, k), state after repeat k)
               if extended: C(i, L[k], r_k, state after repeat k, cost[i] + price(L[k], k))
        D. prev ← 1
           for each cached match (len_m, q) of position i, in increasing len_m:
               if q is none of r0, r1, r2:
                   for len from prev + 1 to len_m: relax(i + len, cost[i] + price(len, q), (q, r0, r1))
                   if extended: C(i, len_m, q, (q, r0, r1), cost[i] + price(len_m, q))
               prev ← len_m
        E. if extended and i + 3 ≤ n and r0 ≤ pos + 1 and r0 ≤ maxOffset:
               L ← the common length at offset r0 from i + 1, up to min(257, n − i − 1)
               for len from 2 to L: relax(i + 1 + len, cost[i] + mainPrice[byte at i] + price(len, 0), state[i])
    walk the stored steps back from n to produce the tokens; the end state is state[n]

C(i, len_1, q, st, c):          // a match, one literal, then a match at the same offset (R0 of st is q)
    e ← i + len_1; if e + 3 > n: return
    L2 ← the common length at offset q from e + 1, up to min(257, n − e − 1); if L2 < 2: return
    for len from 2 to L2: relax(e + 1 + len, c + mainPrice[byte at e] + price(len, 0), st)

relax(j, c, st): if c < cost[j]: cost[j] ← c; state[j] ← st; remember the step
```

- "State after repeat k": k = 0 leaves the state; k = 1 swaps the first two; k = 2 swaps the first and third.
- A cached match's length never exceeds `limit`, because the match finder used the same frame end.
- **Step F** is the full-length rule: where a match of the greatest length exists, it is taken and the 256 positions
  it covers are not expanded. Without it, data with long repeats (zeros, a short period) would run the loops of B to
  E over 256 lengths at every position.
- A step records what the parser chose: a literal; a match with its length and its choice (repeat index or explicit
  offset); store the resolved distance for every match, including a repeat. One final token fits eight bytes (32-bit distance, 16-bit length, byte kind/repeat index, byte literal). For C remember a match, a literal and a repeat-0 match with both lengths; for E a literal and a repeat-0 match.
  The backward walk turns each step into its tokens. **A token stores the choice, not just the offset**: a literal
  byte, or a length with a repeat index, or a length with an explicit offset. The emitter writes exactly that (§5.8).
  Because B skips a repeat index whose offset equals an earlier one, and D skips an offset that equals a repeat
  offset, the elements the parser counts are the elements the emitter writes.
- A relaxation needs strictly smaller cost, and the candidates are tried in the order written: F alone; otherwise A;
  B for k = 0, 1, 2, each followed by its C; D in increasing length, each followed by its C; E. The result is
  therefore deterministic.

**Passes.** Each unit is parsed `passes` times (§5.10), every pass from the unit's start state. Prices for the first
pass are the code lengths that the previous unit's final tokens would get (§5.7), or, for the first unit of a CAB
folder, the defaults: 8 for every literal, 10 for every match element of the main tree, 7 for every length element
(C-LZX-PRICE-DEFAULTS). Each later pass uses the code lengths of the previous pass's tokens for this unit. An element
that did not occur gets the price `min(16, longest length in that tree's code + 1)`; when no length element occurred
at all, the length tree keeps the default 7.

The tokens of the last pass are the unit's result, together with its histograms (main, length, and the low three
footer bits of every explicit match whose footer has at least 3 bits), its start state and its end state. The parse
of the next unit starts from that end state, whatever block the unit ends up in (§5.6).

### 5.6 LZX blocks

An *open block* is a run of whole units that will share one set of codes. Build §5.7 lengths from the token
histograms `h`. Select the type by the aligned-versus-verbatim comparison below (verbatim on a tie).
`tokenBits(h)` sums the chosen main and length code widths times symbol counts and the emitted explicit
footer bits, counting an aligned code in place of its low three bits when applicable. `treeBits(h, base)` counts
the 27-bit LZX header, 24 aligned-tree bits when applicable and the three tree-length ranges sent against
`base` (§5.7 in counting mode). The heuristic excludes stream header and frame padding. The guard measures
actual payload bytes including both. `inForce` is the set of lengths the
decoder holds: those of the last compressed block emitted, zeros at the start of the CAB folder.

After a unit `k` is parsed:

1. **Uncompressed?** `raw = 8 × bytes(k) + 139` (the 27-bit header, at most 16 padding bits, 96 bits of repeat
   offsets). `own = tokenBits(k) + treeBits(k, base)`, where `base` is the lengths of the open block's merged
   histograms when a block is open and `inForce` otherwise. If `own ≥ raw`: the open block closes and is emitted, and
   then unit `k` is emitted as an uncompressed LZX block of its own.
2. **Otherwise, join or split.** If no block is open, `k` opens one. Otherwise, with `B` the open block's merged
   histograms: `merged = tokenBits(B + k) + treeBits(B + k, inForce)`;
   `split = tokenBits(B) + treeBits(B, inForce) + tokenBits(k) + treeBits(k, lengths of B)`. If
   `split < merged`, `B` closes and is emitted and `k` opens a new block; else `k` joins `B`.
3. A block closes and is emitted in any case when it holds C-LZX-BLOCK-UNITS units (selected value 16, 2,097,152 bytes), and at
   the end of the CAB folder.

When a compressed block closes:

- **Codes** are built from its merged histograms (§5.7).
- **Verbatim or aligned.** `aligned = 24 + Σ alignedCount[v] × alignedLength[v]`; `verbatim = 3 × Σ alignedCount[v]`.
  The block is an aligned offset block when `aligned < verbatim`.
- **Frame guard.** Compute the exact payload size of each frame of the block under these codes: the block's first
  frame includes the block header and the trees, and the CAB folder's first frame the stream header. If a frame
  would exceed C-LZX-FRAME-MAX (36,864 bytes; FDI accepts 38,912, EX5-3), let `u` be the unit that holds the first
  such frame. Then, in this order: the units before `u`, if any, are emitted as one block **with the codes and the
  type already computed**, so their frames keep the sizes just computed, all within the limit; unit `u` is emitted as
  an uncompressed block; the units after `u`, if any, are treated as a block that closes now: codes, type and this
  guard are computed for them anew. Each application removes at least one unit, so the rule ends.

An uncompressed frame is at most 32,789 bytes (8 bytes of stream and block header with padding in the worst case, 12
bytes of repeat offsets, 32,768 data bytes, one padding byte), so every payload FileCat writes is at most 36,864
bytes.

**Repeat offsets across blocks.** Block decisions never change the chain of parse states: unit `k + 1` is parsed
from the end state of unit `k`'s parse, also when unit `k` is emitted uncompressed and its tokens are discarded, and
also when the frame guard turns it into an uncompressed block later. The header of an uncompressed block carries the
end state of its unit's parse as R0, R1, R2, which is exactly the state the next unit's tokens are built on. The
decoder loads those values (§3.4) and checks one only when a match uses it; each is an offset of a match inside the
data already written, or still the initial 1. `makecab` also writes values its parser reached: vector 1 of §4.6 has
R0 = 15 before any byte.

### 5.7 Codes

**Lengths.** Length-limited prefix codes by the package-merge method (Larmore and Hirschberg, `SOURCES.md` §7), with
the limits 16 (main, length), 7 (aligned) and 15 (pretree):

```
Lengths(count[0 .. m), limit) → length[0 .. m), all 0 at first:
    used ← the elements with count > 0, sorted by (count, element number)
    if used is empty: length[0] ← 1; length[1] ← 1; return
    if used has one element e: length[e] ← 1; length[e == 0 ? 1 : 0] ← 1; return
    leaves ← one item per element of used, in that order: (weight = its count, members = that element)
    level ← leaves
    repeat limit − 1 times:
        packages ← for j = 0, 1, …, floor(|level| / 2) − 1:
                       (weight = level[2j].weight + level[2j+1].weight, members = those of both, as a multiset)
        level ← leaves and packages merged by weight; on equal weight a leaf comes before a package;
                items of one kind keep their order
    for each of the first 2 × |used| − 2 items of level: for each member e, once per occurrence: length[e] ← length[e] + 1
```

- With no element used, elements 0 and 1 get length 1: S-SDK asks for "the two Huffman codes 0 and 1" in that case.
  Windows also accepts an empty tree (EX5-6); the two codes cost a few bits and satisfy every reader.
- With one element used, a second element gets a code of length 1, because Windows rejects a one-code set (EX5-6).
- Otherwise the result is complete (the sum of 2^(−length) is 1), because every tree has at most 2^limit elements.

Worked examples (EX14-11), with the codes of §3.2:

| Counts, by element | Limit | Lengths | Codes |
|---|---|---|---|
| 45, 13, 12, 16, 9, 5 | 16 | 1, 3, 3, 3, 4, 4 | 0, 100, 101, 110, 1110, 1111 |
| 1, 1, 2, 3, 5, 8, 13, 21 | 4 | 4, 4, 4, 4, 3, 3, 2, 2 | 1100, 1101, 1110, 1111, 100, 101, 00, 01 |
| 1, 1, 2, 3, 5, 8, 13, 21 | 16 | 7, 7, 6, 5, 4, 3, 2, 1 | 1111110, 1111111, 111110, 11110, 1110, 110, 10, 0 |
| 3, 3, 3, 3, 3 | 16 | 3, 3, 2, 2, 2 | 110, 111, 00, 01, 10 |
| 7, 0, 0, 0 | 16 | 1, 1, 0, 0 | 0, 1 |
| 0, 0, 0, 0 | 16 | 1, 1, 0, 0 | 0, 1 |

**Sending a tree** (the inverse of §3.5), for a range `[first, last)`:

```
i ← first
while i < last:
    run ← number of consecutive elements from i with the same new length v (within the range)
    if v == 0 and run ≥ 20:  emit op (18, min(run, 51) − 20 in 5 bits);  i ← i + min(run, 51)
    elif v == 0 and run ≥ 4: emit op (17, min(run, 19) − 4 in 4 bits);   i ← i + min(run, 19)
    elif run ≥ 4:            emit op (19, min(run, 5) − 4 in 1 bit), then op ((old[i] − v + 17) mod 17);  i ← i + min(run, 5)
    else:                    emit op ((old[i] − v + 17) mod 17);  i ← i + 1
build the pretree code with Lengths(counts of the ops, 15), the op that follows a 19 counted too;
write its 20 lengths in 4 bits each; write the ops
```

Example (EX14-11): old lengths all 0; new lengths 0, 0, 0, 0, 0, 0, 3, 3, 3, 3, 3, 2, 0, 0, 0, 0, 0, 0, 0, 0, 4, 4,
5, 5. Operations: 17 with extra 2 (six zeros); 19 with extra 1, then 14 (five times 3: (0 − 3 + 17) mod 17); 15 (the
2); 17 with extra 4 (eight zeros); 13; 13; 12; 12.

Tree lengths persist across the LZX blocks of a CAB folder as §3.5 says; after an uncompressed block they are
unchanged.

### 5.8 Emission

The stream header of §3.3 (bit 1, then 12,000,000 as two 16-bit halves) precedes the first block's header in the
first frame.

**Compressed block:** the header (3 bits of type, 24 bits of size); for an aligned block the eight 3-bit lengths;
the main tree's two ranges and the length tree by §5.7; then the tokens frame by frame. A token is written as §3.6
reads it. A literal is its main code. A match is the main element `256 + 8·slot + min(len − 2, 7)`, then the length
element `len − 9` when `len ≥ 9`, then the footer: for a repeat index k the slot is k and there is no footer; for an
explicit offset q the slot is the one whose base is the largest not above `q + 2`, and the footer value is
`q + 2 − base(slot)` in `footerBits(slot)` bits, or, in an aligned block when the footer has 3 or more bits, its high
`footerBits(slot) − 3` bits followed by the aligned code of its low 3 bits. After each frame's last token the stream
is padded with zero bits to a word boundary and `writeBlock` is called.

The emitter keeps a mirror of (R0, R1, R2), updated as the decoder would, and set to the header's values after an
uncompressed block. For every match token it asserts that a repeat index refers to the offset the parser meant and
that an explicit offset equals none of the three. A failed assertion throws `InvalidOperationException`; it is a
defect, never output.

**Uncompressed block:** the header, 1 to 16 zero bits of padding, R0 to R2 by §5.6 (12 bytes), then per frame its
bytes, with `writeBlock` called per frame. If the block's size is odd, one zero byte follows the data in the last
frame's payload. That happens only for the last unit of a CAB folder, because every other unit has an even size, so
the byte is the last byte of the CAB folder's last payload: the placement `makecab` uses (vector 1 of §4.6), which
Windows accepts (EX5-17) and the strict catalog allows (§3.7).

### 5.9 Worst-case expansion

By the frame guard, a frame's payload is at most 36,864 bytes; the output bound used for the stage is
`blocks × (8 + 36,864)` (main plan C-CAB-BOUND-LZX).

A unit test drives the guard with `Parse = Literals` and a four-frame unit, where the tokens are known in advance. Its input is one unit
of 131,072 bytes: the first frame holds the byte values `i mod 256` for i = 0 to 32,767, and the other three frames
hold `61 62` repeated. Every byte is a literal, so the unit's code is built from these counts: 49,280 each for `61`
and `62`, and 128 for each of the other 254 values. Whatever the tie-breaking, one of the two frequent values gets a
1-bit code, the other a 2-bit code, and 252 of the rare values get 10 bits (the other two get 9). The whole unit
costs far less than its uncompressed size, so step 1 of §5.6 keeps it compressed; its first frame alone would need
more than 40,000 bytes, so the guard writes the unit as an uncompressed block. The test asserts `FrameGuardCount` = 1,
one uncompressed LZX block of four frames, every payload at most 36,864 bytes, a round trip through `CabLzxDecoder`,
and, in the interoperability run, that Windows extracts the cabinet. Retain this four-frame geometry in the test
driver and its Windows oracle if tuning changes the production unit size. Exercise the production geometry
separately for the size bound, round trip and interoperable output.

### 5.10 Levels and parameters

| Parameter | Normal (profile level 2) | Best (profile level 3) | Range for WP-L5 |
|---|---|---|---|
| Binary-tree depth per position (C-LZX-DEPTH) | 48 | 1,024 | 16 to 8,192 |
| Passes per unit (C-LZX-PASSES) | 2 | 4 | 1 to 8 |
| Extended steps C and E of §5.5 (C-LZX-EXTENDED) | off | on | on or off |
| Unit size in frames (C-LZX-UNIT-FRAMES) | 4 | 4 | 2, 4 or 8, the same for both levels |
| Block limit in units (C-LZX-BLOCK-UNITS) | 16 | 16 | 4 to 32, the same for both levels |
| Match cache entries per position (C-LZX-CACHE) | 32 | 32 | 16 to 32, the same for both levels |

Constraints on any combination: unit bytes × block limit ≤ 2,097,152 (so an LZX block fits the 24-bit size field, the
open block's bytes stay in the data buffer of §5.2, and the idle rule of §5.11 holds); and the memory computed by
§5.11 from the chosen values is at most C-LZX-ENC-MEM. WP-L5 records the final values in the main plan's §6.2 and in
its report; `CabLzxEncoderTests.Parameters_have_the_recorded_values` pins them.

WP-L5 tries the following finite schedule in order. Each tuple gives
`(unitFrames, blockUnits, cache; Normal depth/passes; Best depth/passes)`:
`(4,16,32; 48/2; 1024/4)`, `(4,8,32; 48/2; 2048/4)`, `(4,8,32; 64/2; 4000/4)`,
`(4,4,32; 96/3; 8192/6)`, `(2,8,32; 48/2; 4000/6)`, `(8,8,16; 64/2; 4000/4)`.
For every row Normal keeps C/E off and Best keeps them on. For each row first check memory, payload bounds and
determinism, then G-LZX-1/2 and G-LZX-5(a), then speed/memory and the five-extractor comparison. Retain the first
row that passes every condition with one production configuration across all windows and both layouts. Record each
tried row, measured failures and tool hashes. A wrong decoded byte, invalid stream or exceeded memory bound is
an implementation defect. If no valid row reaches the quality/speed targets, stop WP-L5 for a design revision.

Level 1 ("Fast") is not offered for LZX; MSZIP is FileCat's fast method. Not changeable in WP-L5: everything in §3,
E8 translation, step F, the frame guard, the code construction rules, and the determinism rules of §5.12.

### 5.11 Memory, work and cancellation

All arrays are allocated in the constructor, sized for window 21 and the parameter values. For
`U = unitFrames × 32768` and `B = unitFrames × blockUnits`, size the data buffer to `2 × 2097152 + U`,
the cache to `8 × U × cacheEntries`, token storage to `8 × 32768 × B` and frame staging to `36864 × B`.
Reserve token storage for both a pending block and the newly parsed unit together (a full block closes
immediately). Include per-position counts, per-frame parse/step arrays, histograms, trees, counts,
package-merge lists and all auxiliary buffers in the measured total. Store package references and leaf indices
and expand selected packages using preallocated stacks. For the selected tuple the major terms are the data buffer
4,325,376 bytes; tree links 2 × 4 × 2,097,152 = 16 MiB; roots 4 × 262,144 = 1 MiB; two-byte table 0.25 MiB; match
cache for one unit 131,072 × 32 × 8 bytes = 32 MiB; parse arrays for one frame (cost, state and step for 32,769
positions) under 1 MiB; tokens of one open block 2,097,152 × 8 bytes = 16 MiB; output of one block at most
64 × 36,864 bytes = 2.25 MiB. These terms total approximately 72.6 MiB before auxiliary buffers. The exact sum
of all arrays must fit C-LZX-ENC-MEM (80 MiB). `Encode` allocates nothing. The worker's
memory limits are 768 MiB and 1 GiB.

**Reset** at the start of `Encode`: `root` and `last2` are filled with −1; the tree lengths, histograms, price tables
and counters return to their initial values. The links and the buffers need no clearing (§5.4).

**Cancellation.** The token is checked before each unit, before each frame in every pass and in emission, and every
4,096 bounded inner work items (C-LZX-CANCEL-CALLS): a match-tree visit including its comparison of ≤257 bytes,
a parser relaxation or candidate visit, or a table/package/emission step. Reset the count on each check. A single
high-depth search therefore observes cancellation too. The parser's common-length comparisons of ≤257 bytes are not
counted on their own: each leads to the relaxations it allows (step E pairs at most 257 comparisons with 256
relaxations), and the at most three repeat comparisons of a position that allows none are bounded by the check
before each frame.

**Work.** Match finding visits at most `depth` nodes per position and compares at most 257 bytes at each. Parsing an
expanded position costs at most 3 × 256 relaxations in B, 256 in D, one comparison of at most 257 bytes and 256
relaxations for each of at most 35 calls of C, and 257 comparisons and 256 relaxations in E; step F replaces all of
that where a full-length match exists. Gates G-LZX-4 and G-LZX-5 measure the result on each kind of data.

**Idle rule.** The encoder reads one unit (65,536 to 262,144 bytes in the schedule) and emits at least once per
closed block (at most 2 MiB of input). Average speed does not bound the longest interval between worker protocol
frames. WP-L5 records the maximum interval between simulated proxied reads/stage writes on each speed input,
at both tested windows and levels, including the final flush. WP-W10 measures the real interval on the three
qualification platforms. Reaching the 30-second idle deadline fails the candidate even when average speed passes.

### 5.12 Determinism

The output is a function of the input bytes, the window, the level and the parameter values only. The implementation
uses integer arithmetic for all costs, no hash table whose iteration order matters, no threads, no clock and no
random numbers. A test encodes each corpus file twice and on each platform and compares SHA-256 values with a table
pinned in the test source (`TESTS.md` CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms). The table is
written by WP-L4 from a first run and updated by WP-L5 when a parameter changes; it detects drift between runs,
platforms and commits. That the output is correct is shown by the round-trip and acceptance tests, not by this table.

### 5.13 How the design meets OD-2

OD-2: at its best level, FileCat's LZX output is at least as small as `makecab`'s at the same window, for every window
from 15 to 21, on the corpus of §7.

What is known (EX11):

- A greedy parser with short hash chains is 9 to 23 percent larger than `makecab` on source text. `makecab`'s encoder
  is therefore not a simple one.
- A scratch prototype of §5.5 (cost-based shortest path with repeat-offset states, four passes, one verbatim block,
  hash chains of depth 400 instead of binary trees, no block decisions, a simple length limiter) is 0.2 to 0.5
  percent **smaller** than `makecab` on 1 MiB of C# source at windows 15, 18 and 21, and 0.06 to 0.9 percent
  **larger** on 1 MiB of Markdown.
- On the Markdown sample at window 21, raising the search depth to 4,000 cuts the gap from +0.57 to +0.18 percent,
  and cutting the stream into blocks of eight frames brings it to −0.01 percent. The extended steps add 0.03 percent.

The production design goes beyond the prototype in each direction the measurements point to: binary trees with depth
1,024 (a far more complete search than a chain of the same depth), block boundaries chosen by cost instead of fixed
(§5.6), aligned offsets chosen by exact footer cost and stored blocks by the §5.6 estimate, optimal length-limited codes, and statistics
carried from unit to unit. E8 translation is applied exactly as `makecab` applies it (§5.3), so it gives neither side
an advantage.

Whether that is enough is settled by the gates of §7.3, not by this argument. The margins seen so far are small,
which the main plan records as its first risk (R-1). If Best fails after WP-L5 has exhausted the specified candidates in §5.10,
the package stops for a plan revision; it does not weaken the gate, and CAB writing does not ship (OD-1).

## 6. Quantum (removed)

FileCat does not decode Quantum. The owner decided on 1 December 2026 (main plan §10.2, OQ-1) to drop Quantum
decoding after a further search found no specification and vectors that `SOURCES.md` §5 admits
(`docs/validation/cab-archive/QUANTUM_SCOPE_DECISION_20261201.md`). The quarantined decoder design that stood in
this section, its test vectors and its test-only encoder were withdrawn with that decision and are not part of this
specification. A Quantum CAB folder is listed; reading a file of it fails with CAB-E-QTM-NONE (`CabFolderDecoder`
refuses method 2), and a cabinet that has one is read-only (CAB-RO-18).

## 7. The corpus and the size gates

### 7.1 Corpus

Fixed here, before any encoder code exists. All git-derived items are taken from the blobs of commit
`1ec1207f5fe26d10be806a4896ab0cad49ff0af5`, not from a working tree, so line endings and later edits cannot change
them. "Sorted" means by the bytes of the path.

| ID | File name | Bytes | SHA-256 | Recipe |
|---|---|---|---|---|
| C1 | `text-source.txt` | 6,291,456 | `a048b2550c3c41ba3415a72e9581c86ceec7fc091d17dfe60afff2fe93675a45` | The blobs of every path under `src/FileCat.Core/` that ends in `.cs` (685 files), sorted, concatenated; the first 6,291,456 bytes |
| C2 | `text-docs.txt` | 2,713,735 | `6dad7bfc0bdfe056fa3dd2682499775ccb080dbefe39b8fa4862441e73f538cd` | The blobs of the 32 `.md` files directly in `docs/design/`, sorted, concatenated |
| C3 | `code-x64.bin` | 16,297,984 | `569a79b55140bc74306fcfb3162da5c1ecda686af646608e1a172b43c7e2e0aa` | `FileCat.Core.dll` compiled to x64 machine code (ReadyToRun) from that commit by the recipe of §7.2 |
| C4 | `compressed.bin` | 4,508,265 | `a182664e3936e03966bc6f810b0bf794b4c6806977b23cf1beb7656b6bb10745` | The blobs of the 24 `.png` and `.jpg` files under `docs/images/` and `docs/screenshots/`, sorted, concatenated |
| C5 | `repetitive.bin` | 4,194,304 | `eb1ca052cc19c47bf401bb350c8eb44a68fa717aa6905cec4ed2e7d50ee9c919` | With `b` the first 65,536 bytes of C1: for `i` from 0 to 63, a copy of `b` whose byte at index `(i × 1021) mod 65,536` is XORed with `i + 1`; the 64 copies concatenated |
| C6 | `sparse.bin` | 4,194,304 | `b00e86a6e3125196bb5a39e98d1d46126aedaee3e384c6812d8957035bb944d9` | 4,194,304 zero bytes; for each offset 1000, 5096, 9192, … (step 4,096) up to 4,194,288, sixteen bytes: two successive outputs of SplitMix64 seeded with 0x46434142, each little-endian |

SplitMix64: `state ← state + 0x9E3779B97F4A7C15; z ← state; z ← (z XOR (z >> 30)) × 0xBF58476D1CE4E5B9;
z ← (z XOR (z >> 27)) × 0x94D049BB133111EB; output z XOR (z >> 31)`, all modulo 2^64.

"x86 code built from this repository" (OD-2) is C3: FileCat builds no 32-bit code, and the machine code it does ship
is the ReadyToRun x64 image of its own assemblies (`eng/publish.ps1`). The main plan records this reading as decision
D-C08 and asks the owner to confirm it (OQ-7). Each item spans at least 82 frames and is larger than the largest
window.

**Weighting.** Bytes are not weighted: the measure is the sum of compressed payload bytes.

### 7.2 Building and freezing the corpus (package WP-L0)

The tool `eng/validation/cab-archive/CabCorpus` (a console project) builds the six files into a folder outside the
repository, verifies the six pinned hashes of §7.1, and writes `docs/validation/cab-archive/CORPUS.json`: for each
item its name, length and SHA-256, plus the commit, the SDK version and the command for C3. The file is UTF-8 JSON
with LF line ends and these properties: `schema` ("filecat-cab-corpus/1"); `commit`; `sdk`; `c3Command`, an array
with the lines of the recipe below, in which the two folders stand as `<export>` and `<out>`; and `items`, an array
of objects with `id` ("C1" to "C6"), `file`, `bytes` and `sha256` (lower-case hexadecimal), in the order of §7.1.
Add `x86Contingency`: null when the owner has confirmed C1–C6 before this freeze; otherwise an object with `id` C7, `file` `code-x86.bin`, `bytes`, `sha256`, `rid` `win-x86` and `command` in the same placeholder form as `c3Command`. Keep `items` C1–C6. The ledger records default-six, owner-confirmed-six, or owner-required-seven, separately from these immutable bytes.
C3's recipe:

```
git -c core.autocrlf=true archive 1ec1207f5fe26d10be806a4896ab0cad49ff0af5 | tar -x -C <export>
cd <export>
dotnet publish src\FileCat.Core\FileCat.Core.csproj -c Release -r win-x64 --self-contained false
    -p:PublishReadyToRun=true -p:DebugType=none -p:ContinuousIntegrationBuild=true -p:Deterministic=true
    -p:PathMap=<export>=/_/ -nodeReuse:false -o <out>
C3 = <out>\FileCat.Core.dll
```

with the .NET SDK that `global.json` pins (10.0.101), on Windows x64. `<export>` is the absolute path of the export
folder, written in `PathMap` exactly as the build sees it; `<out>` is a new folder outside `<export>`. `git archive`
converts line ends as a checkout does. The commit's own `.gitattributes` fixes CR LF for `.cs`, `.csproj` and
`.props` files on every machine; `core.autocrlf=true`, the setting of the planning export, fixes it for the files
that `.gitattributes` leaves to the machine. The path map is required: without it two exports at
different paths gave different files (446,098 bytes differ, because source paths reach the compiled image), and with
it two exports at different paths and a rebuild gave the identical file (EX11-5). Whether another machine produces
the same bytes is not verified; that is why the hash is pinned here and checked by the tool.

If OQ-7 is pending or requires 32-bit code, build the same assembly twice at different clean export paths with C3's exact SDK/flags and `-r win-x86` in place of `-r win-x64`. Require identical bytes and verify the resulting PE machine is I386 with a nonempty ReadyToRun managed native header. Pin C7’s length, SHA-256 and the command before WP-L1. If the contingency cannot be frozen, WP-L0 reports that evidence: WP-L1 waits for either a reproducible seven-item scope or recorded owner confirmation of six. With both scopes frozen, work can start on the six-item default even while OQ-7 is pending. Any later change of the active scope repeats affected measurements against the already frozen inputs. A newly proposed input after tuning requires a new owner scope decision and cannot be described as previously frozen.

If the tool does not reproduce a pinned hash, WP-L0 and its encoder-dependent packages stop. Independent reading and extras may proceed. The difference is
reported to the owner with the observed hash, and a plan revision pins the corpus anew **before** any encoder code
exists. Every later measurement uses files whose hashes equal those in `CORPUS.json`. `CORPUS.json` is committed by
WP-L0 and must not change afterwards: a test compares its SHA-256 with a copy pinned in the test source
(`TESTS.md` CabCorpusTests.Corpus_record_is_unchanged), and a change is a stop condition for WP-L1 to WP-L5.

### 7.3 Measurements and gates (package WP-L5; tool `eng/validation/cab-archive/CabLzxBenchmark`)

Two layouts, each at every window from 15 to 21:

- **Solid:** one cabinet, one CAB folder, the six files in the order C1 to C6.
- **Per file:** six cabinets, one file each.

When the OQ-7 alternative is selected, append frozen C7 after C6 in the solid folder and add its seventh one-file cabinet. Apply G-LZX-1 to the new solid layout, G-LZX-2 to the seven-file sum, G-LZX-3 to every resulting cabinet at both levels, and G-LZX-4/5 to the two revised solid runs and all nine speed inputs (C1–C7 plus both synthetic inputs). Extend the report with each C7/reference measurement and each revised sum at all seven windows. Record the active scope in the evidence. An outstanding OQ-7 is never described as owner acceptance.

Both sides use the same input bytes and the same layout; one CAB folder; no reserve; checksums written; the file
names of the table in §7.1; the corpus files' times set to 2026-01-01 00:00:00 UTC before `makecab` runs.

**The reference is pinned** (OD-2). A gate run uses the `makecab.exe` and `cabinet.dll` of EX1: file version 5.00,
SHA-256 `0580E09A7C12F3144FCEF1EEA64067B5BA36A2070D31DB01B697CAC1CA64D369` and
`5A40A149FA96A2788BA281E2E964AC983DE3C6EA931E9DF44B6693F1FAE10EDF`. The benchmark hashes both files before it starts
and refuses to produce a gate report with other binaries: WP-L5 then stops and reports the hashes it found, and the
owner decides whether the reference is pinned anew. The directive file is fixed too:

```
.Set CabinetNameTemplate=<name>.cab
.Set DiskDirectoryTemplate=<out>
.Set SourceDir=<corpus>
.Set RptFileName=nul
.Set InfFileName=nul
.Set Cabinet=ON
.Set Compress=ON
.Set CompressionType=LZX
.Set CompressionMemory=<15..21>
.Set MaxDiskSize=0
.Set MaxCabinetSize=0
.Set FolderSizeThreshold=0
.Set UniqueFiles=ON
<the file or files, one per line>
```

FileCat side: `CabLzxEncoder` at the level under test, same window, through `CabArchiveWriter` with the explicit
ordered tables above. Normal Pack sorts newly added names, which would put C3 before C1. The benchmark driver
passes C1–C6 in corpus order without invoking that sorting step. For each reference first require the intended
member bytes, ordered names, CAB folder membership, `cbFile`, `uoffFolderStart`, block framing and method/window.
Use the reference's raw DOS times, name/attribute words and `setID` in the benchmark writer, avoiding local-time
or archive-bit differences. With a separate read-only table/record walk, compare both actual outputs before
counting a size: exactly one cabinet/folder per run, flags/reserves/set fields, file table including raw name
bytes and metadata, frame counts and each `cbUncomp`; each checksum field equals the value recomputed on its
own record. Require equal packaging overhead (actual cabinet length minus summed payload lengths), so a payload win also holds for the cabinet total. Reject gaps or extra trailing content. Payload lengths, offsets determined by compressed sizes and checksum values naturally vary.
Abort a measurement with a mismatch and record why. A sum over an accidentally sorted or split layout is invalid.

The **measure** is the compressed payload: the sum of `cbData` over the `CFDATA` records of the CAB folder. The
complete cabinet length is reported beside it and is not compared, so that header or packaging differences cannot
count as encoder gains.

**Speed inputs.** Eight inputs, each encoded alone: C1 to C6, 16 MiB of zero bytes, and 16 MiB of the three bytes
`61 62 63` repeated. Speed is the benchmark process's processor time for one input, which includes reading the input
and writing the cabinet. The allowance of the main plan's §7.2 is 2 s per MiB for every job plus C-LZX-CPU-BEST
(4 s per MiB) or C-LZX-CPU-NORMAL (1 s per MiB) for LZX.

| Gate | Condition |
|---|---|
| G-LZX-1 | Best, solid: FileCat's payload ≤ `makecab`'s payload, at each window 15 to 21 separately |
| G-LZX-2 | Best, per file: the sum of FileCat's six payloads ≤ the sum of `makecab`'s six payloads, at each window 15 to 21 separately |
| G-LZX-3 | Every FileCat cabinet of both layouts, at both levels and every window, is extracted to identical bytes by `expand`, `extrac32`, Explorer's CAB handler, bsdtar and 7-Zip. For a one-file cabinet `expand -F:*` writes the file under the cabinet's name (EX5-19); the comparison is of the bytes of the one file it writes |
| G-LZX-4 | Best: (a) the solid corpus at window 21 at 0.5 MiB/s or faster on the Windows test machine, single thread (C-LZX-SPEED-BEST); (b) each of the eight speed inputs, at windows 15 and 21, in at most 3 s of processor time per MiB, half of the allowance of 6 s; (c) the encoder's arrays total at most C-LZX-ENC-MEM (`CabLzxEncoderTests.Memory_is_within_the_constant` sums their lengths) and the benchmark process's peak working set is under 192 MiB |
| G-LZX-5 | Normal: (a) solid payload ≤ 1.05 × `makecab`'s at each window (C-LZX-NORMAL-SIZE); (b) the solid corpus at window 21 at 2.0 MiB/s or faster (C-LZX-SPEED-NORMAL); (c) each of the eight speed inputs, at windows 15 and 21, in at most 1.5 s of processor time per MiB, half of the allowance of 3 s; (d) the memory conditions of G-LZX-4 (c) |

**Per-file results** are the six payloads of the per-file layout, listed for both sides with the difference; a file
where FileCat is larger is named in the report. No per-file size is derived from the solid cabinet: a file's share
of a shared CAB folder is not defined.

Reference values measured during planning with the pinned `makecab` on Windows 10.0.26320.10022 (EX11-6, EX11-7),
payload bytes at windows 15 to 21:

| Layout | 15 | 16 | 17 | 18 | 19 | 20 | 21 |
|---|---|---|---|---|---|---|---|
| C1 alone | 1,330,682 | 1,242,032 | 1,177,686 | 1,129,266 | 1,089,826 | 1,054,712 | 1,035,020 |
| C2 alone | 885,904 | 842,520 | 806,052 | 779,596 | 763,162 | 752,242 | 746,238 |
| C3 alone | 6,415,860 | 6,312,674 | 6,223,840 | 6,151,278 | 6,099,322 | 6,059,072 | 6,034,030 |
| C4 alone | 4,015,112 | 4,004,868 | 3,978,182 | 3,970,604 | 3,927,938 | 3,918,868 | 3,909,746 |
| C5 alone | 862,132 | 698,438 | 22,822 | 22,946 | 22,952 | 22,956 | 22,942 |
| C6 alone | 23,776 | 23,830 | 23,946 | 24,122 | 24,378 | 24,662 | 24,912 |
| Sum of the six | 13,533,466 | 13,124,362 | 12,232,528 | 12,077,812 | 11,927,578 | 11,832,512 | 11,772,888 |
| Solid | 13,536,282 | 13,120,278 | 12,241,656 | 12,071,816 | 11,924,270 | 11,826,382 | 11,771,784 |

They are for orientation; the gate uses the values measured in the same run as FileCat's.

## 8. The checksum and what a decode proves

The checksum algorithm is in `FORMAT.md` A.7 (`CabChecksum.Compute`). Three levels of assurance exist for a file's
bytes, and the reader, Test and the strict catalog name them the same way:

| Level | Condition | Test reports it in |
|---|---|---|
| Checked | Every required record has a nonzero, matching checksum and every block through the file's last block decodes. For stored data the required records cover the blocks intersecting the file. For MSZIP and LZX include every record from the CAB folder's first block through the file's last block, since later output can depend on shared history. | CAB-T-01 |
| Decoded only | Decoding succeeds, but at least one required physical record stores zero (`NotSupplied`), including when the calculated checksum also happens to be zero. | CAB-T-02 |
| Damaged | A checksum mismatch, a decoder error or missing data in a block that holds part of the file or in an earlier block of the same CAB folder | CAB-T-03 |

The rule is the same for every method, stored data included: a CAB folder is decoded from its first block and the
decoder stops at the first damaged block, so the files that end before that block are read and every other file of
the CAB folder fails (main plan §3.2, §5.2.2). A zero-length file is "checked": it has no block, and it is read as an
empty stream after validating the folder reference. Test still validates its recorded position against a known complete logical folder extent: an empty member declared beyond that end is damaged (CAB-E-RANGE). Missing-volume or folder damage is reported separately even when an empty file needs no blocks. The texts are in `UI_TEXT.md` §8.3.
