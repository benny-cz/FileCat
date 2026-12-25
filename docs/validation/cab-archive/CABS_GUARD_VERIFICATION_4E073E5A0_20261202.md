# Verification of the guard review's dispositions (4e073e5a0), with dispositions (2 December 2026)

Evidence for gate condition G-SIG (d): the independent verification of the second rework of the root guard and of the
two reading fixes, as the [guard review record](CABS_GUARD_REVIEW_C7657D3B5_20261202.md) disposed them in `4e073e5a0`,
what its findings led to, and the observations of Windows' own check that answered them.

Verified: commit `4e073e5a0` on branch `codex/cab-archive`, read-only, by an independent verifier that had not written
the code or the records (an AI agent given the commit, the records and the evidence archives the guard review record
names). It found no High, three Medium and ten Low findings, asked eight questions, and gave a verdict on each
disposition of the guard review; its report is below, unchanged. Dispositions: 2 December 2026, on the same branch, in
commits `8480f36b9`, `2887d15ce` and `319d2af48`. Answering needed new observations of Windows' own check: the host parity test over
five new signatures, a host pass of the trust sandbox's stage test over every signature, three program-experiment runs
in the trust sandbox (A, B and C) with stages of the guard alone, a survey of the guard alone over signed files of a
development host, the trust sandbox lane (runs 12 and 13) and the FAT sandbox (run 5). Every code change
has a regression test registered in `eng/validation/cab-archive/test-cases.json`.

## Dispositions

| Finding | Severity | Disposition | Commit | Regression test or evidence |
|---|---|---|---|---|
| V2-01: only the observed source of other paths is closed | Medium | Measured; the text says what the guard sees | 8480f36b9 (lane), 2887d15ce (§3.3) | The program experiment now runs the guard alone first, in every configuration, each stage followed by a store snapshot (`g01` to `g03`), and can put certificates into the user's and the computer's CA stores (`-ProgramCAs`, stage `p00`). Run A (the program of the guard review's question 2, with DigiCert Assured ID Root CA installed, then none): the guard alone changed no store; Windows, asked regardless, added DigiCert Trusted Root G4 and then Assured ID, as before. Run B (a program whose bags hold neither G4 certificate, Assured ID installed, G4's cross-certificate by Assured ID in both CA stores): the guard let Windows be asked, and Windows added nothing. Run C (as B, with the self-signed G4 of Windows' list in the CA store too): the same. So the observed adds come from certificates in the message's and tokens' bags, which the guard chains; a root that the engine would meet only through certificates outside the bags is not detected, and none was seen to be added. §3.3 says so, and that the guard's own builds, with every flag it adds to 0x104, add nothing. |
| V2-02: GN-5's listing reuse undone by other listings | Medium | Fixed | 8480f36b9 | A new listing no longer releases a listing that a read operation still uses for the same file (path, length, last-write time, session). `Without_a_file_identity_a_copy_job_keeps_its_listing_between_its_folder_listings`: 12 files in 12 folders over one 8 MiB stored CAB folder, without identities: the copy job extracts them all, and one operation's reads, with a folder listing and another operation's read between each, build one listing; without the fix the job fails with CAB-E-REPLAY. The no-operation path of the GN-5 test now reads through the provider's own `OpenContent` (`CabProviderFixture.ReadWithoutOperation`). |
| V2-03: the lane's checker passes with chains unchecked | Medium | Fixed | 8480f36b9 | The bootstrap waits, up to 120 s per stage, until the test process's CAPI2 chain and `WinVerifyTrust` start and end events pair up and cover the stage's rows, records the counts, and marks a stage saved incomplete; `wevtutil` failures fail the run. The checker fails a missing or eventless log, unpaired events, a stage saved incomplete, a row without its `WinVerifyTrust` event in its window, an asked row whose guard built chains (other than bag chains) with no chain of Windows' in the log, and a skip outside the three expected stages. Run against runs 9, 10 and 11, it reports the events those runs lost (17, 23 and 12 failures, all of them lost last chain or `WinVerifyTrust` events of a stage, and nothing else); runs 12 and 13 pass it. The FAT lane passes only when the tests on both volumes do. |
| V2-04: two candidates that differ after an answer | Low | Fixed | 8480f36b9 | A pair that differs leaves an earlier answer standing only where both candidates pass or fail by the root bits alone. Cases in `The_chain_walk_answers_only_what_Windows_is_known_to_answer`. |
| V2-05: verification failures taken as answers | Low | Fixed | 8480f36b9 | A signature or countersignature does not verify only for `STATUS_INVALID_SIGNATURE` (which the fixtures' changed RSA signatures give; the first host run of the change found it), `NTE_BAD_SIGNATURE`, `CRYPT_E_HASH_VALUE`, `CRYPT_E_AUTH_ATTR_MISSING` or a format refusal; any other failure ends the check. `CertEnumCertificatesInStore` keeps its last error, and an enumeration must end with `CRYPT_E_NOT_FOUND` or `ERROR_NO_MORE_FILES`. `Only_a_bad_signature_counts_as_a_signature_that_does_not_verify`. |
| V2-06: a token or nested value of another CMS type | Low | Fixed | 8480f36b9 | A decoded value whose `CMSG_TYPE_PARAM` is not signed data is refused as content. Nested values are decoded only when the nested walk runs, and one that cannot be decoded counts as walked: the host parity, with the new signatures `nested-data` and `tok-data` (a ContentInfo of data as the value), showed Windows answering `CRYPT_E_INVALID_MSG_TYPE` for the nested one in place of the primary answer, after an untrusted root and after a bad digest, so leaving it out would have given a wrong offline answer. The guard declines there; `tok-data` agrees with Windows. |
| V2-07: the distrust answer dead | Low | Fixed | 8480f36b9 | A distrusted chain (the distrust, the root bits and the `CERT_TRUST_IS_REVOKED` Windows sets with them, 0x04000024 in run 11's stage s20) gives `TRUST_E_EXPLICIT_DISTRUST` (CAB-S-08c) as the first deciding chain, the first signer's: so Windows answered for all 18 such cabinets of s20, also with a later signer's root missing. Distrust after a signer whose root is missing (Windows: `CERT_E_REVOKED`), after a passing signer, or in a time stamp's chain leaves the answer unknown. The declines that remain have a root missing besides, so CAB-S-31's "might add a root" stays true for them. Cases in the chain walk test; §3.3 corrected. |
| V2-08: bag and lower-quality rules unmeasured | Low | Measured; capped | 8480f36b9 | At most 64 bag certificates are chained; one more declines (`A_signature_carrying_more_certificates_than_the_guard_chains_declines`). Survey (`The_guard_alone_surveys_its_answers_over_signed_files`, the guard alone, nothing added, Windows never asked) over 2,538 files of a Windows 11 development host (cabinets and catalogs of Windows, programs, libraries and installers of Program Files and of the package cache, drivers): the guard chained the signatures of 1,992; it let Windows be asked for 1,985 and declined 7 (0.35%), no cabinet among them (644 signed cabinets). Six declines are drivers whose bags carry the kernel-mode cross-certificates issued by Microsoft Code Verification Root, the seventh a program whose bag carries Sectigo's code signing root cross-signed by AAA Certificate Services: partial chains there, which the engine may complete from Windows' list, so the declines stay. Bags held 2 to 14 certificates; the guard took 35 ms at the median and 122 ms at the 99th percentile. |
| V2-09: GN-6's skip also skips the identity | Low | Fixed | 8480f36b9 | A volume's change token and its file identity are compared with its path independently. `A_volume_with_an_identity_and_no_change_token_is_compared_by_its_identity_before_its_rows_are_published`; on a FAT volume, `A_7z_and_a_single_and_multipart_RAR_read_from_a_FAT_volume_through_the_provider` (FAT run 5). |
| V2-10: `VerifyHeld` unpinned and blind to a same-length rewrite | Low | Fixed; limit stated | 8480f36b9 | `VerifyHeld` also compares the archive file's first and last 4 KiB (a cabinet's header and tables, a 7z's end header). `Within_an_operation_a_cabinet_rewritten_in_place_with_its_length_and_time_gets_a_new_listing`: a rewrite in place with the same length and the time restored gets a new listing and the new bytes; a same-length, same-time file put at the path in place of the held one, renamed away, leaves the operation reading the held file. Not seen: a rewrite that keeps both ends and the time, or one of another volume of a set that keeps its length and time; where data blocks carry checksums, changed data in a block not yet decoded fails its checksum. |
| V2-11: question 6 answered with fixtures that cannot show it | Low | Observed; the guard's order holds | 8480f36b9, 319d2af48 | New signatures put the time-stamped signer first (`SecondSignerFiller` pads the other SignerInfo so that it sorts after it): `stamped-first-cs-valid`, `stamped-first-tok-valid`. `8480f36b9` declined, until Windows' order was known, where a signer's chain failed after a time stamp's. Run 12 showed it: where the first signer's time stamp and the second signer's chain both needed a missing root (stages s01, s04, s05, s10 and s13, each signature), Windows answered `TRUST_E_TIME_STAMP`, the first failure in the guard's order; with the first signer's root missing (s00, s07 to s09) `CERT_E_UNTRUSTEDROOT`, and with it distrusted (s20) `TRUST_E_EXPLICIT_DISTRUST`. `319d2af48` removes the interim decline; run 13 answers those cabinets as Windows did (`A_time_stamp_chain_that_fails_before_a_later_signer_s_failing_chain_gives_the_time_stamp_s_answer`, chain walk cases). |
| V2-12: one Windows build | Low | Fixed | 8480f36b9 | A token on a later SignerInfo is also checked against its own SignerInfo's signature; where the two checks come out otherwise, the token is unsettled and the guard declines, whichever Windows build checks it (`A_token_on_a_later_SignerInfo_whose_check_depends_on_the_signature_taken_declines`). Every lane output carries the Windows build (`os.txt`): the trust and FAT sandboxes ran build 26100.10022 (24H2); the host parity and the host stage pass ran on the development host, build 26320.10022, and agreed with the guard there too (GN-2's `NTE_BAD_HASH` among them). No older Windows 11 build and no ARM64 machine was available for the sandbox procedure. |
| V2-13: the record and comments say more than the evidence | Low | Fixed | 8480f36b9, 2887d15ce | The corrections below. Answers before the chains now pass on only what Windows was seen to answer: a token failure Windows reported (`STATUS_INVALID_SIGNATURE`, `NTE_BAD_HASH`, `CRYPT_E_NOT_FOUND`, `CRYPT_E_INVALID_INDEX`, format refusals), `TRUST_E_BAD_DIGEST` only where the subject interface package gave that code (the host stage pass confirms it does for the fixtures), and `TRUST_E_COUNTER_SIGNER` for a countersignature that does not verify or whose content is refused (the host parity's new `cs-data` showed Windows answering it); otherwise the guard declines (`Only_answers_Windows_was_seen_to_give_before_the_chains_are_given`). Stale comments fixed; the test and its inventory ID renamed to `A_check_the_helper_declined_says_Windows_might_add_a_root`; every lane run records its commit and the SHA-256 of the test build's assemblies (`build-hashes.txt`). |

## Answers to the questions

- **1. A cross-certificate in a CA store; the guard alone.** Both observed now (V2-01): runs B and C put G4's
  cross-certificate, alone and with the self-signed G4, into the user's and the computer's CA stores; Windows was asked
  and added nothing. The guard alone ran before every configuration of runs A, B and C, each followed by a snapshot:
  no store changed.
- **2. A recursive copy on FAT after `e9302764f`.** Not by hand. The copy job's path, which lists each folder between
  its reads, is now a test without identities (V2-02), which is what FAT32 and exFAT give the provider; FAT run 5 reads
  corpus R, a 7z and RARs through the provider on both file systems.
- **3. The CAPI2 log's lost events.** Not known before: runs 9 to 11 lost the last chain or `WinVerifyTrust` events of
  three to six stages each; the bootstrap now waits for them (V2-03). The 200 MB log was not near full: the largest stage's export was 8.6 MB.
- **4. A distrusted root.** The decline for a distrusted first signer was not intended: it now answers
  `TRUST_E_EXPLICIT_DISTRUST`, as Windows did (V2-07). The declines that remain with distrust in them have another
  signer's root missing, which CAB-S-31's reason covers.
- **5. The decline rate on real signatures.** 0.35% of the 1,992 signatures the guard chained on a development host,
  none of its 644 signed cabinets (V2-08).
- **6. Which builds.** §3.3 describes build 26100, on which every sandbox run was made; the host parity ran on build
  26320 and agreed with it. A token's dependence on the build is now declined (V2-12).
- **7. The host lanes' receipts.** The guard review's host lanes were not archived. This record's are, in its evidence
  archive: the console outputs of each lane, with the commit and the build's hashes.
- **8. A token whose signer only another signer's token holds.** Not built. The guard declines for such an unsettled
  token whatever Windows does, so observing Windows could only let the guard answer more, not keep a root from being
  added.

## Corrections to the guard review record

The [guard review record](CABS_GUARD_REVIEW_C7657D3B5_20261202.md) stands as written at `4e073e5a0`; where the verifier
found it saying more than its evidence (V2-13), this is what holds:

- Run 11's CAPI2 logs hold 12,588 chain builds of the test process: 9,638 by the guard and 2,950 by Windows (2,832 with
  0x80000005, 111 with 0x4, 7 with 0x80000205, all of the last the catalog signers of stage s21). Its rows are 1,785:
  355 asked, 1,290 answered as Windows answered, 140 declined (run 10's are 355, 1,286 and 144).
- Checker reports were archived for runs 8 to 10 (and 11 separately), not for runs 4 to 7.
- Answer 4 ("the same ... flags"): the checker compares only `CERT_CHAIN_TIMESTAMP_TIME` of the flags; Windows' catalog
  builds carried 0x80000205 and the guard's 0x304. Answer 1 also holds for every catalog signer of s21, all built with
  `CERT_CHAIN_TIMESTAMP_TIME`.
- G-04 ("answers only what Windows was seen to answer") held for the chain walk only: the answers before the chains
  passed on three codes never observed, now declined (V2-13 above).
- The host-lane counts (67, 42, 13,665, 72) have no archived receipts.
- "A read outside any operation" in the GN-5 test read through a new operation; it now reads outside any.
- Run 11's build is stamped `5ce922ecc` by the time it was made, not by a hash; runs from run 12 on record the build's
  hashes.
- The lane's checker passed runs 9 to 11 although their CAPI2 logs had lost each stage's last events (V2-03); the
  checker now fails them, and run 12 replaces them as the lane's evidence.

## Evidence

- **Trust sandbox lane.** Run 13 on `319d2af48` (clean; the build's assembly hashes are in the archive): the checker
  passed with every completeness check of V2-03: 20 stages answered and the three expected skipped with their reasons,
  1,915 rows (397 asked, 1,356 answered as Windows answered, 162 declined, none different), every stage's CAPI2 log
  complete, all 520 chains Windows built for the cabinets and catalogs it was asked about covered by the guard's
  builds (10,242 guard builds, 3,216 of Windows'), no store changed. Run 12 on `2887d15ce` passed the same checks with
  180 declines; the 18 more are the stamped-first rows that `319d2af48` now answers as Windows did. Both ran build
  26100.10022.
- **Program experiment.** Runs A, B and C on `8480f36b9`, build 26100.10022, network off: the guard-only stages changed
  no store in any configuration; the stages that ask Windows regardless changed the stores as stated under V2-01, and
  the CA-store stages changed none.
- **FAT sandbox.** Run 5 with the Core tests of `2887d15ce` (unchanged since): FAT32 and exFAT each 3/3
  `CabFatVolumeTests`, no file identity and no change token on either; the run passes only because both exited 0.
- **Host lanes, unelevated, build 26320.10022.** `CabinetTrustTests` and `CabinetTrustVerifierTests` 72 (7 lane and
  network skips) on `319d2af48`, the host parity over 70 signatures among them, each also with its payload changed; the
  host stage pass over the 140 cabinets on `2887d15ce`: 116 answered as Windows answered, 18 declined, 6 asked, none
  different; the full Core suite 13,669 (1,571 skips, no failure) on `8480f36b9`, whose Core sources the later commits
  do not change; the App CAB classes 165 (33 lane skips) on `2887d15ce`; the guard survey on `8480f36b9`.
- **Archive.** `cabs-guard-verification-evidence-20261202.tar.gz`, 10,015,142 bytes, SHA-256
  `7ba1f7b862123ba99b714086d9f57dd4c4a5aba0c761a6272f3d196131ca7b2b`: trust sandbox runs 12 and 13 (outputs, inputs,
  checker reports, commit stamps, build hashes), program-experiment runs A to C (without the two third-party programs:
  `libffi-8.dll` of the AWS CLI v2, SHA-256 `EFF52743773EB550FCC6CE3EFC37C85724502233B6B002A35496D828BD7B280A`, and
  `bcc_compat.exe` of the Android SDK build-tools 32.0.0, SHA-256
  `074F7017C9FDD02BD5607CE2741D2EF828A636837B2F865A6C289FBB9533340E`, signed by Google LLC through DigiCert Trusted G4
  Code Signing RSA4096 SHA384 2021 CA1), FAT run 5, the rechecks of runs 9 to 11, the host lanes' outputs, the guard survey and the
  verifier's report. Builds are left out.

## The verification as delivered

The text below is the verifier's, unchanged.

---

# GUARD verification: the reworked root guard and the two reading fixes (4e073e5a0)

Reviewer: independent; did not write the code or the records. Read-only: nothing in the checkout was built, run, changed
or committed, and no Windows Sandbox was started. Line numbers are at `4e073e5a0` (detached checkout `<checkout>`).
Evidence archives were extracted to a folder of the reviewer's own, outside the checkout (`<evidence>`), and parsed with
throwaway read-only Python scripts (`python -I`).

## Scope read

- Commits `80482a098..4e073e5a0` (`0cf74a09b`, `e9302764f`, `efcf2658c`, `8254f729c`, `c05240099`, `9d8da2a81`,
  `5ce922ecc`, `4e073e5a0`), each with `git show`; the full diff `80482a098..4e073e5a0`.
- Code, in full: `src/FileCat.ShellHost/CabinetTrust.RootGuard.cs`, `src/FileCat.ShellHost/CabinetTrust.cs`,
  `src/FileCat.Core/Content/ArchiveReadOperation.cs`; in `src/FileCat.Archives/ArchiveProvider.cs` the content path,
  both `GetIndex` overloads, `ReleaseIndexes`, `OpenSpool`, and `ArchiveIndex` (`KeepVolumes`, `KeepWitness`,
  `VerifySource`, `VerifyVolumePaths`, `CanReuse`, `CanReuseInOperation`, `VerifyHeld`, `Extract`, `Dispose`).
  To judge the reading fixes: `StreamTransferExecutor` (`CopyContainer`, `CopyItem`, `OpenExtractionSource`), every
  creator of an `ArchiveReadOperation` (Quick View, viewer, drag staging, compare, editing), `ArchiveFormats.OpenShared`,
  `SourceChangeToken`, `CabReader` (held volumes), the Windows identity provider (`WindowsFileOperations`,
  `ProtectedHexFile.Identity`, `AppServices`). `CabInspector.TrustStatus` and `ISignatureTrustVerifier.cs` for G-06.
- Tests: `CabinetTrustTests.RootGuard.cs`, `.Parity.cs`, `CabSignedFixture.cs`, `CabConsumerTests.cs` (both
  `Without_a_file_identity` tests), `CabFatVolumeTests.cs`, `CabReadCorpus.Read`, `CabProviderFixture.Read`,
  `CabInspectorTrustTests`, `CabTextTests`.
- Lanes: `eng/validation/cab-archive/trust-sandbox/` (all four files) and `fat-sandbox/` (both files).
- Spec and records: `EMBEDDED_AND_SIGNATURES.md` §3.3 to §3.5, `UI_TEXT.md` (CAB-S-31, CAB-S-37), the changed rows of
  `TESTS.md` and `test-cases.json`, `CABS_GUARD_REVIEW_C7657D3B5_20261202.md`, the `IMPLEMENTATION_STATUS.md` change.
- Evidence: both archives (sizes and SHA-256 match the record). What was done with them:
  - recounted run 10 and run 11 from `check.txt` (1,785 rows; 355 asked / 1,286 same / 144 declined, and 355 / 1,290 /
    140; 474 Windows builds covered in each): the record's numbers hold;
  - re-ran the checker's `covers` rule over every row of runs 4 to 11, not only asked rows. From run 6 on, every
    Windows chain build present in the logs, in asked, same and declined rows alike, is matched by a guard build with
    the same certificate, usage, validation time, `CERT_CHAIN_TIMESTAMP_TIME` and listed additional store (zero
    unmatched). Runs 4 and 5 show exactly the gaps the record names: run 4 the signer stores missing from the guard's
    additional store (GN-1), run 5 the nested signer's chains (GN-3);
  - paired `CertGetCertificateChainStart`/`CertGetCertificateChain` and `WinVerifyTrustStart`/`WinVerifyTrust` events by
    task ID (V2-03);
  - counted the run 11 builds by flags: 9,638 guard (0x100 set), 2,950 Windows (0x80000005: 2,832; 0x4: 111;
    0x80000205: 7, all of them s21's catalog signers);
  - read the four program-experiment runs build by build, the FAT runs, the host answers, and compared the archived
    review with the copy appended to the record (identical).

Found sound (no finding):

- Interop: `ChainContext` (lower-quality count and array at 24 and 32), `TimeStampInfo.Time` at 72,
  `TimeStampContext`, `SipSubjectInfo`, the `CMSG_SIGNER_INFO` prefix, `VerifySignatureParameters`, `ChainParameters`
  and the usage pointer to a local, the P/Invoke signatures of `CryptVerifyTimeStampSignature`,
  `CertGetCertificateChain`, `CertEnumCertificatesInStore` (its error handling: V2-05),
  `CryptMsgVerifyCountersignatureEncodedEx`. Ownership:
  lower-quality contexts are freed with their chain; `BagChains` frees the current context when a build throws;
  `CertEnumCertificatesInStore` frees the previous context itself; certificates are freed before their stores in
  `StampFacts`, `SignerFacts` and `SignatureStep`; `TokenVerification` releases context, signer and store; no double
  dispose on the exception paths.
- The model against the evidence: GN-1 (run 4: Windows' first signer chain lists Root's certificates once the second
  signer's lookup missed; the old guard's did not), GN-2 (`two-tok-valid` gives `NTE_BAD_HASH` in every stage,
  `two-tok-over-second-signature` 0 in s06), GN-3 (s03: Windows builds the nested signer's chain after an untrusted
  primary root, with the outer and nested messages' certificates; s06: none when the primary passes), GN-4 (the four
  run 10 declines become `CRYPT_E_NOT_FOUND`, as Windows answered), G-03 (s14: Windows built no chain for the second
  countersignature), GN-7 (V2-01 for the details).
- Reading: no listing is reused across operations without an identity (`ScopeKey` per instance; the only long-lived
  instance is one per job); ZIP is untouched; on volumes with identities nothing changes for RAR or CAB sets; an
  evicted listing keeps in-flight reads alive through its leases.
- CAB-S-31 and CAB-S-37 with the new reason are 88 and 153 characters (maxima 91 and 156).

## Findings

### V2-01 (Medium): The guard still cannot tell that Windows adds nothing; only the observed source of other paths is closed

- **Where:** `CabinetTrust.RootGuard.cs` 325-346 (`BagChains` chains only `step.Bags`), 1096-1107 (`Bags`), 671-705
  (`ChainStatus`, lower-quality contexts), 22-28 (flags); `EMBEDDED_AND_SIGNATURES.md` 382 ("which add nothing and
  fetch nothing (measured in the Q-3 sandbox)"), 413-424 ("every chain it builds reaches an installed root, so it adds
  nothing"); record lines 36 (GN-7) and 46-50 (answer 2).
- **What:**
  - (a) The program experiment proved that root auto update adds a listed root that the engine meets on a path it does
    not select, and run r2 (lower-quality rule only; its CAPI2 log shows the guard's builds with 0x184, so the rule was
    active) proved that the engine reports no lower-quality chain for that path. Runs r3/r4 decline only because one
    of the two G4 certificates in the bags (the record places both in the token) has a selected chain that needs a root
    (0x20 in p01, where the self-signed G4 was not installed; 0x10000 in p02, where Assured ID was not); every other
    guard build in those rows is 0 or 0x1. The engine also draws issuers from the user's and the computer's CA, Root,
    Trust and My stores and from caIssuers objects in the URL cache (which `CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL` still
    reads). None of those is chained by itself, and neither is a second issuer of a bag certificate whose own selected
    chain is trusted. Nothing measured shows that the engine treats those candidates differently from bag ones. §3.3's sentence
    "every chain it builds reaches an installed root, so it adds nothing" is the inference the experiment refuted.
    It now has one source of other paths closed, not all of them.
  - (b) The guard's own builds now use 0x184, 0x384 and 0x185 (lower-quality contexts, `CERT_CHAIN_TIMESTAMP_TIME`,
    `CERT_CHAIN_CACHE_END_CERT` on top of 0x104). §3.3 cites Q-3 for "add nothing", which measured 0x104. In the program
    experiment the guard's builds and Windows' call run in one stage before one store snapshot, so the experiment cannot
    say which added a root; no run asks the guard alone.
- **Failure scenario:** a cabinet time-stamped through "DigiCert Trusted G4 RSA4096 SHA256 TimeStamping CA", whose
  token carries only the TSA certificate and that CA. The computer has DigiCert Trusted Root G4 installed and lacks
  DigiCert Assured ID Root CA (in Windows' list). Its Intermediate CA store holds the cross-certificate "DigiCert
  Trusted Root G4 issued by DigiCert Assured ID Root CA" (from an installer, a group policy or an earlier import). Every
  guard chain and bag chain is trusted through the installed G4, so Windows is asked. If the engine explores the store's
  cross-certificate as it explored the token's in stage p02, Windows adds Assured ID to AuthRoot: p02's outcome with
  the cross-certificate moved from the bag to a store.
- **Suggested fix:** measure first. Rerun the program experiment with the cross-certificate taken out of the program's
  token (or with a program whose token lacks it) and imported into the user's and the machine's CA store. Add one stage
  per program in which only the guard runs, followed by a snapshot. If the add reproduces, chain, deciding nothing,
  every world-store certificate whose subject is the issuer of a certificate on a guard-built path or in a bag
  (`CertFindCertificateInStore` by subject over the user's ROOT/CA/TRUST/MY and the computer's CA/Root/Trust), until
  no new certificate appears, and the cache-only caIssuers objects of those certificates (`CryptRetrieveObjectByUrl`
  with `CRYPT_CACHE_ONLY_RETRIEVAL`). Until then, reword §3.3 and the GN-7 disposition: Windows is asked when none of
  these chains needs a missing root; a root met only through certificates outside the bags is not detected.

### V2-02 (Medium): GN-5's listing reuse is undone by any other listing of the path, which FileCat's own recursive copy makes between reads

- **Where:** `ArchiveProvider.cs` 410 (`Release(path)` on every cache miss), 626-640 (`ReleaseIndexes` removes every
  key of the path), 237 and 369-375 (`EnumerateAsync` → `GetIndex(location, ct)`: no operation, so a fresh GUID key),
  360-365 (`RequireClearOutputSource`, the same); `StreamTransferExecutor.cs` 283 (`CopyContainer` enumerates each
  folder between member reads), 766-771 (one `_archiveRead` per job); `QuickViewPane.cs` 268 and 470,
  `ViewerWindow.cs` 1544 and 2625 (a new operation each). Tests: `CabReadCorpus.cs` 451-486 (lists every folder, then
  reads), `CabConsumerTests.cs` 541-585.
- **What:** on a volume without file identities (FAT32 and exFAT in production: `GetOpenedFileIdentity` returns null
  when `FILE_ID_INFO` fails), every `GetIndex` that is not in the job's operation misses the cache and calls
  `Release(path)`, which disposes every listing of the path, the operation's too. `CopyContainer` enumerates each
  subfolder between reads; Quick View, the viewer and a second job read in operations of their own. After each, the
  job's next read builds a new listing and reader. That reader decodes the CAB folder again from its start: it refills
  the whole folder cache for a folder of up to 16 MiB (`CabReader.cs` 205-207, 241-269), and starts a new cursor for a
  larger one (217-221). The job's one `ArchiveReadOperation` keeps charging the same replay account, because the
  token-less `ReplayRevision` is a value-equal `("path", path\0length\0time)` tuple. The fix's tests read through
  `CabReadCorpus.Read` and the GN-5 test, neither of which interleaves a listing, so they pass while FileCat's own F5
  flow does not get the fix. TESTS.md even records that a later operation or a read outside any operation "replaces"
  the listing.
- **Failure scenario:** F5, from a FAT32 USB stick, of an 8 MiB cabinet (one MSZIP folder) whose members sit in 12
  subfolders. Each subfolder's listing evicts the job's, and the first read in each subfolder refills the 8 MiB folder
  cache. The tenth refill pushes the repeated bytes past 64 MiB plus the 8 MiB decoded once, and the remaining files
  fail with CAB-E-REPLAY: GN-5's symptom. In general, a folder of S MiB is refused after about 64/S + 2
  subfolders; for folders above 16 MiB each rebuild decodes again up to the next member's offset. A flat copy fails the
  same way when the user opens members of the same cabinet in Quick View meanwhile. This is derived from the code and
  was not run.
- **Suggested fix:** do not let a miss release other operations' listings: release only keys that are not
  operation-scoped, or keep the operation's listing referenced by the `ArchiveReadOperation` itself (disposed when the
  operation ends) rather than in the shared cache. Pass the job's operation to the listings a job makes. Add tests: a
  `StreamTransferExecutor` copy of a cabinet with nested folders with identities null (asserting one listing and no
  refusal), and a copy with an interleaved read in another operation.

### V2-03 (Medium): The trust lane's checker passes while chains go unchecked, and in the final runs some did

- **Where:** `trust-sandbox/bootstrap.ps1` 17-21 (`Save-Capi` right after the pass), 93 (`wevtutil sl` exit code
  unchecked); `check_trust_sandbox.py` 126 (a missing CAPI2 file means no events), 129-155 (coverage only of events
  present; nothing requires an asked row's `WinVerifyTrust` start and end, or any Windows build, to be in the log),
  110-119 (any skip accepted), 131-134 (declines printed, never failed); `as-user.ps1` 20-31 (a user-store stage skips
  with exit 0 when certutil fails or the certificate is not visible); `fat-sandbox/bootstrap.ps1` 98-108 (status PASS
  whatever the tests' exit codes).
- **What:**
  - The CAPI2 capture loses the last events of a stage. The last row's Windows events are missing in asked rows of run
    11 (s06 and s10, `wrong-link-hash-changed.cab`: s06 has `WinVerifyTrustStart` but no chain or end event; s10 has
    only the guard's first build), run 10 (s10, s13) and run 9 (s01, s04, s05, s13, and the last two rows of s06), and
    in same or declined rows of other stages.
  - The checker passed runs 9 to 11. The record's "all 474 chains Windows built ... built by the guard first" means
    "all that were logged". An empty or missing log passes the same way.
  - Skips: s18 (the user's TrustedPublisher) was skipped in runs 10 and 11 because certutil exited 0 without the
    certificate appearing. The checker accepts any skip, so s08, s12 or s20 (the user's My and Disallowed) could vanish
    the same way and the run would still pass. A guard that declined every cabinet would also pass the checker (CI's
    scripted-status tests would catch that one).
  - The FAT lane has no checker: runs 1 to 3 failed their tests and still wrote `"Status": "PASS"`.
- **Failure scenario:** a later change makes the guard miss a chain that Windows builds only for whatever sorts last in
  a stage (today `wrong-link-hash-changed.cab`; any new variant named after it), or in a stage whose log came out empty;
  the checker reports PASS and a record cites it.
- **Suggested fix:**
  - Bootstrap: before `Save-Capi`, wait until the channel holds as many `WinVerifyTrust` end events of the test process
    as the stage has rows (or add a final sentinel row and require its events), and fail on `wevtutil` errors.
  - Checker: fail when a stage's CAPI2 file is missing or empty, when an asked row lacks its `WinVerifyTrust` pair,
    when a `CertGetCertificateChainStart` lacks its end event, and when the guard built a deciding chain but the log
    has no Windows build for the row. Keep an expected-skip list (s22, s23) and fail any other skip.
  - FAT lane: write PASS only when both test runs exit 0.

### V2-04 (Low): Two candidate builds that differ after an earlier answer leave that answer standing

- **Where:** `CabinetTrust.RootGuard.cs` 232-244 (243: `if (Answer is null && !Uncertain) Uncertain = true;`), against
  220-228 as `8254f729c` changed it; `CabinetTrustTests.RootGuard.cs` 189-241; the TESTS.md row of
  `The_chain_walk_answers_only_what_Windows_is_known_to_answer` ("two candidate builds that differ ... give
  `RootNotAdded`").
- **What:** GN-8 made a deciding chain with an error other than the root ones make the answer unknown wherever it
  comes, but only in the single-status `Deciding`. The two-candidate `Deciding` handles a stamped signer's chain with
  and without 0x200, a stamp chain, and a token signer's two stores. It still sets `Uncertain` only while no answer
  exists, so a later pair that differs, one candidate with `CERT_TRUST_IS_NOT_TIME_VALID`, leaves an earlier chain's
  root code as the offline answer. No test covers a differing pair after an answer.
- **Failure scenario:** SignerInfo[0] needs a missing root (0x20, answer `CERT_E_UNTRUSTEDROOT`). SignerInfo[1] has a
  valid time stamp; its chain at the stamp time is 0 without 0x200 and 0x1 with it, because an intermediate has
  expired since. That is the same split the program experiment logged for its signer. Windows built with 0x200 for some
  signers (FoD, every catalog signer of s21), and run 8 showed a later signer's other error is what Windows reports. The
  guard shows CAB-S-06 for a cabinet Windows may report as `CERT_E_EXPIRED`. No store write: Windows is not asked.
- **Suggested fix:** in the two-candidate path, set `Uncertain` whenever either candidate has a bit outside
  `RootBits | DistrustBit`, whatever `Answer` holds; add the case to the chain-walk test.

### V2-05 (Low): G-05's fail-closed rule stops at the decoders; the signature verifications take any failure as an answer

- **Where:** `CabinetTrust.RootGuard.cs` 914-922 (`SignatureVerifies` returns `CryptMsgControl`'s BOOL), 927-934
  (`CountersignatureVerifies` returns `CryptMsgVerifyCountersignatureEncodedEx`'s BOOL), 528-529 (no verification, no
  time), 341-344 (`CertEnumCertificatesInStore` declared without `SetLastError`; NULL taken as the end).
- **What:** a countersignature verification that fails for lack of memory, or a provider error, counts as "does not
  verify". The guard then chains the signer, and the countersigner for code signing and time stamping, at the current
  time. Windows, verifying it fine, builds both at the signing time. That is the G-01 divergence G-05 was about,
  reached through the verification instead of the decode. A `SignatureVerifies` failure of that kind changes only the
  offline answer (`TRUST_E_NOSIGNATURE`). An enumeration error in `BagChains` would end the bag walk silently
  (unlikely for message stores).
- **Failure scenario:** G-05's. The helper's 1 GiB job is near its limit and the countersignature verification fails
  with `NTE_NO_MEMORY`. The guard's current-time chains reach installed roots, so Windows is asked; it verifies the
  countersignature and builds the signer's chain at a 2019 stamp time, through a path to a missing listed root. This
  cannot be caused at will.
- **Suggested fix:** on FALSE, read the last error and treat only the codes a bad signature gives (`NTE_BAD_SIGNATURE`,
  `CRYPT_E_HASH_VALUE` and the format refusals the fixtures' `BadSignature` flaws produce) as "does not verify"; throw
  on anything else. Declare `CertEnumCertificatesInStore` with `SetLastError` and require `CRYPT_E_NOT_FOUND` at the
  end.

### V2-06 (Low): Content can make the helper "not available": a token or nested value of another CMS type

- **Where:** `CabinetTrust.RootGuard.cs` 553-554 (`Token`: `Decode`, then `token.SignerCount()`), 765-770 (`Count`
  throws on any failure), 738-757 (`Decode` refuses only `CryptMsgUpdate`'s format errors; a failed message-store open
  throws), 1169-1170 (`Run` decodes every nested value of every SignerInfo, whether or not the nested walk follows).
- **What:** a ContentInfo of another type (id-data, enveloped data) decodes with message type 0, but
  `CMSG_SIGNER_COUNT_PARAM` (and the message store's `CMSG_CERT_COUNT_PARAM`) are signed-message parameters. `Count`,
  or the `CERT_STORE_PROV_MSG` open, throws a `Win32Exception`: exit 4, CAB-S-31 "FileCat's helper for this check is not
  available." G-08 fixed the empty-SignerInfo member of this class. For a nested value this happens in `Run`, before
  any decision to walk, so a cabinet whose primary signature Windows accepts (Windows then reads no nested signature)
  cannot be checked at all. This follows from the parameters' contract and was not run.
- **Failure scenario:** a signed cabinet whose SignerInfo carries 1.3.6.1.4.1.311.2.4.1 with the value
  `30 0F 06 09 2A 86 48 86 F7 0D 01 07 01 A0 02 04 00` (a ContentInfo of data, the same bytes
  `UndecodableSignatures` uses). Every check of it ends "not available" instead of Windows' answer, which makes it an
  easy way for a signer to hide a refusal.
- **Suggested fix:** after `Decode`, read `CMSG_TYPE_PARAM` and treat a type other than `CMSG_SIGNED` as a format refusal
  (null); decode nested values only when the nested walk runs; add both cases to `TrustVariants`.

### V2-07 (Low): The distrust answer is dead in practice, and the decline gives the wrong reason for a distrusted root

- **Where:** `CabinetTrust.RootGuard.cs` 91-95 (`GuardVerdict`: distrust bit gives `TRUST_E_EXPLICIT_DISTRUST`), 226
  (any bit outside `RootBits | DistrustBit` makes the walk uncertain); `EMBEDDED_AND_SIGNATURES.md` 433-435;
  `CabInspector.cs` 221-223 (CAB-S-31's reason); run 11 stage s20.
- **What:** the lane's own Disallowed stage logs a distrusted certificate's chain as 0x04000024: distrust,
  `CERT_TRUST_IS_REVOKED` (0x4) and an untrusted root. The 0x4 bit makes every such chain uncertain, so §3.3's
  "`TRUST_E_EXPLICIT_DISTRUST` when the status also has `CERT_TRUST_IS_EXPLICIT_DISTRUST`" is never returned. In s20
  the guard declined 30 cabinets, among them 18 for which Windows answered `0x800B0111` (`signed.cab` among them) and 2
  for which it answered `0x800B010C`. The decline is safe, but CAB-S-31 then says "Windows might add a root certificate
  to this computer to check it." for a signer whose root is installed and distrusted, where nothing would be added. The
  distrust, G-04's concern, is still not shown.
- **Failure scenario:** a cabinet signed under a root that the computer's Disallowed store holds (a root Microsoft
  distrusted) shows "Present, not checked: Windows might add a root certificate ..." instead of CAB-S-08c.
- **Suggested fix:** when the selected chain's root element carries `CERT_TRUST_IS_EXPLICIT_DISTRUST`, no root is
  missing. Map a single signer's 0x04000024 to the observed `0x800B0111`, keep the decline for several signers (where
  `0x800B010C` was observed), or give such a decline a reason of its own. Correct §3.3.

### V2-08 (Low): The bag and lower-quality rules decline any signature that carries a certificate not chaining to an installed root; precision and cost unmeasured

- **Where:** `CabinetTrust.RootGuard.cs` 334-346, 698-699; `EMBEDDED_AND_SIGNATURES.md` 413-421.
- **What:** every certificate of the message's and tokens' bags is chained at the current time without a usage. A
  partial chain or untrusted root in any of them, or in any lower-quality chain, declines. Real signatures often carry
  certificates that chain nowhere on a given computer: kernel-mode cross-certificates issued by Microsoft Code
  Verification Root, extra intermediates of a private PKI, alternative cross-signed roots. The lane has only self-signed
  fixtures and one third-party program, and no run measures how many real third-party cabinets now decline. The cost
  also grows with the bag (one chain build per certificate, plus lower-quality contexts), so a cabinet with thousands of
  bag certificates turns its check into `TimedOut`. Both outcomes are safe (CAB-S-31), but the user loses Windows'
  answer for signatures Windows would check without adding anything.
- **Failure scenario:** a third-party driver cabinet signed before 2021 with a cross-signed chain, whose bag holds the
  cross-certificate to Microsoft Code Verification Root. That certificate's chain is partial, so the guard declines,
  although Windows would answer from its trusted selected chain. Whether Windows' list names that root was not checked.
- **Suggested fix:** run the program-experiment harness over a sample of real signed third-party cabinets and drivers
  (offline, roots as on an ordinary computer) and record the decline rate. Cap the number of bag certificates chained
  and decline beyond the cap. Consider whether a missing root that is absent from Windows' cached list needs to decline
  (question 8 rejected this for staleness; the precision cost was not weighed).

### V2-09 (Low): GN-6's skip also skips the identity comparison, and the fix is wider than recorded and tested

- **Where:** `ArchiveProvider.cs` 719-729 (`if (volume.Token is null) continue;` comes before the identity comparison);
  record line 35; `CabFatVolumeTests.cs` (cabinets only).
- **What:** `VerifyVolumePaths` now skips a token-less volume entirely, including the identity comparison it could still
  make (`volume.Identity` against `_volumePathIdentity(path)`). The comment and the record say it "skips what it
  cannot compare". Before `c05240099` the token rule refused every `IVolumeStreams` reader on FAT32 and exFAT: 7z
  (`SharpArchiveReader`) and single-volume RAR too, not only "cabinets and multipart RAR". Only cabinets are tested on
  FAT.
- **Failure scenario:** a file system that gives `FILE_ID_INFO` but no change time (some redirectors and third-party
  drivers; not observed). A volume replaced between listing and row publication is no longer caught by its identity.
  On FAT32 and exFAT nothing changes (no identity either).
- **Suggested fix:** compare the token when there is one and the identity when there is one, independently. Add
  FAT-volume tests of a 7z and a RAR (single and multipart) through `ArchiveProvider`, and correct GN-6's wording.

### V2-10 (Low): Operation-scoped reuse rests on `VerifyHeld`, which no test reaches and FAT32 cannot back

- **Where:** `ArchiveProvider.cs` 676-681, 743-751, 386-399; `ArchiveFormats.cs` 199 (`FileShare.ReadWrite | Delete`);
  `CabConsumerTests.cs` 578-584.
- **What:**
  - The GN-5 test's only "changed source" case appends a byte. That changes the path's length and so the cache key
    (line 389): `VerifyHeld` never runs, and removing it fails no test.
  - Its signal, the held handle's length and last-write time, cannot see a same-length rewrite that restores the time
    (any program can). On FAT32 it also misses one inside the documented 2-second last-write resolution. When FAT
    updates the time of a file another program is writing was not measured.
  - `OpenShared` lets other programs write the cabinet while FileCat holds it. Before `e9302764f` each read built its
    own listing on such volumes; now one listing and its decode cache serve a whole job. I415's own reasoning was that
    "a same-file rewrite can restore length and mtime".
- **Failure scenario:** during a long F5 from an exFAT or FAT32 stick, a sync tool rewrites the cabinet in place with
  the same size and time. The remaining members are read at the old listing's offsets from the new bytes, mixed with
  the old decode cache: wrong bytes wherever data blocks carry no checksum (0 is a valid checksum).
- **Suggested fix:** add a test that rewrites the held file with the same length and its time restored, and one that
  changes only the held file (rename the original away and put a same-length, same-time file at the path). State the
  limit in the record. Consider having `VerifyHeld` also re-read and compare the cabinet header and folder table, which
  is cheap.

### V2-11 (Low): Question 6 was answered with fixtures that cannot show it; the guard's order across signers' time stamps is unobserved

- **Where:** record lines 62-64; `CabinetTrust.RootGuard.cs` 294-323 (a signer, its stamp, then the next signer) and
  609-631; `CabSignedFixture.cs` 136-138 and 177-181 (the DER order puts the stamped SignerInfo second).
- **What:** the question asked for Windows' order between an earlier signer's time-stamp chain and a later signer's
  chain. In every two-signer fixture, the stamped SignerInfo encodes longer and sorts second (the fixture says so), so
  no run has an earlier stamped signer. The answer cites `two-cs-valid` and `two-tok-over-second-signature`, which
  exercise the other order. Run 8 already showed that Windows does not simply report the first failing deciding chain.
- **Failure scenario:** SignerInfo[0] carries a countersignature whose authority's root is missing, and SignerInfo[1]'s
  own root is missing. The guard answers `TRUST_E_TIME_STAMP` (CAB-S-09 with the code). If Windows checks every
  signer's chain before the stamps, it answers `CERT_E_UNTRUSTEDROOT` (CAB-S-06).
- **Suggested fix:** add a fixture whose stamped signer sorts first (pad the other SignerInfo with an unsigned filler
  attribute) and run it in s00 to s02-like stages. Until it has been observed, decline when a stamp chain and a later
  deciding chain both fail.

### V2-12 (Low): The model of Windows was measured on one Windows build; GN-2 looks like behaviour another build may not share

- **Where:** `EMBEDDED_AND_SIGNATURES.md` 386-412 (stated as Windows' behaviour); `CabinetTrust.RootGuard.cs` 936-971
  (every token checked over SignerInfo[0]'s signature); every run's `os.txt` (10.0.26100.10022).
- **What:** every sandbox observation (trust runs 4 to 11, the program experiment, the FAT runs) comes from build
  26100.10022 (24H2); the host parity's build is not in the archives. FileCat's release gate is Windows 11 x64 across
  its supported feature updates. Several modelled behaviours are implementation details that another build may lack:
  - a token checked against the first SignerInfo's signature, whichever SignerInfo carries it (GN-2);
  - a token's signer looked up in the token and the message only (GN-4);
  - two tokens in one attribute answered with 0x57;
  - when `CERT_CHAIN_TIMESTAMP_TIME` is used.
  On a build that checks a token against its own SignerInfo, the guard's chains for that signer (at the current time,
  with the token's deciding nothing) are not Windows' (at the token's time): the divergence G-01 was about.
- **Failure scenario:** a Windows 11 build that checks the token on SignerInfo[1] against SignerInfo[1]'s signature.
  The guard, expecting `NTE_BAD_HASH`, builds the signer's chain at the current time; Windows builds it at the token's
  time, through a different path to a missing listed root.
- **Suggested fix:** record the Windows build in each lane output and in the record, and run the trust sandbox
  procedure in a VM of the oldest supported Windows 11 build and on ARM64. Make GN-2 build-independent: verify the token
  against both its own SignerInfo's signature and the first's, and where the outcomes differ build both sets of chains,
  deciding nothing.

### V2-13 (Low): The record and comments say more than the evidence or the code

- Record line 74, "12,588 guard builds": run 11's logs hold 12,588 chain builds of the test process, 9,638 by the guard
  and 2,950 by Windows.
- Record lines 84-85, "the outputs, checker reports and commit stamps of trust sandbox runs 4 to 10": checker reports
  exist only for runs 8 to 10.
- Record line 58 (answer 4), "with the same ... flags": the checker compares only `CERT_CHAIN_TIMESTAMP_TIME`. Windows'
  catalog builds carry 0x80000205, the guard's 0x304. Answer 1 omits that every catalog-signer build of s21 used 0x200.
- Record line 24 (G-04), "answers only what Windows was seen to answer": the chain walk does, but the answers before
  the chains pass on codes never observed. They are any error of `CryptVerifyTimeStampSignature` other than a memory
  failure (957), `TRUST_E_COUNTER_SIGNER` for a countersignature whose content is refused (527 with 627), and
  `TRUST_E_BAD_DIGEST` when `CryptSIPVerifyIndirectData` fails with last error 0 (665).
- Record lines 80-82: the host-lane counts (67, 42, 13,665, 72) are in neither archive, so they cannot be confirmed.
- Record line 34 and `CabConsumerTests.cs` 557-561, "a read outside any operation": `CabProviderFixture.Read` makes a
  new `ArchiveReadOperation` when given none (`CabProviderFixture.cs` 55), so the no-operation path is not exercised.
- Stale text:
  - `CabConsumerTests.cs` 493-495 ("no listing is reused and every read opens a new reader");
  - `ArchiveProvider.cs` 455-459 ("no listing is reused, so every read can open a new reader");
  - the test name `A_check_the_helper_declined_says_Windows_would_add_a_root` and its inventory ID, for a reason that
    now says "might".
- Record line 74, "run 11 on `5ce922ecc` (clean)": the sandbox started 23 s after the commit's time, so the build
  probably predates the commit. Run 11 does show `5ce922ecc`'s change (run 10's four GN-4 declines are answered), which
  makes the stamp plausible, but no build hash ties outputs to commits in any run.

## Questions

1. (V2-01) Has a stage put a cross-certificate in a CA store rather than a bag, and observed whether Windows adds the
   root? Has the guard ever been run alone, without Windows' call, before a snapshot with a listed root missing?
2. (V2-02) Was a recursive F5 of a cabinet with folders, or a Quick View read during a copy, run on FAT32 or exFAT
   after `e9302764f`?
3. (V2-03) Is the loss of a stage's last CAPI2 events known? Was the 200 MB log ever near full?
4. (V2-07) Is the decline for an installed but distrusted root intended, and is CAB-S-31's "might add a root" meant to
   cover it?
5. (V2-08) What decline rate do real third-party signed cabinets show after `9d8da2a81`?
6. (V2-12) Which Windows builds does §3.3's model claim to describe, and which build ran the host parity test?
7. (V2-13) Where are the receipts of the host lanes (67, 42, 13,665, 72)?
8. A token whose signer only another signer's verified token holds stays "unsettled" and declines. Could a fixture
   observe Windows' behaviour (a token without its certificate, where the earlier signer's token carries it)?

## Verdicts per disposition

- **G-01:** fixed, and pinned (the build list asserts times and 0x104/0x304; the native time test fails without the
  time). The evidence supports it: every logged Windows build in runs 6 to 11 matches a guard build's validation time.
  The failure scenario itself (a time-dependent path) is not exercised by the self-signed fixtures; parameter equality
  stands in for it. See V2-04 for the pair logic.
- **G-02:** fixed and pinned (`A_verified_token_s_certificates_...`, `A_token_signer_s_first_chain_...`), with the
  evidence agreeing. The store order "message, token, signer stores" is never exercised; only "message, signer stores,
  token" is.
- **G-03:** fixed for two values in one attribute; s14's log shows that Windows built no chain for the second
  countersignature. Two attributes of a kind decline (not observed; conservative). A second countersigner missing from
  the message, which might add the signer stores for Windows, is not tested.
- **G-04:** partly. The chain walk is fixed except for V2-04; the content fix is confirmed by host parity and the lane.
  Codes before the chains pass through unobserved (V2-13), and the distrust mapping is dead (V2-07).
- **G-05:** partly; V2-05.
- **G-06:** fixed and pinned (`CabInspectorTrustTests`, `CabTextTests`); the texts are within their maxima. The test
  name is stale.
- **G-07:** partly. Done: fileRef, usage, time, 0x200 and the listed additional store are compared; no chain without
  0x100 before Windows is asked; stage completeness; CI seams (injected signer stores, scripted token-signer status).
  Open: V2-03; item 4 (fixtures with intermediates, partial chains, old stamps) is not addressed; item 6 (declines are
  listed, never failed).
- **G-08:** fixed and pinned (last case of the two-stamps test; parity `tok-no-signer`). The wider class remains:
  V2-06.
- **G-09:** fixed; new stale text in V2-13.
- **GN-1:** fixed and pinned (injected-store test); run 4's logs show the gap, and runs 6 to 11 cover it.
- **GN-2:** fixed and pinned, with host parity and every stage agreeing; build dependence V2-12.
- **GN-3:** fixed and pinned. Run 5's logs show the nested chains the old guard missed, and runs 6 to 11 cover them
  (Windows chains nested signatures only after a failing primary, with the outer and nested certificates). V2-06 covers
  junk nested values.
- **GN-4:** fixed and pinned (the test fails with the old `Settle`); runs 10 and 11 agree.
- **GN-5:** partly. Within one uninterrupted operation, the listing is reused as claimed. FileCat's recursive copy and
  concurrent readers undo it (V2-02), and `VerifyHeld` is unpinned (V2-10).
- **GN-6:** fixed for FAT32 and exFAT (FAT run 4: 2/2 on each, no identity, no token). In CI it is pinned by the
  token-less branch of the GN-5 test, and on CI's FAT32 drive by `CabFatVolumeTests`. See V2-09.
- **GN-7:** fixed for the observed source of other paths: runs r3 and r4 decline only through bag chains, and r2 shows
  the lower-quality rule alone does nothing there. The lower-quality test pins the bit only where the selected chain
  already needs the root. Residual risk V2-01; precision V2-08.
- **GN-8:** fixed for single builds and pinned; V2-04 covers pairs.
- **Answers:** 1 is accurate (add the catalogs, V2-13). 2 is accurate. 3 is accurate; CA, Root and Trust were populated
  through the machine's stores, and the user's TrustedPublisher and the machine's My and TrustedPublisher are untested.
  4 is accurate except for "flags". 5 is accurate (the key-identifier variants agree in every stage of run 11). 6 is not
  supported (V2-11). 7 is accurate. 8 is a decision, consistent with the code.

## Counts

High 0. Medium 3 (V2-01, V2-02, V2-03). Low 10 (V2-04 to V2-13). Total 13. Questions 8.
