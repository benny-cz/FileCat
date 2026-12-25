# FileCat CAB support: cabinets inside other files, and signatures

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`. Byte structures are in `FORMAT.md` (Part A.9 for
the signature area, Part B for PE images, compound files and Windows Installer databases). Strings are in
`UI_TEXT.md`. Sources are named as in `SOURCES.md`, experiments as in `EXPERIMENTS.md`.

## 1. Scope

Stage 2 of the plan, in two independent parts:

- **Embedded cabinets** (packages WP-E1, WP-E2; gate G-EMB): a cabinet inside a Windows program file (a PE image) or
  inside a Windows Installer package opens read-only.
- **Signature details** (package WP-R6 in stage 1 for detection and FileCat's own digest; package WP-S1 in stage 2 for
  Windows verification; gate G-SIG).

Never in scope: writing into an `.exe` or `.msi`; signing; any network access. Merge modules (`.msm`) and patches
(`.msp`) are not a supported input (DF-10); §2.3 says what happens when one is opened.

## 2. Cabinets inside other files

### 2.1 The host listing

An `.exe` or `.msi` is opened as a listing of the cabinets it holds (D-E01):

- Location: `Location(Schemes.Archive, "", Location.FileSystem(path), "EmbeddedCabinets")`.
- Reader: `EmbeddedCabinetHostReader : IMemberReader, IVolumeStreams, IVolumeRediscovery, IListingNotes`
  (`src/FileCat.Archives/Cab/`), kind `ArchiveKind.EmbeddedCabinets`.
  `static EmbeddedCabinetHostReader Open(string path, Action<string, SafeFileHandle>? verifyOpened, CancellationToken ct, bool allowCabSiblings = false)`
  calls `Open(path, new CabDiskFiles(verifyOpened, allowCabSiblings), ct)`;
  `static EmbeddedCabinetHostReader Open(string path, ICabFileAccess files, CancellationToken ct)` is the form the
  tests and the fuzz target use. The reader reaches files only through `files` (main plan §5.2.3): the host file
  with `OpenRead(path, followFinalLink: true)`, a cabinet beside a package with
  `OpenRead(sibling, followFinalLink: false)`, the directory's names with `ListNames`.
- `Open` reads the first 8 bytes and runs the whole search of §2.2 or §2.3 once, under one `HostBudget`; the result
  is fixed for the reader's lifetime. `internal int CabinetCount` is the number of members found and `internal bool Cut` records a search stopped by a limit.
- `Format`: CAB-H-13 for a PE image, CAB-H-14 for a package.
- Members: one file per cabinet found, in the order of §2.2 or §2.3. `MemberInfo(index, name, MemberKind.File, length,
  length, null, false, null, details)`: no time; `Details` is CAB-H-10, CAB-H-11, CAB-H-12 or CAB-H-12x.
- `SharesCursor` is false. `Open(index, ct)` returns a seekable, read-only stream over the cabinet's bytes: a slice of
  the file for a PE cabinet, a sector-chain stream for a package stream, an independent-position read-only range over the held sibling file for an external cabinet. Use handle-positioned reads. Disposing a member cursor never disposes the shared file.
- `VolumeStreams` and `VolumePaths`: the host file, then the external cabinets that were opened, so the existing
  witness checks cover them. Before publication and on reuse, `Rediscover()` checks the pre-read handles and the no-follow observations of every attempted external lookup as in main §5.2.6. It returns only successfully held paths. A stable missing or invalid external file contributes neither a member nor a path.
- Notes (`IListingNotes`): CAB-H-03 for a package (the names inside its cabinets are the installer's internal keys);
  CAB-H-05 when the package's tables could not be read and external cabinets are therefore not listed; CAB-H-06 for
  each external cabinet named by the package that could not be opened, with the reason; CAB-H-07 when FileCat runs
  elevated or as root (`ProcessAuthority.IsElevatedOrRoot`), because the members then cannot be entered.
- Warnings (through `warn`, making the listing incomplete): CAB-H-04 when a limit of §2.5 cut the search or the list.
  A malformed candidate is skipped. When a limit cuts discovery before finding any members, preserve CAB-H-04.
- Errors, each an `InvalidDataException` whose text names the host file: `Open` throws CAB-H-01 for a file that
  starts with neither `4D 5A` nor the compound-file signature, and CAB-H-02 for a compound file that is not an
  installer package (it catches the `NotAnInstallerPackageException` of §2.3 step 3). `List` throws CAB-H-01 for a completed search with zero members. A cut search returns zero or more members and warning CAB-H-04. A program file whose headers cannot be read, and a compound file that fails step 1 or 2 of
  §2.3, hold no cabinet FileCat can find: `CabinetCount` is 0.
- `ArchiveFormats.ContainsCabinets` (main plan §5.2.7) opens the reader, returns `CabinetCount > 0 || Cut` and disposes
  the reader without calling `List`, so the only errors that pass through it are those of `Open`.

Entering a member is the existing nested-archive route (`ArchiveProvider.GetChildLocation` → `OpenSpool`): the member's
name ends in `.cab`, so it is flagged as a container by name. Everything that route does applies unchanged: the private
delete-on-close spool, at most 8 GiB per inner archive, four cached spools, nesting depth 8, the refusal while FileCat
runs elevated or as root, the EFS checks on Windows, and origin-mark propagation from the outermost file. The
cabinet's location is `Location(Schemes.Archive, "", hostLocation.WithPath(memberName))`; its container is not a
file-system location, so the provider offers no write capability for it and explains "Archives inside other archives
are read-only." For the host listing itself `ArchiveProvider.ReadOnlyReason` returns CAB-H-08 when the kind is
`EmbeddedCabinets`, instead of the generic "FileCat cannot write this archive format."

A cabinet can also be copied out of the host listing with F5 as an ordinary `.cab` file; that needs no spool and works
while elevated.

### 2.2 Program files (`PeCabinetLocator`)

`internal static PeCabinetList Find(ICabSource source, HostBudget budget, CancellationToken ct)` with
`internal sealed record PeCabinetList(IReadOnlyList<HostCabinet> Cabinets, bool Cut)` and
`internal sealed record HostCabinet(long Offset, long Length, string Name, string Details)`. Structures and field
offsets: `FORMAT.md` B.1 (S-PE). `HostBudget` is §2.5.

1. **Headers.** Read the DOS header's `e_lfanew`; it must be at most C-PE-HEADER, and the PE signature, COFF header
   and optional header must lie inside the file. `NumberOfSections` must be at most C-PE-SECTIONS. Read the section
   table. Any failure: the file holds no cabinet FileCat can find (the list is empty); it is not an error.
2. **Resources.** If data directory 2 exists and maps into a section, walk the resource directory iteratively with an
   explicit work list, three levels deep (type, name, language), visiting at most C-PE-RES-ENTRIES directory entries
   in total. Keep a visited set of (directory offset, level) and enforce the three-level depth limit. Validate table headers, entry arrays, names and data descriptors against the mapped resource directory range before reading. For every data entry, of every type: map `DataRVA` to a file offset; the range
   `[offset, offset + Size)` must lie inside one section's raw data and inside the file. A range that an earlier
   data entry already had (the same offset and size) is skipped. If `Size` is at least C-CAB-HEADER and the first 26
   bytes satisfy `CabHeader.LooksLikeCabinet`, the range is a candidate: validate it (step 4) with the range as its
   limit. Resources are visited in directory order (types, then names, then languages, each in stored order).
3. **Overlay.** The overlay is the range of `FORMAT.md` B.1. Scan it from its start for the bytes `MSCF`, reading
   through a 64 KiB buffer (C-HOST-SCAN-BUFFER), for at most C-PE-OVERLAY-SCAN scanned bytes. At each hit, if the 26
   bytes there satisfy `LooksLikeCabinet`, it is a candidate: validate (step 4) with the overlay's end as the limit.
   After a valid cabinet the scan continues at its end; the cabinet's own bytes do not count against the scan
   allowance. After an invalid candidate the scan continues at the next byte.
4. **Validation and extent.** At offset `p`, require a complete header and file table inside the enclosing resource or overlay. For an overlay, require `cbCabinet` to enclose those tables and fit before its physical limit. Parse against that extent and require nonempty data runs to start strictly before its end. A zero-record folder may start at the end. Extend an overlay extent only for the complete signature range of A.9 beginning there. An implausible overlay extent is a rejected candidate; continue at the next byte so later cabinets remain discoverable. For a resource, preserve its declared in-file size. Never emit a slice beyond the enclosing data or file.
5. **Limits.** Every candidate and every byte read counts against the budget of §2.5; the list stops at C-HOST-CABS
   cabinets (`HostBudget.MaxCabinets`). `Cut` is set when a limit stopped the search while candidates or unscanned
   bytes remained.

Names (deterministic, unique, each ending in `.cab`):

| Where | Name | Details (CAB-H-10, CAB-H-11) |
|---|---|---|
| Resource with type ID 10 | `RCDATA-<name>-<language>.cab` | "Resource RCDATA/<name>, language <language>" |
| Resource with another numeric type | `TYPE<type>-<name>-<language>.cab` | "Resource type <type>/<name>, language <language>" |
| Resource with a named type | `<type name>-<name>-<language>.cab` | "Resource <type name>/<name>, language <language>" |
| Overlay | `overlay-<offset in upper-case hexadecimal, 8 digits or more>.cab` | "Appended data at offset <offset in decimal>" |

`<name>` is the resource's name, or `#` followed by its numeric ID in decimal; `<language>` is the decimal language
ID. A named type or name is made safe for a file name: every character outside `A–Z a–z 0–9 . _ -` becomes `_`, and
the text is cut to 64 characters (C-HOST-NAME-PART, `HostBudget.NamePartChars`). If two members would get the same name under `OrdinalIgnoreCase`, the later one gets
` (2)`, ` (3)` and so on before `.cab`.

Evidence: an IExpress package stores its cabinet as the `RT_RCDATA` resource named `CABINET`, language 1033, a
complete cabinet (EX8-2). Its member name is `RCDATA-CABINET-1033.cab`.

Not found, by design: a cabinet inside a section other than the resource section; a cabinet beyond the scanned part of
a large overlay; a cabinet that is itself compressed or encrypted by the program.

### 2.3 Installer packages (`CompoundFileReader`, `MsiCabinetIndex`)

```
internal sealed class CompoundFileReader
    static CompoundFileReader Open(ICabSource source, HostBudget budget, CancellationToken ct);   // steps 1 to 3
        // throws InvalidDataException when step 1 or 2 fails, NotAnInstallerPackageException when step 3 fails
    Guid RootClassId { get; }
    IReadOnlyList<CompoundStreamEntry> RootStreams { get; }                                        // step 4
    Stream OpenStream(CompoundStreamEntry entry, CancellationToken ct);                            // step 5
internal sealed record CompoundStreamEntry(string RawName, uint StartSector, long Size);
internal static class MsiCabinetIndex
    static string DecodeStreamName(string rawName, out bool isTable);                              // FORMAT.md B.3
    static IReadOnlyList<string>? ExternalCabinets(CompoundFileReader file, CancellationToken ct); // step 7; null: tables unusable
internal sealed class NotAnInstallerPackageException() : IOException("Not a Windows Installer package.");
```

Structures: `FORMAT.md` B.2 (S-CFB) and B.3 (S-RMSI, S-MSI; EX9).

1. **Compound file.** Read the 512-byte header; require the signature, major version 3 or 4 with its sector shift,
   mini sector shift 6 and cutoff 4,096. Build the list of FAT sectors from the header's 109 entries and the DIFAT
   chain, by the bounds of `FORMAT.md` B.2 (the DIFAT chain is followed for exactly the header's count of DIFAT
   sectors; every sector number inside the file). The FAT is not loaded whole: a FAT entry is read on demand through
   a cache of at most C-CFB-FAT-CACHE FAT sectors.
2. **Directory.** Follow the directory's chain for at most `C-CFB-ENTRIES × 128 / sectorSize + 1` sectors and read at
   most C-CFB-ENTRIES entries as a flat array.
3. **Package check.** Entry 0 must be the root entry (type 5) and its CLSID must be
   `{000C1084-0000-0000-C000-000000000046}` (EX9-1). Otherwise the file is not an installer package FileCat reads:
   `Open` throws `NotAnInstallerPackageException`, and the host reader reports CAB-H-02 with the file's name. The check is by content, not by name. Whether merge modules and patch files carry the same class ID
   was not examined; one that does is listed like a package, read-only, and is not a tested input.
4. **Root-level streams.** Starting from the root's child, visit entries by their sibling links with an explicit stack
   and a visited set (each entry at most once, at most C-CFB-ENTRIES visits); keep entries of type 2 (stream). Entries
   of type 1 (storage) are not entered.
5. **Streams.** Determine the allocation space from the stream type and size (B.2). Mini FAT sectors and the root mini stream use the physical FAT. For a user stream below the cutoff, use 64-byte units and validate each mini-sector offset inside the declared root mini stream and each index in the declared mini FAT. A normal stream uses `sectorSize`. Charge every chain step, including preliminary probes and root/mini-FAT lookups, to the shared budget. Require addressable sectors for the requested bytes. Refuse loops, special markers in place of data, or a premature end where its missing bytes are requested. The maximum per-chain length is C-CFB-CHAIN. Validate the physical file range before reading.
6. **Embedded cabinets.** Consider non-table root streams in ordinal raw-name order. The stream-name decoder's `isTable` flag distinguishes the removed U+4840 marker. A duplicate start means the pair (physical or mini allocation space, starting index) is repeated. Probe the first 26 bytes of each eligible stream through its actual allocation space. Validate each candidate's CAB tables against the stream length, then retain an immutable range/chain descriptor for independent seekable read cursors. Reserve checked index counts before allocating. Root, mini FAT, candidates, table readers and all retained members together may hold at most C-CFB-CHAIN 32-bit indices (16 MiB). Reuse the shared descriptors at member open. Dispose temporary arrays and release their charges on failure or after table use. If the total would exceed the limit, preserve the members found and report CAB-H-04. Check for cycles without an unbounded visited array using slow and fast cursors in the same allocation space under the same step budget, stopping at its length/chain limit or end marker.
7. **External cabinets.** `MsiCabinetIndex.ExternalCabinets` reads `_StringPool`, `_StringData`, `_Tables`,
   `_Columns` and `Media` within the limits C-MSI-POOL, C-MSI-TABLES and C-MSI-ROWS and returns each `Media.Cabinet`
   value that does not start with `#`, in row order, without exact repeats (ordinal). Return at most C-MSI-EXTERNAL + 1 distinct bounded names; the last is a cutoff sentinel. Decode each value from its validated pool slice. A slice longer than 1,020 bytes (four per allowed UTF-16 unit) or a result over 255 units becomes a shortened display prefix ending in U+FFFD, which is always refused. Retain only this bounded set of names. A value that
   `FORMAT.md` B.3 cannot decode is returned with U+FFFD for each byte above 0x7F. The host reader then takes the
   first C-MSI-EXTERNAL of these names, whether or not they can be opened; when there are more, the listing carries
   warning CAB-H-04. Each name must pass the neighbour-name rule of `FORMAT.md` A.8 in its form for a decoded name
   (`CabNames.IsNeighbourName(string)`: 1 to 255 characters, no U+FFFD, and the rest of the rule) and is resolved
   beside the package by the rules of A.8 for a neighbouring cabinet:
   the same directory only; the exact name first, then one case-insensitive match on a case-sensitive file system,
   with ambiguity refused; a regular file opened through the file-access seam without following a final link;
   compare the opened file identity against the package and previously accepted external files (including aliases). Record its change token before reading and require complete CAB tables bounded by its own length after the 26-byte probe. Only then keep it as a member;
   anything else adds note CAB-H-06 with its reason (`UI_TEXT.md` §8.4). Installer properties and the registry
   never supply another location.
8. If step 7 cannot decode the tables, the embedded cabinets of step 6 are still listed, with note CAB-H-05.
9. **Limits.** As §2.2 step 5: the budget of §2.5 and C-HOST-CABS apply to the streams and external cabinets
   together.

Names and details:

| Where | Name | Details (CAB-H-12, CAB-H-12x) |
|---|---|---|
| Stream of the package | The decoded stream name; `.cab` is appended unless the name already ends in `.cab` (ignoring case) | "Stream of the package, {size}" |
| File beside the package | The file's name as found on disk; `.cab` is appended unless the name already ends in `.cab` (ignoring case) | "File beside the package, named by its Media table" |

Characters of a name outside `A–Z a–z 0–9 . _ -` become `_`; duplicate names get ` (2)` and so on, as in §2.2.

The file names inside an installer's cabinet are the keys of its `File` table, not the installed names (EX9-6);
FileCat shows them as they are (default DF-10) and says so in note CAB-H-03. Resolving installed names would need the
`File`, `Component` and `Directory` tables and Windows Installer's directory rules, which is out of scope.

### 2.4 Persistence and older builds

- A tab, a history entry or a job journal stores the host location or a nested location in the existing JSON form;
  the only new value is the session text `EmbeddedCabinets`.
- A restored host location is opened again from the file; the member names are computed again. If the file changed so
  that a name no longer exists, entering it reports the existing error `"<name>" is not in the archive.`
- A build without this feature does not know the session text, falls back to the file's name, and reports "This file
  is not in an archive format FileCat reads." It changes nothing.

### 2.5 Hostile input and budgets

One `HostBudget` exists per host file and is shared by every step:

```
internal sealed class HostBudget(long fileLength)
    bool TryRead(long bytes);         // false above min(256 MiB, max(64 MiB, 2 × fileLength)); saturate before doubling   (C-HOST-READ)
    bool TryCandidate();              // false after 4,096 candidates were validated                                    (C-HOST-CANDIDATES)
    bool TryChainSteps(long steps);   // false when chain steps of all streams would pass 16,777,216                    (C-HOST-CHAIN-STEPS)
    bool Exhausted { get; }
    bool TryRetainIndices(int count); // all live CFB sector-index arrays, including provisional arrays
    void ReleaseIndices(int count);   // release on rejection, table disposal or host disposal
```

Every read of the locators goes through `TryRead` (the candidate's own header and tables included), every candidate
through `TryCandidate`, every chain built by `OpenStream` during the search through `TryChainSteps`. When one returns
false the search stops, the cabinets found so far are listed, and the listing carries warning CAB-H-04. Reading a
member's content after the listing is not part of the budget; it is bounded by the member's length and the spool
rules.

| Input | Rule |
|---|---|
| `e_lfanew`, section, directory or resource offsets outside the file | That structure is ignored; the file may list no cabinet |
| Resource directory loops; a huge entry count; many entries for one range | Repeated (offset, level) visits are skipped; at most C-PE-RES-ENTRIES entries are visited; a repeated range is skipped |
| A resource size or overlay that lies about a cabinet | The cabinet is validated by `CabHeader.Read` inside the claimed range; its own reader then applies every rule of the cabinet format to the spool |
| Many `MSCF` byte sequences in an overlay | Each costs one 26-byte check and, if it looks like a cabinet, one candidate; the scan is bounded by C-PE-OVERLAY-SCAN, the candidates by C-HOST-CANDIDATES, the bytes by C-HOST-READ and the list by C-HOST-CABS |
| Compound file: sector numbers outside the file, chains that loop, a FAT or DIFAT that loops, a directory tree that loops, sizes larger than the chain, thousands of streams that share one chain | `FORMAT.md` B.2: bounds on steps, visited sets, flat directory read, the DIFAT count; a repeated starting sector is skipped; chain steps are bounded by C-HOST-CHAIN-STEPS; a stream that is shorter than its declared size reads as an error at that point |
| MSI tables with out-of-range string references, wrong row widths, or oversized pools or table streams | The `Media` table is unusable: note CAB-H-05; embedded cabinets are unaffected |
| External cabinet names with separators, drives, device names, or links | `FORMAT.md` A.8 and B.3: refused name by name with note CAB-H-06 |
| Allocation | Nothing is sized from a field before the field is checked against the file's length; the largest retained items are the directory array (2 MiB), the FAT sector cache (C-CFB-FAT-CACHE sectors), all live sector-index arrays together (16 MiB), the string pool (C-MSI-POOL) and its packed slice index (two 32-bit values per entry, at most 32 MiB for a 16 MiB pool). Decode only schema identifiers and bounded external names. Do not materialize every pool string or Media row |
| Cancellation | The token is checked per directory entry visited, per 64 KiB scanned, per candidate and per table row |

Each parser throws only `InvalidDataException`, `IOException` and `OperationCanceledException`.

### 2.6 Entry

`MainViewModel.TryOpenAsArchiveAsync` (Ctrl+PgDn on a local file that is not an archive by name):

1. `PK` at offset 0: ZIP, as today.
2. `ArchiveFormats.BySignature`: a known archive kind, as today; `Cab` for a cabinet under another extension. The
   tests for `MZ` and for the compound-file signature come after every existing test of `BySignature`, so no file that
   opens as an archive today changes its kind.
3. `EmbeddedCabinets` (the file starts with `MZ` or the compound-file signature): call
   `ArchiveFormats.ContainsCabinets(path, ct)` on the device I/O thread. True: navigate to the host location. False:
   show CAB-H-01 and do not navigate. `InvalidDataException`: show its text (CAB-H-02) and do not navigate.
4. Anything else: the existing message.

The Enter key on an `.exe` or `.msi` keeps its meaning: it opens the file through the system, as for every file that
is not an archive by name, which starts a program and hands a package to Windows Installer. Only the command "Enter
folder or archive" (Ctrl+PgDn) looks inside. Unpack and Find do not look inside these files (D-E04).

## 3. Signatures

### 3.1 Detection and the facts shown

`CabSignatureLocator.Find` (`FORMAT.md` A.9) returns the signature area, or reports a broken signature reference. The
area holds one DER `ContentInfo`, in Windows-signed files followed by zero to seven zero bytes (EX7-2); it has no
`WIN_CERTIFICATE` header.

`AuthenticodeSignature` (D-S01) is the PE inspector's existing reader, moved. In `PeInspector.Extras.cs` today, the
private method `Pkcs7(blob, fields, certificates, ref algorithm, ref signedHash, ref signatures, nested)` appends to
five accumulators owned by `ReadSignature`. After the move:

```csharp
internal sealed class AuthenticodeSignatureFacts          // FileCat.Core.Inspect, AuthenticodeSignature.cs
{
    public List<(string, string)> Fields { get; } = [];
    public List<string[]> Certificates { get; } = [];
    public HashAlgorithmName? Algorithm;
    public byte[]? SignedHash;
    public int Signatures;
}
internal static class AuthenticodeSignature
{
    internal static void Read(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts into);
    internal static void ReadCab(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts into); // §3.1 strict CAB envelope and total cap
}
```

- `Read` is `Pkcs7` with its helpers (`HashName`, `ProgramName`, `CounterSignatureTime`, `TimeStampTime`, `TrimZeros`,
  the two OID constants) moved into the shared routine with its PE behavior preserved; the five accumulators become the members of `into`. It throws what `Pkcs7`
  throws, which is `AsnContentException` (`System.Formats.Asn1`) and `CryptographicException` (from the certificate
  loader), and keeps what it appended before it threw. The fuzz target `authenticode-signature` takes these two
  types as refusals and reports any other exception; such a finding is fixed inside `Read` by refusing the input
  with `AsnContentException`, which changes no output for a blob that did not throw before. It reads one `ContentInfo` and does not require the blob to end
  there. `PeInspector.Printable`, which it calls, becomes `internal`.
- `PeInspector.ReadSignature` keeps its loop over the certificate table, its limit of 8 signatures, its `try` and
  `catch` with the warning "The signature could not be read: " + the message, and its "Signatures" field; it calls
  `AuthenticodeSignature.Read(table.AsMemory(at + 8, length − 8), facts)` and builds its private `Signature` record
  from the facts. Its output for PE files does not change. A separate bound of 64 table entries
  (`PeInspector.MaxCertificateEntries`) ends the loop for a table of many small entries, which before the move could
  add up to 524,288 warnings or throw; the output for any table of at most 64 entries is unchanged
  (`PeSignatureTableTests`).
- Preserve the PE caller's non-cancellation exception boundary, multi-entry iteration and nested behavior. For CAB, expose the content digest only from outer SignedData encapsulating SPC_INDIRECT_DATA_OBJID (S-HDR), with the algorithm's exact digest length and one bounded BER/DER object plus at most seven zero padding bytes. An arbitrary content OID or malformed envelope cannot support a digest match. Signer and timestamp fields are claims from the file. Limit the CAB pass to eight signature records total, including nested siblings, 32 certificates per record and four MiB of input. A cut adds a warning and suppresses a partial digest. The PE regression corpus pins pre-extraction reports.
- `CabInspector` calls `ReadCab` once, on the signature area, inside the same kind of `try` and `catch`, adds the same
  warning on failure, and adds the "Signatures" field by the same rule (when the count is above one).

The reader yields the fields "Signed by", "Issued by", "Certificate valid", "Hash", "Program name", "Time stamp" and
"Signatures", the same fields with the prefix "Nested signature: " for nested signatures, the list of certificates,
and the algorithm and digest of the indirect data. Every field is what the file says.

The details view shows the signature section for any cabinet content the inspector is given: a file on disk, a nested
cabinet, an embedded cabinet (F3 on the member of the host listing).

### 3.2 The signature section and FileCat's own digest comparison (D-S05)

The section has the shape of the PE inspector's "Signature" section, so a program and a cabinet read alike
(`UI_TEXT.md` §5 has every text):

| Order | Part | Content |
|---|---|---|
| 1 | Field "Status" | The state: §3.4 for a Windows result; otherwise one of the states of §3.5 |
| 2 | Fields "Kind" and "Size" | "Authenticode (PKCS #7)" and the area's length, when the cabinet carries a signature |
| 3 | The reader's fields | §3.1, when the cabinet carries a signature |
| 4 | Field "Signed hash matches the file" | CAB-S-20, CAB-S-21 or CAB-S-22, when the reader found a signed hash |
| 5 | Child section "Certificates (n)" | The certificate table, as for PE files |
| 6 | Lines | CAB-S-10 when fields are shown; CAB-S-23 when part 4 is shown; CAB-S-24 when part 4 contradicts a Windows result |

`CabAuthenticodeDigest.Compute` hashes the ranges of `FORMAT.md` A.9 with the algorithm named in the signature
(SHA-1, SHA-256, SHA-384 or SHA-512). The result is compared with the indirect data's digest:

| Result | Value of the field |
|---|---|
| Equal | CAB-S-20 |
| Different | CAB-S-21 |
| Not computed | CAB-S-22 with its reason: `iCabinet` is not 0 or a set flag is set ("the cabinet is part of a set"); the reserve is not exactly the signature layout ("the header reserves other space as well"); the algorithm is none of the four ("the signature uses a hash FileCat does not compute"); `cbCabinet` is above C-SIG-DIGEST-MAX ("the cabinet is larger than 128 MiB") |

The comparison says nothing about who signed: a matching digest under an untrusted or forged certificate still
matches. The line CAB-S-23 says so on every platform. When a Windows result exists and the two disagree (Windows
accepts the signature and FileCat's digest differs, or Windows reports a bad digest and FileCat's matches), the line
CAB-S-24 says that Windows' result is the one to rely on.

Windows checks a second hash in the signature: the hash of the four bytes of `cbCabinet`, inside the link value of
the indirect data (EX16-3, EX16-4). FileCat neither reads nor compares it. A cabinet in which only that hash is
wrong has CAB-S-20 from FileCat and a bad digest from Windows; on Windows the line CAB-S-24 covers it, and on Linux
and macOS the status says that the signature was not checked.

Provenance: the ranges were found by experiment on 90 signed cabinets and one cabinet signed during planning (EX7-5,
EX7-8) and agree with the two Apache-2.0 implementations read for confirmation (S-JSIGN, S-RELIC). The code is written
from `FORMAT.md` A.9; nothing is ported.

### 3.3 Verification by Windows (D-S02)

**Where it runs.** In a process of its own: `FileCat.ShellHost.exe` started with the argument `--verify-trust`
(`ShellHostProtocol.TrustArgument`), at low integrity, for exactly one request, after which it exits. Reasons:

- Authenticode verification parses untrusted data in native operating-system code, and ADR-06 keeps native parsers
  of file content out of the FileCat process. The helper executable exists for that and applies its process
  mitigations before any request. EX13 shows that the calls below give the same results at low integrity as at
  medium integrity.
- The long-lived helper that draws Shell pictures loads third-party handlers for arbitrary files. A trust answer must
  not come from a process in which such code has run, so the check does not use that process, its client, its
  request lock or its failure count. A slow or failed check cannot turn Shell pictures off.
- Using an operating-system component here does not break cross-platform parity of features FileCat implements
  itself: what a platform's trust store says about a signer exists only on that platform, and OD-8 asks for "not
  checked" elsewhere.

**Helper side.** `Program.Main` gains, after the existing test for the EFS worker's arguments:
`if (args is [ShellHostProtocol.TrustArgument]) return CabinetTrust.Serve();`. The trust request size must be 1 and its path nonempty. In `--serve` mode nothing changes; a
request of kind 6 there ends the helper like any unknown kind.

`CabinetTrust.Serve()`: `Mitigations.Apply()`; open standard input and output as binary; write
`Status.Text` with `ShellHostProtocol.ReadyMessage`; read one request with `ShellHostProtocol.TryReadRequest`; if its
kind is not `ShellHostProtocol.TrustRequest` (6), return 3; write `Status.Text` with the line that
`CabinetTrust.Check(path)` returns; return 0. It calls no Shell function.

`CabinetTrust.Check(string path)` returns the answer line:

1. Open the canonical local path held stable by the parent below, with read access and read sharing. Take its identity with
   `GetFileInformationByHandleEx(FileIdInfo)`: the volume serial number and the 128-bit file ID.
2. `CryptSIPRetrieveSubjectGuid(path, handle, out subject)`. If identification fails, exit with no success line. If identification succeeds but the subject is not
   `{C689AABA-8E78-11D0-8C47-00C04FC295EE}` (the cabinet subject; EX7-6), answer `v1;notcab;none;<identity>`.
3. Embedded signature: `WinVerifyTrust(hwnd = INVALID_HANDLE_VALUE, WINTRUST_ACTION_GENERIC_VERIFY_V2, data)` with
   `WINTRUST_DATA`: `dwUIChoice = WTD_UI_NONE` (2), `fdwRevocationChecks = WTD_REVOKE_NONE` (0),
   `dwUnionChoice = WTD_CHOICE_FILE` (1) with `WINTRUST_FILE_INFO { pcwszFilePath = path, hFile = handle, pgKnownSubject = &subject }`,
   `dwStateAction = WTD_STATEACTION_VERIFY` (1), `dwProvFlags = WTD_REVOCATION_CHECK_NONE (0x10) | WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000)`;
   then the same call with `WTD_STATEACTION_CLOSE` (2). The first call's return value is the embedded result.
   The root guard comes first (see below): when it keeps Windows from being asked, its code is the embedded result.
4. Catalog. Acquire a hash context with `CryptCATAdminAcquireContext2` for SHA256, then SHA1 unless already accepted. Compute each hash from the handle with `CryptCATAdminCalcHashFromFileHandle2`. Enumerate every matching catalog with `CryptCATAdminEnumCatalogFromHash` and its previous-context argument until one verifies or the search ends. Obtain each catalog path with `CryptCATCatalogInfoFromContext`; apply the root guard to the catalog file, whose verdict, when it has one, is that catalog's result; otherwise call `WinVerifyTrust` with WTD_CHOICE_CATALOG, upper-case hash member tag, canonical member path, actual handle, calculated hash/size and matching admin context. Keep the same UI, revocation and provider flags. Return zero for an accepted catalog, otherwise the first validation failure in search order, or `none` if no catalog was found. An API/setup error aborts the request (nonzero exit, no success frame). Always close each VERIFY state and release owned catalog/admin contexts. The helper deadline bounds the enumeration.
5. The line: `v1;<embedded, 8 hexadecimal digits, or notcab>;<catalog, 8 hexadecimal digits, or none>;<volume serial, 16 hexadecimal digits>:<file ID, 32 hexadecimal digits>`.
   It is at most 80 characters, within the protocol's message limit. Any other shape is a malformed answer. The
   line is built by `SignatureTrustAnswer.Format` and read by `SignatureTrustAnswer.TryParse`, so one definition
   serves the helper, the verifier, the tests and the fuzz target.

The flags suppress UI, revocation checking and network retrieval of revocation data and certificates. They do not
stop the chain engine from adding to the computer's AuthRoot store a root that Windows' trusted root list names but the
computer lacks: in a disposable Windows Sandbox, Microsoft Root Certificate Authority 2011, once removed, was added back
by the check of a cabinet it signs, with and without a network, through the Cryptographic Services right after the
helper's chain build (review question CABS Q-3; `docs/validation/cab-archive/CABS_Q3_AUTHROOT_20261202.md`). A check
must not change the computer's certificate stores, so the helper applies the **root guard** before each `WinVerifyTrust`
call. From the signed message of the file (`CryptQueryObject`: the cabinet's through its subject interface package, or a
catalog file's), it builds with `CertGetCertificateChain` every chain Windows' call builds, as the CAPI2 logs of the Q-6
sandbox showed them (review question CABS Q-6; `docs/validation/cab-archive/CABS_Q6_SIGNERS_20261202.md`; the guard
review of c7657d3b5), with the flags `CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE | CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL`
(0x104), which add nothing and fetch nothing (measured in the Q-3 sandbox; with the flags the guard adds to them, for
lower-quality contexts, `CERT_CHAIN_TIMESTAMP_TIME` and `CERT_CHAIN_CACHE_END_CERT`, in the guard-only stages of the
program experiment: V2-01 of the guard verification record), and the end certificate, usage, validation
time and additional store Windows uses, so that both choose the same path; where Windows' choice is not known, it builds
each candidate:

- each SignerInfo in order, not only the first, for code signing (1.3.6.1.5.5.7.3.3). Windows looks for a signer's
  certificate in the message, then in the current user's `ROOT`, `TRUST`, `CA` and `MY` system stores (the first three
  include the computer's; the user's `MY` does not include the computer's); so does the guard, and a signer whose
  certificate is in none of them is not chained. A signer whose time stamp verifies is chained at the time stamp's time,
  otherwise at the current time; at a time stamp's time Windows built one cabinet's signer chain with
  `CERT_CHAIN_TIMESTAMP_TIME` and the others without it, so the guard builds both. Windows looks up every signer and
  time stamp before it builds any chain, and every chain of the message has the same additional store: the message's
  certificates; once a lookup of a signer or countersigner missed the message, the signer stores (CAPI2 lists Root's
  certificates next; it shows only the first fourteen or so of a store, with the number of the others); and each
  verified token's certificates (trust sandbox run 4: a second signer missing from the message put the signer stores
  into the first signer's chain). The guard does the same lookups first and builds every chain with that store;
- the signer's one time stamp: its first PKCS #9 countersignature (1.2.840.113549.1.9.6), or else its first RFC 3161
  token (1.3.6.1.4.1.311.3.3.1). A countersignature that verifies (`CryptMsgVerifyCountersignatureEncodedEx`, its signer
  looked up as a signer's) and has a signing time is a time stamp, chained for time stamping (1.3.6.1.5.5.7.3.8) at that
  time, both ways; one that verifies without a signing time is none: Windows chains its signer for code signing and
  accepts the file whatever that chain's status; one that does not verify is chained for code signing and for time
  stamping. A token's signer, looked up among the token's and the message's certificates, is chained without a usage
  at the current time, with those certificates (Windows builds that chain while it verifies the token; when the chain
  stores held more by then, also with those: the two candidates), and, when the token verifies
  (`CryptVerifyTimeStampSignature`), for time stamping at its time, both ways. Windows does not look for a token's
  signer in a signer store (trust sandbox run 10: `CRYPT_E_NOT_FOUND` with that signer only in Root, CA or the user's
  My, also after a signer's lookup had missed the message), nor does the guard; whether it finds one among another
  verified token's certificates is not known, so such a token is unsettled, and the guard does not let Windows be
  asked about its message. Windows (build 26100, the build of every trust sandbox run) checks every token against the
  first SignerInfo's signature, whichever SignerInfo carries it (host parity: `NTE_BAD_HASH` for a token on the second
  SignerInfo over that SignerInfo's own signature), and so does the guard; another build may check it against its own
  SignerInfo's (V2-12 of the guard verification record), so a token on a later SignerInfo whose check against its own
  SignerInfo's signature comes out otherwise is unsettled too. A token attribute with two tokens is verified by neither
  (Windows answers `ERROR_INVALID_PARAMETER`, 0x57);
- what Windows was not seen to do, as a superset whose chains decide nothing: the signer's other countersignatures and
  tokens, each at its own time; a signer found only among an earlier signer's verified token certificates;
- every certificate of the message's bag and of its tokens' bags, without a usage at the current time, deciding
  nothing (`CabinetTrust.BagChainFlags`, which adds `CERT_CHAIN_CACHE_END_CERT` to tell them apart). Root auto update
  adds a root of Windows' list that the engine meets on any path through these certificates, not only on the chain it
  selects: in the trust sandbox's program experiment (the guard review's question 2), a program whose token carries
  DigiCert Trusted Root G4 both self-signed and cross-signed by DigiCert Assured ID Root CA was checked with its
  selected chain trusted through whichever of the two roots was installed, and Windows added the other to AuthRoot; the
  engine returned no lower-quality chain for that path. Each chain build also asks for the lower-quality chains
  (`CERT_CHAIN_RETURN_LOWER_QUALITY_CONTEXTS`); one that needs a root not installed counts as a missing root too
  (`CabinetTrust.OtherChainNeedsRoot`), while the selected chain's own status gives the offline answer. At most 64
  certificates of a message's bags are chained (`CabinetTrust.MaxBagCertificates`, V2-08 of the guard verification
  record): a signature that carries more declines rather than turning its check into a time-out;
- every certificate of the signer stores (the user's `ROOT`, `TRUST`, `CA` and `MY`, with the computer's) whose subject
  is the issuer of a certificate of the bags, of a signer or of a time stamp, and in turn those that may issue them,
  chained like the bags' certificates, deciding nothing, and counted with them toward the same 64 (R-01 of the focused
  verification of the guard). Windows' engine looks for issuers there too, and it fetches a missing root of its list for
  a path it explores (the program experiment's run A, stage p02: DigiCert Assured ID Root CA, the issuer of a bag's
  cross-certificate, was added though another candidate was in the bags), so a cross-certificate in a CA store may lead
  it to a root that is not installed; the guard then finds that root missing and declines.

When none of these chains needs a root that is not installed (`CERT_TRUST_IS_UNTRUSTED_ROOT`,
`CERT_TRUST_IS_PARTIAL_CHAIN`), Windows is asked. What the guard sees is these chains: a root that the engine would
meet only through certificates outside the message's bags (the system stores, issuers cached from earlier downloads) is
not detected. The program experiment measured the one such source it could: with DigiCert Assured ID Root CA
installed and DigiCert Trusted Root G4's cross-certificate, alone and with the self-signed G4 of Windows' list, in the
user's and the computer's CA stores instead of the program's bags, Windows was asked and added nothing (V2-01 of the
guard verification record), while the same certificates in the bags made it add G4 (the guard declines there).
Otherwise Windows is not asked, and the result is the answer Windows gives offline where the guard knows it, found in
Windows' order and without building another chain: a message without certificates gives `TRUST_E_NOSIGNATURE`; content
that does not match the signed digest `TRUST_E_BAD_DIGEST` (`CryptSIPVerifyIndirectData`, which computes the digest as
Windows does); then, signer by signer, a signature that does not verify (`CMSG_CTRL_VERIFY_SIGNATURE_EX`)
`TRUST_E_NOSIGNATURE`, a token attribute with two tokens 0x57, and a time stamp that does not verify
`TRUST_E_COUNTER_SIGNER` for a countersignature or the code of `CryptVerifyTimeStampSignature` for a token, as Windows
reports them (a malformed TSTInfo's decoder error, `STATUS_INVALID_SIGNATURE`, `NTE_BAD_HASH`, `CRYPT_E_NOT_FOUND`,
`CRYPT_E_INVALID_INDEX` for a token without a SignerInfo; `TRUST_E_COUNTER_SIGNER` also for a countersignature whose
content the decoder refuses, as Windows answered it in the host parity; another code of a token's, and a digest check
that fails without `TRUST_E_BAD_DIGEST`, were not seen, so the guard declines for them: V2-13 of the guard verification
record);
then a signer certificate found nowhere `TRUST_E_NO_SIGNER_CERT`; and last the first deciding chain (a signer's, then
its time stamp's) whose status is not 0. A signature or countersignature does not verify only where its verification
fails with a code that says so (`STATUS_INVALID_SIGNATURE`, which the fixtures' changed RSA signatures give,
`NTE_BAD_SIGNATURE`, `CRYPT_E_HASH_VALUE`, `CRYPT_E_AUTH_ATTR_MISSING`, or a format refusal); a lack of memory or a
provider's failure ends the check unfinished (V2-05 of the guard verification record), as does a certificate enumeration
that ends otherwise than with `CRYPT_E_NOT_FOUND` or `ERROR_NO_MORE_FILES`. Any other code follows from the signature's
own bytes (an algorithm crypt32 does not know): Windows meets it too, but whether it then takes the signature as failing
is not known, so for a signer's signature the guard declines, and for a countersignature it builds the chains of both
outcomes and decides nothing with them (R-04 of the focused verification of the guard). When that chain fails only by the root bits, its code is the answer:
`CERT_E_CHAINING` for a partial chain and `CERT_E_UNTRUSTEDROOT` for an untrusted root, for a signer's chain, and
`TRUST_E_TIME_STAMP` for a time stamp's; later chains that fail only by the root bits leave it standing, also a later
signer's chain after a time stamp's failure (trust sandbox run 12, V2-11 of the guard verification record: with the
time-stamped SignerInfo first, Windows answered `TRUST_E_TIME_STAMP` where the second signer's root was missing too). A distrusted
chain (`CERT_TRUST_IS_EXPLICIT_DISTRUST` with the root bits, and the `CERT_TRUST_IS_REVOKED` that Windows sets with the
distrust) gives `TRUST_E_EXPLICIT_DISTRUST` only as the first deciding chain, the first signer's: in trust sandbox run 11
(stage s20, the signer's certificate in the user's Disallowed store under its installed root, status 0x04000024) Windows
answered so for every cabinet whose first SignerInfo had that signer, also with a later signer's root missing, and
`CERT_E_REVOKED` where the distrusted signer came after a signer whose root was missing. Where Windows' answer is not
known, the helper declines with the code 0xA0CA0001 (`SignatureTrustAnswer.RootNotAdded`, shown as CAB-S-31, or CAB-S-37
for a catalog of a file without a signature area; where every chain that needs a root is distrusted, with the code
0xA0CA0002, `DistrustedNotChecked`, whose reason is the distrust: R-05 of the focused verification of the guard): when a deciding chain fails with an error other than the root ones,
before or after the first that fails by its root bits alone (trust sandbox run 8: with one signer's root missing and a
later signer distrusted, Windows reported the distrust), when a distrusted chain is not the first deciding chain, when
its two candidate builds differ before any answer or either of them could change one (a status other than 0 or the root
bits alone), when only a chain that decides
nothing needs the root, when a signer was found only among token certificates, when a signer has two attributes of
its stamp's kind, when a message carries more bag certificates than the guard chains, and, whatever the chains, when
a token is unsettled. For a catalog the answer is the same without
the digest, for which the catalog's listing of the file's hash stands. Signed content that does not decode as
Authenticode's indirect data gives `TRUST_E_NOSIGNATURE`, as Windows reports it (host parity), not a bad digest. A message with no SignerInfo, or whose signers' certificates are nowhere, gives nothing to chain, and
Windows is asked. So does a file with no signed message, or one whose message the subject interface package or the
decoder refuses as content (`CRYPT_E_NO_MATCH`, which `CryptQueryObject` gives for every absent or malformed signature
the Q-4 probe tried; `TRUST_E_NOSIGNATURE`; `TRUST_E_SUBJECT_FORM_UNKNOWN`; the decoder's errors about the bytes, listed
in `CabinetTrust.FormatRefusals`): Windows decodes the message the same way and builds no chain. A time stamp whose
content is refused the same way is read by neither and chained by neither. Any other failure to open the message or a
time stamp, or to read a signer's identity, attributes or certificate, such as a lack of memory or a read error, ends
the check unfinished (`Unavailable`) instead of asking Windows without the guard. Nested signatures
(1.3.6.1.4.1.311.2.4.1) are checked by Windows when the primary signature fails: trust sandbox run 5 showed Windows
chaining a nested signature's signer after an untrusted root and after a bad digest, and not after a primary signature
that passed (as in the Q-3 log). So when the primary signature may fail (an error before its chains, or a chain of it
with any error), the guard walks each nested message as a message of its own, with the stores of the message it is
nested in before its own, and the signatures nested in it, up to 32; none of their chains decides, and since Windows'
answer then depends on them in ways not yet known (host parity: a nested signature's chain error replaced a primary
signature that did not verify, while a primary bad digest stayed), a missing root anywhere makes the guard decline. A
nested value is decoded only when it is walked; one that is no signed message (a ContentInfo of another type, or bytes
the decoder refuses) has nothing to chain but counts as walked: for a ContentInfo of data Windows answered
`CRYPT_E_INVALID_MSG_TYPE` in place of the primary answer, after an untrusted root and after a bad digest (host parity,
V2-06 of the guard verification record). A token or nested value of another CMS type than signed data is refused as
content (its signed-message parameters cannot be read), not taken as a failure of the helper.
With every root installed, the guard changes no result. The order and every code above were compared with Windows' own
answers for test signatures whose roots no root program lists, so that asking Windows changes no store: on Windows hosts
by `CabinetTrustTests.The_guard_s_answer_is_Windows_answer_for_every_test_signature`, and with those roots installed in
the machine's and the user's stores, stage by stage, in the trust sandbox (`eng/validation/cab-archive/trust-sandbox`),
whose checker also compares, in the CAPI2 log, every chain Windows built for a cabinet it was asked about with the
guard's builds (certificate, usage, validation time, the additional store as CAPI2 lists it: the same certificates in
the same order and the same number of others) and requires no chain without the guard's flags before Windows was
asked. Those test roots cannot show a root being added; the Q-3 record shows that for a real one.

Windows receives a path and a handle. EX7 and EX13 measured ordinary same-file calls. The parent keeps the supplied pathname bound to the actual file, including for a provider which reopens it.

**FileCat side.** `ISignatureTrustVerifier` (in `FileCat.Core.Inspect`):

```csharp
public interface ISignatureTrustVerifier
{
    ICabTrustLease? TryAcquire(FileContentSource source, CancellationToken ct, out SignatureTrustOutcome failure);
}
public interface ICabTrustLease : IDisposable
{
    SignatureTrustResult Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken ct);
}
public enum SignatureTrustOutcome { Checked, NotACabinet, TimedOut, FileChanged, Unavailable, NotLocal }
public readonly record struct SignatureTrustResult(SignatureTrustOutcome Outcome, int Embedded, int? Catalog);
public readonly record struct SignatureTrustAnswer(bool NotACabinet, int Embedded, int? Catalog, ulong VolumeSerial, UInt128 FileId)
{
    public static string Format(in SignatureTrustAnswer answer);                              // the line of step 5
    public static bool TryParse(ReadOnlySpan<char> line, out SignatureTrustAnswer answer);    // false for any other shape
}
```

`SignatureTrustAnswer` is in `FileCat.Core.Inspect` (`ISignatureTrustVerifier.cs`) and public, because the helper
executable uses it. `Format` writes the hexadecimal digits in upper case; `TryParse` accepts exactly the shape of
step 5, with upper-case digits, the stated digit counts and no other character, and requires `none` as the catalog
part when the first part is `notcab`. `NotACabinet` is true for `notcab` (`Embedded` is then 0); `Catalog` is null
for `none`.

`Inspectors.TrustVerifier` defaults to null. On Windows, `AppServices` sets it when the helper exists. Only an actual unmodified `FileContentSource` on a local Windows volume can acquire a lease. A wrapper such as `HexPatchOverlay`, which forwards LocalPath, and a nested/member/memory/network source receive the unchecked state. After the cheap signature probe, acquire the lease **before** reading the report fields, area or digest. Repeat the probe under the lease and read all fields from the original source while the lease remains held. An acquisition failure gives an unchecked report and no helper launch. Broken references never call `Verify`. The area hash is an additional check, empty for an unsigned cabinet.

`internal sealed class CabinetTrustVerifier(string helperPath, Func<string, string, ITrustHelper>? start = null) : ISignatureTrustVerifier`,
with `internal interface ITrustHelper : IDisposable { Stream Input { get; } Stream Output { get; } void Kill(); bool WaitForExit(TimeSpan remaining, out int exitCode); }`
for one started helper process (its standard input and output). `start(executable, arguments)` is by default an
adapter over `RestrictedProcess.Start(executable, arguments, lowIntegrity: true, memoryLimitBytes: 1L << 30, requireLowIntegrity: true)`; the
fault tests of gate G-SIG pass a scripted helper.

**Lease and verification.** WP-S1 adds a default-false `requireLowIntegrity` parameter to `RestrictedProcess.Start`. For trust checks a failed restricted start ends before ordinary-token fallback. Other Shell callers retain their existing behavior.

1. `TryAcquire` reopens `source.HeldFile` via `ReOpenFile` with read access, FILE_SHARE_READ and no write/delete sharing. Retain it throughout inspection and verification. Require a disk file, usable native volume/file ID and comparable change evidence. Obtain the normalized volume-GUID path with `GetFinalPathNameByHandleW`; require a local volume (a removable, fixed, CD-ROM or RAM-disk drive) whose file system gives the file a 128-bit file ID and change evidence, as NTFS and ReFS do. FAT32, exFAT and UDF give neither a 128-bit ID nor, on FAT32 and exFAT, a change time (measured on virtual disks of each on the Windows test machine): a cabinet there is `NotLocal`, as one on a network path, because Windows' answer could not be tied to the file. For the pathname required by WinTrust, hold the normalized ancestors from that volume root using directory-relative, no-follow directory opens that share reading and writing but never deletion: the folders' names stay pinned (renaming or removing a folder needs delete access), while other programs can still create entries in them and rename or move files into them (the target folder of a rename is opened for writing, so read sharing alone would make every rename into a folder of the path fail for every program while a check runs). Open the final leaf relative to this chain and compare its identity to the reopened original. Refuse reparse points, remote or unresolvable volumes, more than `CabinetTrustVerifier.MaxGuardComponents` (256) components or a lookup/identity failure. Keep the guards through helper exit. A known nonlocal volume returns `NotLocal` and selects `CabTrustSituation.NotALocalFile` without calling the helper. Sharing/identity conflicts yield `FileChanged`; unclassifiable evidence gives `Unavailable`. This arrangement keeps both inputs to native verification bound to the viewer's file.
2. `lease.Verify` recomputes the area's SHA-256 on the held file and compares it with the inspector's value. A new unsigned file or another file with the same signature bytes cannot substitute for the original viewer. Recheck `SourceChangeToken.Holds` before accepting a result. Missing or incomparable evidence gives an unchecked outcome.
3. One monotonic deadline of `min(120,10+floor(length / 50 MiB))` seconds covers helper start, ready, request, reply, EOF and normal exit. Require `Status.Text` with `ready`, request kind 6/size 1/stable local path, then one `Status.Text` of at most 80 UTF-16 units matching step 5, EOF and exit 0. Check status and length before allocation. Cancellation/timeout kills the job and closes the pipes to unblock active reads. Dispose handles, pipes, process and lease on every exit. Cancellation throws, timeout gives `TimedOut`, and malformed/extra output, a failed start or nonzero exit gives `Unavailable`.
4. Compare the helper's identity with the held file and recheck the token. Mismatch gives `FileChanged`; `notcab` gives `NotACabinet`. A validly framed reply from a compromised process can lie. Display it as the Windows verification helper's result; it never authorizes mutation, removal of a signature, publication or the identity of a displayed certificate. Structural inconsistency (e.g. an embedded success for an unsigned cabinet) cannot produce acceptance.

The check starts when the details view of a cabinet file is produced and ends with it: the viewer's token cancels it
when the view closes. The report appears when the check has answered or reached its limit. Browsing into a cabinet,
listing, copying and testing never start a check (D-S03).

### 3.4 States after a Windows check

Result codes are Windows' `HRESULT` values; their meanings are from S-WVT. For a structurally unsigned cabinet, any embedded code other than 0x800B0100 is an inconsistent claim and gives CAB-S-37 with `Unavailable`. For a structural signature with NOSIGNATURE use the explicit rows below. Rows 1 to 6 were observed (EX7-6, EX7-7,
EX7-9, EX13); the others follow the documented meaning of each code.

| Embedded result | Catalog result | State | Status text |
|---|---|---|---|
| 0 | `none` or not 0 | Accepted signature in the file | CAB-S-01 |
| 0 | 0 | Accepted signature in the file, and listed in a catalog | CAB-S-02 |
| 0x800B0100 | 0 | No structural area: catalog accepted. Structural area present: embedded signature unaccepted, catalog accepted | CAB-S-03 or CAB-S-12 respectively |
| 0x800B0100 | `none` or not 0 | No structural area: no accepted catalog. Structural area present: Windows did not recognize the signature | CAB-S-04 or CAB-S-09 respectively |
| 0x80096010 (bad digest) | any | The content does not match the signature | CAB-S-05 |
| 0x800B0109 (untrusted root) | `none` or not 0 | Signed, but the chain ends in a root this computer does not trust | CAB-S-06 |
| 0x800B010A (chain could not be built) | `none` or not 0 | Signed, but the chain could not be confirmed without the network | CAB-S-07 |
| 0x800B0101 (expired), 0x800B0111 (explicitly distrusted), 0x800B0004 (subject not trusted) | `none` or not 0 | Not valid, with the reason for that code | CAB-S-08 with CAB-S-08a, CAB-S-08c or CAB-S-08d |
| Any other non-zero code | `none` or not 0 | Not valid, code shown in hexadecimal | CAB-S-09 |
| Any non-zero code other than 0x800B0100, 0x80096010 and 0xA0CA0001 | 0 | The signature in the file is not accepted, but the file is listed in a catalog | CAB-S-12 |
| 0xA0CA0001 (`RootNotAdded`: the helper declined, §3.3) | any | The signature in the file was not checked: Windows might add a root certificate to check it | CAB-S-31 with that reason |
| 0x800B0100 | 0xA0CA0001 | No structural area: no catalog was checked, as the helper declined | CAB-S-37 with that reason |
| 0xA0CA0002 (`DistrustedNotChecked`: the helper declined, every chain that needs a root distrusted) | any | The signature in the file was not checked: a certificate of it is distrusted | CAB-S-31 with the distrust reason |
| 0x800B0100 | 0xA0CA0002 | No structural area: no catalog was checked, as the helper declined for a distrusted certificate | CAB-S-37 with the distrust reason |

A code for a revoked certificate has no row: revocation is not checked, so Windows does not return it here; if it
appears, it is shown by CAB-S-09.

The table of this section and the table of §3.5 are one pure function,
`internal static string CabInspector.TrustStatus(CabTrustSituation situation, SignatureTrustResult result, bool carriesSignature, bool brokenReference)`,
with `internal enum CabTrustSituation { NotWindows, NotALocalFile, NoVerifier, Asked }` for the first three rows of
§3.5 and for a check that was requested; `result` is read only for `Asked`. It returns the status text. The tests
and the fuzz target `cab-trust-answer` call it.

### 3.5 States without a Windows result

| Situation | Cabinet carries a signature | Cabinet carries none |
|---|---|---|
| Linux or macOS | CAB-S-30 | CAB-S-34 |
| Nested/embedded cabinet, modified viewer overlay, or a network path on Windows | CAB-S-33 | CAB-S-34 |
| Windows, local file, no verifier (before WP-S1, or the helper executable is missing) | CAB-S-35 | CAB-S-36 |
| Windows, local file, the check did not finish | CAB-S-31 with the reason of its outcome: `TimedOut`, `FileChanged`, `Unavailable` or `NotACabinet` | CAB-S-37 with the same reason |
| The header holds a broken signature reference (any platform) | CAB-S-32; no check is requested | — |

### 3.6 What a change does to a signature

OD-3: a change to a signed cabinet removes the signature after the consent CAB-RV-01. The rebuilt cabinet has the
unsigned shape (`FORMAT.md` A.3): no reserve fields, flag 0x0004 clear, `cbCabinet` equal to the file length, nothing
after it. `signtool` signs a cabinet of that shape by inserting the reserve itself (EX7-8), so a user can sign the
result again with their own tools. FileCat never signs and never reserves space for a signature.

A cabinet that is signed only through a Windows catalog (state CAB-S-03) carries nothing in the file that FileCat
could warn about: it is changed without the signature question, and afterwards its hash is no longer the one the
catalog lists. The capabilities document says so (main plan §8.5).

Saving an F4 working copy separately requires a newly created destination under main §5.8.1/OQ-5. A destination equal to the signed cabinet, an alias or any other existing file must survive unchanged.

An installer package can pin an external cabinet's signer or hash in its `MsiDigitalSignature` table; FileCat cannot
see that from the cabinet. The consent text and the release note CAB-REL-03 say so.

### 3.7 Fixtures

`TESTS.md` §3.6: structural fixtures built in the tests (the reserve layout of `FORMAT.md` A.9 and a PKCS #7 blob in
the layout of EX16, signed with a key that exists only in the test's memory; Windows reports such a cabinet as
untrusted and, after a change, as having a bad digest, which are the expected results, EX16-4); Windows' own signed cabinets, read in place at test time on the Windows test machine and never
copied; and the `signtool` digest flow of EX7-8 as a machine-local lane. No route creates or imports a certificate or
key in any certificate store.
