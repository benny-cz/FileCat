# The case inventory at candidate 2769 and the xUnit candidate 94ed

Candidate `2769443cd7fe06c8b635e3cc5dac65dd15e19e09` (tree `87188508498150869990de7a7708716d225da49a`) was frozen
for the requalification on 2 December 2026. Its first full-suite receipt, on the Mac, was refused by
`check-test-run.py`. The refusal led to an audit of the case inventory against every TRX the candidate had produced.
The audit found inventory defects. No product or test source was wrong. This record lists the defects and their fixes.
It also explains why the xUnit lanes now run on commit `94ed2674c1339420d0a1625f4ec5c6929397e0e2`, while every other
lane keeps its 2769 run.

## What was refused

The Mac's four full suites at 2769 had passed: Core 13,044, App 3,881, Remote 2,744 and Rendering 995, none failed.
When the checker read them it stopped at
`Duplicate result for CAB-W7-CABNATIVEJOBTESTS-A-REFUSED-SOURCE-ENDS-THE-JOB-WITH-ITS-REASON-AND-STARTS-NO-TRANSFORM`.
That case is a theory with five data rows, registered as one case without display names. The checker maps every row
to the one case, so the second row was a duplicate. The local wrapper's output of that attempt is kept, renamed as
refused, beside the raw TRXs.

## The audit

A scratch script (SHA-256 `f0279259b394ca3336509cda46ad448c54b00e8e46808b3eccbd96294a812e27`) loads
`check-test-run.py` and applies its own TRX parsing and case mapping. Unlike the checker, it collects every problem
rather than stopping at the first one. It read the candidate's TRXs from all three platforms: the Mac's four suites,
the Ubuntu guest's Core and App suites, and the Windows host's Core, App and Platform.Windows suites. It also read the
Mac's budget lane at 2769 and the Windows host's scale and budget lanes at 73cf, using the checker's lane rules.

| Finding | Effect | Fix |
|---|---|---|
| 14 theories in `CabNativeJobTests`, `CabSignedChangeTests` and `CabProviderWritingTests` were registered as one case each, without display names | Every platform's full-suite receipt is refused as a duplicate result; the audit found all 14 on each platform. The macOS CI partition check uses the same mapping, so CI would have failed too | Each row is its own case, `<old id>-<n>` in declaration order, carrying the xUnit display name. A scratch script (SHA-256 `41fab1356b8d5762fc929fee4b3e3feeff2fb1a9c56083b370ad7cf2d20559aa`) wrote 49 rows in place of 14 cases. It checked every name against the Core TRXs of all three platforms, which emit identical rows |
| `CabinetTrustVerifierTests.A_cabinet_reached_through_a_link_to_a_network_folder_is_not_local` was registered `ordinary` | It skips without `FILECAT_TEST_REMOTE_FOLDER`, so every Windows full-suite receipt would refuse it | It is a required opt-in |
| WP-S1's lane could not be passed by any run | A WP-S1 receipt required, in one run, the system cabinets, a FAT32 drive, a network share and four trust-sandbox stages. Each needs its own environment, and the stages' prerequisites were prose the checker cannot read | The FAT32 and network-folder cases qualify in a new lane, WP-S1-SANDBOX, with its own selection. Both fixtures need an administrator, which a Windows Sandbox has. The four trust-sandbox stage cases are optional for xUnit receipts, because `check_trust_sandbox.py` requires every stage of a trust sandbox run. WP-S1 keeps the host lane with the system-cabinet case |
| Two `CabFdiAcceptanceTests` cases named lane WP-L4, which the inventory did not define | They could never be required by any receipt | The lane is defined, with its own selection |
| `TESTS.md` §1.4 lacked nine variables that inventory prerequisites name | The inventory's rule says prerequisites come from §1.4 | The FAT drive, EFS, remote-folder, live-SMB, trust-sandbox and guard-survey variables are listed |

After the fixes, the same audit finds no duplicate, ambiguous, missing, wrongly skipped or wrongly run case on any of
the three platforms. Every lane's required opt-ins have a machine-checkable prerequisite (one `NAME` or `NAME=value`).
The scale and budget lanes map as before.

Two defects of the pre-list manifest's tests were found on the way. Three tests failed at 2769. They exercised an
input-equivalence exception for one pinned blob of the fuzz harness's `WorkerTargets.cs`, whose candidate-side blob
no longer exists: 73cf1d3aa changed that file. The exception could no longer apply, so it is removed, and those tests
now exercise the inventory rule below. Separately, unittest collected the helper `tested_before` as a test, because
of its name. It is renamed.

## Commits

| Commit | Change |
|---|---|
| `3f7a600d5f779b4c7fa919f45e5f3892d0f30e2e` | The theory rows; the network-folder case as a required opt-in; the pre-list accepts a receipt tested before an inventory-only change; the WorkerFrames exception removed |
| `b0573abca1f8b181bf877b2971d3a0a4451fe9a1` | The manifest tests' helper renamed |
| `9c4867fc91277b28b5b2b19441b6b057451acaac` | `TESTS.md` §1.4; the pre-list accepts a receipt tested before a change to `TESTS.md`, which nothing reads (`UI_TEXT.md` is read by the CAB text oracle and stays an input) |
| `94ed2674c1339420d0a1625f4ec5c6929397e0e2` | The WP-S1-SANDBOX and WP-L4 lanes; the trust-sandbox stages optional |

The pre-list manifest's tests pass 32/32 at `94ed2674c`. The new tests accept an earlier receipt across an
inventory-only or test-plan change. They refuse one across a UI-text change or a fuzz-harness change. They accept an
earlier full suite derived under the candidate's inventory and refuse one derived under its own.
`test_check_test_run.py` (11), `test_check_ci_partition.py` and `test_release_register.py` pass.

## Why the xUnit lanes move to 94ed

`check-test-run.py` requires the inventory to be the tested tree's own. The pre-list requires every xUnit receipt to
name the candidate's inventory. A full-suite, scale, budget or WP-S1 receipt must therefore come from a commit that
already holds the corrected inventory. Commit `94ed2674c` is that commit. Its product and test sources are
2769's: the source packets differ in exactly four files, `docs/design/cab/TESTS.md`,
`eng/ArchiveReleaseManifest/CabPrelist.cs`, `eng/validation/cab-archive/test-cases.json` and
`eng/validation/cab-archive/test_manifest_cab_prelist.py`. The xUnit candidate's source packet has SHA-256
`e1579194589c0db1c5aafdecf4c1854628e838fea7dc30e3c92e0da922615540`, and its uncompressed `git archive` has SHA-256
`87b95a203b6f7f918ecc35d57cdf62f86b8694d2c76673e55983c10aa599e15a`.

The other lanes do not read the inventory: native selections, native jobs, matrix W, packages, composition, structured
mutation and the Linux campaign. They keep their 2769 runs. Every path between the two commits is one the pre-list's
input equivalence accepts.

The 2769 runs of the xUnit lanes completed and passed on all three platforms, apart from the Mac's scale lane (see
below). They are kept as attempts: they cannot be receipts under the corrected inventory, because their tested tree
holds the old one.

| Platform | 2769 suites | 2769 measurements |
|---|---|---|
| Windows | Core 12,105, App 4,035, Platform.Windows 1,657, Remote 2,600, Rendering 994 passed; none failed | Scale passed; budgets still running when this was written |
| Ubuntu | Core 13,073, App 3,895, Remote and Rendering passed; none failed | Scale and budgets exited 0 |
| Mac | Core 13,044, App 3,881, Remote 2,744, Rendering 995 passed; none failed | Budgets 27/27 passed; scale 13/13 passed with the unparenthesized filter |

The Mac's 2769 scale run used `FullyQualifiedName~ArchiveWriterScaleTests` without the parentheses of the registered
selection, so the checker would not accept it in any case. The same slip happened once at source 074. The 94ed scale
runs use the registered filter on all three platforms.

## The 94ed lanes

The runners are scratch scripts, cited by SHA-256:

| Lane | Platform | Runner SHA-256 |
|---|---|---|
| Suites, scale, budgets | Ubuntu | `a2ceeb1db609f6a64f4db4eac7004a6f91fcb095f38e67f609942b115a626137` |
| Suites, scale, budgets | Mac | `099b082f592eb972735489c7d1e5423c338ce15db919a8c5fb2bc5e8347a8bb4` |
| Suites, scale, budgets | Windows | `d49f0df7671f5d6caaf99aeab8c3e6d273f9e87bd8a6cd7efd0a7d9f7d7ec4aa` |
| WP-S1, host | Windows | `3f9803acacb90344aee4d7d799630307d9c296b7ccf49abbc60640f8894d9b8e` |
| WP-S1-SANDBOX | Windows | `61c8c00da71b17a59f07bf1ea5d01dc9f8034a40ce6c221e1f85bc06d8417a27`, with the sandbox's bootstrap `1ef01f3ac0145c0b8544ea9dc32cafc5f61b73bd33a90277aedbec746af61090` and standard-user stage `8743e8eac41b9b6b38534711ada16d1ec45b0604ca0e8d44b866087374349cfb` |

The Ubuntu guest's 2769 campaign had already started at five slots. The Ubuntu runner lowers it to two through the
campaign's control file. That only stops new fuzz runs from starting, so no fuzz run is interrupted. The runner waits
until the 2769 rest chain has ended, at most two campaign runs are active and 4 GiB of memory is available. Then it
runs the xUnit lanes and gives the campaign its five slots back.

On the Windows host, the 2769 rest chain now waits for the 94ed measurements. Its runner SHA-256 is
`421730a040eee802c380de11b211a580314b4a1e741fdd684969b203cf1b461a`. The earlier waiter was stopped before it ran. The
installed-route step and the WP-S1-SANDBOX lane each hold a sandbox lock and start only when no Windows Sandbox runs.
Otherwise a second sandbox would attach to the first one, and its definition would not be applied. Each closes its own
sandbox when its status is in. The installed-route step's runner SHA-256 is
`20acd2e8389540b1d9ead92f56d5cffc64423d77d97f9118a3f44fcee17f1779`.

The WP-S1-SANDBOX lane also runs W-02's live-SMB save-copy case apart, with `FILECAT_EDIT_LIVE_SMB`. This fulfils the
CABW follow-up's statement that the requalification sets both share variables.

This record states the situation when the lanes were armed. Their results are recorded when they finish.
