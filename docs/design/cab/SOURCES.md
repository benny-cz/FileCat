# FileCat CAB support: sources, terms and provenance

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`. It lists every source the plan draws on, the
terms it is published under, what it contributed, and the pinned identity of anything that was read as source code.
Other parts of the plan cite these entries by ID ("S-SDK", "S-PATCH" and so on).

## 1. Rules applied during planning

FileCat is MIT-licensed. LIC-01 to LIC-04 of the archive-writing plan apply unchanged, and for this work the owner's
request extends LIC-02 to every new component: no GPL, AGPL, LGPL or weak-copyleft source is ported, derived from or
read, for decoders and parsers as well as encoders.

During this planning run:

- No source file of libmspack, cabextract, Wine, ReactOS, 7-Zip, p7zip, gcab, msitools, libmsi, libgsf, chmlib,
  Ms-Compress, wimlib, osslsigncode, XADMaster or compcol was opened or fetched.
- `src/FileCat.Archives.Rar15/` and `tests/FileCat.Core.Tests/Rar15TestEncoder.cs` (FileCat's LGPL ports of XADMaster)
  were not opened, by the planner or by any of the research and review agents; each agent's brief carried this rule.
- bsdtar and 7-Zip were run as black boxes only.
- Every algorithmic statement, table and constant in the plan cites a specification below, a pinned permissive source
  below, a fact reported by the planning prompt, or an experiment in `EXPERIMENTS.md`.

Rules for the implementer, which the launcher prompt of the main plan (§10.4) repeats: the same exclusions apply; the plan and its appendices are
the only format and algorithm source; a question the plan does not answer goes back to the owner as a plan revision,
never to an excluded project's source.

## 2. Specifications and documentation

"Fetched" gives the SHA-256 of the copy read on 23 November 2026. The copies are not in the repository.

| ID | Source | Identity as read | Terms | Contributed |
|---|---|---|---|---|
| S-SDK | Microsoft, "Microsoft Cabinet Format" (Cabinet SDK document: Cabarc guide, Cabinet File Format, FCI/FDI library description, LZX Data Compression Format, MakeCAB guide, MSZIP Data Compression Format), `https://learn.microsoft.com/en-us/previous-versions/bb417343(v=msdn.10)` | HTML, 282,783 bytes, SHA-256 `8e9e7c5087bfb5e4539d75e8cdf23dcaee2bb52a11df7f257e8724e14a3b342e`; page dated 2013-11-19 | "Copyright © 1997 Microsoft Corporation. All rights reserved." on each part. Documentation: read and implemented from its descriptions. Its C code (the checksum routine) is not copied; `EXPERIMENTS.md` EX3 states the algorithm in FileCat's words and proves it | Every CAB structure and field; flags; attribute bits; the checksum description; the UTF name scheme; the MSZIP rules; the LZX concepts and tables; the MakeCAB directives used in fixture recipes |
| S-MCI | Microsoft, [MS-MCI] "Microsoft ZIP (MSZIP) Compression and Decompression Data Structure", revision 7.3 | DOCX dated 2016-10-17, SHA-256 `5a0ec4732a7f534f9c3e5be8b3fbd036e045f4818472cefb4da392b59d29987a`; PDF SHA-256 `cb097c434e1cfccb368f0d7e9084ab4d47a65809a2eea94bbf41f9722c1a0343` | Microsoft Open Specifications notice: copies may be made to develop implementations, and code samples may be distributed in them; no patent licence is granted by the notice. The planning prompt reports that the document is under neither the Open Specifications Promise nor the Community Promise. No patent clearance is claimed | The `CK` signature; one complete deflate stream per block; "the history buffer MUST be maintained"; the 32 KiB + 12 limit |
| S-PATCH | Microsoft, [MS-PATCH] "LZX DELTA Compression and Decompression", revision 14.1 (19 August 2025) | DOCX SHA-256 `1270a090d87a07861a0e718e11bd4646ecb0053e7c8d91ffe2d6ad97ba77f887`; PDF SHA-256 `ea17466b97c9a9d4e2c815538387bf442fb2393ed29632c6f58b2c47ef1f29fe` | As S-MCI | The corrected LZX details that the SDK text gets wrong (EX5-14): path length delta, aligned offset block layout, position slot counts, E8 translation pseudocode, the padding byte after an uncompressed block. LZX DELTA's own additions (reference data, chunk prefix, extra length field, windows above 2 MB) are not used |
| S-CFB | Microsoft, [MS-CFB] "Compound File Binary File Format" | DOCX dated 2026-10-26, SHA-256 `11785769b9e64acfcaad7110a88408a6c7be6b9f5de72e5786d64c9377a352ae`; PDF SHA-256 `dc5c9924fb9b1eaf074e319511fb99121c22124e868461f1de95849fdd3d6919` | Open Specifications notice; under the Open Specifications Promise (reported by the planning prompt) | The compound-file header, sector chains, FAT, DIFAT, mini FAT, mini stream and directory entries |
| S-RFC1951 | P. Deutsch, RFC 1951 "DEFLATE Compressed Data Format Specification version 1.3" | Text, SHA-256 `5ebf4b5b7fe1c3a0c0ab9aa3ac8c0f3853a7dc484905e76e03b0b0f301350009` | IETF RFC | Deflate block types; stored block layout; back-references across block boundaries (section 3.2) |
| S-PE | Microsoft, "PE Format", `https://learn.microsoft.com/en-us/windows/win32/debug/pe-format` | HTML SHA-256 `60133f3a6fc43f972e2fe902ebf087f78e0cd728ecbcc84b74f1a8ee7aa54cf9` | Microsoft Learn documentation | Headers, section table, data directories, the resource directory tree, the certificate table |
| S-MSI | Microsoft, Windows Installer documentation: "Media Table", "File Table", "Cabinet" (data type), "Including a Cabinet File in an Installation", "Digital Signatures and External Cabinet Files", "Authoring a Large Package", "MsiDigitalSignature Table", "_Streams Table" | HTML pages under `https://learn.microsoft.com/en-us/windows/win32/msi/`; SHA-256, in that order: `5fd6c9ef48a8e73adec5f1fcb7e8310a29648bc712f9343a1ce3f27cb7cb214a`, `166d0550fff9382f439a4ae28573cbd197010366df4d44a492a04c01a2ea0756`, `3965241dce8028ea477096d17385e5e418fdcdb44e92c3ab953fff1375c2c5db`, `883f6e13fe4fd093eeb6e31228f44657f0c71df397822bbe1bb88278ad7a38e2`, `0c17ea5343c691eb46d8e145a397a636bd4a54fc0b2b7829c2f2707258c3fbd9`, `c8b973b9b7953582af7fab927298f54961249cefefca01cc690ea9a474db51cb`, `b7b89f940f15586e6121841566591d851b33aae4a9fad27b064c57cc894afb03`, `60fffa89d814027d5c9a6956fcf45628221c5710b01d7eb78c49da800992394d` | Microsoft Learn documentation | `#name` means a stream, without `#` a file beside the package (described as a short file name); stream names are case-sensitive and external names are not; cabinet file names are `File` table keys; `i2` and `i4` sequence columns; the installer checks an external cabinet's signature against the package |
| S-HDR | Windows SDK 10.0.26100.0 headers `fci.h`, `fdi.h`, `fdi_fci_types.h`, `WinTrust.h`, `SoftPub.h`, `mssip.h`, read in place | Hashes in EX1 | Windows SDK licence; read for constants and structure layouts, not copied | `typeCompress` masks; FCI limits; `WINTRUST_DATA` and its flag values; `WINTRUST_ACTION_GENERIC_VERIFY_V2`; `SPC_CAB_DATA_OBJID` |
| S-WVT | Microsoft, "WinVerifyTrust function", `https://learn.microsoft.com/en-us/windows/win32/api/wintrust/nf-wintrust-winverifytrust` | HTML SHA-256 `8cfaffe636c3093ba8f70fe6790debfe25fa0b56847cad5ae39d7e6450fad4e0` | Microsoft Learn documentation | Return values and their meaning |
| S-QTM | Matthew T. Russotto, "Quantum compression format", `http://www.russotto.net/quantumcomp.html` | HTML, 15,790 bytes, SHA-256 `0f50404edf143a1ec16d227d721ac37a41526e89cb86e231cf46d231cf39573e` | **No licence statement.** A published description of a format with tables and a partial decoder listing. Section 5 distinguishes the prose, C-form tables in Appendix A and partial C listing in Appendix B. EX10 is interoperability evidence for the probes run. This entry is quarantined | The whole Quantum design: models, update and reorder rules, selectors, slot tables, the arithmetic decoder's equations, framing in CAB |
| S-X690 | ITU-T X.690 (DER) | Standard | ITU-T recommendation, freely available | DER in the recorded cabinet fixtures; the existing PE parser uses the BER reader, which also accepts DER (`FORMAT.md` A.9) |
| S-RFC3629 | F. Yergeau, RFC 3629 "UTF-8, a transformation format of ISO 10646" | Text, 33,856 bytes, SHA-256 `a2a3a39457d30420c812f87a38cc2b9194832f6982ef17e619de7d816879d6a6`, fetched on 27 November 2026 | IETF RFC | The standard form of UTF-8 that a flagged name must have: no overlong sequence, no surrogate code point, at most U+10FFFF (`FORMAT.md` A.6) |

**Review additions to the documentation register.** The following first-party pages were read for the stated API and format facts. Microsoft Learn pages are documentation, the CFB pages carry the Microsoft Open Specifications notice, and the Linux and Apple manuals are published API descriptions. No sample or implementation code is taken from them.

| ID | Primary documentation and contribution |
|---|---|
| S-WVT-A | The file input requires a pathname and accepts an opened handle. Revocation, cache-only behavior and VERIFY/CLOSE ownership follow the documented flags. Catalog iteration accepts the previous context. [WINTRUST_FILE_INFO](https://learn.microsoft.com/en-us/windows/win32/api/wintrust/ns-wintrust-wintrust_file_info) · [WINTRUST_DATA](https://learn.microsoft.com/en-us/windows/win32/api/wintrust/ns-wintrust-wintrust_data) · [CryptCATAdminEnumCatalogFromHash](https://learn.microsoft.com/en-us/windows/win32/api/mscat/nf-mscat-cryptcatadminenumcatalogfromhash) · [CryptSIPRetrieveSubjectGuid](https://learn.microsoft.com/en-us/windows/win32/api/mssip/nf-mssip-cryptsipretrievesubjectguid) |
| S-OPEN | Reopen the actual Windows object with read sharing only, resolve its normalized local volume-GUID path, then use directory-relative opens with explicit reparse handling. Directory enumeration reports file IDs and attributes. [ReOpenFile](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-reopenfile) · [GetFinalPathNameByHandleW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew) · [NtCreateFile](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntcreatefile) · [FILE_ID_EXTD_DIR_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_extd_dir_info) |
| S-UNIX-OPEN | Published OS manuals for directory-relative/nonblocking/no-follow opens and directory iteration. The checkout also supplies the native leaf-identity contract in `UnixFiles.StatChild`. [Linux open/openat](https://man7.org/linux/man-pages/man2/open.2.html) · [Apple directory traversal](https://developer.apple.com/library/archive/documentation/System/Conceptual/ManPages_iPhoneOS/man3/readdir.3.html) |
| S-CFB, S-MSI (specific sections) | Independent mini/normal sector number spaces, root stream special case, and the neutral code page. [CFB directory entries](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/b37413bb-f3ef-4adc-b18e-29bddd62c26e) · [CFB root entry](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/026fde6e-143d-41bf-a7da-c08b2130d50e) · [Neutral MSI code page](https://learn.microsoft.com/en-us/windows/win32/msi/creating-a-database-with-a-neutral-code-page) |
| S-DOTNET | `InvalidDataException` is sealed. [Microsoft .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.io.invaliddataexception?view=net-10.0) |
| S-MCI, S-PATCH (specific sections) | [MSZIP format](https://learn.microsoft.com/en-us/openspecs/exchange_server_protocols/ms-mci/3048c471-f739-4d30-bcb3-a962cfe84a69) · [LZX bitstream](https://learn.microsoft.com/en-us/openspecs/exchange_server_protocols/ms-patch/517e354e-a5c5-4239-ada5-25389cfe3170) |


## 3. Permissive source code that was read

Each file was checked for notices of other origins before it was read. Nothing from these projects is copied into
FileCat by this plan; they are sources of facts, each confirmed by an experiment.

| ID | Project and licence | Pinned identity | Files read | Notices of other origins | Contributed | Confirmed by |
|---|---|---|---|---|---|---|
| S-JSIGN | jsign, Apache-2.0, Copyright Emmanuel Bourg and contributors | `github.com/ebourg/jsign` commit `cf5d2ceaf2ec80cb793f7377749ef811d4be4d34`; archive SHA-256 `d6befa7d93a15395a0e897cd987c2d57e63651095c544483c290f936a9e64b2e` | `jsign-core/src/main/java/net/jsign/mscab/MSCabinetFile.java` (SHA-256 `c2ed5c2ec365ed3447224f77d4a0f39fc71dfea535ffab0d1f2f7efc8ffb9136`), `CFHeader.java` (`db6388588d82834df588919a6285a78467c128171d8d9a1289a7980a59f5e43c`), `CFReserve.java` (`844e044fa21452fb1f8bca9465431500b94d5c1d17f8905f43fc99da84c57d0d`), `CABSignature.java` (`d0ce9498b01b7d72e4be9fb8043356c4bf7dc246008a0f15a21f350f5294adbe`) | None found (searched for the excluded projects' names and for "GPL") | The reading of the 20-byte reserve as two 16-bit lengths, an empty first structure and a 16-byte signature structure (offset, size, 8 unused bytes); the Authenticode digest rule for cabinets | EX7-2, EX7-5 |
| S-RELIC | relic, Apache-2.0, Copyright SAS Institute Inc. | `github.com/sassoftware/relic` commit `02c54d584ca9eaa8f648763cd53bc77c4ff3d19c`; archive SHA-256 `bdd71b33330d09aef0ee19bfd2d4582d474b2a28d7e207dcff693490c4424f77` | `lib/cabfile/cabfile.go` (`5aeeb52ab868dc5a418c2947cf63a24647a9c3e1a1ae1759d8098cbbe7e3afd2`), `lib/cabfile/structs.go` (`9a086213e678980d1d4ad03853391ed07c3eaa1e3de62c8be03dd74540d3a101`), `lib/authenticode/cabfile.go` (`e9cd2f4113c958bd829d22feb4699e88a45addbeadc5cebebe01740af547615b`) | None found | A second statement of the digest rule; padding of the signature to a multiple of eight bytes | EX7-2, EX7-5 |
| S-RMSI | Rust `msi` crate, MIT, Copyright (c) 2017 Matthew D. Steele | `github.com/mdsteele/rust-msi` commit `3767cf24a40f977b8c89259c79c4ec2c21e0607d` (version 0.11.1); archive SHA-256 `234493a5a0e2a6fb5816eb82833733def0b64825eab3588662856f4e8cd7ea5c` | `src/internal/streamname.rs` (SHA-256 `6154a36aabeef62cde5eac35e6958db218ea6ed2e7a1e960b7d062e769e68a33`), `stringpool.rs` (first 140 lines; `9a776c2800dd0cef7035ac0af0e8c31afd30d86bac25cfba2b135781835b26f3`), `column.rs` (type bits and value reading; `cf529b38d195db313d2aca577f35ff2f67824ec2e2e97c9a04edf69a81cca5af`), `table.rs` (`read_rows`; `852359031bb7b3c67ee6692e73cf2d23a20503d36f31f45687103a9c24d0b9d9`), `package.rs` (the `_Tables` and `_Columns` bootstrap; `6ae6358b4ee7adafe36221b3a72f8f5cfb684b33883b7fbfd64a0ede1a061d19`) | None found | MSI stream-name coding; string pool layout; column type bits; column-major table storage; integer and string-reference encodings | EX9-3, EX9-7 |

If a later revision ports code from one of these projects instead of only using the facts, LIC-03 and LIC-04 apply
then: a folder under `licenses/` with the commit, file hashes and changes, the notice in `THIRD-PARTY-NOTICES.md`, and
for Apache-2.0 the NOTICE text and change marks. This plan ports none.

Review verification reproduced the hashes of all twelve named source files from the three pinned commits above, checked the pinned project licenses and searched those files for attribution and references to the excluded implementations. S-JSIGN refers to a Microsoft specification. S-RMSI includes project issue links on column variants and a FAQ reference on row count. FileCat's row cap is its own policy. No excluded implementation was opened. The scoped upstream path histories include Steele’s initial [stream-name work](https://github.com/mdsteele/rust-msi/commit/59ae3f5e8ed78dba1af01ccb2a6213ec382b85ab), [pool](https://github.com/mdsteele/rust-msi/commit/ef6491921537882187a94c8d0fe379af9095fa12) and [tables](https://github.com/mdsteele/rust-msi/commit/b225296f4523b3e8ef763a905a6a73eaa36bcb52), Lee’s [CAB support in jsign](https://github.com/ebourg/jsign/commit/324b2415d856ed537adcda2a9785e80d50e444d2), and Tharp’s [CAB support in relic](https://github.com/sassoftware/relic/commit/e80adc6edd7fb9550e8e27f2dc63efbcb7c06f15). No checked path-history message attributed these routines to an excluded implementation. This identity, notice and history check is not an author attestation. EX7/EX16 supply an independent digest check; EX9 and the review MSI observation independently check the observed table and string layouts. [S-JSIGN license](https://github.com/ebourg/jsign/blob/cf5d2ceaf2ec80cb793f7377749ef811d4be4d34/LICENSE.txt) · [S-RELIC license](https://github.com/sassoftware/relic/blob/02c54d584ca9eaa8f648763cd53bc77c4ff3d19c/LICENSE) · [S-RMSI license](https://github.com/mdsteele/rust-msi/blob/3767cf24a40f977b8c89259c79c4ec2c21e0607d/LICENSE)

## 4. Candidates that are not used

| Candidate | Finding | Status |
|---|---|---|
| lzxd (Rust, MIT or Apache-2.0), `github.com/Lonami/lzxd` commit `4f477bdbf19129954c4ce2774363276dd48c8db3` | A text search of the fetched tree for the excluded projects' names printed two comment lines of `src/lib.rs` (314 and 315), which point to gcab's `decomp.c` and libmspack's `lzxd.c` for one behaviour. Nothing else of that file, and no other file of the project, was read | **Excluded from derivation.** The two provenance comments were seen during source screening. FileCat’s LZX decoder is written from S-SDK and S-PATCH, with every disputed point settled by EX2, EX5, EX10, EX12 and EX14 |
| lzxc (Rust), crates.io `lzxc` 0.2.0, repository `github.com/landaire/acceleration` | Described as an encoder for streams "decodable by the `lzxd` crate"; no statement of where its design comes from | **Blocked, not read**, as the planning prompt requires |
| Rust `cab` crate (MIT), `github.com/mdsteele/rust-cab` commit `6cf11ae8f78c06e379bdfb0451e53b8ddfc106bd` | Depends on lzxd for LZX | Fetched, **not read**; nothing in the plan comes from it |
| Rust `cfb` crate (MIT), commit `a424339b727031cb4c0b56851d00ae128ef1a60c` | — | Fetched, **not read**; the compound-file part comes from S-CFB |
| go-winio `wim/lzx` (MIT, Microsoft), commit `62629cf958d03fbc744fd4b6ca1ae6a19f5a79dc` | Implements WIM's LZX variant | Fetched, **not read** |
| libarchive's CAB reader (BSD-2-Clause), tag v3.8.9, commit `27cbc7827172698143e440801fc0ba39ccb4f1f5`, file SHA-256 `ed72771830bb8be5b07f10ba336992528cd7eb73cd774fee2f748f5e22f97654` | — | Fetched, **not read**. libarchive appears in the plan only as the black-box oracle bsdtar 3.8.9. Because FileCat ports nothing from it, bsdtar stays an independent oracle for FileCat's decoders |
| [exav](https://github.com/sylvinus/exav/tree/66d44c17306cc1da66a9c292e6fdc94d17baca0a) CAB Quantum decoder (MIT, Copyright 2026 Sylvain Zimmer), commit `66d44c17306cc1da66a9c292e6fdc94d17baca0a`, `qtm.rs` Git blob `72d28d2db7e18589a1125cad7a6c0d6cb29a0153` | The [file's provenance note](https://github.com/sylvinus/exav/blob/66d44c17306cc1da66a9c292e6fdc94d17baca0a/crates/exav-unpack/src/formats/cab_parse/qtm.rs) says it was written from a functional specification and used cabextract/libmspack only as a black-box oracle. The [project license](https://github.com/sylvinus/exav/blob/66d44c17306cc1da66a9c292e6fdc94d17baca0a/LICENSE) is MIT; its [NOTICE](https://github.com/sylvinus/exav/blob/66d44c17306cc1da66a9c292e6fdc94d17baca0a/NOTICE) attributes the surrounding CAB parser to MIT rust-cab. The Quantum file was added by the project's author in [commit 6743d2b](https://github.com/sylvinus/exav/commit/6743d2bce1e4fe6c4029ca4f8eb10d4f462d7b92). The functional specification is not identified, and the claimed 107-stream comparison is described as outside the repository by the [committed test](https://github.com/sylvinus/exav/blob/66d44c17306cc1da66a9c292e6fdc94d17baca0a/crates/exav-unpack/tests/suites/cab_quantum.rs). The [site](https://www.exav.org/unpack/formats/) says a match reaching before the folder start is refused, while the pinned decoder says it yields zero-filled window bytes. | **Promising candidate, not admitted.** The source-of-rules and independent fixture records must be resolved before its code or algorithm details contribute to a replacement. This review read its provenance header, notice, history and the small conflicting match-handling portion; it did not port or derive from the code |

## 5. The Quantum description: status and the owner's decision

**Decision (1 December 2026).** The owner answered OQ-1: "I do not have any better sources, you do the research and
adjust youself. if quantum compression method cannot be done even after deeper research, drop it". A further search
on that day (`docs/validation/cab-archive/QUANTUM_SCOPE_DECISION_20261201.md`) found no grant and no admissible
replacement specification with vectors, so Quantum decoding was dropped from FileCat's scope: WP-Q1, WP-Q2 and G-QTM
are removed, the quarantined `CODECS.md` §6 design and its vectors were withdrawn, and no FileCat code derives from
S-QTM. Quantum CAB folders are listed, their files fail with CAB-E-QTM-NONE and their cabinet is read-only
(CAB-RO-18). The record below is kept as the history of the question.

S-QTM is the only found description of CAB Quantum decoding rules. It is documentation: prose, five tables of numbers, and a partial C
listing of the decoder's arithmetic (its Appendix B). It names no licence, so by default its author keeps all rights
in the text and in the listing, as Microsoft does in S-SDK.

What the plan takes from it, stated exactly:

- **From the prose and the tables** (facts about the format): the models and their sizes, the update and reorder
  rules, the selectors, the slot tables and the framing in a cabinet. `CODECS.md` §6.1, §6.2 and §6.4 state these in
  FileCat's words.
- **From the listing:** the arithmetic of the decoder, that is, how the frequency is computed from the code value and
  how the interval is narrowed and renormalized. The prose does not describe this arithmetic; it leaves it to the
  listing. `CODECS.md` §6.3 is therefore a restatement of the listing's arithmetic in pseudocode, 16-bit masks
  included. The arithmetic itself is the integer arithmetic coder of Witten, Neal and Cleary, published in 1987
  (section 7), and a decoder could be written from that paper; but the planner had the listing open when §6.3 was
  written, and this plan does not claim otherwise.

For the one other source that prints code under reserved rights, the checksum routine in S-SDK, the planning prompt's
rule is to implement from the description and not to copy the code, and the plan follows it. For Quantum's arithmetic
there is no description apart from the listing. That is the fact the owner's answer to OQ-1 rests on.

The original HTTP page reproduced the registered length and SHA-256 in this review. Appendix A presents the tables in C form and Appendix B presents the partial decoder. The planning record says the author also wrote the excluded libmspack decoder and studied the Microsoft/Cinematronics programs. The article contains no express grant. Published format facts, an implementation of a mathematical method, and permission to adapt a particular expression are distinct questions. EX10, EX12 and EX15 establish observations about selected test bytes. They cannot establish rights, full independence or exhaustive equivalence.

**Additional primary-source check (28 November 2026; not an admitted decoder source).** Cinematronics' [QUANTUM manual](https://carrero.es/wp-content/uploads/2025/07/QUANTUM.pdf) is a six-page manual for PAQ, UNPAQ and the standalone `.Q` archive. It describes that archive's header and file list, then says compressed data follows. It gives no CAB Quantum model, interval arithmetic, block framing or decoder rules. It states copyright 1993–1995, all rights reserved. Its allowance to redistribute the intact version 0.97 software is not a grant for FileCat to adapt decoder material. The current [Microsoft Cabinet SDK document](https://learn.microsoft.com/en-us/previous-versions/bb417343(v=msdn.10)) also has no Quantum decoding section. The MIT-labelled [unquantum project's own README](https://github.com/dcarrero/unquantum#technical-details) expressly names excluded libmspack and S-QTM among its implementation sources; neither its label nor its `.Q` support establishes the independent CAB lineage required here. No code from these candidates was read for this check.

**Provenance blocker (OQ-1).** Quarantine `CODECS.md` §6, its scratch decoder/encoder and derived test vectors and generators from implementation, pending one of two documented routes:

1. A grant from the relevant rightsholder(s), with identity, covered version/material (including tables, listing-derived pseudocode and test use), permission to adapt and distribute under FileCat-compatible terms and required notices. Record the grant and review any upstream rights/lineage it does not address before accepting it.
2. A replacement normative specification with per-rule admissible origins for the CAB-specific models, tables, interval precision and rounding, framing and malformed-input behavior. Document independent derivation and vectors, input and generator ownership, and output hashes from the pinned Windows decoder. Neither the quarantined listing-derived description nor excluded implementation code supplies the replacement. The general arithmetic-coding paper alone leaves the CAB details open.

(Superseded by the decision above.) Only an accepted revision of this register and the normative/test package unlocks WP-Q1. OQ-6 now selects a FileCat-owned test-only encoder for WP-Q2, but its own source clearance and independent known-output fixtures remain necessary. Owner approval of project policy cannot supply third-party permission. While unresolved, list the entries, refuse their content with CAB-E-QTM-NONE and keep the entire cabinet read-only (CAB-RO-18). OD-8 and G-QTM remain open. Removing the feature requires an explicit change of owner scope.

## 6. Black-box tools

| Tool | Version (EX1) | Used for | Lineage note for the interoperability matrix |
|---|---|---|---|
| `makecab.exe`, `cabinet.dll` (FCI) | 5.00, Windows 10.0.26320.10022 | Reference writer; fixture recipes; the LZX size baseline | Microsoft's own implementation |
| `expand.exe`, `extrac32.exe`, `cabview.dll` (FDI) | 5.00; 10.0.26100.6 | Reference readers | All three use `cabinet.dll`: **one** oracle, the reference |
| `iexpress.exe`, `wextract.exe` | 11.00.26100.6 | EX8 only | — |
| Windows Installer automation (`msi.dll`) | 5.0.26100.10021 | EX9; the recipe for the MSI fixture | — |
| `signtool.exe`, `WinVerifyTrust` (`wintrust.dll`) | Kit 10.0.26100.0; 10.0.26100.10021 | EX7; signed test cabinets; the reference verdict | — |
| bsdtar (libarchive) | 3.8.9 on Windows; 3.7.2 on Ubuntu | Independent reader of FileCat's output; the Ubuntu version qualifies the LZX benchmark matrix | Independent of FileCat (section 4) |
| 7-Zip | 24.01 | Independent reader of FileCat's output | Independent of FileCat; its source was not read |

In WP-L5, Windows' bsdtar 3.8.9 extracted 97 of 98 generated benchmark cabinets and failed on C3 alone at window 17, Normal, after frame 231. The same cabinet extracted to its frozen SHA-256 with `expand`, `extrac32`, Explorer, 7-Zip and Ubuntu's bsdtar 3.7.2. The Windows result matches the symptoms of [libarchive issue 3542](https://github.com/libarchive/libarchive/issues/3542), a 3.8.9 CAB LZX regression fixed by [pull request 3544](https://github.com/libarchive/libarchive/pull/3544); the exact cause in this cabinet was not proven. Ubuntu bsdtar 3.7.2 then extracted all 98 cabinets to the frozen hashes. The issue and fix descriptions were read for this diagnosis, but no libarchive implementation code was used or read.

## 7. Literature for the encoder's techniques

The LZX encoder's design in `CODECS.md` uses only published general techniques, cited here so that none of them is
taken to come from another LZX encoder:

| Technique | Reference |
|---|---|
| LZ77 parsing with a sliding window | J. Ziv and A. Lempel, "A Universal Algorithm for Sequential Data Compression", IEEE Transactions on Information Theory, 1977 |
| Choosing a parse by shortest path over bit costs | J. Storer and T. Szymanski, "Data Compression via Textual Substitution", Journal of the ACM, 1982; the shortest-path formulation is in D. Salomon, "Data Compression: The Complete Reference" |
| Iterating the parse against the Huffman costs of the previous iteration | J. Alakuijala and L. Vandevenne, "Data compression using Zopfli", Google technical report, 2013 |
| Length-limited prefix codes by package-merge | L. Larmore and D. Hirschberg, "A Fast Algorithm for Optimal Length-Limited Huffman Codes", Journal of the ACM, 1990 |
| Canonical prefix codes | RFC 1951, section 3.2.2 |
| Binary-tree and hash-chain match finders | Standard technique; described in general terms in the literature above. FileCat's code is written for this work |
| Arithmetic coding with underflow handling | I. Witten, R. Neal and J. Cleary, "Arithmetic Coding for Data Compression", Communications of the ACM, 1987. Quantum's coder is of this kind (section 5) |

A scratch prototype of the parsing strategy, written during planning from these techniques alone, is recorded as
EX11 in `EXPERIMENTS.md`.
