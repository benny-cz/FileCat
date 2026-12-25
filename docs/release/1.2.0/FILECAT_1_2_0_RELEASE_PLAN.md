# FileCat 1.2.0 — release plan

Prepared on 17 December 2026 from branch `release/1.2.0` (merge request !5 into GitLab `main`, which it leaves at
`c4b68de88` until the owner's OK). FileCat 1.2.0 is made the way 1.1.0 was: a release-candidate tag `v1.2.0-rc.N` on
`main`, a signed candidate, qualification of the installed packages on Windows, Linux and macOS, the owner's GO, the
tag `v1.2.0`, a private GitLab Release holding the candidate's exact bytes and the public pages on `www.filecat.eu`.
Steps marked **Owner** are the owner's own; nothing is published without the owner's OK.

## Scope

- Work packages A–R of the [post-1.1.0 plan](../../design/FILECAT_POST_1_1_IMPLEMENTATION_PLAN.md), by the owner's
  scope change of 16 December 2026, as listed in the [draft release notes](RELEASE_NOTES_1.2.0.md). A route whose
  safety or installed gate does not pass keeps its capability off or is documented as unavailable.
- The owner's workflow of 16 December: development, focused checks, one final whole-solution run with the App tests
  unelevated and an independent branch review before integration into `main`; the candidate is chosen and tested at
  the release stage, and the 9 December carry-over rule applies only to genuinely unchanged checks.
- Stays as decided: DEC-03 (no macOS administrator editing), DEC-14 is 1.0.0's alone (a new waiver is a new owner
  decision), route-specific capability gates, permissions routes off until each is qualified and the owner enables it.
- Not published with 1.2.0: the Flatpak and its host service (J), direct ecryptfs state support (O). The Fedora RPMs
  with FileCat's signed DNF repository (I) and the Linux ARM64 packages are part of 1.2.0 by the owner's scope decision
  of 18 December 2026 ([Linux as a stable platform](FILECAT_1_2_LINUX_STABLE.md)); the release pipeline builds and checks
  them, and publishing the DNF repository needs the owner's OK.
- Linux becomes a stable platform on every Linux system FileCat supports (owner, 18 December 2026), each once the
  candidate passes the evidence in [Linux as a stable platform](FILECAT_1_2_LINUX_STABLE.md); step 7 covers those systems
  and routes, and step 15 switches the published pages from 1.1.1's preview wording.

## Ready on the branch

- **Candidate path.** `ci.yml` admits `refs/tags/v1.2.0-rc.*` in all ten RC predicates; the GitLab files are
  regenerated, and the dry run checks that a 1.2.0 RC tag publishes the unsigned candidate payload and reaches the
  manual signing job, while the release branch, the stable tag `v1.2.0` and a later feature line (`v1.3.0-rc.1`) do
  not.
- **GUI acceptance of H and the changed surfaces.** The [real-window audit](../../validation/POST_1_1_GUI_AUDIT_2026-12-17.md)
  reproduced the owner's destination-button glitches and ten more findings, fixed each with a regression test that
  fails without the fix, and rechecked them on development builds dev.2–dev.6 in a disposable Windows 10 VM.
- **Independent review** of the branch diff: findings fixed (audit row 10).
- **Whole solution, Windows host, unelevated:** recorded in the [status](../../IMPLEMENTATION_STATUS.md) for
  `cf14df585`; the final source's run and merge-request pipeline are recorded with the candidate.

## Steps

| # | Step | Who |
|---|---|---|
| 1 | Final source: whole-solution run with the App tests unelevated, merge-request pipeline green (a lone load-related failure on a CI VM is retried once and recorded) | Worker |
| 2 | Merge request !5 into `main` (merge commit) and push | **Owner's OK** |
| 3 | `main`'s pipeline green on the merge commit | Worker |
| 4 | Tag `v1.2.0-rc.N` on that commit, one OK per candidate | **Owner's OK** |
| 5 | Start the protected signing job (`sign-candidate`, environment `signing`) within 7 days of the tag pipeline | **Owner** |
| 6 | Drafts checked against the three producer manifests; hashes, SBOMs and signatures recorded | Worker |
| 7 | Installed candidate: Windows 11 x64 and Windows 10 x64 (Setup and portable, clean install, upgrade from 1.1.1, removal), Windows on Arm (the Mac's VM when no CI job runs), Linux on each system and route in [Linux as a stable platform](FILECAT_1_2_LINUX_STABLE.md), macOS (ad hoc `.app`); filecat-tui Setup (F) on x64 and ARM64; the changed A–R surfaces in real windows; TUI Help at 80×24 and 60×18 | Worker |
| 8 | Screen readers on the claimed routes (NVDA, Orca, VoiceOver), recorded separately from UI Automation dumps | Worker |
| 9 | The Windows whole suite on the exact tagged source; carry-over decisions for unchanged evidence | Worker |
| 10 | The owner's own checks on the final candidate (as the 1.1.0 GA PC checklist, if wanted) | **Owner** |
| 11 | GO cover sheet: candidate, what passed, what was carried over, open gates and their dispositions | Worker |
| 12 | GO | **Owner** |
| 13 | Tag `v1.2.0` | **Owner**, or the worker on the owner's word |
| 14 | Private GitLab Release `v1.2.0` from the candidate's drafts; the release notes' placeholders filled from the signed manifests | Worker; **Owner's word** creates it |
| 15 | `www.filecat.eu`: release page, files, packed sources, SHA-256s and the update file, each checked against the manifests | Worker; **Owner's OK** to publish |
| 16 | The channels 1.1.1 used (APT, pacman, Scoop, the Snap preview), each updated only as and when the owner decides | **Owner's OK** per channel |

## Open until their gates pass

Signed Windows artifacts; installed-candidate checks per platform and architecture; native fixtures for the claimed
TV gates; permissions routes (M); Flatpak publication (J); direct ecryptfs admission (O); the RPM signing key and the
DNF repository's publication (I); the owner's capability decisions; the owner's own look at the fixed destination
buttons. Decided by the owner on 18 December 2026: Fedora 45 and Ubuntu 26.04 ARM64 are stable with the Btrfs and ARM64
capability limits listed (CG-1); the ARM64 AppImage carries FileCat's own build of the AppImage runtime; the Linux arm64
packages are built and tested natively on an arm64 runner; no Linux package loads .NET startup hooks.
