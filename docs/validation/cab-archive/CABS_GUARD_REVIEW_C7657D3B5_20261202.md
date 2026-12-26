# Review of the reworked root guard (c7657d3b5), with dispositions (2 December 2026)

Evidence for gate condition G-SIG (d): the independent review of the root guard as reworked in `c7657d3b5`
([CABS Q-6 record](CABS_Q6_SIGNERS_20261202.md)), what its findings and questions led to, and the observations of
Windows' own check that answered them.

Reviewed: commit `c7657d3b5` on branch `codex/cab-archive`, read-only, by an independent reviewer that had not written
the code or the records (an AI agent given the commit, the stage documents, the records and the raw evidence archives of
the Q-3 and Q-6 sandboxes). It reported one High, three Medium and five Low findings and asked eight questions.
Dispositions: 2 December 2026, on the same branch, in commits `0cf74a09b`, `e9302764f`, `efcf2658c`, `8254f729c`,
`c05240099`, `9d8da2a81` and `5ce922ecc`. Answering needed observations of Windows' own check: the host parity test, the
trust sandbox (`eng/validation/cab-archive/trust-sandbox`, runs 4 to 11), its program experiment, and a new FAT sandbox
(`eng/validation/cab-archive/fat-sandbox`). They found eight more defects (GN-1 to GN-8), fixed below; two of them are
outside the guard (GN-5, GN-6, the reading of cabinets). Every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json`.

## Dispositions

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| G-01: chains at the current time | High | Fixed | 0cf74a09b | The chain call carries the validation time. A signer whose time stamp verifies is chained at the stamp's time with and without `CERT_CHAIN_TIMESTAMP_TIME` (Windows built one real cabinet's signer with it and every other without; the two builds decide only when they agree), the stamp's signer at the same time both ways, a token's signer first without a usage at the current time. `CabinetTrustTests.The_root_guard_builds_the_chains_of_every_signer_and_of_its_time_stamp_with_root_update_off`, `The_guard_s_chain_build_checks_validity_at_the_time_it_is_given`; the lane checker compares every Windows build's validation time and `CERT_CHAIN_TIMESTAMP_TIME` |
| G-02: a verified token's certificates | Medium | Fixed | 0cf74a09b | Run 4 showed more (GN-1). `A_verified_token_s_certificates_are_in_every_chain_of_the_message`, `A_lookup_that_misses_the_message_puts_the_signer_stores_into_every_chain_of_the_message`, `A_token_signer_s_first_chain_is_built_with_the_stores_Windows_may_have_had_when_it_verified_the_token`; lane runs 6 to 11 compare the additional store exactly |
| G-03: two time stamps of a kind | Medium | Fixed | 0cf74a09b | Fixtures with two countersignatures and two tokens, each order, one of them failing; sandbox stages with each countersigner's root missing in turn. Windows checks the first countersignature only, and answers `ERROR_INVALID_PARAMETER` (0x57) for a token attribute with two tokens; the others are chained as deciding nothing. `Two_time_stamps_of_a_kind_are_both_chained_and_the_second_decides_nothing_known`; parity variants `two-cs-*`, `two-tok-*`, `cs-valid-two-tok` |
| G-04: chain errors that need no root | Low | Fixed | 0cf74a09b, e9302764f, 8254f729c | The chain walk answers only what Windows was seen to answer and declines otherwise; run 8 added that an error other than the root ones anywhere among the deciding chains makes the answer unknown (GN-8). Signed content that does not decode as indirect data gives `TRUST_E_NOSIGNATURE`, as Windows answers it (host parity; the guard said `TRUST_E_BAD_DIGEST`); content of another type is refused by both before any chain (Windows: `CRYPT_E_BAD_MSG`). `The_chain_walk_answers_only_what_Windows_is_known_to_answer`, `Signed_content_that_is_no_indirect_data_has_no_signature_for_Windows`; sandbox stage s20 |
| G-05: resource failures reading a stamp | Low | Fixed | 0cf74a09b | The token, countersignature, signing-time and indirect-data decoders fail closed except for the format refusals; a token verification that runs out of memory ends the check. `Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked` |
| G-06: the decline's wording, §3.4, catalogs | Low | Fixed | 0cf74a09b | CAB-S-31's reason says Windows might add a root to check it; §3.4 has the 0xA0CA0001 rows; a file without a signature area whose catalog check was declined gets CAB-S-37 with that reason. `CabInspectorTrustTests.A_check_the_helper_declined_says_Windows_would_add_a_root` and the CAB-S-31 and CAB-S-37 text rows |
| G-07: the lane and CI could not see the divergences | Medium | Fixed | 0cf74a09b, efcf2658c, 8254f729c | The checker compares each Windows build's end certificate (fileRef), usage, validation time, 0x200 and additional store as CAPI2 lists it (the same certificates in order and the same number of others); requires no chain without the guard's flags before Windows is asked, in every row; lists every decline with Windows' answer; requires every started stage to answer or be skipped with a reason; and checks the machine's stores and the standard user's. CI seams: the signer stores are injectable (`GuardedEmbedded(..., signerStores)`), the host tests script each chain's status, the token signer's included |
| G-08: a token without a SignerInfo | Low | Fixed | 0cf74a09b | It builds no chain and lets Windows be asked. `Two_time_stamps_of_a_kind_are_both_chained_and_the_second_decides_nothing_known` (last case); parity variant `tok-no-signer` |
| G-09: text | Low | Fixed | 0cf74a09b, e9302764f | §3.3 rewritten; the lane scripts say the pass runs at medium integrity and the helper at low; `CertContext` removed; the two inventory IDs that named renamed tests now name them |
| GN-1: Windows' additional store | Medium | Fixed | 0cf74a09b | Run 4: Windows looks up every signer and time stamp before it builds any chain, and every chain of the message has one additional store: the message's certificates; once a signer's or countersigner's lookup missed the message, the signer stores (CAPI2 lists Root's next); and each verified token's certificates. The guard built per-signer stores, so a chain's path could differ from Windows'. Tests as G-02 |
| GN-2: tokens against the first SignerInfo | Medium | Fixed | 0cf74a09b | Host parity: Windows checks every token's imprint against the signature of the message's first SignerInfo, whichever SignerInfo carries it (`NTE_BAD_HASH` for one over its own, second SignerInfo; accepted for one over the first's); the guard verified it against its own signer and built chains Windows did not. `A_token_is_checked_against_the_signature_of_the_first_SignerInfo`; parity variants `two-tok-valid`, `two-tok-over-second-signature` |
| GN-3: nested signatures | Medium | Fixed | e9302764f | Run 5: Windows chains a nested signature's signer when the primary signature fails (an untrusted root, a bad digest), not when it passes; the guard built no chain for it, so a root that chain needs could be added. The guard walks nested signatures whenever the primary one may fail and declines when one of their chains needs a root: Windows' answer then depends on them (runs 6 and 9: a primary bad digest is reported whatever the nested signature; with a bad primary signature or an untrusted primary root, the nested signature's result, 0 when its root is installed). `A_nested_signature_is_chained_when_the_primary_one_may_fail_and_a_root_it_needs_makes_the_guard_decline`, `Nested_signatures_beyond_the_most_the_guard_walks_leave_Windows_unasked`; parity variants `nested-*` |
| GN-4: a token's signer elsewhere | Low | Fixed | 0cf74a09b, 5ce922ecc | Run 10: Windows does not look for a token's signer in a signer store, also after a signer's lookup missed the message (`CRYPT_E_NOT_FOUND` with that signer only in Root, CA or the user's My); the guard first declined such a token as unsettled and now answers as Windows. A token whose signer only another verified token holds stays unsettled (not observed). `A_token_s_signer_is_looked_up_in_the_token_and_the_message_only`; parity variant `no-certificate-unrelated-tok-no-certificate` |
| GN-5: replay refusals without file identities | Medium | Fixed | e9302764f | Found by the wider Core lane run for these fixes, bisected to `11663eaa3` (CABR Q1): on a volume without file identities (FAT32 and exFAT; also the Windows test host's default provider) every member read built its own listing and decoded from the CAB folder's start, and the shared replay account refused corpus R's R-19 `cache-reverse` and the in-order reading of larger solid folders. The reads of one operation now reuse one listing there (`ArchiveReadOperation.ScopeKey`), checked by the held handles' length and last-write time. `CabConsumerTests.Without_a_file_identity_one_operation_reads_many_files_in_reverse_from_one_listing`; `CabInteropReadTests.Every_cabinet_of_corpus_R_reads_to_its_recorded_bytes` passes again |
| GN-6: no cabinet on FAT32 or exFAT | High | Fixed | c05240099 | The FAT sandbox measured FAT32 and exFAT: no file identity (`FILE_ID_INFO`) and no change token. `ArchiveIndex.VerifyVolumePaths` refused every volume without a token, at listing and at extraction, since `cb94fc848` (I415, which meant a missing token to disable reuse only), so FileCat could read no cabinet, and no multipart RAR, on those volumes; `CabFatVolumeTests` read sets through `CabReader` directly and never saw it. The check now skips what it cannot compare; reuse across operations and member changes still need tokens. `CabFatVolumeTests.Corpus_R_reads_from_a_FAT_volume_through_the_provider_as_FileCat_opens_it` (FAT sandbox, both volumes) and the token-less case of the GN-5 test |
| GN-7: roots added on paths Windows does not select | High | Fixed | 9d8da2a81 | Question 2, answered by the program experiment: a program whose RFC 3161 token carries DigiCert Trusted Root G4 both self-signed and cross-signed by DigiCert Assured ID Root CA was checked with the selected chain trusted through whichever of the two roots was installed, and Windows added the other to AuthRoot; the guard, judging the selected chain only, had let Windows be asked, and the engine returned no lower-quality chain for that path. The guard now chains every certificate of the message's and its tokens' bags, deciding nothing, and declines when one of them needs a root that is not installed; each native build also asks for the lower-quality chains, one of which needing a root counts too. Rerun on `9d8da2a81`, the experiment shows the guard declining in both stages where Windows added a root. `Every_certificate_of_the_bags_is_chained_and_one_that_needs_a_root_keeps_Windows_unasked`, `The_guard_s_chain_build_marks_a_status_whose_other_chains_need_a_root` |
| GN-8: a later signer's other error | Low | Fixed | 8254f729c | Run 8, stage s20: with one signer's root missing and a later signer distrusted under its installed root, Windows reported the distrust (`CERT_E_REVOKED`) where the guard gave the first signer's `CERT_E_UNTRUSTEDROOT`. A deciding chain with an error other than the root ones now makes the answer unknown wherever it comes. `The_chain_walk_answers_only_what_Windows_is_known_to_answer` (the case after the first failing chain) |

No High or Medium finding remains open. G-SIG (d) waits for an independent verification of this rework, which is new
code in the gate's scope.

## Answers to the questions

- **1. When `CERT_CHAIN_TIMESTAMP_TIME`.** Not known: Windows built the Features-on-Demand cabinet's signer with it, and
  `sls.cab`'s and every fixture's without it (runs 4 to 11). The guard builds both and decides only when they agree.
- **2. Roots added on a path the engine does not select.** Yes: the program experiment (GN-7). Two stages in a fresh
  sandbox, network off: with DigiCert Assured ID Root CA installed, Windows' check of the program added DigiCert Trusted
  Root G4 (self-signed in the token) to AuthRoot; with Assured ID removed again and G4 now installed, the next check
  added Assured ID back (the issuer of G4's cross-certificate). Both times the guard's builds, with root auto update
  off, found the selected chain trusted, and the engine returned no lower-quality chain. Fixed as GN-7.
- **3. Other stores.** Windows found a signer's certificate in the user's My, CA, Root and Trust stores (runs 4 to 11),
  not in the user's AddressBook (stage s19: Windows answered as for a certificate found nowhere, as the guard, which does
  not look there), and never a token's signer in any signer store (GN-4). Not tested: the user's TrustedPublisher (the
  standard user could not add a certificate there: certutil reported success, the store showed none) and the machine's
  My and TrustedPublisher (refused to the sandbox's administrator); the stages record the skips.
- **4. Catalogs.** Stage s21 of runs 8 to 11 checks system files of the sandbox against Windows' catalogs: every chain
  Windows built for the catalog's signer and its time stamp (21 builds in each run) had been built by the guard first,
  with the same certificate, usage, validation time, flags and additional store.
- **5. Key identifiers.** Countersignatures and tokens whose SignerInfo names its signer by subject key identifier
  (`cs-valid-key-id`, `tok-valid-key-id`): the guard finds and chains the signer as Windows does; answers agree on the
  host and in every stage, and Windows' chains are covered.
- **6. Two time-stamped signers.** Run 5 and later (`two-cs-valid`, `two-tok-over-second-signature`): Windows chains each
  signer and its stamp, and its answers match the guard's where the guard answers; with different errors across
  signers, see GN-8.
- **7. An accepted catalog behind the decline.** Intended: a declined embedded check claims nothing about the signature,
  so the status is CAB-S-31 alone; §3.4 says so.
- **8. Consulting the trusted root list.** Not adopted. Reading Windows' cached root list would let the helper ask
  Windows when a missing root is on no list, but the list is Windows' own, refreshed by Windows; a stale copy would let
  Windows add a root the guard thought unlisted. The decline stays unconditional, and it says only that Windows might add
  a root.

## Evidence

- **Final runs.** Trust sandbox run 11 on `5ce922ecc` (clean): the checker passed: every stage answered or was skipped with its reason (the user's TrustedPublisher, the machine's My and TrustedPublisher), 1,785 rows in 20 stages (355 asked, 1,290 answered as Windows answered, 140 declined, none different), all 474 chains Windows built for the cabinets and catalogs it was asked about built by the guard first (12,588 guard builds), and no stage changed the machine's or the standard user's stores. Run 10 on `9d8da2a81` passed the same checker
  (1,785 rows: 355 asked, 1,286 answered as Windows answered, 144 declined, none different; all 474 chains Windows built
  for the cabinets and catalogs it was asked about covered; no store changed). The program experiment on `9d8da2a81`:
  the guard declined in both stages; Windows, asked regardless, added DigiCert Trusted Root G4 and then DigiCert Assured
  ID Root CA, as on `8254f729c`, where the guard had let it be asked. The FAT sandbox on `c05240099`: FAT32 and exFAT, no
  file identity and no change token; `CabFatVolumeTests` 2/2 on each, corpus R read through the provider.
- **Host lanes, unelevated.** `CabinetTrustTests` and `CabinetTrustVerifierTests` 67 (6 sandbox and network skips), the
  host parity test among them over 65 signatures, each also with its payload changed; the system-cabinet lane 42; the
  full Core suite 13,665 (1,570 skips) on `c05240099`'s reading code; the App CAB lane 72.
- **Archive.** `cabs-guard-review-evidence-20261202.tar.gz`, 24,990,347 bytes, SHA-256
  `717eb1494297c276a6808418eefed39ad695bbbc9c9acc90fa1645ac1c29e67c`: the outputs, checker reports and commit stamps of
  trust sandbox runs 4 to 10, the four program-experiment runs, the four FAT sandbox runs, the host answers for the
  nested, content and catalog cases, and the review. Builds and the third-party program are left out; the program is
  `libffi-8.dll` of the AWS CLI v2, SHA-256 `EFF52743773EB550FCC6CE3EFC37C85724502233B6B002A35496D828BD7B280A`, signed by
  Python Software Foundation with a DigiCert time stamp. Run 11's outputs are archived separately: `cabs-guard-review-run11-20261202.tar.gz`, 4,531,388 bytes, SHA-256 `ca8830c1a5f5739369c8a624070544b55b9c3a2af1dd600c39665bf35b15c67b`.

## The review as delivered

The text below is the reviewer's, unchanged.

---

# GUARD review: the reworked root guard of the cabinet trust helper (commit c7657d3b5)

Reviewer: independent; did not write the code or the records. Read-only: nothing in the worktree was built, run,
changed or committed, and no Windows Sandbox was started. Line numbers are at `c7657d3b5`; the code at the branch head
(`80482a098`, which adds only records) is identical.

## Scope read

- The commit (`git show c7657d3b5`) and the previous guard (`c7657d3b5^`).
- Code, in full: `src/FileCat.ShellHost/CabinetTrust.RootGuard.cs`, `src/FileCat.ShellHost/CabinetTrust.cs`,
  `src/FileCat.Core/Inspect/ISignatureTrustVerifier.cs`; `src/FileCat.Core/Inspect/CabInspector.cs` (`TrustStatus`);
  `src/FileCat.App/ViewModels/MainViewModel.Archives.cs` (`TestArchives`, `TestSelection`, `IsNestedCabinet`);
  `src/FileCat.Platform.Windows/Shell/RestrictedProcess.cs` (how the helper's token is made, to judge the store opens).
- Spec: `docs/design/cab/EMBEDDED_AND_SIGNATURES.md` §3.3 to §3.5, `docs/design/cab/UI_TEXT.md` (CAB-S-31), the changed
  rows of `docs/design/cab/TESTS.md` and `eng/validation/cab-archive/test-cases.json`.
- Records: `CABS_Q6_SIGNERS_20261202.md`, `CABS_Q3_AUTHROOT_20261202.md`, `CAB_FIXES_VERIFICATION_074_20261202.md`,
  `CABS_FOLLOWUP_074_20261202.md`.
- Tests: `CabinetTrustTests.RootGuard.cs`, `CabinetTrustTests.Parity.cs`, `CabinetTrustVerifierTests.cs` (the real-helper
  cases), `CabSignedFixture.cs`, `CabInspectorTrustTests.cs`, `CabTestUiTests.cs`, `CabSetTests.cs` (V-03 test).
- The lane: `eng/validation/cab-archive/trust-sandbox/` (all four scripts).
- Raw evidence, read only, parsed with a throwaway script outside the worktree: the archive
  `cabs-q6-signers-evidence-20261202.tar.gz` (lane run 3, whose `commit.txt` is `c7657d3b5`: the answers and CAPI2 logs
  of its 14 stages; run Q6-1's host matrix) and `cabs-q3-authroot-evidence-20261202-r5.tar.gz` (the CAPI2 logs of the
  Q-3 runs online, offline, fixed and fixed2, where the real helper checked `sls.cab` and the Features-on-Demand
  cabinet).

Found sound (no finding):

- Interop: `CMSG_CTRL_VERIFY_SIGNATURE_EX_PARA` (32 bytes, signer at 24), the `CMSG_SIGNER_INFO` prefix up to `AuthAttrs`
  (at 104), `CRYPT_ATTRIBUTES`/`CRYPT_ATTRIBUTE`, `CERT_INFO`, `CERT_CHAIN_PARA`; every new P/Invoke
  (`CryptMsgVerifyCountersignatureEncodedEx`, `CryptVerifyTimeStampSignature`, `CryptMemFree`, `CertAddStoreToCollection`,
  `CertOpenStore` for system stores) and constant (19, 27, 28, 5, 11, 0x10000, 0x8000, the HRESULTs and ASN.1 codes of
  `FormatRefusals`). Ownership: every certificate context is freed in a `finally` before its collection store is
  closed; `SignerLookup` closes the collection, then its stores, and closes opened stores when `Open` fails; the token's
  collection is disposed before the token; `CryptVerifyTimeStampSignature`'s outputs are released on success. The only
  nits are an unused `CertContext` (G-09) and outputs not released if that call fails (irrelevant in a one-shot process).
- Fail-closed: opening the message (explicit list), the signer count, a signer's identity, its unsigned attributes,
  every certificate lookup other than `CRYPT_E_NOT_FOUND`, the encoded signer and encrypted digest, the store opens and
  every chain build throw (exit 4). Exceptions: G-05, G-08.
- The decline path builds no chain itself: in all 954 rows of lane run 3, no chain other than the guard's (flags 0x104)
  appears between a row's start and Windows' `WinVerifyTrustStart`, including rows where `TokenError`
  (`CryptVerifyTimeStampSignature`), `SignatureVerifies` and `CountersignatureVerifies` ran. The code's "builds no
  chain" comments hold as observed; the checker does not enforce it (G-07).
- The store opens work in the real helper (low integrity, restricted token): `CabinetTrustVerifierTests`'s
  replaced-path case runs the real helper on a signed fixture and expects CAB-S-06 and CAB-S-05.
- `MainViewModel.TestSelection` is the old loop unchanged; `IsNestedCabinet` adds `Schemes.HiddenData`, whose rows have no
  file-system path (`ItemRef.FileSystemPath` is null off the file system). V-03's set test has the shape V-03 asked for.
- CAB-S-31 with the new reason is 84 characters (maximum 91).

## Findings

### G-01 (High): The guard builds every chain at the current time; Windows builds a time-stamped signer's chain, and the time stamp's own chain, at the time stamp's time

- **Where:** `CabinetTrust.RootGuard.cs` 302-324 (`ChainStatus` passes `pTime` null, 318), 40 (`ChainCall` has no
  time), 164, 186-190, 206; class summary 9-18; `EMBEDDED_AND_SIGNATURES.md` 377-394 ("it builds every chain Windows'
  call builds"); `check_trust_sandbox.py` 44-65 and 88-93 (compares subject and usage only);
  `CABS_FOLLOWUP_074_20261202.md` 27 (answer 1).
- **What:** the CAPI2 logs kept as this commit's own evidence show Windows' chains with a `ValidationTime`:
  - Lane run 3 (`c7657d3b5`), e.g. stage s04, `cs-valid.cab` (asked, Windows 0): Windows' signer chain has flags
    0x80000005 and `ValidationTime` 06:57:45Z, the countersignature's signing time, about six minutes before the call;
    the countersigner's time-stamping chain has the same time. `tok-valid.cab` (s04, s05): the signer's chain and the
    token signer's time-stamping chain at the token's time. The guard's chains carry no `ValidationTime`. In all 954
    rows, every Windows chain with flags 0x80000005 carries a `ValidationTime` and none has
    `CERT_CHAIN_TIMESTAMP_TIME` (0x200).
  - Q-3 archive, `results-online/capi2-2-after-filecat.xml` (also offline, fixed, fixed2): the helper's Windows call
    built the chain of `sls.cab`'s signer "Microsoft Update" with 0x80000005 at 2019-05-09T22:06:05Z (its token's time),
    and the time-stamping chain of "Microsoft Time-Stamp Service" at the same time. Only the Features-on-Demand
    cabinet's signer was built with 0x80000205. In the fixed runs the guard's chain of the same signer, at the current
    time, has error 0x1 (not time valid) where Windows' has 0.
  The CABS follow-up closed its question 1 with "Windows builds a time-stamped signer's chain with
  `CERT_CHAIN_TIMESTAMP_TIME` (0x80000205) ... so the paths agree". That holds for one of the two real cabinets and for
  none of the 39 fixtures. Without 0x200, Windows checks every certificate of the chain, and chooses among candidate
  issuers, at the stamp time; the guard does so at the current time. The two builds are not the same build, which is
  the guard's premise ("same end certificate, store set and usage", the record says; time is not compared anywhere).
- **Failure scenario:** a cabinet time-stamped in 2019 whose message (or the CA store) holds two certificates of the
  signer's issuing CA with the same subject and key: one valid 2014-2024, issued by root X (in Windows' trusted root
  list, not installed on this computer), and its renewal valid 2021-2031, issued by root Y (installed). The guard, now:
  the renewal is the time-valid issuer, the chain ends at Y, no verdict, Windows is asked. Windows, at the 2019 stamp
  time: the renewal is not yet valid, the 2014 certificate is chosen, its issuer X is missing, and with root auto update
  on Windows adds X to AuthRoot: the store write the guard exists to prevent. Renewed and cross-signed CA certificates
  are common, and old time-stamped cabinets (whose signer has expired, as `sls.cab`'s has) are exactly where the
  stamp time is years away. The reverse arrangement (the old certificate under an installed root, the renewal under a
  missing one) makes the guard claim CAB-S-07 or CAB-S-06 for a signature Windows accepts offline. The lane cannot show
  either: every fixture certificate is self-signed and valid from yesterday (`CabSignedFixture.cs` 472-486), every
  stamp is five minutes old (337, 367), and the checker ignores `ValidationTime`.
- **Suggested fix:** give `ChainCall` the validation time and build each chain at the time Windows uses: for a signer
  whose time stamp verifies (a countersignature that verifies and has a signing time; a token that
  `CryptVerifyTimeStampSignature` accepts, which builds no chain), its signer chain and the stamp signer's
  time-stamping chain at the stamp time; until it is known when Windows sets `CERT_CHAIN_TIMESTAMP_TIME` (question 1),
  build both at the stamp time and at the current time and take a verdict when either needs a missing root. Make
  `check_trust_sandbox.py` compare `ValidationTime`, and add fixtures with a stamp years in the past and an
  intermediate issued twice (different test roots, validity windows that make the path depend on the time).

### G-02 (Medium): Windows adds a verified token's certificates to the stores of the signer's chain; the guard does not

- **Where:** `CabinetTrust.RootGuard.cs` 141-143 and 160-164 (the signer's chain uses `lookup`: the message and the
  user's MY, CA, ROOT, TRUST), 195-209 (the token's store is used only for the token signer's chain), 586-623;
  `EMBEDDED_AND_SIGNATURES.md` 384-393.
- **What:** lane run 3, stage s04, `tok-valid.cab`: Windows' signer chain (0x80000005 at the token's time) has
  `AdditionalStore` = {signature, time stamp}, the second being the token's own certificate; the guard's signer chain
  has the message's and the user stores' certificates, not the token's. For tokens that do not verify (s00
  `tok-bad-signature`, `tok-wrong-imprint`, `tok-placeholder`) Windows' signer chain has only the message's
  certificates and the current time. Q-3 archive (`results-fixed2/capi2-5-after-filecat-again.xml`): Windows' chain of
  `sls.cab`'s signer has "Microsoft Time-Stamp PCA 2010" and "Microsoft Time-Stamp Service", the token's certificates,
  in its additional store; the outer message holds only the signer and its CA. So a verified token's certificates take
  part in Windows' path building for the signer, and they are among Windows' provider stores; whether later SignerInfos'
  certificates are looked up there is not observed (question 3). The Q-6 record's CAPI2 summary (107-111) does not
  mention it. A token's certificate bag is outside the token's signature, so anyone can put certificates there.
- **Failure scenario:** (a) answer: a token carrying a cross-certificate of the signer's root (DigiCert's tokens, for
  example, often carry "DigiCert Trusted Root G4" cross-signed by "DigiCert Assured ID Root CA"); with the self-signed
  root missing and the cross-signing root installed, the guard's chain is partial and it claims CERT_E_CHAINING
  (CAB-S-07), while Windows offline completes the path through the token's certificate and accepts. (b) store write, if
  Windows looks up later signers among its provider stores: a second SignerInfo whose certificate is only in the first
  signer's token; the guard finds no certificate and builds nothing, Windows finds and chains it with root auto update
  on. (c) store write, if a token's certificate gives Windows a different path for the signer than the guard's (G-01's
  scenario with the alternative issuer in the token instead of the message).
- **Suggested fix:** when a signer's token verifies, add its certificates (`CryptVerifyTimeStampSignature`'s `phStore`,
  or `token.Store`) to that signer chain's additional store; add them to the lookup for later SignerInfos and treat a
  chain that only the guard builds that way as undecided (RootNotAdded) until a fixture shows what Windows does; make
  the checker compare `AdditionalStore` (by `fileRef`).

### G-03 (Medium): "Only the first countersignature, else the first token" was never observed with two of a kind; the guard chains no other

- **Where:** `CabinetTrust.RootGuard.cs` 229-234 (`Stamp`), 175-213; `EMBEDDED_AND_SIGNATURES.md` 387-388 ("Windows
  looks at no other"); `CABS_Q6_SIGNERS_20261202.md` 13-16; `CabinetTrustTests.Parity.cs` 22-72 (`TrustVariants`).
- **What:** the evidence shows that a countersignature takes precedence over a token (either order, either one failing).
  No fixture, host-matrix row or lane cabinet has two countersignature values (or two countersignature attributes) or
  two tokens: the 79-row host matrix and the 39 variants combine at most one of each kind. `Stamp`'s own unit test
  (`A_signer_s_time_stamp_is_its_first_countersignature_or_else_its_first_token`) asserts the guard's rule, not
  Windows'. Windows' provider data keeps an array of countersigners per signer, so "first only" is not self-evident.
- **Failure scenario:** a signer (root installed) with two countersignature values: the first by a time-stamp
  authority whose root is installed, the second by one under a root of Windows' list that the computer lacks. The guard
  chains only the first and lets Windows be asked; if Windows verifies or chains the second, it adds the root. Unsigned
  attributes can hold any number of values. Likewise for two tokens.
- **Suggested fix:** add fixtures with two countersignatures (each order, the second's root missing in a stage), two
  tokens, and a countersignature attribute with no value followed by one with a value; until observed, build guard
  chains for every countersignature and token signer and treat a missing root on any chain beyond the first as
  undecided (RootNotAdded).

### G-04 (Low): The offline answer ignores chain errors that need no root

- **Where:** `CabinetTrust.RootGuard.cs` 72-76 (`GuardVerdict` is null unless 0x20 or 0x10000), 81, 154-170, 143;
  `DigestMatches` 277-300.
- **What:** each chain is reduced to "needs a missing root" or nothing. When a chain built earlier in Windows' order
  has another error (explicitly distrusted under an installed root, 0x04000000 alone; not valid for the usage; not
  signature valid; expired without a time stamp) and a later chain (a time stamp's, or another signer's) needs a missing
  root, the guard claims the later chain's code. The Q-6 host matrix shows Windows reporting the signer chain's error
  before the time stamp chain's (a valid countersignature or token, no roots installed: 0x800B0109, not 0x80096005),
  so Windows offline would report the earlier error. Error bits other than the root ones on the deciding chain itself
  are also ignored. Separately, `DigestMatches` does not check the inner content type: content that is not
  `SPC_INDIRECT_DATA` gives a claimed TRUST_E_BAD_DIGEST, never observed. No fixture has a chain error other than the
  root ones.
- **Failure scenario:** a signer certificate in the computer's Disallowed store, time-stamped by an authority whose
  root is missing: the guard answers TRUST_E_TIME_STAMP (CAB-S-09, "code 0x80096005") instead of
  TRUST_E_EXPLICIT_DISTRUST (CAB-S-08c, "explicitly distrusted on this computer"). Both are refusals, but the distrust
  is lost, and a signer can hide it by adding any time stamp or second SignerInfo under a missing root.
- **Suggested fix:** decline (RootNotAdded) when an earlier chain has any error bit, or the deciding chain has bits
  other than the root ones, unless Windows' precedence for that combination has been observed; check the inner content
  type before the digest; add fixtures with such chain errors.

### G-05 (Low): Resource failures while reading a time stamp let Windows be asked without that stamp's chains

- **Where:** `CabinetTrust.RootGuard.cs` 356-373 (`Decode` returns null for any failure of `CryptMsgOpenToDecode`,
  `CryptMsgUpdate` or `CertOpenStore`), 400-407 (`CounterSigner` returns 0 for any decode failure), 419-426
  (`HasSigningTime` returns false for any decode failure), 182 and 198.
- **What:** each failure is taken as "Windows cannot read it either and builds no chain", also for E_OUTOFMEMORY or
  CRYPT_E_ASN1_MEMORY. The spec (414-416) says any other failure to read a signer's identity, attributes or certificate
  ends the check unfinished, and V-02 replaced a facility test by an explicit list for this reason. A false
  `HasSigningTime` after a failed second decode makes the guard chain the countersigner for code signing only, while
  Windows, reading it fine, chains it for time stamping.
- **Failure scenario:** an allocation failure in the helper's 1 GiB job while the token is decoded: no token chains,
  the other chains pass, Windows is asked and decodes the token, and chains its signer with root auto update on. Needs
  memory pressure; a file cannot cause it reliably.
- **Suggested fix:** treat only content errors (a list like `FormatRefusals`) as "unreadable" in these three places and
  throw on anything else; when `HasSigningTime` cannot decode, build both usages.

### G-06 (Low): The decline overstates what Windows would do, hides an accepted catalog, and is missing from the §3.4 table

- **Where:** `CabInspector.cs` 218-220, 211-213; `UI_TEXT.md` 372-374; `ISignatureTrustVerifier.cs` 22-28;
  `EMBEDDED_AND_SIGNATURES.md` 405-408 and 476-487; `CabinetTrust.cs` 92-102 and 159.
- **What:** (a) RootNotAdded is returned whenever the undecided chain is partial or ends at an untrusted root; the
  guard cannot tell whether the missing root is one Windows' list names (and a partial chain may lack only an
  intermediate). All 7 declines of lane run 3 were for a self-signed test countersigner that no root program lists:
  Windows would have added nothing and answered 0. The text "Windows would have to add a root certificate to this
  computer" and the doc comment ("and add that root") state as fact what is only possible. (b) With an accepted catalog
  the status is CAB-S-31 alone (intended per `TESTS.md`), while §3.4's table maps any non-zero embedded code with
  catalog 0 to CAB-S-12 and has no row for 0xA0CA0001. (c) A catalog the guard declines or answers for becomes the
  catalog result; for a cabinet without a signature area that shows CAB-S-04, "found no catalog that Windows accepted
  in this check", though Windows was not asked about that catalog.
- **Suggested fix:** word the reason as a possibility (for example "Windows might add a root certificate to this
  computer to check it."); add the 0xA0CA0001 row to §3.4; decide and document the catalog case.

### G-07 (Medium): The lane's coverage check, and the tests that run in CI, cannot see the divergences that matter

- **Where:** `check_trust_sandbox.py` 44-65, 85-93; `bootstrap.ps1` 22-27; `CabinetTrustTests.Parity.cs` 154-155;
  `CabSignedFixture.cs` 472-486, 337, 367; `CabinetTrustTests.RootGuard.cs` 46-51, 78-83;
  `EMBEDDED_AND_SIGNATURES.md` 418-422; `CABS_Q6_SIGNERS_20261202.md` 119-121.
- **What:**
  1. Coverage is "each non-0x104 chain's (subject name, usage) in an asked row is among the 0x104 chains' pairs".
     Not compared: `ValidationTime` (G-01), `AdditionalStore` (G-02), the certificate itself (`fileRef`; two
     certificates with one subject name match), order. The spec and the Q-6 record state more: "same certificate and
     usage", "built by the guard first".
  2. Only asked rows are examined. A chain that the guard's own decline path builds with root auto update on would
     pass. Lane run 3 has none (all 954 rows checked), but nothing enforces it.
  3. No fixture root is in Windows' trusted root list, so FileCat's check cannot change a store in the lane: "no stage
     changed the machine's stores" can only fail because of another process and is no evidence about the guard; and
     only LocalMachine stores are snapshotted.
  4. Fixtures: self-signed end certificates valid from yesterday, stamps five minutes old; no intermediate,
     cross-certificate, renewed CA, real partial chain, old stamp, two stamps of a kind (G-03), signer certificate only
     in a token (G-02), valid stamp with a missing signer certificate, or chain error other than the root ones (G-04).
  5. CI: dropping the system-store lookup (VN-1, the Medium defect this commit fixes) passes every host test; only the
     `SignerStores` constant is asserted (line 48), and §3.7 forbids putting certificates in stores. Mapping a token
     signer's verdict with `GuardVerdict` instead of `StampVerdict` also passes every host test: with no roots installed
     the signer's chain always decides first, and the token case of
     `The_root_guard_builds_the_chains_of_every_signer_and_of_its_time_stamp_with_root_update_off` (78-83) asserts the
     chain list only. Both are caught only by the manual lane.
  6. `Agrees` counts RootNotAdded as agreement with any Windows answer, so a wrong decline is never reported.
- **Failure scenario:** G-01 and G-02 passed 954 lane checks recorded as "every chain Windows built ... had been built
  by the guard first"; a later change that drops `SignerLookup`'s stores or the token's `StampVerdict` passes CI.
- **Suggested fix:** compare `fileRef`, `ValidationTime` and the `AdditionalStore` `fileRef`s; fail any row with a
  non-0x104 chain before `WinVerifyTrustStart`; add the fixtures of item 4; give `SignerLookup` a seam that takes the
  signer stores (an in-memory store in a CI test proves the lookup is used and comes after the message); add a host test
  with a scripted status for the token's signer (as lines 75-76 do for the countersigner); report declines whose
  Windows answer is not 0.

### G-08 (Low): A token without a SignerInfo makes the check "not available"

- **Where:** `CabinetTrust.RootGuard.cs` 202 with 390-393.
- **What:** `token.Signer(both.Handle, 0)` throws when the token has no SignerInfo (`CMSG_SIGNER_CERT_INFO_PARAM`
  fails), so a cabinet whose signer chains to an installed root and whose token is an empty SignedData ends with exit 4:
  CAB-S-31 "FileCat's helper for this check is not available." Safe (Windows is not asked), but a content problem is
  reported as a helper failure, and Windows would have answered with the token's verification error. The outer message
  got this handling in V-01 (`SignerCount`); the token did not.
- **Suggested fix:** read the token's signer count; with none, build no chain (as for a token that cannot be read).

### G-09 (Low): Text that does not match the code or the lane

- `EMBEDDED_AND_SIGNATURES.md` 385-386: "MY, CA, ROOT and TRUST system stores, which include the computer's": the
  current user's MY does not include the computer's MY (the lane put the signer only in the user's My).
- `as-user.ps1` 2-3 and `bootstrap.ps1` 3-4: "medium integrity, as FileCat's trust helper runs": the helper runs at low
  integrity (§3.3, 332); the lane runs the test build at medium integrity.
- `test-cases.json`: renamed tests keep IDs that no longer describe them
  (`...THE-CHAINS-OF-THE-SIGNER-AND-OF-EACH-TIME-STAMP-SIGNER...` for "every signer and of its time stamp";
  `...A-MESSAGE-WITHOUT-A-SIGNER...-KEEPS-THE-DIGEST-FIRST` for a test that checks no digest).
- `CabinetTrust.RootGuard.cs` 677-685: `CertContext` is no longer used.
- The class summary (9-18) and §3.3 say the guard builds "the chains that call would build": see G-01 and G-02.

## Questions

1. When does Windows build a time-stamped signer's chain with `CERT_CHAIN_TIMESTAMP_TIME` (the Features-on-Demand
   cabinet, 0x80000205) and when wholly at the stamp time (`sls.cab` and every lane fixture, 0x80000005)? G-01's fix
   depends on it; until it is known, building at both times is the safe choice.
2. With root auto update on, does Windows' chain engine add a root while it explores a candidate issuer path that it
   then does not select (because another path ends at an installed root)? `GuardVerdict` sees only the selected chain.
   If it does, the guard would also need `CERT_CHAIN_RETURN_LOWER_QUALITY_CONTEXTS` and a verdict on every returned
   context. Test roots cannot show this; it needs a real listed root, as Q-3 had.
3. Does Windows look up a SignerInfo's certificate among a verified token's certificates (an earlier signer's, or its
   own), or in stores other than MY, CA, ROOT and TRUST (the computer's My, TrustedPublisher, AddressBook,
   Disallowed)? The lane has positive cases only; no negative control shows Windows looks nowhere else.
4. For a catalog (`VerifyCatalogs` then `RootGuard`), which usage, time and additional stores do Windows' chains of the
   catalog's signer and its time stamp use? The lane has no catalog stage and no record shows Windows' catalog chains.
5. Countersigners and token signers identified by subject key identifier (CMS version 3): does `CounterSigner`'s
   `PKCS7_SIGNER_INFO` decode accept them, and does Windows find them? Where Windows can and the guard cannot, the
   guard builds nothing and lets Windows be asked.
6. With two signers that have time stamps, what is Windows' order of answers (signer 1's time stamp chain against
   signer 2's chain)? The guard's order (signer 1, its stamp, signer 2, its stamp) was not observed for that case.
7. Is hiding an accepted catalog behind the decline intended (`TESTS.md` says so; §3.4's CAB-S-12 row says otherwise)?
8. Would consulting the cached trusted root list let the helper ask Windows when the undecided chain's missing root is
   not on it (all 7 declines of lane run 3), or is the decline meant to stay unconditional?

## Counts

High 1 (G-01), Medium 3 (G-02, G-03, G-07), Low 5 (G-04, G-05, G-06, G-08, G-09). Total 9. Questions 8.
