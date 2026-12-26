# FileCat 1.1.0 — release plan

Prepared on 9 December 2026 from `main` at `4881043e0`, whose GitLab pipeline 3176860556 passed all 15 jobs. FileCat 1.1.0 is
made the way 1.0.0 was: release-candidate tags, a signed candidate, qualification on Windows, Linux and macOS, the
owner's GO, the tag `v1.1.0`, and a release that holds the candidate's exact bytes. Because GitHub is unreachable,
the release record is a **private GitLab Release**, the signed drafts are the project's generic packages, and the
public downloads are on the owner's website, `www.filecat.eu`. Steps marked **Owner** are the owner's own; nothing else waits on them.

## Scope (the owner's decisions of 9 December 2026)

- Everything on `main` ("everything we have in main branch, all functionality"): the terminal UI, CAB reading and
  writing, password-protected ZIP members, legacy ZIP and RAR 4 names, the Disk usage and terminal UX work, settings
  import, Open with, and the rest listed in the release notes. CAB writing, once planned as 1.2.0, ships in 1.1.0.
- Added: Windows 10 support (D-58, branch `win10-installer`); per-mount listing queues on Linux and macOS, so a hung
  mount stops only its own listings; the 46 pending P3 items of the UX spec; the terminal UI packages as release files.
  The owner moved I-14 (terminal viewer syntax highlighting) and the remaining part of I-09 (typed private-index
  breadcrumb paths) to a later release on 10 December; their implementation requirements remain in
  `docs/IMPLEMENTATION_STATUS.md` and `docs/validation/UX_SPEC_IMPLEMENTATION_NOTES.md`.
- **Launch guard:** kept as it is and documented. The Linux AppImage and desktop tarball need the guard's root-owned
  `/run/lock` files, which the `.deb` creates; macOS needs `sudo install-launch-guard.sh` once.
- **Website and update check:** GitLab stays private; the public home is the owner's website, `www.filecat.eu`: a
  simple site in the spirit of the README, with each release's page, files, packed sources and SHA-256s. 1.1.0's
  update check asks `https://www.filecat.eu` instead of GitHub and, as before, only offers the release page; in-app
  download and installation are left for a later release.
- **macOS:** ad hoc signed, as in 1.0.0. The terminal's notarized-launch gate (gate 3) is waived for 1.1.0 and named
  in the notes; notarization comes with the website.
- **Linux live-disk scans:** qualified on a physical USB drive (terminal gate 1), then enabled again.
- **The owner's own checks:** the GA PC checklist on the final candidate. The consent walkthrough and the phone
  disconnect (terminal gate 4) are not repeated: "they are not needed, been tested before, new commits do not touch
  it".
- **Windows ARM64:** a Windows on Arm VM on the test Mac, registered as the project's `windows-arm64` CI runner.

## What stops a signed candidate today

1. The candidate path is pinned to 1.0.0: `ci.yml`, `publish.ps1`, `package-linux.sh`, `package-macos.sh`,
   `Select-ReleaseAssets.ps1` and the draft checks accept only `v1.0.0-rc.N`. A `v1.1.0-rc.1` tag would build unsigned
   packages named `1.1.0-rc.1` and draft nothing. The scripts become version-generic; the job conditions in `ci.yml`
   name 1.1.0 (the GitLab translation reads only literal `startsWith` conditions).
2. On GitLab, the `package` job's signing pre-check refuses because the job was not started by hand, so the signing
   job could never run. The check gains a pre-flight mode.
3. Promotion and the public release checks talk only to GitHub. A GitLab promotion checks the candidate's drafts
   against the manifests the GO names and, on the owner's word, creates the Release with links to those files.
4. The Windows x64 runner builds the ARM64 payload, but its Visual Studio lacks the MSVC ARM64 build tools (checked
   on 9 December 2026). They are added to the runner VM with the owner's OK.
5. Smaller: a GitLab draft helper's error message, and the terminal package scripts' refusal of candidate versions.

## Product findings that the release must settle

- The desktop's launch guard is not exercised by CI (`--version` returns before it); the documented first-start
  steps are tested on a clean Ubuntu and a clean macOS account.
- A refused desktop start on Linux and macOS writes its reason and setup step to standard error in 1.1.0. The owner
  moved a graphical dialog for that refusal to a later release on 10 December; the implementation resume list keeps
  its acceptance requirements.
- A new FileCat refuses to start while an older one runs; the notes say so.
- The F5 copy destination is literal by default; 1.0.0 expanded `~` and variables. The notes say so.
- The update check asked GitHub only, which now answers 404, so it reported that no release exists.
- Documents and distribution metadata still point at GitHub; 1.1.0's documents point at `www.filecat.eu` instead.
  WinGet, Scoop, AUR, APT and the Store are not part of this release.

## Release tracking

`FILECAT_1_1_RELEASE_*` follows the CAB gates through `eng/validation/validate_cab_release_register.py`. 1.1.0
takes the writing gates as well as the reading ones; the 1.2.0 folder is retired or re-scoped. G-READ (a) and (e)
are closed with their records, including the [1.1.0 fuzz runs and source-to-main input review](../../validation/cab-archive/CAB_FUZZ_RUNS_1_1_0_20261210.md).
The CAB lanes are not run again on the 1.1.0 candidate: the owner decided on
2026-12-10 that CAB, qualified through ROUTE-FINAL (`347b1632e`, G-REQUAL on candidate 8c59) and fuzzed, needs no
third round; every CI run of the candidate still runs the CAB case inventory on Windows, Linux and macOS. Candidate
records, qualification, decisions and the GO cover sheet live beside them in documents the validator does not parse.

## Steps

| # | Step | Who |
|---|---|---|
| 1 | Candidate-path fixes (version-generic scripts, the pre-flight check, the GitLab promotion, small fixes) with their tests; GitLab CI files regenerated | Worker |
| 2 | Scope work: Windows 10 merge, launch-guard documentation and tarball script, Linux gate 1 and live scans, the website update channel, per-mount queues, the 46 P3 items, terminal packages in the release pipeline, macOS test isolation, the inventory's check list | Worker |
| 3 | Windows on Arm VM and its CI runner on the test Mac; the MSVC ARM64 build tools on the x64 runner VM | Worker (the ISO download is announced first); **Owner's OK** for the x64 runner change |
| 4 | Release notes, their sources (the change log), README and download page, tracking documents with the validators passing | Worker |
| 5 | The batch checked on Windows, Linux and macOS | Worker |
| 6 | GitLab settings: protected `v*` tags, the signing approvers variable, pipeline variables for Owner | Worker (allowed by the owner) |
| 7 | The five eSigner variables, protected and masked | **Owner** |
| 8 | Signing dry run on GitLab with the throwaway certificate | Worker; **Owner** starts a signing-environment job |
| 9 | Merge into `main` and push | **Owner's OK** |
| 10 | The website: the hosting reviewed, HTTPS and redirects, the static site and update files prepared | Worker; **Owner's OK** for hosting changes and for each publication |
| 11 | Tag `v1.1.0-rc.N`, one OK per candidate | **Owner's OK** |
| 12 | Start the signing job within 7 days of the tag pipeline | **Owner** |
| 13 | Drafts checked; candidate qualified on Windows 11, Windows 10, Windows on Arm, Ubuntu and macOS; terminal gates; the Windows whole suite (CAB is not requalified: the owner's decision of 2026-12-10) | Worker |
| 14 | GA PC checklist on the final candidate | **Owner** |
| 15 | GO cover sheet | Worker |
| 16 | GO | **Owner** |
| 17 | Tag `v1.1.0` (its pipeline refuses to build a stable tag) | **Owner**, or the worker on the owner's word |
| 18 | Promotion dry run, then the private Release `v1.1.0` | Worker; **Owner's word** creates it |
| 19 | 1.1.0 on the website: page, files, packed sources and update file, each file checked against the manifests | Worker; **Owner's OK** to publish |
