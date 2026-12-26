# FileCat 1.1.0 — release activity log

What was done for 1.1.0, when, and on whose word. Newest last. The CAB gates are tracked in the validated registers
beside this file; the plan is [FILECAT_1_1_RELEASE_PLAN.md](FILECAT_1_1_RELEASE_PLAN.md).

## 9 December 2026

- The owner's scope and decisions are recorded in the plan (all of `main`, Windows 10, per-mount queues, the 46 P3
  items, terminal packages as release files, the website and its update check, ad hoc macOS signing, Linux live scans
  qualified and re-enabled, the GA PC checklist as the owner's only in-person check).
- The owner's words on the in-person checks not repeated: "for other checks - they are not needed, been tested
  before, new commits do not touch it" (the consent walkthrough and the phone disconnect, terminal gate 4).
- The candidate path was made version-generic (`v1.1.0-rc.N`), with a pre-flight signing check for GitLab, a GitLab
  promotion tool (`eng/ci/gitlab/promote_release.py`) and the terminal packages in the 34-file release contract.
- GitLab settings the owner allowed, set through the API: protected tags `v*` (create: Maintainers), the protected
  variable `FILECAT_SIGNING_APPROVERS`, and "Minimum role to use pipeline variables" = Owner.
- The x64 runner VM got the MSVC ARM64 build tools (the owner's OK), and a new runner checkpoint.
- Standing OKs from the owner until the GA PC test: push to GitLab `main`, tag `v1.1.0-rc.N`, start signing jobs,
  publish site pages. The GO, the `v1.1.0` tag, the GitLab Release and publishing 1.1.0's files and update files stay
  the owner's.

## 10 December 2026

- Signing dry runs on GitLab with the throwaway certificate: pipeline 3177545016 failed because the x64 runner
  cannot start the ARM64 `filecat-tui.exe` (fixed: the packager checks the PE machine type and version resource on an
  x64 host); pipeline 3177605063 failed because the runner has no Java for Jsign (fixed: a pinned Temurin JRE).
- The Windows on Arm VM on the test Mac (Windows 11 Pro 26H2 ARM64 under QEMU with Hypervisor.framework) became the
  project runner `filecat-windows-arm64-macvm` (tag `filecat-windows-arm64`); each start boots a fresh overlay on the
  installed disk, so the VM returns to its snapshot. `windows-arm64` was added to `FILECAT_GITLAB_RUNNERS` (the
  owner's OK of 9 December).
- The owner created the five eSigner variables (protected, masked, hidden); their names and flags were checked
  read-only.
- The 1.1.0 register took the CAB writing gates from the retired 1.2.0 register; G-READ (e) was closed with
  [its record](../../validation/cab-archive/CABR_REVIEW_CLOSURE_1_1_0_20261210.md).
- Merged: the update check via `www.filecat.eu` (App suite at medium integrity: 4140 passed, 0 failed) and per-mount
  I/O lanes on Linux and macOS (stalled-mount checks on Linux and macOS; Core, Terminal and App with 0 failures on
  all three platforms).
- The owner chose the contact for problem and security reports: the maintainer's email address (SECURITY.md,
  PRIVACY.md).
- Package metadata (installer links, AppStream, `.deb` fields, man page) now points at `www.filecat.eu`.
- Signing dry run pipeline 3177670199 passed with the throwaway certificate: build 884 s, sign 675 s; each of win-x64
  and win-arm64 signed 92 distinct files into 163 places and left 380 vendor-signed files unchanged.
- The owner confirmed that the eSigner plan allows every candidate to be signed in full (about 188 signatures per
  candidate). No separate signing pilot: the candidate's signing job signs one canary file first and stops on a bad
  credential.
- The full CI pipeline 3177746122 at `fc3cb09a7`, the first with the Windows ARM64 runner: 20 jobs passed. One Rendering
  test failed once on ARM64 and passed on retry (host load); `FolderCountLowerBoundTests`' refreshed variants failed
  twice on ARM64 against a fixed ten-second settle loop, and passed alone in the same VM at medium integrity (all seven
  variants in 11.5 s): the test now waits thirty seconds on its own clock. The packaging jobs were skipped.
- Merged: the release notes and their sources (with the check list C1-C16 settled), the 20 terminal and 26 desktop
  Disk usage P3 items (I-12 and I-14 deferred, I-09 partial: for the owner's decision), tests that keep their usual
  state out of the account's real folders (checked on Windows, Linux and macOS: the account's FileCat folders unchanged
  by whole suites), and a refused start that names the launch-guard step on Linux and macOS.
- The merged head's App, Rendering and Terminal suites at medium integrity on Windows: 4140, 1144 and 395 passed, none
  failed; Core, App and Terminal on Linux (WSL) and macOS, none failed.
- The full CI pipeline 3178254604 at `1562986b1`: 22 of 23 jobs passed, including every ARM64 job and the macOS
  packages; `ci:package-linux` failed in the installed terminal's PTY workflow. Two causes, both fixed with tests:
  a FileCat started without `--data` in a home with no `~/.local/share` yet put its listing scratch and hex originals in
  a shared `/tmp/FileCat`, which the first account to use it owned, so another account's filecat-tui refused to start
  (`d212ebd60`: the private root is the account's own local data, created with the state folders); and the X10
  mouse-report filter never engaged in the real host, because Terminal.Gui 2.6.0's parser takes `ESC [ M` for a mouse
  report it cannot read before it asks a key pattern, so a report's bytes were typed (C opens the Actions menu, which ended the
  workflow). The unit tests had fed a parser with mouse input off (`6c67e9e81`: the report is marked where the parser
  holds it; the X10 tests go through the toolkit's own input processor). The fixed package passed the installed PTY
  workflow on the Ubuntu VM in both states, 22 of 22 checks each.
- The release notes' last open item before the qualification, the smaller Disk usage and terminal UI changes, is
  written from the merged UX rows (I-08 to I-16).
- The owner moved I-14 (terminal viewer syntax highlighting) and the remaining I-09 work (typed paths in the
  private-index Disk usage breadcrumb) to a later release. The UX status record and the implementation resume list
  retain the behavior, missing work and design requirements.
- The owner moved a graphical dialog for refused Linux and macOS desktop starts to a later release. Version 1.1.0
  writes the reason and setup step to standard error; the implementation resume list retains the dialog's acceptance
  requirements.
- With the owner's approval, 1,061 matching, file-free test profile folders from each of the owner's Roaming and
  Local FileCat profile roots were moved to the Recycle Bin. The two roots retain their four other profiles each;
  an unsandboxed Recycle Bin query found all 2,122 matching folders there.
- G-READ (a) closed on the release branch with the [dated CAB fuzz record](../../validation/cab-archive/CAB_FUZZ_RUNS_1_1_0_20261210.md):
  six new Linux transports and fourteen equivalent carried ones meet every target, family and reach floor; Windows
  and macOS structured passes and all three required final-corpus replays pass. The original `publication-races` run
  reached 7,882.089503 CPU-seconds, above the 7,200-second release floor but below the scheduler's 8,280-second
  plan; it was sealed and verified at the release floor. The owner asked to shorten further CAB testing, so its
  redundant retry was stopped and no extra long fuzz was run. The seven source-to-main build-input changes were
  reviewed in the record and do not alter the exercised CAB paths.
- The owner reconnected the Silicon-Power 8 GB USB test stick to the Ubuntu VM. Its exact USB serial and size were
  checked; the existing NTFS partition was unmounted, and physical Gate 1 traces ran read-only. No overwrite
  was needed. The completed result appears below.
- Main pipeline 3181084703 at `ec0805c64` passed all 23 jobs on the four runners, including both Windows ARM64 jobs
  that had failed once on the earlier head. The Gate 1 validation driver now verifies cleanup of its own read-only
  mount probes after one probe remained mounted. The first physical run was interrupted during CI and is excluded;
  a fresh run of the 36 matrix slots began on the verified stick after CI finished (32 result-producing cases:
  17 desktop and 15 terminal, one desktop classifier diagnostic, and three no-op terminal slots).
- The [GA PC checklist](FILECAT_1_1_GA_PC_CHECKLIST.md) is drafted for the owner's final signed candidate. The
  release worker will fill its tag, source, manifest hash and private download link before the owner runs it.
- The site builder requires the stable `v1.1.0` tag to pack the source archives and check the candidate manifests'
  source against the tag. The GO sheet now places the final site build and uploader dry run after that owner-only tag,
  before any public upload; the candidate asset folder and site tooling can be prepared before the GO.
- The owner asked for the final Mac and GA PC checks to be ready to run. A Mac first-start script was staged for the
  owner (candidate ZIP and hash still pending), and a local Windows preflight helper checks the candidate's identity,
  hashes, signature, timestamp and browser mark before installation. Read-only host inspection found Windows 11
  26H2 build 26320.10022, [an Insider Beta preview](https://learn.microsoft.com/en-us/windows-insider/release-notes/beta/preview-build-26320-10022),
  and Smart App Control policy state `0`: this host does not meet the physical GA/SAC-On condition. The owner was
  asked to identify a suitable physical PC and chose another GA PC, using the Silicon-Power USB stick after Gate 1
  to carry the candidate and the check materials. The owner can download Setup and the manifest through that PC's
  browser for the download-mark check. Other release work continues.
- While the physical Gate 1 run continued, the owner requested P3 WEB-01:
  per-file counts on the public Releases pages. The [option analysis](../../website/WEB-01_DOWNLOAD_COUNTS.md)
  favors offline aggregation of the host's HTTP logs, with no dynamic endpoint if those logs suffice. A read-only
  FTPS directory listing found a dated compressed log archive; a bounded, in-memory sample confirmed HTTP method,
  status and numeric response bytes without printing visitor data or storing a log copy. The owner
  requires any dynamic-language fallback to be simple, secure and minimally exposed. WEB-01 is after GA and does
  not add a 1.1.0 release gate.
- At the owner's request, read-only readiness checks ran in parallel with the physical USB gate. The Windows 11
  x64 and Windows 10 VMs have their expected checkpoints and host capacity; the signed 1.0.0 Setup staged in the
  Windows 11 VM has a valid signature and verified hash, but that VM still needs a registered 1.0.0 installation
  for the upgrade check. The Mac has its root-owned launch guard and tools, and the Windows ARM64 VM is reachable
  with space for its package. No VM was started, changed or used to qualify candidate bytes in these checks.
- At the owner's request, the website publication setup was checked while physical Gate 1 continued. A fresh
  no-release build produced 20 static files; the pinned TLS 1.3 FTPS dry run found the expected `/public_html`
  root and zero uploads, replacements or extra server files. HTTPS returned 200 with matching SHA-256 for all 20,
  and the canonical redirects, HSTS and directory-listing refusals passed. A clean candidate-asset staging helper
  passed a synthetic 34-file smoke test; the signed bytes, stable tag and finished notes are still needed for the
  final release-page build and dry run. No 1.1.0 page, file or update feed was published.
- The owner asked for a first-time visitor review of README and the public homepage, keeping their release and
  platform messages in parity without more copy. `d16500d38` shortened README's start links, removed its premature
  claim that 1.1.0 was already public, added Linux Mint to its introduction and aligned the screenshot caption and
  platform wording with the site. The no-release site build changed only `index.html`; pinned FTPS publication saved
  the old home page and uploaded that one file. HTTPS returned 200 with SHA-256
  `e48fdab8c8010763bb2a220c7b80e7a0443a9bfbaf8b7f7c4542605ca5180847`, with redirects and HSTS checked.
  The 1.1.0 release page, files, download page and update feed remain unpublished.
- The owner asked for a compact human-readable last-update time in each page header, advanced on every page upload.
  `d6109e6b3` adds an explicit UTC build time to all HTML headers and the site manifest, and makes the uploader
  refuse missing, stale or non-advancing page times before publication. The same change shortened the homepage's
  repeated feature detail while retaining its benefit table, recovery caution, terminal section and visual gallery.
  All 104 website tests passed. A pinned FTPS dry run showed four HTML pages plus `site.css` and no other changes;
  those five files were backed up, published and verified over HTTPS. The homepage SHA-256 is
  `10940bf3905b7f013eb2cefbac9be5266d9952f3d7716b8df5961319ad7eceb2` and its visible time is
  10 Dec 2026, 21:19:19 UTC. The public 1.1.0 files and update feed remain held for the owner's decision.
- Physical Gate 1 completed at 22:33 CET: all 32 cases had the expected behavioral verdict and the exact
  whole-device baseline SHA-256 after each case; the final hash matched. A separate trace audit checked the
  device identity, classifier, case IDs, census, mount attempts and strace evidence with no error. The retained
  [trace and table](../../validation/TERMINAL_GATE1_MIXED_VERSION_2026-12-10.md) record the result. The USB
  partition was unmounted afterward. No further physical matrix run is needed.

## 11 December 2026

- Annotated `v1.1.0-rc.1` pins source `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19` (tag object
  `081757dc6672f00104825a4fe4bc37269ea02ddc`). Tagged pipeline 3182880964 ultimately passed all 23 automatic
  jobs. Windows Core passed after one retry of an allocation-limit outlier; Ubuntu portable-core passed after one
  retry following an abrupt VMware VM outage. No source or test change was needed.
- The one authorized candidate signing job 18862640966 failed at its first canary: SSL.com returned `invalid_grant`
  / expired authentication on Jsign's built-in attempts. The canary remained unsigned, no private draft was uploaded,
  and the later wincredman cleanup error was secondary. The tagged pipeline ended failed. No retry is authorized;
  the owner must check or refresh the protected eSigner credentials and explicitly authorize one retry. No secret
  value was inspected.
- The Windows Terminal, App and Core whole suites rebuilt from the exact tagged source and passed at medium
  integrity: 19,711 total, 17,025 passed, 2,686 skipped, zero failed/errors. The Linux and macOS package-job
  artifact ZIPs passed CRC, manifest-pinned local/remote hashes and the producer checks in the
  [partial qualification record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md). These are producer bytes only; the
  signed draft must still be compared after signing succeeds. No extra CAB fuzz or requalification ran.
- Windows 10 VM FileCat-W10 was readied headlessly at build 19045.6456 with 102.7 GiB free. Its old `0.0.0` test
  installation was removed with its own silent uninstaller; folder and uninstall registration were gone. The VM was
  shut down and verified Off. No signed candidate was installed. The owner USB kit and final website release inputs
  remain unstaged because the signed draft does not exist.
- With the tagged CI finished, Windows 11 x64 VM FileCat-FQ-W11 was prepared for the later upgrade check. Its old
  unregistered 1.0.0 test copy was removed with its own silent uninstaller. The staged 1.0.0 Setup matched its
  pinned SHA-256 `8A0DCD5F45EA0AB0094354789F2AEC82310DA3E06F7095A3AC16A0A271D43858` and had a valid
  signature; its silent install exited 0. FileCat 1.0.0 is now registered in the VM's uninstall list, the installed
  executable reports 1.0.0 and a valid signature, and no FileCat process remained. The runner process stayed up.
  The VM has **not** yet run a 1.1.0 upgrade or signed-candidate qualification.
- After the owner returned and explicitly said `retry`, a guarded preflight verified `v1.1.0-rc.1` at the pinned
  source, the original failed signing job, no prior signing retry and all 23 latest automatic jobs passed. The one
  authorized retry, job 18872723581, failed again. An in-memory classification of its trace found four
  `invalid_grant` and four `expired` responses; no raw trace or secret value was displayed or saved. The exact
  `v1.1.0-rc.1` draft package count is zero. No further retry is authorized. The owner was asked to check the
  SSL.com/eSigner account and protected GitLab authentication variables and to give a new explicit word only after
  correction. The [partial qualification record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md) retains the result.
- After the owner reset the protected SSL.com variables and confirmed their exact lowercase `signing` environment
  scope, the newly authorized signing job 18873092359 signed both Windows payloads and Setups, checked Windows
  signatures and negative controls, verified all three manifests, and uploaded the complete private candidate.
  The final `Verify every uploaded ID and server digest` step then failed on a GitLab connection timeout. The
  tagged pipeline remains red. The job's action-returned ID comparison was not rerun, but independent checks of
  generic package `filecat-drafts/v1.1.0-rc.1` (ID 80120301) found 34 distinct positive registry file IDs and
  verified every file's size and SHA-256 by re-download against the three manifests. No signing retry is needed.
  The checked local input is `E:\FileCat\.tmp\release-1.1.0\candidate-assets\v1.1.0-rc.1\`. Both Windows
  Setups report Authenticode `Valid`; all 12 Linux and five macOS draft files match the earlier producer bytes
  exactly. The [qualification record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md) gives the hashes and limits.
- The signed x64 Setup upgraded the Windows 11 VM's registered 1.0.0 baseline. Silent upgrade exited 0, registered
  version 1.1.0 and installed the exact candidate version with a valid signature; its uninstaller also had a
  valid signature. Silent uninstall exited 0, leaving no FileCat folder, registration or process. The GitLab
  runner stayed active. This check did not repeat CAB qualification.
- The Windows 10 VM booted headlessly at build 19045.6456. Its copied signed x64 Setup and terminal ZIP matched
  the private draft hashes. Silent install exited 0, registered 1.1.0 and installed a version-matched executable
  with a valid signature. The terminal ZIP extracted and its signed executable reported the exact candidate
  version. Silent uninstall exited 0 and left no folder, registration or process. The VM was shut down and
  verified Off with no assigned RAM. The release notes and DOWNLOAD.md Windows 10 support lines are supported.
- The signed Windows 11 x64 Setup was installed once more to compare the installed tree with the shipped Setup
  payload SBOM. All 403 named files matched their hashes; the only additional files were Inno Setup's
  `unins000.exe`, `unins000.dat` and `unins000.msg`. Installed executable and uninstaller signatures were valid.
  The second silent uninstall cleaned the folder and registration.
- On the test Mac's Windows 11 ARM64 VM, the private draft's signed Setup and terminal ZIP hashes matched.
  Installer signature and clean baseline passed. Silent install exited 0, registered 1.1.0 and installed the exact
  candidate version with valid executable and uninstaller signatures. The extracted terminal executable had a
  valid signature and reported the exact candidate version. Silent uninstall exited 0, leaving no folder,
  registration or process.
- The 10-file owner kit was built from the verified signed x64 Setup and Windows manifest. Before copying, the
  Silicon-Power USB was rechecked by disk number, model, serial, partition and NTFS volume, and the reviewed Gate 1
  PASS receipt was bound to its unchanged 32-case trace. The kit was copied to `G:\FileCat-1.1.0-GA-PC\` with
  per-file hash checks. It includes a direct private download page so the owner can download through the physical
  GA PC browser for the Mark-of-the-Web check; the stick's signed Setup is a backup copy.
- The signed macOS desktop ZIP matched the manifest SHA-256 and was copied to the test Mac with its hash pin.
  Remote SHA-256 matched; the staged owner first-start helper still matched its reviewed hash and passed
  `bash -n`. The owner still needs to run its two `sudo` steps and Finder first start; no password was requested
  or used by the worker.
- The owner could not switch from the locked FileCat CI Mac session to the earlier account at its lock screen.
  The worker verified the original account remained available for FileVault login, cleanly shut down the idle
  Windows ARM64 guest and temporarily disabled its auto-start agent. At the owner's explicit request the Mac
  restarted, the original account became the console user, and the worker re-enabled the VM agent and verified
  the ARM64 guest was reachable again. No password was inspected or entered by the worker.
- The owner ran the staged Mac first-start helper. Its result file reports the pinned desktop ZIP hash, a
  missing-guard refusal before profile write, and restored guard files. An independent `stat` found both guard
  files `root:wheel` with mode `0644`. Trying to execute the `.app` directory as a Terminal command produced
  “permission denied”; the bundle's executable permission and ad-hoc signature were valid. The worker opened
  the app through Launch Services, observed the running process, and the owner confirmed Help → About showed
  Version 1.1.0. No Gatekeeper dialog text was reported, so the record does not claim that prompt appeared.
- After the Mac reboot, the `filecatci` GitLab runner did not restart because that account has no active GUI
  login session. Its existing SSH key still works, but loading the runner LaunchAgent into the background user
  domain returned exit 5. GitLab's supported macOS runner setup requires a graphical login for that user.
  The tagged candidate's automatic jobs passed before the reboot; the remaining physical GA PC check does not
  use the macOS runner. The owner can restore future macOS CI capacity by signing in to `FileCat CI` once after
  resetting its password locally if needed. No password was handled by the worker.
- The owner signed in to `FileCat CI` graphically. SSH confirmed that account owns the Mac console, its existing
  `gitlab-runner` LaunchAgent is running in `gui/502`, and the runner process is active. A runner verification
  against GitLab returned valid. The owner can use Fast User Switching to return to `benny` while leaving
  this CI session signed in.
- The GA PC USB kit's run card now starts with the remaining Windows check rather than the completed Mac step.
  Its checklist says the candidate is ready and shows clickable private download links. `SHA256SUMS` was
  regenerated and independently rechecked for all nine other kit files; the signed Setup and Windows manifest
  retained their pinned hashes. The kit still contains ten files.
- The owner reported that all physical GA PC checklist steps passed. The returned USB preflight record reports
  Windows 11 Professional 26H2 build 26300.10075 x64, Smart App Control policy `1`, browser transfer and mark,
  candidate-matching Setup and manifest hashes, valid Authenticode and timestamp, and `Passed: true`.
  Its file hash and the distinction between automated fields and owner-observed UI checks are in the
  [GA PC result](FILECAT_1_1_GA_PC_RESULT_20261211.md). Microsoft lists the build in the GA channel; newer
  December updates were available. The owner has not yet given GO.
- The release notes' stable-tag text was filled with the pinned rc.1 source and the expected 37-file site count,
  derived from 34 verified draft files, two source archives and `SHA256SUMS`. The notes contain no WORKER marker or
  placeholder; their SHA-256 is recorded in the GO sheet for the promotion dry run after the owner's decision.
- The owner explicitly replied “GO; create and push v1.1.0”. The worker created annotated tag `v1.1.0` at the
  rc.1 source `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19` and pushed it to private GitLab with `ci.skip`.
  The remote tag object `3552006c9bc04c179220a86941a0372f6b0e0d88` matched the local object. The
  documentation-only `main` head remained separate from the package source.
- A read-only GitLab promotion dry run downloaded and checked all 34 private draft files, both tags, three
  manifests and the pinned release notes; it found no existing `v1.1.0` Release. The retained
  [receipt](evidence/promotion-dry-run-v1.1.0.json) has `ReleaseCreated: false`.
  A clean 1.1.0 site build produced 61 files, including 37 downloads and six HTML pages with the same visible
  UTC update time. The pinned FTPS dry run planned 41 uploads, 4 replacements, 16 unchanged and no deletions;
  it changed nothing. [Preparation details](FILECAT_1_1_PUBLICATION_PREP_20261211.md).
- The owner separately approved both the private GitLab Release and public website publication. The promotion
  tool created `v1.1.0` with 34 links to the unchanged rc.1 draft package, then `--verify-existing` downloaded
  and hash-checked all 34 Release links against the manifests. The [publication result](FILECAT_1_1_PUBLICATION_RESULT_20261211.md)
  retains both exact receipts.
- A fresh pinned-FTPS dry run still planned 41 uploads, 4 replacements, 16 unchanged and no deletions. The
  owner-approved upload saved the previous four HTML pages, published the 1.1.0 downloads and pages and both
  update feeds, then fetched every changed file over HTTPS: all 45 returned 200 with matching SHA-256. Redirects,
  HSTS and directory-listing checks passed. The visible page header time was `2026-12-11T10:57:20Z`; the exact
  site manifest and backup location are in the publication result.

## Distribution follow-up, 11–13 December 2026

- FileCat.eu became the public release source after the GitHub account suspension.
  The private GitLab repository holds the source. The public 1.1.0 Windows x64 Setup
  matched its published SHA-256 and had a valid Authenticode signature. Users of
  1.0.0 can upgrade from the website because that version's update check uses GitHub.
  [FileCat 1.1.0](https://www.filecat.eu/releases/1.1.0/)
- The permanent AppImage URL redirected to the versioned 1.1.0 asset and the download
  matched its published SHA-256. AppImageHub maintainers received the new URL and
  first-start instructions. [Permanent AppImage download](https://www.filecat.eu/download/latest/FileCat-x86_64.AppImage)
- The standalone Scoop manifest installed FileCat 1.1.0 on Windows 11. An upgrade
  from 1.0.0-preview.4 preserved the test data marker. The manifest and portable
  ZIP are hosted on FileCat.eu. [Scoop manifest](https://www.filecat.eu/scoop/filecat.json)
- Npackd restored and reviewed `filecat64` 1.1, its label for FileCat 1.1.0.
  AlternativeTo accepted the website and source-archive correction for moderation.
  Partner Center accepted the 1.1.0 installer and metadata for certification.
  Softonic accepted 1.1.0 for review, FossHub acknowledged the listing request,
  and Slunečnice received the version report.
  [Npackd version](https://www.npackd.org/p/filecat64/1.1)
  · [AlternativeTo listing](https://alternativeto.net/software/filecat/about/)
  · [Microsoft Store listing](https://apps.microsoft.com/detail/xpddh26h8bfntp)
- The Debian ITP published the corrected upstream links. Kali recorded feedback
  after the request was reopened and the new upstream links were added.
  The Debian packaging blockers remain .NET 10 and Avalonia dependencies.
  [Debian ITP update](https://bugs.debian.org/cgi-bin/bugreport.cgi?bug=1156245;msg=12)
  · [Kali update](https://bugs.kali.org/view.php?id=10005#c22298)
- The signed FileCat.eu APT repository shipped 1.1.0 for Ubuntu 24.04 and Mint 22.x
  (`noble`) and Ubuntu 26.04 (`resolute`). Public installs and upgrades were
  verified. On 13 December, the 1.1.1 repository gained signed AppStream metadata.
  APT and AppStream found FileCat on Ubuntu 24.04, Ubuntu 26.04, and Mint 22.3
  with and without the package installed. [FileCat APT repository](https://www.filecat.eu/apt/)
- Seven Ubuntu 27.04 review source packages rebuilt offline in a clean chroot.
  FileCat 1.1.0 built against those packages, launched, and rendered a PDF in its
  normal sandbox. The official-archive-only build still lacked nine NuGet
  inputs, and the original Foxit font masters remain unverified. Official archive
  work for Debian, Ubuntu and Mint was put on hold. The review bundle was retained locally.

## Arch Linux

- The AUR query returned no match for `filecat` or `filecat-bin` on 11 December
  2026. The `filecat-bin 1.1.0-1` recipe downloads the verified FileCat.eu Linux
  tarball. Arch x86_64 QA passed the upgrade from 1.0.0, package integrity,
  pacman's automatic provisioning of both root-owned launch-guard locks,
  graphical launch and removal. `namcap` reported warnings in the bundled
  upstream binaries. AUR rejected the configured SSH keys, so submission awaits
  an AUR account with a registered key. AUR publication is on hold while new
  account registration is closed. [Registration status](https://aur.archlinux.org/register).
  [AUR query](https://aur.archlinux.org/rpc/v5/info?arg%5B%5D=filecat-bin&arg%5B%5D=filecat).
- Published the signed Arch Linux x86_64 package `filecat-bin 1.1.0-1` on
  FileCat.eu on 11 December 2026. Arch QA with an isolated pacman keyring and
  required signatures verified a clean install from the public download and
  an upgrade from 1.0.0 using the public package URL. Pacman rejected the
  package without its detached signature. The installed files and launch guard
  passed verification. [Package and install instructions](https://www.filecat.eu/arch/).
- The signed FileCat pacman repository is live for Arch x86_64. The same Arch QA
  instance upgraded FileCat 1.0.0 to 1.1.0-1 with `pacman -Syu`, completed a clean
  repository install, and verified the signed files index with `pacman -Fy`.
  Pacman rejected a copy of the repository index with its signature removed.
  [Repository instructions](https://www.filecat.eu/arch/).
- The Windows task **FileCat Arch repository publisher** runs at sign-in and
  every 15 minutes while the publisher account is signed in. It reads the public
  stable feed, builds from the checksummed Linux tarball, signs the package and
  indexes with the existing archive key, and verifies the new snapshot before
  switching the live route. The initial publish and the scheduled-task run both
  succeeded. Its latest log is under `%LOCALAPPDATA%\FileCat\ArchPublishing`.
