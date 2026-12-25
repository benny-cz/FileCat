# Focused verification of the guard verification's dispositions (67a50b435), with dispositions (2 December 2026)

Evidence for gate condition G-SIG (d): the independent, focused verification of how the
[guard verification record](CABS_GUARD_VERIFICATION_4E073E5A0_20261202.md) disposed its thirteen findings (V2-01 to
V2-13), what its own findings led to, and the observations that answered them.

Verified: commit `67a50b435` on branch `codex/cab-archive`, read-only, by an independent verifier that had not written the
code or the records (an AI agent given the commit, the record and its evidence archive). It found no High, two Medium and
five Low findings (R-01 to R-07); of the thirteen dispositions it found seven fixed and pinned, two fixed but not pinned
and four partly fixed; its report is below, unchanged. Dispositions: 2 December 2026, on the same branch, in commits
`6ef2d18c4`, `a0b2c7dbe` and `63576e496`, and in this record. Under plan §10 rule 8 this was the follow-up review of the third rework; the fixes of its
findings get one follow-up limited to them, after which any High or Medium finding left is recorded and the review
cycle stops.

## Dispositions

| Finding | Severity | Disposition | Commit | Regression test or evidence |
|---|---|---|---|---|
| R-01: V2-01's CA-store stages had the cross-certificate's issuer installed | Medium | Fixed in the guard; the scenario itself not staged | a0b2c7dbe | The verifier is right: runs B and C had Assured ID installed, so they could not show V2-01's scenario. Staging it needs a program whose signer and time-stamp chains both end at DigiCert Trusted Root G4 and whose bags hold no G4 certificate; the certificates of 904 signed programs of the development host gave none (each either carried a G4 certificate or got its time stamp through Assured ID). So the guard closes the scenario without relying on how the engine treats it: it looks up, in the signer stores (the user's and the computer's Root, Trust, CA and My), every certificate whose subject is the issuer of a bag, signer or time-stamp certificate, and in turn their issuers, and chains each like a bag certificate, deciding nothing; a root missing there keeps Windows from being asked. The engine fetches a missing root of its list for a path it explores (program run A, stage p02: Assured ID, the issuer of a bag's cross-certificate, was added though the self-signed G4 was a candidate in the bags too), which is what this answers. `A_signer_store_certificate_that_may_issue_a_bag_certificate_is_chained_and_its_missing_root_declines`. Cost on the development host's 2,538 surveyed files: no answer changed, about 2.4 more chain builds per signed file (median 30.6 ms per file). Answer 1 of the guard verification record is corrected below. |
| R-02: the host lanes carry no stamps, and two attributions were wrong | Medium | Fixed | 6ef2d18c4 | `eng/validation/cab-archive/Write-LaneStamp.ps1` writes, beside a build, its commit, tree, whether the checkout was clean and the SHA-256 of its FileCat assemblies (`build-stamp.json`), and for a lane run that stamp, the assemblies' hashes at the run and whether they still match it, and the Windows build with its revision (the sandbox launchers write it as `run-stamp.json`, the host lanes' wrappers as `<lane>.stamp.json`); the FAT lane's `os.txt` carries the revision. The host stage pass and the survey were rerun from the clean, stamped build of `6ef2d18c4` (below). The earlier attributions were wrong as the verifier found: the host stage pass recorded for `2887d15ce` ran a build made before its countersignature change (116/18/6 there; 119/15/6 on `6ef2d18c4` and on `63576e496`, the two fewer declines being the stamped-first cabinets
that `319d2af48` answers), the survey recorded for `8480f36b9` ran a build made before that commit's survey format, and run 12's and FAT run 5's builds embedded the commit that was checked out when they were built (the SDK stamps it into the assemblies), which is why their hashes did not follow the hand-written stamps. From now on builds are made from clean commits and stamped. |
| R-03: V2-02's rule kept the listings of ended operations | Low | Fixed | 6ef2d18c4 | A read operation can be lasting (`ArchiveReadOperation.Lasting`: the copy job, the tree comparison, drag staging) and ends when its owner finishes (`End()`); only a lasting operation that has not ended keeps its listing across other listings of the file. `Without_a_file_identity_only_a_lasting_operation_that_has_not_ended_keeps_its_listing`: eight one-read operations leave one listing, not eight; a lasting operation's listing is kept and reused, and goes once it ended. V2-02's test now reads in a lasting operation. |
| R-04: V2-05's throw let signature content end the check | Low | Fixed | 6ef2d18c4 | A verification has three outcomes (`CabinetTrust.Verification`): the codes of a signature that does not verify; a lack of memory or a provider's failure, which ends the check; any other code (such as `CRYPT_E_UNKNOWN_ALGO` or `NTE_BAD_ALGID`, which the signature's own bytes cause), whose outcome is not known: the guard declines for a signer's signature and builds both outcomes' chains, deciding nothing, for a countersignature, Windows' or another. `Only_a_bad_signature_counts_as_a_signature_that_does_not_verify`, and the call-site test of R-06. |
| R-05: distrust declines without a missing root said Windows might add a root | Low | Fixed | 6ef2d18c4 | Where the helper declines and every chain that needs a root is distrusted, it answers 0xA0CA0002 (`SignatureTrustAnswer.DistrustedNotChecked`), shown as CAB-S-31 "Present, not checked: a certificate of the signature is distrusted on this computer." or CAB-S-37 with "a certificate of its signature is distrusted on this computer."; a decline with any other chain that needs a root keeps "Windows might add a root". Chain walk cases (nested signatures included), `A_check_the_helper_declined_for_a_distrusted_certificate_says_so`, `CabTextTests`. Run 15's stage s20: the seven declines the verifier listed (`nested.cab` and its variants, `nested-data`, `no-signer.cab`) now carry 0xA0CA0002; the nine others there have a root missing besides and keep 0xA0CA0001. |
| R-06: the call sites of V2-05 and V2-13 were not pinned | Low | Fixed | 6ef2d18c4 | `CabinetTrust.InjectedFailure` (per thread) fails each native check where the guard makes it, through the same call the native result takes: `Each_native_check_s_failure_is_handled_where_the_guard_makes_the_check` asserts the outcome at the signature, countersignature, token, digest and enumeration call sites for a code from each list. |
| R-07: two statements the archive contradicts | Low | Corrected | this record | Runs 9, 10 and 11 lost the last events of 7, 11 and 5 stages (not three to six); five of the survey's six driver declines come from kernel-mode cross-certificates in the bags, the sixth (`amdgpio3.sys`) from its signer's own chains, which end at a private CA not installed here. |

## Corrections to the guard verification record

The [guard verification record](CABS_GUARD_VERIFICATION_4E073E5A0_20261202.md) stands as written at `67a50b435`; where
this verification found it saying more than its evidence, this is what holds:

- Answer 1: the CA-store stages of runs B and C had DigiCert Assured ID Root CA installed, so they could not show V2-01's
  scenario (R-01 above for what was then run).
- V2-07 row and answer 4: declines with distrusted chains only remained (seven in run 13's stage s20); they now get
  their own code and reason (R-05).
- Answer 3: the lost events were of 7, 11 and 5 stages of runs 9, 10 and 11.
- V2-08 row: five of the six driver declines come from cross-certificates in the bags; the sixth from the signer's own
  chains.
- Evidence and answer 7: the host lanes carried no commit, hashes or Windows build; the host stage pass and the survey
  did not run the commits they were recorded against (R-02). Their reruns from a stamped build are below.

## Evidence

Every run below carries the stamp of R-02: the build's commit, that its checkout was clean, and its assemblies' hashes
matching the build stamp at run time.

- **Trust sandbox lane.** Run 15 on `63576e496`, guest build 26100.10022: the checker passed with every completeness
  check: 20 stages answered and the three expected skipped with their reasons, 1,915 rows (397 asked, 1,356 answered as
  Windows answered, 162 declined: 155 for a missing root, 7 for distrust), none different; all 520 chains Windows built
  for the cabinets and catalogs it was asked about covered by the guard's builds (10,256 guard builds, the store-issuer
  chains of R-01 among them, 3,216 of Windows'); no store changed. Run 14 on `a0b2c7dbe` was stopped during its first
  stages: its stage test would have taken 0xA0CA0002 for an answer unlike Windows' (fixed in `63576e496`); it is no
  evidence.
- **FAT sandbox.** Run 6 with the Core tests of `a0b2c7dbe` (no Core source changes after it), guest build 26100.10022:
  FAT32 and exFAT each 3/3 `CabFatVolumeTests`, no file identity and no change token.
- **Host lanes, unelevated, build 26320.10022.** On `63576e496`: `CabinetTrustTests` and `CabinetTrustVerifierTests` 74
  (7 lane and network skips), the host parity over 70 signatures among them; the host stage pass over 140 cabinets: 119
  answered as Windows answered, 15 declined, 6 asked, none different; the survey of 2,538 files: 1,992 chained, 1,985
  left to Windows, 7 declined, median 30.6 ms. Compared with the stamped survey on `6ef2d18c4` (before R-01's store
  chains): no answer changed, 4,749 more chain builds. On `6ef2d18c4`: the full Core suite 13,671 (1,571 skips, no
  failure); its Core sources are those of `63576e496`. On `a0b2c7dbe`: the App CAB classes 165 (33 skips).
- **Archive.** `cabs-guard-reverification-evidence-20261202.tar.gz`, 4,750,388 bytes, SHA-256
  `1a2d6e5c2d6ad16d7859390f74f4863caf9f2ddd5b11acfa17baca10de03eab5`: run 15 (outputs, inputs, checker report, run
  stamp), run 14's stamp and why it stopped, FAT run 6, the host lanes' outputs and stamps, both stamped surveys and the
  verifier's report. Builds are left out.

## The verification as delivered

The text below is the verifier's, unchanged.

---

# Focused verification of the guard verification's dispositions (67a50b435)

Reviewer: independent; did not write the code or the records. Read-only: nothing in the checkout was built, run, changed
or committed, and no Windows Sandbox was started. Line numbers are at `67a50b435` (detached checkout `<checkout>`). The
evidence archive (10,015,142 bytes, SHA-256 `7ba1f7b8...ca7b2b`, both as the record states) was extracted to a folder of
the reviewer's own (`<evidence>`) and parsed with throwaway read-only Python scripts (`python -I`) kept outside the
checkout.

## What was done

- Read `git show` of `8480f36b9`, `2887d15ce`, `319d2af48` and `67a50b435`, and the diff `4e073e5a0..67a50b435`;
  `CabinetTrust.RootGuard.cs` in full; in `ArchiveProvider.cs` `GetIndex`, `ReleaseIndexes`, the cache eviction, the
  witness and its stamps, `VerifyHeld`, `VerifyVolumePaths`; `CabReader`'s folder cache, `ArchiveReadOperation`, the
  helper's exit path (`CabinetTrust.Serve`), CAB-S-31 in `CabInspector`; every changed test, the inventory rows, the
  TESTS.md rows, section 3.3, and the trust and FAT lane scripts.
- Evidence: recounted runs 12 and 13 from their answers files and CAPI2 logs (rows and classes per stage, guard and
  Windows builds by flag, start and end pairing, a `WinVerifyTrust` event in every row's window); ran a copy of the lane
  checker over runs 12, 13 and A to C (output identical to the archived reports); applied the checker's `covers` rule to
  every row, not only asked rows; compared run 12 with run 13, and the host stage pass with stage s00 of both, row by
  row; diffed every store snapshot of runs A to C; recounted the rechecks of runs 9 to 11, FAT run 5, the host-lane
  outputs and the guard survey.

Checked and holding (not repeated below): run 13's 1,915 rows (397 asked, 1,356 same, 162 declined, none different), 520
covered Windows builds, 10,242 guard and 3,216 Windows builds, complete logs, no store change; run 12's 180 declines,
the 18 more being exactly the stamped-first rows; every one of the 3,216 Windows builds of runs 12 and 13 is matched by
a guard build in asked, same and declined rows alike; runs A to C: no guard-only stage changed a store or called
`WinVerifyTrust`, the CA-store stages changed none, p01 and p02 added G4 and then Assured ID; the rechecks' 17, 23 and
12 failures; run 11's 1,785 rows (355/1,290/140) and 12,588 builds, run 10's 355/1,286/144; the survey's 2,538 files,
1,992 chained, 7 declined, 644 cabinets, bags of 2 to 14, 35 and 122 ms; FAT run 5's 3/3 on both file systems with no
identity and no token; host counts 72 (7 skips), 13,669 (1,571 skips), 165 (33 skips).

## Findings

### R-01 (Medium) V2-01's CA-store stages cannot show the add of V2-01's scenario; answer 1 says it was observed

- **Where:** record 21 (V2-01, "Measured") and 37-40 (answer 1, "Both observed now"); `EMBEDDED_AND_SIGNATURES.md`
  432-438; `eng/validation/cab-archive/trust-sandbox/bootstrap.ps1` 158-165 (the CA stages install every given root);
  `<evidence>/v201-run-b` and `v201-run-c`, `run/output/bootstrap.log` and `answers-*.txt`.
- **What:**
  - In runs B and C the only CA-store stages (g02, p00) put DigiCert Assured ID Root CA into Root together with G4's
    cross-certificate issued by Assured ID in the CA stores (run C: and the self-signed G4). There the cross-certificate
    leads to an installed root. V2-01's scenario is the reverse: G4 installed, Assured ID missing, the cross-certificate
    in a CA store, so that a path the engine does not select reaches a missing listed root. No stage of A, B or C had
    that configuration: the CA certificates are removed at the end of p00, and G4 is a trusted root only from p01 on,
    after Windows added it.
  - The program of B and C cannot isolate that scenario either: its time stamp chains to Assured ID (DigiCert SHA2
    Assured ID Timestamping CA; the time-stamp chains are 0x10000 in g03 and p02), so with Assured ID missing the guard
    declines on a deciding chain whatever the CA store holds.
  - The same runs show the mechanism the scenario needs: in p01 and p02 of B and C, Windows added G4 and then Assured
    ID with the network off although neither root's certificate was in any bag or store at the time (it met them as
    issuers of bag certificates on deciding chains, where the guard declined). That the engine adds a listed root it
    knows only as an issuer is observed; whether it does so for an issuer met only through a CA-store certificate on a
    path it does not select is not.
  - Section 3.3 states the measured configuration correctly. Answer 1 and the "Measured" disposition do not, and
    "the one such source it could" understates the harness, which takes any `-ProgramRoots` and `-ProgramCAs`.
- **Failure scenario:** V2-01's own. A cabinet whose signer and time-stamp chains end at DigiCert Trusted Root G4
  (installed), with no G4 certificate in its bags, on a computer whose CA store holds G4's cross-certificate by DigiCert
  Assured ID Root CA (missing, in Windows' list). Every guard chain reaches G4, so Windows is asked; if the engine
  treats the store's cross-certificate as it treated the token's in run A's p02, it adds Assured ID to AuthRoot.
- **Suggested fix:** run the program experiment with `-ProgramRoots` the self-signed G4 and `-ProgramCAs` the
  cross-certificate, for a program whose signer and time-stamp chains both end at G4 and whose bags hold no G4
  certificate, the guard-only stage first. Until then, answer 1 should say that configuration was not run, and V2-01
  stays partly open.

### R-02 (Medium) The host lanes carry no receipts, and the archive contradicts the commits recorded for two of them

- **Where:** record 32 (V2-12: "Every lane output carries the Windows build (`os.txt`)", the host lanes on "build
  26320.10022"), 33 (V2-13: "every lane run records its commit and the SHA-256 of the test build's assemblies"), 53-54
  (answer 7: "the console outputs of each lane, with the commit and the build's hashes"), 92-98 (FAT run 5 and the host
  lanes "on `319d2af48`", "on `2887d15ce`", "on `8480f36b9`"); `<evidence>/host-lanes/`, `<evidence>/guard-survey/`,
  the `commit.txt` and `build-hashes.txt` of the sandbox runs.
- **What:**
  - `host-lanes/` holds console outputs, exit codes and integrity levels only: no commit, no assembly hash, and no
    statement of the Windows build. No lane script writes a commit or hashes; the sandbox runs' stamps are written by
    hand.
  - The host stage pass (`v2-hoststage2-answers.txt`) ran from 13:30:44Z to 13:30:47Z; `2887d15ce` was committed at
    13:34:06Z (14:34:06 +01:00). Its guard declined `cs-data.cab` (0xA0CA0001; Windows 0x80096003). At `2887d15ce`, as
    now, `SignatureAnswer` answers that cabinet `TRUST_E_COUNTER_SIGNER` (`CabinetTrust.RootGuard.cs` 742), and run 12
    on `2887d15ce` answered it as Windows did in every stage lacking the roots. Row by row the host stage pass equals
    stage s00 of run 12 except that row. It therefore ran an uncommitted predecessor of `2887d15ce`; on `2887d15ce` it
    would read 117 same, 17 declined, 6 asked, not the recorded 116/18/6.
  - The 2,538-file survey (`survey.txt`) records three fields per chain build (flags, usage, status). The survey test
    at `8480f36b9` and later writes four, ending with the certificate's name, as the 7-file re-survey
    (`declined-survey.txt`) does. So `survey.txt` was not written by `8480f36b9`'s survey test, contrary to "the guard
    survey on `8480f36b9`", and which guard code gave its 1,985 "asked" answers is not recorded.
  - The sandbox hashes do not tie runs to commits: `FileCat.Core.dll` is `2FC0E82E...` in run 12 (stamped `2887d15ce`,
    "clean") but `32A0AF6C...` in FAT run 5 (stamped `2887d15ce`) and in run 13 (stamped `319d2af48`), though no
    FileCat.Core source changes from `4e073e5a0` to `67a50b435`, and FAT run 5 started at 13:41:06Z, before `319d2af48`
    was committed (13:41:42Z). Two builds stamped alike differ and two stamped differently are equal; nothing records
    how, or from which tree, each build was made.
  - FAT run 5's `os.txt` reads only "Microsoft Windows NT 10.0.26100.0"; UBR 10022 is not in it.
  - Runs 12 and 13 do support, on build 26100, the guard behaviour the host lanes are cited for (`cs-data`,
    `nested-data`, `tok-data`, the digest code). What the archive does not support is the evidence on the development
    host's build, and the commit attributions.
- **Failure scenario:** a later change regresses the guard on another Windows build; a host lane run from an
  uncommitted tree passes, is recorded against the commit, and the gate cites it. This record already did so once: the
  host stage pass it records for `2887d15ce` is a build whose guard answered `cs-data.cab` otherwise.
- **Suggested fix:** have every lane, the host lanes included, write HEAD, `git status --porcelain`, the assembly
  hashes and the OS build with its UBR itself at run time, from a build with a recorded configuration; rerun the host
  stage pass and the survey on the commits they are recorded against, or correct the attributions and counts; correct
  answer 7 and the V2-12 and V2-13 rows.

### R-03 (Low) V2-02's keep rule keeps the listings of ended operations, each with its decoded CAB folder

- **Where:** `src/FileCat.Archives/ArchiveProvider.cs` 384-389 (a listing keyed by its operation's `ScopeKey`), 410-415
  (every `operation:` listing of the same path, length, time and session is kept), 502-512 (released only by eviction
  past eight listings or past 256 MiB of `EstimatedBytes`, which count index nodes only, 853-857);
  `src/FileCat.Core/Content/ArchiveReadOperation.cs` 26 (a new key per operation; an operation has no end);
  `QuickViewPane.cs` 268 and 470, `ViewerWindow.cs` 1544 and 2625, `ComparisonIo.cs` 48 (a new operation per read);
  `CabReader.cs` 14, 181, 207, 302-311 (a reader keeps its decoded folder, up to 16 MiB, until another folder or its
  disposal); record 22 ("a listing that a read operation still uses").
- **What:** nothing tracks whether an operation is still reading. Without file identities (FAT32, exFAT) every
  operation's listing survives every later listing of the file, although no later read can reuse it: its key belongs to
  an operation that has ended. At `4e073e5a0` the next listing released it.
- **Failure scenario:** on a FAT32 stick, with Quick View on, the user steps through eight members of a cabinet whose
  members share one 12 MiB MSZIP folder. Each preview is an operation of its own, builds a listing and a reader, and
  decodes the folder into that reader's cache. All eight stay, about 96 MiB of decoded copies and two open handles
  each, until later listings push them out of the eight-entry cache; the listings of archives opened before, kept "for
  going back into them" (503-506), are evicted first. Derived from the code; not run.
- **Suggested fix:** end an operation's listings when the operation ends (a disposable `ArchiveReadOperation` whose
  owners end it), or keep only listings of reads still in progress, or let the job's operation hold its listing, as
  the earlier report suggested.

### R-04 (Low) V2-05's throw lets signature content end the check, also for a countersignature Windows never verifies

- **Where:** `src/FileCat.ShellHost/CabinetTrust.RootGuard.cs` 160-175 (`SignatureRefusals`, `Verified`: any code
  outside these and the format refusals throws), 1056 and 1068-1069 (both verifications wrapped), 620-645 and
  1312-1314 (every other countersignature of a signer is verified too, with `windows: false`), 245 and 721-747
  (`SignatureAnswer` verifies every signer's signature in every check); `CabinetTrust.cs` 25-35 (a `Win32Exception`
  ends the helper with exit 4, "not available", the catalog result with it).
- **What:** Microsoft documents `CRYPT_E_UNKNOWN_ALGO` (0x80091002) among the common failures of `CryptMsgControl` and
  lists `CryptVerifySignature` among the functions whose errors it may pass on; neither that code nor
  `CryptVerifySignature`'s `NTE_BAD_ALGID` is in either list. Such failures follow from the signature's bytes (an
  algorithm identifier crypt32 does not know), so Windows meets the same failure and still answers. At `4e073e5a0` such a failure counted as "does not verify": the guard's offline answer where a root was
  missing, Windows' answer where none was. Now the check ends. (`TokenVerification` keeps its throw for memory failures
  only.)
- **Failure scenario:** a signed cabinet whose first countersignature is valid and whose second, which Windows does not
  check (G-03, stage s14), names a signature algorithm crypt32 does not know, its certificate in the bag. Every chain
  reaches an installed root. At `4e073e5a0` Windows was asked and its answer shown; now
  `CryptMsgVerifyCountersignatureEncodedEx` fails, `Verified` throws, and FileCat says its helper is not available, for
  the cabinet's catalogs too: a way for a signer to hide a refusal (V2-06's concern). Derived from the code and
  Microsoft's documented failures; not run.
- **Suggested fix:** throw only for memory and provider failures, as `ResourceFailures` does for tokens; for other
  codes decline (`RootNotAdded`) where the outcome selects the chains Windows builds, and for a countersignature
  Windows does not check build both outcomes' chains, deciding nothing.

### R-05 (Low) Distrust declines without a missing root remain and still say Windows might add a root; the record says none remain

- **Where:** record 27 (V2-07: "The declines that remain have a root missing besides, so CAB-S-31's 'might add a root'
  stays true for them") and 46-48 (answer 4); `CabinetTrust.RootGuard.cs` 371-374 (walked nested signatures decline),
  427-448 (a bag certificate's 0x04000024 counts as a missing root), 463-479; `CabInspector.cs` 222-223 (CAB-S-31);
  `<evidence>/trust-sandbox-r13/run/output/answers-s20-root-signer-user-disallowed.txt`.
- **What:** in run 13's stage s20, 7 of the 16 declines have no chain with a root bit other than distrusted ones (all
  0x04000024): `nested.cab` (Windows 0x800B0111), `nested-changed`, `nested-wrong-digest`,
  `nested-wrong-digest-changed` (0x80096010), `nested-data`, `nested-data-changed` (0x80091004) and `no-signer.cab`
  (0x800B0100). No root is missing there, yet CAB-S-31 says "Windows might add a root certificate to this computer to
  check it." Of run 11's 18 cabinets that Windows answered 0x800B0111, `nested.cab` is still declined.
- **Failure scenario:** a dual-signed cabinet (with a nested signature) whose signer's certificate the user or an
  administrator put in a Disallowed store under an installed root. Windows answers `TRUST_E_EXPLICIT_DISTRUST` (run 13,
  s20, `nested.cab`); FileCat shows "Present, not checked: Windows might add a root certificate to this computer to
  check it.", hiding the distrust behind a reason that is false.
- **Suggested fix:** where every chain with root bits is distrusted (`Distrusted`), decline with a reason of its own,
  or answer 0x800B0111 where run 13 observed it; correct the V2-07 row and answer 4.

### R-06 (Low) The call sites of the V2-05 and V2-13 code are not pinned

- **Where:** `CabinetTrust.RootGuard.cs` 1056 and 1068-1069 (`Verified(...)`), 444 (`EnumerationEnded()`), 743-744
  (`IsObservedTokenFailure`), 781 (`DigestFailure`); `tests/FileCat.Platform.Windows.Tests/CabinetTrustTests.RootGuard.cs`
  837 and 865.
- **What:** `Only_a_bad_signature_counts_as_a_signature_that_does_not_verify` calls `Verified` and `EnumerationEnded`
  directly with a set last error; `Only_answers_Windows_was_seen_to_give_before_the_chains_are_given` calls
  `IsObservedTokenFailure` and `DigestFailure` directly, and its cabinet case (`cs-data`, 0x80096003) answers the same
  at `4e073e5a0`. No fixture makes a verification, an enumeration, a token check or the digest check fail with a code
  outside the lists, so reverting any of the five call sites fails no test. (`SetLastError` on
  `CertEnumCertificatesInStore` is pinned indirectly: without it every bag walk would read a stale code.)
- **Failure scenario:** a later edit drops `Verified(...)` from `SignatureVerifies`, or the observed-code check from
  `SignatureAnswer`; V2-05 or V2-13 reverts silently and every registered test still passes.
- **Suggested fix:** inject the native verification, token and digest calls as `ChainCall` is injected, and assert the
  outcome at each call site for one code inside and one outside each list.

### R-07 (Low) Two statements the archive contradicts

- **Where:** record 44-45 (answer 3) and 28 (V2-08); `<evidence>/rechecks/`, `<evidence>/guard-survey/declined-survey.txt`.
- **What:**
  - Answer 3: "runs 9 to 11 lost the last chain or `WinVerifyTrust` events of three to six stages each". The rechecks
    show lost last events in 7 stages of run 9 (s01, s04, s05, s06, s13, s14, s19), 11 of run 10 (s00, s03, s07 to
    s13, s15, s16) and 5 of run 11 (s06, s10, s16, s19, s20); the extra end events of run 9's s15 and run 10's s13 are
    the previous stage's late ones.
  - V2-08: "Six declines are drivers whose bags carry the kernel-mode cross-certificates". Five do (partial chains of
    bag certificates named VeriSign Class 3 Public Primary Certification Authority - G5, DigiCert Assured ID Root CA or
    GlobalSign Root CA). `amdgpio3.sys`'s bag holds none of them: its signer's own deciding chains are partial (0x10000,
    0x10001, under the private AMD PVP Certificate Authority v1), so it declines without the bag rule.
- **Failure scenario:** a gate reader takes the old runs' loss as smaller than it was, and counts a deciding-chain
  decline as a cost of the bag rule.
- **Suggested fix:** correct both statements.

## Verdicts per finding of the guard verification

- **V2-01:** partly. The guard alone now runs before every configuration, with every flag it adds, and changed no
  store; section 3.3 says what the guard sees. The CA-store stages had the cross-certificate's issuer installed, so
  V2-01's scenario is unmeasured (R-01).
- **V2-02:** fixed and pinned. Without the keep rule the test's listing count fails, and the copy job would fail
  CAB-E-REPLAY at its eleventh folder. New defect: R-03.
- **V2-03:** fixed, not pinned. The bootstrap waits for complete logs and records counts; the checker fails a missing or
  eventless log, unpaired events, an incomplete save, a row without its `WinVerifyTrust`, an asked row without Windows'
  chains, and an unexpected skip; the FAT lane fails on a failing test run. A copy of the checker reproduces the
  rechecks' failures of runs 9 to 11 and passes runs 12 and 13; no test runs the checker.
- **V2-04:** fixed and pinned (two of the three new chain-walk cases fail with the old rule).
- **V2-05:** fixed, not pinned (the helpers are tested, their call sites are not: R-06). The throw also catches
  content-determined failures (R-04).
- **V2-06:** fixed and pinned (the host parity's `nested-data` and `tok-data` fail without the type check or without
  walking undecodable values; runs 12 and 13 show `CRYPT_E_INVALID_MSG_TYPE` as recorded).
- **V2-07:** partly. A distrusted first signer gets 0x800B0111 (19 of run 13's 20 such s20 rows; pinned by the
  chain-walk cases), but 7 distrust declines with no missing root keep the root-add reason (R-05).
- **V2-08:** fixed and pinned (the cap test). The survey's counts reproduce, but its output is not `8480f36b9`'s test's
  (R-02) and one decline's cause is misdescribed (R-07).
- **V2-09:** fixed and pinned (the identity test publishes the rows without the fix). FAT run 5 passes the 7z and RAR
  test on both file systems, which pins GN-6 there, not V2-09.
- **V2-10:** fixed and pinned (the in-place rewrite case fails without the ends check; the renamed-away case passes
  either way, as described). The limit is stated, though "a cabinet's header and tables" holds only for tables within
  the first 4 KiB.
- **V2-11:** fixed and pinned (run 12 observed the order; run 13 answers the 18 stamped-first rows as Windows did; the
  walk-order assertion and the new cases fail if the interim decline returns).
- **V2-12:** partly. The build-dependent token declines (pinned by the renamed test), but the Windows build is recorded
  only in the sandbox lanes (FAT run 5 without its UBR), not in the host lanes, and no other build ran (R-02).
- **V2-13:** partly. The run 10 and 11 corrections reproduce from the rechecks, the stale texts are fixed, and the
  answers before the chains are narrowed (call sites unpinned, R-06); "every lane run records its commit and ...
  hashes" does not hold for the host lanes, and two host-lane attributions are contradicted (R-02).

## The eight questions

1. Not answered as recorded: the CA-store stages had the cross-certificate's issuer installed (R-01). The guard-only
   stages are as recorded.
2. Accurate: the copy job's path is a test without identities, and FAT run 5 passed its three tests on FAT32 and exFAT
   (exit 0 each), with no identity and no change token.
3. Partly: the loss is real and the checker now catches it, but the stage counts are 7, 11 and 5 (R-07). The largest
   CAPI2 export of runs 12 and 13 is 8,963,570 bytes (8.55 MiB), consistent with "8.6 MB".
4. Partly: R-05.
5. The numbers reproduce from `survey.txt`; its provenance as `8480f36b9`'s survey does not (R-02).
6. Partly: every sandbox run's `os.txt` shows build 26100, with UBR 10022 except FAT run 5; the host parity's build is
   not recorded (R-02).
7. Not accurate: the host outputs carry no commit and no hashes (R-02).
8. A decision, consistent with the code: an unsettled token declines whatever the chains.

## Counts

High 0. Medium 2 (R-01, R-02). Low 5 (R-03 to R-07). Total 7. Verdicts: fixed and pinned 7 (V2-02, V2-04, V2-06,
V2-08 to V2-11), fixed, not pinned 2 (V2-03, V2-05), partly 4 (V2-01, V2-07, V2-12, V2-13), not fixed 0.
