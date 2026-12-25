# CAB candidate 2c65: the ZIP fuzz oracle finding, main merged, and the requalification (4 December 2026)

Candidate `2c65dedc916bbd73bdcdcdd8e43b9194d5341519` (tree `77313409aea5bceab4e233a3928fe25f3f7e2467`) supersedes
candidate e5e4 (`e5e4a4f476d8cf620c65c4773e82c294ecf016a7`, [record](CAB_CANDIDATE_E5E4_20261203.md)). It changes the
`zip-archives` fuzz oracle (test tooling, not product code) and merges main `83d6c571d`. Every lane runs again on 2c65.
The one exception is the Linux long campaign of the fuzz families whose build inputs did not change in a way their
targets can reach: their e5e4 transports are carried over by `verify_fuzz_candidate_transport.py campaign-mixed`, which
binds each one to the exact Git diff of the fuzz build inputs and to a target-specific declaration that an independent
review checks (section 4). The `zip-archives` family runs again on 2c65.

## 1. The finding

`zip-archives-long-e5e4-1` and `-2` stopped at 15:20:33 and 15:48:03 UTC (627 and 1,616 CPU-seconds) on the writer
oracle: "Writer oracle: the fresh verifier rejected a stage the real writer completed: UnsupportedFeature". Their seals
were refused, as for any run with a crash unit.

Both crash inputs reproduce. The smaller case is mode 2 at level 3 (stored): a 90-byte member becomes a 236-byte ZIP.
The stored payload holds an end-of-central-directory signature at offset 124, and that record's comment-length field
(offset 144) reads the low half of the signed data descriptor's compressed size, 90, which is exactly the distance from
the record to the end of the file minus 22. The ZIP therefore has two possible end records (the real one is at 214).
The strict catalog refuses such a ZIP ("The ZIP has more than one possible end record.", a row of the
[ZIP worker profile](../archive-writing/ZIP_WORKER_PROFILE_DESIGN.md)), so fresh verification refused the writer's own
stage and nothing was published: the product did what the profile requires. The oracle called that refusal a writer
failure. Only crafted member content does this; the profile leaves the writer no layout that avoids it (no padding
extra fields, and the archive comment is the user's), and a worker refusal carries a reason code with a fixed parent
text, so the user sees the operation refused.

The same oracle failure appears in an earlier legacy campaign on the same guest (`zip-archives-2faa-3` and `-6`,
1 and 2 December), where it was not recorded. The other e5e4 zip runs (`-3`, `-4`, `-5`) were stopped at 17:22:05 UTC,
since the family cannot qualify on e5e4, and the pending `-6` was withdrawn (`withdrawn.json` beside the campaign
queue keeps the row and the reason).

## 2. The fix (`10174163b`)

- `ZipTargets.cs`: the oracle's rebuild-and-verify step accepts the fresh verifier's `UnsupportedFeature` refusal only
  when an independent count over the stage's raw bytes finds two or more possible end records (an end signature in the
  last 22 + 65,535 bytes whose comment length reaches the end of the file exactly, the catalog's own rule written again
  without the catalog). The input then counts as refused. Every other verifier refusal of a stage the writer completed
  is still a failure. No reach counter is added: the campaign verifier admits only each family's listed counters, and the
  zip family has none.
- `ArchiveZipPipelineTests.Stored_content_that_forms_a_second_end_record_is_refused_by_fresh_verification`: the 90-byte
  case through the real pipeline (236-byte ZIP; the strict catalog and fresh verification both refuse it with
  `UnsupportedFeature`, "more than one possible end record").
- The ZIP worker profile design note says that fresh verification refuses such a stage and how the oracle treats it.

Replayed with the fixed harness (`replay-corpus zip-archives`), both e5e4 crash inputs are refused inputs and no failure.

## 3. Main merged (`2c65dedc9`)

Main `83d6c571d` merged cleanly: importing settings from four file managers, renaming tabs, dismissing menus on outside
clicks, the Linux archive preflight's messages (cgroup delegation and Landlock), a command for tab renaming, exclusive
temporary names for new state files on Windows, a tab's custom name in the saved state, and the APT, AUR and Store
packaging. Before the freeze, the tests of the files both sides changed ran on the merged tree at medium integrity on
Windows: App 99 passed, 0 failed (33 skipped), Core 41 passed, 0 failed (14 skipped).

The fuzz build inputs that changed between e5e4 and 2c65 are `ZipTargets.cs`,
`src/FileCat.Core/Archives/Linux/{LinuxArchiveCgroup,LinuxArchiveIsolation,LinuxArchiveJobBackend}.cs`,
`src/FileCat.Core/Commands/CommandRegistry.cs` and `src/FileCat.Core/State/{JsonFileStore,StateModels}.cs`.

## 4. The requalification

| Platform | Lanes |
|---|---|
| Windows | matrix W's writer; the five suites; scale; budgets; the portable package and its route; the ten formats' native selection; the CAB native job lane; the installer and its standard-user route in Windows Sandbox; the composition probe; WP-S1; WP-S1-SANDBOX with W-02; the structured-mutation floors; the cross extraction of the macOS and Linux writers' cabinets and matrix W's comparison |
| Linux | the fuzz image, its seeds and canary, the short run of every target; the `zip-archives` long runs; the four suites; scale; budgets; matrix W's writer; the .deb and AppImage and the package route; the ten formats' native selection; the CAB native job backend; the composition probe |
| macOS | the four suites; scale; budgets; matrix W's writer; the app package, its route and launcher; the ten formats' native selection; the CAB native job backend; the composition probe; the structured-mutation floors |

The other families' long campaign stays e5e4's, which keeps running on the same guest beside these lanes. The final
campaign verification is `campaign-mixed` over one listing: e5e4's verified transports of every family except
`zip-archives`, each declaring the seven changed build inputs with both blob IDs and a target-specific reason, and 2c65's
own `zip-archives` transports. The verifier checks the transports, the floors, the diff and the blobs; whether each
declared change can affect its target is the independent review's decision, recorded with the campaign.

## 5. The independent review

An independent review (read only, 4 December) of the oracle fix and of the e5e4 transports' equivalence at 2c65 found
no defect.

- **The oracle is sound.** On the verification path, the strict catalog's end-record scan is the first check that can
  refuse with `UnsupportedFeature` because of the stage's bytes; the earlier checks that can return the same reason
  depend on the plan and the request, not on the stage. So "`UnsupportedFeature` and two or more candidates" means
  exactly that scan's refusal. The harness's count is the catalog's rule (same range, signature and comment-length test;
  a re-implementation of both agreed on 3,000 random buffers, boundary lengths included). The writer writes an end
  signature only in its real end record, and the archive comment is empty in modes 0 to 2, so no writer defect can hide
  behind the exemption. An exempted input is not content-checked, as the crash it was before checked nothing either.
- **The product's behavior matches the design.** Refusing the stage and publishing nothing follows the ZIP profile's
  framing row, fresh verification without an exemption for FileCat's own output, and the plan's verifying-failure
  outcome. The review's two wording points on the design note and its suggestion to record the exception against FZ05
  are applied (the design note's Verification section and [FUZZ_CAMPAIGN_SETUP.md](../archive-writing/FUZZ_CAMPAIGN_SETUP.md)).
- **The test** pins the layout (236 bytes) and both refusals, and by code analysis gives the same bytes on every
  platform (new-member metadata is platform-independent; level 3 stores; the DOS time comes from the explicit offset).
- **Equivalence.** The seven changed build inputs are the whole diff of the fuzz build closure (runner, preparer, sealer,
  verifier, project, lock files and linked fixtures unchanged). `ZipTargets.cs` is dispatched only for `zip-archives`;
  the shared writer helper the other writer targets use is unchanged. The three Linux files are reached only from the
  App and the archive worker, which the harness does not reference (worker roles run in process; `publication-races`
  reaches only the unchanged `LinuxArchiveNative`). `CommandRegistry` and the state store and models are reached only
  from the App and Windows platform code. None of the 46 sealed e5e4 transports, long or short, lists a method of the
  three Linux types, though all three were instrumented. Every family except `zip-archives` is equivalent at 2c65.

Suggestions the review made and 2c65 does not take, none a defect: keep a content check on the exempt path with the
runtime reader (S1); count exempted inputs in campaign reports (S2; the structured-lane verifier requires
`oracle_skipped` to be 0, so a new counter is needed); assert exactly one end-record candidate on every stage the
verifier accepts (S3); keep mutating an exempted base stage in mode 2 (S4); assert the children were reaped and the
decoy's offset in the test (S6). S1 to S4 change the harness and would need another `zip-archives` campaign; S6
changes a test the candidate's suites run.

## 6. Results so far (4 December 2026, 18:10 UTC)

The 2c65 lanes started at 17:48 UTC on all three machines. The Linux fuzz image, its seeds (byte-identical to e5e4's
structured seed archives) and its canary passed.

**Two more e5e4 campaign runs refused.** `bzip2-strict-long-e5e4-1` and `-2` (2-second libFuzzer timeout) each wrote a
timeout unit in the same second, 17:48:36 UTC, 17 seconds after the 2c65 fuzz image build began on the same guest, and
their seals were refused (1,545 and 1,529 of 11,250 CPU-seconds). The host's VMware log shows no event then; the
guest's memory was short (7.7 GB, about 1 GB swapped, memory pressure "full" 13 % over ten seconds at 17:53). Each unit,
replayed through the same sandboxed driver (`replay-timeout-5-e5e4`, `-6`), ran in 80 and 77 ms with no unit: no
finding. Replacements with new seeds run first (`bzip2-strict-long-e5e4-3`, `-4`). So that the campaign is not slowed
again, the 2c65 suites, scale and budget selections and rest lanes on the guest run after the e5e4 campaign has
finished; the `zip-archives` runs of 2c65 run beside it on four vCPUs the e5e4 runs do not use.

## 7. Candidate 8c59: the Rename tab icon

2c65's App suite failed one test on macOS (3,905 passed, 1 failed) and on Windows:
`PanelKeysTests.The_toolbar_runs_commands_names_their_keys_shows_switches_and_can_be_hidden`, "No icon: Rename tab…".
Main `83d6c571d` added the command to the Tabs menu and to the tab context menu, which asks for its icon, but gave it no
drawing, and the test requires an icon for every menu command. Main itself fails the test. The rest of 2c65's macOS chain
passed: Core 13,063, Remote 2,744 and Rendering with no failure, scale, budgets, matrix W's writer, the package and its
route, the ten formats' native selection, the CAB native jobs and the composition probe.

`8c59e7765` gives the command its icon (the tab with its name being typed and Rename's text cursor). Candidate
`8c59e7765e0b6683443ae964ae4805b62946b384` (tree `3fd5a910bf5cb2b8fb7e4b5f3525cff62ccf0881`) supersedes 2c65 for every lane
except the fuzz campaign: no fuzz build input changed between 2c65 and 8c59, so 2c65's `zip-archives` transports and
e5e4's carried transports make 8c59's campaign through `campaign-mixed` (the seven declarations of section 4 are the
same for 8c59; the review's conclusions hold, since 8c59 differs from 2c65 only in App code and records). The
structured-mutation lanes on Windows and macOS run on 8c59 over the same seed archives.

## 8. Results of candidate 8c59 (5 December 2026)

Every lane of 8c59 passed. The receipts are in `runs/` under the `-8c59` names.

| Platform | Results |
|---|---|
| Windows (medium integrity) | Matrix W's writer (43 cabinets); the five suites (Core 12,121, App 4,059, Platform.Windows 1,657, Remote 2,600, Rendering 994 passed; none failed); scale 14; budgets 27 (run again alone, below); the portable package and its route 13; the ten formats' native selection (Core 53 and 1 skipped; App 72 and 25 skipped); the CAB native jobs 16; the installer and its standard-user route in Windows Sandbox 13; the composition probe; WP-S1; WP-S1-SANDBOX 2 and W-02's live-SMB save copy; the cross extraction of the macOS and Linux writers' cabinets (41 each) and matrix W's comparison (43 cabinets per machine, 129 rows) |
| macOS | The four suites (Core 13,063, App 3,906, Remote 2,744, Rendering 995 passed; none failed); scale 14; budgets 27; matrix W's writer; the app package's route 13 and launcher 14; the ten formats' native selection (Core 54; App 38 and 59 skipped); the CAB native jobs 50; the composition probe |
| Linux | The four suites (Core 13,092, App 3,920, Remote 2,746, Rendering 995 passed; none failed); scale 14; budgets 27; matrix W's writer; the .deb and AppImage and their route (13; the installed .deb as a worker location 1; the mounted AppImage's refusal 1); the ten formats' native selection (Core 54; App 51 and 46 skipped); the CAB native jobs 50; the composition probe |

Main's new App case (`Pack_shows_the_reason_for_a_refused_archive_plan_before_starting_a_job`) adds one App case to each
platform's native selection.

**The fuzz campaign.** `verify_fuzz_candidate_transport.py campaign-mixed` over 80 transports passes every floor: e5e4's
74 transports of every family but `zip-archives` and 2c65's six `zip-archives` transports, 3.71 billion executions;
families 30.7 to 41.8 CPU-hours (`zip` 33.56 on the fixed oracle), the signature check 3.37, every target at 2.52 or
more, every reach counter at 1,000 or more ([runs/WP-X1-fuzz-campaign-8c59](runs/WP-X1-fuzz-campaign-8c59/), with the
review). Fourteen e5e4 runs were refused and replaced or not needed (their causes are listed there), 31 were withdrawn
(e5e4's last `zip-archives` run and 2c65's runs of the carried families) and two cab-write top-ups ran.

**The structured-mutation floors (§13.6, 4 CPU-hours per group).** macOS: cab-read 4.765, cab-embedded 4.578,
cab-trust 4.561, zip 9.864, cab-write 5.969, shared 5.863, tar 10.279, compressed 6.315, sevenzip 4.806 and rar5 4.659.
Windows: cab-embedded 4.152, cab-trust 4.488, cab-write 4.628, tar 5.266, compressed 5.771, sevenzip 5.424 and rar5 5.424.
Three Windows groups ran beside the Linux guest's campaign on the same host (the guest used about 11 of its 24 logical
processors), and their first passes stayed below the floor with no failure: cab-read 3.345 (ten lanes at 0.56 CPU),
shared 3.592 and zip 2.942. Each ran a second pass with new random seeds, and the verifier checked both passes together
as it is built to: cab-read 5.116, shared 5.355, zip 5.465 ([Windows](runs/WP-X1-structured-win-x64-8c59/),
[macOS](runs/WP-X1-structured-osx-arm64-8c59/)).

**The power loss.** The host lost power from about 11:22 to 11:32 UTC on 5 December, during the Windows `zip` second pass
(started 09:44 UTC, 7,200 seconds, seed base 42882101); its report was left unreadable. Nothing else was running: the
Linux guest's lanes had finished and the Mac was not affected. The partial work folder and its logs were removed, the
stage log records the interruption, and the pass ran again from the start (5,400 seconds, seed base 42882111). Git's
object store was intact.

**The Windows budget lane.** In the chain, 2 of 27 cases failed: `Encoding_needs_at_most_half_its_allowance` for lzx2 and
lzx3 on C1 (10.58 of 9.0 and 20.94 of 18.0 CPU-seconds). Every encoding of that run took about twice the CPU of e5e4's and
3103's for the unchanged encoder, while the host ran at 88 to 100 %. Run again alone once the host was quiet, the lane
passed 27 of 27 with e5e4's figures (lzx2/C1 5.16, lzx3/C1 11.48 CPU-seconds); the receipt takes the rerun and its
provenance records both runs.

**The Linux package lanes (third attempt).** The first attempt's rest script ran each step as
`( set -e; ... ) && PASS || FAIL`, a context in which bash ignores `set -e`, so a step's status was its last command's.
`eng/package-linux.sh` had refused the .deb ("The .deb payload is group- or other-writable": `FileCat.runtimeconfig.json`
mode 664), yet the step was recorded PASS; the route step then ran its cases against the earlier candidate's installed
package and the composition probe against that payload, so neither counted. The second attempt, with each step's status
honored, failed the same way on the first attempt's stale build output. The cause is in the packaging script: the .deb
gets a second `dotnet publish` straight into its payload (`StartupHookSupport=false`), which copies the App's regenerated
`runtimeconfig.json` from `bin/`, and unlike the tarball payload that publish is not normalized with `chmod -R`; a
group-writable build output (the guest's umask is 0002) then makes the payload check refuse the package. The third
attempt started from no build output under `src/` and `artifacts/`, as a clean CI checkout does, and passed; the installed
payload is the candidate's own (`FileCat.Core.dll` `bf6875f4`). The CAB native job lane ran once more with its test
assembly's SHA-256 recorded.

**The installed route.** Its first start stopped before the sandbox, because the lane's sandbox input folder (the `.wsb`
and the bootstrap scripts) had not been prepared for 8c59; prepared from e5e4's, the lane passed 13 of 13 on its first
attempt in the sandbox.

**Known issue, fixed (packaging, main's code).** `eng/package-linux.sh` normalized the tarball payload's permissions but
not the .deb payload after its second publish; a developer build left group-writable (Ubuntu's default umask) made the
.deb refuse. Release builds start clean and were not affected. `7e8eb27b1` normalizes every publish's destination in
`publish_linux_client`; `eng/validation/test_package_linux_publish_modes.py` runs that function with a stub `dotnet`
publishing 664 and 775 entries, and passes on the Ubuntu guest, where it fails without the fix. The final candidate's
package lanes carry it.

## 9. The pre-list manifest `AWQ-manifest/r2` (5 December 2026)

The six route bundles (`AWQ-<route>/r2` and `AWQ-<route>/cab` for `win-x64` on NTFS, `linux-x64` on ext4 and `osx-arm64`
on APFS) bind every receipt of section 8. Each receipt was tested on 8c59 and is carried to the manifest's candidate by
its recorded input-equivalence check: the paths that changed after 8c59 are records and the pre-list checker with its
tests. `ArchiveReleaseManifest --cab-prelist` accepted the bundles together with the existing routes' edit evidence (the
edit-lane archives the shipped routes rest on, SHA-256 `363e3c1a…`, `cd290a16…` and `8f45e116…`, each with the
committed checker's report on the candidate) and the five packages.

| Item | Value |
|---|---|
| Candidate | `30400621de919624a56417e77380641d12847c9a` |
| Manifest | `AWQ-manifest-r2-8c59.json`, 11,324 bytes, SHA-256 `dd39c906f7688fb2875c106b7c6736510e825d948f130937b70b005a9269efe4` |
| Routes | The 30 archive routes and 3 edit-storage routes already listed; no CAB writing route |
| Packages | Portable ZIP `47267e55…`, installer `d5c4615d…`, .deb `d43553ad…`, AppImage `aafeea91…`, macOS app ZIP `a2dbf790…` |

[runs/AWQ-r2-8c59](runs/AWQ-r2-8c59/) keeps the manifest, its three check reports and, per RID, the two bundles with
every receipt, input-equivalence record, matrix W report and JSON, TRX or Markdown source they bind, byte for byte (147
files; `index.json` lists each file's SHA-256 and the earlier committed copies of the same bytes; the JSON and TRX
files keep their producer bytes in a checkout, and the three check reports, LF in Git, are compared from Git's blobs
where a Windows checkout gives them CRLF). The packages,
assemblies, workers, raw structured-lane tarballs, runner scripts, and the TRX and SBOM files that carry a host name,
an account path or the author line stay in a local evidence packet (41 files, 454,799,360 bytes, SHA-256
`298b7441845a78899e8fbc2431ce8cb89824060da59ef967cb4170d174571837`), each cited by digest in `index.json`. Rebuilt in a
clean checkout of the candidate from the committed record and the packet alone, the manifest came out byte-identical.

**The checker's first refusal.** The first run refused matrix W: "linux-test/W-01-stored.cab was not cross-extracted
from the writer's bytes". The cabinet, its size and every member's digest agree; a writer's report lists the members in
its plan's order and the Windows cross extraction lists them by ordinal name, and the pre-list compared the two lists in
order, where the matrix's own comparison (`MembersEqual` in CabInterop) sorts them. `a33748cff` compares the member
records that way: sorted by ordinal name, each name once in both lists, the same count and every record (name, bytes,
SHA-256) equal. Its fixture's reports now carry the two orders, and two new cases refuse a changed and a missing member;
with the old comparison, the fixture's acceptance case fails with the same refusal. `30400621d` permits the three
retained check reports as exact paths in the input-equivalence check. The 36 pre-list cases pass.
