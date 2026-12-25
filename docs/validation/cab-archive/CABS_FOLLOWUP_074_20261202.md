# CABS: follow-up review of the fixes for signature reading and the Windows check (extra), with dispositions

Evidence `CABS-review` (follow-up) for gate condition G-SIG (d); the first review is [recorded here](CABS_REVIEW_074_20261201.md).

Follow-up reviewed: the fixes on branch `codex/cab-archive` at `2540abbea` (2 December 2026), read-only, by an
independent reviewer that had not seen the implementation work or its fixes (an AI agent given the first review, its
disposition record, the plan, the stage documents and the code). The follow-up was limited to the first review's
findings and questions and to the code their fixes changed. Dispositions: 2 December 2026, on the same branch; every
commit named is on it, and every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json` that fails without the change.

## Verdicts on the first review

S-01 to S-06 and Q-1 to Q-3 resolved; Q-4 answered as deferred, its documents now applied (1a8ea136d) except the ADR-07 clause, which takes G-SIG's date. The root guard of Q-3 (c1f0cad21) was read in detail: layouts, ownership, coverage and precedence were found sound, with one new Low finding.

## Dispositions of the new findings

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| SF-01 | Low | Fixed | 7f324de80 | `CabinetTrustTests.The_check_asks_Windows_about_the_file_only_after_the_guard_and_never_when_it_has_a_verdict`, `CabinetTrustTests.A_catalog_is_asked_about_only_after_the_guard_and_never_when_it_has_a_verdict` |
| Layout of `CERT_CHAIN_PARA` | Low (latent; found while answering question 1) | Fixed | 7f324de80 | The layout assertions of `CabinetTrustTests.The_guard_verdict_is_the_offline_code_of_a_chain_that_needs_a_root_not_installed`; with a requested usage the flattened structure crashed the test process |

No High or Medium finding remains.

## Answers to the questions

- **1. Chain parameters.** The guard's chains now request the usage Windows' Authenticode policy requests: code signing for a signer, time stamping for a time-stamp signer (7f324de80). A token's signer is looked up and chained among the token's certificates and the message's (1e06c6444). Time: Windows builds a time-stamped signer's chain with `CERT_CHAIN_TIMESTAMP_TIME` (its chain flags 0x80000205 in the sandbox's CAPI2 log), which checks every certificate above the end certificate at the current time, as the guard does; so the paths agree.
- **2. Nested signatures.** In the sandbox's CAPI2 log the helper built chains for a cabinet's primary signer and its time-stamp signer only, none for its nested signature: Windows' call verifies the primary signature, so nested ones need no guard (`EMBEDDED_AND_SIGNATURES.md` §3.3).
- **3. `TRUST_E_NO_SIGNER_CERT`.** A message with no SignerInfo has nothing to chain and is left to Windows; a signer whose certificate the message lacks gives `TRUST_E_NO_SIGNER_CERT` after the digest check, so a bad digest still comes first (1e06c6444; `CabinetTrustTests.A_message_without_a_signer_is_left_to_Windows_and_a_missing_signer_certificate_keeps_the_digest_first`).
- **4. Time-stamp verdicts.** Every time stamp is guarded. A time-stamp signer's chain that needs a root not installed gives that chain's code, conservatively, although Windows might accept the signature without the time stamp; this cannot be known without letting Windows build the chain (spec, 7f324de80).
- **5. Fail-open.** Closed (7f324de80): only a refusal of the content's format (an HRESULT of the cryptography or trust facility) lets Windows be asked; any other failure to open the signed message ends the check unfinished (`CabinetTrustTests.Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked`).
- **6. Wording.** CAB-S-06 describes this computer's store: a root that Windows' list names but the computer has not installed is not trusted here until Windows installs it, which FileCat's check does not let it do; a chain that ends below such a root is CAB-S-07. The wording stays.

## The follow-up review as delivered

The text below is the reviewer's, unchanged except that local paths are replaced by placeholders.

---

## CABS follow-up review (source 074): signature reading and the Windows trust check

Reviewer: independent; did not write the code or its fixes. Checkout `<local path>`, detached
HEAD `2540abbea1c518feb7d5c11f33fa14adbbca586c`. Read-only: nothing was built, restored, run or modified; only file
reads and `git show/diff/log`. Every line number below is at `2540abbea`. Statements about what Windows does that I
could not settle by reading code or the recorded evidence are under Questions.

### Scope read

- First review `CABS-review-074.md`; disposition record `docs/validation/cab-archive/CABS_REVIEW_074_20261201.md` and the
  Q-3 evidence `docs/validation/cab-archive/CABS_Q3_AUTHROOT_20261202.md` (treated as claims).
- Fix commits and their production diffs: `56ad651b8` (S-01), `357fc3b09` (S-02), `cfdfa377c` (S-03), `cfcb743a2` (S-04,
  S-06), `778da69d5` (S-05: the catalog search split into `SearchCatalogs` / `CatalogVerifications` / `VerifyCatalog`),
  `878fb4caa` (`CabInspector.Situation`), `8e918581e` (Q-1), `85b20f908` (Q-2), `c9ed3d22b` / merge `ff6c7098d` (package S;
  the network-link `NotLocal` fix), `c1f0cad21` (Q-3 root guard), `84e30b070` (Q-3 record).
- Production code as it is now: `src/FileCat.ShellHost/CabinetTrust.cs` and `CabinetTrust.RootGuard.cs` (both in full),
  `src/FileCat.Platform.Windows/Shell/CabinetTrustVerifier.cs` and `GuardedProcessExit.cs` (in full), `NtFile.Error`,
  `SourceChangeToken.FromHandle`/`Holds`, `CabInspector.cs` (`Inspect`, `Situation`, `Signature`, `TrustStatus`).
- Spec: `EMBEDDED_AND_SIGNATURES.md` §3.3 (helper steps 1 to 5, the root guard paragraph, lease steps 1 to 4); `TESTS.md`
  §2.14 and its WP-S1 rows; `UI_TEXT.md` CAB-S rows used by `TrustStatus`.
- Tests: `CabinetTrustTests.cs` and `CabinetTrustTests.RootGuard.cs`, `CabinetTrustVerifierTests.cs` and `.Release.cs`,
  `CabInspectorTrustTests.cs` (the S-04 and S-05 cases), `CabSignatureTargets.cs:44`, and their rows in `test-cases.json`.

### Findings and questions of the first review

| ID | Verdict | Evidence at `2540abbea`; regression test |
|---|---|---|
| S-01 | Resolved | `CabinetTrust.cs:114-115`: a null result of `CryptCATAdminEnumCatalogFromHash` ends the search only when the last error is 1168 (`CatalogSearchEnded`, `:203-204`); any other code throws `Win32Exception`, which `Serve` turns into exit 4 without a success frame (`:30-35`), so the parent reports `Unavailable` (`CabinetTrustVerifier.cs:211-216`). The last error is read straight after the `SetLastError` stub (`:274-275`) with no call in between. The iterator's `finally` releases the held catalog context and the admin context on every exit (`:119-123`), including the early stop of `SearchCatalogs` (`:94`). Test `CabinetTrustTests.cs:179-186` pins `CatalogSearchEnded` only; it **would not fail** if the call site at `:115` went back to `if (current == 0) yield break;`. No test drives the native enumeration into an error. |
| S-02 | Resolved | `CabinetTrustVerifier.cs:141-147` maps an `IOException` with HResult 0x80070020 (`NtFile.cs:125-133` gives it for STATUS_SHARING_VIOLATION) from any guard or leaf open to `FileChanged`. Test `CabinetTrustVerifierTests.cs:294-311` holds the cabinet's folder with DELETE access: `FileChanged`, and a lease once it is released; **would fail** (`Unavailable`) without the fix. |
| S-03 | Resolved | `GuardedProcessExit.cs:15-28`: `disposed` is checked and the process handle is used (`HasExited`, `ExitCode`) inside one locked region; `Dispose` (`:30-38`) sets `disposed` under the lock before it closes the process, so no poll can reach a closed or reused handle. `NativeTrustHelper` routes `WaitForExit` and `Dispose` through it (`CabinetTrustVerifier.cs:318-332`); after disposal the abandoned conversation's wait returns false at once and its pipe reads fail. Test `CabinetTrustVerifierTests.cs:233-252` pins `GuardedProcessExit` with stand-in delegates (**would fail** without it); the `NativeTrustHelper` wiring is not pinned (a helper that polled the process directly again would pass). |
| S-04 | Resolved | `CabInspector.cs:30`: `Checked` without a lease becomes `Unavailable`. Test `CabInspectorTrustTests.cs:118`: **would fail** (CAB-S-01) without it. |
| S-05 | Resolved | Present now: `Nested_embedded_and_network_cabinets_ask_nothing` (`CabInspectorTrustTests.cs:273`), `Listing_copying_and_testing_never_ask_the_verifier` (`:315`), `A_cabinet_the_helper_finds_on_no_local_volume_gives_the_state_of_one_that_is_not_local` (`:343`); the catalog seam `SearchCatalogs` (`CabinetTrust.cs:88-98`) with `The_catalog_search_takes_the_first_accepted_catalog_and_the_state_pair_follows` (`CabinetTrustTests.cs:233`) and `The_catalog_member_names_the_file_its_hash_and_the_catalog` (`:286`); the close call in the flags test (`:189-230`); ready-frame, second-frame, release, low-integrity-or-nothing, replaced-path, network-link and unguardable-ancestor cases (`CabinetTrustVerifierTests.cs:154`, `:179`, `:409`, `:507`, `:567`, `:616`, `:658`; `.Release.cs:16`); the fuzz mapping is `% 6` (`CabSignatureTargets.cs:44`). Residual, recorded in `TESTS.md:766-768`: the no-change-evidence branch (`CabinetTrustVerifier.cs:58-64`) is reached by no test (FAT32 ends at the FileIdInfo branch, `:51-57`). The restructuring of `778da69d5` keeps the old semantics: SHA-1 is asked only when SHA-256 did not accept, the hash array is pinned for each native call that reads it (`:142-145`, `:154-161`), and contexts are released as before. |
| S-06 | Resolved | `CabinetTrustVerifier.cs:34-35` computes the limit from `BaseTimeout`, `BytesPerExtraSecond` and `MaxTimeout`. Test `CabinetTrustVerifierTests.cs:23-30` pins the values (it cannot tell constants from literals; inherent to this finding). |
| Q-1 | Resolved | `CabinetTrustVerifier.cs:106-113`, `:122`: folder guards share reading and writing, never deletion; the leaf shares reading only. Renaming or removing a folder of the path needs DELETE (denied), the leaf denies write and delete sharing, and the non-empty folders of the path cannot become reparse points, so the path stays bound. Test `CabinetTrustVerifierTests.cs:255-291`: rename, replace, move and create in the folder succeed while renaming the cabinet or the folder fails; **would fail** with read-only sharing. |
| Q-2 | Resolved | `CabinetTrustVerifier.cs:51-57` (FileIdInfo errors 1, 50, 87 give `NotLocal`), `:58-64` (no change evidence gives `NotLocal`), `:98` (drive types 2, 3, 5, 6); CAB-S-33 now names NTFS and ReFS (`CabInspector.cs:197`). Test `FatDriveRecordTests.A_signed_cabinet_on_FAT32_is_not_checked_and_says_why` (CI's FAT32 disk, environment-gated). No test for CD-ROM or RAM-disk volumes (UDF also lacks a 128-bit ID and ends at `:51-57`). |
| Q-3 | Resolved, with a test gap (SF-01) | The answer is consistent with the evidence record (runs 1 to 3 before, run 4 after the fix). The change: `CabinetTrust.cs:55` (embedded result), `:153` (each catalog, before its `WinVerifyTrust` call) and `CabinetTrust.RootGuard.cs`, reviewed in detail below; it matches `EMBEDDED_AND_SIGNATURES.md` §3.3. The four tests (`CabinetTrustTests.RootGuard.cs:17-108`) pin `GuardVerdict`, the chains `RootGuard` builds (signer first, PKCS #9 and RFC 3161 signers, flags 0x104, first verdict wins), a Windows catalog, and `GuardedEmbedded`'s bad-digest precedence with native chains; they **would fail** if those functions regressed, but **none fails** if the guard is removed from either call site (SF-01). |
| Q-4 | Answered; items still open | Deferred to the route preparation by the answer. At `2540abbea` there is no `--verify-trust` paragraph in `docs/adr/ADR-06-worker-isolation-shell-host.md`, no Windows-check sentence in `docs/CAPABILITIES.md` and no CAB-REL-01s in `docs/release/1.1.0/RELEASE_NOTES_1.1.0.md` (searched); `TESTS.md:785` keeps them on WP-S1. |

### The root guard (`c1f0cad21`), as read

- **Layouts and signatures (x64; identical on ARM64).** Checked against the SDK definitions: `CERT_CHAIN_PARA` 24 bytes
  (`RequestedUsage.Usage.rgpszUsageIdentifier` at 16), `CERT_CHAIN_CONTEXT.TrustStatus.dwErrorStatus` at 4,
  `CERT_CONTEXT.pCertInfo` at 24, `CERT_INFO` 208 bytes (SerialNumber at 8, Issuer at 48; `long` for FILETIME keeps the
  offsets 64 and 72), the head of `CMSG_SIGNER_INFO` (Issuer at 8, SerialNumber at 24), `CRYPT_ATTRIBUTES` and
  `CRYPT_ATTRIBUTE` (24-byte stride), `SIP_INDIRECT_DATA` (DigestAlgorithm at 24), `SIP_SUBJECTINFO` 128 bytes
  (DigestAlgorithm at 56, union at 112). Constants: `CERT_QUERY_OBJECT_FILE` 1, content flags 0x500, format 2;
  `CMSG_CONTENT_PARAM` 2, `CMSG_SIGNER_CERT_INFO_PARAM` 7, `CMSG_SIGNER_UNAUTH_ATTR_PARAM` 10,
  `CMSG_CTRL_VERIFY_SIGNATURE` 1; `CERT_STORE_PROV_MSG` 1; `PKCS7_SIGNER_INFO` 500; `SPC_INDIRECT_DATA_CONTENT_STRUCT` 2003;
  `CRYPT_DECODE_ALLOC_FLAG` 0x8000 (freed with `LocalFree`); chain flags 0x104; status bits 0x20, 0x10000, 0x04000000;
  codes 0x800B0109, 0x800B010A, 0x800B0111, 0x80096010, 0x80096002; OIDs 1.3.6.1.4.1.311.3.3.1 and 1.2.840.113549.1.9.6.
  Every import (`RootGuard.cs:388-444`) matches its prototype (pointer-sized handles as `nint`, BOOL as 4 bytes).
- **Ownership and lifetimes.** Each message and store from `CryptQueryObject` or `CryptMsgOpenToDecode` + `CertOpenStore`
  is closed once in `SignedMessage.Dispose` (`:271-275`); each certificate context is freed in a `finally` (`:68`, `:81`,
  `:91`, `:251`); the chain context at `:144`; `CryptMsgGetParam` blocks with `NativeMemory.Free` (`:194`, `:232`, `:242`,
  `:264`); decoded blocks with `LocalFree` (`:134`, `:212`). The `CERT_INFO` built in `CounterSigner` and the
  `SIP_SUBJECTINFO.DigestAlgorithm` point into blocks that stay allocated through the call that reads them; the
  per-token `using var` (`:73`) disposes each token. A `Win32Exception` from `ChainStatus` unwinds through all of them.
- **Which chains are guarded.** For the cabinet and for every enumerated catalog: the primary signer (in the message's
  store), each PKCS #9 countersigner (message store), each RFC 3161 token's signer (the token's store), all with 0x104;
  the first chain that is partial or ends in an untrusted root decides (`:60-95`). Not guarded, or not built as Windows
  builds them: Questions 1 and 2.
- **Precedence.** As §3.3 states: explicit distrust, then chaining, then untrusted root (`:42-46`); for the embedded
  signature a signer signature that does not verify or a content digest that does not match gives
  `TRUST_E_BAD_DIGEST` first (`:106-107`), which the evidence's run 3 supports (a changed byte gave 0x80096010 from
  Windows). The guard never returns 0: it can only replace a Windows answer by a refusal, and only when a chain needs a
  root that is not installed, apart from the case of Question 3.
- **Hostile input.** Every native failure is checked (null, 0, `continue`, or `Win32Exception`); the only managed
  exceptions I found possible are `ArgumentOutOfRangeException` from a size above `int.MaxValue` (`:229`, `:241`), caught
  by `Serve`'s `ArgumentException` filter (`CabinetTrust.cs:30-31`): exit 4, `Unavailable`. Memory is capped by the job
  (1 GiB) and time by the parent's deadline. A signature with many time-stamp values makes the guard build one chain per
  value before Windows is asked (`:69-93`); the deadline bounds that (worst case `TimedOut` for that cabinet). A hostile
  cabinet can steer its own result among refusals (for example a bogus time stamp under a missing root gives CAB-S-07 or
  CAB-S-06 for an otherwise good signature) but cannot obtain an acceptance from the guard.

### New findings in changed code

#### SF-01 (Low): no automated test fails if the root guard is unwired

- Where: `src/FileCat.ShellHost/CabinetTrust.cs:55` and `:153`; tests `CabinetTrustTests.RootGuard.cs:17-108` and
  `CabinetTrustTests.cs:99-118`.
- What: the four root-guard tests call `GuardVerdict`, `RootGuard` and `GuardedEmbedded` directly. The helper-level
  cases give the same codes with or without the guard, because the test signature's root is in no trusted root list:
  Windows adds nothing and itself returns 0x800B0109 and 0x80096010. `Check` uses `NativeChainCall` and
  `NativeTrustCall` directly, so no test can observe that the guard ran before `WinVerifyTrust`. The only evidence of the
  wiring is the single sandbox run (run 4 of `CABS_Q3_AUTHROOT_20261202.md`).
- Failure scenario: a later edit drops `GuardedEmbedded(...) ??` at `:55` or the `RootGuard` line at `:153` (for example
  while reshaping the catalog iterator again, as `778da69d5` did); every test still passes, and a check again lets
  Windows add a root to the computer's AuthRoot store, WP-S1's stop condition, on any computer that has not installed
  the root of a cabinet's chain yet (Windows installs most roots of its list on demand).
- Suggested fix: give `Check` its chain and trust calls as parameters (native by default) and add a test with scripted
  calls: a signer chain status of 0x10000 must give 0x800B010A with no `WinVerifyTrust` call for the file, and each
  catalog's guard must run before that catalog's call. A cheaper alternative is a test that counts the chain calls
  `Check` makes on a signed fixture.

### Questions

1. **Chain parameters.** The guard builds at the current time (`pTime` null, `RootGuard.cs:141`), with no requested
   usage (`:139`), and with only the message's or the token's own store as additional store (`:66`, `:79`, `:89`).
   WinVerifyTrust builds the signer's chain at a valid time stamp's time, with its own requested usage and with all of
   the provider's stores. Where cross-certificates or renewed CAs offer more than one path, can Windows' chain end at a
   root that is not installed while the guard's ends at an installed one (a store write the guard does not prevent), or
   the reverse, for example a time-stamp token whose intermediate is only among the outer message's certificates (the
   guard reports CAB-S-07 where Windows accepts)? An observation with such a signature, or guard chains built with
   Windows' time and usage, would settle it.
2. **Nested signatures** (1.3.6.1.4.1.311.2.4.1) among the signer's unsigned attributes are skipped (`:69-93`). Does
   `WinVerifyTrust` with `pSignatureSettings` null (`CabinetTrust.cs:225`, never set) never build their chains? If it
   does, they need the guard.
3. **`TRUST_E_NO_SIGNER_CERT`** (`:63`) is returned without the digest check (`:106`), and also when the message has no
   SignerInfo at all (`CryptMsgGetParam` at `:191` fails), a case with no chain to guard. Does Windows report
   `TRUST_E_BAD_DIGEST`, or `TRUST_E_NOSIGNATURE`, first in those cases, and does it look for a missing signer
   certificate in the system stores? Only the choice of refusal text (CAB-S-05 or CAB-S-09 with another code) is at
   stake.
4. **Time-stamp verdicts.** When only a time-stamp signer's chain needs a missing root (`:71-92`), what does Windows
   report offline: that chain's code, `TRUST_E_TIME_STAMP`, or acceptance at the current time while the signer
   certificate is valid? And does it process every time-stamp value or only the first? Run 4 observed the signer's chain
   only.
5. **Fail-open.** `SignedMessage.Open` returns null for any `CryptQueryObject` failure without reading the last error
   (`:162-164`), and the guard then lets Windows be asked (`:57`, `:105`). Is there a failure other than "no signed
   message" (`CRYPT_E_NO_MATCH`) in which `WinVerifyTrust` still builds a chain? Aborting on anything but "no match"
   would make the guard fail closed, as S-01's fix does for the catalog search.
6. **Wording.** On a computer that has not installed a root of Windows' list yet, a valid cabinet now shows CAB-S-07, or
   CAB-S-06 ("ends in an untrusted root", `CabInspector.cs:229`) when its signature carries the root, while Windows'
   own tools accept it after installing the root. Is CAB-S-06's wording intended for a root that Windows' list names?

### Areas not covered

- Nothing was built or run; no Windows behavior was observed. `CabDirectory`'s volume fallbacks (CABR-Q2) and the
  Shell picture helper's own use of `RestrictedProcess` were not reviewed.

### Counts

Findings of the first review not resolved: 0. New findings: High 0, Medium 0, Low 1 (SF-01).
