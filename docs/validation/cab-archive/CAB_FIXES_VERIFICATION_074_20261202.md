# Verification of the source-074 follow-up fixes, with dispositions

Evidence for gate conditions G-READ (e), G-WRITE (f), G-EMB (d) and G-SIG (d): the second look at the fixes of the
four follow-up reviews ([CABR](CABR_FOLLOWUP_074_20261202.md), [CABW](CABW_FOLLOWUP_074_20261202.md),
[CABE](CABE_FOLLOWUP_074_20261202.md), [CABS](CABS_FOLLOWUP_074_20261202.md)).

Verified: the follow-up fixes on branch `codex/cab-archive`, read-only, by an independent reviewer that had not seen
the implementation work (an AI agent given the follow-up records, the plan, the stage documents and the code). It
found no High or Medium finding and five Low ones, and asked six questions. Dispositions: 2 December 2026, on the
same branch; answering questions 2, 3, 4 and 6 needed observations of Windows' own check, which found four more
defects (VN-1 to VN-4), fixed below. Every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json`, except the two whose rows say why there is none (V-01, VN-4).

## Dispositions

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| V-01 | Low | Fixed | c7657d3b5 | Fail-closed reading in `CabinetTrust.SignedMessage`: no SignerInfo is decided by `CMSG_SIGNER_COUNT_PARAM`; a failure to read a signer's identity or unsigned attributes, or of a certificate lookup other than `CRYPT_E_NOT_FOUND`, throws (`Unavailable`). No input makes these calls fail deterministically; the paths are read in the code |
| V-02 | Low | Fixed | c7657d3b5 | `CabinetTrustTests.Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked` (an explicit list; CRYPT_E_FILE_ERROR, CRYPT_E_ASN1_MEMORY and the other read, memory and generic codes are refused) and `A_cabinet_without_a_signature_Windows_can_decode_is_left_to_Windows_and_one_it_cannot_read_ends_the_check` |
| V-03 | Low | Fixed | c7657d3b5 | `CabSetTests.Entries_that_cross_one_boundary_pair_in_order_with_the_next_cabinet_s`; it fails with the pairing reversed and with every outgoing entry paired with the first incoming one (both mutations tried) |
| V-04 | Low | Fixed | c7657d3b5 | (1) `CabinetTrustTests.The_guard_s_chain_build_requests_the_usage_it_is_given`; (2) the held-file case of `A_cabinet_without_a_signature_Windows_can_decode_is_left_to_Windows_and_one_it_cannot_read_ends_the_check` (0x80070020, no chain); (3) `CabTestUiTests.Test_sorts_a_selection_by_where_its_cabinets_are` on `MainViewModel.TestSelection`, which `TestArchives` now runs |
| V-05 | Low | Fixed | c7657d3b5 | `CabinetTrustTests.A_catalog_is_asked_about_only_after_the_guard_and_never_when_it_has_a_verdict` runs the real guard wherever Windows is asked |
| VN-1: signer certificates in the user's stores | Medium | Fixed | c7657d3b5 | Found by question 6: Windows looks for a signer certificate the message lacks in the user's MY, CA, ROOT and TRUST stores and chains it there, with root auto update; the guard looked in the message only, so such a chain was built unguarded (a root of Windows' list could be added). The trust sandbox's CA, My and Trust stages; `CabinetTrustTests.The_guard_verdict_is_the_offline_code_of_a_chain_that_needs_a_root_not_installed` pins the stores |
| VN-2: the guard's offline answer | Low | Fixed | c7657d3b5 | Found by question 3: where the guard kept Windows from being asked, its answer differed from Windows' for a signer certificate missing from the message, a bad signer signature, a second signer's error and a time stamp that fails. `CabinetTrustTests.The_guard_s_answer_is_Windows_answer_for_every_test_signature` (host) and the trust sandbox (`A_trust_sandbox_stage_finds_the_guard_s_answer_to_be_Windows`) |
| VN-3: time stamps | Low | Fixed | c7657d3b5 | Found by question 2: Windows checks and chains only a signer's first countersignature, or else its first token, with usages that depend on the kind; a failing time stamp's chain gives TRUST_E_TIME_STAMP. `CabinetTrustTests.The_root_guard_builds_the_chains_of_every_signer_and_of_its_time_stamp_with_root_update_off`, `A_signer_s_time_stamp_is_its_first_countersignature_or_else_its_first_token`, `A_countersignature_without_a_signing_time_is_chained_for_code_signing_and_decides_nothing` |
| VN-4: a stackalloc per directory entry | Low | Fixed | 2d27d21a3 | None: an analyzer finding (CA2014) in `CabDirectory.ReadWindowsNames`; the set tests that list directories pass |

No High or Medium finding remains.

## Answers to the questions

- **1. RF-01 and CAB-T-15.** CAB-T-15 is the intended report. The earlier cabinet lists no file that continues, so none of its files needs the next one (RF-01) and none is set-unavailable; the later cabinet's claim that the CAB folder continues has no partner, so the decode fails where no listed file claims the data. That is the error CAB-T-15 names, with its archive error; R-10 concerned files that do continue into a missing part, which are set-unavailable before any read. A boundary that no file crosses gave the same report before these commits.
- **2. Time-stamp usage.** Observed in the CAPI2 log of the Q-6 sandbox ([record](CABS_Q6_SIGNERS_20261202.md)): Windows requests 1.3.6.1.5.5.7.3.8 for the signer of a countersignature with a signing time (one build) and for an RFC 3161 token's signer (after a build without a usage); not the Microsoft OID. It requests code signing for the signer of a countersignature without a signing time or that does not verify. The guard now builds exactly these (VN-3).
- **3. Digest before a missing signer certificate.** Observed on the host and in the sandbox: Windows answers TRUST_E_NOSIGNATURE for a message without certificates, even with a changed payload; otherwise the digest comes first, then each signer's signature and time stamp, and a signer certificate found nowhere (TRUST_E_NO_SIGNER_CERT) only after them. The guard's earlier answers (TRUST_E_NO_SIGNER_CERT; TRUST_E_BAD_DIGEST for a changed payload) were wrong (VN-2). The CABS follow-up record's answers 3 and 4 are superseded by this one.
- **4. Codes of `CryptQueryObject`.** CRYPT_E_NO_MATCH for every case tried: no reserve, reserves of 4, 20 and 24 bytes that are no signature, a folder reserve, `R:ro20` references outside the file or short of its end, lengths 0, 1 and 4 MiB + 8, an area of zero or random bytes, DER that is no ContentInfo, a ContentInfo of data, a signature truncated, retagged, with a changed length byte or a changed inner byte, a text file, a program and a truncated catalog. A file held without sharing gives 0x80070020, an empty file and a folder E_FAIL, a missing file 0x80070002. So a non-signature reserve is a format refusal and Windows is asked; the explicit list of V-02 holds every code seen.
- **5. Alternate data streams.** CAB-T-14 is intended: a stream named `x.cab` is "inside another archive or file". `IsNestedCabinet` now includes the hidden-data listing (`CabTestUiTests`).
- **6. Several SignerInfos.** Yes: Windows chains every SignerInfo, and each decides. With the first signer's root installed and the second's not, Windows answered CERT_E_UNTRUSTEDROOT; a second signer whose certificate is missing gives TRUST_E_NO_SIGNER_CERT, one whose signature is bad TRUST_E_NOSIGNATURE. The guard reads all of them (since the follow-up) and now answers as Windows does (VN-1, VN-2).

## The verification as delivered

The text below is the reviewer's, unchanged except that local paths are replaced by placeholders.

---

## Verification of the source-074 follow-up fixes

- Code reviewed: read-only checkout `<local path>`, detached at `9273509df`. Every line
  number below is at `9273509df`.
- Method: reading only (`git show`, `git log`, ripgrep, file reads). Nothing was built, restored, run or tested. Whether
  a test fails without its fix is reasoned from the code. What Windows does, where reading cannot settle it, is under
  Questions.

### Scope read

**Commits (production and test hunks in full):** `aafe7dd34` (RF-01, RF-02, RF-03, W-04), `fe2d2c3c6` (registrations),
`834db6188` (EF-02, the length test, `UI_TEXT.md` maxima), `7f324de80` and `1e06c6444` (root guard), `89ce50ac5`
(`HostBudget.ChainSteps`, the memo test; its record edits checked for accuracy only).

**Code as it is now:** `Cab/CabLayout.cs`, `Cab/CabSetBlocks.cs`, `Cab/CabTester.cs`, `Cab/CabReader.cs`,
`Cab/CabSetResolver.cs`, `Cab/HostBudget.cs`, `ShellHost/CabinetTrust.cs`, `ShellHost/CabinetTrust.RootGuard.cs`,
`ArchiveProvider.Writing.cs` (all in full); `ArchiveProvider.cs` 74–100, 120–215, 370–500, 851–950;
`Core/FileSystem/OpenedSourceIdentity.cs`; `App/ViewModels/MainViewModel.Archives.cs` 425–490; `Core/Resources/Location.cs`
(`Schemes`); `Entries.cs` (`FileSystemPath`); `ResultSetProvider.GetItemRef`; `HiddenDataProvider` (its rows);
`Cab/PeCabinetLocator.cs` 15–30, 115–170, 240–290; `Cab/EmbeddedCabinetHostReader.cs` 196–250;
`Core/Archives/Cab/CabSignatureLocator.cs`; `Core/Inspect/CabInspector.cs` 15–46, 125–200;
`Cab/CompoundFileReader.cs` 1–433.

**Tests:** `CabSetTests.cs` 55–80, 200–310, 436–452; `CabConsumerTests.cs` 513–538; `CabProviderWritingTests.cs`
100–156; `CabTestUiTests.cs` 262–291; `CabTextTests.cs` 40–119; `CabLayoutMemoryTests.cs`; `CabTestCommandTests.Job.cs`
476–491; `Platform.Windows.Tests/CabinetTrustTests.RootGuard.cs` (whole); the `CabSignedFixture.cs` hunk of `1e06c6444`;
`CompoundFileReaderTests.cs` 602–625; their rows in `test-cases.json`.

**Specification:** `FORMAT.md` A.8 (rules 1–6 and the validation table); plan §3.2 (incomplete-set row), §5.2.1
(memory paragraph), §5.2.5, §5.2.8 (WP-R5 paragraph); `EMBEDDED_AND_SIGNATURES.md` §3.3 (helper steps 3–4, root guard
paragraph, lines 374–401); `UI_TEXT.md` §1 (Max rule), the CAB-N-02 reasons, CAB-S-22/31/37, CAB-H-06/10, CAB-T-10/14;
the four `*-followup-074.md` reports.

### The fixes as read

| Fix | Verdict | Evidence | Would its test fail without the fix? |
|---|---|---|---|
| RF-01 | Resolved | `CabLayout.cs` 129–151 numbers each cabinet's outgoing entries (0xFFFE, 0xFFFF) in entry order and records, for each incoming entry (0xFFFD, 0xFFFF) in entry order, the outgoing number it continues as (−1 for 0xFFFD). This is the pairing `MatchesBoundary` (197–213) validates: equal counts, then position by position name, size, offset, date, time and attributes. 119–120 keep the logical folder continued across a *matched* boundary (`heads`) and each cabinet's last folder (`tails`). 156–165 walk back from the last cabinet: the k-th outgoing entry reaches its end only if the next boundary is matched and the k-th incoming entry there ends (0xFFFD) or itself reaches its end. 176–178 refuse a continuation member of a `MissingEnd` folder only when it does not. Hostile shapes: unequal counts, reordered or renamed entries, an empty side, and 0xFFFF in a cabinet with more than one CFFOLDER all fail `MatchesBoundary`, so `heads` is null and nothing reaches. The last cabinet reaches nothing (161). A folder whose `MissingEnd` was set before a cabinet (a broken boundary continued by `fromPrevious`, 95, 109) only reaches members that `unavailable[]` already refuses (143–144). A member whose entries claim an end that its data does not hold reads to `CabSetBlocks.cs` 55 and fails with CAB-E-SET when read (with the cache: `CabReader.cs` 208–211). It never gets other bytes: the folder is decoded from its first run through the runs of matched cabinets, all added while `MissingEnd` was still false (110–116). Cost: one pass over the entries and one over the outgoing entries. The new arrays are transient: `RetainedBytes` and `CabLayoutMemoryTests` are unaffected. | Yes. `CabSetTests.cs` 259–310: without the fix `x.txt` is set-unavailable, so the `SetUnavailable` pattern, `Read(reader, 1)` and the Test counts fail. The chain part needs the step through 0xFFFF. Every boundary in it has a single continuation entry (V-03). |
| RF-02 | Resolved | `PeInspector.Extras.cs` 339–349: the constant and its summary come first, then `ReadSignature`'s summary (346–349) and the method (350). | — |
| RF-03 | Resolved | `ArchiveProvider.cs` 434–448 is now inside the capture `try` (423–449). Its catch (450–455) disposes the reader and rethrows, and the outer catch (476–481) disposes the witness. A failure in `ArchiveIndex.Build` already closes the reader (930–941). | Yes on Linux, unless a garbage collection finalizes the stream first. `CabConsumerTests.cs` 514–538: with a null identity, `RequireMatch` returns before calling the hook (`OpenedSourceIdentity.cs` 10). The hook therefore runs only at 431, inside the capture. It deletes the file, and the stat at 445–447 throws. The test forces no collection, so without the fix the descriptor would still be open when `/proc/self/fd` is scanned. |
| W-04 | Resolved | `ArchiveProvider.cs` 188–193 and 202–205: every change capability of a listed cabinet with a header-level refusal, on an available route, ends with CAB-RO-NEXT. The old TransferTarget arm is folded in with the same condition. Other reasons keep the generic suffix (plan §5.2.5). `ReadOnlyReason` has no other caller. | Yes. `CabProviderWritingTests.cs` 150–155 (CreateFile, Recycle) gets the generic suffix without the fix. |
| EF-02 | Resolved | `MainViewModel.Archives.cs` 459 and 481–483: CAB-T-14 only for a row whose parent is `arc` or `zip` (archive members and the host listing), otherwise CAB-T-10, as the WP-R5 paragraph of plan §5.2.8 says. Search results keep their real parent (`ResultSetProvider.cs` 272–275). | The predicate yes (`CabTestUiTests.cs` 268–284); its call site no (V-04). |
| E-07 / EF-01 length test | Resolved | `CabTextTests.cs` 67–115 substitutes each `{reason}` list. The lists match the code's strings (`CabSetResolver.cs` 21–25, 148, 153, 161, 234; `EmbeddedCabinetHostReader.cs` 209–246) and `UI_TEXT.md` 370–372 and 383–384. Recomputed: CAB-H-06 = 149 + 55 + 1 = 205; CAB-H-10 = 21 + 80 + 80 + 64 = 245; CAB-N-02 = 43 + 120 + 144 = 307; CAB-S-31 = 91, CAB-S-37 = 156, CAB-S-22 = 64. `{type}` is at most 80 (`PeCabinetLocator.cs` 124–128, `ShortName`) and a named `{language}` at most 64 (127, `Safe` cuts at 64). | Yes. Against the old maxima (190, 178) the new test fails, so the maxima are now pinned. |
| SF-01 | Resolved | `CabinetTrust.cs` 38–62, 82–83, 105–129 and 152–168 take the chain and trust calls as parameters. Each `WinVerifyTrust` verify call is still guarded: `VerifyFile` (64–71) is reached only through `GuardedEmbedded(…) ??` at 59, and the catalog call (166) only after `RootGuard` at 159. The close call (201–202) follows only a verify call. | Yes. `CabinetTrustTests.RootGuard.cs` 168–193 and 195–232 fail if 59's guard or line 159 is removed. |
| `CERT_CHAIN_PARA` | Resolved | `CabinetTrust.RootGuard.cs` 406–429 matches the SDK layout on x64 and ARM64 (both LLP64 with 8-byte pointers): `CERT_ENHKEY_USAGE` is 16 bytes with the array at 8; `CERT_USAGE_MATCH` is 24 bytes with the usage at 8; in `CERT_CHAIN_PARA` the usage is at 8, the count at 16, the array at 24, and `cbSize` is 32. The structs are blittable, so `sizeof` equals `Marshal.SizeOf`. With `cbSize` 32 the engine reads none of the optional fields. 153–170: the OID array is the address of the local `oid`, valid for the duration of the call, and the string is freed on every path, including the `Win32Exception` at 165. | Layout yes (36–39). That the usage reaches the engine: no (V-04). |
| `IsFormatRefusal` | Resolved, broader than documented (V-02) | 55–57 parses as `(x is A or B) && error != C`. It is used at 195–196, directly after the call, with no P/Invoke in between. | Only the predicate is tested (V-04). |
| RFC 3161 signer among token and message certificates | Resolved | 84–96 and 314–331. `CertOpenStore(11, 0, 0, 0, null)` and `CertAddStoreToCollection` match their prototypes (486, 492–494). The collection store is closed if its constructor fails (320–325). For each token it is closed after the stamper's context is freed (95), and the `continue` paths dispose both stores. | Yes. 74–79 fail on `7f324de80`, where the signer of a token without its own certificate is skipped. |
| No SignerInfo vs missing certificate; digest first | Resolved, with V-01 | 73–74, 116–124, 221–230. | Yes. Both halves of 128–153 fail on `7f324de80` (0x80096002 where null and where 0x80096010 are expected). |
| `HostBudget.ChainSteps`, memo test | Resolved | `HostBudget.cs` 28–29 (read only). In `CompoundFileReaderTests.cs` 603–625 the root's FAT entry points to itself, so `BuildChain` throws at 310 after three steps. With the memo (`CompoundFileReader.cs` 331, 340–344) the other 19 opens throw before any step. | Yes. Without the memo each open rebuilds the root chain (334) and charges steps (294, 309). |

### Findings

#### V-01 (Low): "no SignerInfo" is any failure of `CMSG_SIGNER_CERT_INFO_PARAM`, so the guard lets Windows be asked unguarded on an unexpected failure

- **Where:** `src/FileCat.ShellHost/CabinetTrust.RootGuard.cs` 74, 223–227 (`listed = info is not null`), 291–304
  (`Parameter` returns null for every `CryptMsgGetParam` failure and for a zero size).
- **What:** `1e06c6444` treats a null signer info as "the message has no SignerInfo: nothing to chain" and returns null,
  so Windows is asked (74; spec lines 388–389). But `listed` is false for any failure of either `CryptMsgGetParam` call,
  not only for "no signer" (`CRYPT_E_INVALID_INDEX`, 0x80091008). At `7f324de80` the same failure gave
  `TRUST_E_NO_SIGNER_CERT`, and Windows was not asked. This is the one guard path that went from fail-closed to
  fail-open, one commit after `7f324de80` made `SignedMessage.Open` fail closed on any failure that is not a format
  refusal (spec lines 394–396).
- **Failure scenario:** the second `CryptMsgGetParam` call for the signer's cert info fails inside crypt32 (for example
  an internal allocation failure in the 1 GiB job, after `NativeMemory.Alloc` succeeded), for the cabinet's message or a
  catalog's. `RootGuard` returns null, and `WinVerifyTrust` builds the signer's chain with root auto-update on. If that
  chain needs a root of Windows' list that the computer lacks, this is the store write the guard exists to prevent. I
  found no input that makes the call fail deterministically while a signer is present, so this needs a resource
  failure.
- **Suggested fix:** decide "no signer" from `CMSG_SIGNER_COUNT_PARAM` (5) being 0, or from `CRYPT_E_INVALID_INDEX` after
  the first call. Throw `Win32Exception` (exit 4, `Unavailable`) on any other failure, as `Open` does. The pre-existing
  `UnsignedAttributes` (254–255) has the same shape: when it fails, every time-stamp chain is skipped.

#### V-02 (Low): `IsFormatRefusal` counts read and memory failures of facility 9 as format refusals

- **Where:** `CabinetTrust.RootGuard.cs` 53–57, used at 195–196; `EMBEDDED_AND_SIGNATURES.md` 392–396.
- **What:** every HRESULT of facility 9 or 11 except `NTE_NO_MEMORY` lets Windows be asked. Facility 9 also holds
  `CRYPT_E_FILE_ERROR` (0x80092003, a file read or write error), `CRYPT_E_ASN1_MEMORY` (0x80093106),
  `SEC_E_INSUFFICIENT_MEMORY` (0x80090300), `NTE_FAIL` (0x80090020), `NTE_PROVIDER_DLL_FAIL` (0x8009001D) and
  `TRUST_E_SYSTEM_ERROR` (0x80096001). The doc comment (53–54) says "not a resource failure", and the spec says that any
  other failure to open the message, "such as a lack of memory", ends the check unfinished. For these codes the guard
  steps aside instead.
- **Failure scenario:** a transient read error, or an allocation failure in the ASN.1 decoder, while `CryptQueryObject`
  decodes the cabinet's or a catalog's message. The guard returns null and `WinVerifyTrust` is asked without it. If its
  own decode succeeds, its chain build can add a root. I found no way for a hostile cabinet to cause these codes
  reliably: it needs a failing device or memory pressure.
- **Suggested fix:** accept a list instead of a facility. The list: the "no message" codes (`CRYPT_E_NO_MATCH`,
  `TRUST_E_NOSIGNATURE`, `TRUST_E_SUBJECT_FORM_UNKNOWN`) and the decoder's content errors (`CRYPT_E_ASN1_*` other than
  `_MEMORY` and `_INTERNAL`, `CRYPT_E_BAD_ENCODE`, `CRYPT_E_UNEXPECTED_ENCODING`, `CRYPT_E_INVALID_MSG_TYPE`,
  `CRYPT_E_MSG_ERROR`). Add 0x80092003, 0x80093106 and 0x80090300 to the false cases of the test (163–165).

#### V-03 (Low): RF-01's pairing is tested with only one continuation entry per boundary

- **Where:** `tests/FileCat.Core.Tests/CabSetTests.cs` 259–310 and `SpanSet` 442–452; code `CabLayout.cs` 137–138 and
  162–164.
- **What:** every boundary in the test has exactly one outgoing and one incoming entry, so `next[k]` is read only at
  k = 0, and −1 and outgoing numbers never mix within one cabinet. FORMAT A.8 rule 5 lists every file whose data is not
  complete in a cabinet. Every file with bytes in a block split across the boundary is such a file, so for small files
  several entries per boundary is the normal shape.
- **Failure scenario (a regression the tests would miss):** part1 lists `a.txt` and `x.txt` with 0xFFFE (both in a
  block split into part2). part2, with one CFFOLDER, lists `a.txt` 0xFFFD and `x.txt` 0xFFFF. part3, which lists `x.txt`
  0xFFFD, is missing. Correct behaviour: `a.txt` reads, and `x.txt` fails with CAB-E-SET at `Open`. Now suppose a
  change pairs the k-th outgoing entry with the (n−1−k)-th incoming one, or reads `next[0]` for every k. Then `a.txt` is
  refused, and `x.txt` fails only when it is read. Every committed test still passes.
- **Suggested fix:** add this shape (with `Block.Split`, as `SplitSet` does), and assert the `SetUnavailable` pattern
  and the Test counts.

#### V-04 (Low): three fixes can be undone at their call site while every test still passes

- **Where and what:**
  1. *Requested usage* (`CabinetTrust.RootGuard.cs` 158–162). The tests check the usage the guard passes to a scripted
     `ChainCall` (`CabinetTrustTests.RootGuard.cs` 57–59, 216) and the struct offsets (36–39). Nothing checks that
     `ChainStatus` puts the usage into `CERT_CHAIN_PARA`. Dropping the `RequestedUsage` initializer passes every test.
  2. *Fail-closed open* (195–196). `Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked` (155–166) tests
     only the predicate. Restoring `return null;` at 196 passes every test.
  3. *EF-02 call site* (`MainViewModel.Archives.cs` 459).
     `Only_a_cabinet_in_an_archive_or_a_host_listing_counts_as_nested` calls `IsNestedCabinet` directly. No App test
     runs Test archive on a non-archive panel whose rows have no file-system path, so restoring the old inline
     condition passes every test.
- **Failure scenario:** a later reshaping of the helper (as `778da69d5` did) or of `TestArchives` silently brings back
  the behaviour before the fix. The guard's chains again choose a path without Windows' usage; an unexpected
  `CryptQueryObject` failure again asks Windows unguarded; a cabinet on SFTP or in the Recycle Bin again gets CAB-T-14.
- **Suggested fix:**
  1. Through `NativeChainCall`, build the chain of a test certificate whose only enhanced key usage is server
     authentication, and assert `CERT_TRUST_IS_NOT_VALID_FOR_USAGE` (0x10) for `CodeSigning`.
  2. Hold the cabinet with `FileShare.None` and assert that `RootGuard(path, …)` throws `Win32Exception` without calling
     the chain delegate. If crypt32 reports that open failure as `CRYPT_E_FILE_ERROR`, this test exposes V-02.
  3. Run Test archive on a selected `driver.cab` row of a non-archive location without file-system paths, and assert
     CAB-T-10.

#### V-05 (Low): the catalog wiring test can make Windows build unguarded catalog chains on the test machine

- **Where:** `tests/FileCat.Platform.Windows.Tests/CabinetTrustTests.RootGuard.cs` 206–215.
- **What:** the pre-check at 206 requires only that the native search *ends* with 0. `SearchCatalogs` stops at the
  first accepted catalog, so an earlier catalog of the same file may have had a guard verdict, in which case Windows was
  not asked about it. In the status-0 run the scripted chain call returns 0 for every catalog, and the trust call is
  the real `WinVerifyTrust` (213–214). Every catalog before the accepted one is therefore verified by Windows without
  the guard.
- **Failure scenario:** a test machine lacks one Microsoft root of Windows' list (for example a VM prepared like the Q-3
  sandbox), and a system file is listed by two catalogs: the first chains to the missing root, the second to an
  installed one. The pre-check gives 0. The status-0 run asks Windows about the first catalog, and Windows adds the
  missing root to that machine's AuthRoot store. That is the store change WP-S1 forbids for checks, made here by the
  test itself.
- **Suggested fix:** keep the real guard in the status-0 run and only record the order:
  `(c, s, f, u) => { calls.Add("chain " + u); return CabinetTrust.NativeChainCall(c, s, f, u); }`. The assertions
  stay as they are, and Windows is asked only where the guard passes.

### Questions

1. **RF-01 and CAB-T-15.** Take a physically complete set where a boundary continues a CAB folder only because the later
   cabinet has 0xFFFD or 0xFFFF entries, while the earlier cabinet lists none going out (`CabLayout.cs` 82–85). That
   folder gets `MissingEnd`. With RF-01, the files of earlier cabinets that end before the boundary now pass. If the
   later cabinet has no ordinary entry in its first CAB folder, no member of the folder is set-unavailable. The CAB-E-SET
   that the decode meets at the end of the runs found (`CabSetBlocks.cs` 55) then belongs to no member, and Test adds
   CAB-T-15 ("data that belongs to no file") with an archive error (`CabTester.cs` 122–128). Before `aafe7dd34` the
   continued files failed with CAB-E-SET instead. The same line already appeared, before these commits, for such a
   boundary with no file crossing it. Is CAB-T-15 the intended report for an unconfirmed continuation, given R-10's
   aim ("not data that belongs to no file")?
2. **Time-stamp usage.** The guard requests 1.3.6.1.5.5.7.3.8 for every time-stamp signer (`CabinetTrust.RootGuard.cs`
   38, 93, 103). Windows also defines its own time-stamping usage, 1.3.6.1.4.1.311.10.3.2. Is there an observation,
   such as the sandbox's CAPI2 log, of the usage `WinVerifyTrust` actually requests for a PKCS #9 countersigner and for
   an RFC 3161 token's signer?
3. **Digest before a missing signer certificate.** `GuardedEmbedded` puts `TRUST_E_BAD_DIGEST` ahead of
   `TRUST_E_NO_SIGNER_CERT` (122). The commit says Windows ranks the digest first, but no record cites an observation.
   Only the refusal text depends on it.
4. **Win32 codes from `CryptQueryObject`.** The helper is asked about every local cabinet, also one without a signature
   area, for the catalog check (`CabInspector.cs` 24–29, 132, 169–171). Suppose the cabinet's subject interface
   package refuses a header reserve that is not a signature with a Win32 code (for example `ERROR_INVALID_DATA`) rather
   than `CRYPT_E_NO_MATCH`. Then `Open` now throws (196), and the whole check, catalogs included, ends `Unavailable`
   (CAB-S-37, "helper … not available"). The tests cover unsigned cabinets without a reserve
   (`CabinetTrustTests.RootGuard.cs` 82, 119). Has a cabinet with a non-signature reserve been observed?
5. **EF-02 and alternate data streams.** A stream named `x.cab`, listed by the `hidden` scheme (rows of kind File whose
   container is the file), got CAB-T-14 before `834db6188` and gets CAB-T-10 now. CAB-T-14 reads "inside another
   archive or file". Which notice is intended?
6. **Several SignerInfos.** The guard reads only signer index 0 (`CabinetTrust.RootGuard.cs` 295–297). Can
   `WinVerifyTrust`, with `pSignatureSettings` null (`CabinetTrust.cs` 212–218, 231), chain a second SignerInfo of the
   same message? If it can, that chain is unguarded.

### Counts

High 0, Medium 0, Low 5 (V-01 to V-05). Every fix in scope is resolved as read.
