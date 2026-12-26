# Follow-up review of the focused verification's dispositions (bb00ffb64), with dispositions (2 December 2026)

Evidence for gate condition G-SIG (d): the follow-up review that plan §10 rule 8 calls for after the
[focused verification of the guard verification's dispositions](CABS_GUARD_REVERIFICATION_67A50B435_20261202.md),
limited to its findings R-01 to R-07 and the changes they required, and how the follow-up's own findings were disposed.
It ends the review cycle of the CAB trust helper.

Reviewed: commits `6ef2d18c4`, `a0b2c7dbe` and `63576e496` and the record committed in `bb00ffb64`, on branch
`codex/cab-archive`, read-only, by an independent reviewer that had not written the code or the records (an AI agent
given the commits, the record and its evidence archive). It found no High, one Medium and five Low findings (F-1 to
F-6); of R-01 to R-07 it found three fixed and pinned, two fixed and pinned in part, one partly fixed and one fixed by
correction; its report is below, unchanged. Dispositions: 2 December 2026, on the same branch, in commit `c0c81d28d` and
in this record. Under rule 8 this follow-up is the last review: each of its findings is fixed, and each fix is shown by
evidence of its own below (every reverted change failing its test, the earlier runs' builds rebuilt byte for byte, the
stamp refusing an unclean checkout), not by another review. No High or Medium finding remains.

## Dispositions

| Finding | Severity | Disposition | Commit | Regression test or evidence |
|---|---|---|---|---|
| F-1: a build stamp does not show that the build was made from the commit it names | Medium | Fixed; the earlier runs' builds checked byte for byte | c0c81d28d | `Write-LaneStamp.ps1 -Mode Build -Project <test project>` now makes the build itself, between two checks that the checkout is clean (tracked and untracked files under `src`, `tests` and `eng`, and the root build files), and then requires every FileCat assembly to carry HEAD's commit in its informational version, as the SDK writes it at the build; otherwise it stamps `clean: false` with the reason and fails, so no lane can cite that build as the commit's (schema `filecat-cab-build-stamp/2`). A run stamp compares the assemblies' hashes and embedded commits with the build stamp. With an untracked file under `tests` the script built, stamped `clean: false` naming the file before and after the build, and failed; the builds of `c0c81d28d` for the lanes below were stamped clean. The earlier runs, whose stamps were of the first form: rebuilding `6ef2d18c4`, `a0b2c7dbe` and `63576e496` in the same checkout gave assemblies identical byte for byte to the hashes that every lane's run stamp recorded at run time (seven lanes: the survey, the full Core suite and the host stage pass on `6ef2d18c4`, the App CAB classes on `a0b2c7dbe`, the trust classes, the host stage pass and the survey on `63576e496`) and to run 15's and FAT run 6's archived builds. A rebuild needs each source in the line-ending form the build compiled: a checkout writes CRLF (`.gitattributes`), the CAB work wrote many sources with LF, and the compiler records each source's SHA-256 in the PDB, whose id sets the assembly's MVID and time stamp (a first rebuild with checkout forms differed only in those identifiers). The two archived builds' PDBs give the forms: every one of their 4,083 sources (2,210 and 1,873) equals the commit's blob as LF or as CRLF, and none is outside the commit. So the runs these records cite for those commits ran clean builds of them. |
| F-2: a sandbox run's stamp gives the launching host's Windows build as the run's | Low | Fixed | c0c81d28d | The sandbox launchers stamp with `-Launcher`: the stamp records the host's build as `launchingHostWindows` and refers to the run's `os.txt`, which the guest writes with its build and revision, for the run's own; host lanes record `windows`, their own. Run 15's and FAT run 6's stamps predate this: their `windows` (26320.10022) is the development host's, and both runs' guests were 26100.10022 (`os.txt`), as the focused verification's record states in its evidence. |
| F-3: run 13's attribution stands though the archive contradicts it | Low | Corrected, and settled from the build copies | this record | The build copies of runs 12 and 13 and FAT run 5 are still on the development host. Each assembly carries the commit checked out at its build: run 12's `8480f36b9` (built 13:26 to 13:32 UTC, before `2887d15ce` was committed at 13:34:06), FAT run 5's `2887d15ce`, run 13's `2887d15ce` (its guard and test assemblies built 13:40:17 to 13:40:31, before `319d2af48` was committed at 13:41:42). Their PDBs record every source they compiled: run 12's 1,873 sources are exactly `2887d15ce`'s (four of them differ from `8480f36b9`), run 13's 1,873 exactly `319d2af48`'s (two differ from `2887d15ce`), FAT run 5's 2,210 exactly `2887d15ce`'s. So runs 12 and 13 were built from the tree that the commits their stamps name then committed, minutes before those commits existed: the stamps name the right sources, and the assemblies' embedded commits lag. The focused verification's account of these anomalies is corrected below. |
| F-4: two statements rest on outputs the archive does not hold | Low | Archived | this record | This record's archive holds the host stage pass on `6ef2d18c4` (stamped clean, its assemblies matching, and rebuilt byte for byte under F-1; 140 cabinets: 119 answered as Windows answered, 15 declined, 6 asked, as on `63576e496`) and the program search: 4,024 certificates of 904 signed programs in the development host's program, program-data and Windows folders (2,638 from the signatures' bags, 1,386 from their time-stamp tokens; for each, the program, the bag, the thumbprint, the subject and the issuer), the script that read them, and the filter for programs whose signature and time-stamp chains both end at DigiCert Trusted Root G4, with no G4 certificate and no certificate issued by DigiCert Assured ID Root CA among them, which finds none. |
| F-5: R-01's store walk is pinned only one level from a bag certificate | Low | Fixed and pinned | c0c81d28d | The end of the store search has an injection point of its own (`store`). `The_signer_store_walk_goes_on_to_issuers_issuers_starts_from_signers_and_stamps_and_shares_the_cap`: an issuing CA that the store holds only as cross-certified by an upper CA, with the upper CA, declines for the upper CA's missing root (two levels); a signer's and a countersigner's certificate found only in the store each lead to a store certificate of their subject cross-certified by the upper CA, whose missing root declines; a bag at the cap may be asked, and the issuing CA found in the store makes one more, so the guard declines; a store search that ends with `E_INVALIDARG` ends the check. Reverting the walk to issuers' issuers, the signer seed, the countersigner seed, the store certificates' share of the cap or the end check each makes it fail. |
| F-6: R-03 is pinned for the copy job only | Low | Fixed and pinned | c0c81d28d | On a cabinet of three folders read without file identities and change tokens, as on FAT32 and exFAT: `Without_a_file_identity_the_copy_job_and_the_tree_comparison_keep_their_listing_while_they_read_and_end_it` (after a copy job, a one-read operation's listing leaves only its own; a comparison by content builds five listings, its three reads sharing one across its depth-first folder listings, and afterwards leaves only the next one) and `Without_a_file_identity_drag_staging_keeps_its_listing_while_it_reads_and_ends_it` (two listings with one made between staging's reads, and afterwards only the next one; skipped when elevated, where staging is refused). Reverting the copy job's `End()`, the comparison's `Lasting` (seven listings for five) or `End()`, or drag staging's `Lasting` (three for two) or `End()` each makes its test fail. |

## The focused verification's findings after this follow-up

- **R-01:** fixed and pinned: F-5's test fails without the walk's second level, its seeds, its share of the cap or its
  end check.
- **R-02:** fixed: a build is stamped as a commit's only when its assemblies carry that commit and the checkout was
  clean around the build (F-1); the sandbox stamps name the launching host's build as such (F-2); the anomalies of runs
  12 and 13 and FAT run 5 are accounted for (F-3); the reruns cited are archived (F-4); and every stamped run of the
  focused verification's dispositions is shown to be a clean build of the commit it names.
- **R-03:** fixed and pinned: F-6's tests fail without each owner's `Lasting` or `End()`.
- **R-04, R-05:** fixed and pinned, as the follow-up found.
- **R-06:** fixed and pinned, now with the store search's end (F-5).
- **R-07:** corrected, as the follow-up found.

## Corrections

The [focused verification record](CABS_GUARD_REVERIFICATION_67A50B435_20261202.md) stands as written at `bb00ffb64`;
where this follow-up found it saying more or other than its evidence, this is what holds:

- R-02 row: of the earlier runs, it is run 12's and run 13's assemblies that carry an earlier commit than their stamps
  name (`8480f36b9` and `2887d15ce`): each was built from the tree just before the named commit was made, and compiled
  exactly that commit's sources (F-3). FAT run 5's assemblies carry its stamp's commit. "From now on builds are made
  from clean commits and stamped" holds from `c0c81d28d`, whose stamp makes the build itself; the stamped runs that
  record cites were checked afterwards by rebuilding (F-1).
- Evidence: the sandbox stamps' `windows` (26320.10022) is the launching host's build; the runs' own is in their
  `os.txt` (F-2).

The [guard verification record](CABS_GUARD_VERIFICATION_4E073E5A0_20261202.md)'s "Run 13 on `319d2af48`" holds for the
sources run 13 compiled, which are exactly `319d2af48`'s, though its assemblies carry `2887d15ce` (F-3).

## Evidence

Every run below is unelevated (medium integrity; each run's integrity file has `S-1-16-8192`) on the development host,
build 26320.10022.

- **Lanes on `c0c81d28d`,** from builds stamped by the new build mode (clean before and after, every FileCat assembly
  carrying `c0c81d28d`), each run stamp matching: `CabinetTrustTests` and `CabinetTrustVerifierTests` 75 (7 skipped:
  the trust sandbox stages, the survey, the system-cabinet lane and the network share), the host parity over 70
  signatures among them; `CabConsumerTests`, `CabInspectorTrustTests`, `CabTextTests` and `CabFatVolumeTests` 63 (4
  skipped: the three FAT volume tests outside the FAT lane, one Linux test). No failure.
- **Pins (F-5, F-6):** ten builds of `c0c81d28d`, each with one change reverted, each running the test that pins it:
  all ten failed; the unchanged build passed them. Five changes are the store walk's in `CabinetTrust.RootGuard.cs`,
  five the read operations' lifetimes in `StreamTransferExecutor.cs`, `TreeCompare.cs` and `DragStaging.cs`.
- **Stamp (F-1):** the refused build's stamp and output, the two clean build stamps and a launcher's run stamp.
- **Rebuilds (F-1):** three attempts, kept in order: with checkout forms (the identifiers of the assemblies whose
  sources the CAB work wrote with LF differed, all other bytes equal), with the changed sources as LF (stopped at its
  second checkout), and with the forms the archived PDBs record (all equal).
- **Build copies (F-3):** the commit, SHA-256 and build time of every FileCat assembly of runs 12, 13 and 15 and FAT
  runs 5 and 6, and the comparison of their PDBs' sources with the commits.
- **Archive.** `cabs-guard-followup-evidence-20261202.tar.gz`, 600,079 bytes, SHA-256
  `36e285cea6aabcd1010c3f0ca90ff380922b18f7ea1f4bd60a30d4d68e43eaf2`, 152 files: the reviewer's report, the stamp,
  rebuild and build-copy checks with their scripts and PDB source lists, the host stage pass on `6ef2d18c4`, the program
  search, the mutation runs and the two lanes. Builds are left out; paths are role-redacted.

## The review as delivered

The text below is the reviewer's, unchanged.

---

# Follow-up review of the dispositions of R-01 to R-07 (bb00ffb64)

Reviewer: independent; did not write the code or the records. Read-only: nothing in the checkout was built, run, changed
or committed, and no Windows Sandbox was started. Scope: how `6ef2d18c4`, `a0b2c7dbe`, `63576e496` and the record
committed in `bb00ffb64` (`docs/validation/cab-archive/CABS_GUARD_REVERIFICATION_67A50B435_20261202.md`, "the record")
dispose R-01 to R-07, and nothing else. Line numbers are at `bb00ffb64` (detached checkout `<checkout>`).

The evidence archive (`cabs-guard-reverification-evidence-20261202.tar.gz`, 4,750,388 bytes, SHA-256
`1a2d6e5c...03eab5`, both as the record states) was extracted to `<evidence>`. For R-02's statements about earlier runs,
the guard verification record's archive (`cabs-guard-verification-evidence-20261202.tar.gz`, SHA-256
`7ba1f7b8...ca7b2b`, as recorded there) was read into `<previous-evidence>`. Both were parsed with throwaway read-only
Python scripts (`python -I`) kept outside the checkout.

## What was done

- Read `git diff 67a50b435..bb00ffb64` and `git show` of the four commits; `CabinetTrust.RootGuard.cs` in full;
  `ArchiveProvider.GetIndex`, `ReleaseIndexes`, the eviction loop, the index's leases and `Dispose`;
  `ArchiveReadOperation`; every place that creates an `ArchiveReadOperation`; `CabInspector.TrustStatus` and every
  consumer of the helper's codes; `Write-LaneStamp.ps1` and both launchers; the changed tests, `TESTS.md` rows and
  `test-cases.json` entries.
- Evidence: recounted run 15 from its answers files and CAPI2 counts and compared it row by row with run 13; recounted
  the host stage pass and compared it row by row with the earlier pass; compared both stamped surveys file by file;
  compared every stamp's assembly hashes across lanes and against the commit times; read the earlier runs' stamps,
  hashes and start times.

Checked and holding (not repeated below):

- Run 15: 1,915 rows, 397 asked, 1,356 same, 162 declined (155 `A0CA0001`, 7 `A0CA0002`), none different; 20 stages
  answered, s18, s22 and s23 skipped with their reasons; 13,472 chain events = 10,256 guard + 3,216 Windows builds; the
  per-stage covered counts sum to 520; no store changed. Row by row against run 13, only the seven s20 rows changed
  (`A0CA0001` to `A0CA0002`), and the 14 extra guard builds are all in s21 (two per catalog: R-01's store-issuer chains).
  In s20 the seven distrust declines have no root-bit chain without the distrust bit; each of the nine others has one.
- Host stage pass on `63576e496`: 119/15/6, none different; against the earlier pass exactly `cs-data` and the two
  stamped-first rows changed.
- Surveys: both 2,538 files, 1,992 chained, 1,985 left to Windows, 7 declined; no answer changed; 4,749 more builds
  (2.38 per chained file), none with root bits; medians 27.8 and 30.6 ms. (Three Windows Update `sls.cab` files were
  re-signed between the two surveys, 9 to 25 builds each, so up to 48 of the 4,749 come from their new signatures rather
  than R-01; "about 2.4" still holds.)
- R-07: five driver declines come from cross-certificates in the bags; `amdgpio3.sys` from its signer's own partial
  chains. The lost-event counts 7, 11 and 5 match the rechecks as the verifier gave them.
- FAT run 6: 3/3 on FAT32 and exFAT, no identity, no change token; its `os.txt` carries UBR 10022. Host lanes: 74 (7
  skips), 13,671 (1,571 skips), 165 (33 skips), all exit 0 at medium integrity; every run stamp matches its build stamp,
  and builds stamped with the same commit have identical hashes across lanes.
- Code: the store lookups free every context on every path (the find loop's `continue`, the cap's `return`, a throw);
  the injection seam is per thread, null in production and touches the last error only when it injects; a lasting
  operation's `End()` runs in a `finally` after its last read in the job, the comparison and drag staging; a released
  index with a member still being read stays open through its lease. No new path asks Windows while a guard chain needs
  a missing root, and no new code is shown as Windows' answer (`A0CA0002` reaches only CAB-S-31 and CAB-S-37).

## Findings

### F-1 (Medium) A build stamp does not show that the build was made from the commit it names

- **Where:** `eng/validation/cab-archive/Write-LaneStamp.ps1` 27-43 (Build mode reads HEAD, its tree and
  `git status --porcelain --untracked-files=no` when the script runs), 31 (`--untracked-files=no`), 46-55 (Run mode
  compares the assemblies only with the build stamp); record 20 (R-02: "From now on builds are made from clean commits
  and stamped") and 45 ("Every run below carries the stamp of R-02: the build's commit, that its checkout was clean").
- **What:**
  - The stamp records the checkout's state when the stamp is written, not when the assemblies were compiled. A build
    compiled from an edited tree on commit X and stamped after the edits are committed as Y reads `commit: Y,
    clean: true`, and every run stamp then reads `assembliesMatchBuildStamp: true`. Nothing compares the commit the SDK
    writes into each FileCat assembly (the record's own explanation of R-02's hash anomalies, line 21) with HEAD, which
    would catch exactly this.
  - Line 31 hides untracked files, but every project compiles all `.cs` files under its folder (no project in the
    repository turns default compile items off), so a build that contains a new, not yet added source or test file is
    stamped clean.
  - This build-then-commit order is how R-02's anomalies arose, and F-3 shows it produced run 13 too. The builds are
    left out of the archive, so no stamp of this record can be checked against the commit its assemblies carry; the
    full Core suite and the survey baseline attributed to `6ef2d18c4`, like every other run, rest on the stamp alone.
- **Failure scenario:** R-02's own. Edit and build on X, commit Y, run `Write-LaneStamp -Mode Build`, run the lanes.
  The stamps say "Y, clean, match"; the record cites Y; the assemblies were compiled from X plus whatever the tree held
  then (a hunk left out of Y, an edit made after the build, a new untracked file), and no stamp shows it.
- **Suggested fix:** in Build mode, read each FileCat assembly's informational version (`...+<sha>`) and fail unless it
  equals HEAD; count untracked files under `src/` and `tests/` (or drop `-uno` and keep scratch folders in
  `.gitignore`); better, write the build stamp from an MSBuild target at the end of the build itself.

### F-2 (Low) A sandbox run's stamp gives the launching host's Windows build as the run's

- **Where:** `Write-LaneStamp.ps1` 56-63 (`windows` from the local registry); `trust-sandbox/Start-TrustSandbox.ps1` 72
  and `fat-sandbox/Start-FatSandbox.ps1` 59 (written on the host before the sandbox starts); record 20 ("the Windows
  build with its revision (the sandbox launchers write it as `run-stamp.json` ...)"); commit message of `6ef2d18c4`
  ("each sandbox run's stamp with the Windows build and revision").
- **What:** `<evidence>/trust-sandbox-r15/run/run-stamp.json` says `"windows": "26320.10022"` (the development host),
  while the run's `run/output/os.txt` says CurrentBuild 26100, UBR 10022; FAT run 6's stamp says 26320.10022 too, its
  `os.txt` 26100 with UBR 10022 (run 14's stamp also says 26320.10022; its guest output is not archived). The record's
  evidence text uses the guest build correctly, but the stamp, which R-02 introduced to bind each run to its Windows
  build, names the wrong one for both sandbox lanes.
- **Failure scenario:** V2-12's build dependence: a later reader takes the trust sandbox's stamp as showing that the
  guard and Windows were compared on build 26320 (the host lanes' build) and concludes that no other build was
  exercised, or cites a sandbox run for 26320 behaviour it never saw.
- **Suggested fix:** in the sandbox launchers, record the field as the launcher's (or leave it out) and have the guest
  bootstrap write the run's own build into the run stamp; let the checker fail when the two disagree in name.

### F-3 (Low) R-02's account of the earlier hash anomalies leaves run 13's attribution standing, which the archive contradicts

- **Where:** record 20-21 ("run 12's and FAT run 5's builds embedded the commit that was checked out when they were
  built ..., which is why their hashes did not follow the hand-written stamps"), 28-41 (corrections: none for run 13);
  `docs/validation/cab-archive/CABS_GUARD_VERIFICATION_4E073E5A0_20261202.md` 31 and 82 ("Run 13 on `319d2af48` (clean;
  ...)"); `<previous-evidence>/fat-sandbox-r5/build-hashes.txt`, `.../fat-sandbox-r5/run/output/bootstrap.log`,
  `.../trust-sandbox-r13/build-hashes.txt`, `.../trust-sandbox-r13/commit.txt`.
- **What:** FAT run 5 and run 13 have the same `FileCat.Core.dll` (`32A0AF6C...`); run 12 has another (`2FC0E82E...`).
  FAT run 5's guest started at 13:41:06Z and its last test ended at 13:41:42.8Z; `319d2af48` was committed at 13:41:42Z
  (`git log`: 14:41:42+01:00). By the record's own account (the SDK writes the checked-out commit into the assemblies),
  FAT run 5's build carries a commit that existed before 13:41:06Z, so run 13's identical build carries the same one:
  run 13, stamped "`319d2af48` (clean except the uncommitted verification record and ledger row)" and cited for V2-11,
  ran a build compiled before `319d2af48` existed. FAT run 5 (stamped `2887d15ce`) can itself only carry `2887d15ce` or
  an earlier commit, so it is run 13, not (or not only) FAT run 5, whose hash does not follow its stamp.
- **Failure scenario:** a gate reader takes run 13 as a clean build of `319d2af48`; it was a build of an uncommitted
  tree. The effect is limited: run 15 on `63576e496` repeats run 13 row by row apart from the seven distrust codes.
- **Suggested fix:** add run 13 to the corrections (a build made before `319d2af48` was committed), and state which
  commit FAT run 5's build carries or that it is not known.

### F-4 (Low) Two statements rest on outputs the archive does not hold

- **Where:** record 20 ("The host stage pass and the survey were rerun from the clean, stamped build of `6ef2d18c4`
  (below)"; "119/15/6 on `6ef2d18c4` and on `63576e496`") and 19 ("the certificates of 904 signed programs of the
  development host gave none").
- **What:** `<evidence>/host-lanes/` holds the survey on `6ef2d18c4` (`r-survey.*`, `guard-survey/survey-6ef2d18c4.txt`)
  but the only host stage pass is `h-hoststage-answers.txt`, stamped `63576e496`; the Evidence section (57-62) also
  lists the pass only on `63576e496`. The 904-program search, the stated reason V2-01's scenario was not staged, has no
  list or output in the archive.
- **Failure scenario:** the kind R-02 was about: a count attributed to a commit with no archived run, and the only
  argument for leaving R-01's requested experiment unrun cannot be checked.
- **Suggested fix:** archive the `6ef2d18c4` host stage pass with its stamp or drop "on `6ef2d18c4`"; archive the
  program search's file list and per-file chain ends, or say it is unarchived.

### F-5 (Low) R-01's store walk is pinned only one level from a bag certificate

- **Where:** `src/FileCat.ShellHost/CabinetTrust.RootGuard.cs` 509-514 (signer and time-stamp seeds), 552-556 (store
  certificates' share of the 64 cap), 558 (`Remember(found, ...)`, the walk to issuers' issuers), 561
  (`EnumerationEnded()` after `CertFindCertificateInStore`, with no `Injected("enumeration")`);
  `tests/FileCat.Platform.Windows.Tests/CabinetTrustTests.RootGuard.cs` 155-190.
- **What:** the one test puts a self-signed CA in the injected store and a certificate it issued in the bag. It still
  passes with the recursion removed, with the signer and time-stamp seeds removed, with store certificates not counted
  toward the cap, or with the end check after the store search removed (R-06's seam injects only into the bag
  enumeration, line 504).
- **Failure scenario:** a later edit drops line 558. A signer's intermediate missing from the bag but held in a CA
  store, whose issuer G4 also has a cross-certificate in a CA store leading to a missing listed root, is chained only
  itself; its own chain reaches the installed G4, and program run A showed the engine returning no lower-quality chain
  for the cross path. Windows is asked with that root reachable on a path it explores, and every test passes. Dropping
  the seeds does the same for a signer or countersigner found only in the signer stores.
- **Suggested fix:** add cases: a two-level store chain (bag certificate, intermediate in the store, its cross-signed
  issuer in the store with a missing root); a signer found only in the store whose issuer is there; enough same-subject
  store certificates to pass the cap; an injected failure for the store search's end.

### F-6 (Low) R-03 is pinned for the copy job only; the comparison's and drag staging's `Lasting`, and every `End()`, are not

- **Where:** `src/FileCat.Core/Compare/TreeCompare.cs` 89 and 238; `src/FileCat.Core/Operations/DragStaging.cs` 55 and
  112; `src/FileCat.Core/Jobs/StreamTransferExecutor.cs` 56-60; `tests/FileCat.Core.Tests/CabConsumerTests.cs` 589-646.
- **What:** before R-03 every `operation:` listing was kept, so a tree comparison and drag staging had V2-02's
  protection without a flag; now it depends on `{ Lasting = true }`, which no test exercises without file identities
  (the CAB tree-comparison tests, 302 and 725, and the drag-staging test, 393, use identities and small cabinets). The
  new test calls `End()` itself; nothing checks that a finished job, comparison or staging ends its operation.
- **Failure scenario:** a later edit drops `{ Lasting = true }` at TreeCompare.cs 89. Comparing by content a cabinet on
  a FAT32 stick whose members in twelve folders share one 8 MiB CAB folder, each folder listing releases the
  comparison's listing, every folder decodes again, and the replay slack ends in CAB-E-REPLAY entries (V2-02's failure)
  with every test passing. Dropping line 59 of StreamTransferExecutor.cs keeps a finished job's listing and decoded
  folder (R-03's failure), also unnoticed.
- **Suggested fix:** run V2-02's twelve-folder cabinet without identities through `TreeCompare.CompareAsync` with
  content criteria and through `DragStaging.Stage`; after the job and the comparison finish, list the cabinet and
  assert `RetainedIndexes`.

## Verdicts per finding of the focused verification

- **R-01:** fixed and pinned in part. The guard looks up the signer stores' possible issuers of bag, signer and
  time-stamp certificates and their issuers, chains them deciding nothing, and counts them toward the cap, as recorded;
  the test fails if the lookup goes, but not if its recursion, seeds, cap share or end check go (F-5). The scenario
  itself remains unstaged, as the record says.
- **R-02:** partly. The host lanes are stamped, the stamps carry hashes and match, FAT's `os.txt` carries the UBR, and
  the earlier host stage pass and survey attributions are corrected; but a stamp cannot show that a build is of its
  commit (F-1), the sandbox stamps name the host's build (F-2), run 13's attribution stands though the archive
  contradicts it (F-3), and one rerun it cites is not archived (F-4).
- **R-03:** fixed and pinned in part. One-read listings go with the next listing and an ended lasting operation's goes
  too (the new test fails without either check); the copy job's flag is pinned by V2-02's test; the comparison's and
  drag staging's flags and every `End()` are not (F-6).
- **R-04:** fixed and pinned. Signature-caused codes give `Unknown`; for a signer's signature the guard declines, for a
  countersignature (Windows' or another) it builds both outcomes' chains; the call-site test fails without either.
- **R-05:** fixed and pinned. Run 15's s20 shows the seven rows with `A0CA0002` and the nine others with a
  non-distrusted missing root.
- **R-06:** fixed and pinned for the five call sites R-06 named (the store search's end, added later by `a0b2c7dbe`,
  is not: F-5).
- **R-07:** fixed (corrected in the record; nothing to pin).

## Counts

High 0. Medium 1 (F-1). Low 5 (F-2 to F-6). Total 6. Verdicts: fixed and pinned 5 (R-04, R-05, R-06; R-01 and R-03 in
part), partly 1 (R-02), fixed by correction 1 (R-07), not fixed 0.
