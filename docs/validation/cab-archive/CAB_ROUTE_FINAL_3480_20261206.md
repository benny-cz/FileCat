# ROUTE-FINAL: the final candidate 3480f11ba and `AWQ-manifest/final` (6 December 2026)

WP-X4 lists CAB writing on the three routes of the owner's decision (`win-x64` on NTFS, `linux-x64` on ext4 and
`osx-arm64` on APFS; [route decision](ROUTE_DECISION.md), 2 December 2026). ROUTE-FINAL runs every route case again on
the exact clean candidate with those rows listed: the complete suites, scale and budgets, matrix W, the native
selections and CAB native jobs, every approved package and its route, and the production composition. It refreshes the
affected conditions and records the validated manifest as `AWQ-manifest/final`. The final candidate is
`3480f11bacc2f75a3e159f0689f5f110cfc23c8c` (tree `b602bb93e6afa607fa5142b9f43a0ce7355c5f5c`, source packet SHA-256
`375ce76ea083ec76a845e944ac32c1c6b9bdb7107c440b65d7f3661b27bdbcf7`). Every case ran on it; only the fuzz campaign is
carried from candidate 8c59, under an input equivalence that an independent review checked (section 3).

## 1. The candidates

Four earlier final candidates did not become the final one. Each was set aside for a defect, which was fixed before the
next candidate was cut; nothing was carried across a defect.

| Candidate | What happened | Fixed in |
|---|---|---|
| `3cf34ba85` | Read by an independent reviewer before its lanes could count: one Medium finding (link comparisons after archive jobs ran on the one Unix `/` I/O queue), five Low findings and two Nits ([review record](CAB_FINAL_REVIEW_3CF3_20261205.md)) | `867310368` to `f011b76be`; a follow-up review and two verifications found every finding fixed |
| `5ad0862cf` | Every lane passed, but the installed route's first attempt in Windows Sandbox lost a test to a 20 s wait for a real worker, shorter than the worker's 2-minute start-up allowance (a recurring known issue) | `0a8057305`: every real-worker UI wait allows the start-up allowance and a minute; `43050b680`: the fuzz rule names the four changed App tests |
| `43050b680` | Its lanes passed, but the Linux and macOS suite receipts were refused: the case inventory still named the linked-tab test by its name before `867310368` ("Missing result for CAB-W8-ARCHIVELINKEDTABREFRESHTESTS-…-DEVICE-QUEUE-…") | `c2a6153e2`: the case under its new name, and the review's other 16 test rows in the inventory and TESTS.md |
| `c2a6153e2` | Every lane the manifest binds passed, but WP-R4 in Windows Sandbox failed `A_warning_callback_rewrite_cannot_publish_the_old_archive_listing` on its own precondition: the sandbox's test volume keeps no change journal, so the change token is the change time, which moves with the 15.6 ms clock tick, and the test's rewrite could fall in the tick the archive was written in (the ZIP case's fix `538d7c5d2` had missed this one) | `3480f11ba`: the rewrite, and the two multipart RAR tests' changes, two ticks later; in Windows Sandbox on such a volume the two classes failed 10 of 20 runs before and 0 of 20 after |
| `3480f11ba` | The final candidate: every lane passed | — |

Between `c2a6153e2` and `3480f11ba` only two test classes, the manifest tool's fuzz rule entry for one of them with its
prelist test (102 pass) and the bundle format's description changed; nothing under `src/`.

## 2. The reviews

The independent review of the first final candidate, the follow-up of its first three fix commits and the two
verifications are kept with a table of every finding and the commit that fixed it in the
[review record](CAB_FINAL_REVIEW_3CF3_20261205.md). No finding remains.

## 3. The fuzz campaign carried from 8c59

The two fuzz cases (`fuzz-shared`, `fuzz-affected`) of every route reuse candidate 8c59's campaign
([runs/WP-X1-fuzz-campaign-8c59](runs/WP-X1-fuzz-campaign-8c59/)). Each final `/r2` bundle carries, for both, an input
equivalence record that names 8c59 and the final candidate and lists the 461 paths that changed between them
(`git diff --name-only --no-renames`); the manifest tool accepts the reuse only if every path passes one of its rules for
the two fuzz cases, and refuses those paths for every other case. An independent review of the whole 8c59 to final diff
and its four addenda (for `cb0997c0c`, `43050b680`, `c2a6153e2` and `3480f11ba`) found every path equivalent: builds of
both ends in the reviewers' own worktrees showed every method body outside the three changed Core types identical and
the seeds byte-identical or structurally identical
([review and addenda](runs/AWQ-final-3480/fuzz-input-equivalence-review.md)).

## 4. Results of 3480f11ba (6 December 2026)

Every lane passed. The receipts are in `runs/` under the `-3480` names.

| Platform | Results |
|---|---|
| Windows (medium integrity) | Matrix W's writer (43 cabinets); the five suites (Core 12,130, App 4,060, Platform.Windows 1,657, Remote 2,600, Rendering 995 passed; none failed); scale 14; budgets 27; the portable package and its route 13; the ten formats' native selection (Core 53 and 1 skipped; App 72 and 25 skipped); the CAB native jobs 16; the installer and its standard-user route in Windows Sandbox 13 (on its first attempt); the composition probe; the cross extraction of the macOS and Linux writers' cabinets (41 each) and matrix W's comparison (43 cabinets per machine, 129 rows) |
| macOS | The four suites (Core 13,077, App 3,913, Remote 2,744, Rendering 996 passed; none failed); scale 14; budgets 27; matrix W's writer; the app package's route 13 and launcher 20; the ten formats' native selection (Core 54; App 38 and 59 skipped); the CAB native jobs 50; the composition probe |
| Linux | The four suites (Core 13,106, App 3,927, Remote 2,746, Rendering 996 passed; none failed); scale 14; budgets 27; matrix W's writer; the .deb and AppImage and their route (13; the installed .deb as a worker location 1; the mounted AppImage's refusal 1); the ten formats' native selection (Core 54; App 51 and 46 skipped); the CAB native jobs 50; the composition probe |

Every suite receipt was made by the candidate's own `check-test-run.py` against its inventory (1,278 cases, SHA-256
`fe133dcca722c4a77405b045e2245ed310248d8dd3c61833080e666e21ce5c9a`): 1,276 of them on Windows and 1,173 on Linux and
macOS matched results, every required one passed. On Windows one App test that had passed on `c2a6153e2` skipped by
design (`WindowsContextMenuTests.The_folders_own_Windows_menu_offers_the_Shells_Paste_while_the_clipboard_holds_files`:
"Another program kept the clipboard open", the desktop's shared clipboard being busy at that moment); it is not an
inventory case.

## 5. The refreshed conditions

The lanes whose last receipts preceded code the gates exercise ran again on the candidate, each through its own runner on
its own machine, and each lane was checked with the candidate's own `check-test-run.py` and inventory
([runs/ROUTE-FINAL-conditions-3480](runs/ROUTE-FINAL-conditions-3480/index.json)). Every one passed.

| Condition | Windows | Linux | macOS |
|---|---|---|---|
| WP-S1 (G-SIG (a) and (b); on Windows with Windows' own signed cabinets) | 92 inventory cases | 17 | 17 |
| WP-S1-SANDBOX (the standard user in Windows Sandbox) and W-02 (the live-SMB save copy) | 2 cases; W-02 passed | — | — |
| WP-R4 (with the FAT32 drive and the scale case; on Windows in Windows Sandbox) | 148 inventory cases | 148 | 148 |
| WP-E1-IEXPRESS (the machine-local IExpress case of G-EMB (a)) | 1 | — | — |
| CAB-SIGNTOOL (the Windows SDK's SignTool cases, TESTS.md 3.6) | 3 | — | — |
| Corpus R (G-READ (c)), read with matrix W's CabInterop build | 239 passed, none failed | 239 | 239 |
| The replay of candidate 8c59's final fuzz corpora (TESTS.md 6.4), every family | 143,896 inputs, no failure | 145,760 | 145,760 |

Each inventory count is the lane's matched cases, every required one passed. Windows does not replay the shared
family's publication-route target, which only the Unix route has, hence its smaller count. On WP-R4 in Windows Sandbox
the case that failed on `c2a6153e2` passed. The record keeps each lane's receipt, W-02's role-redacted TRX, the three
corpus R reports (role-only: the extractors' console output names the machine's folders) and every family's replay
report packet with the verifier's verdict (the replay's path reduced to its file name): 73 files, each listed with its
SHA-256 in the record's index.

## 6. The final manifest `AWQ-manifest/final`

`ArchiveReleaseManifest`, built in a clean checkout of the candidate, generated the manifest normally (no
`--cab-prelist`): the build lists CAB on the three routes, so the tool read the owner's dated decision at the candidate,
required each route's requalification (`/r2`) and CAB qualification (`/cab`) bundle with every receipt bound to the
candidate (the fuzz cases through their input equivalence), the existing routes' edit archives with the committed
checker's reports, the five packages and the three payloads they are made from: each package lane and composition probe
ran the payload's own `FileCat.dll` and worker.

| Item | Value |
|---|---|
| Candidate | `3480f11bacc2f75a3e159f0689f5f110cfc23c8c`, clean checkout; the tool and `FileCat.Core` built from it (`0.1.0-preview+3480f11ba…`, build state clean) |
| Manifest | `AWQ-manifest-final-3480.json`, 226,525 bytes, SHA-256 `5e1aa061410fe666b75eda61ed6ec314cef112fce0b21dc78577216b9c89302f` |
| Decision | `ROUTE_DECISION.md` (blob `e6202d61`), 2 December 2026: `win-x64`, `linux-x64` and `osx-arm64` listed |
| Routes | 33 archive routes (the 30 existing and CAB on the three approved routes) and the 3 edit-storage routes |
| Packages | Portable ZIP `e466db55…`, installer `6c1d2edc…`, .deb `f0faefb5…`, AppImage `0764034d…`, macOS app ZIP `7abccb26…` |
| Payloads | `win-x64` 401 files (303,208,077 bytes), `linux-x64` 391 files (193,335,734 bytes), `osx-arm64` 245 files (209,457,977 bytes), each listed file by file |

[runs/AWQ-final-3480](runs/AWQ-final-3480/) keeps the manifest, its three edit-check reports, the review of the input
equivalence and, per RID, the two bundles with every receipt, input-equivalence record, matrix W report and JSON, TRX or
Markdown source they bind, byte for byte (118 files; [index.json](runs/AWQ-final-3480/index.json) lists each file's
SHA-256 and the earlier committed copies of the same bytes). The packages, payloads, assemblies, workers, runner scripts,
and the TRX and SBOM files that carry a host name, an account path or the author line stay in a local evidence packet
(1,078 files, 1,191,188,480 bytes, SHA-256 `adfe6ee0920bce5ee9bf8fd9f715c9e4214d9e9b08a8df4f13a61d48270abf9c`), each cited
by digest in `index.json`. Rebuilt in the clean checkout of the candidate from the committed record and the packet alone,
the manifest came out byte-identical.

## 7. What remains

ROUTE-FINAL is Passed. The merge of `codex/cab-archive` into `main` (a pull request with full CI), and the release
itself (version, signing, tag and publication), are the owner's.
