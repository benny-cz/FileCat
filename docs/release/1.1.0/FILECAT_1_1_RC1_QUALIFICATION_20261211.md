# FileCat 1.1.0 rc.1: candidate qualification, 11 December 2026

This is a qualification record for annotated tag `v1.1.0-rc.1` (tag object
`081757dc6672f00104825a4fe4bc37269ea02ddc`) at source
`59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`. It records checks that can be
reused for the signed candidate. It is **not** a GO recommendation.

## CI and signing state

Main pipeline 3181084703 passed all 23 jobs before the tag. In tagged pipeline
3182880964, all 23 automatic jobs ultimately passed, including the Linux and
macOS package producers. Windows Core job 18862640948 had one allocation-limit
outlier among 14,154 cases; its single retry 18865014795 passed. Ubuntu
portable-core job 18862640957 timed out when its VMware VM stopped abruptly,
without an observed assertion; after the VM was restarted, its single retry
18865631705 passed. These retries changed no source or tests.

The first authorized manual signing job, 18862640966, failed on its first canary:
SSL.com returned `invalid_grant` / expired authentication on Jsign's four
built-in attempts. The canary remained unsigned and no private draft was
uploaded. A later wincredman cleanup error was secondary. On the owner's
explicit `retry` on 11 December, guarded preflight confirmed the exact tag,
source, 23 latest automatic successes and no prior signing retry. Retry job
18872723581 also failed: an in-memory classification of its trace found four
`invalid_grant` and four `expired` responses, with no draft uploaded. After the
owner reset the protected variables and confirmed their exact `signing` scope,
the newly authorized job 18873092359 signed both Windows architectures and
installers, verified the Windows signatures and negative controls, checked
three manifests, and uploaded the complete private draft. Its final
`Verify every uploaded ID and server digest` step failed on an
`Invoke-WebRequest` connection timeout to GitLab. The tagged pipeline remains
red for that network failure, not a signing failure. The action-returned ID
comparison was not rerun; an independent registry check established 34
distinct positive file IDs, exact sizes and SHA-256 digests, and re-downloaded
every file to verify its bytes against the three manifests. No signing retry
is needed for these immutable draft files. Secret values were not read or
recorded; the retry traces were classified in memory without displaying or
saving them. The original
job's retained private trace is
`E:\FileCat\.tmp\release-1.1.0\logs\ci\3182880964\job-18862640966-ci_sign-candidate.log`.
The retry trace SHA-256 is
`5efd5ede17d9ae724bb491347b1cf4ac3a557ded7fcbf99981c7ed00fd93938d`.
The third job trace SHA-256 is
`3956ec76e4ce4b659a19d6043424e1dc3c30834cc389ac9eeb6491c5a97113b9`.

## Signed private draft

GitLab generic package `filecat-drafts/v1.1.0-rc.1`, ID `80120301`, has 34
verified files. Its local checked copy and registry receipt are under
`E:\FileCat\.tmp\release-1.1.0\candidate-assets\v1.1.0-rc.1\`. Manifest
SHA-256 values are Windows
`d0b308cecb1567e6c89119123f2727a3fc4e1db42a77be77b7250d613a92e5ed`,
Linux `963a8e16653166a91600d7b0be5a56018bd8dfc5b1ba094a8664048bd5dffd8d`,
and macOS `7cb5451286a424aefc6c74cc7e5a886864efbdc81f0658b8e07cc5a028341a61`.
The x64 Setup is 85,519,600 bytes, SHA-256
`86d51f7e071542f3cc04a2f93d134d5c242c563e14d3a7f38e45d6dc7b4a1d63`;
the ARM64 Setup is 79,059,880 bytes, SHA-256
`6f7f557a2d85bf37899a5d3c80719b0d6bf6484d5ddbdd0ecc36b23bd447fb97`.
Both report Authenticode `Valid` on Windows. The 12 Linux and five macOS draft
files matched the independently qualified producer receipts byte for byte.

## Windows whole suite on the exact tagged source

Three test projects rebuilt from that source. Their whole suites ran at Windows
medium integrity and below-normal process priority. All exited zero; the
retained logs show no failed, errored or not-run cases.

| Suite | Total | Passed | Skipped | Retained log SHA-256 |
|---|---:|---:|---:|---|
| Terminal | 1,065 | 409 | 656 | `BB094A18B1405FEC08A54A62CBB63ECAB452F8D3ADF21863470F454B8148267F` |
| App | 4,492 | 4,135 | 357 | `4C1998165A48D48D5863F68FCA5FF18143417FFBF3BCA7EBE84E63A13279B8FB` |
| Core | 14,154 | 12,481 | 1,673 | `EF12D80598B0412D51747573A121A2496D9C7C4E80F83812FC66DD4B5A3C5BB3` |
| **Total** | **19,711** | **17,025** | **2,686** | |

Logs and source/integrity receipts are under
`E:\FileCat\.tmp\release-1.1.0\logs\whole-suite-candidate\`. The summary
ended at 01:52 CET. No additional CAB fuzz or full CAB requalification ran.

## Linux and macOS producer bytes

These are the manifest-pinned output bytes of successful tagged package jobs,
downloaded from GitLab, checked for ZIP CRC, extracted, and rehashed locally
and on the test machines. All 17 corresponding signed-draft files later
matched these producer bytes. The local receipts are under
`E:\FileCat\.tmp\release-1.1.0\candidate-producer-assets\`.

| Platform | Package job | Artifact ZIP SHA-256 | Producer manifest SHA-256 | Assets |
|---|---:|---|---|---:|
| Linux x64 | 18862640964 | `e459c7d622ed71d1ee234a4c4b5138a7b7f279c6fc8a86960d9f6c901c2a8950` | `963a8e16653166a91600d7b0be5a56018bd8dfc5b1ba094a8664048bd5dffd8d` | 11 |
| macOS ARM64 | 18862640965 | `4e6dbf2ae0bdb0f2f13b35580ea69f560071bb5e0a906241400ffc397ceb2792` | `7cb5451286a424aefc6c74cc7e5a886864efbdc81f0658b8e07cc5a028341a61` | 4 |

On Ubuntu 24.04 x86_64, the tarball, AppImage and terminal tarball had the
expected 1.1.0 version and executable content. Both `.deb` files had the
expected package metadata, installed together, exposed the expected CLI and
guard files, and were removed cleanly. The desktop `.deb`, tarball and
AppImage each started in a scoped headless Xvfb session and left no FileCat
process. In a private mount namespace, a missing launch guard refused start
before profile write and named `install-launch-guard.sh`; the tarball's
guard installer add/remove and the AppImage's documented manual guard step
worked. The test namespace did not change the global guard endpoints.

On macOS 27.2.1 Apple silicon, the desktop ZIP extracted with `ditto`, its app
passed `codesign --verify --deep --strict`, and its main executable, bundle
version and CLI reported ARM64 / 1.1.0. The terminal tarball's executable
passed `codesign --verify --strict`, reported ARM64, and identified itself as
`filecat-tui 1.1.0+59f67dd… (Terminal.Gui 2.6.0 / ANSI)`. Both included their
guard installer. This was a non-GUI producer check. The owner's separate
first-start and guard check passed later, as recorded below.

The remote check logs are under `/home/benny/fc-release-1.1.0/producer-linux/`
and `/Users/benny/fc-release-1.1.0/producer-macos/`; the driving scripts are
under `E:\FileCat\.tmp\release-1.1.0\tools\`. Initial scratch-checker
expectations about `.deb` metadata formatting, tmpfiles location, an
AppImage guard config comment and terminal version formatting were corrected
and re-run successfully; no product defect was found in those corrections.

## Windows x64 signed-candidate checks

On the Windows 11 x64 Hyper-V VM, the verified, registered 1.0.0 baseline
upgraded with the signed rc.1 Setup. Silent upgrade exited 0; one 1.1.0
uninstall entry remained, the installed executable reported
`1.1.0+59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`, and executable and
uninstaller signatures were `Valid`. Silent uninstall exited 0 and left no
FileCat folder, uninstall entry or process. The GitLab runner stayed active.
In a separate signed Setup install, all 403 files named by the x64 Setup
payload SBOM matched the installed file hashes. The only three extra files
were Inno Setup's `unins000.exe`, `unins000.dat` and `unins000.msg`;
the installed executable and uninstaller signatures were `Valid`. A second
silent uninstall passed and removed the folder and registration.

On Windows 10 x64 build 19045.6456 in Hyper-V, the copied Setup and terminal
ZIP matched the draft hashes; Setup signature was `Valid`. Silent install
exited 0, registered one 1.1.0 entry, and installed a version-matched,
validly signed executable. The terminal ZIP extracted and its signed
`filecat-tui.exe` reported the exact candidate version. Silent uninstall
exited 0, leaving no FileCat folder, uninstall entry or process. The VM was
shut down and verified Off with no assigned RAM. These observations support
the Windows 10 compatibility lines in the release notes and DOWNLOAD.md.

On the Windows 11 ARM64 VM on the test Mac, the signed ARM64 Setup (SHA-256
`6f7f557a2d85bf37899a5d3c80719b0d6bf6484d5ddbdd0ecc36b23bd447fb97`)
and terminal ZIP (SHA-256
`1ab91cd138921c73887cbc6b21d076cf2a5c7dfb317e76a48c1aeb02df1725ed`)
matched the draft bytes. Setup had a valid signature and a clean baseline.
Silent install exited 0, registered 1.1.0 and installed the exact candidate
version with valid executable and uninstaller signatures. The extracted
terminal ZIP's signed executable reported the same candidate version.
Silent uninstall exited 0 and left no folder, registration or process.

## Owner handoff staging

The verified Silicon-Power USB stick, Windows disk 5, was rechecked for model,
serial, size, NTFS volume and Gate 1's reviewed 32-case PASS trace. The
10-file `G:\FileCat-1.1.0-GA-PC\` owner kit was copied and hash-checked. It
contains the signed x64 Setup and Windows manifest, preflight script, pinned
identity, direct private download links and a run card. The owner must use
the physical GA Windows 11 PC's browser download to check the download mark;
the stick's Setup is a verified backup.

The manifest-pinned macOS desktop ZIP (SHA-256
`d80273411c1a047e5024bf2dea1d698786f68414c183ab824e2484e964666133`)
and hash pin were copied to `/Users/benny/fc-release-1.1.0/` on the test Mac
and rehashed there. The staged owner first-start helper still matches its
reviewed SHA-256
`2ed59f0adc3876ce33342f8bf5027e8c2c29bf74a7d7ff16097874534d696ac9`;
`bash -n` passed. On 11 December the owner ran the helper in the original Mac
account. Its result file reports the pinned archive hash, a refused start
with the setup step on standard error and no data folder, and restored
`root:wheel` guard files at mode `0644`; a separate read-only `stat` confirmed
both guard files. An attempt to execute the `.app` directory as a Terminal
command returned “permission denied”; its main executable had mode `0755`,
the bundle code signature verified, and there was no quarantine marker, so
this was a directory invocation error. The worker opened the bundle through
macOS Launch Services on the owner's desktop, observed its FileCat process,
and the owner confirmed Help → About showed Version 1.1.0. No approval-dialog
text was reported, so this record does not claim that a Gatekeeper prompt
appeared. The Mac first-start and guard check passed.

## Remaining release path

Finish the physical GA Windows 11 / Smart App Control check. The GO review
must account
for the red CI pipeline's final network timeout and the independent registry
verification that followed. The GO, stable tag, private GitLab Release and
public 1.1.0 uploads remain owner decisions.
