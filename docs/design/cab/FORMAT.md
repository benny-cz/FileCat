# FileCat CAB support: byte-level formats

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`. It gives every structure FileCat reads or
writes. `CODECS.md` covers what is inside a data block's payload; `EMBEDDED_AND_SIGNATURES.md` covers how the
structures of Part B are used.

**Conventions.** All integers are little-endian and unsigned unless stated. `u1`, `u2`, `u4`, `u8` are 1, 2, 4 and 8
bytes. Offsets are from the start of the structure. A *cabinet* is a CAB file; a *CAB folder* is a compression unit; a
*directory* is a path segment.

**Columns.** *Reader* is the rule of the browsing reader (`CabReader`), which is tolerant where
Windows' own decoder (FDI) is tolerant and reports what it tolerates. *Strict* is the rule of the strict catalog
(`StrictCabCatalog`), which decides whether FileCat may change the cabinet; a strict failure makes the cabinet
read-only with the reason code given (the codes are defined in the main plan, §4.5), and it never stops browsing.
*Writer* is the value `CabArchiveWriter` emits in a cabinet it creates or rebuilds. Sources: S-… entries are in
`SOURCES.md`, EX… entries in `EXPERIMENTS.md`, D-… and C-… entries are the main plan's decisions and constants.

## Part A. The cabinet

### A.1 Layout

A cabinet is, in file order: `CFHEADER`; `cFolders` `CFFOLDER` entries; `cFiles` `CFFILE` entries starting at
`coffFiles`; then the `CFDATA` records of each CAB folder, starting at that folder's `coffCabStart` (S-SDK
"Overview"; EX2-1).

The **standard layout** is the one `makecab` writes (EX2-1) and the only one FileCat writes:

1. the `CFFOLDER` array starts at the end of `CFHEADER`;
2. `coffFiles` equals the end of the `CFFOLDER` array;
3. the first CAB folder's `coffCabStart` equals the end of the last `CFFILE` entry;
4. each later CAB folder's `coffCabStart` equals the end of the previous CAB folder's last `CFDATA` record (a CAB
   folder with no `CFDATA` record takes the offset where the next one starts, or `cbCabinet`);
5. the last `CFDATA` record ends at `cbCabinet`.

*Reader:* requires that every structure lies inside the file, that `coffFiles` is not before the end of the
`CFFOLDER` array (A.2), and that the CAB folders' block runs can lie one after another. For that last rule the CAB
folders with `cCFData` > 0 are sorted by `coffCabStart`; the smallest possible run of one is
`cCFData × (8 + cbCFData)` bytes from its `coffCabStart`. A CAB folder whose smallest possible run reaches past
the next such CAB folder's `coffCabStart`, or past the end of the file, is damaged and none of its blocks is read
(CAB-E-RUN); two such CAB folders with the same `coffCabStart` are both damaged. This is FileCat's rule; it bounds
every walk of a cabinet's block headers by the cabinet's length (main plan §7.1). Keep each nonempty run's upper
bound (the next nonempty physical start, or the cabinet view's end). A nonempty run starting inside the header
or before the end of the file table is damaged. Before reading a record, require its complete
header, reserve and declared payload to fit within that bound. If its payload crosses the bound, keep only the
preceding complete records and report CAB-E-RUN where this record starts. Gaps are tolerated. *Strict:*
the standard layout is required; any gap or other order is `NonStandardLayout`. Rule 1 holds by definition, because
no field places the `CFFOLDER` array. Rules 2 and 3 are decided from the header and tables (level H of the main
plan's §4.5); rules 4 and 5 need the walk of the block headers (level B).

### A.2 CFHEADER

| Offset | Size | Field | Meaning and legal range | Reader | Strict | Writer | Source |
|---|---|---|---|---|---|---|---|
| 0 | 4 | `signature` | `4D 53 43 46` ("MSCF") | Required; otherwise the file is not a cabinet | Same | `MSCF` | S-SDK |
| 4 | u4 | `reserved1` | Reserved, zero | Any value (FDI ignores it, EX5-8); shown in the details view | Non-zero: `ReservedFieldInUse` | 0 | S-SDK, EX2-1, EX7-1 |
| 8 | u4 | `cbCabinet` | Size of the cabinet in bytes | Not trusted and not required (FDI ignores it, EX5-8). Used only to tell a signature from other trailing bytes (A.9) | Larger than the file: `InvalidHeader`. Bytes from `cbCabinet` to the end of the file must be absent or exactly the signature area of A.9, otherwise `TrailingData`. It must equal the end of the last `CFDATA` record, or the end of the tables when there is no record, otherwise `NonStandardLayout` (A.1 rule 5) | The cabinet's length. A cabinet longer than 0x7FFFFFFF bytes is never written (C-CAB-MAX) | S-SDK, `fci.h` |
| 12 | u4 | `reserved2` | Reserved, zero | As `reserved1` | As `reserved1` | 0 | S-SDK |
| 16 | u4 | `coffFiles` | Offset of the first `CFFILE` | Must be at least the end of the `CFFOLDER` array and at most the file length; otherwise the file is not a readable cabinet | Must equal the end of the `CFFOLDER` array | End of the `CFFOLDER` array | S-SDK |
| 20 | u4 | `reserved3` | Reserved, zero | As `reserved1` | As `reserved1` | 0 | S-SDK |
| 24 | u1 | `versionMinor` | 3 | Must be 3; otherwise not a cabinet FileCat reads (FDI rejects every other version, EX5-8) | Same | 3 | S-SDK, EX5-8 |
| 25 | u1 | `versionMajor` | 1 | Must be 1 | Same | 1 | S-SDK, EX5-8 |
| 26 | u2 | `cFolders` | Number of `CFFOLDER` entries, 0 to 65,535 | Any; the array must fit in the file | More than C-CAB-FOLDERS-WRITE (1,024): `TooManyCabFolders` | Number of CAB folders written, at most 1,024 | S-SDK, D-W05 |
| 28 | u2 | `cFiles` | Number of `CFFILE` entries, 0 to 65,535 | Any; listing stops at the first entry that does not fit in the file (damage) | Same count as entries read | Number of files, at most 65,535 (C-CAB-FILES) | S-SDK, EX5-11 |
| 30 | u2 | `flags` | 0x0001 previous cabinet, 0x0002 next cabinet, 0x0004 reserve fields present; other bits reserved | Bits 0 to 2 are honoured; other bits are ignored (FDI ignores them, EX5-8) and shown in the details view | 0x0001 or 0x0002 set: `SetMember`; any other bit above 0x0004 set: `UnknownHeaderFlags` | Creation: 0. Rebuild: the source's bit 0x0004, cleared only when a signature is removed (A.3) | S-SDK |
| 32 | u2 | `setID` | Identifier shared by the cabinets of a set | Used only for set coherence (A.8) | Any | Creation: the `u16` in bytes 0 and 1, little-endian, of the SHA-256 over the 32 raw bytes of the output manifest's `ContentDigest`, the digest that does not cover the features (deterministic, D-W12). Example: for a `ContentDigest` of 32 zero bytes the SHA-256 begins `66 68`, so `setID` is 0x6866. Rebuild: the source's value | S-SDK, D-W06 |
| 34 | u2 | `iCabinet` | Index of this cabinet in its set, first is 0 | Used only for set coherence | Any (a single cabinet may carry any value) | Creation: 0. Rebuild: the source's value | S-SDK |

Header size without options: 36 bytes (C-CAB-HEADER).

### A.3 Optional header fields

Present in this order after offset 36.

| Condition | Size | Field | Meaning and legal range | Reader | Strict | Writer | Source |
|---|---|---|---|---|---|---|---|
| `flags & 0x0004` | u2 | `cbCFHeader` | Length of the header reserve, 0 to 60,000 (C-CAB-RESERVE-MAX gives the three reserve limits) | Any value that fits in the file | Above 60,000: `InvalidHeader` | See below | S-SDK, EX2-12 |
| same | u1 | `cbCFFolder` | Length of the reserve in every `CFFOLDER`, 0 to 255 | Any | Any; limits which changes are possible (main plan §4.6) | Source's value on a rebuild; 0 on creation | S-SDK |
| same | u1 | `cbCFData` | Length of the reserve in every `CFDATA`, 0 to 255 | Any | Any; as above | Source's value on a rebuild; 0 on creation | S-SDK |
| same | `cbCFHeader` | `abReserve` | Application data. In a signed cabinet it is the structure of A.9 | Kept for the details view (first C-CAB-RESERVE-SHOWN = 64 bytes shown as hex) | Bound by digest in the features (main plan §5.6) | See below | S-SDK |
| `flags & 0x0001` | 1 to 256 | `szCabinetPrev` | Name of the previous cabinet: up to 255 bytes, then NUL | NUL must occur within 256 bytes, otherwise not a readable cabinet | n/a (`SetMember`) | Never written | S-SDK |
| same | 1 to 256 | `szDiskPrev` | Label of the previous disk | As above | n/a | Never written | S-SDK |
| `flags & 0x0002` | 1 to 256 | `szCabinetNext` | Name of the next cabinet | As above | n/a | Never written | S-SDK |
| same | 1 to 256 | `szDiskNext` | Label of the next disk | As above | n/a | Never written | S-SDK |

**Writer's reserve policy** (D-W06):

- Creation: no reserve fields; `flags` 0.
- Rebuild of an unsigned source: flag bit 0x0004, the three sizes and the header reserve bytes are copied from the
  source exactly. A source whose flag is set with three zero sizes keeps the flag and the four size bytes.
- Rebuild of a signed source (A.9), after the user's consent: the signature structure is removed. Because the strict
  catalog admits a signed cabinet only when its reserve is exactly (20, 0, 0), the output has no reserve fields at
  all: `flags` bit 0x0004 clear, and `cbCabinet` equal to the file length (OD-3; EX7-3, EX7-10).

### A.4 CFFOLDER

Size 8 + `cbCFFolder` bytes.

| Offset | Size | Field | Meaning and legal range | Reader | Strict | Writer | Source |
|---|---|---|---|---|---|---|---|
| 0 | u4 | `coffCabStart` | Offset of this CAB folder's first `CFDATA` | Must be at most the file length; the `CFDATA` run must fit in the file, otherwise the CAB folder is damaged from the first record that does not fit | Standard layout (A.1) | Standard layout | S-SDK |
| 4 | u2 | `cCFData` | Number of `CFDATA` records of this CAB folder that are in this cabinet, 0 to 65,535 | Any. 0 is legitimate for a CAB folder whose files are all empty (EX2-3) | Any | Number of blocks written. 0 only for a CAB folder that holds zero-length files alone: the one CAB folder of a cabinet whose files are all empty, or a raw CAB folder without data (main plan §4.6 rules 3 and 7) | S-SDK, EX2-3 |
| 6 | u2 | `typeCompress` | See below | See below | See below | See below | `fdi_fci_types.h` |
| 8 | `cbCFFolder` | `abReserve` | Application data | Kept for the details view | Bound by the CAB folder's witness (main plan §5.6) | Copied with a raw CAB folder. FileCat writes a `CFFOLDER` entry of its own only when `cbCFFolder` is 0 (main plan §4.6 rule 2) | S-SDK |

**`typeCompress`** (`fdi_fci_types.h`: `tcompMASK_TYPE` 0x000F, `tcompMASK_QUANTUM_LEVEL` 0x00F0,
`tcompMASK_LZX_WINDOW` and `tcompMASK_QUANTUM_MEM` 0x1F00, `tcompMASK_RESERVED` 0xE000):

| Bits 0–3 | Method | Other bits | Reader | Strict | Writer |
|---|---|---|---|---|---|
| 0 | None (stored) | None defined | Decodes; other bits ignored (EX5-8) | Other bits non-zero: `UnknownCompressionBits` | 0x0000 |
| 1 | MSZIP | None defined | Decodes; other bits ignored (EX14-3) | Other bits non-zero: `UnknownCompressionBits` | 0x0001 |
| 2 | Quantum | Bits 4–7 level 1 to 7 (ignored by decoders, EX10-5); bits 8–12 memory exponent 10 to 21 | Never decoded: FileCat has no Quantum decoder (main plan §10.2, OQ-1), so the CAB folder's files are unavailable (CAB-E-QTM-NONE; CAB-E-METHOD for an exponent outside 10 to 21). Windows decodes exponents 10 to 21 (EX10-6) | Exponent outside 10 to 21, level outside 1 to 7, or bits 13–15 non-zero: `UnknownCompressionBits`; otherwise `QuantumUnavailable`: the cabinet is never changed | Never written |
| 3 | LZX | Bits 8–12 window exponent 15 to 21 | Decodes when the exponent is 15 to 21 (EX5-7); otherwise unavailable (CAB-E-METHOD); bits 4–7 and 13–15 ignored (EX14-3) | Exponent outside 15 to 21, or bits 4–7 or 13–15 non-zero: `UnknownCompressionBits` | `0x0003 | window << 8`: 0x0F03 to 0x1503 (EX2-2) |
| 4–15 | Undefined | — | The CAB folder's files are unavailable (CAB-E-METHOD; FDI: "Unknown compression type", EX5-8) | `UnknownCompressionMethod` | Never written |

### A.5 CFFILE

Size 16 bytes plus the name and its NUL. For the browsing reader’s no-I/O empty stream, validate the folder reference first; no data blocks are required to serve zero bytes. Test and the strict catalog also validate an empty member’s offset against the known complete logical folder extent (`CODECS.md` §8).

| Offset | Size | Field | Meaning and legal range | Reader | Strict | Writer | Source |
|---|---|---|---|---|---|---|---|
| 0 | u4 | `cbFile` | Uncompressed size of the file | `uoffFolderStart + cbFile` must not exceed the CAB folder's uncompressed size (the sum of its logical blocks' `cbUncomp`); otherwise the file is unavailable: damaged (CAB-E-RANGE; FDI writes a wrong file without an error, EX5-9) | Same condition: `InvalidArchive` | Size of the file. A file larger than 0x7FFF8000 bytes is refused before any work (C-CAB-FOLDER-MAX, EX5-13) | S-SDK |
| 4 | u4 | `uoffFolderStart` | Offset of the file's first byte in its CAB folder's uncompressed data | As above | Files of one CAB folder must lie in entry order, each starting where the previous one ends, the first at 0, the last ending at the CAB folder's uncompressed size. A gap: `UnownedBytes`. An overlap: `OverlappingFiles`. Entries not in ascending order: `NonStandardLayout` | Running sum of the sizes within the CAB folder | S-SDK, EX2-4, EX5-9 |
| 8 | u2 | `iFolder` | Index of the CAB folder, or 0xFFFD continued from the previous cabinet, 0xFFFE continued to the next, 0xFFFF both | An index must be below `cFolders`. A special value in a cabinet without the matching set flag, or an index out of range: the file is unavailable: damaged (CAB-E-RANGE; FDI skips it silently, EX5-9) | Special values: n/a (`SetMember`). An index at or above `cFolders`: `InvalidArchive`. Entries must be grouped by ascending `iFolder`, otherwise `NonStandardLayout` | Index of the CAB folder; entries are written CAB folder by CAB folder | S-SDK |
| 10 | u2 | `date` | `(year − 1980) << 9 | month << 5 | day` | Decoded when month is 1 to 12 and day is valid for the month; otherwise the time is unknown | Any value; preserved | See A.6 | S-SDK |
| 12 | u2 | `time` | `hour << 11 | minute << 5 | seconds / 2` | Decoded when hour ≤ 23, minute ≤ 59 and the seconds field ≤ 29; otherwise the time is unknown | Any value; preserved | See A.6 | S-SDK |
| 14 | u2 | `attribs` | Bit 0x01 read-only, 0x02 hidden, 0x04 system, 0x20 archive, 0x40 `_A_EXEC`, 0x80 name is UTF-8; all other bits reserved | All 16 bits kept; the six defined bits are interpreted; reserved bits are shown in the details view (FDI ignores them, EX5-8) | Reserved bits set: `UnknownAttributes` | See A.6 | S-SDK |
| 16 | 2 to 256 | `szName` | 1 to 255 bytes followed by NUL | See A.6 | See A.6 | See A.6 | S-SDK, EX5-10 |

### A.6 Names, attributes and times

**One mapping** between a `CFFILE` and FileCat's raw member path, used identically by the browsing reader, the strict
catalog, the planner, the writer and the fresh verifier. It lives in one type, `CabNames`, which uses no culture, no
code page provider and no operating-system call (D-R03).

*Decoding (`CabNames.Decode(nameBytes, attribs, out invalidUtf8, out legacyBytes)`):*

1. If `attribs & 0x80`: decode the bytes as UTF-8 in the standard form (S-RFC3629: no overlong sequence, no surrogate
   code point, at most U+10FFFF). Four-byte sequences are accepted, because Windows' `makecab` writes them and `expand`
   and Explorer read them (EX2-9, EX5-15), although the SDK's own scheme stops at U+FFFF. If the bytes are not valid
   UTF-8, decode them by rule 2 instead and set `invalidUtf8`; `legacyBytes` stays false for such a name, so its
   note is CAB-N-05 alone.
2. Otherwise each byte becomes one character: bytes 0x00 to 0x7F map to U+0000 to U+007F; bytes 0xA0 to 0xFF map to
   U+00A0 to U+00FF; bytes 0x80 to 0x9F map by the fixed table below. `legacyBytes` is set when a byte above 0x7F was
   decoded this way.
3. Replace every `\` (U+005C) by `/`. A `/` already in the name stays `/` (Windows' tools treat both as separators,
   EX5-15).

| Byte | 80 | 81 | 82 | 83 | 84 | 85 | 86 | 87 | 88 | 89 | 8A | 8B | 8C | 8D | 8E | 8F |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| U+ | 20AC | 0081 | 201A | 0192 | 201E | 2026 | 2020 | 2021 | 02C6 | 2030 | 0160 | 2039 | 0152 | 008D | 017D | 008F |

| Byte | 90 | 91 | 92 | 93 | 94 | 95 | 96 | 97 | 98 | 99 | 9A | 9B | 9C | 9D | 9E | 9F |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| U+ | 0090 | 2018 | 2019 | 201C | 201D | 2022 | 2013 | 2014 | 02DC | 2122 | 0161 | 203A | 0153 | 009D | 017E | 0178 |

(The mapping of rule 2 is what Windows' own conversion for code page 1252 returns for each of the 256 byte values,
256 different characters: EX14-9. FileCat carries it as a table and never calls that conversion. The reading is
fixed; the main plan's OQ-8 offers the owner a choice of reading.)

The result is the raw path. It is not normalized, not case-folded and not trimmed. Two entries whose raw paths are
equal are duplicates and are told apart by occurrence, in entry order, as for every other format (INV-15).

*What each consumer does with the raw path:*

| Case | Browsing reader | Strict catalog |
|---|---|---|
| Name of 256 bytes or more (no NUL within 256 bytes) | Listing stops before this entry with warning CAB-N-07; earlier entries stay listed (FDI fails the whole cabinet, EX5-10) | `InvalidHeader` (file-table damage; the wire reason is `InvalidArchive`) |
| Empty name | Listing stops before this entry with warning CAB-N-07; earlier entries stay listed (FDI rejects an empty name, EX5-10) | `InvalidHeader` (file-table damage; the wire reason is `InvalidArchive`) |
| Flagged name that is not valid UTF-8 | Listed with the code page 1252 reading; note CAB-N-05 | `NameNotUtf8` |
| Unflagged name with a byte above 0x7F | Listed with the code page 1252 reading; note CAB-N-03 | Admitted; the bytes are preserved exactly |
| Raw path that the index's existing unsafe-name rule refuses (`SafeNames.Validate`: a leading separator, a drive letter, `..`, a colon, and on Windows a character below U+0020, a trailing dot or space, a reserved device name) | Listed and unavailable, exactly as for every other format (ADR-07) | `ArchiveWritePolicy.ValidateName` refuses it: `UnsafeName` |
| Raw path with a control character that the index's rule lets pass: U+007F to U+009F everywhere, and U+0001 to U+001F outside Windows (in an unmarked name the bytes 7F, 81, 8D, 8F, 90 and 9D decode to the former) | Listed and readable; the existing safe-name formatting shows such a character as an escape | `ArchiveWritePolicy.ValidateName` refuses every character for which `char.IsControl` is true: `UnsafeName` |
| Two entries with the same raw path | Both listed, with occurrence numbers and the existing duplicate-names warning | Admitted as a duplicate group (the existing namespace rules apply) |
| A file whose raw path is also a directory prefix of another file's raw path (`a` and `a/b`) | Listed by the existing index rules | `NameClash` |
| Depth and length of a raw path | A name has at most 255 bytes, so the index limits (256 segments, 32,000 characters) cannot be reached | Cannot occur |

*Encoding the name of an added file (`CabNames.TryEncode(rawPath, out name, out utf8Flag)`):*

1. The raw path has already passed `ArchiveWritePolicy.ValidateName`.
2. Replace every `/` by `\`.
3. If every character is below U+0080: the bytes are the characters; the flag is clear.
4. Otherwise: the bytes are the standard UTF-8 encoding; the flag 0x80 is set (default DF-5).
5. If the result is longer than 255 bytes (C-CAB-NAME), the method returns false and the operation is refused with
   CAB-OP-02.

*The name of a renamed file (`CabNames.TryRename(oldName, oldFlag, newRawPath, out name, out utf8Flag, out reencoded)`).*
A rename changes one segment of the path; the bytes of the segments the user did not change are kept:

1. Split `oldName` at every byte 0x5C and 0x2F into segments and keep each separator byte. Decode each segment by
   the rules above and split `newRawPath` at `/`. If the two segment counts differ, use `TryEncode(newRawPath)` and
   set `reencoded` when `oldName` had the flag clear and a byte above 0x7F.
2. A segment whose decoded text equals the new segment keeps its bytes. Any other segment is encoded: its characters
   as bytes when all are below U+0080, otherwise its UTF-8 encoding, and then the flag is *needed*.
3. If the flag is not needed: the flag is the old flag when a kept segment has a byte above 0x7F, else clear.
4. If the flag is needed and the old flag is set, or no kept segment has a byte above 0x7F: the flag is set.
5. If the flag is needed, the old flag is clear and a kept segment has a byte above 0x7F: one name cannot hold both
   encodings. The whole name becomes `TryEncode(newRawPath)` (UTF-8, flag set) and `reencoded` is set. The job's
   review counts such names (CAB-RV-10).
6. The segments are joined with their original separator bytes. A result longer than 255 bytes returns false
   (CAB-OP-02).

A file that a change does not rename keeps its name bytes and its flag exactly; they are never re-encoded.

**Attributes written** (D-W10). `DosAttributes` is the field of the captured input (main plan §5.9.1): on Windows the
source file's read-only, hidden, system and archive attributes; on Linux and macOS the value `0x20`, plus `0x01`
when the owner's write permission (bit 0x80 of the Unix mode) is clear. The working copy of an edit commit (F4)
carries no `DosAttributes` on any platform, because that file's own attributes mean nothing (the main plan's OQ-9
asks the owner to confirm this).

| Bit | Added file | Replaced file whose input has `DosAttributes` | Replaced file whose input has none (edit commit) | Renamed or unchanged file |
|---|---|---|---|---|
| 0x01 read-only | From `DosAttributes` | From `DosAttributes` | The old entry's bit | Unchanged |
| 0x02 hidden | From `DosAttributes` | From `DosAttributes` | The old entry's bit | Unchanged |
| 0x04 system | From `DosAttributes` | From `DosAttributes` | The old entry's bit | Unchanged |
| 0x20 archive | From `DosAttributes` | From `DosAttributes` | Set | Unchanged |
| 0x40 `_A_EXEC` | Clear | The old entry's bit (default DF-4) | The old entry's bit | Unchanged |
| 0x80 name is UTF-8 | By `TryEncode` | The old entry's bit (the name is not re-encoded) | The old entry's bit | Unchanged; for a renamed file, by `TryRename` |
| Reserved bits | Clear | n/a (strict refuses the cabinet) | n/a | n/a |

The value of `DosAttributes` is masked with 0x27. An added file whose input has no `DosAttributes` gets 0x20. The rule
needs no marker on the wire: the planner and the transform worker both see the same input record, and the capture
decides whether it carries the field.

**Times.** The fields hold a local clock time with no zone (S-SDK). `makecab` writes the local time computed with the
offset in force when the cabinet is made, rounded up to an even second (EX2-10).

- *Reading:* the fields are taken as local time of the reading computer and converted with
  `TimeZoneInfo.Local`; a time that does not exist on the local clock is converted with the zone's standard offset; an
  ambiguous time is taken as standard time. Invalid field values give "time unknown".
- *Writing an added or replaced file:* `ArchiveZipMetadata.DosDateTime(modified.Seconds + LocalOffsetMinutes × 60)`,
  the rule FileCat's ZIP writer already uses: `LocalOffsetMinutes` is the input's field, the offset in force at the
  file's modification instant, always supplied by the parent; seconds are rounded down to an even second; the result
  is clamped to 1980-01-01 00:00:00 and 2107-12-31 23:59:58. A time that the clamp changes, one before 1980-01-01
  00:00:00 or at or after 2108-01-01 00:00:00 local time, is counted for the job's review (CAB-RV-05).
- *Renamed or unchanged file:* both fields are copied exactly, valid or not.

### A.7 CFDATA

Size 8 + `cbCFData` + `cbData` bytes.

| Offset | Size | Field | Meaning and legal range | Reader | Strict | Writer | Source |
|---|---|---|---|---|---|---|---|
| 0 | u4 | `csum` | Checksum, or 0 for "not supplied" | 0: not checked. Otherwise it must match, or the CAB folder is damaged from this block on, for every method (CAB-E-DATA): the files that end before the block are read, the others fail | Same. A zero `csum` is admitted; the number of such blocks of each CAB folder is reported beside the witnesses (main plan §5.9.2) | Always the checksum; if the computed value is 0 it is written as 0 (the format gives no way to tell) | S-SDK, EX3 |
| 4 | u2 | `cbData` | Number of payload bytes in this physical record | Apply method limits after A.8 reassembly. A stored logical block's total payload must equal its terminal `cbUncomp`. Every method needs 1 to 65,535 joined payload bytes; a compressed logical block above the method's limit is decoded and counted once for CAB-T-06 | Single cabinet: unequal stored sizes give `InvalidArchive`; a compressed block above the method's limit gives `OversizedBlock` | At most the method's limit | S-SDK CFDATA, EX5-1, EX5-3, EX10-8, EX-ASTRA-1 |
| 6 | u2 | `cbUncomp` | Uncompressed bytes this block represents; 0 marks a block that continues in the next cabinet | 1 to 32,768. More than 32,768: damaged from this block on (CAB-E-BLOCK; FDI rejects it, EX5-2). 0 outside a set, or anywhere but the last record of a cabinet's last CAB folder: damaged (CAB-E-BLOCK) | 1 to 32,768; every block except the last of the CAB folder must be exactly 32,768, otherwise `NonStandardLayout` (short blocks are read, EX4-3 and EX5-5, but not changed) | 32,768 for every block but the last of a CAB folder | S-SDK, EX2-5 |
| 8 | `cbCFData` | `abReserve` | Application data | Kept only for the checksum | Bound by the CAB folder's witness | Copied with a raw CAB folder; FileCat encodes blocks only when `cbCFData` is 0 | S-SDK |
| 8 + `cbCFData` | `cbData` | `ab` | Payload, in the CAB folder's method | `CODECS.md` | `CODECS.md` | `CODECS.md` | S-SDK |

**Payload limits per method** (C-CAB-BLOCK-STORED, C-CAB-BLOCK-MSZIP, C-CAB-BLOCK-LZX, C-CAB-BLOCK-QTM; the
browsing reader accepts any `cbData` up to C-CAB-BLOCK-READ, decision D-R08):

| Method | Largest `cbData` FDI accepts | Evidence | Largest `cbData` FileCat writes |
|---|---|---|---|
| Stored | 32,768 | EX5-2 | 32,768 |
| MSZIP | 32,780 (32,768 + 12) | S-MCI, EX5-1 | 32,775 (`CK`, one stored deflate block header, 32,768 bytes); see `CODECS.md` §2.3 |
| LZX | 38,912 (32,768 + 6,144) | S-SDK, EX5-3 | 36,864 (C-LZX-FRAME-MAX, enforced by the encoder's frame guard); see `CODECS.md` §5.6 and §5.9 |
| Quantum | 43,008 (32,768 + 10,240) | EX10-8 | never written |

**Payload bytes a decoder does not need.** A stored block has none by definition. An MSZIP, LZX or Quantum payload
may be longer than its block needs: FDI ignores bytes after the end of an MSZIP block's deflate stream (EX14-4),
after an LZX frame (EX12-6) and after the last byte a Quantum frame's decoder reads (EX10-8), and so does FileCat's
reader for the methods it decodes. The strict catalog does not admit such a cabinet for changes: a block whose decoder needs fewer bytes than
`cbData` (`LastConsumed`, `CODECS.md` §1) is `UnusedBlockBytes`, because FileCat does not carry over bytes whose
meaning it does not know. The one exception is the padding byte of `CODECS.md` §3.7.

**Checksum** (C-CAB-CSUM; proven by EX3-1 to EX3-4). Define `fold(bytes, seed)`:

```
fold(bytes, seed):
    value ← seed
    for each complete group of 4 bytes b0 b1 b2 b3, in order:
        value ← value XOR (b0 | b1 << 8 | b2 << 16 | b3 << 24)
    rest ← the 0 to 3 bytes that remain
    if 3 remain:  value ← value XOR (rest0 << 16 | rest1 << 8 | rest2)
    if 2 remain:  value ← value XOR (rest0 << 8 | rest1)
    if 1 remains: value ← value XOR rest0
    return value
```

`csum = fold(cbData ‖ cbUncomp ‖ abReserve, fold(ab, 0))`, where `cbData ‖ cbUncomp ‖ abReserve` is the
`4 + cbCFData` bytes of the record after `csum`. The same definition applies to each physical record of a split block
(A.8). The routine is FileCat's own text and code; the C listing in S-SDK is not copied.

Because the checksum is a 32-bit XOR, it detects accidental damage only. A cabinet has no per-file checksum, so a
block whose `csum` is 0 cannot be proven intact; `CODECS.md` §8 and the main plan (D-R13) say how Test and the strict
catalog report that.

### A.8 Sets

A set is a series of cabinets that share `setID` and have `iCabinet` 0, 1, 2 and so on (S-SDK). FileCat reads whole
sets and never writes or changes a member of one (OD-4).

Rules based on S-SDK and the recorded `makecab` sets (EX2-15, EX14-15, EX-ASTRA-1):

1. The direction bits (`flags & 0x0003`) are 0x0002 on the first cabinet, 0x0001 on the last and 0x0003 on a middle part. Other bits retain the meanings and reader policy of A.2, including the reserve flag.
2. `szCabinetNext` names the next cabinet. `szCabinetPrev` names the nearest earlier cabinet in which a file entry of
   this cabinet's first CAB folder *starts*; it can skip cabinets (in the test set the fourth cabinet names the
   second, and the fifth and sixth name the third).
3. A CAB folder that does not fit continues: the **last** `CFFOLDER` of a cabinet continues as the **first**
   `CFFOLDER` of the next cabinet, with the same `typeCompress`. A CAB folder can cross several cabinets. Decoder state
   (MSZIP history, LZX and Quantum state) carries across the boundary. FileCat takes a boundary as continuing a CAB
   folder exactly when the earlier cabinet has at least one entry with `iFolder` 0xFFFE or 0xFFFF, or the later
   cabinet has at least one entry with 0xFFFD or 0xFFFF. Entries with 0xFFFE or 0xFFFF belong to their cabinet's
   last `CFFOLDER`, entries with 0xFFFD or 0xFFFF to its first; a cabinet with an 0xFFFF entry has one `CFFOLDER`
   for both. A *logical CAB folder* is a `CFFOLDER` together with its continuations. The reader numbers the logical
   CAB folders of a set from 1 in set order (the numbers of CAB-D-10 and of the error texts) and counts a block that
   spans several physical records as one block.
4. A terminal physical record has the logical block's full nonzero `cbUncomp`. A zero `cbUncomp` starts or
   continues a pending block. It must be the last record of the cabinet's last CAB folder, with the next flag
   set; its successor is the first record in the continued first CAB folder of the immediately following cabinet.
   That successor can itself have zero `cbUncomp` when the cabinet is too small for the rest (EX-ASTRA-1). Verify
   each physical checksum over that record's own fields, reserve and payload. Append only payload bytes, check
   cancellation and the logical-size sum at each fragment, then decode once at the terminal record. No read may
   overfill the single 65,535-byte buffer. A larger sum or an illegal fragment position is CAB-E-BLOCK. A missing
   successor in the set is CAB-E-SET. Only the joined size is compared with the method's limit or, for stored
   data, for equality with the terminal `cbUncomp`. No file obtains bytes from a pending or failed block.
5. Every file whose data is not complete in a cabinet is listed in that cabinet with `iFolder` 0xFFFE, and again in
   the next cabinet with 0xFFFD; a file that crosses a whole cabinet is listed there with 0xFFFF. `cbFile` and
   `uoffFolderStart` are the same in every listing, and `uoffFolderStart` counts from the start of the whole CAB
   folder, not of the part in this cabinet. Entries continued from the previous cabinet come first; entries
   continued to the next come last. At every boundary of the test sets the entries continued to the next cabinet and
   the entries continued from the previous one are the same list in the same order (EX14-15).
6. A reader therefore takes each file **once**: from the entry whose `iFolder` is a plain index or 0xFFFE, in cabinet
   order. Entries with 0xFFFD or 0xFFFF only confirm, by position: the k-th such entry of a cabinet, in entry order,
   must equal the k-th entry with 0xFFFE or 0xFFFF of the previous cabinet in name bytes, `cbFile`,
   `uoffFolderStart`, date, time and attributes, and the two counts must be equal. A mismatch breaks the logical CAB
   folder at that boundary; so do a count of zero on one side, a different `typeCompress` on the two sides, and an
   0xFFFF entry in a cabinet with more than one `CFFOLDER`. The part before the boundary is read as far as its files
   are complete there, and every file that needs the part after it fails with CAB-E-SET.

`cCFData`, `cFolders` and `cFiles` count physical records in each individual cabinet. Do not impose a 65,535-
record ceiling or the single-cabinet writing size limit on a continued logical folder. Carry its decoded byte
position and joined sizes in checked 64-bit arithmetic, with the existing per-block, expansion and aggregate
set budgets. Interpret the three reserved `iFolder` values before considering an ordinary folder index.

Reader validation of a set (D-R09):

| Check | Rule | Outcome when it fails |
|---|---|---|
| Name of a neighbouring cabinet | 1 to 255 bytes; decoded by `CabNames` rule 2; must be one path segment: no `\`, `/` or `:`, not `.` or `..`, no character for which `char.IsControl` is true (U+0000 to U+001F and U+007F to U+009F; the bytes 81, 8D, 8F, 90 and 9D decode to such characters), no trailing dot or space, not a reserved device name. A name is a reserved device name when its part before the first `.`, without trailing spaces, equals one of these without regard to case (ordinal): CON, PRN, AUX, NUL, CONIN$, CONOUT$, COM1 to COM9, COM¹, COM², COM³, LPT1 to LPT9, LPT¹, LPT², LPT³. This is the list of the existing `PathUtil.ValidateNewName`, applied here on every platform, so `NUL.cab` and `con.x.cab` are not followed. `CabNames.IsNeighbourName` is this rule; its overload for a decoded name (a package's `Media` value) requires 1 to 255 characters and refuses U+FFFD as well | The set is incomplete from that point: the neighbour is not opened |
| Location | The neighbour is looked up only in the directory of the cabinet that names it | — |
| Lookup and case | Enumerate the held parent directory once per resolution, using ordinal exact match first, otherwise a single `OrdinalIgnoreCase` match. A partial or inaccessible enumeration cannot prove uniqueness. Bound enumeration to 65,536 entries and 8,388,608 UTF-16 name units, with cancellation per batch. Keep two lookup indexes (exact and folded, marking collisions) so each request takes one lookup. Open only the selected, validated leaf relative to that parent | Missing or ambiguous as below. An inaccessible, changed or over-budget directory yields “the directory of the named cabinet could not be checked” |
| File type | Use the directory-relative no-follow open of main §5.2.6. Verify the opened handle is a regular file, compare its identity with the selected no-follow directory entry, then run the ordinary opened-source identity and EFS observation on that same handle. Refuse a reparse point, symlink, special file, directory or unidentifiable/changed entry | Incomplete set |
| Coherence | Require a readable cabinet with an intact file table, the same `setID` and the opposite flag. Its index must be exactly one greater going forward (compare in a wider integer). Going back it must be strictly smaller and may skip indices. Only the subsequent consecutive forward walk can confirm the skipped cabinets. A part without the previous flag must be index 0 in a set. | Incomplete set, with the reason "not the cabinet the set expects" |
| Continuity | Where a boundary continues a CAB folder (rule 3), the two sides must have the same `typeCompress` and their continued entries must match by rule 6 | The logical CAB folder is broken at that boundary: the files that need the part after it fail with CAB-E-SET |
| Identity and budgets | A cabinet is identified by its name as the lookup returned it, compared ordinally; the opened cabinet's own name is looked up the same way. A cabinet that the resolution already holds is reused and never opened a second time, in any walk. One resolution holds at most C-CAB-SET-MAX (1,024) cabinets over all its walks, and at most C-CAB-SET-FOLDERS (1,048,576) CAB folder entries, 1,000,000 file entries (the index limit) and C-CAB-SET-TABLES (128 MiB) of table bytes across them. (The coherence row makes `iCabinet` rise along a forward walk and fall along the backward walk, so a walk cannot return to a cabinet) | Incomplete set: no further cabinet is opened |
| Stability | Bind the selected cabinet, tested sister names and all directory operations to a held parent. Recheck each observed resolution, no-follow kind, identity and change evidence before publishing and at reuse (§5.2.6). Nested or spooled sources have no disk siblings | Refresh on a changed observation. A nested set remains incomplete |

**Which cabinet lists the set** (D-R09). The opened cabinet whose file table is damaged resolves no set: it is
listed alone, as far as its entries were read, with warning CAB-N-07, and its continuation entries fail with
CAB-E-SET. Otherwise:

1. *Back.* From the opened cabinet the reader walks back: while the current cabinet has flag 0x0001 and its
   `szCabinetPrev` resolves, by the table above, to a coherent cabinet of the same set with a lower `iCabinet`, that
   cabinet becomes the current one. The cabinets of this walk, the opened one first, are the *backward chain*.
2. *Forward.* Starting with the last cabinet of the backward chain (the earliest one) and going on with each nearer
   one in turn, the reader walks forward through `szCabinetNext`, by the same table, until the walk reaches the
   opened cabinet (the same looked-up name) or ends.
3. *Confirm.* The first cabinet of that order whose forward walk reaches the opened cabinet is the **first
   reachable cabinet**. The opened cabinet itself always qualifies, so the search ends there at the latest. When
   the first reachable cabinet is not the earliest cabinet of the backward chain, the cabinets it names as earlier
   parts do not lead back to it, and the set is incomplete with that reason.
4. If the first reachable cabinet is the opened cabinet, the reader lists the set: its forward walk goes on to its
   end. Otherwise the opened cabinet lists no files and names the first reachable cabinet in its note (CAB-N-08,
   with that cabinet's file name as the lookup returned it); the forward walk is not continued beyond the opened
   cabinet, and the files are listed when the first reachable cabinet is opened.

In a set whose cabinets name one another consistently, every cabinet finds the same first reachable cabinet, so
Find, Unpack and Test over a directory meet each of its files once. Names that are not consistent can make two
cabinets list overlapping parts of a set; no file is lost by that.

**Reason of an incomplete set** (the `{reason}` of CAB-N-02; the texts are in `UI_TEXT.md` §8.1). A step of a walk
that fails has one reason, by the first row that applies:

| The step fails because | Reason |
|---|---|
| Opening one more cabinet would pass C-CAB-SET-MAX | "the set has more than 1,024 cabinets" |
| The neighbour's name fails the name rule | "the set names a neighbouring cabinet in a way FileCat does not follow" |
| No listed name matches (decided from the directory's names, without an open) | "“{name}” was not found" |
| Directory unavailable, changed, or enumeration limit exceeded; nested/spooled source | "the directory of the named cabinet could not be checked" |
| Several names match without regard to case, and none exactly | "more than one file matches “{name}”" |
| The name is listed and its open fails: a link, a directory, a special file, no access, a sharing violation or no free handle | "“{name}” could not be opened as a regular file" |
| The file is not a readable cabinet or fails the coherence row (a cabinet that the resolution already holds is judged by the same row, without a second open) | "“{name}” is not the cabinet the set expects" |
| Keeping its tables would pass C-CAB-SET-FOLDERS, C-CAB-SET-TABLES or the index limit | "the set has more entries than FileCat lists" |

`{name}` is the neighbour's name as the header gives it, decoded by `CabNames` rule 2. A set has one reason: "the
cabinets it names as earlier parts do not lead back to it" when step 3 says so; otherwise that of the backward walk
when the first reachable cabinet still has flag 0x0001; otherwise that of the forward walk from the first reachable
cabinet. The resolver does not tell the causes of a failed open apart.

Because `szCabinetPrev` can skip cabinets, the forward walk, not the backward walk, defines the set's order; every
cabinet between two parts of a file must be present for that file to be readable. A set is *complete* when its first
reachable cabinet has no flag 0x0001 and the forward walk ended at a cabinet without flag 0x0002. In any other case
it is incomplete (warning CAB-N-02). The files that start in the cabinets found are listed. When the first reachable
cabinet has flag 0x0001, its continuation entries (0xFFFD and 0xFFFF) have no earlier entry to confirm; each is
listed once as well. A file whose CAB folder is not present from that CAB folder's first block to the file's last
byte fails with CAB-E-SET; that includes every file listed from a continuation entry of the first reachable cabinet
and every other file of the CAB folder it continues.

### A.9 The signature area

Layout of an Authenticode-signed cabinet (EX7-2; S-JSIGN; S-RELIC):

| Where | Size | Content |
|---|---|---|
| `flags` | — | Bit 0x0004 set |
| `cbCFHeader`, `cbCFFolder`, `cbCFData` | u2, u1, u1 | 20, 0, 0 |
| `abReserve` + 0 | u2 | Length of the first reserve structure: 0 |
| `abReserve` + 2 | u2 | Length of the second reserve structure: 16 |
| `abReserve` + 4 | u4 | Offset of the signature in the file; equals `cbCabinet` |
| `abReserve` + 8 | u4 | Length of the signature area; reaches the end of the file |
| `abReserve` + 12 | 8 | Zero |
| File offset `cbCabinet` | variable | One DER-encoded (S-X690) PKCS #7 `ContentInfo` (`signedData`) |

Observed, not required: in the 90 signed cabinets of EX7-2 the area's length is a multiple of 8 and the `ContentInfo`
is followed by 0 to 7 zero bytes; S-JSIGN writes the `ContentInfo` without padding. The structural locator does not test padding. The CAB-specific digest display accepts only the bounded PKCS #7 object and padding described in `EMBEDDED_AND_SIGNATURES.md` §3.1. Windows
finds no signature when the area starts after `cbCabinet`, and it accepts a non-zero byte among the eight at
`abReserve` + 12 (EX16-5).

*Reader (`CabSignatureLocator.Find`):* the header *refers to a signature* when `flags & 0x0004`, `cbCFHeader` ≥ 20 and
the first two 16-bit values of the reserve are 0 and 16. A cabinet **carries a signature** when, in addition, the
offset equals `cbCabinet`, the offset plus the length equals the file length, and the length is at least 2 and at
most C-SIG-MAX (4 MiB, the PE inspector's existing limit). A header that refers to a signature without meeting those
three conditions is a *broken signature reference* (`unreadable` is true; details text CAB-S-32). A reserve that does
not begin with the values 0 and 16, a zero-filled one included, is an ordinary header reserve.

*Strict:* a broken signature reference is `BrokenSignatureReference`. A cabinet that carries a signature is admitted
only when the reserve sizes are exactly (20, 0, 0) and the eight bytes at `abReserve` + 12 are zero; otherwise
`SignedWithExtraReserve`. An admitted signed cabinet has the signature bit set in its features, and every change
needs the consent of OD-3.

**Digest** (EX7-5). With `H` the hash named in the signature (SHA-256 or SHA-1 in every cabinet seen; SHA-384 and
SHA-512 are accepted):

```
digest = H( bytes 0..3 of the file
          ‖ bytes 8..35 of the file
          ‖ bytes 0..1 of abReserve
          ‖ every byte from the end of CFHEADER (including its optional fields) to cbCabinet )
```

FileCat computes it only when `iCabinet` is 0, neither set flag is set, the reserve has exactly the layout above,
which is where the two published implementations agree (EX7-5), and `cbCabinet` is at most C-SIG-DIGEST-MAX (128 MiB,
the limit of the PE inspector's own digest). For any other signed cabinet the comparison is reported as "not
compared" (CAB-S-22, with its reason).

The signature holds a second hash that Windows checks: the hash, in the same algorithm, of the four bytes of
`cbCabinet`, inside the link value of its indirect data (EX16-3, EX16-4). FileCat neither reads nor compares it; the
structural test fixture writes it (`TESTS.md` §3.6).

## Part B. Structures of other files that FileCat parses

FileCat reads these only to find a cabinet inside another file and to read its bytes. It never writes them.

### B.1 PE image (S-PE)

| Structure | Offset | Size | Field | Rule |
|---|---|---|---|---|
| DOS header | 0 | 2 | `e_magic` | `4D 5A` |
| | 0x3C | u4 | `e_lfanew` | Offset of the PE signature; must be at most C-PE-HEADER (the file's first 1 MiB) and leave room for the headers |
| PE signature | `e_lfanew` | 4 | | `50 45 00 00` |
| COFF header | +4 | 20 | `Machine` u2, `NumberOfSections` u2, `TimeDateStamp` u4, `PointerToSymbolTable` u4, `NumberOfSymbols` u4, `SizeOfOptionalHeader` u2, `Characteristics` u2 | `NumberOfSections` ≤ C-PE-SECTIONS (96, the value of the PE inspector's `MaxSections`) |
| Optional header | +24 | `SizeOfOptionalHeader` | `Magic` u2: 0x10B (PE32) or 0x20B (PE32+) | Other values: not parsed |
| | +92 (PE32) or +108 (PE32+) from the optional header | u4 | `NumberOfRvaAndSizes` | Directories beyond this count do not exist |
| Data directory 2 | +96 + 2×8 (PE32) or +112 + 2×8 (PE32+) | u4, u4 | Resource table RVA and size | |
| Data directory 4 | +96 + 4×8 or +112 + 4×8 | u4, u4 | Certificate table **file offset** and size | Used only to bound the overlay |
| Section header | after the optional header, 40 bytes each | | `Name` 8, `VirtualSize` u4, `VirtualAddress` u4, `SizeOfRawData` u4, `PointerToRawData` u4, 16 more bytes | An RVA maps to `PointerToRawData + (RVA − VirtualAddress)` in the section whose range contains it; the result must lie inside `SizeOfRawData` and the file |
| Resource directory table | resource table | 16 | `Characteristics` u4, `TimeDateStamp` u4, `MajorVersion` u2, `MinorVersion` u2, `NumberOfNamedEntries` u2, `NumberOfIdEntries` u2 | Three levels: type, name, language |
| Resource directory entry | after each table | 8 | First field, u4: for the table's first `NumberOfNamedEntries` entries, the offset from the start of the resource table (the low 31 bits) of a name, which is a `u2` count of UTF-16 code units followed by that many units; for the `NumberOfIdEntries` entries after them, an integer ID. Second field, u4: high bit set = offset of a sub-table (the low 31 bits); clear = offset of a data entry | Every structure must stay in the mapped resource directory range. A bounded visited set and the three-level depth limit prevent cycles; at most C-PE-RES-ENTRIES (25,000, the value of the PE inspector's `MaxResourceEntries`) directory entries are visited in total, and a walk that reaches the limit reports "resources not listed completely" instead of failing |
| Resource data entry | | 16 | `DataRVA` u4, `Size` u4, `Codepage` u4, `Reserved` u4 | `DataRVA` is mapped through the section table |

**Overlay:** the bytes from the end of the last section (`max(PointerToRawData + SizeOfRawData)`) to the certificate
table's file offset if it and its size fit wholly in the file and the table starts at or after the last section, otherwise to the end of the file. Validate every section's raw range first. An absent resource directory still allows overlay discovery.

### B.2 Compound file (S-CFB)

Header, 512 bytes:

| Offset | Size | Field | Rule |
|---|---|---|---|
| 0 | 8 | Signature | `D0 CF 11 E0 A1 B1 1A E1` |
| 8 | 16 | CLSID | Ignored |
| 24 | u2 | Minor version | Ignored |
| 26 | u2 | Major version | 3 or 4 |
| 28 | u2 | Byte order | 0xFFFE |
| 30 | u2 | Sector shift | 9 when the major version is 3; 12 when it is 4 |
| 32 | u2 | Mini sector shift | 6 |
| 40 | u4 | Number of directory sectors | Ignored for chains (the chain is followed) |
| 44 | u4 | Number of FAT sectors | Must equal the number of FAT sectors found through the DIFAT |
| 48 | u4 | First directory sector | |
| 56 | u4 | Mini stream cutoff | 4,096 |
| 60 | u4 | First mini FAT sector | 0xFFFFFFFE when there is none |
| 64 | u4 | Number of mini FAT sectors | |
| 68 | u4 | First DIFAT sector | 0xFFFFFFFE when there is none |
| 72 | u4 | Number of DIFAT sectors | |
| 76 | 436 | DIFAT | 109 sector numbers of FAT sectors; 0xFFFFFFFF is unused |

Sector `n` starts at file offset `(n + 1) << sectorShift`. Special values in a FAT or mini FAT: 0xFFFFFFFE end of
chain, 0xFFFFFFFF free, 0xFFFFFFFD FAT sector, 0xFFFFFFFC DIFAT sector. A DIFAT sector holds
`sectorSize / 4 − 1` FAT sector numbers and, last, the number of the next DIFAT sector.

Directory entry, 128 bytes:

| Offset | Size | Field | Rule |
|---|---|---|---|
| 0 | 64 | Name | UTF-16 code units |
| 64 | u2 | Name length in bytes, including the terminating NUL | 2 to 64, even |
| 66 | u1 | Object type | 0 unused, 1 storage, 2 stream, 5 root |
| 67 | u1 | Colour | Ignored |
| 68 | u4, u4, u4 | Left sibling, right sibling, child | 0xFFFFFFFF = none |
| 80 | 16 | CLSID | For the root: `{000C1084-0000-0000-C000-000000000046}` is a Windows Installer package (EX9-1) |
| 116 | u4 | Starting sector | For a stream below the cutoff: a mini sector in the mini stream; for the root: the first sector of the mini stream |
| 120 | u8 | Stream size | For major version 3 only the low 32 bits are used |

A stream of at least 4,096 bytes is the concatenation of the sectors of its FAT chain; a smaller one is the
concatenation of 64-byte mini sectors of its mini FAT chain, taken from the mini stream (the root entry's own chain);
either is cut to the stream size.

Hostile-input rules (D-E06; limits C-CFB-ENTRIES, C-CFB-FAT-SECTORS, C-CFB-FAT-CACHE and C-CFB-CHAIN): ordinary sector
numbers must address a complete physical sector. Mini sector `n` addresses `[64*n, 64*n+64)` inside the root mini stream, with a corresponding in-range mini FAT entry. The root and mini FAT follow physical FAT chains. A data chain is followed for at most `ceil(size / allocationUnit)` + 1 steps (allocationUnit 64 for mini, sectorSize otherwise), and a repeated
sector ends it with an error. The FAT has at most C-CFB-FAT-SECTORS (65,536) sectors; the DIFAT chain is followed for
exactly the header's number of DIFAT sectors, which must not exceed `ceil((65,536 − 109) / (sectorSize / 4 − 1))`;
FAT sectors are read on demand and at most C-CFB-FAT-CACHE (64) of them are kept in memory. The directory is read as
a flat array of at most C-CFB-ENTRIES (16,384) entries; a longer directory is damage of the package, which the reader
refuses (reading only its first entries would leave sibling links that point past them). Only streams of the root
storage are considered: they are found by walking the sibling links from the root entry's child with an explicit stack
and a visited set, so each entry is visited at most once and a looped tree cannot hang the reader
(`EMBEDDED_AND_SIGNATURES.md` §2.3 step 4). A root-level entry that the walk reaches with a sibling index outside the
directory or a name length outside 2 to 64 bytes is damage of the directory, and so of the package: the tree past it
cannot be trusted. This differs from a stream whose sizes or sectors lie, which is damage of that candidate only
(plan §7.3).

### B.3 Windows Installer database (S-RMSI, S-MSI; EX9)

**Stream names.** A name is decoded code unit by code unit: a leading U+4840 marks a table stream and is removed; a
unit from U+3800 to U+47FF yields two characters, `A[(u − 0x3800) & 0x3F]` then `A[(u − 0x3800) >> 6]`; a unit from
U+4800 to U+483F yields `A[u − 0x4800]`; any other unit is itself. `A` is
`0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._`.

**String pool.** Stream `_StringPool`: `u4` whose low 31 bits are the code page and whose top bit, when set, makes
string references 3 bytes instead of 2; then per string `u2 length`, `u2 referenceCount`; an entry with length 0 and a
non-zero count is followed by a `u4` that is the real length: those 8 bytes are one entry with one string number
(S-RMSI; the review observation following EX9 confirms the extended length and numbering). Stream
`_StringData`: the strings' bytes one after another, in the pool's code page. String number 1 is the first entry;
reference 0 is null. FileCat decodes strings as strict UTF-8 only when the code page is 65001, as ASCII with bytes above
0x7F refused otherwise (cabinet names and stream names must be plain; a name that needs another code page makes that
`Media` row unusable, with a reason).

**Tables.** `_Tables`: one string column. `_Columns`: `Table` (string), `Number` (16-bit), `Name` (string), `Type`
(16-bit). A table stream stores its rows **column by column**: all values of column 1, then all of column 2, and so
on; the row count is the stream length divided by the row width. Value widths and codes:

| Column kind | From the type bits | Stored as |
|---|---|---|
| String | bit 0x0800 set (and not the binary pattern) | A string reference: 2 bytes, or 3 when the pool says so |
| 16-bit integer | bit 0x0800 clear and low byte 0 to 2 | `u2`: 0 is null, otherwise the value plus 0x8000 |
| 32-bit integer | bit 0x0800 clear, low byte 4, bit 0x0400 clear | `u4`: 0 is null, otherwise the value plus 0x80000000 |
| Binary | type bits with bit 0x1000 cleared equal 0x0900; or low byte 4 with bit 0x0400 set | `u2`, ignored |

FileCat reads only the `Media` table and from it only the columns named `DiskId`, `LastSequence` and `Cabinet`, found
by name through `_Columns`; `LastSequence` may be 16-bit or 32-bit (EX9-7). Limits: C-MSI-POOL (the string pool and
string data together at most 16 MiB), C-MSI-ROWS (at most 65,536 `Media` rows; more makes the table unusable),
C-MSI-TABLES (the `_Tables` and `_Columns` streams are each read up to 1 MiB; a longer one makes the tables unusable,
CAB-H-05).

**`Media.Cabinet`** (S-MSI "Cabinet"): a value that starts with `#` names a stream of the database, case-sensitive,
whose name is the value without `#`. Any other non-empty value names a file beside the package (S-MSI describes
it as a short file name). FileCat accepts the value when it passes the neighbour-name rule of A.8 and looks the file
up by the case rule of A.8. It does not require the 8.3 form: a longer name that is one safe path segment is
harmless to look up (FileCat's rule).

A neutral database (code page 0) has no declared high-byte mapping. An invalid UTF-8 value or a high byte in any unsupported page prevents opening that row. Index pool entries as checked slices of `_StringData`. Require its lengths to fit the remaining data, row-width divisibility, and a unique, consecutive `_Columns.Number` schema of recognized widths including one string `Cabinet` column before accessing rows. Skip null and empty cabinet values. Treat overlong values as bounded, rejected display entries per `EMBEDDED_AND_SIGNATURES.md` §2.3 step 7. Compare basenames exactly for deduplication before applying A.8, so two distinct exact-case matches on a case-sensitive volume are both considered.
