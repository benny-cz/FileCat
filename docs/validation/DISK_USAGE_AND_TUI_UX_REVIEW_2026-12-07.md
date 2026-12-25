# Disk Usage (desktop and terminal) and terminal UI: UX/UI review

Revision 26 · 8 December 2026 · source `main` at `475af9fce` · requested by the owner · reviewer: Claude

This document is the implementation spec for the desktop Disk usage window and the terminal UI. Revisions 2–26 answer rounds
1–25 of an independent review (Appendix B). Appendix A maps the IDs used by earlier revisions.

## Scope and method

**Desktop Disk usage window** (the `Disk usage…` command; window title "Disk space — FileCat"). I drove the real app once on
Windows 11, unelevated, with an isolated `--data` folder and the default theme (System, which was dark). Two data sets:

- A fixture with 2,335 file paths (2,501 paths in all): deep paths, long and Unicode names, hard links, a sparse file, a
  junction and an unreadable folder.
- A source tree with 16,180 paths.

Window sizes: 1180×780 (the default), 1000×700, 1600×1000, 1920×1200 and 380×430. Covered: Treemap, Sunburst, Table, the
color legend, Coverage details, Volume capacity, Analysis actions, drill-down, selection and keyboard navigation. The owner
works on this machine, so later desktop checks should run headless.

**Terminal UI.** A Linux human-check build of the same commit, driven in a real PTY (WSL with pyte) in five modes:

- 80×24 truecolor
- 80×24 16-color
- 60×18 with `LANG=C` and `NO_COLOR=1`
- 100×30 ASCII
- 120×40 truecolor

The fixture had the special cases above plus a FIFO and a name containing an escape sequence. Every main screen was visited,
and the keys a Unix user presses by habit were tried on the panels.

**Code review.** Three read-only reviewers covered the desktop Disk space window, the terminal's feature screens, and its
Operations, remote, Registry, MTP, permission and recovery screens. I read the terminal core myself, and re-checked every
Critical and High finding in the code. Independent reviewers, a new one for each round, then reviewed this document in
twenty-five rounds (Appendix B).

**Not covered** (findings that depend on these say "Check"):

- No real terminal emulator was used: the PTY harness emulates a generic xterm (pyte). Windows Terminal, conhost,
  PowerShell, GNOME Terminal, Konsole, xfce4-terminal, kitty and macOS Terminal were not run, and no non-US keyboard
  layout was exercised.
- Screen readers were not run, for the desktop or the terminal.
- macOS was not run.
- Unicode coverage was limited to precomposed Latin, two CJK characters and one simple emoji.
- The terminal's disk usage ran on at most 331 paths.
- The desktop was seen in its dark theme at the default content size only.

**Evidence.**

- Images, PTY frames and the palette script (`palette_math.py`) are in
  [`evidence/ux-review-20261207/`](evidence/ux-review-20261207/): frames under `frames/‹run›/`; desktop captures at the folder's root
  (`gui-01` to `gui-11`) and under `gui/`.
- Copied frames show the local account name as `fcusr`.
- The terminal images are renders of captured frames; CJK and emoji glyphs appear as boxes because of the renderer's font.
- The capture scripts are in the ignored `.tmp/ux-review-20261207/scripts/` folder. The evidence folder belongs to this
  document, and is committed with it.

## How to read this document

**Severity** is the impact:

- **Critical**: data loss through an unreviewed or inaccurately reviewed action, or a crash.
- **High**: one of these:
  - the primary task is impaired at the default settings;
  - an action is wrong or unreviewed;
  - a keyboard trap;
  - wrong facts;
  - a security weakness.
- **Medium**: misleading or confusing UI, essentials clipped at common sizes, or real workflow friction.
- **Low**: cosmetic issues, wording, or minor inconsistencies.

**Priority** is the fix order, independent of severity:

- **P1**: milestones 1–3 in §1.3.
- **P2**: milestone 4.
- **P3**: when the area is touched.

**Verified:**

- `Live`: seen in the running app.
- `Code`: traced in the source by the author.
- `Code*`: traced by a read-only code reviewer. The author spot-checked a sample, and all of those held.
- `Check`: plausible, but needs the runtime check named in the cell.

**Before fixing a `Code*` or `Check` finding, verify it.**

**Numbering.** Critical and High findings are numbered by priority, then area, in one table each. Medium and Low findings are
numbered by area, then priority, in one table per area. The index tables link to the details. IDs have stayed the same
since revision 4: findings added later take the next free number of their severity (H-18 and H-19), and a finding
whose priority changed later keeps its number (M-12, M-58 and M-72 are now P1).

**Color math** (H-02, §3). Contrast is the WCAG 2 ratio of relative luminances. Color distance (ΔE) is the Euclidean distance
in OKLab. Color-vision simulation uses Machado 2009 at severity 1.0. Colors are flattened over `Window` before any measurement.

## 1. Summary

### 1.1 Why the desktop Disk usage window feels messy

The measurements are careful and correct. The presentation is what fails: the window is laid out like an audit instrument,
so every fact, caveat and rarely used action gets the same weight as the answer the person came for, which is "where did my
space go, and what can I do about it?".

1. **The visualization gets the leftovers (H-01).** At the default 1180×780:
   - twelve rows above the chart hold about 23 controls;
   - a three-row basket bar sits below the table;
   - the treemap is an 840×130 px strip, and the table shows one row.

   WinDirStat, WizTree and DaisyDisk do the opposite: the chart is the window.
2. **Nothing guides the eye (M-01).** Every control is the same gray button. "Analysis actions" inserts a row of
   nine more buttons instead of opening the planned menu.
3. **The first result screen says almost nothing (M-02, M-04).**
   - After scanning one folder, the table holds a single row: the folder.
   - The orange "Partial results" badge shows during every scan, and afterwards on every level.
4. **The chart is flat and muddy (H-02, M-10, M-07).**
   - In every theme and color mode the fills are near-identical (the closest file-type pairs are about ΔE 0.01 apart in OKLab, and depth 0 sits 0.003–0.006 from the shared gray).
   - Folders are gray, and the legend's swatches look like checkboxes.
   - The sunburst is a small unlabeled ring.
   - The table has no percentage bars and no icons.
5. **It speaks engineering language (M-03, M-05).** "On disk — reported: 94,4 MiB known", "Active metric",
   `\\?\` paths. Coverage details never names the folder that could not be read, or why.
6. **Behavior is inconsistent.**
   - The chart and the table show different levels, and arrow keys jump (M-08).
   - There is no context menu (M-12).
   - Esc in the search box asks to close the window, or closes it outright (H-03).
7. **A setup form comes first (M-09).** It shows implementation options, with Start far from the path.

### 1.2 Where the terminal UI falls short for Unix power users and visual users

The terminal UI is safe, rich and carefully guarded. Its strengths:

- reviews before writes
- escaped hostile names
- `NO_COLOR` and `LANG=C` fallbacks
- tabs, history and marking masks
- Find, Compare, Sync, Checksums, archives and remote folders

It does not yet *feel* better than mc, ranger or ncdu:

1. **It speaks its own key language (M-47, M-35, H-08, M-48, M-36, M-50).**
   - `q` and `?` do nothing anywhere.
   - `j`/`k` do nothing, and `h` opens Checksums.
   - The viewer has no `q`, Space or `b`, ignores Shift+N, and opens a prompt on `g`; like file diff, it prints TAB as
     `\u{9}` and doubles every `\`.
   - There is no type-ahead, and prompts have no Tab completion or history.
   - Ctrl+C copies on one page and cancels on the next, and nothing reaches the real clipboard.
2. **It shows too little at 80×24 (M-33, M-34, M-46).**
   - The dual view shows names only, while 60–79 columns show sizes.
   - Marked items show no total size.
   - Below 60×18 nothing works, which rules out tmux splits.
3. **The look is flat and fixed (M-37, M-39, M-40, M-45).**
   - Three near-identical grays; titles and summaries styled like the focus bar; one-color footers; ASCII bars.
   - The desktop has eight themes; the terminal has one fixed look.
   - Windows, SSH and tmux usually get 16 colors.
   - The 16-color palette loses whole rows on Solarized and Nord.
4. **Terminal hosts, Windows and non-US keyboards get in the way (H-17, H-14, H-15).**
   - Every Windows path shows doubled backslashes (`C:\\Users\\…`).
   - Terminals and desktops on every platform take advertised keys: F1 and F10 in GNOME Terminal; Ctrl+Shift+W, which
     closes the host pane or tab, or arrives as FileCat's own Ctrl+W; Ctrl+Tab; and every Alt chord in macOS Terminal.
   - AltGr characters such as `\` and `@` may never reach a prompt.
5. **It explains instead of showing (M-49, L-29).** Help is a 264-line prose atlas that cannot be searched, and
   status lines outlive their truth.
6. **Several defects endanger real work:**
   - an unreviewed sync after a compare finishes under Help (C-01);
   - a background server question that trusts a new host key on one stray letter (H-18);
   - exact name pairing on case- or normalization-insensitive targets (C-02);
   - archive passwords without capitals (H-06);
   - dropped results and stuck pages around Help (H-07, H-09);
   - Help promising a Recycle Bin copy on Windows Replace (H-10);
   - a false "nothing interrupted" (H-11);
   - unreviewable destructive lists (H-12);
   - an unescaped error text (H-13).

### 1.3 Implementation order

1. **Milestone 1: safety and Windows basics.**
   - C-01, C-02, H-10, H-13, H-12, M-44, H-16,
     H-18 with M-72, and H-19 (desktop)
   - H-07 with its family: H-09, M-38, M-41, M-42, M-43,
     and M-58, whose Stay its return stack provides and the test of C-01 needs
   - H-11, H-06, H-17, H-14, H-15, H-03
   - the normalization-twin part of M-66, which the C-02 and H-12 tests need
2. **Milestone 2: desktop Disk usage redesign.**
   - Layout and wording: H-01, M-01 with M-12, M-02, M-03, M-04, M-05
   - Charts and table: H-02, M-06, M-07, M-08, M-09
   - Indexed view: H-04, H-05
   - Also: I-01
3. **Milestone 3: terminal look and Unix ergonomics.**
   - Look: M-39, M-45, M-40, M-37
   - Viewer and prompts: H-08, M-35, M-36
   - Density: M-33, M-34
   - Disk usage: M-27, M-28, M-29, M-30
4. **Milestone 4:** the remaining P2 findings, including accessibility (M-65, M-19) and Unicode (M-66).
5. **P3:** when the area is touched.

## 2. Findings

2 Critical, 19 High, 75 Medium and 68 Low findings, and 16 improvements. Critical, High and Medium findings each have a fix and a "done when" test; Low findings carry a short fix.

### 2.1 Critical

| ID | Pri | Area | Finding | Verified |
|---|---|---|---|---|
| [C-01](#c-01) | P1 | TUI (Critical on Windows, High on Linux and macOS) | A finished subfolder compare replaces Help or Quit with the Sync review, so the next Enter starts an unreviewed sync | Code (a timing race; reproduce in a PTY) |
| [C-02](#c-02) | P1 | TUI and desktop (all platforms) | Compare and Sync pair names exactly on case- or normalization-insensitive file systems, so Mirror can remove the target's only copy | Code (pairing and the planner); Check (Mirror on each platform) |

<a id="c-01"></a>
#### C-01 · P1 · TUI (Critical on Windows, High on Linux and macOS) · A finished subfolder compare replaces Help or Quit with the Sync review, so the next Enter starts an unreviewed sync

- **Problem.** `FinishTreeCompareCore` sets `_page = Page.SyncReview` whatever page is showing. Enter closes Help and means Stay on Quit, but on the Sync review Enter submits the proposed plan. On Windows fixed, removable and RAM-disk volumes `CanReplaceReviewed` is true, so the default Update plan replaces older target files, and a Windows Replace deletes the old file (H-10): one stray Enter is an unreviewed overwrite that cannot be undone. On Linux and macOS `CanReplaceReviewed` is false, so the same Enter only copies new files.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:94-104`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:107-112`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:182`, `src/FileCat.Terminal/LocalTerminalSession.Compare.cs:41`, `src/FileCat.Terminal/LocalTerminalSession.Compare.cs:161-169`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:276`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:333`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveEdit.cs:246`, `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:148-149`, `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:187`, `src/FileCat.Terminal/LocalTerminalSession.cs:1906`, `src/FileCat.Terminal/LocalTerminalSession.cs:1946`, `src/FileCat.Terminal/LocalTerminalSession.cs:1950-1973`, `src/FileCat.Terminal/LocalTerminalSession.cs:2032-2034`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:73`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:89`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:133`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:143-158`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:133`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:151`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:137`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:193`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:211`, `src/FileCat.Terminal/LocalTerminalSession.PermissionMode.cs:124`, `src/FileCat.Terminal/LocalTerminalSession.PermissionMode.cs:143`, `src/FileCat.Terminal/LocalTerminalSession.cs:2438`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveRecovery.cs:72`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:91`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:359`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:362`, `src/FileCat.Terminal/LocalTerminalSession.cs:2542`, `src/FileCat.Platform.Windows/WindowsFileOperations.ReviewedReplace.cs:26`, `src/FileCat.Core/FileSystem/FileSystemOperations.cs:478`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:134-138`, `src/FileCat.Terminal/LocalTerminalSession.RemoteTransfer.cs:127`, `src/FileCat.Terminal/LocalTerminalSession.RemoteTransfer.cs:284-294`
- **Fix.** Switch to the Sync review only while the Comparing page is still showing. Otherwise keep the current page, make the Sync review the return target of Help or Quit, and post "Compare finished: review the synchronization plan". This is one case of the H-07 mechanism.

  A held key cannot be told from repeated presses: without the kitty protocol, terminals report no key release, and a keyboard's first repeat comes after whatever delay its user set. So instead of timing keys, a page asks for one more, deliberate key when its submitting key may be a repeat, or meant for another page. That is the case when the page became current, or ready to submit, after a wait or a switch, and:
  1. **the key that started the wait is one of the page's own submitting keys:** the compare's Enter (`LocalTerminalSession.Compare.cs:41`) before the Sync review, while the Comparing page ignores Enter (`:161-169`); the Enter that begins a remote or archive edit's commit review before its read finishes (`RemoteEdit.cs:276` and `:333`, `ArchiveEdit.cs:246`); and F or B before the hex recovery detail page that a failed apply returns to (`HexRecovery.cs:148-149` and `:187`); or
  2. **no key of the user's started it:** an overlay (Help, Quit, Key capture, the Actions menu, a remote prompt or Operations) closing onto the page. The page-actions menu of H-14 is not one of these: the key it sends is the user's own choice, so it skips the 250 ms start, while the page's readiness checks, the other conditions here and its typed words still apply; or
  3. **one of its submitting keys arrived during the wait:** the copy, move and delete reviews after the Capturing page (`LocalTerminalSession.cs:1906` and `:1946`, `Delete.cs:73` and `:89`); the copy and move review while it prepares again, after every edit and after F2–F7 (`LocalTerminalSession.cs:1950-1973`), when it ignores Enter, F8 and F9 (`:2032-2034`); the delete review during its own checks; the server transfer review, which ignores Enter, F8 and F9 until `PrepareRemoteTransferAsync` has finished (`RemoteTransfer.cs:127`, `:284-294`); every other page among the load sites of H-07 that ignores its submitting key while it loads; and every page whose submitting key was dropped while the terminal was smaller than 60×18 (`LocalTerminalSession.cs:232`, `:262-268`), which becomes ready to submit when the terminal grows; the Windows grant and removal, Linux ACL and permission-mode reviews during their preparation (`WindowsGrant.cs:133`, `LinuxAcl.cs:137` and `:193`, `PermissionMode.cs:124`; a Linux ACL removal starts from the ACL page, the others from a form); the cleanup confirmation and the archive recovery review during theirs (`LocalTerminalSession.cs:2438`, `ArchiveRecovery.cs:72`); and the hex editor's interrupted-save page (`Hex.cs:91`, `:359` and `:362`).

  A page whose wait neither started with one of its submitting keys nor saw one arrive takes its next key as usual: the user watched it become ready.

  On such a page, its submitting key (Enter, or the letter the page submits with, such as Y, D, F or B) opens a question on the status row that names the action, for example "Queue the synchronization? Y queues it, Esc goes back". The question is answered only by a key that cannot have opened it, and never by a letter after a letter: Y when Enter or an F-key opened it, Enter when a letter did; the question says which. Pressing the key that opened it again leaves it open, and any other key but the answer closes it without acting, so a held or repeating key never starts, queues, grants, removes or commits anything, whatever its repeat delay and rate. Where the plan's approval already asks for a typed word (Sync's `delete` for permanent removal, and the words of M-44), the word is asked instead, and a held key cannot type it either. A word typed before its page became ready never counts: every word field is cleared when its page becomes ready, after a capture, a preparation or its checks, so `delete` typed while the delete review still checks deletes nothing. It is cleared too whenever an overlay closes onto its page, because the key that closed the overlay may still repeat; the page-actions menu, whose key is the user's deliberate choice, leaves it as typed. For its first 250 ms such a page ignores every key except Esc, so keys typed for the page before it do not act on it. The footer and Help say that the submitting key asks first. The question takes its answer key in either case, so Shift+Y with Caps Lock on answers it, as H-18 accepts O and R. The Decision page asks no question: Operations opens it with Enter, and Enter answers with its safe default (Skip, Cancel or Retry), so a held Enter can only take that default. Server questions follow H-18.
- **Done when.** A test starts a subfolder compare, opens F1 (and, separately, F10 with a job running), lets the compare finish and presses Enter: no job is submitted, Help or Quit closes as usual, and the Sync review then shows with nothing started.

  Tests hold keys, repeating every 30 ms after initial delays of 0.25, 1.0, 1.5 and 5 s:
  - Enter across the switch from the Comparing page, Help closing onto a review, the end of a remote edit's commit read, and the end of the delete review's checks; F across a failed hex recovery apply;
  - Enter during the Capturing page before a copy review of 100 marked items;
  - Y, and D, during the preparation of the Windows grant and removal, Linux ACL and permission-mode reviews, and of the cleanup confirmation.

  No job starts, and nothing is granted, removed or committed; the question stays open. Typing the word `every` on a review that submits with Y only opens its question, whose answer is Enter, and starts nothing. Typing `delete` while the delete review checks, then holding Enter, deletes nothing. Keys sent 50 ms before a switch do not act on the page, and Esc within those 250 ms still goes back. A copy review of 100 marked items after Capturing, with no key pressed meanwhile, takes Enter at once. The opening key followed by the answering key acts; a plan that needs a typed word acts only with that word (on Windows, the `replace` of M-44 when the plan replaces files). The change lists every place outside a page's own key handler that makes a page with a submitting key current, or ready to submit, and a test covers one case of each kind.

  Typing `delete` on the Sync review's confirmation, then F1 (and, separately, F10), then holding Enter, runs nothing and leaves the field empty. Ctrl+G, then Queue, on the copy review queues the job at once. Once M-44 has landed, the hex recovery and cleanup pages ask for their words (`finish`, `rollback`, `delete`) instead of the question, and their held-key tests check that nothing acts and the field stays empty. On the server transfer review, `replace` typed, then Ctrl+G and Start, starts the transfer with the word kept. A review whose Enter was dropped while the terminal was 50×15 asks first once the terminal grows to 80×24.
- **Verified.** Code (a timing race; reproduce in a PTY)

<a id="c-02"></a>
#### C-02 · P1 · TUI and desktop (all platforms) · Compare and Sync pair names exactly on case- or normalization-insensitive file systems, so Mirror can remove the target's only copy

- **Problem.** Name pairing (`NamePairing.Pair`) has a case-insensitive mode but no Unicode normalization, and the terminal never enables that mode. Who passes what:
  - The terminal passes `caseInsensitiveNames: false` and `targetIgnoresCase: false`.
  - The desktop's compare passes `IsWindows() && both IsFileSystem`, and its Sync passes `IgnoresCase: IsWindows()`.

  Case- or normalization-insensitive targets are common on every platform:
  - NTFS (by default);
  - APFS and HFS+ on macOS, which also ignore Unicode normalization (`café` in NFC and in NFD is one file);
  - vfat and exFAT media, CIFS/SMB, WSL's `/mnt/c` (9p/drvfs), FUSE mounts such as exfat-fuse and sshfs to Windows or macOS, ZFS with `casesensitivity=insensitive` (and `mixed` for SMB clients; POSIX callers see it case-sensitive), ext4 casefold folders, and SFTP to a macOS or Windows server.

  On those targets, `Report.TXT` against `report.txt`, or NFC against NFD, is reported as "left only" plus "right only". Mirror then plans to copy one and remove the other. If the copy conflict is answered Skip, the removal of the target's only copy still runs: it goes to the Recycle Bin or Trash, or is deleted permanently with P. The review shows that wrong pairing as fact. The existing Windows helper `WindowsCaseSensitivity.NamesIn` deliberately falls back to exact names when it cannot read the flag, which is right for pairing but not for planning.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Compare.cs:108`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:65`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:111`, `src/FileCat.App/ViewModels/MainViewModel.Tools.cs:388`, `src/FileCat.App/ViewModels/MainViewModel.Tools.cs:452`, `src/FileCat.Core/Compare/NamePairing.cs:15-57`, `src/FileCat.Core/FileSystem/WindowsCaseSensitivity.cs:13-23`, `src/FileCat.Core/Compare/Sync.cs:97-109`, `src/FileCat.Core/Compare/Sync.cs:145-148`
- **Fix.** Decide name equivalence per target folder, in one helper shared by both front ends. It decides two things: whether lookups run, and which key groups names.

  **No lookups: a static allow-list.** On Linux, ext2/3/4, f2fs and tmpfs folders without `FS_CASEFOLD_FL` (tmpfs has casefold folders since Linux 6.13), btrfs, and xfs without the ascii-ci feature (`XFS_IOC_FSGEOMETRY`) store names exactly and have no short names. Entries there pair by exact name only, with no grouping and no lookups.

  **Everywhere else, lookups run,** and names are grouped by one of two keys:
  - **NFC alone**, for folders known to keep case variants apart: case-sensitive APFS and HFSX (`pathconf(_PC_CASE_SENSITIVE)`), NTFS folders on Windows that carry the case-sensitive flag, and folders that the probe shows to keep case variants apart.
  - **The wide key**, for every other folder: NTFS folders without the flag, always (Linux NTFS drivers, WSL1 and Cygwin can write case variants into them, which Win32 lookups then merge), case-insensitive APFS and HFS+, vfat, exFAT, ext4, f2fs and tmpfs casefold folders, xfs with ascii-ci, and every folder outside these classes until its probe shows that it keeps case variants apart, such as NTFS mounted on Linux, 9p, fuse*, nfs, cifs, zfs, hfsplus on Linux and SFTP. The wide key is Unicode's canonical caseless match (definition D145): NFD, then full case folding (`CaseFolding.txt` statuses C and F, without the Turkic T mappings), then NFD again, so that names equal up to canonical equivalence and case get one key; NFC followed by folding does not give `ΐ` (U+0390) and `Ϊ` with an acute accent (U+03AA U+0301) one key. Before folding, dotless `ı` (U+0131) is mapped to `i`, because NTFS's upcase table likely maps it to `I` (Check), and every default-ignorable code point is removed, because HFS+ ignores U+200C–200F, U+202A–202E, U+206A–206F and U+FEFF when it compares names (one route of CVE-2014-9390, `.g\u{200C}it`).

  Both keys merge the NFC and NFD forms of a name. A key only decides what to hold back, so a wider one is always safe.

  **The probe** only chooses between the two keys, and never turns lookups off. For a folder outside the known classes, FileCat takes a listed name that has an ASCII letter and looks up a case variant of it that the folder does not list, with the lookup below. If the variant finds nothing, the folder keeps case variants apart, and NFC alone applies. Anything else keeps the wide key: the variant found, a lookup error, or no name to probe, as when every case variant of every such name is listed. Two listed names that differ only in case prove nothing about lookups: a folder can store both and still resolve both to one file, and their file IDs cannot tell where a file system numbers each name on its own (below). An answer is inherited only by folders on the same file system (the same `st_dev` or volume serial number), and only where that file system has one case rule for all its folders. Folders on every network file system (NFS, cifs, macOS's smbfs, 9p and drvfs among them), on FUSE and over SFTP, where case sensitivity can be set per folder, one mount can span the server's own file systems, or no device number exists, are each probed. Folders that the plan creates take their parent's answer. So a case-sensitive NFS, ZFS or SFTP folder keeps `xt_DSCP.c` and `xt_dscp.c` as two ordinary items, and their lookups still run.

  **The lookup.** An exact-name open of a source name in the target folder, which does not follow links and does not rewrite the name: `lstat` (`AT_SYMLINK_NOFOLLOW`), SFTP `LSTAT`, or `CreateFileW` with backup semantics, `FILE_FLAG_OPEN_REPARSE_POINT` and a `\\?\` path, so Win32 neither expands patterns nor strips trailing dots and spaces. It never uses a pattern API: `FindFirstFileW` treats `*`, `?`, `<`, `>` and `"` as wildcards. Listed entries take their file IDs from the same kind of query. A file ID counts only where it names the stored file: on local disk file systems, NFS, and SMB with the server's own file numbers (Linux cifs with `serverino`; Check for macOS's smbfs and the Windows redirector). FUSE file systems, which may number each name on their own (sshfs does unless mounted with `use_ino`, which FileCat cannot see), cifs with `noserverino`, SFTP, every other type, and an ID of zero count as returning no file ID. Any result other than "not found", such as permission denied or an I/O error, counts as found. A source name that the target cannot hold is refused before any lookup and reported: on Windows, every name that `PathUtil.ValidateNewName` refuses (control characters, `\ / : * ? " < > |`, a trailing dot or space, and reserved device names). Lookups and writes translate a name the same way, so a name is never written under a form that its lookup did not check. Lookups are skipped in folders the plan creates, where nothing can resolve; elsewhere they run up to 16 at a time on network file systems and SFTP, and the review shows their progress ("Checking names in the target: n of N") until they finish.

  **Pairing and collisions.** Match the two listings by exact name first, so that equal names make one entry. Then group the entries by the folder's key:
  - **One entry:** an ordinary item. A name that exists only in the source is still looked up in the target, and if the lookup finds anything, the name is held back: "not synchronized: the target already resolves ‹name›". So are the target entries that the wide key would group with it (under NFC alone, such as its case variants), and the listed entry the lookup resolved to: where file IDs count, the entry with the returned file ID, as for an 8.3 short name (`REPORT~1.TXT` opening `Report for 2026.txt`, on NTFS, vfat or an SMB share, and likely through ntfs3 on Linux) or for a name that ZFS with `normalization=formKC` resolves (`①.txt` opening `1.txt`); where they do not, every listed entry whose type, size and modification time match the lookup's result, as for those names over sshfs. Nothing held back is copied, replaced or removed.
  - **Two entries, one only in the source and one only in the target:** they pair as one item when the target confirms they are one file, that is, when the lookup of the source name returns the listed entry's file ID. Where file IDs do not count, as on FUSE, cifs with `noserverino` and SFTP, the lookup confirms the pair only when its type, size and modification time match the listed entry's. Otherwise both are reported "not synchronized".
  - **Any other group,** with two names on one side or more than two entries: every entry in it, exact pairs included, is reported "may collide in the target; not synchronized", and nothing in it is copied, replaced or removed.

  Pairing is therefore one to one: a target entry pairs with at most one source name. FileCat never pairs through its own tables alone, so it cannot pair two files that the target keeps apart, such as `straße.txt` and `STRASSE.TXT` on NTFS, whose upcase table maps `ß` to itself. The wide key may hold back a rare pair that the target keeps apart (`ﬁle` and `FILE` on NTFS); such a pair is reported, never lost. Compare, which has no target, applies the same rules with lookups on the other side, and flags rather than holds back. The job checks the target again when it runs.
- **Done when.** Tests cover:
  - an NTFS target on Windows and a default macOS target: case variants pair as one item, through the lookup;
  - a plain `report.txt` against `report.txt` on NTFS and on APFS: one ordinary item;
  - NFC against NFD on a default macOS target, a case-sensitive APFS image and an HFSX image: one item where the lookup finds one file, otherwise both "not synchronized"; never a copy plus a remove. `A.txt` and `a.txt` on the case-sensitive images stay two items;
  - a vfat or exFAT image: case variants pair;
  - an ext4 folder and a tmpfs folder without casefold: exact pairing, with no lookups; a case-sensitive NTFS folder on Windows: case variants stay two items, with lookups;
  - an NTFS image folder without the case-sensitive flag, holding case variants written by ntfs-3g, opened on Windows: every variant is "may collide", and nothing is replaced or removed;
  - an ext4 or tmpfs casefold folder: case variants pair;
  - an NTFS volume mounted on Linux: the probe chooses NFC alone, so `A.txt` and `a.txt` stay two items, while a source `REPORT~1.TXT` is still looked up and held back where it resolves to another file;
  - a faked xfs with ascii-ci: the wide key; faked 9p and fuse whose probe cannot answer: the wide key, with no copy plus remove of variants;
  - a faked NFS folder whose listed `Makefile` is not found as `MAKEFILE`: NFC alone, so `xt_DSCP.c` and `xt_dscp.c` sync as two items, with lookups; a folder that lists only `x` and `X`, every case variant of its names: the wide key, and both "may collide";
  - a faked FUSE folder listing `a.txt` and `A.txt`, which resolve to one file but report different inode numbers: the probe finds an unlisted variant such as `A.TXT`, so the wide key applies, both entries "may collide", and nothing is updated or removed; the same folder holding only `a.txt`, against a source `A.txt`: one item when type, size and modification time match, otherwise both "not synchronized"; `a.txt` is never removed;
  - a lookup that fails with permission denied: the source name is held back;
  - `straße` against `STRASSE`, `ﬁle` against `FILE`, and `İ` against `i̇`, on an NTFS target, an ext4 casefold folder and an unprobed folder: paired only where the lookup finds one file, otherwise "not synchronized";
  - a source holding `ı.txt` and `I.txt`, synced into NTFS: both "may collide", never two copies;
  - a source holding `ab.txt` and `a\u{200C}b.txt`, synced into an HFS+ image: both "may collide", never two copies;
  - `ΐ` (U+0390) against `Ϊ` with an acute accent (U+03AA U+0301), on a default macOS target and an ext4 casefold folder: one group, paired only where the lookup finds one file;
  - a faked sshfs folder over a Windows share with 8.3 names, holding `Report for 2026.txt` against a source `REPORT~1.TXT`, and a faked ZFS `formKC` folder holding `1.txt` against a source `①.txt`: the source name and the matching listed entry are both held back, and Mirror removes neither;
  - an NTFS VHD with 8.3 names enabled, and a vfat image: a source `REPORT~1.TXT` against a target `Report for 2026.txt` is reported, and Mirror neither copies the one nor removes the other;
  - source names that `PathUtil.ValidateNewName` refuses, synced into a Windows target: refused and reported, never paired by pattern;
  - a link in the target whose name is a case variant of a source name: the lookup does not follow it;
  - a desktop Compare against an SFTP folder with NFC against NFD names: one paired row, or both rows flagged as possible collisions (Sync does not write to servers yet);
  - a case-sensitive source holding `A.txt` and `a.txt`, synced into an insensitive target that is empty, and into one that already holds `a.txt`: every entry is "may collide", with no replace and no remove;
  - "not synchronized" normalization twins show as two different names on screen (M-66);
  - a scale check: 100,000 source-only names synced into an existing folder over SMB, and compared against one over SFTP, with 1 ms and 30 ms of added latency, records the time until the review shows, as M-32 does for disk usage; names in a folder the plan creates cost no lookups.
- **Verified.** Code (pairing and the planner); Check (Mirror on each platform)

### 2.2 High

| ID | Pri | Area | Finding | Verified |
|---|---|---|---|---|
| [H-01](#h-01) | P1 | GUI disk usage | The results layout leaves the chart and table only leftovers | Live |
| [H-02](#h-02) | P1 | GUI disk usage | Chart colors carry almost no information, in every theme and every color mode | Live, Code, computed |
| [H-03](#h-03) | P1 | GUI disk usage | Esc closes the whole window, even while typing in a text box | Code |
| [H-04](#h-04) | P1 | GUI disk usage (indexed view) | Clicking the chart does not move the table selection, so commands act on a different entry | Code |
| [H-05](#h-05) | P1 | GUI disk usage (indexed comparison) | Every inspection disables the focused list, so keyboard navigation loses focus | Code; Check (the focus loss) |
| [H-06](#h-06) | P1 | TUI | Archive password prompts drop capital letters and ignore Backspace | Code |
| [H-07](#h-07) | P1 | TUI | Background results are dropped while Help or a remote prompt is open, leaving 27 load sites stuck | Code (Delete, CloseHelp); Code* (the other sites) |
| [H-08](#h-08) | P1 | TUI | The text viewer and file diff escape file content like names: TAB shows as `\u{9}`, and every `\` is doubled | Live, Code |
| [H-09](#h-09) | P1 | TUI | A remote-edit Discard that finishes while Help is open leaves a blank page that only F10 leaves | Code (line 296 and CloseHelp); Code* (the rest) |
| [H-10](#h-10) | P1 | TUI (Windows) | Help says Replace keeps the old file in the Recycle Bin; on Windows the old file is deleted | Code |
| [H-11](#h-11) | P1 | TUI | The recovery page says "No interrupted jobs found." while it is still scanning, and after the scan was refused | Code |
| [H-12](#h-12) | P1 | TUI | Destructive and undo reviews cut paths and names at their end, hiding the part that tells them apart | Code (Delete); Code* (the others) |
| [H-13](#h-13) | P1 | TUI | File diff prints exception text unescaped, and nothing at the frame level stops control characters | Code; Terminal.Gui's output filter read in its compiled code (review round 7) |
| [H-14](#h-14) | P1 | TUI (all platforms) | Terminals' own key bindings swallow FileCat keys on every platform; the advertised Ctrl+Shift+W can close the host pane or a FileCat tab | Code; Check (in each terminal and desktop, with default settings) |
| [H-15](#h-15) | P1 | TUI (Windows, non-US keyboard layouts) | Text typed with AltGr may be dropped, and the plain-key fallbacks are not plain on non-US layouts | Code (the input path); Check (what conhost and ConPTY send for AltGr in VT input) |
| [H-16](#h-16) | P1 | TUI (Windows) | Windows ACL rule removal identifies the rule only by number, raw SID and hex mask, so Y can remove a different rule | Code* (display); Check (renumbering) |
| [H-17](#h-17) | P1 | TUI (Windows) | On Windows, every path separator is shown as `\\` | Code; Check (on screen in Windows Terminal) |
| [H-18](#h-18) | P1 | TUI | A server question from a background connection takes the screen from any page, and one stray letter trusts a new host key | Code |
| [H-19](#h-19) | P1 | Desktop (outside this review's scope; found while checking I-12) | Run a command for each item can hand its command the wrong file: cmd.exe garbles quoted names, a name starting with `-` acts as an option, and commands can run outside the item's folder | Code, Live (a harmless `cmd /c echo` through .NET, review round 19) |

<a id="h-01"></a>
#### H-01 · P1 · GUI disk usage · The results layout leaves the chart and table only leftovers

- **Problem.** At the default 1180×780, twelve rows above the chart hold about 23 controls: window buttons, tab, scope, summary, coverage badge, two toolbar rows, breadcrumbs, the filter and sort row, Volume capacity, Analysis actions and the legend bar. A three-row basket bar sits below the table. The treemap is an 840×130 px strip and the table shows one row. At 1000×700 the treemap is about 660×120 px and the table shows one and a half rows; only around 1920×1200 is the chart comfortable. The page also scrolls as a whole, while the controls area scrolls on its own. The window's primary task is impaired at its default size.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:99`, `src/FileCat.App/Views/DiskSpaceWindow.Layout.cs:132-171`, `src/FileCat.App/Views/DiskSpaceWindow.cs:388-392`
- **Evidence.** [gui-02-result-default-1180x780.png](evidence/ux-review-20261207/gui-02-result-default-1180x780.png), [gui-03-result-1000x700.png](evidence/ux-review-20261207/gui-03-result-1000x700.png), [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png)
- **Fix.** 
  - Put the analysis tabs in the window's title row where the platform lets a window draw there (Windows and macOS), as browsers and Windows Terminal do; elsewhere they take their own row, inside the same budget.
  - Below one navigation row (breadcrumbs with Back, Forward and Up), one summary line and the toolbar of M-01, give the chart and table the rest of the window, with a remembered splitter (M-15).
  - Use compact toolbar controls (at most 32 px tall) and a compact table row pitch of 28 px or less at the default content size.
  - Move secondary commands into the Analysis actions menu, following the allocation table in M-01.
  - Show the marks panel (basket actions) only while something is marked; "Mark matching files in this scope" stays reachable with no marks.
  - Move the permanent notices into details (M-03).
- **Done when.** Headless captures run at 1180×780 and 1000×700, at content size 13 (the default), in a dark and a light theme, with no scrolling. In each:
  - everything above the chart (the title row with tabs, the navigation row, the summary line and the toolbar, on one or two rows) takes at most 170 px;
  - the chart, with its legend, takes at least 45% of the client height;
  - the table shows at least 5 rows.

  At 1180×780 with content size 20, the scope, the coverage line and at least 3 table rows are visible without scrolling; the chart may shrink to its minimum. At 380×430 the first ranked row is visible on load. A rendering test asserts these sizes.
- **Verified.** Live

<a id="h-02"></a>
#### H-02 · P1 · GUI disk usage · Chart colors carry almost no information, in every theme and every color mode

- **Problem.** `AnalysisChartPalette.For` blends each hue 28% into the panel color (`Blend(a, b) => a * .72 + b * .28`), in all four color modes: file type, depth, modification age and growth.

  Measured across all eight themes:
  - **Between file-type fills** (eight types plus "other"): the minimum pairwise contrast is 1.00, and the minimum OKLab distance is 0.010–0.019 (video against document).
  - **Against the panel:** file-type fills reach 1.05–1.52:1, and the depth, age and growth fills 1.08–1.55:1.
  - **The base hues themselves collide:** video against document is 0.051 ΔE, and audio against executable has a luminance contrast of 1.01.
  - **One gray for several entries:** every legend entry without a hue of its own, folders and other files among them, falls back to `#888B90`, so those entries are 0 ΔE apart in every theme; depth 0 (`#8A8F98`) lies only 0.003–0.006 ΔE from that gray once blended.

  Because the fills are blended into the panel, the encoding changes with the theme: DOS Commander turns every category blue, High Contrast near-black, and Classic pastel. Folders are gray, so scopes dominated by folders read as a gray grid. The legend's 14×14 px swatches read as unchecked checkboxes.
- **Where.** `src/FileCat.App/Controls/DiskSpace/AnalysisChartPalette.cs:17-36`, `src/FileCat.App/Controls/DiskSpace/AnalysisColorLegend.cs:52-53`, `src/FileCat.Core/Analysis/AnalysisChartColors.cs:5`
- **Evidence.** [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png), [gui-05-legend-open.png](evidence/ux-review-20261207/gui-05-legend-open.png), [gui-06-legend-swatches-zoom.png](evidence/ux-review-20261207/gui-06-legend-swatches-zoom.png), the computation in §3.4
- **Fix.** 
  - **File type:** re-pick the hues as a categorical palette designed for distance, instead of tints blended into the panel.
  - **Depth and age:** sequential ramps with monotonically changing OKLab lightness.
  - **Growth:** a diverging up/down pair plus a neutral.
  - **Every mode:** fill tiles at full strength, with labels on a contrast-checked chip or shadow; tint folder tiles by their dominant content; add cushion or gradient shading and a hover highlight; use 20 px rounded legend swatches that carry the category name.
- **Done when.** For every theme plus System and every color mode, a test computes the fills (distances are Euclidean in OKLab; color-vision simulation uses Machado 2009 at severity 1.0) and asserts, for every pair of entries that the mode's legend can show together, the special entries (unknown, shared, directory allocation) included:
  - a ΔE of at least 0.10, except adjacent depth and age steps, which need 0.05 with lightness monotonic;
  - for file types, at least 0.06 under deuteranopia and protanopia, and for growth, up against down at least 0.10 under both;
  - every fill at least 1.5:1 against the panel;
  - every tile label at least 4.5:1 against its chip or shadow.

  Folder tiles tinted by their dominant content are not legend fills, and the pairwise test does not cover them. Headless captures of the fixture in all themes and modes show distinguishable fills.
- **Verified.** Live, Code, computed

<a id="h-03"></a>
#### H-03 · P1 · GUI disk usage · Esc closes the whole window, even while typing in a text box

- **Problem.** `HandleKeys` checks `DiskSpaceClose`, which is bound to Escape, before `if (editor) return;`. Esc in "Search within observations…" or in a location box asks "Close disk space?" when results are unsaved. Otherwise it closes the window with all its tabs, losing typed locations and exclusions. Indexed tabs ignore Esc entirely, so tabs behave differently.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:1017-1019`, `src/FileCat.Core/Commands/CommandRegistry.cs:475`
- **Fix.** A focused text box consumes Esc: the first press clears a non-empty query, the second leaves the field. Esc on the window closes at most the current tab, after a confirmation when that tab holds results. Memory, indexed and comparison tabs share this rule.
- **Done when.** Tests:
  - Esc in a query that has text clears it and keeps the window open.
  - Esc in an empty field moves focus to the chart.
  - Esc on a tab with results asks about that tab only, and never closes other tabs.
  - Indexed tabs behave the same way.
- **Verified.** Code

<a id="h-04"></a>
#### H-04 · P1 · GUI disk usage (indexed view) · Clicking the chart does not move the table selection, so commands act on a different entry

- **Problem.** `ActivateChart` calls `InspectAsync(id)`, which sets `_focus` but not `_list.SelectedItem`. "Explore selected folder" uses the table selection. Toggle mark, Show in captured folder, Preview, Reveal, Add to basket and Review cleanup act on the inspected entry instead. Clicking the highlighted row again does nothing, because SelectionChanged does not fire. The grouped mode already keeps the two in step.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:485-495`, `src/FileCat.App/Views/DiskSpaceWindow.IndexedGrouping.cs:264`, `src/FileCat.App/Views/DiskSpaceWindow.IndexedGrouping.cs:272`
- **Fix.** Route chart activation through the table selection, as `IndexedGrouping` does, so that every command reads one focus.
- **Done when.** A rendering test clicks a tile. The table selection, the inspector's entry and the "Explore selected folder" target are then the same entry, and clicking the selected row inspects it again.
- **Verified.** Code

<a id="h-05"></a>
#### H-05 · P1 · GUI disk usage (indexed comparison) · Every inspection disables the focused list, so keyboard navigation loses focus

- **Problem.** The chain runs `_rows.SelectionChanged` → `InspectAsync` → busy → `Refresh()`, which sets `_rows.IsEnabled = usable && …` while `usable` is false. Pressing Down selects the next row and disables the list. Focus falls to the window, so the next Down does nothing. The member lists, the metric combo and the page buttons behave the same way.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.IndexedComparison.cs:217`, `src/FileCat.App/Views/DiskSpaceWindow.IndexedComparison.cs:227`, `src/FileCat.App/Views/DiskSpaceWindow.IndexedComparison.cs:312-316`
- **Fix.** Keep lists enabled while inspecting. Queue or ignore a re-entrant selection, and disable only the commands that cannot run.
- **Done when.** A test presses Down three times in the rows list. Three inspections run, and focus stays in the list.
- **Verified.** Code; Check (the focus loss)

<a id="h-06"></a>
#### H-06 · P1 · TUI · Archive password prompts drop capital letters and ignore Backspace

- **Problem.** The password prompts for archive folder creation, add, delete and edit compare against `"Backspace"`, but the key translator names that key `"Back"`. They also accept text only with `KeyMods.None`, while capital letters arrive with Shift. The prompt for opening an archive handles both correctly. The test helper types letters without modifiers, so tests cannot see the problem. Example: in a password-protected ZIP, F7, F8, F5 or F4 with the password "Secret1" stores "ecret1". The advertised Backspace does nothing, so every attempt fails, and only pasting works.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.ArchiveFolder.cs:175-180`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:244-249`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveDelete.cs:202-207`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveEdit.cs:520-525`, `src/FileCat.Terminal/TerminalKeyTranslation.cs:22`, `src/FileCat.Terminal/TerminalKeyTranslation.cs:29`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveRead.cs:177-184`, `tests/FileCat.Terminal.Tests/TerminalSessionFixture.cs:67-72`
- **Fix.** Use one shared secret-field helper. It handles "Back", accepts text with no modifier, with Shift, or with AltGr (H-15), and zeroes its memory. Make the fixture type capital letters with Shift.
- **Done when.** Tests type "Secret1", with realistic modifiers, into each of the five password prompts. Backspace erases one character, and unlocking succeeds.
- **Verified.** Code

<a id="h-07"></a>
#### H-07 · P1 · TUI · Background results are dropped while Help or a remote prompt is open, leaving 27 load sites stuck

- **Problem.** Each loader drops its result unless its own page is current. `CloseHelp` reloads only the copy review, the Interrupted page and the disk-usage export. Pressing F1 while a review or capture loads therefore leaves the page on "checking", "scanning" or "reading", and Enter or Y is ignored. The affected sites:
  - 6 review loaders: Delete, Pack, Properties, extra data, hex Save As and the viewer;
  - 21 capture sites: MTP (4), Registry (7), Windows permissions (4), and Linux and macOS permissions (6).

  Further effects:
  - Three prepare steps clear the review first, so their forms stay on "Checking the original binding…".
  - Account names resolved during Help never appear.
  - Recovery image reports "The panel changed while the image was read".

  The same mechanism causes C-01, a completion that switches pages under Help, and also M-38, M-41, M-42 and M-43.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:2561-2568`, `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:108`, `src/FileCat.Terminal/LocalTerminalSession.Pack.cs:171`, `src/FileCat.Terminal/LocalTerminalSession.Properties.cs:106`, `src/FileCat.Terminal/LocalTerminalSession.HiddenData.cs:65`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:183`, `src/FileCat.Terminal/LocalTerminalSession.cs:1362`, `src/FileCat.Terminal/LocalTerminalSession.Mtp.cs:106`, `src/FileCat.Terminal/LocalTerminalSession.MtpUpload.cs:178`, `src/FileCat.Terminal/LocalTerminalSession.MtpRename.cs:90`, `src/FileCat.Terminal/LocalTerminalSession.MtpDelete.cs:83`, `src/FileCat.Terminal/LocalTerminalSession.RegistryDeleteValue.cs:78`, `src/FileCat.Terminal/LocalTerminalSession.RegistryDeleteKey.cs:76`, `src/FileCat.Terminal/LocalTerminalSession.RegistryEditValue.cs:85`, `src/FileCat.Terminal/LocalTerminalSession.RegistryRenameValue.cs:76`, `src/FileCat.Terminal/LocalTerminalSession.RegistryRenameKey.cs:75`, `src/FileCat.Terminal/LocalTerminalSession.RegistryCopyValue.cs:82`, `src/FileCat.Terminal/LocalTerminalSession.RegistryCopyKey.cs:89`, `src/FileCat.Terminal/LocalTerminalSession.WindowsPermissions.cs:57`, `src/FileCat.Terminal/LocalTerminalSession.WindowsPermissions.cs:134`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:63`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:128`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:53`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:132`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:188`, `src/FileCat.Terminal/LocalTerminalSession.DarwinAcl.cs:49`, `src/FileCat.Terminal/LocalTerminalSession.PermissionMode.cs:66`, `src/FileCat.Terminal/LocalTerminalSession.PermissionMode.cs:119`, `src/FileCat.Terminal/LocalTerminalSession.RecoveryImage.cs:93-94`, `src/FileCat.Terminal/LocalTerminalSession.cs:2165-2167`, `src/FileCat.Terminal/LocalTerminalSession.cs:2304-2317`, `src/FileCat.Terminal/LocalTerminalSession.cs:2520`
- **Fix.** Use one mechanism instead of 27 patches:
  - Overlays (Help, Quit, Key capture, the Actions menu, the page-actions menu of H-14, remote prompts, and Operations opened from any page) push their return page on a stack, so they can nest: Help, then K for Key capture.
  - A page-scoped async result applies when its page is current or anywhere on the return stack.
  - A completion never switches pages while an overlay is open. It updates its own page's entry on the stack and posts a status instead.
  - Closing an overlay pops the stack and re-applies pending results, or reruns the loader.
  - **Operations as an overlay.** The pages it opens (job details with D, retained edits with E, hex recovery with Y, undo with U, Interrupted with I, and a decision with Enter) nest above it, and Esc unwinds one level at a time. An action that leaves for the panels, such as G in job details, first closes every page on the stack through that page's own close logic, so each releases what it holds (a cleanup admission, a review's admission); while the stack holds a review that holds an admission or a typed word, it is refused with a message naming that review. I over an Interrupted page already on the stack returns to that page as it was, without resetting it. W on the Quit page opens Operations above the page Quit was opened from. A page that Operations would open and that is already on the stack is returned to as it was, as I does for Interrupted, and Enter on a decision that is already open returns to it. A page that ignores keys during a guarded write, such as hex recovery while it applies, keeps deferring F12, as archive add does. The validity check of H-09 runs on every overlay return.
- **Done when.** A regression matrix test covers every listed page. It starts the load, opens F1 (and a remote prompt where one applies), finishes the load and closes the overlay. The page then shows the result, its confirm key acts (on a review, through the question of C-01), and no completion changes `_page` while an overlay is open. A nested case (F1, K, completion, Esc, Esc, Esc: Key capture leaves on its second Esc) returns through Key capture and Help to the completed page. With Operations over a review: D, then Esc twice, returns through Operations to the review as it was; G in job details closes the stack's pages and releases their admissions, or is refused while a review holds an admission or a typed word; and I over the Interrupted page keeps its state. Y while a hex recovery applies leaves the apply running and its result shown, and Enter twice on one job's decision leaves one live Decision page.
- **Verified.** Code (Delete, CloseHelp); Code* (the other sites)

<a id="h-08"></a>
#### H-08 · P1 · TUI · The text viewer and file diff escape file content like names: TAB shows as `\u{9}`, and every `\` is doubled

- **Problem.** Viewer lines go through the literal-evidence escaping (`TerminalText.Evidence`), and so do both sides of file diff. That escaping is made for names: it shows TAB as `\u{9}` and never expands it, and it treats `\` as its own escape character and writes it as `\\`.
  - Makefiles, Go and C sources, TSV and many configs show escapes in every line, and their columns do not align.
  - `C:\Windows\System32` in a .reg, .ini or .ps1 file reads `C:\\Windows\\System32`, and the C literal `"%d\n"` reads `"%d\\n"`, which is a different string.

  The approved terminal plan escapes tabs and "the escape introducer itself" in "file, server, job, preview and error strings". A viewer shows a file's content as a preview, so showing content as itself is an exception to the plan. Every pager (less, mc, vim) expands tabs and shows backslashes as they are.
- **Where.** `src/FileCat.Terminal/TerminalText.cs:31-36`, `src/FileCat.Terminal/TerminalText.cs:414`, `src/FileCat.Terminal/TerminalText.cs:436`, `src/FileCat.Terminal/TerminalContentViewer.cs:138`, `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:482`, `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:500-502`, `docs/design/FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md:61`
- **Evidence.** [tui-03-viewer-tabs-escaped.png](evidence/ux-review-20261207/tui-03-viewer-tabs-escaped.png), [tour-80x24-color/13-f3-viewer](evidence/ux-review-20261207/frames/tour-80x24-color/13-f3-viewer.txt), [tour-120x40-color/13-f3-viewer](evidence/ux-review-20261207/frames/tour-120x40-color/13-f3-viewer.txt)
- **Fix.** Show file content as itself in both content views, the viewer's text mode and file diff:
  - Expand TAB to the next tab stop (8 by default, configurable). Stops count displayed cells (an escape all of its cells, a wide character two, and an ambiguous one two where M-66 counts it so) from the start of the file's line, so the line-number gutter, panning and continuation rows do not move them. On a continuation row whose line start the viewer has not read, as after a jump into a long line, they count from the row's start. Panning counts expanded cells, and a search hit covers the cells its characters expand to.
  - Show `\` as itself.
  - Keep escaping every other character that names escape (C0 and C1 controls, DEL, bidi controls and default-ignorable code points, with ZWJ and VS16 inside an emoji following M-66, as in names), and draw FileCat's escapes underlined, in the resolved secondary color (§3.3, §3.6). The escape of an ESC byte then stays distinguishable from the literal text `\u{1B}` in a file. Underline, not reverse, because reverse shows the viewer's search hits.
  - Add a "show controls" toggle that draws a `→` at each tab start, and escapes literal `→` characters (`\u{2192}`) while it is on, so the marker stays unique in every theme. In the narrow and ASCII glyph tiers the marker is drawn as `>`, so there the toggle escapes literal `>` characters (`\u{3E}`) instead.

  In file diff, the left side takes the removed role and the right side the added role of §3.3, so the sides differ by more than `<` and `>`.

  Names, paths, messages and errors keep their evidence form. Record this exception for file content in the terminal plan.
- **Done when.** Tests render a file holding tabs at different columns, `C:\x`, the C literal `"%d\n"`, an ESC byte and the literal text `\u{1B}`, in the viewer and in file diff, in every theme, `ANSI` and monochrome included:
  - the content aligns to 8-column stops, and pan and search offsets stay correct;
  - each backslash appears once;
  - the ESC byte's escape is underlined, and the literal text is not;
  - the toggle shows the markers.

  Names and messages still escape TAB, and `\` keeps its evidence form there (H-17).
- **Verified.** Live, Code

<a id="h-09"></a>
#### H-09 · P1 · TUI · A remote-edit Discard that finishes while Help is open leaves a blank page that only F10 leaves

- **Problem.** Steps: F4 on a server file, F8, type DISCARD, Enter, then press F1 while "Removing…" shows (F1 is allowed there).
  - The discard completes. `CloseRemoteEdit` clears `_remoteEdit`, but leaves the page alone because the page is Help.
  - Esc returns to `RemoteEdit`. `RemoteEditKey` returns before handling Esc or F12 when `_remoteEdit` is null, and the page draws nothing.
  - Only F10 gets out, and it quits FileCat when nothing else is running.
  - The same happens after a remote prompt. Archive edit has the same shape.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:296`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:665-672`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:696-711`, `src/FileCat.Terminal/LocalTerminalSession.cs:2561-2564`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveEdit.cs:473` (same shape; Check)
- **Fix.** A page whose model is gone falls back to the panels with a status line. Every return from Help, Quit or a remote prompt checks that its target page is still valid (part of H-07).
- **Done when.** A test runs discard, F1, completion, Esc: the panels show with "Discarded the private edit…". On every page without a model, Esc and F12 still act. The same test covers archive edit.
- **Verified.** Code (line 296 and CloseHelp); Code* (the rest)

<a id="h-10"></a>
#### H-10 · P1 · TUI (Windows) · Help says Replace keeps the old file in the Recycle Bin; on Windows the old file is deleted

- **Problem.** The key atlas says: "Replace keeps the previous file in the Trash or Recycle Bin, or beside it as a hidden .filecat-replaced-….bak". On Windows, the reviewed replace publishes the incoming file and then deletes the old one (`DeleteOpen(old)`). It is rated High, not Critical: the Decision page, where a Replace is chosen, warns explicitly: "On Windows, Replace removes the old file… Undo cannot restore the old bytes." The defect is the contract stated in Help, which users read before choosing a conflict rule. The Sync review and C-01 use the same replace path, and they show no such warning.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:548`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1279-1285`, `src/FileCat.Platform.Windows/WindowsFileOperations.ReviewedReplace.cs:327-342`
- **Fix.** Make the Help paragraph OS-specific, as its neighbors are. On Windows, show the same warning in every review whose plan can replace a local file through the reviewed replace, that is, where Replace or Replace-if-newer is chosen and `CanReplaceReviewed` is true for the destination: the Sync review, the Decision page, and the server transfer review when it downloads into a local folder.
  - The Decision page already warns for a replaceable conflict (`LocalTerminalSession.Display.cs:1279-1285`). With apply-to-all (A) on, it adds that every later conflict of this kind in the job will be replaced the same way, each old file deleted.
  - The server transfer review warns today only when the target is a server (`LocalTerminalSession.RemoteTransfer.cs:371-373`), although an SFTP download runs through `StreamTransferExecutor`, which uses the reviewed replace.
  - The local copy review has no Replace rule (it always shows "Conflicts Ask"); its replacements are answered on the Decision page. Defining the scope by capability brings it in if a rule is ever added.
- **Done when.** Help on Windows states that the old file is deleted. On Windows, the Sync review, a server transfer review that downloads into a local folder with the Replace rule, and the Decision page show the replace warning whenever a replacement can occur, and with apply-to-all on the Decision page says that later conflicts will be replaced too. A test asserts the text on each OS.
- **Verified.** Code

<a id="h-11"></a>
#### H-11 · P1 · TUI · The recovery page says "No interrupted jobs found." while it is still scanning, and after the scan was refused

- **Problem.** `OpenInterrupted` clears `_interrupted` and starts a background scan, and the page draws "No interrupted jobs found." whenever the list is empty.
  - During a slow scan, the page therefore asserts there is nothing to recover, and C answers "Nothing to clean up".
  - When the scan is refused (EACCES, or a held-journal check failure), the false statement stays above the refusal line.
  - On a recovery page, a false negative can make a user abandon an interrupted copy.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:2304-2312`, `src/FileCat.Terminal/LocalTerminalSession.cs:2337-2345`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1336-1340`
- **Fix.** Give the page separate Scanning, Scan failed and Empty states. While scanning, C answers "Wait for the scan to finish".
- **Done when.** Tests: a slow scan shows "Scanning…"; a refused scan shows "Scan failed: …" and never "No interrupted jobs found."; C during the scan explains the wait.
- **Verified.** Code

<a id="h-12"></a>
#### H-12 · P1 · TUI · Destructive and undo reviews cut paths and names at their end, hiding the part that tells them apart

- **Problem.** Affected reviews:
  - the Delete review's "From" line;
  - Undo steps;
  - the Bulk Rename old → new preview;
  - the copy and move review's Source line and plan path;
  - the remote permanent-delete list.

  On the remote list, `…-export-part-01.tar.zst` and `…-export-part-02.tar.zst` both render as `…-part-0...` at 60 columns, under the heading "DELETE FROM SERVER PERMANENTLY". A destructive review whose items look identical cannot be reviewed.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:203`, `src/FileCat.Terminal/LocalTerminalSession.Undo.cs:109`, `src/FileCat.Terminal/LocalTerminalSession.Undo.cs:131-134`, `src/FileCat.Terminal/LocalTerminalSession.BulkRename.cs:278-285`, `src/FileCat.Terminal/LocalTerminalSession.RemoteMutation.cs:150-152`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:847`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:907-910`
- **Fix.** Use one helper for paths and names on review pages. It keeps the tail of a path (or truncates in the middle with `…`), and never cuts the end that tells a name apart. When two listed items would render identically, judged on the visible cells alone, without colors or attributes, show them in full on extra rows, or flag "the names differ beyond the visible part; F3 shows them".

  Names that look alike are kept apart too:
  - `Evidence` escapes every default-ignorable code point (Unicode's `Default_Ignorable_Code_Point`), which covers the Hangul fillers U+115F, U+1160, U+3164 and U+FFA0, the variation selectors U+FE00–FE0F and U+E0100–E01EF, the Mongolian ones U+180B–180F, and Khmer U+17B4 and U+17B5, and it escapes the blank Braille pattern U+2800. So `a⠀b` cannot pass for `a b`, nor `report` + U+FE00 + `.txt` for `report.txt`. ZWJ and VS16 inside an emoji follow the policy of M-66;
  - the helper escapes a literal `…` (U+2026) inside a name as `\u{2026}`, so its own cut mark is the only `…` in a name;
  - on destructive reviews, a name is flagged when its UTS #39 skeleton, computed after removing default-ignorable code points, equals that of another entry in the same folder, listed or not.
- **Done when.** Tests at 60×18 and 80×24 render each listed review with long names. The last path component and the extension are always visible, or the item is shown in full on extra rows. Two names that differ only near their end, or only in Unicode normalization (M-66), differ in the visible cells written to the terminal. Names containing U+3164, U+FE00 or U+180B render escaped; a name containing a literal `…` shows `\u{2026}`; and a single-item delete of a Cyrillic `раураl.txt` whose folder also holds `paypal.txt` is flagged. The tests run on today's look in milestone 1, and extend to every theme, `ANSI` and monochrome included, when M-37 and M-45 land.
- **Verified.** Code (Delete); Code* (the others)

<a id="h-13"></a>
#### H-13 · P1 · TUI · File diff prints exception text unescaped, and nothing at the frame level stops control characters

- **Problem.** File diff stores `screen.Problem = ex.Message` and draws it through `WordWrap(…)` and `frame.Put` without Evidence. Exception messages can carry raw archive member names or server names. Neither `TerminalFrame.Put` nor `TerminalText.Cell` sanitizes. Terminal.Gui's output adds 0x2400 to a lone control character, so raw escape sequences cannot reach the terminal: C0 controls become control pictures (ESC becomes `␛`), while DEL and C1 controls become unrelated symbols (DEL `⑿`, CSI 0x9B `⒛`). Gaps remain:
  - bidi controls (U+061C, U+200E–U+200F, U+202A–U+202E, U+2066–U+2069) pass through unchanged and can reorder what the reader sees;
  - the pictures and symbols are not FileCat's evidence format (`\u{1B}`), and the C1 ones look like ordinary numbered symbols, so the promise of one escaped, distinguishable form breaks.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:177`, `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:375-377`, `src/FileCat.Terminal/TerminalFrame.cs:15-23`
- **Fix.** Escape the message with Evidence where it is set. Add a frame-level guard in `Put` that turns any C0, DEL or C1 character, and the bidi controls U+061C, U+200E–U+200F, U+202A–U+202E and U+2066–U+2069, into visible escapes, as `Evidence` does. Log each catch in debug builds, so that a missed call degrades safely.
- **Done when.** A test passes a name containing `ESC [31m`, BEL, C1 0x9B and U+202E through an exception into file diff: the frame shows escapes. A unit test proves `Put` never emits a raw control or bidi character.
- **Verified.** Code; Terminal.Gui's output filter read in its compiled code (review round 7)

<a id="h-14"></a>
#### H-14 · P1 · TUI (all platforms) · Terminals' own key bindings swallow FileCat keys on every platform; the advertised Ctrl+Shift+W can close the host pane or a FileCat tab

- **Problem.** Several of FileCat's advertised keys never reach it with default settings:
  - **Windows Terminal:** Ctrl+Shift+W closes the pane, Ctrl+Tab and Ctrl+Shift+Tab switch host tabs, Alt+Enter and F11 toggle full screen, and Alt+arrows move between split panes.
  - **GNOME Terminal and xfce4-terminal:** F1 opens their help and F10 their menu, Ctrl+PgUp and Ctrl+PgDn switch their tabs (Help says "Ctrl+PgUp opens Parent"), and Alt+1…Alt+9 select tabs. GNOME Terminal also takes Shift+F10 for its context menu, which Help offers for the Actions menu. F1 is FileCat's only Help key, and Key capture opens only from Help (with `K`), so both are unreachable; only the double Ctrl+Q quits.
  - **GNOME Terminal, Konsole, xfce4-terminal, Terminator, kitty, WezTerm and Ghostty:** Ctrl+Shift+W closes the tab or window. Konsole likely takes Ctrl+PgUp and Ctrl+PgDn, and Alt+digit, as well; WezTerm and Ghostty take Ctrl+Tab and Ctrl+PgUp/PgDn, and Ghostty on Linux also Alt+digit; kitty takes Ctrl+Tab and Ctrl+Shift+Tab on Linux as on macOS; Terminator and Tilix take Alt+arrows, which FileCat uses for Back and Forward, and Ctrl+PgUp/PgDn (all Check).
  - **Terminals without the kitty keyboard protocol** (for example xterm, VTE terminals, Konsole, tmux and macOS Terminal): Terminal.Gui requests that protocol where the terminal supports it (kitty, foot, Alacritty 0.13 and later, Ghostty), but elsewhere Ctrl+Shift+W arrives as plain Ctrl+W, which is FileCat's "Close tab". Ctrl+Tab arrives as Tab, which switches panels, and Ctrl+Shift+Tab as Shift+Tab, which the panels ignore (the registry's Shift+Tab, Switch to previous panel, is not implemented in the terminal).
  - **Alt sent as an Esc prefix before cursor keys** (urxvt, and likely PuTTY; Check): Alt+Left arrives as `ESC ESC [ D`, which Terminal.Gui delivers as Esc, which cancels the current review, followed by Left. An `ESC` and letter followed within 50 ms by another byte is swallowed whole, so both keys are lost.
  - **GNU screen** (`STY`, `TERM=screen*`): its Ctrl+A prefix takes Ctrl+A, which FileCat advertises for marking visible rows and for Home in prompts.
  - **Yakuake and Guake:** F12 (Operations) toggles the terminal itself.
  - **Desktops:** GNOME takes Alt+F5, Alt+F7 and Alt+F8 (restore, move and resize a window); Xfce takes Alt+F3, Alt+F7, Alt+F8 and Ctrl+F1–F12; KDE Plasma takes Alt+F3 and Ctrl+F1–F4, and probably Ctrl+F7, Ctrl+F9 and Ctrl+F10. Help advertises Alt+F3 (hex), Alt+F5 (new archive), Alt+F7 (Find) and Ctrl+F3–F7 (sort).
  - **macOS:** Terminal and iTerm2 send characters for Option by default, so every Alt chord fails: Alt+W, Alt+Left/Right, Alt+F3, Alt+F5 and Alt+F7. Terminal and kitty switch tabs with Ctrl+Tab and Ctrl+Shift+Tab, and Terminal likely keeps Home, End, PgUp and PgDn for its own scrollback, sending them to the application only with Shift (Check). Mission Control and Spaces take Ctrl+Up and Ctrl+Left/Right; Help says "Ctrl+Up opens the focused folder", and prompts move by word with Ctrl+Left/Right. Keyboard navigation takes Ctrl+F2–F7, which includes the sort keys. Mac laptops and phone SSH clients often lack F-keys.

  Help advertises "Alt+W or Ctrl+Shift+W", and offers its plain-key fallbacks only for "SSH or tmux". The review ran none of these terminals or desktops.
- **Where.** `src/FileCat.Core/Commands/CommandRegistry.cs:333`, `src/FileCat.Core/Commands/CommandRegistry.cs:353`, `src/FileCat.Core/Commands/CommandRegistry.cs:422-424`, `src/FileCat.Core/Commands/CommandRegistry.cs:515`, `src/FileCat.Terminal/LocalTerminalSession.cs:316`, `src/FileCat.Terminal/LocalTerminalSession.cs:668`, `src/FileCat.Terminal/LocalTerminalSession.cs:2557`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:483-496`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:510`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:524-525`, `src/FileCat.Terminal/TerminalKeyTranslation.cs:11-29`
- **Fix.** 
  - **Know the host.** Detect the terminal and the desktop (`XDG_CURRENT_DESKTOP`, macOS), and read whether Terminal.Gui enabled the kitty keyboard protocol (`IDriver.KittyKeyboardCapabilities`). Terminal variables: `WT_SESSION`, `KONSOLE_VERSION`, `KITTY_WINDOW_ID`, `TERM_PROGRAM` (which also names WezTerm and Ghostty), `TMUX`, `STY`, `ZELLIJ` for Zellij, `TERM=rxvt-unicode*` for urxvt, `TERM=foot*` for foot, and `ALACRITTY_WINDOW_ID` or `TERM=alacritty` for Alacritty; for VTE terminals, `GNOME_TERMINAL_SCREEN` (GNOME Terminal), `TERMINATOR_UUID` (Terminator) and `TILIX_ID` (Tilix), because `VTE_VERSION` names only the library. An unidentified VTE host, xfce4-terminal included, takes the union of the VTE terminals' entries. Keep a built-in table of the default bindings each terminal and desktop takes (the list above, each entry checked in its host before release), and show the detected entries in Key capture. When the host is unknown, as over SSH, where none of these variables arrive, Help and the footers show every chord together with its plain route.
  - **Advertise only what arrives.** Help and the footers never show a chord that the detected terminal or desktop takes by default, or that the key encoding cannot carry (without the kitty protocol, on every platform: Ctrl+Shift+letter, Ctrl+Tab, and Ctrl+I and Ctrl+M, which send the bytes of Tab and Enter). Two more arrive as other keys. Terminal.Gui decodes Ctrl+J's byte (LF) as Ctrl+Enter, so today the panels' Ctrl+J for Operations never fires. It decodes Ctrl+H's byte (BS) as Ctrl+Backspace, which is also what a Backspace key set to send ^H delivers (PuTTY's "Control-H" setting, or xterm with `backarrowKey` on, its upstream default, unless `ptyInitialErase` or `backarrowKeyIsErase` makes it follow the stty erase character); text fields take Backspace only alone or with Alt, so there it erases nothing. While the kitty protocol is off, FileCat takes Ctrl+Enter as Ctrl+J, and Ctrl+Backspace as Backspace wherever Backspace acts: every text field, the secret field of H-06 included, the panels' Parent, and disk usage's Bksp. In the terminal, Ctrl+Enter and Ctrl+J both open Operations, and Help advertises Ctrl+J, which works with and without the kitty protocol; the shared registry's Ctrl+Enter, which inserts the focused name into the command line as in mc, stays the desktop's. They show the plain route instead; for urxvt, `[` and `]` replace Alt+Left/Right. Stop advertising Ctrl+Shift+W (Alt+W is the alternative), and remove it from the defaults where it would arrive as Ctrl+W. Where macOS Terminal keeps Home, End, PgUp and PgDn, FileCat accepts them with Shift and Help says so.
  - **Give every chord a plain route,** named next to it in Help: a plain key or an Actions-menu entry. Several exist: `O` for the Ctrl+F3–F7 sorts, Backspace for Ctrl+PgUp, `[` and `]` for Alt+Left/Right, `F` for Alt+F7. Add a route where Help names none, for example for Ctrl+T, Ctrl+Up and Ctrl+W (tabs), Alt+F3 (hex) and Alt+F5 (new archive); an Actions-menu entry is enough. Under GNU screen, Home in prompts and marking visible rows keep their other routes (Home itself, and the Actions menu).
  - **Page actions without F-keys.** Pages whose actions sit on F-keys or Alt chords, and whose text fields rule out plain letters (the copy and move review, the server transfer review, remote and archive edit), get a page-actions menu on Ctrl+G. It lists each action with its key, and Enter sends that action's own key to the page, so the page's readiness checks, the question of C-01 and the typed words of M-44 still apply. Operations is in it, and in the Actions menu. The shared registry binds Ctrl+G only on the panels (Run a command for each item). This also gives the copy review a plain route for Alt+Left/Right. The viewer, which takes plain letters, gets plain-letter routes for its F-key actions instead.
  - **Help and Quit without F-keys:** `?` on panels and list pages, Help in the Actions menu, and the double Ctrl+Q. Alt+1…Alt+0 act as F1…F10 where Alt arrives, as an Esc prefix or through the kitty protocol. The terminal's key map takes these chords from the shared registry's desktop defaults (Column profiles 0–9 on Alt+0…Alt+9, `CommandRegistry.cs:444-445`), which the terminal does not implement. A typed Esc acts at once, except at startup while a terminal query is still outstanding (at most about 3 s, §3.9), when it waits for the next key or the query's deadline. Hosts that take Alt+digit (GNOME Terminal, xfce4-terminal, Konsole, Ghostty on Linux) do not advertise it.
  - **Make Key capture reachable from the Actions menu.**
  - **On macOS** (`TERM_PROGRAM=Apple_Terminal` or `iTerm.app`), show the plain routes for Alt chords, with one line on the "Use Option as Meta key" setting (Terminal) or "Esc+" (iTerm2), until FileCat has received a real Alt chord in the session.
- **Done when.** With default settings in Windows Terminal, conhost, GNOME Terminal, xfce4-terminal, Konsole, kitty, macOS Terminal and iTerm2, on the desktops above where they apply, Key capture confirms that:
  - every chord that Help and the footers advertise for the detected host reaches FileCat;
  - every action has a route without F-keys, Alt or Ctrl+Shift chords (a plain key, the Actions menu or the page-actions menu), and Help names it;
  - Help (`?`, or the Actions menu), Quit (Ctrl+Q twice) and Operations (Ctrl+J, or the Actions menu) work without F-keys, also in a PTY without the kitty protocol;
  - no advertised chord closes a host tab or a FileCat tab by accident.

  A unit test checks the host table: for each terminal and desktop profile, no chord it takes appears in Help or the footers. Once no startup query is outstanding (§3.9), Esc cancels at once on every review. A fixture whose Backspace sends 0x08 erases in every text field.
- **Verified.** Code; Check (in each terminal and desktop, with default settings)

<a id="h-15"></a>
#### H-15 · P1 · TUI (Windows, non-US keyboard layouts) · Text typed with AltGr may be dropped, and the plain-key fallbacks are not plain on non-US layouts

- **Problem.** Prompts insert text only when the key has no modifier or only Shift. The panel fallbacks `.` `,` `[` `]` and `=` require no modifier at all.
  - On a Czech QWERTZ layout, `[ ] { } @ # $ & * < >` are AltGr (Ctrl+Alt) characters, and so are `\` and `|` on keyboards without the 102nd key (ANSI-shaped laptops); on a German layout, `=` is Shift+0.
  - The desktop deliberately treats Ctrl+Alt as AltGr ("@" on a Czech keyboard); the terminal does not.
  - FileCat reads Windows console input as VT text (`Init("ansi")`), where Terminal.Gui adds a modifier only to A–Z, so these characters most likely arrive unmodified and work. Where conhost or ConPTY sends an AltGr chord with an ESC prefix instead, it arrives as Alt plus the character, and a Czech user on such a keyboard cannot type `\` into Ctrl+L or a copy destination, so Windows paths cannot be typed at all. The owner's PC uses the cs-CZ layout.
  - The test fixture sends every character without modifiers, so the tests cannot catch this.
- **Where.** `src/FileCat.Terminal/TerminalTextField.cs:94`, `src/FileCat.Terminal/LocalTerminalSession.cs:622-625`, `src/FileCat.Terminal/LocalTerminalSession.cs:671`, `src/FileCat.App/Views/MainWindow.axaml.cs:1014-1024`, `src/FileCat.Core/Commands/CommandRegistry.cs:296-298`, `tests/FileCat.Terminal.Tests/TerminalSessionFixture.cs:67-71`
- **Fix.** On Windows, treat Ctrl+Alt+printable (and Shift) as text, as the desktop does, and also Alt plus a character that only AltGr produces on the active layout. Match plain-key commands by the character produced, tolerating Shift and AltGr. Make the fixture deliver realistic modifiers for each layout.
- **Done when.** In Windows Terminal and conhost, with Czech and German layouts, typing `C:\Temp\[x]@y` into Ctrl+L and into a copy destination works, and `[` `]` `=` `.` `,` act as documented. Fixture tests cover unmodified, AltGr, ESC-prefixed and Shift deliveries.
- **Verified.** Code (the input path); Check (what conhost and ConPTY send for AltGr in VT input)

<a id="h-16"></a>
#### H-16 · P1 · TUI (Windows) · Windows ACL rule removal identifies the rule only by number, raw SID and hex mask, so Y can remove a different rule

- **Problem.** The U form asks for "the numbered ALLOW entry from the prior permissions page", but does not list the rules. The number is resolved against a fresh capture taken when the form opens, not the list the user read. The approval shows no account name and no rights in words, only `Account SID` and `mask 0x…`. If the DACL changes between M and U, Y removes a different rule.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:201`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:225-227`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:254-257`, `src/FileCat.Platform.Windows/Permissions/WindowsAccessGrantReview.cs:55-61`, `src/FileCat.Platform.Windows/Permissions/WindowsAccessGrantReview.cs:111-122`
- **Fix.** List the rules on the removal form, with account name, rights in words and inheritance. Bind the choice to the captured entry: SID, mask, flags, its position among identical entries, and a digest of the DACL. Show the DACL before and after in the approval, and refuse the removal when the digest changed.
- **Done when.** A test changes the DACL between M and U by inserting a rule before the chosen one. The approval shows the captured entry by name and rights, and Y either refuses or removes exactly that entry.
- **Verified.** Code* (display); Check (renumbering)

<a id="h-17"></a>
#### H-17 · P1 · TUI (Windows) · On Windows, every path separator is shown as `\\`

- **Problem.** `Evidence` treats `\` as its own escape character and writes it as `\\`. The panel location row (`ShownPath` = `Evidence(DisplayPath(…))`) and every review that uses `PathEvidence` therefore show `C:\\Users\\…` on Windows. The same doubled separators appear in any text copied from the screen. Tests already expect the doubled form (`Test phone\\Storage/photo.bin`). The terminal plan escapes "the escape introducer itself"; on Windows that rule turns every path unreadable. This review did not run the terminal on Windows; the finding was added in revision 3.
- **Where.** `src/FileCat.Terminal/TerminalText.cs:414`, `src/FileCat.Terminal/TerminalText.cs:436`, `src/FileCat.Terminal/TerminalText.cs:234`, `src/FileCat.Terminal/LocalTerminalSession.RecoveryImage.cs:652-653`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:685`, `tests/FileCat.Terminal.Tests/TerminalMtpDownloadTests.cs:48`, `docs/design/FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md:61`
- **Fix.** Make path evidence component-aware. Show the platform's separator unescaped, and escape `\` only inside a component where it is a legal name character: Unix and SFTP names, FTP names, MTP object names, archive members and Registry value names.

  Keep the rendering injective and honest:
  - Escapes still start with `\`, so a component whose name begins with a literal `u{` renders that `u` as `\u{75}`. Otherwise `C:\x\u{202E}fdp.exe` would read the same for a folder `x` holding a file named `u{202E}fdp.exe` and for one name containing a right-to-left override.
  - `PathEvidence` escapes `"` as `\u{22}`, not `\"`. Otherwise a root such as `C:\` renders as `"C:\"`, where `\"` reads as an escaped quote.
  - Separator look-alikes inside a name are escaped: the symbols that Unicode's `confusables.txt` maps to `/` or `\` (letters excluded), such as U+2044, U+2215, U+2216, U+2571, U+2572, U+27CB, U+27CD, U+29F5, U+29F8, U+29F9, U+2F03, U+FE68, U+FF0F and U+FF3C. Once real separators show single, `C:\Users∖Public∖x.exe` (one name containing U+2216) would otherwise read as three folder levels.

  Record the trade-off as an exception in the terminal plan, as H-08 does for TAB.
- **Done when.** On Windows, the panel row, the copy, delete and sync reviews, the Registry reviews and Find results show `C:\Users\x` with single separators. Additionally:
  - A Unix name `a\b` and a Registry value name `a\b` still render as `a\\b`.
  - The two paths of the injectivity example render differently.
  - A round-trip test decodes every rendered path in FileCat's frame back into its exact components, including the roots `C:\` and `\\server\share\`, Unix names that contain `"`, and names that contain each separator look-alike. Names that differ only in normalization are covered by M-66, because Terminal.Gui normalizes cells to NFC.
  - The hostile-name tests still pass.
- **Verified.** Code; Check (on screen in Windows Terminal)

<a id="h-18"></a>
#### H-18 · P1 · TUI · A server question from a background connection takes the screen from any page, and one stray letter trusts a new host key

- **Problem.** `ShowRemoteQuestion` switches to the remote prompt from whatever page is showing, and connection threads post their questions to it from the background. Until the user first opens a server location with Ctrl+L, `ProviderPromptGate` defers every question; after that, one session-wide flag lets every question through, from any connection. One semaphore shows one question at a time, and the pool runs one connection attempt per server at a time, waiting on its answer. The pool keeps up to four connections per server, and "trust once" is not remembered, so each new pooled connection of a running job asks again.
  - On a new host key or certificate, a bare O (trust once) or R (remember) accepts it; only a changed identity needs the typed `CHANGE`.
  - On the panels, O opens Sort and R the recovery image, so a user who presses either as the question arrives trusts a key they never saw. Host-key checking exists to stop exactly that.
  - A password or one-time-password prompt that arrives this way takes the text typed for the page it replaced, an archive password for example, and Enter sends it to the server.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Remote.cs:54-68`, `src/FileCat.Terminal/LocalTerminalSession.Remote.cs:93-99`, `src/FileCat.Terminal/TerminalRemoteInteraction.cs:36-45`, `src/FileCat.Terminal/TerminalRemoteInteraction.cs:81-82`, `src/FileCat.Terminal/TerminalRemoteInteraction.cs:91-100`, `src/FileCat.Terminal/LocalTerminalSession.cs:1109`, `src/FileCat.Application/ProviderPrompt.cs:57`, `src/FileCat.Remote/Sftp/Connections.cs:99`, `src/FileCat.Remote/Sftp/Connections.cs:188-200`, `src/FileCat.Remote/Sftp/Connections.cs:425-441`, `src/FileCat.Terminal/LocalTerminalSession.cs:615`, `src/FileCat.Terminal/LocalTerminalSession.cs:631`, `src/FileCat.Terminal/LocalTerminalSession.cs:759`
- **Fix.** 
  - **When a question shows.** A question shows at once only while the user is waiting for it: the call that raised it belongs to the page in front of the user, which is the page that shows its result (the panels for Ctrl+L, whose prompt closes as the call starts), for navigating, listing, opening a file, or a transfer review's own check; that page instance is still current; and no input, whether a key, a click or a paste, has arrived since the call began. The call carries a token for its page instance in an `AsyncLocal` marker, and the page revokes the token when it closes. Such a value flows into `Task.Run`, new threads, timers and continuations, so the entry points of job connections and pool refills suppress that flow (`ExecutionContext.SuppressFlow`) or reset the marker, and never carry it. Refreshes that no input started, such as a reload after a handoff or after a job, carry no token. The token replaces the session-wide flag.
  - **Every other question waits.** It joins a queue that replaces the single semaphore, so one waiting question holds no other back, and its connection attempt waits for the answer. Today such a question is refused before Ctrl+L (`TerminalRemoteInteraction.Ask` throws `PromptDeferredException`, "Not connected yet…", and the connection fails); the desktop's quiet connect stays as it is. The status line, or the footer of a page without one, counts it and names the first route that arrives on the detected host ("server question waiting: F12", or Ctrl+J where the host takes F12, as Yakuake and Guake do).
  - **Reaching it.** Operations lists every waiting question, and Enter on its row opens it. F12 opens Operations from every page as an overlay on the return stack of H-07, so Esc returns to the page as it was; so do Ctrl+J, which a terminal without the kitty protocol delivers as Ctrl+Enter (H-14), and an entry in the Actions menu. The exceptions: Key capture reports F12 itself; the notice below 60×18 takes only Esc, F10 and Ctrl+Q; remote edit and archive edit keep closing themselves before they open Operations; and archive add keeps deferring F12 while it submits.
  - **A page that waits on a waiting question.** When the page in front starts a call that waits on an attempt whose question is already waiting, as Ctrl+L to a server does after its pooled connection asked first, that question shows at once under the same rule: the page is current, and no input has arrived since.
  - **Trust.** A new host key or certificate is trusted only after the typed word `trust`, then O, which trusts it until FileCat exits, or R, which remembers it; a changed identity already needs `CHANGE`. O and R act in either case once the word is complete (M-72, M-44). A trust-until-exit answer is kept in memory, keyed by host, port and key fingerprint, so the pool's other connections to that server do not ask again.
  - Every question opens with an empty field and, as C-01 defines it, ignores every key but Esc for its first 250 ms.
- **Done when.** A test types `/srv/library` into the Location prompt (Ctrl+L), and separately presses O and R on the panels, while a job's pooled connection asks about a new host key: no trust is recorded, no typed text reaches the question, and the status line and Operations show it waiting. Further tests:
  - opened from Operations, O or R alone trusts nothing until `trust` is typed; with Caps Lock on, `TRUST` then Shift+O trusts the key until FileCat exits;
  - after that answer, the job's next three pooled connections to that server do not ask again, and a new FileCat session asks again;
  - with a job's question waiting, Ctrl+L to the same server shows that question at once if no key is pressed meanwhile, and a question about another server is not held behind it;
  - Ctrl+L to a server whose password question comes after 1 s, then Tab, a ZIP password prompt and typing: the server question waits, receives no characters, and the ZIP opens with the typed password;
  - a pool refill that starts during a page's own listing queues its question instead of showing it;
  - F12 on the copy review opens Operations, and Esc returns to the review unchanged; in a PTY without the kitty protocol, Ctrl+J does the same.
- **Verified.** Code

<a id="h-19"></a>
#### H-19 · P1 · Desktop (outside this review's scope; found while checking I-12) · Run a command for each item can hand its command the wrong file: cmd.exe garbles quoted names, a name starting with `-` acts as an option, and commands can run outside the item's folder

- **Problem.** In shell mode on Windows, the tool passes the whole command line to `cmd.exe /d /v:off /s /c` as one `ProcessStartInfo.ArgumentList` element. .NET quotes that element for `CommandLineToArgvW` and writes every `"` inside it as `\"`, which cmd.exe does not understand: it keeps the backslashes, and treats the quotes as its own. Every name that needed quotes reaches the program with stray `\` and `"` characters. The round-19 reviewer ran `echo "a&b.txt"` this way, and it printed `\"a&b.txt\"`; passed raw, the same line prints `"a&b.txt"`. The unit test compares only the argument list, so it passes.

  Even passed raw, the quoting garbles paths. `QuoteCmd` splits a value at each `%`, escapes the `%` outside the quotes as `^%`, and quotes each piece, so a piece that ends in `\` gets `\"`. Programs that split their own command line by the `CommandLineToArgvW` rules (.NET, Python, Git's tools) read that as a literal quote: `C:\a b\%x y` reaches them as `C:\a b"%x` and `y`. The working directory is the item's folder, so `y` names a file there, and `rm {file}` would delete it. The template can put a backslash before a quote too: `tool {dir}\{stem}.tmp`, with a stem `my file`, becomes `C:\work\"my file".tmp`, which such a program reads as `C:\work"my` and `file.tmp`.

  The working directory is meant to be the item's folder (the dialog says "each in its item's folder"), but two things move it. cmd.exe refuses a UNC or `\\?\` current directory and runs in C:\Windows instead ("UNC paths are not supported. Defaulting to Windows directory."). It runs the line in shell mode, where it is the default shell on Windows; it runs `.bat` and `.cmd` programs; and it runs as the program itself in program mode (`cmd /c del *.bak`), which the planner checks only for unusual placeholder values. Other programs on the planner's shell list may leave such a folder too: wsl.exe cannot translate it and likely starts in the Linux home folder (a Check). The executor also falls back to FileCat's own current directory whenever `Directory.Exists` does not see the item's folder, as after a rename by an earlier item's command, or on a share that denies access. A relative name (`{name}`, `{stem}`), or a command's own relative path such as `del *.bak`, then acts on files in that other folder, and the job reports the command's own exit code, which can be success: `cmd /c del` of a missing file exits 0.

  With the `auto`, `cmd` and `wt` settings, the desktop command line runs cmd.exe (the `powershell` and `pwsh` settings run PowerShell): directly, or inside Windows Terminal (`wt -d <folder> cmd.exe /D /K <line>`), which `auto`, the default, picks wherever Windows Terminal is registered, as on Windows 11. In a share or a `\\?\` folder, cmd.exe runs in C:\Windows, where a typed `del *.tmp` acts. Windows Terminal also parses everything given to `wt.exe` again: it splits it into separate commands at every `;` that no backslash escapes, and rebuilds each command line with quotes only around arguments that hold a space. So a typed `git pull; git status` runs its second part in a new tab, an inserted name without spaces loses its quotes (`notepad "x&del,y.doc&.txt"` runs as `notepad x&del,y.doc&.txt`, which runs `del`), and a folder whose name holds `;` breaks `-d`. Open terminal starts cmd.exe only with the `cmd` setting; with `auto` it starts Windows Terminal, where a folder named `a;calc` starts calc.exe in a second tab, or pwsh or Windows PowerShell. The command line also starts `cmd.exe /D /K <line>` without `/S` and `/V:OFF`. Without `/S`, cmd.exe applies its old rule to a line that starts with a quote and holds more than two quotes, and strips the first and the last: two inserted names, `"my tool.bat" "a b.txt"`, then run `my.bat` from the current folder with the arguments `tool.bat" "a b.txt`. Without `/V:OFF`, where the registry turns delayed expansion on, an inserted `a!OS!b.txt` arrives as `aWindows_NTb.txt`.

  Shell mode also quotes a name that starts with `-` without a `./` prefix (`'-rf'` under POSIX shells, bare `-rf` under cmd.exe), so `rm {name}` reads it as options; program mode refuses such a value only at the start of a token. No mode refuses names with control characters. The planner's PowerShell path, which the dialog never offers, runs Windows PowerShell 5.1, which passes a native argument that ends in `\` merged with the next one.
- **Where.** `src/FileCat.Core/Tools/ApplyCommand.cs:20`, `src/FileCat.Core/Tools/ApplyCommand.cs:59`, `src/FileCat.Core/Tools/ApplyCommand.cs:83-99`, `src/FileCat.Core/Tools/ApplyCommand.cs:104-124`, `src/FileCat.Core/Tools/ApplyCommand.cs:155-165`, `src/FileCat.Core/Tools/ApplyCommand.cs:262-300`, `src/FileCat.Core/Tools/ShellQuoting.cs:11-36`, `tests/FileCat.Core.Tests/ApplyCommandTests.cs:59-63`, `src/FileCat.App/ViewModels/MainViewModel.Apply.cs:22-33`, `src/FileCat.App/ViewModels/MainViewModel.Apply.cs:50-64`, `src/FileCat.App/ViewModels/MainViewModel.Apply.cs:86`, `src/FileCat.App/ViewModels/MainViewModel.Commands.cs:1235`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:291`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:300-324`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:406`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:160-163`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:182-186`, `src/FileCat.App/ViewModels/MainViewModel.CommandLine.cs:38-45`, `src/FileCat.Core/State/StateModels.cs:39`, `src/FileCat.Core/Tools/ApplyCommand.cs:134`, `src/FileCat.Platform.Windows/WindowsShellServices.cs:284-288`, `src/FileCat.Core/FileSystem/LocalFileSystemProvider.cs:307`
- **Fix.** 
  - Pass a cmd.exe line raw, through `ProcessStartInfo.Arguments` as `/d /v:off /s /c "<line>"`; keep `ArgumentList` for programs run directly.
  - Backslashes before a quote reach the program as written. In `QuoteCmd`, a quoted piece's own trailing backslashes go after its closing quote: `C:\a b\%x y` becomes `"C:\a b"\^%"x y"`, and a share root with its trailing separator (`\\srv\my share\`) becomes `"\\srv\my share"\`; a drive root (`C:\`) needs no quotes. Before every opening quote that FileCat adds, the whole run of backslashes that ends there is doubled, whoever wrote it: the template, an unquoted value such as `C:\` or `\\srv\share\`, or a quoted piece's moved-out trailing separators. So `{dir}\{stem}.tmp` gives `C:\work\\"my file".tmp`, which arrives as `C:\work\my file.tmp`, and `{target}\{stem}.mp4` with the target `D:\` gives `D:\\\\"my video".mp4`, which arrives as `D:\\my video.mp4`, exactly what the template asked for. Name insertion into the desktop command line and `QuoteForDisplay` use `QuoteCmd` too, and its tests cover them.
  - Never fall back to another folder: an item whose folder is missing or unreadable fails with that reason, and nothing runs for it.
  - In a UNC or `\\?\` folder, an item is refused before anything runs when cmd.exe, or another program from the planner's shell list except Windows PowerShell and pwsh, would run it: shell mode under cmd.exe, a `.bat` or `.cmd` program, or such a shell named as the program (`cmd /c del *.bak`, `wsl rm {name}`, `bash -c …`). There `{name}`, `{stem}` and `{ext}` are refused for every program, and `{file}`, whose full path does not depend on the folder, is asked for instead. A program that starts cmd.exe itself (a make recipe, a Git hook, node's `exec`) or a WSL distribution's own launcher (`ubuntu.exe`) can still leave the folder, unseen by FileCat: a stated residual, bounded to that program's own relative paths. The refusal suggests running the program directly, without "Run through the shell", or a mapped drive.
  - The desktop command line never passes a typed line through `wt.exe` unparsed. With `auto` or `cmd`, it starts System32's cmd.exe directly, which Windows' default-terminal setting hosts in Windows Terminal where the user chose that. With `wt`, the line goes through `wt.exe` only if a model of Windows Terminal's parsing, applied to the whole `wt.exe` argument string with its `-d` folder (its argument split, its split at every `;` that no backslash escapes, its turning `\;` into `;`, and its rebuild that quotes only arguments with a space), gives back exactly the folder and the cmd.exe command line FileCat built; otherwise it is refused, naming the `auto` and `cmd` settings. A `;` in the folder therefore refuses the command line under `wt`. With cmd.exe, the command line refuses a share or a `\\?\` folder; the `powershell` and `pwsh` settings run there as usual.
  - The command line starts `cmd.exe /D /V:OFF /S /K "<line>"` on every route: `/S` stops cmd.exe's old rule from stripping the line's first and last quotes, and `/V:OFF` stops `!` expansion, also for what the user types next in that window.
  - Open terminal refuses cmd.exe in such a folder, and refuses to pass `wt -d` a folder whose name holds `;`. Windows PowerShell and pwsh start in a share as usual, and Windows Terminal starts its own profile's shell there, which is a Check.
  - In shell mode, a `{name}` or `{stem}` that starts a word, and whose value starts with `-`, is written with its folder (`./`, or `.\` under cmd.exe), added to the value before it is quoted (`".\-a b"`), because `CommandLineToArgvW` reads a backslash before any quote as escaping it. Such a value inside a word, or in any other placeholder, is refused, as program mode refuses such a value at the start of a token.
  - Refuse names with control characters in both modes.
  - Remove the planner's PowerShell path, which the dialog never offers.
- **Done when.** An end-to-end test runs a small program through cmd.exe and `/bin/sh` in shell mode with `{name}` values holding a space, `&`, `%PATH%`, `!OS!`, `^` and a leading `-`, and with `{file}`, `{dir}` and `{target}` values holding a folder that starts with `%` after a space (`C:\a b\%x y`), `C:\proj\%USERPROFILE%\x.txt` and a drive root, with a `{target}` that is a share root, with a `{name}` of `-a b.txt`, with the template `{dir}\{stem}.tmp` for a stem `my file`, with `{target}\{stem}.tmp` for the targets `D:\` and `\\srv\my share\`, and with `{dir}{name}` for an item in a drive root. The program receives each value exactly, as one argument, and the leading `-` as part of a path. A planner test with UNC and `\\?\` item folders refuses shell mode, a batch file, and a program-mode `cmd /c del {name}` and `wsl rm {name}` before anything runs, while PowerShell and a program named directly with `{file}` run, and the same program with `{name}` is refused; `wsl.exe -e pwd` started in a share shows where WSL lands (a Check); an item whose folder is removed after the review fails, and nothing runs anywhere else. Name insertion and `QuoteForDisplay` pass the same quoting tests, and the desktop command line is refused in a share and in a `\\?\` folder with the shell set to `auto` (with and without a registered Windows Terminal), `cmd` and `wt`. With `auto` and Windows Terminal registered, `echo` followed by the inserted name `x&echo,PWNED&.txt` prints that name and nothing else; with `wt`, a typed `;`, a folder named `a;b`, or a line that the parser model would change is refused, and unit tests cover the model, `\;` included; Open terminal, with `auto` and Windows Terminal registered and with `wt`, refuses a folder named `a;b`. The command line runs `"my tool.bat" "a b.txt"` as that batch file with one argument, and an inserted `a!OS!b.txt` arrives unchanged with delayed expansion on.
- **Verified.** Code, Live (a harmless `cmd /c echo` through .NET, review round 19)

### 2.3 Medium

#### GUI disk usage

| ID | Pri | Area | Finding | Verified |
|---|---|---|---|---|
| [M-01](#m-01) | P1 | GUI disk usage | No visual hierarchy: every action is an equal gray button, and Analysis actions is an inline row instead of the planned menu | Live |
| [M-02](#m-02) | P1 | GUI disk usage | After scanning one folder, results open at a synthetic "All locations" level whose table has a single row | Live, Code* |
| [M-03](#m-03) | P1 | GUI disk usage | Engineering wording on every surface slows reading | Live |
| [M-04](#m-04) | P1 | GUI disk usage | The "Partial results" badge shows during every running scan, and on every scope after it | Live, Code* |
| [M-05](#m-05) | P1 | GUI disk usage | Coverage details lists counters, but never names what was not read, why, or what to do | Live, Code |
| [M-06](#m-06) | P1 | GUI disk usage | The treemap stops after four levels and skips tiles under about 100×90 px, hiding large deep files | Live, Code |
| [M-07](#m-07) | P1 | GUI disk usage | The table lacks the basics of a disk-usage table | Live |
| [M-08](#m-08) | P1 | GUI disk usage | The chart and the table show different levels, and arrow keys jump the selection to a top-level item | Live, Code |
| [M-09](#m-09) | P1 | GUI disk usage | A setup form comes before any result and speaks implementation | Live |
| [M-10](#m-10) | P2 | GUI disk usage | The sunburst always reserves four rings, so a shallow scope is a small thin donut without labels | Live, Code |
| [M-11](#m-11) | P2 | GUI disk usage | Table columns disappear between about 900 and 1080 px | Live, Code |
| [M-12](#m-12) | P1 | GUI disk usage | Tiles, segments and rows have no context menu | Code |
| [M-13](#m-13) | P2 | GUI disk usage | A scan shows no progress bar or estimate, and the layout jumps while it runs | Live |
| [M-14](#m-14) | P2 | GUI disk usage | Rescan all drops the panel display filter in the original tab | Code |
| [M-15](#m-15) | P2 | GUI disk usage | The chart/table splitter snaps back on the next refresh | Code; Check (the visual jump) |
| [M-16](#m-16) | P2 | GUI disk usage | Save…, Compare…, Open saved…, History… and Export become disabled with no visible reason | Code* |
| [M-17](#m-17) | P2 | GUI disk usage | History rows do not say which location was scanned | Code* |
| [M-18](#m-18) | P2 | GUI disk usage | Typing a bare drive such as "C:" scans the current folder on C:, not the drive | Check (enter C: and press Start) |
| [M-19](#m-19) | P2 | GUI disk usage | The memory table's mark checkboxes have no accessible name, and rows read as bare value lists | Code* |
| [M-20](#m-20) | P3 | GUI disk usage | An invalid query leaves "· applying filter" in the headline forever | Code* |
| [M-21](#m-21) | P3 | GUI disk usage | Enter in the Save name box cancels the save without a message | Code |
| [M-22](#m-22) | P3 | GUI disk usage | After the Save, Open saved, Compare or Export dialogs close, focus lands on the tab strip | Check (where keyboard focus lands after cancelling Save) |
| [M-23](#m-23) | P3 | GUI disk usage (indexed view) | Indexed tabs ignore most keymap commands | Code* |
| [M-24](#m-24) | P3 | GUI disk usage (indexed view) | Enter does not apply an indexed query, and unrelated changes silently apply the typed text | Code* |
| [M-25](#m-25) | P3 | GUI disk usage (indexed view) | The indexed coverage chip doubles as the general status line | Code* |
| [M-26](#m-26) | P3 | GUI disk usage | History → "Open observations" creates a window FileCat does not track | Code* |

<a id="m-01"></a>
#### M-01 · P1 · GUI disk usage · No visual hierarchy: every action is an equal gray button, and Analysis actions is an inline row instead of the planned menu

- **Problem.** About 37 controls share one style: 23 above the chart, 8 basket buttons and 6 inspector buttons in the captured state (the inspector has seven actions in all). The core loop of looking, drilling in and acting gets the same weight as Compare, Save, Export entire inventory, Resource limits or Review duplicate candidates. "Analysis actions" toggles a row of nine more buttons into the layout, although the approved UX plan asks for a menu. The legend is a full-width bar.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:388-392`, `docs/design/FILECAT_DISK_SPACE_UX_IMPROVEMENT_PLAN.md:21`
- **Evidence.** [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png), [gui-11-analysis-actions-row.png](evidence/ux-review-20261207/gui-11-analysis-actions-row.png)
- **Fix.** Give every control a home, keeping the approved plan's rules: Save, Compare, navigation and the scan controls stay directly reachable, and the view switcher keeps grouping beside it. Some commands have two homes, a visible one and the context menu.

  | Control (today) | New home |
  |---|---|
  | Back, Forward, Up, breadcrumbs | one navigation row (breadcrumb bar with Back, Forward and Up) |
  | Treemap, Sunburst, Table; Grouping | toolbar: the segmented view switch, with the grouping combo beside it |
  | Measure | toolbar |
  | Search, Case sensitive, Clear filter | toolbar search box with an options dropdown |
  | Pause, Stop, Rescan all, Refresh branch | toolbar scan-state group |
  | Save…, Compare… | toolbar |
  | Color | legend chip strip |
  | Sort table and direction | table header (click to sort) |
  | Coverage details, Volume capacity | links in the summary line |
  | Analysis actions (Open saved, Import, Open comparison, Candidate recipes, Export entire inventory, Export report, Copy summary, History, Resource limits) | a labeled "Analysis actions ▾" menu button, as the plan asks, with focus restored to it when the menu closes |
  | Mark matching files in this scope | toolbar "Mark…" menu and the table context menu, reachable with no marks |
  | Clear marks, Review marked entries, Show selection in results, duplicate and basket reviews, Review cleanup | marks panel, shown while marks exist, and the context menu |
  | Inspector actions (Preview, Reveal in panel, Copy path, Copy details, Show in captured folder, Mark current members, Bind current source…) | the inspector, as one compact row with Preview and Reveal in panel as primary buttons, and the table's context menu |
  | New analysis, Close analysis, Continue in FileCat | tab strip: "+", the tab's close button, and "Hide" in Analysis actions |

  Use the theme's primary and secondary button styles.
- **Done when.** A test walks the command list. Every command is in its documented home or homes and can be reached by keyboard. Save, Compare, navigation, the scan controls and "Mark…" are reachable without opening a menu. Closing the Analysis actions menu returns focus to its button. The toolbar takes one row at 1600×1000, at most two rows at 1180×780 and 1000×700, and at most three down to 640 px; below 640 px, where the window shows the table only, its buttons collapse to icons with tooltips and keep their homes.
- **Verified.** Live

<a id="m-02"></a>
#### M-02 · P1 · GUI disk usage · After scanning one folder, results open at a synthetic "All locations" level whose table has a single row

- **Problem.** The heading names the folder, while the bold breadcrumb says "All locations", and the table's only row is the folder itself, so every user must drill in once before seeing anything. This level also uses up one of the treemap's four levels (M-06). The UX plan reserves "All locations" for real aggregates.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.ResultPresentation.cs:200-202`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Navigation.cs:43-60`
- **Evidence.** [gui-02-result-default-1180x780.png](evidence/ux-review-20261207/gui-02-result-default-1180x780.png), [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png)
- **Fix.** With one location, open on its children, start the breadcrumb at the folder, and show "All locations" only when there are two or more locations.
- **Done when.** A rendering test scans one folder: the table lists its children and the breadcrumb starts at the folder. With two locations, "All locations" appears as the root.
- **Verified.** Live, Code*

<a id="m-03"></a>
#### M-03 · P1 · GUI disk usage · Engineering wording on every surface slows reading

- **Problem.** Examples:
  - the headline "On disk — reported: 94,4 MiB known";
  - the column header "Active metric";
  - "observed file paths" and "Complete under the scan policy";
  - the status line "Values are observations over time. Using bounded memory…";
  - the permanent notice "Direct changes watched at 1 of 1 selected locations. Other changes can go undetected.";
  - `\\?\`-prefixed paths and "Observations do not authorize current filesystem operations." in the inspector;
  - "The installed read-only NTFS metadata helper has not been qualified." on the setup screen.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.ResultPresentation.cs:182-202`, `src/FileCat.App/Views/DiskSpaceWindow.Layout.cs:230`
- **Evidence.** [gui-01-setup-1180x780.png](evidence/ux-review-20261207/gui-01-setup-1180x780.png), [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png), [gui-05-legend-open.png](evidence/ux-review-20261207/gui-05-legend-open.png)
- **Fix.** 
  - Write a plain summary, formatted in the user's culture ("94,4 MiB on disk · 1 folder couldn't be read").
  - Move qualifiers into tooltips and the details view.
  - Show paths without the `\\?\` prefix.
  - Name the value column after the measure.
  - Drop the permanent notices, keeping them in details.
- **Done when.** A wording test fails if visible text contains "Active metric", "observed file paths", "known" in the headline, or a `\\?\` prefix. A headless capture shows the plain summary.
- **Verified.** Live

<a id="m-04"></a>
#### M-04 · P1 · GUI disk usage · The "Partial results" badge shows during every running scan, and on every scope after it

- **Problem.** The coordinator reports `Partial` until the scan finishes, and the headline has no "running" branch. After the scan, coverage stays global: the warning shows even inside folders that were read completely (Downloads, in the fixture).
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.ResultPresentation.cs:182-198`, `src/FileCat.Core/Analysis/AnalysisCoordinator.cs:122`
- **Evidence.** [ds-18-big-scan-0s](evidence/ux-review-20261207/gui/ds-18-big-scan-0s.png), [gui-02-result-default-1180x780.png](evidence/ux-review-20261207/gui-02-result-default-1180x780.png)
- **Fix.** While the scan runs, show "Scanning · results so far". Once it finishes, report coverage for the scope being viewed ("this folder complete · 1 folder elsewhere unread"). The terminal shares this rule (M-29).
- **Done when.** Tests: during a scan, no warning badge is shown; inside a fully read folder, no partial badge is shown, while the root still shows its own.
- **Verified.** Live, Code*

<a id="m-05"></a>
#### M-05 · P1 · GUI disk usage · Coverage details lists counters, but never names what was not read, why, or what to do

- **Problem.** The dialog is a paragraph: "Missing measurements: 0. Traversal boundaries: 1; issues: 2 …". The existing recipe "Unmeasured and unreadable locations" already lists those folders, but nothing links to it. The model cannot say why a folder was not read: `AnalysisIssue` stores only `Code`, `NodeId` and `State` (I-01).
- **Where.** `src/FileCat.Core/Analysis/AnalysisRecipes.cs:57`, `src/FileCat.Core/Analysis/AnalysisModel.cs:79`
- **Evidence.** [gui-09-coverage-details.png](evidence/ux-review-20261207/gui-09-coverage-details.png)
- **Fix.** Coverage details lists the unread items, reusing the recipe. Each item shows its path and reason ("Access denied"), and offers Reveal, Rescan and Show in results.
- **Done when.** With a fixture containing an unreadable folder, Coverage details names that folder with its reason, and its Reveal action selects it in a panel.
- **Verified.** Live, Code

<a id="m-06"></a>
#### M-06 · P1 · GUI disk usage · The treemap stops after four levels and skips tiles under about 100×90 px, hiding large deep files

- **Problem.** Layout subdivides while `depth < 3`, which is four levels including the scope's children. It subdivides only tiles at least 100 px wide and `TileLabelHeight + 40` tall, about 90 px at the default font, and every level spends a label band.
  - The synthetic "All locations" level (M-02) uses up one level. At that scope the fixture's 43 MiB "2026" tile is empty, while at the folder root the same tile shows both videos.
  - Deep trees (source checkouts, node_modules, photo libraries) never show their files at the top.
- **Where.** `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:54`, `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:331-341`
- **Evidence.** [gui-04-result-1920x1200.png](evidence/ux-review-20261207/gui-04-result-1920x1200.png), [gui-05-legend-open.png](evidence/ux-review-20261207/gui-05-legend-open.png)
- **Fix.** Lay out down to the files, cut off by an area threshold rather than a depth. Draw folder label bands only when they fit, and otherwise use a thin outline. Drop the synthetic level (M-02).
- **Done when.** At 1180×780 the fixture's 31 MiB and 12 MiB videos are visible tiles from the folder root. With the area threshold at 4×4 px, a test asserts that files drawn as their own tiles hold at least 90% of the fixture scope's bytes.
- **Verified.** Live, Code

<a id="m-07"></a>
#### M-07 · P1 · GUI disk usage · The table lacks the basics of a disk-usage table

- **Problem.** The table has:
  - no share-of-parent percentage or bar;
  - no folder or file icons, so folders and files look alike;
  - an "Active metric" header;
  - "Files" and "State" headers that touch;
  - text in numeric columns ("Shared at ancestor", "Unknown", "Not measured");
  - "Observed" in every row;
  - "2 335 observed (coverage partial)" wrapping onto two lines.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Layout.cs:209-233`
- **Evidence.** [gui-08-table-mode.png](evidence/ux-review-20261207/gui-08-table-mode.png)
- **Fix.** Add a "% of parent" column with an inline bar, and folder and file icons. Name the value column after the measure. Show the state only as a badge when it is not Observed. Put text states in their own column, so numeric columns stay numeric.
- **Done when.** A rendering test checks:
  - the header names;
  - the percentage column: every row of known size shows its share of the level's known total. The computed shares sum to 100% within 0.1%, the synthetic "Directory allocation" and "Shared hard-linked files" rows included, and the shown shares, rounded by the largest-remainder method, sum to exactly 100%. A row of unknown size shows "unknown" instead of a share; shared and unknown rows carry their state badge;
  - the icons;
  - that no numeric cell holds text.

  The table-mode capture shows the new layout.
- **Verified.** Live

<a id="m-08"></a>
#### M-08 · P1 · GUI disk usage · The chart and the table show different levels, and arrow keys jump the selection to a top-level item

- **Problem.** The treemap shows nested descendants, but the table shows only the scope's children, so a clicked deep tile cannot be highlighted in the table. Arrow keys work on the scope's children: `IndexOf(deep key)` is −1, so the selection jumps to the first top-level item (live: clicking "bin" and pressing Right twice selected the root). The approved plan requires the chart and table to stay synchronized.
- **Where.** `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:286-296`, `docs/design/FILECAT_DISK_SPACE_UX_IMPROVEMENT_PLAN.md:26`
- **Evidence.** [ds-21-keys-right2](evidence/ux-review-20261207/gui/ds-21-keys-right2.png)
- **Fix.** Selecting a deep tile scopes the table to the tile's parent and selects the tile there (or use the tree table of I-03). Arrow keys move among the focused item's siblings, spatially in the treemap.
- **Done when.** A test clicks a deep tile: the table shows its siblings with that tile selected, and Right selects the next sibling, never the root.
- **Verified.** Live, Code

<a id="m-09"></a>
#### M-09 · P1 · GUI disk usage · A setup form comes before any result and speaks implementation

- **Problem.** Opening Disk usage on a panel folder shows a form first: Standard allocation, Use a private index, Resource limits, Exclude folders, and "The installed read-only NTFS metadata helper has not been qualified.". Start sits at the bottom left, far from the path, and there is no drive list with used and free bars.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:344-386`
- **Evidence.** [gui-01-setup-1180x780.png](evidence/ux-review-20261207/gui-01-setup-1180x780.png)
- **Fix.** When the command is given on a panel folder, start at once, or show one large "Scan ‹folder›" button beside the path. Move the options under "Options", and the NTFS helper notice into it. See I-02 for the drive list.
- **Done when.** "Disk usage…" on a panel folder shows results without another click, unless the user has turned on "Always show options". The setup form fits at 380×430 with Start visible.
- **Verified.** Live

<a id="m-10"></a>
#### M-10 · P2 · GUI disk usage · The sunburst always reserves four rings, so a shallow scope is a small thin donut without labels

- **Problem.** Each ring is a quarter of the radius outside the hole (`(1 − hole) / 4`), whether or not deeper levels exist. In the Downloads scope, the ring occupies about a quarter of the chart's height in a large empty area. Segments have no labels.
- **Where.** `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:365-371`, `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:389-390`
- **Evidence.** [gui-07-sunburst-shallow.png](evidence/ux-review-20261207/gui-07-sunburst-shallow.png)
- **Fix.** Size the rings to the depth that is actually present. Label segments whose arc is long enough, and draw a callout for the selected one.
- **Done when.** At a scope one level deep, the ring fills at least 80% of the available radius. Segments spanning at least 15° show their name and size.
- **Verified.** Live, Code

<a id="m-11"></a>
#### M-11 · P2 · GUI disk usage · Table columns disappear between about 900 and 1080 px

- **Problem.** The table's columns already measure the table's own width, but the 300 px inspector appears as soon as the window is 900 px wide. From 900 to about 1080 px the table loses File size, Files and State, which reappear only at wider sizes. With larger text, even the default window shows only Name and Value.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Layout.cs:220-230`, `src/FileCat.App/Views/DiskSpaceWindow.cs:940`
- **Evidence.** [gui-03-result-1000x700.png](evidence/ux-review-20261207/gui-03-result-1000x700.png)
- **Fix.** Show the inspector only when the table keeps room for all of its columns at the current content size, including those M-07 adds. Otherwise offer it as the "Inspect selection" pane.
- **Done when.** A test sizes the window from 640 to 1400 px in 20 px steps, at content sizes 13 and 20. Column visibility never decreases as width grows, and the inspector appears only while every table column stays visible.
- **Verified.** Live, Code

<a id="m-12"></a>
#### M-12 · P1 · GUI disk usage · Tiles, segments and rows have no context menu

- **Problem.** Only the breadcrumb ancestors button has a menu. Users expect a right-click menu with Open in panel, Reveal, Copy path, Properties, Review recycle or delete, Exclude folder and Rescan this folder.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:675-681`
- **Fix.** Give tiles, sunburst segments and table rows one shared context menu with those actions. It reuses the existing reviewed routes and opens on right-click, Shift+F10 and the Menu key.
- **Done when.** Tests open the menu on a tile, a segment and a row, and every item invokes the same command as its toolbar or inspector equivalent.
- **Verified.** Code

<a id="m-13"></a>
#### M-13 · P2 · GUI disk usage · A scan shows no progress bar or estimate, and the layout jumps while it runs

- **Problem.** Only a path count in the bottom status line shows progress. During the scan the basket bar gains "Select all after scan completes" and an explanatory line, then loses them, which shifts the content.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:306-307`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.cs:113`
- **Evidence.** [ds-18-big-scan-0s](evidence/ux-review-20261207/gui/ds-18-big-scan-0s.png), [ds-20-big-scan-6s](evidence/ux-review-20261207/gui/ds-20-big-scan-6s.png)
- **Fix.** Show progress inside the summary line: paths, bytes and elapsed time as text, with an inline determinate bar only when a total is known (a whole-volume scan against its used space), and otherwise counts alone. The percentage is held at 99% until the scan finishes, because hard links, compression and sparse files can make the bytes read exceed the used space. Reserve fixed space for the scan controls, so nothing above the chart moves and the budget of H-01 needs no extra row.
- **Done when.** A test records the control bounds at the start and end of a scan: nothing above the chart moves. On a whole-volume scan the percentage never decreases, stays below 100% while the scan runs, and shows 100% when it finishes. A folder scan shows counts without a percentage.
- **Verified.** Live

<a id="m-14"></a>
#### M-14 · P2 · GUI disk usage · Rescan all drops the panel display filter in the original tab

- **Problem.** `panelFilter = Running ? null : PanelFilter` is used while the old tab shows `Refreshing`. Totals become unfiltered, and "Preparing panel filter" stays shown until some other view change.
- **Where.** `src/FileCat.App/ViewModels/DiskSpaceViewModel.cs:141`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Rescan.cs:80`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Rescan.cs:88`
- **Fix.** Keep the original tab's filter while a rescan runs in its new tab, and rebuild once when the rescan finishes.
- **Done when.** A test starts Rescan all on a filtered tab and changes the sort in the old tab: its totals stay filtered, and the chip clears after the rescan.
- **Verified.** Code

<a id="m-15"></a>
#### M-15 · P2 · GUI disk usage · The chart/table splitter snaps back on the next refresh

- **Problem.** `Refresh()` resets row 0 to 3* every time, while row 2 keeps the dragged value, so the split jumps on the next click, scan tick or resize.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:461-462`, `src/FileCat.App/Views/DiskSpaceWindow.cs:938-939`
- **Fix.** Keep the user's split proportion, and persist it per window.
- **Done when.** A test drags the splitter, refreshes 10 times and resizes the window: the proportion is kept within 1%.
- **Verified.** Code; Check (the visual jump)

<a id="m-16"></a>
#### M-16 · P2 · GUI disk usage · Save…, Compare…, Open saved…, History… and Export become disabled with no visible reason

- **Problem.** `ActionButton` sets no ShowOnDisabled tip. The indexed view always shows a disabled "Select all after scan completes" button whose explanation can never appear.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:209-213`, `src/FileCat.App/Views/DiskSpaceWindow.cs:793-799`
- **Fix.** Give every disabled action a reason through a ShowOnDisabled tooltip, an accessible help text, and a status line on keyboard focus. Hide controls that can never be enabled in the current view.
- **Done when.** A test walks every disabled button: each one exposes a non-empty reason to tooltip and automation.
- **Verified.** Code*

<a id="m-17"></a>
#### M-17 · P2 · GUI disk usage · History rows do not say which location was scanned

- **Problem.** Rows read "time · size · complete under policy", so several scanned folders cannot be told apart without opening each one.
- **Where.** `src/FileCat.App/Services/AnalysisRollingHistoryController.Browsing.cs:10-17`
- **Fix.** Show the location name, the path tail and the measure in each row.
- **Done when.** A test with two scanned folders shows their names in the history list.
- **Verified.** Code*

<a id="m-18"></a>
#### M-18 · P2 · GUI disk usage · Typing a bare drive such as "C:" scans the current folder on C:, not the drive

- **Problem.** `Path.GetFullPath("C:")` resolves to the process's current directory on that drive, without any "review resolved locations" step.
- **Where.** `src/FileCat.App/ViewModels/DiskSpaceViewModel.Acquisition.cs:163`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Acquisition.cs:178`
- **Fix.** Treat a bare drive letter as its root (`C:\`). Show resolved locations whenever the resolution changed what was typed.
- **Done when.** A test enters `C:` and `C:foo`: the first resolves to `C:\`, the second asks for review.
- **Verified.** Check (enter C: and press Start)

<a id="m-19"></a>
#### M-19 · P2 · GUI disk usage · The memory table's mark checkboxes have no accessible name, and rows read as bare value lists

- **Problem.** Screen readers announce "check box, not checked" with no label. Row names are value lists without column names. Indexed rows do name their checkboxes ("Mark captured entry …").
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:722-727`, `src/FileCat.App/Views/DiskSpaceWindow.cs:745`
- **Fix.** Name each checkbox "Mark ‹name›", and give rows names in the form "‹name›, ‹measure› ‹value›, ‹share›".
- **Done when.** An automation-tree test finds named checkboxes and labelled row names. An NVDA spot check reads one row correctly.
- **Verified.** Code*

<a id="m-20"></a>
#### M-20 · P3 · GUI disk usage · An invalid query leaves "· applying filter" in the headline forever

- **Problem.** The headline appends "· applying filter" whenever the projection's filter differs from the typed query. An unparsable query never becomes the projection's filter, so the flag stays beside "Filter not applied".
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.cs:574`, `src/FileCat.App/Views/DiskSpaceWindow.cs:878-882`
- **Fix.** Compare the query against the last *accepted* query, and show the parse error in place of the flag.
- **Done when.** A test types an invalid query: the headline shows the error and no "applying filter"; fixing the query removes the error.
- **Verified.** Code*

<a id="m-21"></a>
#### M-21 · P3 · GUI disk usage · Enter in the Save name box cancels the save without a message

- **Problem.** Cancel is the default button, a deliberate choice that tests assert. But a user who types a name and presses Enter sees the dialog close with nothing saved and no message. The indexed "Open saved" dialog also defaults to Cancel, while the memory one defaults to Open.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Persistence.cs:42-44`
- **Fix.** Keep Cancel as the default, but when Enter cancels a dialog with a non-empty name, say so in the status line ("Not saved: press Save new inventory to save"). Use the same default in both Open dialogs.
- **Done when.** Tests: Enter in the Save dialog with a name shows the "Not saved" status; both Open dialogs share one default.
- **Verified.** Code

<a id="m-22"></a>
#### M-22 · P3 · GUI disk usage · After the Save, Open saved, Compare or Export dialogs close, focus lands on the tab strip

- **Problem.** The busy flag disables the invoking button before the dialog opens, so focus restore falls back to `_tabs`.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Persistence.cs:27`, `src/FileCat.App/Views/OverlayDialogService.cs:361-367`
- **Fix.** Re-enable the invoking control before restoring focus, or restore to it as soon as it is enabled again.
- **Done when.** A test activates Save… with the keyboard and cancels: keyboard focus is back on Save….
- **Verified.** Check (where keyboard focus lands after cancelling Save)

<a id="m-23"></a>
#### M-23 · P3 · GUI disk usage (indexed view) · Indexed tabs ignore most keymap commands

- **Problem.** Ctrl+F, Alt+Left/Right and Esc do nothing in indexed tabs, and remapping Mark, Enter or Parent has no effect there; memory tabs handle all of them.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:839-874`
- **Fix.** Resolve keys through the shared keymap in indexed tabs, as memory tabs do.
- **Done when.** A test remaps Mark and Parent, and the new chords work in both tab kinds, as do Ctrl+F and Alt+Left/Right.
- **Verified.** Code*

<a id="m-24"></a>
#### M-24 · P3 · GUI disk usage (indexed view) · Enter does not apply an indexed query, and unrelated changes silently apply the typed text

- **Problem.** Only the Apply button applies a query, and Case sensitive does nothing until Apply. Changing the metric, grouping or location silently applies whatever unapplied text is in the box.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:264-267`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:402-404`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:536`
- **Fix.** Enter applies the query. Other changes use the last applied query, and an unapplied edit is shown with a marker.
- **Done when.** Tests: Enter applies the query; changing the metric with unapplied text keeps the applied query.
- **Verified.** Code*

<a id="m-25"></a>
#### M-25 · P3 · GUI disk usage (indexed view) · The indexed coverage chip doubles as the general status line

- **Problem.** Navigation, rescan progress, saving, range marking and errors all overwrite the coverage headline. "Saved X." appears in the warning style of a partial result, and after a failed navigation the coverage state is gone until the next publish.
- **Where.** `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:294`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:531`
- **Fix.** Separate the coverage chip from the status line, as the memory view does.
- **Done when.** A test saves and then navigates: the coverage chip is unchanged, and the status line shows the messages.
- **Verified.** Code*

<a id="m-26"></a>
#### M-26 · P3 · GUI disk usage · History → "Open observations" creates a window FileCat does not track

- **Problem.** In that window:
  - "New analysis" does nothing, because its callback is null;
  - marks made there are not protected when the app exits;
  - "Continue in FileCat" hides it with no way back, while it keeps one of the eight session slots.
- **Where.** `src/FileCat.App/Views/AnalysisHistoryBrowser.cs:84-85`, `src/FileCat.App/Services/DiskSpaceWindowManager.cs:10-17`
- **Fix.** Open the history result as a tab in the managed Disk space window.
- **Done when.** A test opens a history entry: it appears as a tab, "New analysis" works, and the exit confirmation counts its marks.
- **Verified.** Code*

#### TUI disk usage

| ID | Pri | Area | Finding | Verified |
|---|---|---|---|---|
| [M-27](#m-27) | P1 | TUI disk usage | Esc discards the finished analysis without asking, even from the issues list | Live, Code |
| [M-28](#m-28) | P1 | TUI disk usage | In deep folders the scope line hides the current folder, its total and the coverage | Live, Code |
| [M-29](#m-29) | P1 | TUI disk usage | Coverage counts are global, but printed on every scope's line | Live, Code |
| [M-30](#m-30) | P1 | TUI disk usage | The hard-link group row always sorts last, while its members show 0 B | Live, Code |
| [M-31](#m-31) | P2 | TUI disk usage | Leaving disk usage leaves its status on the panels, with a wrong hint | Live, Code |
| [M-32](#m-32) | P2 | TUI disk usage | Disk usage re-sorts the scope on every render and was never tried on a large folder | Code; Check (on 10^5–10^6 entries) |

<a id="m-27"></a>
#### M-27 · P1 · TUI disk usage · Esc discards the finished analysis without asking, even from the issues list

- **Problem.** Esc disposes the analysis, and D then rescans from scratch. Esc in the issues list does the same, although there it reads as "back" (the footer says "Esc Close"). G, by contrast, keeps the analysis for D. On a large disk one key loses minutes of scanning.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:164-175`
- **Evidence.** [du-80x24-color/28-du-esc-from-issues](evidence/ux-review-20261207/frames/du-80x24-color/28-du-esc-from-issues.txt), [du-80x24-color/29-du-d-after-esc-immediate](evidence/ux-review-20261207/frames/du-80x24-color/29-du-d-after-esc-immediate.txt)
- **Fix.** Esc returns to the panels and keeps the analysis, so D comes back to it, as after G. Esc in the issues list returns to the table. Discarding is a separate key (for example X, "Discard analysis") that asks for confirmation and does not collide with paging keys (M-47).
- **Done when.** PTY tests: Esc then D shows the same analysis instantly ("Done … in" unchanged); Esc in the issues list shows the table; the discard key frees the analysis.
- **Verified.** Live, Code

<a id="m-28"></a>
#### M-28 · P1 · TUI disk usage · In deep folders the scope line hides the current folder, its total and the coverage

- **Problem.** The scope line puts the relative path first and cuts the line at its end, so in a deep folder the folder name, its total and the coverage disappear: `projects/alpha-service/src/main/resources/localized-assets/very-long-folder-n...`.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:436`
- **Evidence.** [du-80x24-color/06-du-deepest](evidence/ux-review-20261207/frames/du-80x24-color/06-du-deepest.txt)
- **Fix.** Put the total and coverage first, then the path cut from the left (keeping its tail): `248 KiB  …/another-quite-long-folder-name/leaf`.
- **Done when.** PTY tests at 60×18 and 80×24 in the deepest fixture folder show the folder name, the total and the coverage.
- **Verified.** Live, Code

<a id="m-29"></a>
#### M-29 · P1 · TUI disk usage · Coverage counts are global, but printed on every scope's line

- **Problem.** `projects  264 KiB  1 not read  2 not entered` refers to the locked folder and the link elsewhere; nothing inside projects is missing. This is the terminal side of M-04.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:431-435`
- **Evidence.** [du-80x24-color/05-du-projects](evidence/ux-review-20261207/frames/du-80x24-color/05-du-projects.txt)
- **Fix.** Count only the issues under the current scope, and add "(+N elsewhere)" when there are others.
- **Done when.** A PTY test in `projects` shows no local issue count, and shows "(+3 elsewhere)". The root shows "1 not read  2 not entered".
- **Verified.** Live, Code

<a id="m-30"></a>
#### M-30 · P1 · TUI disk usage · The hard-link group row always sorts last, while its members show 0 B

- **Problem.** Synthetic group rows are appended after every real row, whatever their size. In the 16-color run (17 rows at 80×24), "(Shared hard-linked files)" is the second-largest entry at 1.0 MiB, yet it sits below the visible rows. The user sees `hard-a.bin 0 B` and never learns where the megabyte went. In the truecolor run it is third and visible, but still last.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:296-297`
- **Evidence.** [tui-02-disk-usage-80x24-16color.png](evidence/ux-review-20261207/tui-02-disk-usage-80x24-16color.png), [c16-80x24/02-du](evidence/ux-review-20261207/frames/c16-80x24/02-du.txt), [du-80x24-color/02-du-done](evidence/ux-review-20261207/frames/du-80x24-color/02-du-done.txt)
- **Fix.** Sort group rows by value like the others. Mark members as shared (ncdu's `H`): `0 B  H  hard-a.bin (1.0 MiB shared)`.
- **Done when.** A PTY test with the hard-link fixture shows the group row in size order, and members carry the shared marker.
- **Verified.** Live, Code

<a id="m-31"></a>
#### M-31 · P2 · TUI disk usage · Leaving disk usage leaves its status on the panels, with a wrong hint

- **Problem.** After Esc, the panels still say "The analysis as it was read; R reads it again." On the panels, R starts the deleted-file scan of the focused file.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:63`, `src/FileCat.Terminal/LocalTerminalSession.cs:631`
- **Evidence.** [du-80x24-color/28-du-esc-from-issues](evidence/ux-review-20261207/frames/du-80x24-color/28-du-esc-from-issues.txt)
- **Fix.** Clear page-specific status when leaving a page, or scope status messages to the page that set them (L-29).
- **Done when.** A PTY test opens disk usage with D and returns with Esc: the panels show the focused-file line, not the disk-usage hint.
- **Verified.** Live, Code

<a id="m-32"></a>
#### M-32 · P2 · TUI disk usage · Disk usage re-sorts the scope on every render and was never tried on a large folder

- **Problem.** `UsageRows` sorts all children of the scope on every key and on every render, and a change is rendered twice (`HasChanges`, then `OnDrawingContent`). The review ran on 72–331 paths only.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:229`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:289-298`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:423`, `src/FileCat.Terminal/Program.cs:489-499`
- **Fix.** Cache the sorted rows per scope, metric and tree revision.
- **Done when.** A PTY check on a folder with 10^5 children and on a 10^6-path tree: Down, PgDn and M each answer within 50 ms after the scan.
- **Verified.** Code; Check (on 10^5–10^6 entries)

#### TUI

| ID | Pri | Area | Finding | Verified |
|---|---|---|---|---|
| [M-33](#m-33) | P1 | TUI | At 80×24 the dual-panel view shows names only, while 60–79 columns show more | Live, Code |
| [M-34](#m-34) | P1 | TUI | Marked items show a count, but not their total size | Live, Code |
| [M-35](#m-35) | P1 | TUI | The viewer does not behave like a pager | Code |
| [M-36](#m-36) | P1 | TUI | Prompts have no Tab completion and no history | Code |
| [M-37](#m-37) | P1 | TUI | The visual hierarchy is flat | Live, Code |
| [M-38](#m-38) | P1 | TUI | A compare that finishes while Help is open leaves a stuck "Waiting…" page, and Esc then reports a cancel that did not happen | Code* |
| [M-39](#m-39) | P1 | TUI | The terminal has one fixed look; the desktop has eight themes | Code |
| [M-40](#m-40) | P1 | TUI | Truecolor is detected only through COLORTERM, so Windows terminals, SSH and tmux usually get 16 colors | Code; Check (in Windows Terminal and conhost) |
| [M-41](#m-41) | P1 | TUI | F1 on the Interrupted page resets it | Code* |
| [M-42](#m-42) | P1 | TUI | The copy-cleanup outcome is clipped before its path, erased by the first arrow key, and swallowed under Help | Code* |
| [M-43](#m-43) | P1 | TUI | A background remote question wipes the shared text field and drops pending results | Code* (the field wipe); Check (the trigger) |
| [M-44](#m-44) | P1 | TUI | Destructive confirmations use different words and keys | Code* |
| [M-45](#m-45) | P1 | TUI | The 16-color palette, which most terminals get, breaks on common color schemes | Code; Check (on Solarized Dark and Nord) |
| [M-46](#m-46) | P2 | TUI | Below 60×18 the whole interface is replaced by a resize notice | Live, Code |
| [M-47](#m-47) | P2 | TUI | Vi and Emacs navigation keys do not work, and single letters are commands that collide with them | Live, Code |
| [M-48](#m-48) | P2 | TUI | There is no type-ahead jump in the panels | Live |
| [M-49](#m-49) | P2 | TUI | Help is a long prose atlas that cannot be searched and always opens at the top | Live, Code |
| [M-50](#m-50) | P2 | TUI | Ctrl+C copies on the panels but cancels elsewhere, and nothing reaches the real clipboard | Code |
| [M-51](#m-51) | P2 | TUI | Checksums never compute SHA-384, although SHA-384 values parse | Code |
| [M-52](#m-52) | P2 | TUI | Past 4 GiB the hex editor and viewer draw the cursor, marks and search hits one cell off | Code |
| [M-53](#m-53) | P2 | TUI | Archive pages drop problem text after 2–4 wrapped lines without an ellipsis | Code* |
| [M-54](#m-54) | P2 | TUI | Archive Add's REPLACE conflict choice behaves exactly like ASK | Code |
| [M-55](#m-55) | P2 | TUI | Long working-set names lose the "> " selection marker, so under NO_COLOR the selection is invisible | Code |
| [M-56](#m-56) | P2 | TUI | Esc in a detail sub-view cancels the whole review on some pages and means "back" on others | Code (Pack); Code* (the rest) |
| [M-57](#m-57) | P2 | TUI (Windows) | The clipboard hint says Ctrl+V, which Windows terminals turn into a text paste that the panels ignore | Code (a paste outside a prompt is dropped); Check (Ctrl+C then Ctrl+V in Windows Terminal, and whether conhost brackets a paste) |
| [M-58](#m-58) | P1 | TUI | Quit → Stay returns to the panels from most pages, without closing the page it left | Code* |
| [M-59](#m-59) | P2 | TUI | The cleanup confirmation, a destructive page, cannot scroll and inherits the previous page's scroll offset | Code*; Check (at 60×18 with long paths) |
| [M-60](#m-60) | P2 | TUI | The Quit dialog has a dead hint, incomplete reasons, clipped text and a silent F10 | Code* |
| [M-61](#m-61) | P2 | TUI | The Decision page shows line breaks in job messages as a literal `\u{A}` | Code* |
| [M-62](#m-62) | P2 | TUI | A single Ctrl+Q on the host-key trust or password prompt rejects it and opens Quit | Code |
| [M-63](#m-63) | P2 | TUI (Windows) | The Registry value edit approval never shows the old data | Code* |
| [M-64](#m-64) | P2 | TUI | Operation details clip the failure counts | Code* |
| [M-65](#m-65) | P2 | TUI | Screen readers and magnifiers cannot follow the focused row: the cursor is parked at (0,0) | Live, Code |
| [M-66](#m-66) | P2 | TUI | Unicode beyond basic names is unexamined: emoji sequences, right-to-left names, ambiguous-width glyphs, conhost fonts | Code; Check (in each terminal) |
| [M-67](#m-67) | P2 | TUI | Long names are cut at their end with "...", hiding the extension | Live, Code |
| [M-68](#m-68) | P2 | TUI | The Operations selection is an index, so C or P can act on a different job | Code; Check (the trim during viewing); High if confirmed |
| [M-69](#m-69) | P3 | TUI | Find results copy the whole result set twice every 150 ms while it grows | Check (search for * on a large tree) |
| [M-70](#m-70) | P3 | TUI | Checksums have no file cap, and every redraw rebuilds all rows under the hashing lock | Check (mark about 200,000 files and press H) |
| [M-71](#m-71) | P3 | TUI | Linux ACL: Esc on the rule form while the rule is being prepared leaves the ACL page stuck on "Reading…" | Code* |
| [M-72](#m-72) | P1 | TUI | On a changed host key, Shift+O and Shift+R are typed into the CHANGE field instead of acting | Code (capitals arrive as Shift+letter in the legacy key encoding, as in H-06) |
| [M-73](#m-73) | P3 | TUI | Remote-edit commit with an unchanged server file: an invisible field takes typing, and Enter is then refused | Code* |
| [M-74](#m-74) | P3 | TUI | Remote-edit failure messages point to the desktop's "File → Edit sessions", and the kept path is clipped | Code* |
| [M-75](#m-75) | P3 | TUI | With LANG unset, names are escaped as ASCII and there is no override | Code |

<a id="m-33"></a>
#### M-33 · P1 · TUI · At 80×24 the dual-panel view shows names only, while 60–79 columns show more

- **Problem.** Each panel gets a Size column at 52 columns of panel width and a time column at 66. In the dual view (80 terminal columns and 24 rows and up) that means 106 terminal columns for sizes and 134 for times. The single panel shown from 60 to 79 columns already has sizes, so resizing from 79 to 80 columns loses information. mc shows name, size and modification time at 80×24.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:289-296`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:692`
- **Evidence.** [tour-80x24-color/01-panels](evidence/ux-review-20261207/frames/tour-80x24-color/01-panels.txt), [tour-60x18-ascii/01-panels](evidence/ux-review-20261207/frames/tour-60x18-ascii/01-panels.txt), [tour-120x40-color/01-panels](evidence/ux-review-20261207/frames/tour-120x40-color/01-panels.txt)
- **Fix.** Add a compact size column (5 cells) and a compact time column (6 cells) from about 34 columns of panel width, giving way to the name only when the name would drop below 12 cells. The time column shows `22:52` for today, `Dec 07` within the last six months, and the year (`2025`) for older or future times, switching to the year after six months as ls does; month names are invariant three-letter English abbreviations, so the width never changes with the culture. Add a listing-mode key: brief, full, or long with mode and owner.
- **Done when.** At 80×24 both panels show sizes and times for the fixture. In the default listing mode, a sweep over every width from 60 to 200 columns checks that the set of shown columns never shrinks as the width grows. The listing-mode key cycles through the modes.
- **Verified.** Live, Code

<a id="m-34"></a>
#### M-34 · P1 · TUI · Marked items show a count, but not their total size

- **Problem.** The marks row reads "Left 60 marked". mc shows "60 files, 23 KiB" and Total Commander shows "23 k / 1.2 M in 60 / 300 files". There is also no folder-size calculation in the panels (mc Ctrl+Space).
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:309-315`
- **Evidence.** [tui-04-panels-marked-80x24.png](evidence/ux-review-20261207/tui-04-panels-marked-80x24.png), [tour-80x24-color/43-many-marked](evidence/ux-review-20261207/frames/tour-80x24-color/43-many-marked.txt)
- **Fix.** Show the total bytes of the marked files, plus "+N folders" whose size is unknown until computed. Add a key that computes the focused or marked folders' sizes in the background, cancellable and cached per listing revision.
- **Done when.** A PTY test marks 60 files and the row shows their exact total. Computing a folder size shows it in the Size column and adds it to the marks total.
- **Verified.** Live, Code

<a id="m-35"></a>
#### M-35 · P1 · TUI · The viewer does not behave like a pager

- **Problem.** 
  - `q` does nothing; only Esc closes the viewer.
  - Space and `b` do not page.
  - There is no wrap mode; `less -S` behavior is the only one.
  - There is no follow mode (`F`, as in `tail -f`).
  - `n` finds the next match as in less, but Shift+N (less: previous) is ignored and `p` is "previous".
  - `g` opens a go-to prompt instead of going to the top.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:1397-1421`
- **Fix.** Add less-compatible keys: `q`, Space, `b`, `j`/`k` and `e`/`y` (a line down and up), `d`/`u`, `g` (top) and `G` (end), `n`/`N`, `?pattern` for backward search, `F` to follow, and toggles for wrap (`-S`) and line numbers (`-N`). Move today's go-to prompt from `g` to `:`; in vi mode `:` opens the command palette, which also takes a line number (`:120`), as vim does. Keep every other current key. Letters are case-sensitive here (M-47).
- **Done when.** PTY tests press each less key in the viewer and check the resulting position; `:` opens the go-to prompt. Follow mode shows lines appended to the file within one second.
- **Verified.** Code

<a id="m-36"></a>
#### M-36 · P1 · TUI · Prompts have no Tab completion and no history

- **Problem.** Location (Ctrl+L), the copy and move destination, Find, the filter and the mark masks complete nothing and remember nothing. Shells and ranger complete paths with Tab and recall entries with Up; mc completes with Alt+Tab and recalls with Alt+P and Alt+N.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:1067`, `src/FileCat.Terminal/TerminalTextField.cs:68-96`
- **Fix.** 
  - **Path prompts** (Location, and the copy and move destination): Tab and Shift+Tab complete local paths and open provider locations, with a candidate list.
  - **Single-line prompts** (also the filter and the mark masks): Up and Down recall history.
  - **Multi-field forms** (Find, Compare): Tab and Up/Down keep moving between fields (L-65); Ctrl+P and Ctrl+N recall history.
  - History is kept per prompt, persisted in the terminal settings folder, without secrets.
- **Done when.** PTY tests: in Location, `/tm` + Tab completes to `/tmp/`; with several matches, Tab cycles them and shows the list; Up recalls the last location after a restart. In the Find form, Tab and Down still move to the next field, and Ctrl+P recalls the previous Names mask after a restart.
- **Verified.** Code

<a id="m-37"></a>
#### M-37 · P1 · TUI · The visual hierarchy is flat

- **Problem.** 
  - In truecolor, Default `#C8CCCC`, Target `#ADB4B7` and Muted `#969C9E` are hard to tell apart.
  - Titles, the disk-usage scope row and the issues header use the focus style (`emphasis: true`), so one screen shows two or three "selected" bars.
  - Title highlights end with the text, while the panel header bar is full width.
  - Footers draw keys and labels in one color.
  - Bars are ASCII `[####------]` even in UTF-8 terminals.
  - Folders are blue in the panels but gray in disk usage.
  - There are no file-type colors.
- **Where.** `src/FileCat.Terminal/Program.cs:429-444`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:436-456`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:682-683`
- **Evidence.** [tui-01-disk-usage-80x24-truecolor.png](evidence/ux-review-20261207/tui-01-disk-usage-80x24-truecolor.png), [tui-04-panels-marked-80x24.png](evidence/ux-review-20261207/tui-04-panels-marked-80x24.png), [tui-05-copy-review.png](evidence/ux-review-20261207/tui-05-copy-review.png)
- **Fix.** Implement the role model of §3:
  - The cursor bar is the one strong fill on a list page; titles are text-only labels with a rule, and prompts have roles of their own.
  - Footer keys are chips.
  - Names get type colors (and `LS_COLORS` in the ANSI theme), and names, paths and typed text are never underlined.
  - Bars use Unicode blocks in UTF-8, on a visible track.
  - Secondary text, and path and location, pass their gates against body text (§3.3).
  - Folders get one color everywhere.
- **Done when.** Attribute snapshots (§3.11) check every list page, a prompt over the panels, and every theme, `ANSI` and monochrome included:
  - painted themes: at most one cursor bar, and exactly one when the list has rows; no other full-width row whose background reaches 3:1 against the page; secondary text, and path and location, pass the §3.3 gates against body text or fall back as §3.3 says (path and location to plain body text);
  - `ANSI` and monochrome: at most one reverse row per list page (the cursor bar), and exactly one when the list has rows; reverse elsewhere only in chips, selections and search hits; bars on the cursor row drawn as `#` on `-`;
  - every theme: titles drawn as text-only labels with a full-width rule; no name, path or typed text underlined, so `a_b` and `a b` render differently; footers with separate key and label attributes.
- **Verified.** Live, Code

<a id="m-38"></a>
#### M-38 · P1 · TUI · A compare that finishes while Help is open leaves a stuck "Waiting…" page, and Esc then reports a cancel that did not happen

- **Problem.** The marks were already changed when Esc reports "Compare canceled.". A subfolder compare that fails meanwhile loses its error. This belongs to the H-07 family.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Compare.cs:140-167`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:99-101`
- **Fix.** This is fixed by the H-07 mechanism. In addition, Esc reports what actually happened.
- **Done when.** The H-07 matrix includes Compare: after F1, completion and Esc, the panels show "Compare finished: N differences marked".
- **Verified.** Code*

<a id="m-39"></a>
#### M-39 · P1 · TUI · The terminal has one fixed look; the desktop has eight themes

- **Problem.** Truecolor uses fixed colors *remapped* from the desktop's Terminal theme: the terminal's Warning is the desktop's Error, its Mark is the desktop's Warning, its Target is FocusBorder and its Muted is TextDim. Otherwise the terminal uses a fixed 16-color set, or a light 16-color set when `COLORFGBG` or OSC 11 reports a light background. There is no theme choice, no preview, no file-type colors and no shared tokens. The desktop's `ThemePalette` defines more than 40 semantic tokens across Classic, Classic Dark, High Contrast, Cyberpunk, Psychedelic, Steampunk, DOS Commander and Terminal, plus System.
- **Where.** `src/FileCat.Terminal/Program.cs:128-133`, `src/FileCat.Terminal/Program.cs:429-461`, `src/FileCat.App/Services/ThemeManager.cs:26-36`, `src/FileCat.App/Services/ThemeManager.cs:70-213`
- **Fix.** Implement the design of §3.
- **Done when.** The acceptance list in §3.12 passes.
- **Verified.** Code

<a id="m-40"></a>
#### M-40 · P1 · TUI · Truecolor is detected only through COLORTERM, so Windows terminals, SSH and tmux usually get 16 colors

- **Problem.** Only `COLORTERM=truecolor` or `24bit` enables 24-bit color. Windows Terminal and conhost in VT mode draw 24-bit color, but often do not set `COLORTERM` (`WindowsConsole.SupportsVirtualTerminal` only probes and restores the console mode). ssh does not forward `COLORTERM` by default, and tmux does not set it, so capable terminals fall back to 16 colors.
- **Where.** `src/FileCat.Terminal/Program.cs:132`, `src/FileCat.Terminal/WindowsConsole.cs:11-31`
- **Fix.** Use the detection ladder of §3.5, in its order: an explicit `--colors` or `FILECAT_COLORS`, `NO_COLOR`, `FORCE_COLOR` or `CLICOLOR_FORCE` (information only), `COLORTERM` and `WT_SESSION` (each skipped inside tmux and GNU screen), the SSH rule, a Windows console that accepts VT processing on Windows 10 1703 (build 15063) or later, terminfo `RGB` or `Tc` or a `-direct` `TERM`, a `-256color` `TERM`, and an XTGETTCAP answer that reports `RGB`, which upgrades 16 or 256 colors to truecolor when it arrives, unless an explicit choice or `NO_COLOR` decided.

  Apply the result through `IDriver.Force16Colors` after `Init` returns. It is true whenever the frame uses the terminal's palette: `ANSI` at every depth, and every theme at 16 colors and at 256 colors until FileCat writes 256 colors itself. It is false only for a painted theme at truecolor (§3.13).
- **Done when.** Detection unit tests cover each signal. In Windows Terminal, conhost without `WT_SESSION`, ssh to Linux with tmux, and GNU screen 4.x started from a truecolor terminal, the depth reported in Key capture matches the terminal, and the SGR codes FileCat writes match the theme and depth:
  - a painted theme at truecolor writes 24-bit colors;
  - `ANSI` writes only 16-color codes (30–37, 39, 40–47, 49, 90–97, 100–107) at every depth, truecolor included;
  - every theme writes 16-color codes at 16 colors, and at 256 colors until FileCat writes 256 colors;
  - inside GNU screen 4.x, which has no 24-bit SGR, FileCat writes no 24-bit colors.
- **Verified.** Code; Check (in Windows Terminal and conhost)

<a id="m-41"></a>
#### M-41 · P1 · TUI · F1 on the Interrupted page resets it

- **Problem.** The job index, artifact index, scroll offset and the last cleanup outcome are lost, and the current-object read is cancelled. This belongs to the H-07 family.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:2301-2317`, `src/FileCat.Terminal/LocalTerminalSession.cs:2563`
- **Fix.** Closing Help restores the page state instead of reopening the page.
- **Done when.** A test opens job 4/5, artifact 3, presses F1 then Esc: the same job, artifact, scroll offset and message are shown.
- **Verified.** Code*

<a id="m-42"></a>
#### M-42 · P1 · TUI · The copy-cleanup outcome is clipped before its path, erased by the first arrow key, and swallowed under Help

- **Problem.** The line "… Retained: ‹path›" is drawn on one row at 80 and 60 columns, so the path is cut off. The first arrow key erases it. If Help was open during D, the completion still switches pages (H-07).
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:2364-2373`, `src/FileCat.Terminal/LocalTerminalSession.cs:2476-2481`, `src/FileCat.Terminal/LocalTerminalSession.PermissionRecovery.cs:24`
- **Fix.** Show the outcome in a wrapping message area that lasts until the next action (navigation keys do not dismiss it), with the retained path as `PathEvidence` and F3 to view it in full.
- **Done when.** A PTY test at 60×18 shows the full retained path after cleanup, and the path is still shown after pressing Down.
- **Verified.** Code*

<a id="m-43"></a>
#### M-43 · P1 · TUI · A background remote question wipes the shared text field and drops pending results

- **Problem.** An OTP or keyboard-interactive prompt from a queued SFTP job clears the shared text field. Back on the copy review, the field is empty while the plan still shows the old destination, and Enter submits that destination. Results that arrived meanwhile are dropped (H-07).
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Remote.cs:65`, `src/FileCat.Terminal/LocalTerminalSession.Remote.cs:76-78`
- **Fix.** Give the remote prompt its own field, and restore the page state when the prompt closes. This is part of the H-07 mechanism.
- **Done when.** A test raises a server question from a job while the copy review shows: the question waits (H-18); F12 opens Operations over the review, Enter on the question's row opens it, and after the answer, Esc returns to the copy review with its destination field and plan unchanged. A question that the server transfer review raises itself shows at once, and after the answer, that review's fields and plan are unchanged.
- **Verified.** Code* (the field wipe); Check (the trigger)

<a id="m-44"></a>
#### M-44 · P1 · TUI · Destructive confirmations use different words and keys

- **Problem.** All of these are case-sensitive:
  - lowercase `delete` + Enter: Shift+F8 and Sync;
  - `DELETE` + Enter: server, MTP and archive member deletes;
  - `DELETE` then Y, with Enter ignored: Registry deletes;
  - a single D: copy cleanup;
  - `MOVE`, `REPLACE`, `REBASE` or `DISCARD`: archive actions;
  - `OVERWRITE` or `CREATE`: a remote edit's commit over a changed or missing server file;
  - a bare F or B: hex recovery;
  - no typed word at all: the irreversible Windows Replace in the Sync review, in the server transfer review's downloads, and on the Decision page with apply-to-all (H-10).

  So the confirmation learned on one review does not carry over to the next, and some irreversible actions need no word at all.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:15`, `src/FileCat.Terminal/LocalTerminalSession.Sync.cs:127`, `src/FileCat.Terminal/LocalTerminalSession.RemoteMutation.cs:68`, `src/FileCat.Terminal/LocalTerminalSession.MtpDelete.cs:121`, `src/FileCat.Terminal/LocalTerminalSession.RegistryDeleteValue.cs:105`, `src/FileCat.Terminal/LocalTerminalSession.RegistryDeleteKey.cs:102`, `src/FileCat.Terminal/LocalTerminalSession.cs:2178-2190`, `src/FileCat.Terminal/LocalTerminalSession.cs:2455`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveDelete.cs:223`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:297-300`, `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:148-149`
- **Fix.** Use one rule everywhere: an action that deletes, overwrites or replaces data without a recoverable copy needs the verb shown, typed and compared ordinally and case-insensitively, then Enter. Show the rule in the same words on every review in scope.

  Scope, with the word each review asks for:
  - permanent deletes, local, server, MTP, archive member and Registry, and the archive recovery review's removal of the retained previous version (today B, then D): `delete`;
  - Windows Replace wherever a plan can replace a local file through the reviewed replace, that is, with Replace or Replace-if-newer chosen and `CanReplaceReviewed` true for the destination: the Sync review, the server transfer review when it downloads into a local folder, and the Decision page while apply-to-all is on: `replace`. The local copy review has no Replace rule; its replacements are answered on the Decision page;
  - archive rewrites: `move`, `replace`, `rebase` or `discard`, as the action is named;
  - copy cleanup: `delete`;
  - finishing or rolling back a hex-save journal: `finish` or `rollback`;
  - a remote edit's commit over a changed or missing server file: `overwrite` or `create`; discarding a retained edit: `discard` (H-09).

  A plan that does two of these, such as a Sync plan that deletes permanently and replaces files on Windows, asks for each word in turn (`delete`, then `replace`).

  One exception: a single conflict answered on the Decision page, which names both files, stays one key (R). With apply-to-all (A) on, R asks for the typed `replace`.
- **Done when.** A test matrix drives every review in scope with the lowercase verb + Enter, and with the uppercase verb + Enter: both work everywhere, and nothing in scope proceeds on a bare letter. The matrix includes a server transfer review that downloads into a local Windows folder with the Replace rule, and an archive recovery review that removes a retained previous version. On the Decision page, R replaces one named conflict, and with apply-to-all on it asks for `replace`.
- **Verified.** Code*

<a id="m-45"></a>
#### M-45 · P1 · TUI · The 16-color palette, which most terminals get, breaks on common color schemes

- **Problem.** Without truecolor, Muted is `DarkGray` (index 8) and Accent is `BrightBlue` (index 12). In Solarized Dark, index 8 *is* the background and index 12 is the body-text gray. So the panel location row, the column headers and the panel divider (all Muted) become invisible, and folders (Accent) look like files. Nord's bright black (`#4C566A`) is 1.69:1 against its background; ports that use the newer `#616E88` reach 2.43:1, which still fails 3:1. The light palette draws marks in Red, the color that reads as an error, and warnings in the same Red, so a marked file looks like a failed one.
- **Where.** `src/FileCat.Terminal/Program.cs:316-321`, `src/FileCat.Terminal/Program.cs:429-433`, `src/FileCat.Terminal/Program.cs:450-451`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:685`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:711`
- **Fix.** Replace it with the `ANSI` theme of §3.6. Its dark or light table follows the terminal's background: the OSC 11 reply, then `COLORFGBG`, else dark. Today the order is reversed: `COLORFGBG` wins when set, and OSC 11 is asked only without it. Painted themes at 16 colors use the same tables, chosen the same way.
- **Done when.** With `LS_COLORS` unset, attribute snapshots of the panels, disk usage and a review are checked against every reference palette of the matching class (§3.5). Every colored text role reaches 3:1 against the reference background and is at least 0.105 ΔE from the palette's default foreground, apart from the Windows Terminal folder rule of §3.6, which applies only there and only without an OSC 4 answer; otherwise it falls back to the default foreground plus an attribute. No colored role adds bold. Marks stay distinct from warnings and errors. A light theme on a dark reference palette, and a dark theme on a light one, use the table of the terminal's background. A separate snapshot with the GNU dircolors defaults checks §3.8.
- **Verified.** Code; Check (on Solarized Dark and Nord)

<a id="m-46"></a>
#### M-46 · P2 · TUI · Below 60×18 the whole interface is replaced by a resize notice

- **Problem.** This excludes tmux and screen splits (half of 80×24 is 40×24) and phone SSH clients, where mc, ncdu and htop degrade instead. The single-panel layout already used from 60 to 79 columns is the natural base.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:80-91`
- **Evidence.** [du-80x24-color/25-du-resized-50x15](evidence/ux-review-20261207/frames/du-80x24-color/25-du-resized-50x15.txt), [du-80x24-color/26-du-too-small-key](evidence/ux-review-20261207/frames/du-80x24-color/26-du-too-small-key.txt)
- **Fix.** Below 60×18, down to about 40×12, show a single panel for browsing and read-only viewing: names, the focused line and the key bar, plus F3 to view a file. Reviews and approvals stay blocked, with the existing notice.
- **Done when.** PTY tests at 40×12, 50×15 and 59×17 browse, open folders and view files. Every review page still shows the resize notice.
- **Verified.** Live, Code

<a id="m-47"></a>
#### M-47 · P2 · TUI · Vi and Emacs navigation keys do not work, and single letters are commands that collide with them

- **Problem.** On the panels, `j`, `k`, `l`, `q` and `?` do nothing, and `h` opens Checksums ("Mark or focus ordinary files to hash."). Other letters are commands too: `i` compares files, `m` bulk-renames, `x` opens the hex editor, `r` scans the focused image for deleted files, `y` lists hex recovery, `d` analyzes disk usage, `z` suspends. Only the hex editor and file diff accept J and K. `terminal-keys.json` remaps registry commands, but cursor movement is not a registry command, so this needs new code.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:595-857`
- **Evidence.** [tour-80x24-color/03-unix-key-j](evidence/ux-review-20261207/frames/tour-80x24-color/03-unix-key-j.txt), [tour-80x24-color/06-unix-key-h](evidence/ux-review-20261207/frames/tour-80x24-color/06-unix-key-h.txt)
- **Fix.** Add an optional vi-keys mode (`"navigation": "vi"` in the key file): hjkl, `gg`/`G`, Ctrl+D/U, `/`, `n`/`N` and `q`. In that mode, commands move to a `:` command palette or a leader key. `/` becomes the vi search: the incremental name search of M-48, repeated with `n` and `N`; the panel filter, `/` outside vi mode, stays in the Actions menu and the `:` palette. The shared registry's panel defaults Ctrl+D (Bookmarks) and Ctrl+U (Swap panels) are not implemented in the terminal, so vi mode takes those keys; when I-07 adds bookmarks, they get the Actions menu, `'` and `:` routes. Add the movement actions to the remappable set.

  Letter case follows one rule: keys match the character produced. Search and motion letters are case-sensitive in the viewer, Help and vi mode (`n` next, `N` previous; `g` top, `G` end). Command letters accept both cases: on the panels, on single-letter command pages, and in Help for `K` and `T` (L-31). Under vi mode, Help's `K` takes a capital only, because `k` moves up there.

  `?` searches backwards in the viewer and in Help, in every mode. On panels and list pages, `?` opens Help (H-14).
- **Done when.** With vi mode on, PTY tests navigate the panels, the viewer, disk usage and the lists with hjkl, `gg`/`G` and Ctrl+D/U; `q` closes viewers and dialogs, and `:120` in the viewer goes to line 120. `?` searches backwards in the viewer and in Help, and opens Help on the panels. With vi mode off, the panels gain only `?`; the viewer's keys come from M-35.
- **Verified.** Live, Code

<a id="m-48"></a>
#### M-48 · P2 · TUI · There is no type-ahead jump in the panels

- **Problem.** S opens a "Find name >" prompt that needs Enter, then N or P. mc (Ctrl+S or Alt+S), FAR (Alt+letters) and ranger (`f`) jump as you type.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:603-604`, `src/FileCat.Terminal/LocalTerminalSession.cs:1052`, `src/FileCat.Terminal/LocalTerminalSession.cs:1223`
- **Evidence.** [tour-80x24-color/22-find-name-s](evidence/ux-review-20261207/frames/tour-80x24-color/22-find-name-s.txt)
- **Fix.** Jump incrementally as the user types in the S prompt (or after a quick-search key): the cursor bar moves to the first match, and the prompt shows the typed prefix. Enter keeps the position, Esc restores it.
- **Done when.** A PTY test types `not` and the focus is on `notes.md` before Enter; Esc returns to the original row.
- **Verified.** Live

<a id="m-49"></a>
#### M-49 · P2 · TUI · Help is a long prose atlas that cannot be searched and always opens at the top

- **Problem.** The atlas is 264 lines at 80 columns and 335 at 60, with a position indicator but no search. It always opens at PANELS (`_helpOffset = 0`), even when F1 is pressed in disk usage or a review.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:330`, `src/FileCat.Terminal/LocalTerminalSession.cs:2537-2558`
- **Evidence.** [tour-80x24-color/39-f1-help-top](evidence/ux-review-20261207/frames/tour-80x24-color/39-f1-help-top.txt), [tour-60x18-ascii/39-f1-help-top](evidence/ux-review-20261207/frames/tour-60x18-ascii/39-f1-help-top.txt)
- **Fix.** Open Help at the current screen's section. Add `/` search with `n` and `N` (case-sensitive, as in the viewer). Start each section with a compact two-column key table, with the prose after it.
- **Done when.** PTY tests: F1 from disk usage opens at DISK USAGE; `/stop` finds "C stops the scan"; every section starts with its key table.
- **Verified.** Live, Code

<a id="m-50"></a>
#### M-50 · P2 · TUI · Ctrl+C copies on the panels but cancels elsewhere, and nothing reaches the real clipboard

- **Problem.** On the panels, Ctrl+C puts items into FileCat's internal buffer. In disk usage, viewer search, find and go-to, it stops or cancels. No key can put a path, name or hash on the system clipboard, which shells, ranger (`yp`) and nnn users rely on.
- **Where.** `src/FileCat.Core/Commands/CommandRegistry.cs:497`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:176`, `src/FileCat.Terminal/LocalTerminalSession.cs:1387`
- **Fix.** Add "Copy path", "Copy name" and "Copy hash":
  - **Routes:** in a local session, write to the OS clipboard directly (the Win32 clipboard; `pbcopy` on macOS; `wl-copy` or `xclip` on Linux). Over SSH, use OSC 52, which VTE terminals and conhost do not implement. When no route exists, the action says so instead of doing nothing.
  - Write-only: FileCat never reads the clipboard, because reading it can leak data.
  - Opt-in for OSC 52.
  - Text that contains a newline, a C0 or C1 control, or a bidi control is not copied raw: FileCat copies the escaped form and says so.
  - For tmux, document `set-clipboard on` only. `allow-passthrough` would let any program in any pane bypass tmux's escape filtering.
  - Record this exception to the plan's "no external clipboard side effects for provider content" in the terminal plan.

  Document Ctrl+C's two meanings in the footer where it cancels.
- **Done when.** In a local session on Windows, macOS and Linux (Wayland and X11), "Copy path" puts the exact path on the OS clipboard. With OSC 52 enabled over SSH, a PTY test sees the exact OSC 52 sequence for an ordinary path. A name containing `\n` or ESC is never copied raw. With no route, the action reports it, and with OSC 52 disabled nothing is written to the terminal. Help documents the tmux setting.
- **Verified.** Code

<a id="m-51"></a>
#### M-51 · P2 · TUI · Checksums never compute SHA-384, although SHA-384 values parse

- **Problem.** A pasted SHA-384 value always says "Tab computes every kind", and Tab does not include SHA-384.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Checksums.cs:41-42`, `src/FileCat.Core/Operations/ChecksumManifest.cs:77`
- **Fix.** Add SHA-384 to the "all kinds" set, or compute the kind a pasted value implies.
- **Done when.** A test pastes a SHA-384 value, and the matching row says MATCH.
- **Verified.** Code

<a id="m-52"></a>
#### M-52 · P2 · TUI · Past 4 GiB the hex editor and viewer draw the cursor, marks and search hits one cell off

- **Problem.** The `{offset:X8}` column grows to 9 digits past 0xFFFFFFFF, while the highlight columns are fixed. File diff already handles wide offsets.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:395`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:402-406`, `src/FileCat.Terminal/TerminalContentViewer.cs:103-105`
- **Fix.** Compute the offset width once per file (8 to 12 digits), and derive every highlight column from it.
- **Done when.** A test on a sparse 6 GiB file at its end shows the cursor, a staged byte and a search hit in the right cells.
- **Verified.** Code

<a id="m-53"></a>
#### M-53 · P2 · TUI · Archive pages drop problem text after 2–4 wrapped lines without an ellipsis

- **Problem.** F3, which shows the full text, is unavailable in the Failed stage. At 60×18, "Direct edit was refused: ‹reason› Extract with F5 to edit a separate copy." loses its advice.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.ArchiveEdit.cs:809`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveDelete.cs:362`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:460`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveFolder.cs:325`
- **Fix.** Use a shared message area that wraps, marks the cut with `…`, and opens the full text with F3 in every stage.
- **Done when.** A PTY test at 60×18 with a long reason shows `…`, and F3 shows the advice.
- **Verified.** Code*

<a id="m-54"></a>
#### M-54 · P2 · TUI · Archive Add's REPLACE conflict choice behaves exactly like ASK

- **Problem.** The job asks about conflicts for every policy except Skip, so a three-way toggle has two identical states.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:282-287`, `src/FileCat.Core/Archives/ArchiveNativeJobBackend.cs:311`
- **Fix.** Make REPLACE replace without asking (it is already behind a typed confirmation), or remove it.
- **Done when.** A job with REPLACE and colliding names finishes without a decision prompt and replaces the members.
- **Verified.** Code

<a id="m-55"></a>
#### M-55 · P2 · TUI · Long working-set names lose the "> " selection marker, so under NO_COLOR the selection is invisible

- **Problem.** The row is cut from the left (TailCell), which removes the marker. With `NO_COLOR` the Mark tone is plain, so Enter can add references to the wrong set.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.WorkingSets.cs:404-406`
- **Fix.** Draw the marker separately, and cut only the name.
- **Done when.** A PTY test with a 70-character set name at 80×24 under NO_COLOR shows the marker.
- **Verified.** Code

<a id="m-56"></a>
#### M-56 · P2 · TUI · Esc in a detail sub-view cancels the whole review on some pages and means "back" on others

- **Problem.** 
  - Pack, Extract and Archive Add: Esc in F3 cancels the review; in Archive Add, the unlocked and reviewed addition is lost.
  - The server transfer review and the MTP upload, rename and delete reviews do the same; in MTP delete, the typed DELETE is lost too.
  - Esc on the Linux ACL and mode reviews returns to Properties, while the Windows grant review returns to the ACL page.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Pack.cs:186`, `src/FileCat.Terminal/LocalTerminalSession.Extract.cs:154`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:232`, `src/FileCat.Terminal/LocalTerminalSession.RemoteTransfer.cs:241`, `src/FileCat.Terminal/LocalTerminalSession.MtpUpload.cs:216`, `src/FileCat.Terminal/LocalTerminalSession.MtpRename.cs:118`, `src/FileCat.Terminal/LocalTerminalSession.MtpDelete.cs:99`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:203`, `src/FileCat.Terminal/LocalTerminalSession.PermissionMode.cs:134`, `src/FileCat.Terminal/LocalTerminalSession.WindowsGrant.cs:143`
- **Fix.** Esc always goes back one level: from details to the review, and from the review to the page it came from.
- **Done when.** A PTY matrix opens F3 in each listed review and presses Esc: the review is still there, with its typed text.
- **Verified.** Code (Pack); Code* (the rest)

<a id="m-57"></a>
#### M-57 · P2 · TUI (Windows) · The clipboard hint says Ctrl+V, which Windows terminals turn into a text paste that the panels ignore

- **Problem.** Windows Terminal delivers Ctrl+V as a bracketed paste, and pasted text on the panels is silently dropped. The Actions-menu route works, but is never mentioned. Whether conhost brackets pastes is unverified; if it does not, pasted text arrives on the panels as keystrokes.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Clipboard.cs:87-88`, `src/FileCat.Terminal/LocalTerminalSession.cs:488`
- **Fix.** Keep paste inert, as the terminal plan requires ("Isolate paste from commands"). Add a free plain key, `B` ("paste from FileCat's buffer"), which collides with no current panel letter and no vi-mode key, and name it in the hint.
- **Done when.** A bracketed paste on the panels never opens a review. In Windows Terminal, the key named in the hint opens the copy review after Ctrl+C on a file.
- **Verified.** Code (a paste outside a prompt is dropped); Check (Ctrl+C then Ctrl+V in Windows Terminal, and whether conhost brackets a paste)

<a id="m-58"></a>
#### M-58 · P1 · TUI · Quit → Stay returns to the panels from most pages, without closing the page it left

- **Problem.** Leftovers after Stay:
  - A held cleanup admission (an account-mutation lease plus an exclusive journal claim) blocks other FileCat sessions ("Another FileCat session is changing files…").
  - A copy draft is never disposed.
  - Permission bindings and MTP, Registry and remote captures keep running.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:1876`, `src/FileCat.Terminal/LocalTerminalSession.cs:2485-2511`, `src/FileCat.Terminal/LocalTerminalSession.cs:2517`
- **Fix.** Stay returns to the page Quit was opened from. When Quit really leaves a page, that page's close logic runs.
- **Done when.** A test opens Quit from the cleanup confirmation and presses Esc: the confirmation is back, and the admission is released only when that page closes.
- **Verified.** Code*

<a id="m-59"></a>
#### M-59 · P2 · TUI · The cleanup confirmation, a destructive page, cannot scroll and inherits the previous page's scroll offset

- **Problem.** At 60×18, long Windows paths push "Press D…" out of view. Paths use Evidence, not `PathEvidence`, so a trailing space in a name is invisible.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1613-1637`, `src/FileCat.Terminal/LocalTerminalSession.cs:2445-2456`
- **Fix.** Reset the offset when the page opens, support PgUp and PgDn, keep the action line pinned to the bottom, and use `PathEvidence`.
- **Done when.** A PTY test at 60×18 with 120-character paths shows the action line, scrolls through the details, and shows trailing spaces as escapes.
- **Verified.** Code*; Check (at 60×18 with long paths)

<a id="m-60"></a>
#### M-60 · P2 · TUI · The Quit dialog has a dead hint, incomplete reasons, clipped text and a silent F10

- **Problem.** 
  1. "(F12 opens it)" does nothing, because QuitKey ignores F12.
  2. The dialog names only some of the work that keeps it open: archive tasks, a disk-usage export or a pending remote question can leave it with an empty reason.
  3. Row 2 is cut mid-sentence at 60 columns.
  4. During a cleanup check, F10 and Ctrl+Q do nothing and say nothing.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:234-247`, `src/FileCat.Terminal/LocalTerminalSession.cs:235-239`, `src/FileCat.Terminal/LocalTerminalSession.cs:2513-2533`
- **Fix.** F12 opens Operations from Quit. List every active-work source, using the same list as `HasActiveWork`. Wrap the text. Answer F10 during a cleanup with a message.
- **Done when.** Tests cover each `HasActiveWork` source: Quit names it. F12 opens Operations, and the text fits at 60×18.
- **Verified.** Code*

<a id="m-61"></a>
#### M-61 · P2 · TUI · The Decision page shows line breaks in job messages as a literal `\u{A}`

- **Problem.** Archive-change reviews and the EFS questions render as one run-on paragraph full of `\u{A}\u{A}`.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1263`, `src/FileCat.Terminal/TerminalText.cs:416`, `src/FileCat.Core/Archives/ArchiveNativeJobBackend.cs:326`, `src/FileCat.Core/Jobs/Executors.cs:1994-1996`
- **Fix.** Split the message on line breaks and escape each line separately.
- **Done when.** A test with a multi-line decision message renders separate lines and no `\u{A}`.
- **Verified.** Code*

<a id="m-62"></a>
#### M-62 · P2 · TUI · A single Ctrl+Q on the host-key trust or password prompt rejects it and opens Quit

- **Problem.** Everywhere else Ctrl+Q needs two presses, because it is also XON. Here one press, for example to resume output after an accidental Ctrl+S, rejects the host key or secret, and exits FileCat when nothing else is running.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:269-273`, `src/FileCat.Terminal/LocalTerminalSession.cs:285-299`
- **Fix.** Use the same two-press rule on the prompt.
- **Done when.** A test presses Ctrl+Q once on the trust prompt: the prompt stays, showing the "press again" hint.
- **Verified.** Code

<a id="m-63"></a>
#### M-63 · P2 · TUI (Windows) · The Registry value edit approval never shows the old data

- **Problem.** The approval shows only the new data and two SHA-256 values, so old and new cannot be compared before Y.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.RegistryEditValue.cs:91`, `src/FileCat.Terminal/LocalTerminalSession.RegistryEditValue.cs:221-234`
- **Fix.** Show old and new data side by side (or as a diff for long strings) in the approval.
- **Done when.** A test edits a string value: the approval shows both the old and the new data.
- **Verified.** Code*

<a id="m-64"></a>
#### M-64 · P2 · TUI · Operation details clip the failure counts

- **Problem.** At 80 columns, "Roots … Items 123,456 done, 3 skipped, 12 failed" ends in "3 skipped, 1...". At 60 columns the skipped and failed counts are lost, and row 4 loses the verify totals.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1110-1113`
- **Fix.** Put failures and skips first, and wrap the counts onto two rows when they do not fit.
- **Done when.** PTY tests at 60×18 and 80×24 with large counts show the failed and skipped numbers.
- **Verified.** Code*

<a id="m-65"></a>
#### M-65 · P2 · TUI · Screen readers and magnifiers cannot follow the focused row: the cursor is parked at (0,0)

- **Problem.** Unless a text field is active, the terminal cursor is hidden at (0,0) on every page (frames show `cursor=(0, 0) hidden=True`). The NVDA review cursor in Windows Terminal, Orca, BRLTTY, Speakup and screen magnifiers track the cursor.
- **Where.** `src/FileCat.Terminal/Program.cs:529-531`
- **Evidence.** [tour-80x24-color/43-many-marked](evidence/ux-review-20261207/frames/tour-80x24-color/43-many-marked.txt)
- **Fix.** Place the cursor, hidden or not, at the start of the focused row or field on every page, and offer a "visible cursor" option.
- **Done when.** Frame tests assert the cursor position on each list page. An NVDA check in Windows Terminal and an Orca check read the focused row when it moves.
- **Verified.** Live, Code

<a id="m-66"></a>
#### M-66 · P2 · TUI · Unicode beyond basic names is unexamined: emoji sequences, right-to-left names, ambiguous-width glyphs, conhost fonts

- **Problem.** 
  - Emoji ZWJ and VS16 sequences ("👩‍💻", "❤️") render as escapes, because FileCat escapes every scalar it cannot measure, so such names become escape soup. The terminal plan asks for a conservative escaped display only where cell geometry disagrees with the terminal.
  - Right-to-left names can be reordered by terminals with bidi support (VTE, Konsole).
  - FileCat's own `│ ─ ↑ → …` glyphs, and any new `▏▎▍▌▋▊▉` bars, misalign where ambiguous-width characters are set to wide.
  - conhost has no font fallback, and Consolas or Lucida Console may lack the 1/8 block glyphs.
  - The fixture had only precomposed Latin, two CJK characters and one simple emoji.
- **Where.** `src/FileCat.Terminal/TerminalText.cs:416`, `docs/design/FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md:61`
- **Fix.** 
  - Decide and document the policy: keep conservative escaping in lists, show a readable form in the details view, and render grapheme clusters where the terminal supports mode 2027. DECRPM answers 1 or 3 when the mode is on already, 2 when it is off but supported, in which case FileCat sets it (`CSI ? 2027 h`) at every start and resume (§3.9) and resets it on exit, suspend and every handoff, and 0 or 4 when it is not available.
  - Isolate right-to-left names by reordering them in FileCat, never by emitting raw isolate characters (they stay escaped, H-13). FileCat sends `CSI 8 l` (BDSM, explicit bidi) at every start and resume (§3.9), which terminals without implicit bidi ignore, so that VTE does not reorder the text a second time, and sends `CSI 8 h`, VTE's default, on exit, suspend and every handoff. It does not query the mode, because `LegacyKeyPattern` would read the partial reply `CSI 8 ; 2 $` as Shift+End (§3.9); a user who switched VTE to explicit mode before starting FileCat therefore gets implicit mode back, a known limit. Inside tmux, which does not pass that mode to the outer terminal, and in Konsole and mintty (Git Bash), which may reorder regardless (Check), right-to-left names are shown escaped.
  - **Ambiguous width.** Terminal.Gui takes character widths from the Wcwidth package and has no ambiguous-width setting (§3.13), so FileCat cannot make a character two cells wide in its buffer. When the width probe (§3.9) reports that the terminal draws East Asian Ambiguous characters wide:
    - aligned lists (panels, disk usage, Find results, reviews' path columns), and every row split into columns or panels, such as the dual view's rows with their `│` divider and the panel headers above them, show those characters escaped (`\u{E9}`);
    - every other row that shows them (the detail line, F3, prompts, the viewer and file diff, status lines, page titles and Help) counts each as two cells. The row leaves one cell of slack per such character at its end, or cuts; a prompt's insertion point and horizontal panning count them as two cells; and a change anywhere in such a row rewrites the whole row from its first column, as FileCat's screen already does for every changed row (`Program.cs:510-522`; Terminal.Gui writes a row whose cells are all dirty as one run), so no single-cell update lands in a column the terminal has shifted. The review helper of H-12 counts them the same way, so the terminal never cuts the end that tells two names apart.

    Without an answer, nothing changes. In every case FileCat turns autowrap off (`CSI ? 7 l`) at every start and resume, before the first frame (§3.9), so a row that still overflows is cut at the right edge instead of wrapping onto the next row or scrolling the screen. It asks for the mode first, in that same early write at the first start only (`CSI ? 7 $ p`; the reply, `CSI ? 7 ; Ps $ y`, matches no key pattern and no request Terminal.Gui has outstanding, §3.9), and on exit, suspend and every handoff restores it as found, or turns it on when no answer came. Every exit restores autowrap, the bidi mode and mode 2027, an abnormal one too (an unhandled exception, SIGTERM or SIGHUP), on the same path that restores the screen. A killed process (SIGKILL) or a crash of the runtime itself cannot restore them; autowrap then stays off in the shell, VTE stays in explicit bidi mode, and mode 2027 stays set, until `reset` (or `tput smam` for autowrap alone), a stated residual.
  - **Clusters Terminal.Gui measures narrower than the terminal draws them.** Terminal.Gui counts a cluster as the sum of its code points' widths, at most two (`GraphemeHelper.GetGraphemeColumns`), so a narrow base with VS16 (`❤️`, U+2764 U+FE0F) takes one cell in its buffer and two on a terminal that draws it as an emoji. Where mode 2027 renders clusters, such a cluster is treated like an ambiguous character on a wide terminal: escaped in aligned lists and split rows, and counted as two cells, with slack, everywhere else.
  - **Normalization twins.** Terminal.Gui normalizes every cell to NFC, so `café` in NFC and in NFD look identical on screen. Where two names in one listing or one plan differ only in normalization, both show their escaped scalars (`caf\u{E9}` and `cafe\u{301}`), and the detail line names the form (NFC or NFD). This part belongs to milestone 1, because the tests of C-02 and H-12 need it.
  - Add a "safe Unicode" glyph tier (§3.9).
- **Done when.** A fixture with ZWJ, VS16, RTL and ambiguous-width names renders aligned in a VTE terminal, Windows Terminal and conhost, at each glyph tier, matching the documented policy. In VTE with ambiguous width set to wide, every list column stays aligned for names containing é, ě, Greek and Cyrillic letters: lists show those letters escaped, and the detail line shows them readable. In VTE, a right-to-left name appears in the order FileCat computed, VTE is back in implicit mode after FileCat exits, and inside tmux the name appears escaped. No startup query produces a key event. A listing holding `café` in NFC and in NFD shows two different names in the bytes written to the terminal, not only in the frame. In VTE with ambiguous width set to wide, typing `é①…` into the Location prompt keeps the cursor after the last character; a file holding Greek letters, `“…”` and `①` shows in the viewer and in file diff, and editing a prompt or panning such a row leaves no stray characters; a status line naming such a file on the bottom row does not scroll the screen; and autowrap is on again after FileCat exits. After a shell handoff (Ctrl+O), an editor handoff and a suspend, VTE is in explicit bidi mode again, mode 2027 is set again where it was supported, and autowrap is off again; after exit, autowrap is as FileCat found it. With mode 2027, a name holding `❤️` keeps every list column aligned.
- **Verified.** Code; Check (in each terminal)

<a id="m-67"></a>
#### M-67 · P2 · TUI · Long names are cut at their end with "...", hiding the extension

- **Problem.** The panels, disk usage and reviews cut names at the end with "..." (3 cells). mc and FAR cut in the middle with `~`, keeping the extension, and "…" takes one cell.
- **Where.** `src/FileCat.Terminal/TerminalText.cs:165-181`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:736-741`
- **Evidence.** [tour-80x24-color/12-panels-notes-focused](evidence/ux-review-20261207/frames/tour-80x24-color/12-panels-notes-focused.txt)
- **Fix.** Truncate names in the middle with `…`, keeping the extension and the last few characters. In ASCII mode, mark the cut with `..` (`~` would read as an 8.3 name or a backup file); a name can contain `..` too, so review pages judge "would render identically" on the visible characters (H-12). Keep the full name reachable with F3. Paths keep their tail (TailCell).
- **Done when.** A frame test with a 100-character name at 39-column panels shows its start, `…`, and the extension.
- **Verified.** Live, Code

<a id="m-68"></a>
#### M-68 · P2 · TUI · The Operations selection is an index, so C or P can act on a different job

- **Problem.** C cancels `jobs[_jobIndex]` immediately. When a background submission trims an old finished job while the user is reading the list, the highlight moves to the next job, and C or P then act on that job, which may be another running one.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.cs:2084-2102`
- **Fix.** Track the selection by job identity, and keep the highlight on that job when the list changes.
- **Done when.** A test selects a running job, submits a new job so that an old one is trimmed, and presses C: the selected job is cancelled, and no other.
- **Verified.** Code; Check (the trim during viewing); High if confirmed

<a id="m-69"></a>
#### M-69 · P3 · TUI · Find results copy the whole result set twice every 150 ms while it grows

- **Problem.** There is no cap on results, so a search for `*` on a large tree should make keys lag.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Search.cs:154`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:168`
- **Fix.** Use an incremental snapshot (append-only) and render only the visible window.
- **Done when.** A PTY check with a search for `*` over 10^6 paths: key latency stays under 50 ms.
- **Verified.** Check (search for * on a large tree)

<a id="m-70"></a>
#### M-70 · P3 · TUI · Checksums have no file cap, and every redraw rebuilds all rows under the hashing lock

- **Problem.** Every redraw (200 ms) rebuilds the rows for all files, under the lock the hashing thread uses.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Checksums.cs:51-58`, `src/FileCat.Terminal/LocalTerminalSession.Checksums.cs:212-238`
- **Fix.** Cap the set (as Bulk Rename does) or page it, and render only the visible rows from a copied window.
- **Done when.** Marking 200,000 files and pressing H keeps key latency under 50 ms.
- **Verified.** Check (mark about 200,000 files and press H)

<a id="m-71"></a>
#### M-71 · P3 · TUI · Linux ACL: Esc on the rule form while the rule is being prepared leaves the ACL page stuck on "Reading…"

- **Problem.** N, U, D and X then answer "Read the ACL again…", and only R recovers. Windows and the mode editor handle this case cleanly.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:146-147`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:160-171`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:186-189`
- **Fix.** Esc cancels the preparation (by bumping its generation) and restores the inspected ACL, as the Windows form does.
- **Done when.** A test presses A → L → N → UID → Enter → Esc: the ACL page shows the ACL, and N works.
- **Verified.** Code*

<a id="m-72"></a>
#### M-72 · P1 · TUI · On a changed host key, Shift+O and Shift+R are typed into the CHANGE field instead of acting

- **Problem.** With Caps Lock on, typing CHANGE and then O produces "CHANGEO". Later, O answers "Type CHANGE first…".
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.Remote.cs:93-101`
- **Fix.** Act on O and R in either case once the typed word (`CHANGE`, or `trust` for a new identity, H-18) is complete, and compare the word case-insensitively (M-44).
- **Done when.** A test with Caps Lock on accepts O after `CHANGE`, and after `TRUST`.
- **Verified.** Code (capitals arrive as Shift+letter in the legacy key encoding, as in H-06)

<a id="m-73"></a>
#### M-73 · P3 · TUI · Remote-edit commit with an unchanged server file: an invisible field takes typing, and Enter is then refused

- **Problem.** The confirm stage always feeds keys to the field, but draws it only when the server file changed. Enter is refused with "Review this commit again." with no visible cause.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:331-336`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:363-370`
- **Fix.** Feed keys to the field only when it is shown.
- **Done when.** A test types `y`, presses Enter and answers the question of C-01 with Y on an unchanged-server commit: the commit proceeds, and the `y` typed first changed nothing.
- **Verified.** Code*

<a id="m-74"></a>
#### M-74 · P3 · TUI · Remote-edit failure messages point to the desktop's "File → Edit sessions", and the kept path is clipped

- **Problem.** The terminal's route is E, or F12 → E. The path of the kept edit is clipped at 60 and 80 columns.
- **Where.** `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:156-170`, `src/FileCat.Core/Edit/EditSessions.Creation.cs:160-200`
- **Fix.** Use terminal wording in terminal messages, and show the kept path in the wrapping message area.
- **Done when.** A test triggers the failure: the message says "E lists retained edits" and shows the full path.
- **Verified.** Code*

<a id="m-75"></a>
#### M-75 · P3 · TUI · With LANG unset, names are escaped as ASCII and there is no override

- **Problem.** Containers, `sudo -i` and minimal SSH sessions often have no locale variables, so FileCat shows `\u{…}` escapes for every non-ASCII name. Windows always counts as UTF-8.
- **Where.** `src/FileCat.Terminal/TerminalText.cs:93-105`
- **Fix.** Add `--charset utf-8|ascii` and `FILECAT_CHARSET`, and mention them in the ASCII-mode notice.
- **Done when.** With LANG unset and `FILECAT_CHARSET=utf-8`, a PTY test shows UTF-8 names.
- **Verified.** Code

### 2.4 Low

#### GUI disk usage

| ID | Pri | Finding and fix | Where | Verified |
|---|---|---|---|---|
| L-01 | P2 | Two path counts with two meanings. The header says "14 717 observed file paths" while the status bar says "16 180 observed paths" (folders included). Fix: Show one count, with a tooltip that splits it into files and folders. | [ds-20-big-scan-6s](evidence/ux-review-20261207/gui/ds-20-big-scan-6s.png) | Live |
| L-02 | P2 | At 380×430 toolbar buttons are cut in half, and below 640 px the chart controls stay active with no chart. The controls viewport cuts a row of buttons through the middle. Below 640 px the chart is hidden, but Chart view and Color stay enabled with no effect. Fix: Wrap whole rows only. Below 640 px, disable the chart controls and say why. | `src/FileCat.App/Views/DiskSpaceWindow.cs:935-937`; [gui-10-compact-380x430.png](evidence/ux-review-20261207/gui-10-compact-380x430.png) | Live, Code |
| L-03 | P2 | Raw enum names reach visible text. Examples: tooltips say "OnDisk: …" and "UniqueFileSize: …"; other surfaces show "Failed metadata", "origin: LiveSession; coverage: CompleteUnderPolicy", "Freshness: PossiblyStale", and exception type names. Fix: Use the existing label helpers (`MetricLabel` and its siblings) everywhere. | `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:266`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.cs:113`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.cs:348`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:816` | Code* |
| L-04 | P3 | Analysis tabs look like hyperlinks and are all named "Analysis N". Rescans, branch refreshes and compares add tabs that cannot be told apart. Fix: Use the theme's tab style, and name tabs after their scope ("Downloads", "C:\ (rescan)"). | `src/FileCat.App/Views/DiskSpaceWindow.cs:170`; [gui-02-result-default-1180x780.png](evidence/ux-review-20261207/gui-02-result-default-1180x780.png) | Live, Code |
| L-05 | P3 | Dialog buttons say "Close coverage details" and "Close capacity". The standard label is "Close". Fix: Use "Close". | [gui-09-coverage-details.png](evidence/ux-review-20261207/gui-09-coverage-details.png) | Live |
| L-06 | P3 | The desktop has no default shortcut for Disk usage. The terminal uses D, while the desktop command has no gesture. Fix: Assign a default chord that collides with nothing (for example Alt+Shift+D) and show it in the menu. | `src/FileCat.Core/Commands/CommandRegistry.cs:487` | Code |
| L-07 | P3 | The same things have different names. The command says "Disk usage…", the window "Disk space — FileCat" and the terminal "DISK USAGE". Memory and indexed tabs name the same actions differently: Up vs Parent, Save… vs Save named analysis, Measurement state vs Metadata state, and a sort combo vs a checkbox. Fix: Pick one name per concept, and one control type per setting. | `src/FileCat.App/Views/DiskSpaceWindow.cs:99`, `src/FileCat.App/Views/DiskSpaceWindow.cs:298-299`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:187-188`, `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:280` | Code* |
| L-08 | P3 | Volume capacity's difference sign reads backwards. It shows "+10 GiB" under "Known observed allocation" when the observed amount is *smaller*. Fix: Label the line "Reported used minus observed". | `src/FileCat.App/Views/DiskSpaceWindow.VolumeCapacity.cs:77-78`, `src/FileCat.App/Views/DiskSpaceWindow.VolumeCapacity.cs:116-120` | Code* |
| L-09 | P3 | "Other small items" shows the generic inspector text, and Mark current members then marks the whole folder. The "other:" key is not a tree item, so the inspector finds nothing and marking falls back to the scope. Fix: Explain the bucket in the inspector, as the indexed view does, and mark only its members. | `src/FileCat.App/Views/DiskSpaceWindow.cs:916-923`, `src/FileCat.App/Controls/DiskSpace/AnalysisChartControl.cs:90-94` | Code* |
| L-10 | P3 | Units differ between surfaces. Charts use KiB and MiB, while comparison rows show "1,234,567 B" and the cleanup headline "N0 bytes". Fix: Use one formatter, with exact bytes in tooltips. | `src/FileCat.App/Views/DiskSpaceWindow.Comparison.cs:45-49`, `src/FileCat.App/Views/AnalysisCleanupReviewDialog.cs:345` | Code* |
| L-11 | P3 | The indexed "Review marked entries" dialog names its page buttons "Previous/Next basket entries". The labels name the basket, not the marked entries the dialog shows. Fix: Use the memory view's labels. | `src/FileCat.App/Views/DiskSpaceWindow.IndexedSelection.cs:206` | Code* |
| L-12 | P3 | Setup messages mislead. One filled row plus one blank row gives "Choose between one and 32 explicit locations"; "shown below" refers to text shown above; Remove on the only row silently does nothing. Fix: Ignore blank rows, fix the direction words, and disable Remove on the last row with a reason. | `src/FileCat.App/ViewModels/DiskSpaceViewModel.Acquisition.cs:101-102`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Acquisition.cs:181` | Code* |
| L-13 | P3 | The indexed view says "Applying the query…" for any rebuild. The same message shows for metric, grouping and location changes. Fix: Name the change being applied. | `src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs:531` | Code* |
| L-14 | P3 | A long scope heading is cut with no tooltip. The full scope text is not reachable. Fix: Add a tooltip and an accessible full name. | `src/FileCat.App/Views/DiskSpaceWindow.cs:823-826` | Code* |
| L-15 | P3 | Rescan, Refresh branch and Open recorded result each take two Tab stops. A focusable wrapper surrounds a focusable button. Fix: Make the wrapper focusable only while the button is disabled, as Growth insight does. | `src/FileCat.App/Views/DiskSpaceWindow.cs:308`, `src/FileCat.App/Views/DiskSpaceWindow.GrowthInsight.cs:27` | Code* |
| L-16 | P3 | The comparison query box has a fixed 310 px width. It may clip at the 360 px minimum window width. Fix: Let it stretch, with a minimum width. | `src/FileCat.App/Views/DiskSpaceWindow.Comparison.cs:110` | Check (at the minimum width) |
| L-17 | P3 | Copy path, Copy details and Copy summary give no confirmation. Nothing shows that the clipboard changed. Fix: Show "Copied ‹what›" in the status line. | `src/FileCat.App/Views/DiskSpaceWindow.cs:945-952` | Code* |
| L-18 | P3 | Closing the last tab leaves an empty window. Only the header buttons remain, and "Close analysis" then does nothing. Fix: Close the window, or show a start view (I-02). | `src/FileCat.App/Views/DiskSpaceWindow.cs:193-206` | Code* |
| L-19 | P3 | "Disk usage…" while the window is hidden ignores the current folder. It brings back the old window without adding the panel folder. Fix: Add the current folder as a new tab, or a pre-filled setup. | `src/FileCat.App/Services/DiskSpaceWindowManager.cs:13-17` | Code* |
| L-20 | P3 | The same saved item shows local time in one place and UTC in another. The Pin default filename also uses culture formatting, which gives the wrong year under Buddhist calendars. Fix: Use local time everywhere, and an invariant ISO date for filenames. | `src/FileCat.App/Views/DiskSpaceWindow.Persistence.cs:20`, `src/FileCat.App/Views/DiskSpaceWindow.Persistence.cs:37`, `src/FileCat.App/Views/AnalysisHistoryBrowser.cs:89` | Code* |
| L-21 | P3 | Switching tabs re-projects the whole analysis, and comparison inspection scans snapshots on the UI thread. Large analyses can make tab switches and selection slow. Fix: Cache projections per tab, and move the scans off the UI thread. | `src/FileCat.App/Views/DiskSpaceWindow.cs:578`, `src/FileCat.App/ViewModels/DiskSpaceViewModel.Comparison.cs:83-92` | Check (on a 1M-path analysis) |
| L-22 | P3 | The cleanup review shows a static "0 included · N kept" and dead-ends when recycling is unavailable. The counter implies an inclusion control that does not exist, and an unavailable action offers no next step. Fix: Remove the counter or add the control, and offer "Show selection in results" when an action is unavailable. | `src/FileCat.App/Views/AnalysisCleanupReviewDialog.cs:109` | Code* |
| L-23 | P3 | Three selection concepts compete: focus, marks and the review basket. The inspector has to explain them ("Marks and the review basket are separate"), and commands act on different ones. Fix: Decide one model (for example: focus for inspection, marks for actions, with the basket as a saved view of the marks), and name it the same way everywhere. | [gui-02-result-default-1180x780.png](evidence/ux-review-20261207/gui-02-result-default-1180x780.png) | Live |

#### TUI disk usage

| ID | Pri | Finding and fix | Where | Verified |
|---|---|---|---|---|
| L-24 | P2 | The issue detail says only "could not be listed", with no reason and no next step. The model stores no OS error (I-01), and the heading "complete evidence" is jargon. Fix: Show the error ("Permission denied (EACCES)") and a hint ("run with access, or exclude the folder"). | `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:486-491`; [du-80x24-color/14-du-issues](evidence/ux-review-20261207/frames/du-80x24-color/14-du-issues.txt) | Code |
| L-25 | P3 | The column headings are one cell left of their data. "Share" ends one cell before the `%` sign, and "Name" starts one cell before the names. Fix: Derive the header from the same format string as the rows. | `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:439-440`; [du-80x24-color/02-du-done](evidence/ux-review-20261207/frames/du-80x24-color/02-du-done.txt) | Live |
| L-26 | P3 | Smaller rough edges on the disk-usage screen. The Files measure's total has no unit (`.  314`), the top scope is named `.`, and FIFOs lack the `\|` marker that the panels show. Fix: Write "314 files", show the folder's name, and reuse the panels' type markers. | `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:429`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:453`; [du-80x24-color/12-du-measure-m3](evidence/ux-review-20261207/frames/du-80x24-color/12-du-measure-m3.txt), [du-80x24-color/02-du-done](evidence/ux-review-20261207/frames/du-80x24-color/02-du-done.txt) | Live |
| L-27 | P3 | Export rough edges. Extensions are matched case-sensitively (`.MD` and `.htm` are refused), the default name uses a UTC timestamp, "scroll the full review" shows when nothing scrolls, and the review confirms with Y while most terminal reviews use Enter. Fix: Match extensions case-insensitively and accept `.htm`, use local time, show the scroll hint only when needed, and confirm with Enter like the other terminal reviews. | `src/FileCat.Terminal/LocalTerminalSession.DiskUsageExport.cs:58`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsageExport.cs:125-128`, `src/FileCat.Terminal/LocalTerminalSession.DiskUsageExport.cs:256-257` | Code |
| L-28 | P3 | Below 60×18 any key says "Approval paused", even on pages with no approval. The notice appears on every page. Fix: Say "Enlarge the terminal to continue" on pages that have no approval. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:86-89`; [du-80x24-color/26-du-too-small-key](evidence/ux-review-20261207/frames/du-80x24-color/26-du-too-small-key.txt) | Live |

#### TUI

| ID | Pri | Finding and fix | Where | Verified |
|---|---|---|---|---|
| L-29 | P2 | Status messages linger long after they stop being true. Only navigation keys clear the status. "Focus or mark a local item before copying or cutting." is still shown after Ctrl+D and Ctrl+F, and "Only folders open here…" survives Backspace to another folder. Fix: Scope messages to the page and action that set them, and clear them on any later key. | `src/FileCat.Terminal/LocalTerminalSession.cs:597-599`; [tour-80x24-color/10-unix-key-ctrl-d](evidence/ux-review-20261207/frames/tour-80x24-color/10-unix-key-ctrl-d.txt), [du-80x24-color/07-du-after-bksp](evidence/ux-review-20261207/frames/du-80x24-color/07-du-after-bksp.txt) | Live |
| L-30 | P2 | Dense or misleading footers. Disk usage at 80 columns uses its single-spaced variant (`Enter Open Bksp Up M Measure G Go E Export I Problems R Again Esc`) with an unlabelled Esc, and its 60-column variant renames keys (Metric, Gaps, Scan). Operations with no jobs still lists every job key. Fix: Use two spaces between key-label pairs and drop the least important pairs first, keep labels consistent across widths, and show only the keys that apply. | `src/FileCat.Terminal/LocalTerminalSession.DiskUsage.cs:469-475`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1001-1004`; [du-80x24-color/02-du-done](evidence/ux-review-20261207/frames/du-80x24-color/02-du-done.txt), [du-60x18-ascii/02-du-done](evidence/ux-review-20261207/frames/du-60x18-ascii/02-du-done.txt), [tour-80x24-color/31-f12-operations](evidence/ux-review-20261207/frames/tour-80x24-color/31-f12-operations.txt) | Live |
| L-31 | P2 | With Shift or Caps Lock, single-letter keys silently do nothing on the panels, Operations, Decision, Interrupted, cleanup, Quit and Help. These pages return early when the key has any modifier (`if (key.Mods != KeyMods.None) return;`), and the panels compare every letter with no modifier. Fix: Accept Shift on the panels and on single-letter command pages; letters there are case-insensitive. The panels compare every letter with no modifier today, so Caps Lock silences them as well. Help accepts both cases for its command letters (`K`, `T`), while `n` and `N` keep their case there (M-49). The viewer and vi mode stay case-sensitive (M-47). | `src/FileCat.Terminal/LocalTerminalSession.cs:673-676`, `src/FileCat.Terminal/LocalTerminalSession.cs:2082`, `src/FileCat.Terminal/LocalTerminalSession.cs:2174`, `src/FileCat.Terminal/LocalTerminalSession.cs:2361`, `src/FileCat.Terminal/LocalTerminalSession.cs:2447`, `src/FileCat.Terminal/LocalTerminalSession.cs:2515`, `src/FileCat.Terminal/LocalTerminalSession.cs:2539` | Code (capitals arrive as Shift+letter in the legacy key encoding, as in H-06) |
| L-32 | P2 | The terminal never shows free space. No terminal code reads volume capacity. mc and FAR show free space on the panel, and the desktop has Volume capacity. Fix: Show free and total space for each panel's volume on the marks row, and in the disk-usage header. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:309-341` | Code |
| L-33 | P3 | The viewer spends 7 of 24 rows on chrome. One of those rows only says "Read-only held file", and the encoding reads "valid UTF-8 sequences" rather than "UTF-8". Fix: Merge the status into the header, and offer a minimal mode with one status row, as less has. | `src/FileCat.Terminal/LocalTerminalSession.cs:1438`; [tour-80x24-color/13-f3-viewer](evidence/ux-review-20261207/frames/tour-80x24-color/13-f3-viewer.txt) | Live |
| L-34 | P3 | For .bin and .img files, the focused-file line starts with "R Scan … for deleted items". The hint pushes the mode and owner off the row. Fix: Put the facts first, and the hint last or in Help. | [du-80x24-color/30-panels-after-esc](evidence/ux-review-20261207/frames/du-80x24-color/30-panels-after-esc.txt) | Live |
| L-35 | P3 | The hex editor header "0 changed, 0 touched / 8 MiB" does not explain the 8 MiB. The number has no label. Fix: Say what it is ("staging limit 8 MiB"). | [tour-80x24-color/38-x-hex-editor](evidence/ux-review-20261207/frames/tour-80x24-color/38-x-hex-editor.txt) | Live |
| L-36 | P3 | The marks row spends space on "Back N  Forward N" counters. The counters take room that marks or totals could use. Fix: Drop the counters, or show them only when they are non-zero and there is room. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:339-341`; [tui-04-panels-marked-80x24.png](evidence/ux-review-20261207/tui-04-panels-marked-80x24.png) | Live |
| L-37 | P3 | Opening the hex editor leaves "Opening a protected hex editor…" in the status line. The message stays after the editor closes, or after F1 cancels the open. Fix: Clear it when the editor opens or the open is cancelled. | `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:49`, `src/FileCat.Terminal/LocalTerminalSession.Hex.cs:73` | Code* |
| L-38 | P3 | Following a link is silently dropped if the panel refreshes meanwhile. "Following the link…" stays shown. Fix: Retry the follow after a refresh, or report that it was dropped. | `src/FileCat.Terminal/LocalTerminalSession.Facts.cs:176`, `src/FileCat.Terminal/LocalTerminalSession.Facts.cs:207` | Check |
| L-39 | P3 | In file diff, plain `n` moves to the previous hunk, the opposite of the viewer. `n` (like Up and `k`) goes back a hunk, and `f` (like Down and `j`) goes forward. This is undocumented. Fix: Make `n` the next hunk, and `N` (Shift+n) and `p` the previous one, as in the viewer (M-35). | `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:329-331` | Code |
| L-40 | P3 | The Find results footer drops F3 View, L Gaps and S Skip at 80 columns. A search stopped by a limit also says "Stopped" with no reason. Fix: Use two footer rows at 80 columns, and give the stop reason. | `src/FileCat.Terminal/LocalTerminalSession.Search.cs:408-416`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:354` | Code* |
| L-41 | P3 | Find wording and separators. "{n} references" is never singular, and on Windows relative folders mix `\` and `/`. Fix: Use the plural helper and the native separator. | `src/FileCat.Terminal/LocalTerminalSession.Search.cs:228`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:387` | Code* |
| L-42 | P3 | Inside an archive, Find advises turning off "Inside archives", which is itself refused there. The advice cannot be followed. Fix: Give advice that can be followed. | `src/FileCat.Terminal/LocalTerminalSession.Search.cs:98-99`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:129-130` | Code* |
| L-43 | P3 | A search keeps running hidden after the form is reopened. Alt+F7 or F from running results opens the form, and Esc there leaves the search running. The log says "Every folder under the root was read." while it still runs. Fix: Show the running search, or stop it with a message. | `src/FileCat.Terminal/LocalTerminalSession.Search.cs:73`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:232-233`, `src/FileCat.Terminal/LocalTerminalSession.Search.cs:370` | Code* |
| L-44 | P3 | Hex recovery opened from Operations returns to the panels on Esc. Esc should go back to Operations, where Y opened it. Fix: Return to the opener. | `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:117`, `src/FileCat.Terminal/LocalTerminalSession.cs:2110` | Code* |
| L-45 | P3 | Checksums draws every file-name row emphasized. On a page with no selection, the emphasis renders as reverse-video focus bars. Fix: Use a header style rather than focus emphasis. | `src/FileCat.Terminal/LocalTerminalSession.Checksums.cs:218`, `src/FileCat.Terminal/LocalTerminalSession.Checksums.cs:244` | Code* |
| L-46 | P3 | Working sets: the title is shown unescaped, and the footer says "Esc Panels" even when Esc returns to Find results. The Items header shows the set title without Evidence. Fix: Escape the title and name the actual return page. | `src/FileCat.Terminal/LocalTerminalSession.WorkingSets.cs:376`, `src/FileCat.Terminal/LocalTerminalSession.WorkingSets.cs:425-428` | Code* |
| L-47 | P3 | Archive Delete and Add show at most min(6, height − 17) roots. That is one row at 60×18, with Up/Down only and no position indicator. Fix: Use the remaining height, and add PgUp/PgDn and "n/N". | `src/FileCat.Terminal/LocalTerminalSession.ArchiveDelete.cs:325`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:416` | Code* |
| L-48 | P3 | Viewer panning has no right-hand limit. Each Right past the end needs a Left to come back. Fix: Clamp the pan to the longest visible line. | `src/FileCat.Terminal/TerminalContentViewer.cs:366` | Code* |
| L-49 | P3 | The cut buffer outlives the move. A second Ctrl+V reviews a move of items that were already moved. Fix: Clear the buffer after a successful move. | `src/FileCat.Terminal/LocalTerminalSession.Clipboard.cs:121` | Check |
| L-50 | P3 | Archive pages show stale actions. Archive Folder still offers "Enter Create reviewed folder" when Failed or Submitting, and Archive Add draws a live cursor in a field that ignores typing. Fix: Draw footers and cursors from the current stage. | `src/FileCat.Terminal/LocalTerminalSession.ArchiveFolder.cs:329-335`, `src/FileCat.Terminal/LocalTerminalSession.ArchiveAdd.cs:437-438` | Code* |
| L-51 | P3 | File diff says "Ctrl+R refreshes a panel before retry", but there Ctrl+R only repaints. The hint promises an action the page does not take. Fix: Fix the hint, or make Ctrl+R refresh. | `src/FileCat.Terminal/LocalTerminalSession.FileDiff.cs:378` | Code* |
| L-52 | P3 | "Leaving this inspection; waiting for its read to stop." is never replaced. The message stays after the read ends. Fix: Clear it when the read stops. | `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:93`, `src/FileCat.Terminal/LocalTerminalSession.HexRecovery.cs:113` | Code* |
| L-53 | P3 | With exactly one mark hidden by the filter, A shows that hidden item instead of the focused one. The selection used includes hidden marks. Fix: Use the visible selection, as F5 does unless F4 includes hidden marks. | `src/FileCat.Terminal/LocalTerminalSession.Properties.cs:46` | Code* |
| L-54 | P3 | Every keystroke in Bulk Rename starts an uncancelled on-disk check of up to 10,000 targets. Checks pile up while typing. Fix: Debounce the check and cancel the previous one. | `src/FileCat.Terminal/LocalTerminalSession.BulkRename.cs:100-122` | Check |
| L-55 | P3 | In operation details, PgUp and PgDn move one row more than is shown. One root is never seen while paging. Fix: Use the same page size as the drawing code. | `src/FileCat.Terminal/LocalTerminalSession.cs:2131`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1122` | Code* |
| L-56 | P3 | The Operations footer hides keys and mislabels one. Y and E are missing at 80 columns, and U, I, Y and E at 60. "I Jobs" actually opens interrupted-job evidence. There is no PgUp/PgDn, though up to 50 finished jobs are kept. Fix: Use two footer rows, label I "Interrupted", and add paging. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1001-1004`, `src/FileCat.Terminal/LocalTerminalSession.cs:2109-2111` | Code* |
| L-57 | P3 | Decision page details. On Windows the Move conflict key line (70 characters) loses "C Cancel job" at 60 columns, the confirm default prints a raw enum ("Enter CancelJob"), and "EFS key not available" offers Retry only through Enter. Fix: Wrap the key line, use labels, and name Retry. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1291-1293`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1310-1311` | Code* |
| L-58 | P3 | Interrupted page details. The macOS footer omits R, although R works there. The archive note promises a C cleanup that can never qualify on Windows. Permission calls and verdicts stop at 12 with no "N more". Copy-job paths are unquoted. Fix: Fix the footer and the note, add "N more", and use PathEvidence. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1456-1461`, `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1558-1565` | Code* |
| L-59 | P3 | The server transfer review shows a raw enum and a stale footer. It shows "Conflict F2: KeepBothRenameIncoming", loses the verify mode at 60 columns, and always offers "F4 Hidden marks" for moves. Fix: Use labels, wrap the row, and show F4 only when marks are hidden. | `src/FileCat.Terminal/LocalTerminalSession.RemoteTransfer.cs:369`, `src/FileCat.Terminal/LocalTerminalSession.RemoteTransfer.cs:444-446` | Code* |
| L-60 | P3 | Rename prompts behave differently. Local rename selects the stem, server rename the whole name, MTP rename nothing (typing appends), and Registry rename starts empty. Enter on the empty Registry value rename reviews a rename to "(Default)". Fix: Select the stem everywhere, and refuse an empty name. | `src/FileCat.Terminal/LocalTerminalSession.cs:1785`, `src/FileCat.Terminal/LocalTerminalSession.RemoteMutation.cs:52-53`, `src/FileCat.Terminal/LocalTerminalSession.MtpRename.cs:66`, `src/FileCat.Terminal/LocalTerminalSession.RegistryRenameValue.cs:114-116` | Code* |
| L-61 | P3 | After Quit → W (exit when idle) there is no way back and no lasting indicator. F5, F8 and F7 silently do nothing, and a later status overwrites the "quits when…" note. Fix: Show a persistent indicator with a cancel key. | `src/FileCat.Terminal/LocalTerminalSession.cs:1792`, `src/FileCat.Terminal/LocalTerminalSession.cs:2519-2523` | Code* |
| L-62 | P3 | Smaller remote-edit issues. The ConfirmCommit text is cut at 80 columns. Esc during "Sealing…" closes the screen with no status while an already submitted job runs unannounced. Save copy proposes the raw server leaf name without a control-name check. Fix: Wrap the text, announce the job, and validate the name. | `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:303-316`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:544-565`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:894-901` | Code* |
| L-63 | P3 | Plurals and units. Examples: "1 source roots", "1 completed steps", "1 bytes", "1 listed bytes", "1 keys · 1 values", "1 current access entries". Fix: Use the `Many` helper everywhere. | `src/FileCat.Terminal/LocalTerminalSession.Display.cs:1268-1270`, `src/FileCat.Terminal/LocalTerminalSession.MtpDelete.cs:162`, `src/FileCat.Terminal/LocalTerminalSession.RegistryDeleteKey.cs:164`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:348` | Code* |
| L-64 | P3 | Miscellaneous labels. Below 60×18 the notice says "Esc Back  F10 Exit" while Key capture consumes both keys. The Actions entry for A says "… / Linux mode review" on Windows and macOS. The compact Linux ACL footer shows "U Remove … X Remove" without saying what each removes. Retained-edit rows clip the end of the path and lose the file name. Fix: Fix each label. | `src/FileCat.Terminal/LocalTerminalSession.Actions.cs:144`, `src/FileCat.Terminal/LocalTerminalSession.LinuxAcl.cs:319-325`, `src/FileCat.Terminal/LocalTerminalSession.RemoteEdit.cs:855-860` | Code* |
| L-65 | P3 | Bulk Rename shows enum names, and Up/Down behave differently between forms. Bulk Rename shows names such as "FirstUpper". Up/Down scroll the preview in Bulk Rename, but move between fields in the Find and Compare forms. Fix: Use labels, and make Up/Down move between fields in every form. | `src/FileCat.Terminal/LocalTerminalSession.BulkRename.cs:249` | Code* |
| L-66 | P3 | The mouse works only on the panels and in the viewer's wheel. Lists, disk usage, Help, Find results and reviews ignore clicks and the wheel. Fix: Route wheel and click to every list page; approvals stay keyboard-only. | `src/FileCat.Terminal/LocalTerminalSession.cs:540-553` | Code |
| L-67 | P3 | Shift+F8 shows "Checking each item's identity… 0/1" with no progress during long folder scans. Large folders look frozen. Fix: Show scanned item counts and the current folder. | `src/FileCat.Terminal/LocalTerminalSession.Delete.cs:215` | Code* |
| L-68 | P3 | The terminal has no quick view or preview pane, and cannot create links. The desktop has Quick view and Create link; mc, FAR, Total Commander and ranger have both. Fix: Add a preview pane in the inactive panel (text, hex or facts for the focused file), on a key that avoids Ctrl+Q, and a reviewed "Create link" (symbolic or hard) for local files. | `src/FileCat.Core/Commands/CommandRegistry.cs:98`, `src/FileCat.Core/Commands/CommandRegistry.cs:153`, `src/FileCat.Core/Commands/CommandRegistry.cs:350` | Code |

### 2.5 Improvements

| ID | Pri | Area | Proposal |
|---|---|---|---|
| I-01 | P1 | GUI disk usage and TUI disk usage | Record why an item was not read: Store the OS error class (EACCES, ENOENT, EIO, ELOOP…) in `AnalysisIssue`, so both UIs can say why and suggest a fix (M-05, L-24). |
| I-02 | P2 | GUI disk usage | Start view: A drive list with used and free bars, recent folders and a large "Scan ‹panel folder›" button. Options sit under an "Options" expander. |
| I-03 | P2 | GUI disk usage | Tree table: A TreeSize-style table with expandable rows, share-of-parent bars and sorting on every column, kept in step with the chart at any depth. It removes the level mismatch of M-08 at its root. |
| I-04 | P2 | TUI disk usage | ncdu parity and desktop parity: Sort keys: name, size, item count and modification time. Item-count and modification-time columns. `d` reviews deleting the focused item in place, then returns to the table. R reads again the folder being shown (at the top, the whole analysis), as ncdu's `r` does; `r` is R (L-31). The focused row's full name on the detail line. A graph that widens with the terminal. Grouping by file type, extension and age, as the desktop offers. Measure switching already covers ncdu's apparent-size toggle. Vi keys come from M-47, and bars from M-37. |
| I-05 | P2 | TUI disk usage | Keep finished analyses: Keep several finished analyses, like the desktop's tabs. D returns to the latest one for the current folder. |
| I-06 | P2 | TUI | Shell integration: cd-on-quit through `--choosedir FILE`, as ranger does. Printing the directory to stdout is ruled out, because the plan refuses redirected stdout. Sync the subshell's working directory after Ctrl+O. An optional terminal title (OSC 2) with the active path: local paths only, sanitized, opt-in, and recorded as an exception to the plan's "no automatic titles". OSC 52 copy is part of M-50. |
| I-07 | P2 | TUI | Hidden files and bookmarks: A hidden-files toggle on Alt+. (as in mc) and in the Actions menu, its plain route. The registry's Ctrl+. and Ctrl+H for it are taken only under the kitty protocol, and never advertised: without it, Ctrl+H arrives as Ctrl+Backspace, which is Backspace and so Parent (H-14), and Ctrl+. as `.`. Where Alt arrives as an Esc prefix, Terminal.Gui swallows `ESC .`, because its Alt pattern takes only letters, digits, `_` and controls, and reports it only through `AnsiSequenceSwallowed`; FileCat reads Alt+. there when no startup reply is expected (§3.9), and the kitty protocol delivers it as a key. Ranger's `zh` would collide with Z (Suspend). A hotlist through the registry's Bookmarks command (Ctrl+D), with `'` as its plain key (ranger's jump key); mc's Ctrl+\ is the registry's Go to root, and ranger's `m` would collide with M (Bulk rename). Folder sizing is part of M-34. |
| I-08 | P2 | TUI | Actions menu as a command palette: Fuzzy filter-as-you-type in the Actions (C) menu. |
| I-09 | P3 | GUI disk usage | Treemap polish: Labels inside tiles when they fit (name and size, ellipsized), a short zoom transition on drill-down, and a breadcrumb path bar that can be typed into. |
| I-10 | P3 | GUI disk usage | Volume capacity bar: A stacked bar (used, free, this analysis) beside the numbers in Volume capacity. |
| I-11 | P3 | GUI disk usage | Indexed view: remaining plan gaps: The indexed view keeps a fixed 300 px treemap and a list capped at 420 px, so it never gets the reclaimed height. Its table heading is a single unaligned text line. The inspector still puts "contents were not read" after the amount. |
| I-12 | P3 | TUI | Openers and commands: An opt-in Enter-to-open through configured handlers (mailcap, xdg-open, or a rifle-like rule file), behind a one-line review. `!` runs one command line in the active panel's folder, only where that is an ordinary local folder, as Ctrl+O requires, and never in a fallback folder; because the terminal's own check (`WindowsTerminalPaths.cs:107`) lets a `\\?\` folder through, `!` refuses one itself whenever cmd.exe would run the line; the terminal is handed over as Ctrl+O does (§3.9), so interactive programs work, then waits for a key before FileCat returns, so the output stays readable (a setting turns the wait off). The wait reads the whole key, and pending input is discarded (`tcflush`, or `FlushConsoleInputBuffer` on Windows) before the screen starts again, so the rest of an arrow key's bytes cannot act as typing. The line runs through `/bin/sh -c` on Unix and through System32's `cmd.exe /d /v:off /s /c` on Windows, never through `$SHELL` or ComSpec, whose quoting FileCat cannot know (fish, for one, reads `\'` inside single quotes as a quote); Help says which shell runs it. `%f` is the current item, never the parent row, and `%s` every visible marked item, as F5 takes them, with their count shown before the line runs; `%%` is a literal `%`. Placeholders are case-sensitive and count only when no letter, digit or `_` follows, so `%systemroot%` stays as typed. Each name is quoted for that shell: POSIX single quotes under `/bin/sh`; under cmd.exe the line is passed raw (not as one quoted argument), each name goes in double quotes with each `%` escaped outside them as `^%`, and backslash runs before quotes follow H-19. A relative name that starts with `-` is written as `./-name` (`.\-name` on Windows), the prefix added before quoting, so a file named `-rf` never reads as an option; names with control characters are refused, and so is a line longer than the platform allows. Tests run lines end to end under `/bin/sh` (dash, and bash as `sh`) and cmd.exe with names holding a space, `'`, `\'`, `;`, `$(…)`, `&`, `%PATH%`, `!OS!`, `^` and a leading `-` (`-a b.txt`), with full paths through a folder that starts with `%`, and with `%systemroot%` in the line, and with `!tool C:\x\%f`. An mc-style command line, which inserts the focused name through the Actions menu, and with a key that the host table shows arriving and that nothing else takes: not Ctrl+Enter, which opens Operations, nor Alt+Enter, which opens Properties (H-14). |
| I-13 | P3 | TUI | Scroll position indicators: Show "12/345" or a one-column scrollbar on the panels, disk usage and Find results. Help already shows its position. |
| I-14 | P3 | TUI | Syntax highlighting: Opt-in syntax highlighting in the viewer (bat style), using theme roles. |
| I-15 | P3 | TUI | Icons and a theme gallery: Opt-in Nerd Font icons (`FILECAT_ICONS=nerd`) and a gallery of user themes. Solarized, Gruvbox and Nord come either from the ANSI theme following the terminal's own palette, or from user-defined themes (§3.10). |
| I-16 | P3 | TUI | Smaller review conveniences: Descendant counts in the server delete review, and readable byte counts in Operations with an estimate in hours and minutes ("3 h 00 min", not "180m"). The copy review's plain route for Alt+Left/Right is part of H-14. |

## 3. Design note: terminal themes (M-39)

### 3.1 Decision

The approved terminal plan chose "Lean ANSI":

- terminal-default foreground and background;
- at most 16 indexed accent colors;
- no truecolor and no palette mutation.

It also kept the desktop Terminal theme as a separate scope
([plan](../design/FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md), lines 3 and 60). The current code already departs from
this: it paints the desktop Terminal theme's colors when `COLORTERM` reports truecolor.

This design **supersedes** the "no truecolor" rule, because the owner asked for the desktop's themes in the terminal. It
**keeps Lean ANSI as the default**, as a theme named `ANSI` (§3.6), and still never changes the terminal's own palette. Every
*painted theme* is opt-in: a theme that sets its own page and text colors, meaning the eight desktop themes, `System` and
user themes. Record this decision in the terminal plan as an exception to its Lean ANSI rules.

### 3.2 One palette source

1. Move the pure-data part of `ThemePalette` into a project that both front ends reference: names, `IsDark`,
   `UseFlatChrome`, color strings, display name and description.
2. Move the color math with it: `Contrast`, `Opaque`, `Legible` and `OnColor`, rewritten over plain RGB, plus the OKLab
   distance and the chroma nudge of §3.3, and a resolver for the desktop's System choice (the OS light or dark setting and
   high-contrast mode) that does not need Avalonia.
3. Keep Avalonia-only parts in the app: effects, fonts, chrome styles and `ThemeManager`, which wraps the shared math.
4. Flatten translucent tokens over `Window` before any terminal use (for example Cyberpunk `Panel` `#F20A1812`, Steampunk
   `Panel` `#F1221912` and `Backdrop`).

### 3.3 Roles, gates and fallbacks

**Gates.** Contrast gates use the WCAG thresholds exactly, because contrast is computed precisely. Distance gates and the
row gate carry a 5% margin, so values that sit on a threshold fall back:

| Kind | Threshold | Applied as |
|---|---|---|
| text | 4.5:1 | 4.5:1 |
| non-text (rules, bars, markers) | 3:1 | 3:1 |
| the cursor bar's background against the page (a focus indicator) | 3:1 | 3:1 |
| another row background against the page (marked rows, bar tracks) | 1.3:1 | 1.365:1 |
| state text (marks, warnings, errors) against body text | ΔE 0.10 | ΔE 0.105 |
| file-type text against body text | ΔE 0.08 | ΔE 0.084 |
| secondary text, and path and location, against body text (the secondary and path gates) | ΔE 0.10, or 1.5:1 between the two colors | ΔE 0.105, or 1.5:1 |

Gates are measured after flattening and after quantization (§3.5). Each role resolves once per theme and color depth
(256-color output resolves again after quantization): a candidate must pass on both panel pages (`Panel` and
`PanelInactive`), so a panel's look does not change when Tab swaps the panels. Roles drawn only in the target panel (its
title and the inactive cursor) are measured on `PanelInactive`. Roles also drawn on the status and prompt rows (marks,
warning, error, success and the accent) must pass the text gate on `StatusBackground` as well; a role that passes on the
panel pages but not there takes its fallback on those rows only (§3.4).

**Nudge before falling back.** A colored candidate that passes its contrast gate but fails its distance gate is first
nudged: its OKLCh chroma is raised in steps of 0.002, up to 0.4, at constant lightness and hue, until it passes the distance
gate and still passes its contrast gate. A color without a hue (chroma below 0.02), or one that leaves the sRGB gamut first, cannot be
nudged and gives way to the next candidate. The nudge keeps the theme's own hues: Terminal's warning `#D3BC8A` becomes
`#DABB74`, 0.026 ΔE away.

**Roles.** Each role has an ordered list of candidates, and the first that passes its gates wins. The final fallback is the
theme's own `Text` on its page (ANSI: the terminal's default colors), plus the attributes and glyph in the last column.
`Text` passes on its page in every theme (§3.4), so a painted page never shows the terminal's unknown default colors. Three
rules hold for every role:

- **The cursor bar is the one strong fill on a list page** (any page with a movable row cursor): no other full-width row
  background reaches 3:1 against the page.
- **Reverse** is kept for the cursor bar's fallback, chips, search hits and text selections.
- **Names, paths and typed text are never underlined:** an underline sits where `_` is drawn, so `my dir` would read as
  `my_dir`. Underline marks only column labels, FileCat's escapes in file content (an escape holds no space), and, among
  the hex view's hex digits, search hits that cannot use reverse; the hex view's text column never uses it.

| Role | Candidates, in order | Final fallback |
|---|---|---|
| page | `Panel` over `Window`; `PanelInactive` for the target panel | none (ANSI: the default background) |
| body | `Text` | no attribute |
| secondary | `TextMuted`, then `TextDim`; each must pass the text gate and the secondary gate | no attribute |
| path and location | `HeaderText`, when it passes the text gate and the path gate | no attribute: its row identifies it, and bold there would stack with the bold title above and the bold folders below |
| accent (Help section headings, labels) | `ActiveAccent` as text | bold |
| title, active panel | the label in bold `ActiveAccent`, then a `─` rule in `ActiveAccent` across the rest of the row | bold label and a `─` rule |
| title, target panel | the label in `TargetAccent` (text gate) and a `─` rule in `TargetAccent` (non-text gate); each falls back on its own | plain label and a `─` rule |
| title, destructive page (permanent delete, server delete, Decision) | the label with `!`, in bold, in the resolved error color, then a `─` rule in that color; where the error role takes its chip, the label is a chip | bold label with `!`, and a `─` rule |
| column header | `HeaderText`, underlined (column labels only) | underline |
| cursor bar | 1. the desktop's file cursor, when its background reaches 3:1 against the page: `Window` on `ActiveAccent` in flat-chrome themes (Terminal), otherwise `FocusText` on `FocusBackground`; 2. `OnColor(FocusBorder)` on `FocusBorder`, the color of the desktop's focus outline | reverse and bold |
| cursor in the inactive panel | a `>` marker in `FocusInactiveBorder` when it reaches 3:1 against the page; otherwise `TextMuted` | the `>` glyph |
| marked | 1. `TextMarked` on a `MarkedBackground` row, when that background passes the row gate and differs from the cursor bar, and `TextMarked` passes the text gate on it; 2. `TextMarked`, then `Warning`, then `Progress` as text, each nudged before the next is tried, and each passing the text gate and the state gate | bold and `*` |
| file types | `TextDirectory` (then the desktop's `FolderIcon` for folders), `TextArchive`, `TextExecutable`, `TextLink`, `TextCompressed`, `TextEncrypted`, each nudged as needed; each must pass the text gate and the file-type gate, and a candidate within ΔE 0.105 of the resolved warning or error color is skipped (state before decoration) | the ls -F marker (`/`, `@`, `*`, `\|`, `=`), plus bold for folders; archives keep body text, because their extension shows the type; compressed and encrypted names (NTFS compression and EFS, not archives) show the attribute in the long listing and the detail line |
| key chip | key `KeyBarKey`, label `KeyBarLabel`, on `KeyBarBackground`; in flat-chrome themes (Terminal) the key is a filled legend, `Window` on `KeyBarKey`, as on the desktop | the key in reverse |
| status line | `Text` on `StatusBackground` | no attribute |
| prompt (`PutField`) | the row on `StatusBackground`, the label in bold accent, the typed text in `Text`, a selection in reverse; in painted themes the insertion point is also drawn as a cell in `ActiveAccent` with `OnColor` text, not reverse, because a block cursor that inverts its cell would cancel a reverse cell | bold label, reverse selection |
| form field (`PutFormField`) | the focused field's label in bold accent, other labels secondary, values in `Text`; selection and insertion point as in a prompt | bold label |
| warning | `Warning`, nudged as needed; it must pass the text gate and the state gate | bold |
| error | `Error` as text, nudged as needed, under the same gates; then a chip | a chip |
| success | `Success`, nudged as needed; it must pass the text gate and the state gate | no attribute |
| bars and progress | `Progress` (non-text gate), on a track background: the page mixed toward `Text` until it passes the row gate | `█` on a `░` track, in whole cells |
| search hit | `OnColor(SearchHit)` on `SearchHit`, when that background passes the row gate and differs from the cursor bar | reverse; among the hex view's hex digits, bold and underline where reverse also clashes with the cursor bar; the hex view's text column never underlines; there hits keep reverse, and the cursor's position stays clear from the hex column |
| escape in file content (viewer text, file diff) | the escape underlined, in the resolved secondary color | underline |
| removed and added (file diff's left and right sides) | the left side's text in the resolved error color, the right side's in the resolved success color, each with its `<` or `>` marker; a side whose role resolves to no color keeps body text | the markers alone |
| changed byte (hex) | `OnColor(ChangedByte)` on `ChangedByte`, when that background passes the row gate, with the `*` marker after the byte (`LocalTerminalSession.Hex.cs:404`) | bold, with the `*` marker; never underlined |
| separator | `GridLine` when it passes the non-text gate, otherwise the resolved secondary color | no attribute |

- **Glyphs follow the tier** (§3.9): `-`, `#` and `-` replace `─`, `█` and `░` in the narrow and ASCII tiers. In painted
  themes, a bar's partial last cell draws an eighth block over the track background; in `ANSI`, bars round to whole cells.
  On the cursor row in `ANSI` and monochrome, bars use `#` on `-`, because reverse video would show `█` as empty and `░` as
  nearly full.
- **Chips are short:** an error chip covers `!` and the message's label (for example `! Refused`), and the message follows in
  body text, wrapping normally. The chip is `OnColor(Error)` on `Error` when that passes the text gate, otherwise reverse.
- **Row renderers draw the glyphs, never a role:** the list-row renderer adds `>`, `*`, the ls -F markers and the row's state
  tag (`[gone]`, `[changed]`, the recovery tags, a Sync row's action), and the message renderer adds `!` to warning and error
  messages, once per message.
- **One rule per title:** a title's own `─` rule replaces a rule drawn directly under the title today, as on the Decision
  page (`LocalTerminalSession.Display.cs:1262`), so no page shows two rules in a row. Rules lower on a page, under a path
  or a summary, stay.

**Pairwise gates.** Resolved roles must also differ from each other, by at least ΔE 0.105, or through a mandated non-color cue:

| Pair | If the colors are too close |
|---|---|
| marked against error | the error takes its chip. Example: Classic Dark's `TextMarked` is 0.017 ΔE from `Error` |
| warning against error | the error takes its chip |
| marked against warning, or against a file-type color | cue: marks keep `*`, warnings their `!` or state tag, and file types their markers |
| warning or error against a file-type color | the file type gives up the color (state before decoration, in the file-type row). Example: Cyberpunk's `Warning` is 0.002 ΔE from `TextArchive` |
| success against marks, warnings or a file-type color | cue: success colors only messages and Checksums MATCH rows, whose words carry the meaning. Example: High Contrast's `Success` equals its mark color |
| compressed or encrypted against a link or another file-type color | cue: links keep `@`, and compressed and encrypted names (NTFS attributes) show the attribute in the long listing and the detail line (High Contrast, Psychedelic and Steampunk use one color for compressed names and links) |
| active against target title | cue: the "ACTIVE" and "TARGET" labels, and the bold active label |
| destructive-page title against an ordinary title | cue: the `!` that the destructive title always carries (High Contrast uses `#FFFF00` for both colors, and Steampunk's are 0.037 apart) |
| `MarkedBackground`, `SearchHit` or `ChangedByte` against the cursor bar | the background is dropped: marks keep their color and `*`, search hits take reverse, and changed bytes keep bold and their `*` |
| search hit against changed byte | the changed byte drops its background and keeps bold and its `*` |

**Combined states.**

- On the cursor bar, every run takes the bar's text color. A mark shows as `*` plus bold, and a file type by its marker.
- A warning or error row under the cursor becomes a bar in the resolved warning or error color (after any nudge), with
  `OnColor` text, when that background reaches 3:1 against the page and differs from the cursor bar by ΔE 0.105. Otherwise
  it keeps the cursor bar, in bold, and its state tag shows the state. `ANSI` and monochrome use the rows of §3.6. Today
  `Program.cs` paints such bars without any gate, and lets Success override as well; Success should not.
- A marked file uses the mark color; its type shows by marker only. A marked row in a warning or error state takes the
  warning or error color, and keeps `*` and its state tag.
- A row in an error state, where the error role resolves to a chip, chips only its state tag and draws the name in body
  text; whole rows are never chips.
- Gate tests cover every role × state combination the renderer can produce: plain, cursor, marked, cursor plus marked,
  cursor plus warning, cursor plus error, and the inactive panel.

**Migrating the 780 `Put` call sites.** First, a default mapping lets every call site keep working. It sets colors only,
except that `Emphasis` keeps today's reverse bar until its call site migrates; other attributes and glyphs come from
explicit roles and the row renderers.

| Today (`FrameTone`, `Emphasis`) | Default role (colors only) | Call sites to migrate explicitly |
|---|---|---|
| Default | body | file names → file-type roles (panels, disk usage) |
| Accent | accent | footers → key chips through one footer helper; page titles → title; panel folder names (`LocalTerminalSession.Display.cs:745`) → the folder role; the column header's refreshing state (`:711-712`) → column header, with the state in words |
| Target | body | the disk-usage scope row (`LocalTerminalSession.DiskUsage.cs:436-437`, dropping its emphasis), an issue's "Path" line (`:491`), and the From, To and Incoming lines of reviews → path and location; the issue title (`:489`) and the issues header (`:499`) → title; Checksums file rows (`LocalTerminalSession.Checksums.cs:218`) → path and location, without emphasis (L-45); the inactive panel's tab header (`LocalTerminalSession.Display.cs:682-683`) → target title; disk-usage folder rows (`LocalTerminalSession.DiskUsage.cs:456`) → the folder role |
| Muted | secondary | dividers and rules → separator; the panel location row (`LocalTerminalSession.Display.cs:685`) → path and location; the column header (`:711-712`) → column header; the Decision page's size and time lines (`:1268`, `:1270`) → body |
| Mark | marked | the Decision page's "Existing" line (`LocalTerminalSession.Display.cs:1269`) → path and location; the marks row (`:336`, `:341`) keeps the mark color, except the TARGET path it shows in single-panel mode (`:335-336`) → path and location |
| Success | success | hex changed bytes (`LocalTerminalSession.Hex.cs:403-406`) → changed byte; Checksums MATCH rows (`LocalTerminalSession.Checksums.cs:233`) → success, without emphasis |
| Warning | warning | refusals and failures → error; the column header's filter state (`LocalTerminalSession.Display.cs:711-712`) → column header, with the mask in words; the titles of the permanent delete (`LocalTerminalSession.Delete.cs:200-201`), the server delete (`LocalTerminalSession.RemoteMutation.cs:142-143`) and the Decision page (`LocalTerminalSession.Display.cs:1261`) → destructive-page title |
| `Emphasis: true` | cursor bar | `PutField` and `PutFormField` → prompt and form field; titles and section headers → title; summary rows → body |

Then each screen moves to explicit roles as it is reworked: titles, headers, prompts, footers, names and errors first.

### 3.4 Computed check against the real palettes

Values come from `palette_math.py` (in the evidence folder), run on `ThemeManager.cs` and reproduced exactly by review
rounds 2 to 25. Values are measured on `Panel`; roles drawn only in the target panel (its title and the inactive cursor)
are measured on that panel's page, `PanelInactive`. **Bold** marks a value below its gate (4.5:1 for text).

| Role (fg / bg) | Classic | Classic Dark | High Contrast | Cyberpunk | Psychedelic | Steampunk | DOS Commander | Terminal |
|---|---|---|---|---|---|---|---|---|
| body `Text` / `Panel` | 17.2 | 12.8 | 21.0 | 15.9 | 15.6 | 14.0 | 10.8 | 9.5 |
| secondary `TextMuted` / `Panel` | 6.5 | 6.5 | 21.0 | 9.0 | 9.1 | 9.9 | 4.6 | 7.4 |
| path and header `HeaderText` / `Panel` | 9.7 | 9.4 | 21.0 | 13.4 | 12.2 | 11.7 | 12.5 | 8.2 |
| desktop cursor `FocusText` / `FocusBackground` | 16.0 | 9.2 | 19.6 | 12.5 | 11.6 | 9.4 | 7.3 | 7.8 |
| marked `TextMarked` / `Panel` | 6.5 | 5.7 | 15.3 | 17.8 | 6.1 | 6.7 | 12.5 | 11.5 |
| key `KeyBarKey` / `KeyBarBackground` | 5.1 | 7.0 | 19.6 | 11.8 | 13.3 | 8.9 | 21.0 | 4.8 |
| label `KeyBarLabel` / `KeyBarBackground` | 14.2 | 13.2 | 21.0 | 15.6 | 17.0 | 13.8 | 7.3 | 9.7 |
| error `Error` / `Panel` | 5.7 | 5.6 | 6.1 | 7.5 | 6.0 | 4.6 | **4.2** | 7.5 |
| folder `TextDirectory` / `Panel` | 17.2 | 12.8 | 21.0 | 13.5 | 12.2 | 9.0 | 13.3 | 7.6 |
| archive `TextArchive` / `Panel` | 7.5 | 8.1 | 21.0 | 11.6 | 8.6 | 6.4 | 5.1 | 8.7 |

The next table checks whether a state is visible at all. **Bold** marks a value that fails the applied gate (§3.3): a cursor
background below 3:1 against the page, or a text distance below 0.105 (marks) or 0.084 (folders).

| Check | Classic | Classic Dark | High Contrast | Cyberpunk | Psychedelic | Steampunk | DOS Commander | Terminal |
|---|---|---|---|---|---|---|---|---|
| `FocusBackground` vs page | **1.31** | **1.70** | **1.00** | **1.45** | **1.52** | **1.69** | 4.64 | **1.50** |
| marked text vs body text (ΔE) | 0.35 | 0.28 | 0.32 | **0.04** | 0.32 | 0.25 | 0.23 | **0.06** |
| folder text vs body text (ΔE) | **0.00** | **0.00** | **0.00** | 0.12 | 0.17 | 0.16 | 0.16 | **0.08** |

How the §3.3 candidates resolve under the applied gates:

| Role | Classic | Classic Dark | High Contrast | Cyberpunk | Psychedelic | Steampunk | DOS Commander | Terminal |
|---|---|---|---|---|---|---|---|---|
| cursor bar | `FocusBorder` | `FocusBorder` | `FocusBorder` | `FocusBorder` | `FocusBorder` | `FocusBorder` | `FocusBackground` | `ActiveAccent` |
| target title label | `Text` | `TargetAccent` | `TargetAccent` | `TargetAccent` | `TargetAccent` | `TargetAccent` | `TargetAccent` | `TargetAccent` |
| secondary | `TextMuted` | `TextMuted` | `TextDim` | `TextMuted` | `TextMuted` | `TextMuted` | `TextMuted` | `TextDim` |
| path and location | `HeaderText` | `Text` | `Text` | `Text` | `Text` | `Text` | `HeaderText` | `Text` |
| marked | `TextMarked` | `TextMarked` | `TextMarked` | `TextMarked` on `MarkedBackground` | `TextMarked` | `TextMarked` | `TextMarked` | `Warning`, nudged |
| warning | `Warning` | `Warning` | `Warning` | `Warning` | `Warning` | `Warning` | `Warning` | nudged |
| error | chip | chip | text | text | chip | chip | chip | text, nudged |
| success | `Success` | `Success` | `Success` | `Success` | `Success` | `Success` | `Success` | nudged |
| folders and links | marker; links `TextLink` | marker; links `TextLink` | marker; links `TextLink` | color | color | marker; links color | color | nudged |
| archives and programs | archives plain; programs color | archives plain; programs color | marker | archives plain; programs color | archives plain; programs color | archives plain; programs color | color | marker |
| warning row under the cursor | `Warning` bar | `Warning` bar | cursor bar | `Warning` bar | `Warning` bar | cursor bar | `Warning` bar | nudged `Warning` bar |
| error row under the cursor | `Error` bar | `Error` bar | `Error` bar | `Error` bar | `Error` bar | `Error` bar | `Error` bar | cursor bar |
| inactive `>` marker | `TextMuted` | `FocusInactiveBorder` | `FocusInactiveBorder` | `FocusInactiveBorder` | `TextMuted` | `TextMuted` | `TextMuted` | `FocusInactiveBorder` |
| separator | `TextMuted` | `TextMuted` | `GridLine` | `TextMuted` | `TextMuted` | `TextMuted` | `GridLine` | `TextDim` |

**Next-release contrast addendum, 17 December 2026:** N's editable-palette audit raised `FocusInactiveBorder` in Classic, Classic Dark, Psychedelic, Steampunk and DOS Commander so the desktop outline reaches 3:1 on both panel pages. The shared terminal tokens mirror those values. In the current next-release source, the inactive `>` marker resolves to `FocusInactiveBorder` in all eight palettes; the `TextMuted` fallbacks and 2.40–2.72:1 measurements below describe the original 7 December tokens. The other role-resolution rows are unchanged.

- **Cursor bar:** only DOS Commander's `FocusBackground` reaches 3:1 (4.64:1). Terminal takes the desktop's own reverse-video
  file cursor (`Window` on `ActiveAccent`, 6.64:1), and the other six take `FocusBorder` (5.23–19.56:1). The status line and
  prompts stay at 1.00–1.17:1 against the page, and marked rows at 1.61:1 at most (Cyberpunk).
- **Target title:** on its `PanelInactive` page, Classic's `TargetAccent` reaches only 3.69:1, so its label is `Text`; its
  rule keeps `TargetAccent`.
- **Secondary text:** the narrowest pass is Steampunk's `TextMuted` (ΔE 0.107). High Contrast's `TextMuted` is identical to
  `Text`, and Terminal's is 0.076 away (1.29:1), so both take `TextDim` (ΔE 0.142 and 0.154).
- **Path and location:** `HeaderText` is 0.000–0.098 ΔE (1.00–1.37:1) from `Text` in six themes, Terminal at 0.043, so those
  themes draw it in plain `Text`, which its row identifies.
- **Marks:** Cyberpunk is the only theme whose `MarkedBackground` passes the row gate (1.61:1), so its marks are
  `TextMarked` on that row background; on its own, its `TextMarked` (chroma 0.015) has no hue to nudge. Terminal's
  `TextMarked` (chroma 0.002) cannot be nudged either, so it takes `Warning` nudged to `#DABB74` (ΔE 0.106 from `Text`,
  8.31:1). That is also its warning color, so `*` and the warning's `!` or state tag tell them apart.
- **Errors** take the chip where the mark color is within 0.105 of `Error` (Classic 0.034, Classic Dark 0.017, Psychedelic
  0.034, Steampunk 0.097) or where `Error` fails the text gate (DOS Commander, 4.2:1). Terminal's error is nudged from
  `#E1A6A9` to `#E8A2A6` (ΔE 0.107 from `Text`, 0.108 from its marks).
- **File types:** a file-type color within 0.105 ΔE of the resolved warning color gives way (state before decoration).
  Archives lose their amber in Classic (0.087), Classic Dark (0.034), Cyberpunk (0.002), Psychedelic (0.000) and Steampunk
  (0.068), and show by their extension; Classic Dark's `FolderIcon` (0.018) and Steampunk's folder colors (`TextDirectory`
  0.037) give way too, as do Terminal's encrypted names (0.071). In Classic, Classic Dark and High Contrast, `TextDirectory`
  equals `Text`. So folders show by `/` and bold in Classic, Classic Dark, High Contrast and Steampunk. Terminal's folders
  and links are nudged from `#9ABBD0` to `#95BCD4`. High Contrast's and Terminal's archives and programs have no hue to
  nudge, so programs show by `*` and archives by their extension.
- **Hex view:** search hits and changed bytes are within 0.105 of each other in Classic (0.076), Classic Dark (0.039),
  Cyberpunk (0.046) and Steampunk (0.036), so changed bytes drop their background there and keep bold and their `*`. In Terminal, the search hit is
  0.066 from the cursor bar and its reverse fallback (`Text`) 0.1047, so hits are bold and underlined; the changed byte
  (0.094) drops its background too.
- **Success** passes as it is in seven themes; Terminal's is nudged to `#8FD09A`, 0.102 ΔE from its warning color, so
  the success cue (words, never rows) keeps them apart.
- **Search hits and changed bytes on the page:** Classic's `SearchHit` (`#FFF3A0`) is only 1.13:1 against its page and its
  `ChangedByte` 1.35:1, so there search hits take reverse and changed bytes bold with `*`; the other themes pass
  (1.67:1 and above).
- **Warning and error rows under the cursor:** Terminal's nudged warning (`#DABB74`) makes a warning bar, but its nudged
  error is 0.104 from the cursor bar, so error rows keep the cursor bar there.
- **The inactive `>` marker in `FocusInactiveBorder`**, measured on `PanelInactive`, reaches only 2.40–2.72:1 in Classic,
  Psychedelic, Steampunk and DOS Commander, hence the `TextMuted` fallback there.
- **Both panel pages:** requiring a candidate to pass on `Panel` and on `PanelInactive` changes no outcome. Only
  Terminal's `MarkedBackground` differs between them (1.34:1 and 1.38:1), and it fails on `Panel`.
- **Status and prompt rows:** gating there on `StatusBackground` changes two outcomes, on those rows only: Classic's
  warning (`#9D5D00`, 4.49:1 on `#EDEDED`) takes bold, and Steampunk's error (`#E0573A`, 4.49:1 on `#251B14`) takes the
  chip.
- **Key chips:** the table measures `KeyBarKey` on `KeyBarBackground`; Terminal's flat-chrome chip, `Window` on
  `KeyBarKey`, is 4.78:1.
- **Cursor plus mark:** on the resolved cursor bar, `TextMarked` would reach only 1.06–2.69:1, which is why every run on the
  bar takes the bar's text color.

### 3.5 Color depth

**Detection**, first match wins:

1. `--colors=none|16|256|truecolor` or `FILECAT_COLORS`: an explicit choice wins, as no-color.org advises.
2. `NO_COLOR` set (non-empty): monochrome.
3. `FORCE_COLOR` or `CLICOLOR_FORCE` set to anything but an empty value, `0` or `false`: shown in Key capture. It cannot
   change the result, because every later step gives at least 16 colors. An empty value counts as unset, as
   force-color.org says; `0` and `false` count as unset too, where tools disagree (Node and chalk turn color off, pytest and
   rich force it on).
4. `COLORTERM=truecolor` or `24bit`: truecolor. Inside tmux or GNU screen (`TMUX` or `STY` set, or a `TERM` starting with
   `screen` or `tmux`) this variable may be inherited, so it is skipped there; GNU screen before 5.0 has no 24-bit SGR at all.
5. `WT_SESSION` set, outside tmux and GNU screen: truecolor. Terminals launched from a Windows Terminal shell inherit this variable, so
   step 1 can override it.
6. `SSH_CONNECTION`, `SSH_CLIENT` or `SSH_TTY` set: skip step 7, because the client terminal is unknown.
7. A Windows console that accepts VT processing (required already by `WindowsConsole.SupportsVirtualTerminal`), on
   Windows 10 1703 (build 15063) or later: truecolor. Older consoles accept VT processing without 24-bit color (Windows
   Server 2016, which the installer accepts, is build 14393), so they go on to the next steps.
8. terminfo `RGB` or `Tc` (inside tmux: `tmux display -p '#{client_termfeatures}'` lists `RGB`, tmux 3.2 and later), or a
   `TERM` ending in `-direct`: truecolor.
9. `TERM` ending in `-256color`: 256 colors.
10. Optional: an XTGETTCAP query for `RGB` (§3.9). It runs when steps 4–9 found less than truecolor, never inside GNU
    screen, and it never overrides steps 1 and 2. An answer that reports `RGB` upgrades 16 or 256 colors to truecolor when
    it arrives, with one redraw. It matters most over SSH with `TERM=xterm-256color`.
11. Otherwise: 16 colors.

`TERM=dumb` does not appear in this ladder: the Linux and macOS entry points already refuse an unset or dumb `TERM`. Key
capture reports the detected depth and the step that decided it.

**At each depth:**

- **Truecolor:** the gates of §3.3 apply.
- **256 colors:** quantize each resolved color to indices 16–255 (0–15 belong to the user's palette), choosing the nearest
  color in OKLab, and run the gates again on the quantized colors. A role that fails after quantization takes its next
  §3.3 candidate, then the painted final fallback: the theme's quantized `Text` on its quantized page, plus the role's
  attributes and glyph. It never uses indices 0–15 or SGR 39/49. The cube has no dark tints, so dark tinted pages turn gray:
  Cyberpunk's `#0A1812` becomes `#121212`, and Psychedelic's `#1F1235` and Steampunk's `#221912` become `#1C1C1C`.
  Terminal.Gui 2.6 writes only 16 colors and truecolor (§3.13), so this tier needs an output path of FileCat's own that
  writes `38;5;n`. Until that exists, a 256-color terminal gets the 16-color ANSI tables.
- **16 colors:** contrast cannot be computed without the user's palette, because indices 0–15 are user-defined. At 16
  colors every theme uses the ANSI table chosen by the terminal's background (§3.6); the theme's own `IsDark` never
  chooses it.
  - The tables are checked against reference palettes in two classes. **Dark:** Campbell, legacy conhost, Solarized Dark,
    Nord, and xterm in reverse video. **Light:** xterm's default (black on white) and Solarized Light.
  - **Criterion:** a colored text role must reach 3:1 against the reference background and be at least 0.105 ΔE from that
    palette's default foreground. A role that fails on any palette of its class falls back to the default foreground plus
    an attribute. The criterion never asks more than the palette's own default foreground reaches (on Solarized Light that
    is 4.13:1).
  - No meaningful content may depend on indices 0 or 8 as a foreground on a dark background, or 7 or 15 on a light one.
- **Monochrome (`NO_COLOR`):** the theme layer adds no color, and every role takes its attribute fallback from §3.3, the
  same on any background. FileCat skips the OSC 11 query, as today. Snapshots change only where a listed finding changes
  text or attributes; for example, with M-37 titles become labels with a rule instead of reverse bars.

### 3.6 The ANSI theme

`ANSI` is the default theme, and the replacement for today's 16-color mapping (M-45). It uses only the terminal's own
colors and attributes, so the user's scheme applies (Campbell, Solarized, Gruvbox, Dracula, Nord…).

**Dark or light table.** The table follows the terminal's background: the OSC 11 reply, then `COLORFGBG`, else dark.
FileCat asks OSC 11 at startup (§3.9); a reply after the first frame switches the table and redraws once. Today the order
is reversed: `COLORFGBG` wins when set, and OSC 11 is asked only without it (`Program.cs:317-321`).

**No bold on colors.** Colored roles never add bold. xterm (`boldColors`), Windows Terminal (`intenseTextStyle` "bright")
and conhost draw bold text in colors 1–7 with the bright index, and several schemes keep body-text grays there: Solarized
Dark's bright yellow is `#657B83`, 3.37:1 and ΔE 0.086 from its foreground, and Solarized Light's bright blue is 2.93:1 and
ΔE 0.086. That per-index check is what keeps such grays out: a bright index is a candidate against the reference
palettes only where it passes on every palette of its class, as bright red does on all of them, and a measured palette
makes every bright index a candidate (below).

**Computed candidates.** A colored candidate is used only when it passes the 16-color criterion (§3.5) on every reference
palette of its class; otherwise the role takes its fallback. `palette_math.py` gives:

- **Dark class:** yellow (marks, warnings) and green (success) pass on all five palettes; the narrowest are yellow on Nord
  (ΔE 0.115) and green on legacy conhost (4.09:1). Red fails on legacy conhost (1.92:1), but bright red passes on all five
  (3.05–5.25:1) and stays at least ΔE 0.146 from yellow (on Solarized Dark), so dark-table errors are bright red, with
  the reverse chip as their fallback. Blue fails on Campbell (2.38:1), legacy conhost and xterm in reverse video; magenta fails on
  Campbell and legacy conhost; cyan fails only on Solarized Dark, where it is 0.084 from the foreground.
- **Light class:** blue (folders), magenta (marks) and red (errors) pass on both palettes; the narrowest are blue (3.41:1)
  and magenta (4.21:1) on Solarized Light. Magenta keeps marks apart from the blue that `LS_COLORS` gives folders.
  Yellow, green and cyan fail on both (1.70–2.98:1), so warnings and success take their fallbacks.
- **Measured palettes:** where the terminal answers OSC 4 queries for indices 1–6, 8 and 9–14 (a Check per terminal),
  each candidate is checked against the reported palette instead of every reference palette, and the bright indices
  become candidates too; colored roles still never add bold. So a palette where blue or bright blue reads well shows
  blue folders in the dark table as well, as today's Campbell look does with bright blue (4.95:1). Whether Windows
  Terminal answers OSC 4 through ConPTY is a Check. Without an answer, folders there keep today's bright blue (index
  12), without bold: under its default `intenseTextStyle` (`bright`), bold shows only as a brighter color, which
  default-colored text does not get (Check), so bold alone would leave folders only their `/`; its default scheme,
  Campbell, shows bright blue at 4.95:1, and a scheme where index 12 is the body text (Solarized Dark) leaves folders
  their `/`, as bold would. Windows Terminal reached through Windows' default-terminal setting sets no `WT_SESSION`, so
  a ConPTY host without `TERM_PROGRAM`, whose console window is not visible (§3.9), outside an SSH session (Windows
  OpenSSH runs its sessions in a pseudo console too, so `SSH_CONNECTION`, `SSH_CLIENT` or `SSH_TTY` rules it out),
  counts as Windows Terminal for this rule and for the glyph tiers of §3.9 (a Check). In a local conhost session (as
  §3.9 defines it), which likely answers no OSC 4 (Check), FileCat reads the console's own 16-color table instead
  (`GetConsoleScreenBufferInfoEx`, its `ColorTable`). That table is in console attribute order (index 1 is blue, 3 cyan,
  4 red and 6 yellow), so FileCat maps it to ANSI order. A default Windows 11 console (Campbell) then keeps bright blue
  folders.

  With a measured palette, each colored role tries its indices in order, the normal index before its bright twin:
  folders 4, then 12; marks 3, then 11 (dark table) or 5, then 13 (light table); warnings 3, then 11; errors 1, then 9;
  success 2, then 10. The first that passes the 16-color criterion on the measured palette and the pairwise gates of §3.3
  is used. When none passes, the role takes its non-color fallback (§3.3), even where the table below names a color,
  because the measurement has shown that color to fail. So a measured palette can give dark-table errors plain red
  where it passes, and light-table warnings yellow text instead of bold.

  Bright black (index 8) is a candidate for two roles only: separators, where it passes the non-text gate (3:1), and
  secondary text, where it also passes the text gate and the secondary gate. On Campbell (`#767676`, 4.31:1) it gives
  the separators back today's gray, while secondary text keeps the default foreground.

| Role | Dark table | Light table |
|---|---|---|
| page, body | default background and foreground | the same |
| secondary | no attribute (the default foreground); bright black (index 8) where a measured palette passes it | the same |
| path and location | no attribute: its row identifies it, and bold there would stack with the bold title above and the bold folders below | the same |
| column header | underlined | the same |
| title, active panel | bold label, then a `─` rule across the row | the same |
| title, target panel | plain label, then a `─` rule across the row | the same |
| title, destructive page | the label in bright red (index 9) with `!`, then a `─` rule | the label in red (index 1) with `!`, then a `─` rule |
| cursor bar | reverse and bold | the same |
| marked | yellow (index 3), with `*` | magenta (index 5), with `*` |
| folders | bold; or, without bold, blue (index 4) or bright blue (index 12) where an OSC 4 reply shows that it passes, and bright blue in Windows Terminal without a reply | blue (index 4), without bold |
| accents | bold | the same |
| other file types | `LS_COLORS` when set (§3.8), otherwise the ls -F markers | the same |
| warning | yellow (index 3), with `!` or its state tag | bold, with `!` or its state tag |
| error | bright red (index 9), with `!` or its state tag; the reverse chip where a measured palette fails it | red (index 1), with `!` or its state tag |
| warning row under the cursor | reverse in yellow (index 3) | reverse and bold, with its state tag |
| error row under the cursor | reverse and bold, with its state tag | reverse in red (index 1) |
| success | green (index 2) | default foreground |
| key chip | the key in reverse, the label in the default foreground | the same |
| status line | default colors, no attribute | the same |
| separator | the default foreground; bright black (index 8) where a measured palette passes it | the same |
| prompt | bold label; selection in reverse (the terminal's own cursor shows the insertion point) | the same |
| search hit; changed byte | reverse; bold, with the `*` marker | the same |
| escape in file content | underlined | the same |
| removed and added (file diff) | the error and success entries of this table, as text, with `<` and `>` | the same |
| bars | `█` on a `░` track, in whole cells | the same |

- Glyphs follow the tier (§3.9): `-` for the rule, and `#` on `-` for bars, in the narrow and ASCII tiers. On the cursor
  row, bars use `#` on `-` in every tier (§3.3).
- Faint (SGR 2) is not used: VTE, Windows Terminal and kitty draw it as a blend toward the background, and a 50% blend
  reaches only 2.21:1 on Solarized Dark and 1.88:1 on Solarized Light. Secondary text therefore looks like body text in
  `ANSI`; it carries no state.
- Marks and warnings share yellow in the dark table, so `*` and the warning's `!` or state tag keep them apart, as the
  pairwise gates require.
- Bold is never a role's only cue: folders keep `/`, titles their rule, paths their position or label, headings their
  capitals, and marks `*`. **Check:** Windows Terminal's default `intenseTextStyle` ("bright") draws no bold font and
  brightens only some default foregrounds, so bold may not show at all there. The same Check covers the bold that painted
  themes keep, whose 24-bit colors cannot be brightened: the active panel's title label, folders in Classic, Classic
  Dark, High Contrast and Steampunk, and Classic's warning on the status row.
- `ANSI` writes only 16-color codes, at every depth, truecolor included (§3.13).

### 3.7 Theme choice, defaults and persistence

**Names.** Themes use stable IDs (`ANSI`, `Classic`, `ClassicDark`, `HighContrast`, `Cyberpunk`, `Psychedelic`, `Steampunk`,
`DosCommander`, `Terminal`, `System`), matched case-insensitively. Display names are accepted as aliases. An unknown name
prints a one-line warning and uses the default.

**Precedence**, first match wins:

1. `--theme NAME`
2. `FILECAT_THEME`
3. the terminal theme file, `terminal-theme.json` beside `terminal-keys.json`
4. the default, `ANSI`

**The theme file** stores the chosen ID, the option `"followDesktop": true|false`, `"lsColors": "auto"|"off"` (§3.8) and user
themes (§3.10). It never writes the desktop's `AppSettings.Theme`: the terminal keeps its settings apart from the desktop's
presentation settings. When `followDesktop` is true it wins over the file's chosen ID, and the terminal reads the desktop's
theme at start.

**`System`** picks High Contrast when the operating system's high-contrast mode is on, in a local session. Otherwise it
picks Classic or Classic Dark from OSC 11, then `COLORFGBG`, then, in a local session only, the desktop's resolved light
or dark choice, read through the resolver of §3.2; else Classic Dark. The resolver runs in the background with a
one-second limit (on Linux it may start `gsettings`), so it never delays the first frame, and a late answer applies with
one redraw. A local session is one without `SSH_CONNECTION`, `SSH_CLIENT` or `SSH_TTY`. (The desktop's own System follows the OS, which says nothing about an SSH session or a light
terminal profile on a dark OS.)

**The picker** is reached from the Actions menu ("Theme…") or `T` in Help. It previews the panels, a review and the
disk-usage bars live, applies without restarting, and saves to the theme file. Choosing a theme there turns `followDesktop`
off. When `--theme` or `FILECAT_THEME` decides the theme, the picker says so; the saved choice applies once neither is set.
At 16 colors, where every theme uses the ANSI tables, the picker says so and previews that look.

**The terminal's own cursor and padding** keep the profile's colors, because FileCat never changes the terminal's palette.
Windows Terminal's default white bar cursor is invisible on Classic's white page, so painted themes also draw the insertion
point as an accent-colored cell (§3.3), and the real cursor stays on that cell for screen readers.

### 3.8 `LS_COLORS`

- **Parsing:** read the SGR subset only (0, 1, 2, 3, 4, 5, 7, 22–27, 30–37, 39, 40–47, 49, 90–97, 100–107, `38;5;n`,
  `48;5;n`, `38;2;r;g;b` and `48;2;r;g;b`). Never emit the raw value.
- **The user's own choice:** `LS_COLORS` is shown as the user's `ls` shows it, foreground colors, bold and italic included,
  so the 16-color criterion and the no-bold rule of §3.6 do not apply to it. One safety rule does: backgrounds are dropped
  and the foreground kept, but a foreground in index 0 or 8 (30, 90, `38;5;0`, `38;5;8`) on a dark terminal, or 7 or 15
  (37, 97, `38;5;7`, `38;5;15`) on a light one, becomes the default foreground. Otherwise the GNU defaults `tw=30;42` and
  `sg=30;43` would draw black on a dark terminal, and `su=37;41` and `st=37;44` white on a light one; `or=40;31;01` keeps
  its red only where red passes the next rule. Two more rules follow from what `ANSI` can write:
  - An entry whose background was dropped no longer shows what the user chose, so its foreground must pass the §3.5
    criterion for the terminal's class, or the measured OSC 4 palette; otherwise the file takes its type's role (folders:
    bold and `/`). GNU's `ow=34;42` would otherwise leave every folder under WSL's `/mnt/c` in plain blue, 2.38:1 on
    Campbell.
  - `ANSI` writes only 16-color codes (§3.13), so an entry with a color outside indices 0–15 (`38;5;n` with n of 16 or
    more, or `38;2`) keeps its bold and takes its type's role for the color. Terminal.Gui would otherwise map it to the
    nearest of its own 16 reference colors, which turns dark grays into index 0 or 8. This is a known limit: `ANSI` shows
    only the bold of 24-bit and 256-color `LS_COLORS`, such as vivid's; a painted theme shows their colors.
- **Ignored attributes:** backgrounds, faint, underline, reverse and blink. They would read as the cursor bar or a chip,
  faint is unreadable on some palettes (§3.6), and an underline hides `_`.
- **Keys:** `di ln or mi ex pi so bd cd su sg tw ow st fi no`, plus `*.ext` and `*name`. Type keys win over extensions,
  except that `fi` yields to `*.ext`, as in GNU ls. Extensions match letter case as GNU ls does: without case where
  `LS_COLORS` lists no two extensions that differ only in case, as coreutils 9.2 and later likely do (Check), otherwise
  exactly. `ln=target` colors a link as its target. With `di` set, its color and
  bold define folders; without it, folders follow §3.6.
- **Values:** `"lsColors": "auto"` (the default) or `"off"`. `"auto"` applies `LS_COLORS` in the ANSI theme. In painted themes
  only entries with a known color can be gated: `38;2;r;g;b`, and `38;5;n` with n of 16 or more. Such an entry applies when it
  passes the text gate and the file-type gate against the theme's page (`38;5;21`, pure blue, reaches only 1.55:1 on DOS
  Commander's `#0000AA`), and yields like any file-type color when it comes within ΔE 0.105 of the warning or error
  color (§3.3). Entries in indices 0–15 (30–37, 90–97, `38;5;0`–`15`) have unknown colors: their color and bold
  come from the theme's role for the file's type.
- **BSD and macOS:** `LSCOLORS` is a different format (eleven letter pairs for fixed file types); read it with its own parser,
  under the same rules, when `CLICOLOR` is set.
- **Precedence:** `NO_COLOR` turns it off.

### 3.9 Glyph tiers

| Tier | Glyphs | Chosen when |
|---|---|---|
| full | box drawing, eighth blocks `▏▎▍▌▋▊▉█`, the light shade `░`, arrows `↑↓→`, `…` | UTF-8, in a host whose default fonts have them: Windows Terminal, VTE terminals, Konsole, kitty, WezTerm, foot, Alacritty, iTerm2, macOS Terminal and the VS Code terminal (`TERM_PROGRAM=vscode`) |
| safe | the full block and shades `█▓▒░` instead of eighth blocks; light box lines, also for the heavy `┃` and `━`; and the WGL4 glyphs that conhost's fonts carry: arrows `↑↓←→`, `▲▼`, `…`, `·`, `•`, `×` and `≈`; every other interface glyph outside WGL4 (`↻`, `⋮`, `↳`) takes its ASCII replacement, and on the Linux console, whose default font lacks `…` and `×`, so do those (Check) | UTF-8 elsewhere: conhost, the Linux console (`TERM=linux`) and unknown hosts |
| narrow | ASCII for structure (`\|`, `-`, `#`, `>`, and the cut mark `..` of M-67 for `…`); names as in M-66 | the terminal draws East Asian Ambiguous characters wide |
| ASCII | today's set | a non-UTF-8 locale, or `LANG` unset (unless overridden) |

- **Every start.** FileCat's screen starts again after every shell or editor handoff and every screen restart
  (`Program.cs:162-187`), each time with a new Terminal.Gui application that sends its own startup queries again, and it
  resumes after a suspend. In this section, startup means every start and every resume: FileCat sends its modes again
  (`CSI 8 l`, `CSI ? 2027 h` where the terminal supports it, and `CSI ? 7 l`), and the reply guard below covers whatever
  Terminal.Gui asks each time. FileCat sends its own queries once, at the first start that gets as far as sending them,
  and reuses their answers after a handoff, a restart or a resume, so a return from the shell neither flashes the dark
  table on a light terminal nor queries again; a color scheme changed meanwhile applies at FileCat's next start. Before a
  handoff, a suspend or exit, FileCat waits until no query is outstanding, Terminal.Gui's (`IsExpecting`) or its own, at
  most until their deadlines, so no reply reaches the shell, the editor or the parent shell. During that wait FileCat
  drops every key but Esc, which cancels the handoff or suspend, and the status line says "Waiting for the terminal's
  replies; keys typed now are dropped".
- **Startup queries.** Terminal.Gui's request scheduler (`QueueAnsiRequest`) holds back a request while an outstanding one
  shares its terminator (and either value is empty or both match), sends each terminator and value pair at most once per
  100 ms, drops an unanswered request after 1 s, and matches a reply to a request by the reply's leading number. FileCat's
  full-screen application has no Terminal.Gui startup gate (Terminal.Gui creates one only for inline applications).
  Terminal.Gui itself sends CSI 6n, and OSC 10/11 when its own detection finds 256 colors or truecolor (§3.13). So FileCat:
  - right after `Init`, before the first frame, writes `CSI 8 l` and `CSI ? 7 l`, preceded at the first start by
    `CSI ? 7 $ p`, whose answer decides how autowrap is restored. That reply does not end in `R` or `c`, so
    Terminal.Gui's outstanding cursor-position and DA1 requests cannot take it;
  - once those requests are answered or dropped, writes raw (`IDriver.WriteRaw`), in one write: OSC 10 and OSC 11, OSC 4
    for indices 1–6, 8 and 9–14, the mode-2027 query (`CSI ? 2027 $ p`), XTGETTCAP where §3.5 step 10 asks for it, the
    width probe (below), and last a DA1 query (`CSI c`) as a sentinel. Terminals answer in order, so the sentinel's
    reply shows that every earlier query has been answered or ignored, and the deadlines end there; a lone Esc is then
    held no longer. If Terminal.Gui's own DA1 request went unanswered, its late-reply matching would take the sentinel's
    reply, so FileCat sends no sentinel and keeps the deadlines. Inside every detected multiplexer (tmux, GNU screen,
    Zellij) and on Windows (ConPTY), which answer DA1 themselves, whether that order holds for the queries they pass on
    to the outer terminal is a Check; until it is settled, the sentinel ends nothing there, and each query keeps its
    deadline. Where Terminal.Gui asked OSC 10/11 itself, it consumes one of two identical answers and FileCat reads the
    other; FileCat never uses `IDriver.DefaultAttribute`, which fills an unanswered half with white or black. Under
    `NO_COLOR`, the color queries (OSC 4, 10 and 11, and XTGETTCAP) are not sent; the mode queries, the sentinel and the
    width probe still are;
  - puts the width probe in that write, before the sentinel, when Terminal.Gui's own cursor-position query was answered
    rather than dropped. The probe saves the cursor (`ESC 7`), prints one ambiguous character at row 2, sends `ESC[6n` and
    restores the cursor (`ESC 8`);
    FileCat accepts only a reply for row 2 with column 2 or 3, and afterwards repaints the cells it used (two, when the
    terminal drew the character wide), because Terminal.Gui does not know about them.

  **Reading the replies.** Terminal.Gui swallows a whole reply that nothing expects and reports it through
  `IInputProcessor.AnsiSequenceSwallowed`: an OSC reply at its BEL or ST, a CSI reply at a final byte it knows (DECRPM's `y`
  is one), and a DCS reply in two parts, its body when the ESC of its ST arrives and the `ESC \` about 50 ms later. A request
  that Terminal.Gui has given up on, after 1 s, still swallows a matching late reply, silently. FileCat reads all its answers
  from the event and matches them by prefix; `LegacyKeyPattern` stays for keys only. FileCat writes its raw queries on the
  main-loop thread, between frames, and only after Terminal.Gui's own cursor-position and DA1 requests are answered or
  dropped, because those requests carry no value and would match any reply that ends in `R` or `c`; if Terminal.Gui's
  cursor-position request went unanswered, FileCat skips the width probe. FileCat already reaches the parser
  (`LegacyKeyPattern.cs:80`); it asks the parser which of Terminal.Gui's queries are outstanding
  (`IAnsiResponseParser.IsExpecting`) on each main-loop pass, and keeps its own 2 s clock for each of them, because
  Terminal.Gui stops expecting after 1 s.

  **No reply may look like a key.** A unit test checks every reply FileCat asks for, whole and cut after every byte,
  against FileCat's and Terminal.Gui's key patterns, and a query whose reply could match one is not sent. The two matches
  allowed are the prefixes that the hold rule below covers: a lone ESC, and `ESC P`, which starts XTGETTCAP's reply and
  which Terminal.Gui reads as Alt+Shift+P. That is why the probe uses row 2 (on row 1, `CSI 1;2R` reads as Shift+F3), and
  why FileCat does not query the bidi mode: `LegacyKeyPattern` would read the partial reply `CSI 8 ; 2 $` as Shift+End
  (M-66).

  **Split replies.** About 50 ms after its parser's state changes, Terminal.Gui releases what it holds: ESC with one letter,
  digit, `_` or control becomes an Alt key (so `ESC P` becomes Alt+Shift+P), a lone ESC an Esc key, and any other ESC-led
  fragment is swallowed; what follows, up to the next ESC, is read as typed input. So, while any startup query is
  outstanding, FileCat's own or one of Terminal.Gui's (§3.13), FileCat reads input events as one byte stream (a key as its
  text, an Esc key as ESC, an Alt key as ESC and its character, a swallowed fragment as its text) and parses that stream
  against the replies still expected:
  - **the hold rule:** a lone Esc or Alt+Shift+P key is held until the next event or the last outstanding deadline. A held
    key or a swallowed fragment whose stream starts an expected reply begins a reply in progress; otherwise the held key is
    delivered, then the new event;
  - while a reply is in progress, events are dropped as long as they fit the rest of that reply, wherever it was split,
    its terminator included: an ESC from a released Esc key followed by a typed `\` ends an OSC or DCS reply. The reply ends
    when its own terminator has been read (BEL or ST for OSC, ST for DCS, a final byte after the parameters for CSI), and
    the first event that does not fit is delivered;
  - an answer is whole only when it arrived as whole swallowed parts, such as a DCS body followed directly by its `ESC \`.
    Any other answer is discarded, and the environment's guess stays.

  The guard lasts until each query's 2 s deadline, or until the sentinel's reply shows that nothing earlier is still
  coming, and within it no byte of a reply acts as a key. A key that cannot be part of an expected reply acts at once,
  except a held lone Esc or Alt+Shift+P. Three residual risks remain, all at a start or resume only:
  - a reply whose tail arrives after its deadline reaches FileCat as typed input, as Terminal.Gui's own startup replies can
    today, or the shell, editor or parent shell of a handoff, suspend or exit that began after that deadline;
  - a key the user types during a reply in progress is dropped if it fits that reply, and a typed terminator (`R`, `y`, or
    Ctrl+G, which is BEL) ends the reply early, so its real tail then arrives as typed input;
  - a key typed within about 50 ms after a whole DCS reply is swallowed together with its `ESC \`.

  Tests split every reply type at every offset, the terminator's `ESC` and `\` included, with gaps of 100, 300 and 1,500 ms.

  **Nothing waits for a reply.** The first frame uses what the environment says (`COLORFGBG`, one cell per ambiguous
  character, the reference palettes), and each answer that changes an outcome applies when it arrives, with one full
  repaint that rewrites every row, so rows drawn before the answer leave nothing behind; on a light terminal without
  `COLORFGBG`, frames before the OSC 11 answer may therefore use the dark table. A reply that arrives
  more than 2 s after its own query is dropped. On row 1, a cursor-position reply (`CSI 1;2R` or `CSI 1;3R`) would read as
  Shift+F3 or Alt+F3, which is why the probe uses row 2.
- **Why the probe matters:** most box-drawing and block characters are East Asian Ambiguous (a few, such as `░`, `▐` and
  the quadrants, are not), so the safe tier does not help on a terminal that draws them wide.
- **Names on such a terminal:** Terminal.Gui counts an ambiguous character as one cell (§3.13), so aligned lists show such
  characters escaped, and every other row shows them readable, with room for their second cell (M-66). FileCat's
  own interface glyphs are replaced where they are drawn, never by rewriting finished runs, which would also change names.
  The set is every East Asian Ambiguous glyph FileCat draws: those in `TerminalText.AsciiSymbols` (including
  `┃ ━ — ▲ ▼ ← ≈`), the panel header's `↑` and `↓`, and `· … ─ │ • → – ×`.
- **conhost:** defined as Windows, with neither `WT_SESSION` nor `TERM_PROGRAM` set, and a console window that is visible
  (`IsWindowVisible(GetConsoleWindow())`), which leaves out ConPTY hosts and ConEmu's hidden console (Check). Only
  there does `GetConsoleScreenBufferInfoEx` return the colors the user sees (§3.6).
- **Overrides:** `FILECAT_GLYPHS=full|safe|narrow|ascii` and `FILECAT_CHARSET` (M-75).

### 3.10 User-defined themes

A JSON object in the theme file maps the same token names to colors. The same gates validate it. A failing pair is reported in
Key capture, and falls back to the user theme's own `Text` on its page, plus an attribute. A user theme whose `Text` is
below 4.5:1 but at least 3:1 is used with a warning in Key capture, because its own body text is the user's choice;
Solarized Light's `#657B83` on `#FDF6E3` (4.13:1) is such a theme. Below 3:1 the theme is refused, and `ANSI` is used. This also covers Solarized, Gruvbox and Nord (I-15).

### 3.11 Frame model and tests

- `TerminalFrame.AsMonospaceText` drops attributes, so add `AsAttributedText`, which emits role plus resolved attributes per cell.
- **Snapshot screens:** panels with marks, a prompt over the panels (Location), disk usage, the copy review, Help, the viewer,
  the hex view and Operations.
- **Snapshot matrix** (pruned):
  - every theme at truecolor at 80×24;
  - the two ANSI tables against the reference palettes, plus a light painted theme on a dark palette and a dark one on a
    light palette, at 16 colors;
  - `System` with an OSC 11 reply, with `COLORFGBG` only, and with neither;
  - 256 colors for `Terminal`, `DosCommander`, `HighContrast` and `Psychedelic`, once the 256-color output exists (§3.13);
  - warning and error rows under the cursor, in `ANSI` on a dark and a light palette;
  - the cursor row of disk usage and Operations in `ANSI` and monochrome, with its bar as `#` on `-`;
  - a listing that holds normalization twins, checked in the bytes written to the terminal (M-66);
  - the GNU dircolors defaults in `ANSI`, on a dark and a light palette, with an other-writable, a sticky and a
    sticky other-writable folder (§3.8);
  - a vivid-style `LS_COLORS` with 256-color and 24-bit entries, dark grays included, in `ANSI` (§3.8);
  - `ANSI` at truecolor, which must write only 16-color codes (§3.13);
  - startup in a PTY that answers Terminal.Gui's and FileCat's queries after 0, 150 and 800 ms: tables, tiers and the
    measured palette apply with one full repaint each, and once the OSC 11 answer has been processed on a light terminal
    without `COLORFGBG`, no paint uses the dark table; and with each reply type (OSC 10/11, OSC 4, CPR, DECRPM, DCS)
    split at every offset with gaps of 100, 300 and 1,500 ms: while the answer delay plus the gap stays under the 2 s
    deadline, split answers are discarded, the environment's guesses stay, no byte reads as a key, and a key other than Esc
    or Alt+Shift+P typed 300 ms after the reply ends still acts (the hold rule holds those two while other queries are
    outstanding); past the deadline, the test asserts the residual that §3.9 states. A whole DCS reply, delivered in its
    two swallowed parts, is accepted (§3.9);
  - a shell handoff (Ctrl+O), an editor handoff and a suspend, each followed by a start or resume whose replies arrive
    split as above: the modes are set again, FileCat's own queries are not sent again, and no reply byte acts as a key;
  - Ctrl+O pressed 50 ms after a start whose replies the terminal delays by 300 ms: the handoff waits for them, and a
    recording child process receives none of their bytes;
  - monochrome once;
  - 60×18 for `ANSI` and `Classic`;
  - the narrow tier once.
- **Gate unit tests** cover every theme × depth × role × state, and the nudge.

### 3.12 Acceptance for M-39

1. All eight painted themes pass the gates at truecolor, and at 256 colors once FileCat's own 256-color output exists
   (§3.13), including the pairwise gates. There, no painted-theme cell resolves to the terminal's default colors (SGR 39
   or 49) or, at 256 colors, to indices 0–15. At 16 colors, and at 256 until that output exists, painted themes use the
   ANSI tables, which use the default colors by design.
2. On every list page, the cursor bar is the only full-width background that reaches 3:1 against the page, and titles are
   text-only labels with a rule.
3. No name, path or typed text is underlined.
4. With `LS_COLORS` unset, the ANSI dark and light tables pass the 16-color criterion on every reference palette of their
   class, apart from the Windows Terminal folder rule of §3.6, and no colored role adds bold. At 16 colors every theme uses the table of the terminal's background.
5. Monochrome follows the §3.5 rule.
6. The picker previews and saves to the theme file without touching the desktop's settings. It says when `--theme` or
   `FILECAT_THEME` decides the theme, and choosing a theme turns `followDesktop` off.
7. `--theme` and `FILECAT_THEME` work, and an unknown name falls back with a warning.
8. `System` picks High Contrast when the OS's high-contrast mode is on in a local session; otherwise it follows OSC 11, then
   `COLORFGBG`, then (in a local session) the desktop's resolved choice, else Classic Dark.
   With `followDesktop`, the terminal takes the desktop's theme at start.
9. User themes (§3.10) pass the same gates: a failing pair falls back to the user theme's `Text` and is listed in Key
   capture; a `Text` below 4.5:1 but at least 3:1 is used with a warning, and one below 3:1 refuses the theme with a
   warning, so `ANSI` is used.
10. `LS_COLORS` follows §3.8; the glyph tiers and the startup queries follow §3.9.
11. Windows Terminal and conhost reach truecolor for painted themes, and `ANSI` writes only 16-color codes at every depth
    (M-40).
12. The Terminal.Gui integration follows §3.13.

### 3.13 Terminal.Gui 2.6 integration

The pinned Terminal.Gui 2.6.0 already does part of this work. Its XML documentation, and for the details its compiled code
(read without running it in review round 7), show:

- **Startup queries.** Its startup queries (`AnsiStartupQuery`) are CSI 18t, CSI 6n, CSI ?u, OSC 10/11 and DA1
  (`CSI 0c`), and it exposes the OSC 10/11 answer as `IDriver.DefaultAttribute`. It sends OSC 10/11 only when its own
  detection finds 256 colors or truecolor, and DA1 only outside legacy consoles. CSI 18t goes out only when its size
  detection is set to ANSI queries (the default is polling); its sixel detector sends a second DA1 and, where sixel is
  reported, CSI 16t; its kitty graphics detector sends CSI 14t on kitty and Ghostty, and these detectors' follow-ups may
  send CSI 18t, which also goes out under polling when the platform has no native size query. A full-screen application
  such as FileCat gets no startup gate (Terminal.Gui creates one only for inline applications), so the only DA1 it sends
  is the sixel detector's. `DefaultAttribute` fills an unanswered half with white or black, so FileCat does not use it.
  Its scheduler holds back a request behind an outstanding one with the same terminator, throttles each pair to one per
  100 ms, and matches replies by their leading number; §3.9 plans FileCat's own queries around that. For Terminal.Gui,
  an empty `NO_COLOR` counts as set.
- **Color capability.** Its `TerminalEnvironmentDetector` reads `TERM`, `COLORTERM`, `TERM_PROGRAM`, `WT_SESSION` and
  `NO_COLOR`: no color for `NO_COLOR` or `TERM=dumb`, truecolor for `COLORTERM` or `WT_SESSION`, 16 colors for `TERM=linux`,
  256 colors for a `-256color` `TERM`, and truecolor for any other `TERM`. It forces 16 colors at startup only after its
  no-color and 16-color results. `SetColorCapabilities` exists only on `DriverImpl` and only records the result. The control
  that changes output is `IDriver.Force16Colors`, one switch for all of its color output: when it is false, every color,
  the named 16 included, is written as 24-bit RGB from Terminal.Gui's own fixed table, not the terminal's palette.
  FileCat already sets it (`Program.cs:316`, true unless the painted Terminal theme is drawn). Terminal.Gui writes its own
  value while it builds the driver, inside `Init` (it raises the static `Driver.Force16ColorsChanged` then), so FileCat's
  assignment must come after `Init` returns. FileCat sets it true whenever the frame uses the terminal's palette (`ANSI` at every
  depth, and every theme at 16 colors and at 256 colors until FileCat writes them), and false only for a painted theme at
  truecolor (M-40).
- **Output depth.** Its ANSI output writes 16 colors and truecolor only, although `EscSeqUtils` can build a 256-color
  sequence. The 256-color tier of §3.5 therefore needs an output path of FileCat's own.
- **Width.** It takes character widths from the Wcwidth package (5.0.2, the version FileCat pins too) and has no
  ambiguous-width setting, so FileCat cannot make an
  ambiguous character two cells wide (§3.9, M-66).
- **Normalization.** It normalizes each cell's text to NFC, so names that differ only in normalization look identical on
  screen unless FileCat escapes them (M-66).
- **Control characters.** On output it adds 0x2400 to a lone control character: C0 controls become their control pictures
  (ESC becomes `␛`), DEL and C1 controls become unrelated symbols (DEL `⑿`, CSI 0x9B `⒛`), and a CR LF pair becomes a
  space. Bidi controls pass through (H-13).
- **Replies.** Its parser completes the OSC and CSI replies it asked for. Any other whole reply is swallowed and reported
  through `IInputProcessor.AnsiSequenceSwallowed`, a DCS reply in two parts (its body when the ESC of its ST arrives,
  then `ESC \`). About 50 ms after its parser's state changes it releases what it holds: ESC with one letter, digit, `_`
  or control becomes an Alt key, a lone ESC an Esc key, any other ESC-led fragment is swallowed, and the rest of a split
  reply arrives as typed input; §3.9 guards against all of these within each query's deadline.
- **Keyboard.** Where the terminal answers the kitty keyboard query, it enables the kitty protocol (disambiguated keys, event
  types, alternate keys, all keys as escape codes, associated text) and reports it in `IDriver.KittyKeyboardCapabilities`.
  H-14 reads that to decide which chords can arrive.

## 4. What works well (keep it while redesigning)

**Desktop:**

- **Honest measurements:** on-disk vs file size, unique size, sparse and compressed files, and hard links counted once.
- **Volume capacity** clearly separates the analysis from the filesystem.
- **Fast scanning:** about 16,000 paths in a few seconds, with live chart updates.
- **Navigation:** drill-down with breadcrumbs, Back and Forward.
- **Scan controls:** Pause and Stop appear while scanning.
- **Safe actions:** copy, move and delete go through a separate review that defaults to Keep.
- **The "Candidate recipes"** (Largest files, Largest folders, Unmeasured and unreadable locations) are a good base for
  M-05.

**Terminal:**

- **Writes:** every write is reviewed, and most destructive actions need a typed word (M-44 lists the exceptions).
- **Hostile names are escaped** (`evil\u{1B}[31mred.txt`).
- **Terminal behavior:**
  - `NO_COLOR` and `LANG=C` give clean ASCII;
  - numbers use invariant grouping;
  - a light background is detected through OSC 11;
  - SIGWINCH resizing, suspend with `z`, and an editor or shell handoff that restores the terminal.
- **Panels:** the mouse works on them (click, right-click to mark, wheel), with per-panel tabs, Back and Forward history, and
  marking masks (`+`, `-`, `*`).
- **Discoverability:** the Actions menu, and Key capture with remappable keys (`terminal-keys.json`).
- **Tools:**
  - Find, with results as a panel;
  - Compare and Sync;
  - Checksums with expected-value matching;
  - Bulk rename with a full preview;
  - a hex patch editor with journaled saves;
  - archives and remote folders.
- **Disk usage** already lists unread and boundary items with their full paths, has a reviewed export, and switches measures.

## Appendix A. Earlier IDs

Version 1 and revisions 2 and 3 of this review used different IDs; revisions 5 to 26 keep the IDs of revision 4, and findings added since take the next free number of their severity. A version-1 item that was split appears on the row of each current item it became. This table lets earlier review comments be followed; "merged" means the item was folded into the current one.

| Current | Finding | Revision 3 | Revision 2 | Version 1 |
|---|---|---|---|---|
| C-01 | A finished subfolder compare replaces Help or Quit with the Sync review, so the next Enter starts an unreviewed sync | C-01 | C-01 | H-08 |
| C-02 | Compare and Sync pair names exactly on case- or normalization-insensitive file systems, so Mirror can remove the target's only copy | C-02 | C-02 | H-09 |
| H-01 | The results layout leaves the chart and table only leftovers | H-01 | H-01 | H-01, I-01 |
| H-02 | Chart colors carry almost no information, in every theme and every color mode | H-02 | H-02 | H-03 |
| H-03 | Esc closes the whole window, even while typing in a text box | H-03 | H-03 | H-04 |
| H-04 | Clicking the chart does not move the table selection, so commands act on a different entry | H-04 | H-04 | H-05 |
| H-05 | Every inspection disables the focused list, so keyboard navigation loses focus | H-05 | H-05 | H-06 |
| H-06 | Archive password prompts drop capital letters and ignore Backspace | H-06 | H-06 | H-07 |
| H-07 | Background results are dropped while Help or a remote prompt is open, leaving 27 load sites stuck | H-07 | H-07 | H-10 |
| H-08 | The text viewer and file diff escape file content like names: TAB shows as `\u{9}`, and every `\` is doubled | H-08 | H-08 | H-11 |
| H-09 | A remote-edit Discard that finishes while Help is open leaves a blank page that only F10 leaves | H-09 | H-09 | H-12 |
| H-10 | Help says Replace keeps the old file in the Recycle Bin; on Windows the old file is deleted | H-10 | H-10 | H-13 |
| H-11 | The recovery page says "No interrupted jobs found." while it is still scanning, and after the scan was refused | H-11 | H-11 | H-14 |
| H-12 | Destructive and undo reviews cut paths and names at their end, hiding the part that tells them apart | H-12 | H-12 | M-44 |
| H-13 | File diff prints exception text unescaped, and nothing at the frame level stops control characters | H-13 | H-13 | M-52 |
| H-14 | Terminals' own key bindings swallow FileCat keys on every platform; the advertised Ctrl+Shift+W can close the host pane or a FileCat tab | H-14 | H-14 | — |
| H-15 | Text typed with AltGr may be dropped, and the plain-key fallbacks are not plain on non-US layouts | H-15 | H-15 | — |
| H-16 | Windows ACL rule removal identifies the rule only by number, raw SID and hex mask, so Y can remove a different rule | H-16 | H-16 | M-67 |
| H-17 | On Windows, every path separator is shown as `\\` | H-17 | — | — |
| H-18 | A server question from a background connection takes the screen from any page, and one stray letter trusts a new host key | — | — | — |
| H-19 | Run a command for each item can hand its command the wrong file: cmd.exe garbles quoted names, a name starting with `-` acts as an option, and commands can run outside the item's folder | — | — | — |
| M-01 | No visual hierarchy: every action is an equal gray button, and Analysis actions is an inline row instead of the planned menu | M-01 | M-01 | H-02 |
| M-02 | After scanning one folder, results open at a synthetic "All locations" level whose table has a single row | M-02 | M-02 | M-01 |
| M-03 | Engineering wording on every surface slows reading | M-03 | M-03 | M-02, L-02, L-06 |
| M-04 | The "Partial results" badge shows during every running scan, and on every scope after it | M-04 | M-04 | M-03 |
| M-05 | Coverage details lists counters, but never names what was not read, why, or what to do | M-05 | M-05 | M-04 |
| M-06 | The treemap stops after four levels and skips tiles under about 100×90 px, hiding large deep files | M-06 | M-06 | M-05 |
| M-07 | The table lacks the basics of a disk-usage table | M-07 | M-07 | M-07 |
| M-08 | The chart and the table show different levels, and arrow keys jump the selection to a top-level item | M-08 | M-08 | M-09 |
| M-09 | A setup form comes before any result and speaks implementation | M-09 | M-09 | M-11 |
| M-10 | The sunburst always reserves four rings, so a shallow scope is a small thin donut without labels | M-10 | M-10 | M-06 |
| M-11 | Table columns disappear between about 900 and 1080 px | M-11 | M-11 | M-08 |
| M-12 | Tiles, segments and rows have no context menu | M-12 | M-12 | M-10, I-06 |
| M-13 | A scan shows no progress bar or estimate, and the layout jumps while it runs | M-13 | M-13 | M-12 |
| M-14 | Rescan all drops the panel display filter in the original tab | M-14 | M-14 | M-13 |
| M-15 | The chart/table splitter snaps back on the next refresh | M-15 | M-15 | M-15 |
| M-16 | Save…, Compare…, Open saved…, History… and Export become disabled with no visible reason | M-16 | M-16 | M-16 |
| M-17 | History rows do not say which location was scanned | M-17 | M-17 | M-23 |
| M-18 | Typing a bare drive such as "C:" scans the current folder on C:, not the drive | M-18 | M-18 | M-24 |
| M-19 | The memory table's mark checkboxes have no accessible name, and rows read as bare value lists | M-19 | M-19 | M-25 |
| M-20 | An invalid query leaves "· applying filter" in the headline forever | M-20 | M-20 | M-14 |
| M-21 | Enter in the Save name box cancels the save without a message | M-21 | M-21 | M-17 |
| M-22 | After the Save, Open saved, Compare or Export dialogs close, focus lands on the tab strip | M-22 | M-22 | M-18 |
| M-23 | Indexed tabs ignore most keymap commands | M-23 | M-23 | M-19 |
| M-24 | Enter does not apply an indexed query, and unrelated changes silently apply the typed text | M-24 | M-24 | M-20 |
| M-25 | The indexed coverage chip doubles as the general status line | M-25 | M-25 | M-21 |
| M-26 | History → "Open observations" creates a window FileCat does not track | M-26 | M-26 | M-22 |
| M-27 | Esc discards the finished analysis without asking, even from the issues list | M-27 | M-27 | M-26 |
| M-28 | In deep folders the scope line hides the current folder, its total and the coverage | M-28 | M-28 | M-27 |
| M-29 | Coverage counts are global, but printed on every scope's line | M-29 | M-29 | M-28 |
| M-30 | The hard-link group row always sorts last, while its members show 0 B | M-30 | M-30 | M-29 |
| M-31 | Leaving disk usage leaves its status on the panels, with a wrong hint | M-31 | M-31 | M-30 |
| M-32 | Disk usage re-sorts the scope on every render and was never tried on a large folder | M-32 | M-32 | — |
| M-33 | At 80×24 the dual-panel view shows names only, while 60–79 columns show more | M-33 | M-33 | M-32 |
| M-34 | Marked items show a count, but not their total size | M-34 | M-34 | M-33 |
| M-35 | The viewer does not behave like a pager | M-35 | M-35 | M-35, I-17 |
| M-36 | Prompts have no Tab completion and no history | M-36 | M-36 | M-37 |
| M-37 | The visual hierarchy is flat | M-37 | M-37 | M-39, L-26 |
| M-38 | A compare that finishes while Help is open leaves a stuck "Waiting…" page, and Esc then reports a cancel that did not happen | M-38 | M-38 | M-42 |
| M-39 | The terminal has one fixed look; the desktop has eight themes | M-39 | M-39 | M-53 |
| M-40 | Truecolor is detected only through COLORTERM, so Windows terminals, SSH and tmux usually get 16 colors | M-40 | M-40 | M-54 |
| M-41 | F1 on the Interrupted page resets it | M-41 | M-55 | M-57 |
| M-42 | The copy-cleanup outcome is clipped before its path, erased by the first arrow key, and swallowed under Help | M-42 | M-56 | M-58 |
| M-43 | A background remote question wipes the shared text field and drops pending results | M-43 | M-60 | M-62 |
| M-44 | Destructive confirmations use different words and keys | M-44 | M-41 | M-69, L-38, L-47 |
| M-45 | The 16-color palette, which most terminals get, breaks on common color schemes | M-45 | — | — |
| M-46 | Below 60×18 the whole interface is replaced by a resize notice | M-46 | M-42 | M-31 |
| M-47 | Vi and Emacs navigation keys do not work, and single letters are commands that collide with them | M-47 | M-43 | M-34 |
| M-48 | There is no type-ahead jump in the panels | M-48 | M-44 | M-36 |
| M-49 | Help is a long prose atlas that cannot be searched and always opens at the top | M-49 | M-45 | M-38 |
| M-50 | Ctrl+C copies on the panels but cancels elsewhere, and nothing reaches the real clipboard | M-50 | M-46 | M-40 |
| M-51 | Checksums never compute SHA-384, although SHA-384 values parse | M-51 | M-47 | M-41 |
| M-52 | Past 4 GiB the hex editor and viewer draw the cursor, marks and search hits one cell off | M-52 | M-48 | M-43 |
| M-53 | Archive pages drop problem text after 2–4 wrapped lines without an ellipsis | M-53 | M-49 | M-45 |
| M-54 | Archive Add's REPLACE conflict choice behaves exactly like ASK | M-54 | M-50 | M-46 |
| M-55 | Long working-set names lose the "> " selection marker, so under NO_COLOR the selection is invisible | M-55 | M-51 | M-47 |
| M-56 | Esc in a detail sub-view cancels the whole review on some pages and means "back" on others | M-56 | M-52 | M-48 |
| M-57 | The clipboard hint says Ctrl+V, which Windows terminals turn into a text paste that the panels ignore | M-57 | M-53 | M-49 |
| M-58 | Quit → Stay returns to the panels from most pages, without closing the page it left | M-58 | M-54 | M-56 |
| M-59 | The cleanup confirmation, a destructive page, cannot scroll and inherits the previous page's scroll offset | M-59 | M-57 | M-59 |
| M-60 | The Quit dialog has a dead hint, incomplete reasons, clipped text and a silent F10 | M-60 | M-58 | M-60 |
| M-61 | The Decision page shows line breaks in job messages as a literal `\u{A}` | M-61 | M-59 | M-61 |
| M-62 | A single Ctrl+Q on the host-key trust or password prompt rejects it and opens Quit | M-62 | M-61 | M-63 |
| M-63 | The Registry value edit approval never shows the old data | M-63 | M-62 | M-68 |
| M-64 | Operation details clip the failure counts | M-64 | M-63 | M-70 |
| M-65 | Screen readers and magnifiers cannot follow the focused row: the cursor is parked at (0,0) | M-65 | M-64 | — |
| M-66 | Unicode beyond basic names is unexamined: emoji sequences, right-to-left names, ambiguous-width glyphs, conhost fonts | M-66 | M-65 | — |
| M-67 | Long names are cut at their end with "...", hiding the extension | M-67 | M-66 | — |
| M-68 | The Operations selection is an index, so C or P can act on a different job | L-62 | L-59 | L-65 |
| M-69 | Find results copy the whole result set twice every 150 ms while it grows | M-68 | M-67 | M-50 |
| M-70 | Checksums have no file cap, and every redraw rebuilds all rows under the hashing lock | M-69 | M-68 | M-51 |
| M-71 | Linux ACL: Esc on the rule form while the rule is being prepared leaves the ACL page stuck on "Reading…" | M-70 | M-69 | M-55 |
| M-72 | On a changed host key, Shift+O and Shift+R are typed into the CHANGE field instead of acting | M-71 | M-70 | M-64 |
| M-73 | Remote-edit commit with an unchanged server file: an invisible field takes typing, and Enter is then refused | M-72 | M-71 | M-65 |
| M-74 | Remote-edit failure messages point to the desktop's "File → Edit sessions", and the kept path is clipped | M-73 | M-72 | M-66 |
| M-75 | With LANG unset, names are escaped as ASCII and there is no override | M-74 | M-73 | — |
| L-01 | Two path counts with two meanings | L-01 | L-01 | L-01 |
| L-02 | At 380×430 toolbar buttons are cut in half, and below 640 px the chart controls stay active with no chart | L-02 | L-02 | L-05 |
| L-03 | Raw enum names reach visible text | L-03 | L-03 | L-11 |
| L-04 | Analysis tabs look like hyperlinks and are all named "Analysis N" | L-04 | L-04 | L-03 |
| L-05 | Dialog buttons say "Close coverage details" and "Close capacity" | L-05 | L-05 | L-04 |
| L-06 | The desktop has no default shortcut for Disk usage | L-06 | L-06 | L-07 |
| L-07 | The same things have different names | L-07 | L-07 | L-08 |
| L-08 | Volume capacity's difference sign reads backwards | L-08 | L-08 | L-09 |
| L-09 | "Other small items" shows the generic inspector text, and Mark current members then marks the whole folder | L-09 | L-09 | L-10 |
| L-10 | Units differ between surfaces | L-10 | L-10 | L-12 |
| L-11 | The indexed "Review marked entries" dialog names its page buttons "Previous/Next basket entries" | L-11 | L-11 | L-13 |
| L-12 | Setup messages mislead | L-12 | L-12 | L-14 |
| L-13 | The indexed view says "Applying the query…" for any rebuild | L-13 | L-13 | L-15 |
| L-14 | A long scope heading is cut with no tooltip | L-14 | L-14 | L-16 |
| L-15 | Rescan, Refresh branch and Open recorded result each take two Tab stops | L-15 | L-15 | L-17 |
| L-16 | The comparison query box has a fixed 310 px width | L-16 | L-16 | L-18 |
| L-17 | Copy path, Copy details and Copy summary give no confirmation | L-17 | L-17 | L-19 |
| L-18 | Closing the last tab leaves an empty window | L-18 | L-18 | L-20 |
| L-19 | "Disk usage…" while the window is hidden ignores the current folder | L-19 | L-19 | L-21 |
| L-20 | The same saved item shows local time in one place and UTC in another | L-20 | L-20 | L-22 |
| L-21 | Switching tabs re-projects the whole analysis, and comparison inspection scans snapshots on the UI thread | L-21 | L-21 | L-23 |
| L-22 | The cleanup review shows a static "0 included · N kept" and dead-ends when recycling is unavailable | L-22 | L-22 | I-08 |
| L-23 | Three selection concepts compete: focus, marks and the review basket | L-23 | — | — |
| L-24 | The issue detail says only "could not be listed", with no reason and no next step | L-24 | L-23 | L-28 |
| L-25 | The column headings are one cell left of their data | L-25 | L-24 | L-25 |
| L-26 | Smaller rough edges on the disk-usage screen | L-26 | L-25 | L-27 |
| L-27 | Export rough edges | L-27 | L-26 | L-30 |
| L-28 | Below 60×18 any key says "Approval paused", even on pages with no approval | L-28 | L-27 | L-31 |
| L-29 | Status messages linger long after they stop being true | L-29 | L-28 | L-29, L-32 |
| L-30 | Dense or misleading footers | L-30 | L-29 | L-24, L-33 |
| L-31 | With Shift or Caps Lock, single-letter keys silently do nothing on the panels, Operations, Decision, Interrupted, cleanup, Quit and Help | L-31 | L-30 | L-64 |
| L-32 | The terminal never shows free space | L-32 | — | — |
| L-33 | The viewer spends 7 of 24 rows on chrome | L-34 | L-31 | L-34 |
| L-34 | For .bin and .img files, the focused-file line starts with "R Scan … for deleted items" | L-35 | L-32 | L-35 |
| L-35 | The hex editor header "0 changed, 0 touched / 8 MiB" does not explain the 8 MiB | L-36 | L-33 | L-36 |
| L-36 | The marks row spends space on "Back N  Forward N" counters | L-37 | L-34 | L-37 |
| L-37 | Opening the hex editor leaves "Opening a protected hex editor…" in the status line | L-38 | L-35 | L-39 |
| L-38 | Following a link is silently dropped if the panel refreshes meanwhile | L-39 | L-36 | L-40 |
| L-39 | In file diff, plain `n` moves to the previous hunk, the opposite of the viewer | L-40 | L-37 | L-41 |
| L-40 | The Find results footer drops F3 View, L Gaps and S Skip at 80 columns | L-41 | L-38 | L-42 |
| L-41 | Find wording and separators | L-42 | L-39 | L-43 |
| L-42 | Inside an archive, Find advises turning off "Inside archives", which is itself refused there | L-43 | L-40 | L-44 |
| L-43 | A search keeps running hidden after the form is reopened | L-44 | L-41 | L-45 |
| L-44 | Hex recovery opened from Operations returns to the panels on Esc | L-45 | L-42 | L-46 |
| L-45 | Checksums draws every file-name row emphasized | L-46 | L-43 | L-48 |
| L-46 | Working sets: the title is shown unescaped, and the footer says "Esc Panels" even when Esc returns to Find results | L-47 | L-44 | L-49 |
| L-47 | Archive Delete and Add show at most min(6, height − 17) roots | L-48 | L-45 | L-50 |
| L-48 | Viewer panning has no right-hand limit | L-49 | L-46 | L-51 |
| L-49 | The cut buffer outlives the move | L-50 | L-47 | L-52 |
| L-50 | Archive pages show stale actions | L-51 | L-48 | L-53 |
| L-51 | File diff says "Ctrl+R refreshes a panel before retry", but there Ctrl+R only repaints | L-52 | L-49 | L-54 |
| L-52 | "Leaving this inspection; waiting for its read to stop." is never replaced | L-53 | L-50 | L-55 |
| L-53 | With exactly one mark hidden by the filter, A shows that hidden item instead of the focused one | L-54 | L-51 | L-56 |
| L-54 | Every keystroke in Bulk Rename starts an uncancelled on-disk check of up to 10,000 targets | L-55 | L-52 | L-57 |
| L-55 | In operation details, PgUp and PgDn move one row more than is shown | L-56 | L-53 | L-58 |
| L-56 | The Operations footer hides keys and mislabels one | L-57 | L-54 | L-59 |
| L-57 | Decision page details | L-58 | L-55 | L-60 |
| L-58 | Interrupted page details | L-59 | L-56 | L-61 |
| L-59 | The server transfer review shows a raw enum and a stale footer | L-60 | L-57 | L-62 |
| L-60 | Rename prompts behave differently | L-61 | L-58 | L-63 |
| L-61 | After Quit → W (exit when idle) there is no way back and no lasting indicator | L-63 | L-60 | L-66 |
| L-62 | Smaller remote-edit issues | L-64 | L-61 | L-67 |
| L-63 | Plurals and units | L-65 | L-62 | L-68 |
| L-64 | Miscellaneous labels | L-66 | L-63 | L-69 |
| L-65 | Bulk Rename shows enum names, and Up/Down behave differently between forms | L-67 | L-64 | I-19 |
| L-66 | The mouse works only on the panels and in the viewer's wheel | L-68 | L-65 | — |
| L-67 | Shift+F8 shows "Checking each item's identity… 0/1" with no progress during long folder scans | L-69 | L-66 | I-19 |
| L-68 | The terminal has no quick view or preview pane, and cannot create links | — | — | — |
| I-01 | Record why an item was not read | I-01 | I-01 | I-09 |
| I-02 | Start view | I-02 | I-02 | I-02 |
| I-03 | Tree table | I-03 | I-03 | I-04 |
| I-04 | ncdu parity and desktop parity | I-04 | I-04 | I-10 |
| I-05 | Keep finished analyses | I-05 | I-05 | I-11 |
| I-06 | Shell integration | I-06 | I-06 | I-12 |
| I-07 | Hidden files and bookmarks | I-07 | I-07 | I-14 |
| I-08 | Actions menu as a command palette | I-08 | I-08 | I-15 |
| I-09 | Treemap polish | I-09 | I-09 | I-03 |
| I-10 | Volume capacity bar | I-10 | I-10 | I-05 |
| I-11 | Indexed view: remaining plan gaps | I-11 | I-11 | I-07 |
| I-12 | Openers and commands | I-12 | I-12 | I-13 |
| I-13 | Scroll position indicators | I-13 | I-13 | I-16 |
| I-14 | Syntax highlighting | I-14 | I-14 | I-17 |
| I-15 | Icons and a theme gallery | I-15 | I-15 | I-18 |
| I-16 | Smaller review conveniences | I-16 | I-16 | I-20 |
| merged | Mac terminals and phone SSH clients cannot send many chords | L-33 | — | — |

## Appendix B. Review log

**Round 1** (7 December 2026, against version 1). Verdict: not accepted, though about 100 file:line references were checked
and all were correct. Revision 2 answered:

1. **Data-loss paths rated Critical, with priority split from severity:** the Critical section, the priority column, and §1.3.
2. **A fix and a "done when" for every High and Medium finding:** every finding now has both.
3. **A theme design proven against the real palettes:** §3.
4. **Coverage gaps:**
   - Windows Terminal key collisions: H-14
   - non-US layouts and AltGr: H-15
   - terminal accessibility: M-65
   - Unicode: M-66
   - truncation: M-67
   - `LANG` unset: M-75
   - disk usage at scale: M-32
5. **Durable, unambiguous evidence:** frames are cited by run and name, and copied into the repository.
6. **Re-ratings and merges** of duplicates.

**Round 2** (8 December 2026, against revision 2). Verdict: not accepted. About 110 references were checked and matched, and
§3.4 reproduced exactly. Revision 3 answers the blocking items:

| Round 2 item | Answer in revision 3 |
|---|---|
| Windows paths shown with doubled backslashes | new H-17 |
| Exact pairing on case- and normalization-insensitive targets, on all platforms | C-02 rewritten: Linux vfat, exFAT, CIFS and casefold; NFC/NFD; a fail-safe planner |
| Layout acceptance numbers that could not be met | H-01 "done when" restated, with content size and shares |
| Toolbar fix contradicting the approved plan | M-01 allocation table; Save, Compare, navigation and marking stay reachable |
| Only one of four chart color modes covered | H-02 covers file type, depth, age and growth |
| §3.3 fallbacks failing their own thresholds | §3.3 ordered candidates with margins and attribute fallbacks; §3.4 values corrected |
| No rules for combined states or for existing tones | §3.3 combined-state rules and the `FrameTone` mapping |
| Untestable 16-color and monochrome acceptance | §3.5 reference palettes and the monochrome rule; §3.12 |
| conhost unreachable in the detection ladder | §3.5 conhost step (step 7 since revision 4); `TERM=dumb` dropped |
| No ANSI role table; today's 16-color mapping breaks on common schemes | §3.6 and new M-45 |
| Glyph tiers contradicting ambiguous-width handling | §3.9: narrow tier, width probe, conhost definition |
| OSC 52, OSC 2 and `!` safety | M-50, I-06, I-12 |
| A paste that would start a command | M-57: paste stays inert |

The Low items were applied as well: priorities in milestone 1, the numbering note, the "(+N elsewhere)" test, the discard
key, the letter-case rule, the bidi guard, free space, Mac keys, the ASCII cut marker, test wording, the column diagnosis,
the selection model, the gate metrics, Where lines, the v1 I-01 mapping and the table captions.

**Round 3** (8 December 2026, against revision 3). Verdict: not accepted. About 110 references matched, and all 112 values in
§3.4 reproduced. Revision 4 answers the blocking items:

| Round 3 item | Answer in revision 4 |
|---|---|
| Key collisions also on Linux and macOS terminals (F1, F10, F12, Ctrl+Shift+W arriving as Ctrl+W, Ctrl+Tab) | H-14 generalized to all platforms, with plain-key Help and Quit, Key capture in the Actions menu, and host detection. Mac keys merged into it |
| Linux file systems treated as case-sensitive by default; the unknown fail-safe covering case only | C-02: an allow-list of exact file systems, everything else unknown, and full equivalence keys for collisions |
| Escaped Windows paths no longer injective | H-17: `u{` at a component start is escaped, with a round-trip test |
| Final fallback to terminal defaults on painted pages | §3.3: painted and user themes fall back to their own `Text`; §3.10, §3.12 |
| 16-color criterion undefined; no light ANSI table; painted 16-color tables undefined | §3.5 numeric criterion and palette classes; §3.6 dark and light tables; painted themes use them at 16 colors |
| No pairwise distinctness gates | §3.3 pairwise gates with cues; M-37 compares resolved colors |

Low items applied as well:

- `?` in text views;
- the paste key `B`;
- the detection order;
- the migration rows and the cursor gate margin;
- numbers;
- this ID map;
- the labeled Analysis actions menu and grouping;
- M-68 as Medium;
- right-to-left isolation without raw isolates;
- the Linux console and probe row;
- the Windows Replace verb;
- quick view and links;
- the window size for the content-size-20 test;
- `--choosedir` only;
- the `followDesktop` and `System` rules.

Contrast gates now use the exact WCAG thresholds; only the distance and background gates keep the 5% margin.

**Round 4** (8 December 2026, against revision 4). Verdict: not accepted, with seven Medium items and no High. About 95
references matched, the counts and anchors were correct, and every §3.4 value reproduced. Revision 5 answers:

| Round 4 item | Answer in revision 5 |
|---|---|
| Case-sensitive macOS volumes treated as exact, though they ignore Unicode normalization | C-02: a "case-exact, normalization-insensitive" class whose collisions are grouped by the NFD key; tmpfs and xfs are exact only without casefold or ascii-ci |
| 256 colors falling back to the terminal's default colors | §3.5: the next candidate, then the painted final fallback, never indices 0–15 or SGR 39/49; a Check on the 256-color output path |
| The 16-color table chosen by the theme instead of the terminal's background | §3.5, §3.6 and M-45: the terminal's background decides, in a stated order with a timeout |
| An active title weaker than the target's in three themes | §3.3: a second filled candidate (the `Text` bar), the bar gate on titles, and a prominence rule; the §3.4 resolution table |
| No gate between body, secondary and path text | §3.3: a gate for secondary text and for path and location, with `TextDim` and underline as fallbacks; M-37 tests it |
| ANSI and monochrome titles identical to the cursor bar | §3.3 and §3.6: titles use a bold label and a rule; reverse stays with the cursor bar and the chips |
| Help and footers advertising keys that terminals and desktops take | H-14: a host and desktop table, advertising only what arrives, a plain route for every chord, and an achievable "done when" |

Revision 6 later replaced two of these answers (round 5): titles became text-only labels, so the `Text` bar and the
prominence rule are gone, and paths fall back to bold instead of an underline.

Low items applied as well:

- Alt+1…Alt+0 for F1…F10, with Esc acting at once;
- tmpfs and xfs conditions;
- `"` escaped as `\u{22}` in path evidence;
- the OSC 11 order and the computed 16-color outcome, including the dark table's red;
- marks against errors settled by cues, an accent role, and disk-usage folders mapped to the folder role;
- `LS_COLORS` gated only where its color is known;
- ambiguous-width names measured by the probe;
- acceptance items for user themes, `System` and `followDesktop`, and picker overrides;
- Tab, Up/Down and history in forms;
- the scope of typed confirmations, including the Decision page;
- the 150 px layout budget and the toolbar rows;
- plan exceptions for OSC 52 and the theme decision, and the viewer wording;
- a return stack for nested overlays;
- free keys for disk-usage rescans, hidden files and the hotlist;
- `░` bar tracks;
- the nits, including `palette_math.py`, which now runs redirected and prints the candidate resolution and the 16-color
  results.

**Round 5** (8 December 2026, against revision 5). Verdict: not accepted, with eight Medium items and no High. About 140
references matched, including all 27 H-07 load sites, and every §3.4 and §3.6 value reproduced. Revision 6 answers:

| Round 5 item | Answer in revision 6 |
|---|---|
| Case folding undefined: full folding would pair `straße` with `STRASSE` on NTFS, simple folding would miss them on casefold folders; NTFS on Linux | C-02: pairing asks the target itself (a lookup), collisions use a wide key (NFC plus full case folding), and NTFS mounted on Linux is unknown |
| Underlined paths and archive names hide `_` | §3.3: names, paths and typed text are never underlined; paths fall back to bold, and archives to their extension |
| Warnings and errors under the cursor undefined and unreadable | §3.3 combined states: a gated `Warning` or `Error` bar, otherwise the cursor bar with `!`; §3.4 lists the outcome per theme |
| Bold drawn as the bright color on Solarized and Tango | §3.6: colored roles never add bold, and bright indices are never candidates; the script checks indices 9–12 |
| No role for prompts, which became second cursor bars | §3.3 prompt and form-field roles; `PutField` and `PutFormField` migrate explicitly; a prompt joins the snapshots |
| The default mapping changing many runs (Target, Mark, Warning glyphs) | §3.3: the default mapping sets colors only, Target defaults to body, and row renderers draw every glyph |
| A cursor bar weaker than the title bars (1.45–1.70:1) | §3.3: the cursor bar is the one strong fill (3:1 or more, the desktop's file cursor or `FocusBorder`), and titles are text-only labels with a rule |
| The Terminal theme collapsing to bold; missing pairs | §3.3: a chroma nudge along the theme's own hue before any fallback; new pairs for row backgrounds, search hits and changed bytes |

Low items applied as well:

- Alt+digit only where Alt arrives as an Esc prefix, and a fuller host table (GNOME Alt+F5 and Shift+F10, macOS Ctrl+Tab,
  Konsole tab keys);
- the false Help quote removed from M-44;
- a one-second Enter guard on reviews that open without a key press (C-01);
- short error chips; `LS_COLORS` applying only foreground colors and bold, its values, `di`, and BSD `LSCOLORS`;
- painted themes drawing their own insertion point; gray pages at 256 colors; one startup batch ended by DA1;
- the 170 px layout budget with compact toolbar controls;
- testable wording for M-33, M-11 and M-13;
- `:` in the viewer and in vi mode, the vi-mode test, Caps Lock on the panels, R as ncdu's `r`, and the hotlist key;
- FTP, MTP and archive names in H-17; the monochrome rule; the §3.11 matrix; the detection order in
  M-40; the export confirmation; the `HeaderText` row of §3.4;
- glyph tiers chosen by host, and `░`'s width; the picker at 16 colors;
- the nits: the disk-usage return test, the "painted theme" definition, the escaped-emoji wording, homes for the inspector's
  actions, the legend pairs in H-02, and mc's quick-search keys.

**Round 6** (8 December 2026, against revision 6). Verdict: not accepted, with five Medium items and no High. All 404
`path:line` references resolved, and every §3.4 and §3.6 value reproduced. Revision 7 answers:

| Round 6 item | Answer in revision 7 |
|---|---|
| `LS_COLORS` breaking the ANSI theme's rules (names in black or white, bold drawn as bright) | §3.8: `LS_COLORS` is the user's own choice, shown as `ls` shows it; an entry with a background loses its colors, and a foreground in index 0 or 8 on dark (7 or 15 on light) becomes the default; the criterion runs with `LS_COLORS` unset, and a dircolors snapshot checks §3.8 |
| Warning and error rows under the cursor undefined in `ANSI`, and a `!` that no row draws | §3.3: rows carry state tags; §3.6: rows for both states in both tables; §3.11 snapshots |
| The design ignoring what Terminal.Gui 2.6 already does | new §3.13: its startup queries and `DefaultAttribute`, `SetColorCapabilities`, no 256-color output (that tier waits for FileCat's own path), and the kitty keyboard protocol in H-14 |
| Faint secondary text never checked, and failing on Solarized | §3.6: no faint; secondary text uses the default foreground in `ANSI`, and the Decision page's size and time lines become body text |
| The nested Help and Key capture case needing a third Esc | H-07: F1, K, completion, Esc, Esc, Esc |

Low items applied as well:

- the warning bar using the nudged color, and the hex search hit's fallback;
- target-panel roles measured on `PanelInactive`;
- migration rows for folder names, hex changed bytes, Checksums rows, the column header's states, the marks row and the
  disk-usage scope row;
- the garbled quote text, and separator look-alikes, in H-17;
- `TextMarked` on `MarkedBackground` as the first mark candidate;
- attribute-based checks for `ANSI` and monochrome in M-37;
- testable wording for H-02, M-07, M-46 and M-51;
- archive member deletes in M-44;
- `System`: high contrast, local sessions and the desktop resolver;
- tabs in the title row only where the platform allows it;
- `./` before relative names in `!` commands;
- mc's completion and history keys;
- `FORCE_COLOR`, `CLICOLOR_FORCE` and tmux in the detection ladder;
- vi mode against the registry's Ctrl+D and Ctrl+U;
- `...` in the narrow tier;
- the Czech layout's 102nd key in H-15;
- Compare and SFTP in C-02;
- the nits: stable IDs, the revision note in H-17, ΔE in §1.1, the insertion point, `GridLine` for separators,
  the file diff keys, the Caps Lock pages, the inspector's count, and split version-1 IDs in Appendix A.

**Round 7** (8 December 2026, against revision 7). Verdict: not accepted, with three Medium items and no High. All 425
`path:line` references resolved, every §3.4 and §3.6 value reproduced, and the H-01 and H-02 targets were shown to be
reachable. Revision 8 answers:

| Round 7 item | Answer in revision 8 |
|---|---|
| Terminal.Gui's color handling described wrongly, and the wrong control named | §3.13 rewritten from its compiled code: `IDriver.Force16Colors` is the control, set for every depth, while `SetColorCapabilities` only records; M-40 tests the depth of what FileCat writes |
| Names "measured as two cells" cannot line up through Terminal.Gui's buffer | §3.9 and M-66: aligned lists escape ambiguous-width characters where the terminal draws them wide, and interface glyphs are replaced where they are drawn; §3.13 states the limit |
| Bars drawn backwards on the cursor row in `ANSI` and monochrome | §3.3 and §3.6: `#` on `-` on the cursor row; §3.11 and M-37 check it |

Low items applied as well:

- XTGETTCAP only behind a DCS filter;
- H-13 reworded around bidi controls and the evidence format, with its Check settled;
- normalization twins escaped on screen (M-66, H-12, C-02, H-17);
- `LS_COLORS`: backgrounds dropped but foregrounds kept, the `38;5;n` low indices, faint and italic, and `ln=target`;
- magenta marks and blue folders in the light table, blue folders from OSC 4 replies, and indices 5 and 6 in the script;
- hex changed bytes cued by `*` and never underlined, and no underline in the hex text column;
- the unimplemented Bookmarks and Swap panels in M-47;
- the default mapping keeping today's emphasis until migration, the scope row, and the issue rows;
- the fallback wording in M-37, the tmux mechanism, and separator look-alikes from `confusables.txt`;
- the conhost paste Check in M-57, and an accent-colored insertion point;
- unknown hosts, Alt+digit through the kitty protocol, and the registry's Column profile keys in H-14;
- letter case in Help;
- the nits: the nudge step, `FORCE_COLOR`, the figure in §1.1, cursor plus mark, the Shift facts, filled key chips, the `..`
  cut mark, the secondary `→`, `░` in the full tier, and the treemap test.

**Round 8** (8 December 2026, against revision 8). Verdict: not accepted, with one High and three Medium items. The High
came from revision 8's own fix: `Force16Colors` set false at truecolor would have drawn the default `ANSI` theme in
Terminal.Gui's fixed RGB colors instead of the user's palette. All 404 references resolved, and every §3.4 and §3.6 value
reproduced. Revision 9 answers:

| Round 8 item | Answer in revision 9 |
|---|---|
| `Force16Colors` false at truecolor, breaking `ANSI` and Lean ANSI (High) | §3.13 and M-40: true whenever the frame uses the terminal's palette, false only for a painted theme at truecolor, re-applied on change; the test checks the SGR codes per theme and depth; §3.11 and §3.12 |
| 256-color and 24-bit `LS_COLORS` entries in `ANSI` | §3.8: such an entry keeps its bold and takes its type's role for the color; a vivid-style snapshot |
| `ow=34;42` leaving folders in unreadable blue | §3.8: an entry whose background was dropped must pass the 16-color criterion or the measured palette, otherwise its type's role applies |
| H-14's "done when" not reachable on review pages | H-14: a page-actions menu on Ctrl+G for pages whose actions are F-keys or Alt chords; the copy review's Alt+Left/Right moved there from I-16 |

Low items applied as well:

- the control-character sentence in §3.13 and H-13 (C1 controls become numbered symbols);
- Terminal.Gui's other startup queries, `DefaultAttribute`'s filled-in halves, FileCat's own queries listed in §3.9, and the
  probe's cell repainted;
- the normalization-twin part of M-66 moved into milestone 1;
- the full set of ambiguous interface glyphs, the block-element wording, and slack on the detail line;
- bold never the only cue, with a Windows Terminal Check, and bright indices allowed with a measured palette;
- a title for destructive pages;
- the toolbar below 640 px, and progress inside the summary line (M-01, M-13);
- remote edit's `overwrite`, `create` and `discard` in M-44, with an ordinal, case-insensitive comparison;
- explicit bidi mode for reordered names;
- Classic Dark's `FolderIcon` as a folder color;
- the nits: the rounds note, High Contrast in §3.12, Column profiles 0–9, the folders row, list pages, marked warning rows,
  a gate for success, bold from indexed `LS_COLORS` entries, invariant month names, and `/` in vi mode.

**Round 9** (8 December 2026, against revision 9). Verdict: not accepted, with one High and one Medium item. The High came
from revision 7's lookup-based pairing. All 404 references resolved, every §3.4 and §3.6 value reproduced, and the
Terminal.Gui facts of §3.13 were confirmed in its compiled code. Revision 10 answers:

| Round 9 item | Answer in revision 10 |
|---|---|
| Lookups pairing unrelated files through 8.3 short names and `FindFirstFileW` wildcards (High) | C-02: a pair needs the wide key and an exact-name lookup that returns the listed file's ID; names invalid on the target are refused; tests for 8.3 names and wildcard characters |
| Startup queries that Terminal.Gui's scheduler throttles and serializes, and a startup gate FileCat does not have | §3.9: default colors from `DefaultAttribute` or FileCat's own queue, OSC 4 queued, the width probe keyed by its row, DECRQM and XTGETTCAP written raw and filtered, and nothing waits: each answer applies with one redraw; a PTY timing test in §3.11 |

Low items applied as well:

- the default foreground for measured palettes (OSC 10);
- success resolved in §3.4, and success and compressed-name cues in the pairwise table;
- search-hit and changed-byte backgrounds gated against the page;
- `or=40;31;01` under the dropped-background rule;
- XTGETTCAP able to upgrade `-256color` terminals;
- Ctrl+Shift+Tab, GNU screen, KWin and VTE host identification in H-14;
- §3.13 precision: the Wcwidth package, the static `Force16ColorsChanged` event, CSI 18t from the detectors;
- bidi mode restored on exit, and Konsole as a Check;
- the nits: `FORCE_COLOR` wording, bright indices with measured palettes, the evidence paths, and compressed names.

**Round 10** (8 December 2026, against revision 10). Verdict: not accepted, with one High item and no Medium; the reviewer
would accept revision 11 once it is fixed. All 404 references resolved, every §3.4 and §3.6 value reproduced, and the
Terminal.Gui facts of §3.13 were confirmed in its disassembled code. Revision 11 answers:

| Round 10 item | Answer in revision 11 |
|---|---|
| The collision rule either flagged every exact pair or let two source names pair with one target file (High) | C-02: exact matches first, then groups by the wide key; only a group of one source-only and one target-only name can pair, through the lookup; any larger group is reported in full; pairing is one to one; tests for a populated target and a plain exact pair |

Low items applied as well:

- the width probe queued behind Terminal.Gui's own cursor query, its reply checked by row and column, and the closed Check;
- OSC 4, DECRQM and XTGETTCAP written raw in one write and filtered, with a per-query 2 s deadline;
- split replies guarded through `AnsiSequenceSwallowed`, and a split-reply case in §3.11;
- compressed and encrypted names cued by their NTFS attribute, not by an extension;
- letter case in Help between M-47 and L-31;
- WezTerm, Ghostty, Konsole's Alt+digit and macOS Terminal's paging keys in H-14, and the viewer off the Ctrl+G list;
- FileCat's own OSC 10 and OSC 11, without `DefaultAttribute`;
- explicit bidi mode sent always, escaped right-to-left names inside tmux, and a bidi test in M-66;
- lookups that follow no links and keep the exact name (`lstat`, `\\?\`, `FILE_FLAG_OPEN_REPARSE_POINT`);
- the word for each confirmation in M-44, and plans that need two;
- local clipboard routes beside OSC 52 in M-50;
- the nits: the sixel DA1, CSI 18t under polling, an empty `NO_COLOR`, `FORCE_COLOR` as information only, the gate names,
  "as ls does", the SSH variables, `OnColor` in the script, the single-panel TARGET path, the first frame, mode 2027, and
  the `Force16ColorsChanged` subscription.

**Round 11** (8 December 2026, against revision 11). Verdict: not accepted, with two Medium items and no High; the reviewer
walked the C-02 pairing rules through every case and found them sound, and would accept revision 12 once the two items are
fixed. All 395 unique references resolved, and every §3.4 and §3.6 value reproduced. Revision 12 answers:

| Round 11 item | Answer in revision 12 |
|---|---|
| Reply handling built on a filter that sees no replies, and a split-reply test that cannot pass | §3.9: answers read from `AnsiSequenceSwallowed`; while FileCat's queries are outstanding, a held Esc or Alt key that starts a reply drops it; split answers are discarded and the environment's guess stays; §3.11 and §3.13 match |
| GNU screen inheriting truecolor signals it cannot draw | §3.5 steps 4, 5 and 10 skip them inside screen; M-40 tests screen 4.x |

Low items applied as well:

- any successful lookup of an unlisted source name holds it back, dotless `ı` joins the wide key, unknown folders are
  probed read-only, and the collision message says "may collide" (C-02);
- the SFTP case as a desktop Compare test;
- XTGETTCAP never overriding an explicit choice or `NO_COLOR`;
- §3.12 item 1 scoped to truecolor and FileCat's own 256-color output;
- state before decoration: file-type colors give way to the warning color;
- error rows chip only their state tag;
- kitty, Terminator and Tilix entries in H-14;
- Help's `K` and `T` under vi mode;
- the safe glyph tier per glyph;
- user themes such as Solarized Light accepted with a warning;
- the shared legend gray and tinted folder tiles in H-02, and synthetic rows in M-07's sum;
- blank-glyph letters, the styled cut mark and confusable names in H-12;
- the Windows Terminal bold Check for painted themes, the probe wrapped in `ESC 7`/`ESC 8`, and `j`/`k`/`e`/`y` in the
  viewer;
- the nits: the `Force16Colors` assignment after `Init`, the scheduler's ordering, VS Code in the full tier, vivid's colors
  in `ANSI`, and `Ctrl+\` as Go to root in I-07.

**Round 12** (8 December 2026, against revision 12). Verdict: not accepted, with one High and three Medium items. The High
came from revision 12's own probe, which could switch lookups off. All 395 unique references resolved, every §3.4 and §3.6
value reproduced, and the §3.13 facts held in the disassembled code. Revision 13 answers:

| Round 12 item | Answer in revision 13 |
|---|---|
| The probe could put a folder into the no-lookup class, so 8.3 names on NTFS mounted on Linux would resolve unseen (High) | C-02: lookups run everywhere except a static Linux allow-list; the probe only chooses between NFC alone and the wide key; errors count as found; answers stay within one file system; xfs ascii-ci uses the wide key |
| A split reply's tail could still act as keys | §3.9: replies in progress start from a swallowed fragment or a held key, input is dropped until the terminator or 100 ms of silence, answers need their terminator; invariants tested at every split offset |
| The cut mark told apart from a literal `…` only by a role that has no attribute in `ANSI` and monochrome | H-12: a literal `…` is escaped, and "renders identically" is judged on visible characters; M-67 and H-08 likewise |
| The server transfer review's Windows Replace outside M-44 and H-10 | both scopes defined by capability (Replace chosen and `CanReplaceReviewed`), naming that review in both tests |

Low items applied as well:

- the scheduler's limits in §3.9, and OSC 10/11 written raw with the other queries and read from the swallow event;
- truecolor for Windows consoles only from build 15063;
- `!` always on destructive titles, and the pair in the pairwise table;
- §3.12 item 9 matching §3.10;
- separators falling back to the resolved secondary color;
- the dark-frame test restated;
- `LS_COLORS` colors in painted themes yielding to the warning color;
- unknown-size rows in M-07;
- the nits: the rounds note, the Braille blank, control characters in Windows names, DECRPM's values, Terminal's key chip,
  and the startup-query and DCS wording in §3.13 and §3.9.

**Round 13** (8 December 2026, against revision 13). Verdict: not accepted, with one High and two Medium items; the
reviewer walked the C-02 rules and found no case that pairs two different files, and would accept revision 14 once the
three items are fixed. All 395 unique references resolved, every §3.4 and §3.6 value reproduced, and the Terminal.Gui
facts held in its compiled code. Revision 14 answers:

| Round 13 item | Answer in revision 14 |
|---|---|
| Split replies could still act as keys: one flat list of terminators, and a guard limited in time (High) | §3.9: each reply ends only at its own terminator, input is dropped only while it fits the expected reply, a split answer is defined and discarded, the guard covers Terminal.Gui's startup replies too, and the residual risk past the deadline is stated; §3.11 splits at 100, 300 and 1,500 ms |
| The local copy review named where it has no Replace rule | H-10 and M-44: the Sync review, the Decision page and the server transfer review's downloads; the local copy review answers conflicts on the Decision page |
| Invisible marks printed raw, and confusables checked only within a list | H-12: `Evidence` escapes every default-ignorable code point; UTS #39 skeletons without them, against the whole folder; visible-cell tests |

Low items applied as well:

- roles resolved once per theme on both panel pages;
- the milestone-1 test of H-12 on today's look, extended later;
- `?` only in the viewer and Help;
- the tab marker unique in the ASCII tiers;
- replacements for `↻`, `⋮` and `↳` in the safe tier;
- C-02 wording: the probe list, SFTP inheritance, listed case pairs, ZFS `mixed`;
- every legend pair in H-02;
- the console's own color table in local conhost sessions;
- the nits: `_` and `ESC \` in the release rules, "FileCat asks OSC 11", RAM disks in C-01, "inside a name", `K` in vi
  mode, the viewer's TAB in §1.2, "a VTE terminal", "flagged" for Compare, raw queries after Terminal.Gui's CPR and DA1, and
  the default listing mode in M-33's sweep.

**Round 14** (8 December 2026, against revision 14). Verdict: not accepted, with one High item and no Medium; the reviewer
would accept revision 15 once it is fixed. All references resolved, including the short ones in §3, every §3.4 and §3.6
value reproduced, the ANSI candidates passed on twelve more common palettes, and the §3.9 and §3.13 facts held in the
decompiled Terminal.Gui. Revision 15 answers:

| Round 14 item | Answer in revision 15 |
|---|---|
| A reply split right after its ESC, or after `ESC P`, by more than about 200 ms reached FileCat as keys within the guard (High) | §3.9: a lone Esc or Alt+Shift+P is held until the next key or the deadline, and a following `[`, `]`, `P`, `0` or `1` that continues a reply starts a reply in progress; H-14 says Esc waits at startup; the residual risks are listed |

Low items applied as well:

- §3.11's split cases bounded by the deadline, with the residual asserted beyond it;
- the user-typed key, early terminator and DCS `ESC \` residuals in §3.9;
- the Decision page's apply-to-all wording in H-10;
- probe answers inherited only where a file system has one case rule, and 9p, drvfs, cifs and SFTP folders each probed;
- refusals through `PathUtil.ValidateNewName`, with lookups and writes translating names alike;
- SFTP pairs confirmed by type, size and modification time;
- conhost's OSC 4 as a Check, and its color-table order mapped;
- the Linux console's missing `…` and `×`;
- how FileCat knows which Terminal.Gui queries are outstanding, and raw writes on the main-loop thread;
- urxvt's and PuTTY's Alt prefix before cursor keys in H-14;
- the bidi mode queried and restored as found, and mintty as a Check;
- largest-remainder rounding in M-07;
- the nits: the rounds note, Alt+Shift+P, "up to the next ESC", the both-pages check in `palette_math.py`, "C0, DEL or C1",
  "at most one cursor bar", the dual view's 24 rows, and hex search hits in the text column.

**Round 15** (8 December 2026, against revision 15). Verdict: not accepted, with two High items and one Medium. Both Highs
came from earlier answers: revision 15's bidi-mode query, and revision 14's shortcut for folders that list a case pair. All
404 references resolved, every §3.4 and §3.6 value reproduced, and the Terminal.Gui facts held in its IL. Revision 16
answers by removing the two additions and generalizing the third:

| Round 15 item | Answer in revision 16 |
|---|---|
| The bidi-mode reply read as Shift+End and a typed `y` by `LegacyKeyPattern` (High) | M-66: the mode is no longer queried; `CSI 8 h` is restored as VTE's default, a stated limit; §3.9: no reply FileCat asks for may match a key pattern, whole or cut |
| A listed case pair taken as proof that a folder keeps case variants apart (High) | C-02: Windows NTFS folders without the flag always use the wide key; a listed pair counts only when its lookups return different file IDs; an ntfs-3g test |
| A DCS reply split between the `ESC` and the `\` of its terminator | §3.9: input events are read as one byte stream and parsed against the expected replies, so a terminator split across events still ends the reply; tests split there too |

Low items applied as well:

- FileCat's own 2 s clock for Terminal.Gui's queries, which Terminal.Gui stops expecting after 1 s, and no width probe after
  an unanswered cursor-position request;
- every submitting key (F8, F9, Y) under C-01's one-second guard;
- conhost defined by a visible console window, so ConEmu's hidden console is not read;
- the match in M-48 shown by the cursor bar;
- Windows Terminal's OSC 4 through ConPTY as a Check;
- the nits: the parser already reached, Esc after the startup window in H-14, the ANSI status line and separator, the
  depth-0 distance in §1.1 and H-02, foot and Alacritty detection, and the queries that still run under
  `NO_COLOR`.

**Round 16** (8 December 2026, against revision 16). Verdict: not accepted, with three High items and two Medium. All 436
path references, 94 anchors and 48 evidence links resolved; every §3.4 and §3.6 value and the H-02 figures
reproduced; the Terminal.Gui facts held in its IL; and every reply FileCat still asks for was checked against the key
patterns, cut after every byte. Revision 17 answers:

| Round 16 item | Answer in revision 17 |
|---|---|
| File IDs trusted on mounts that number each name on their own (sshfs, cifs with `noserverino`), so a listed case pair chose NFC alone and Mirror could remove the only copy (High) | C-02: the probe looks up only a case variant that the folder does not list; file IDs count only on local disk file systems, NFS and SMB with server numbers, and elsewhere pairs are confirmed by type, size and modification time; a resolved source name also holds back its case variants; FUSE folders are each probed; a FUSE test |
| File content escaped like names in the viewer and in file diff: every `\` doubled, TAB escaped (High) | H-08: content views show `\` as itself and expand TAB; FileCat's own escapes there are underlined (§3.3, §3.6); H-08 asks for the plan exception to be recorded |
| The one-second guard covered only reviews reached when an overlay closes (High) | C-01: every review that becomes current or ready without a key press of its own, the switch from the Comparing page and the delete review's checks included, ignores submitting keys until none has arrived for one second, so a held key never submits; tests hold Enter |
| §3.9's rule that no reply may look like a key forbade XTGETTCAP, which §3.9 sends | §3.9: the two prefixes the hold rule covers, a lone ESC and `ESC P`, are the allowed matches |
| The width probe sent after a dropped cursor-position request, and skipped after one | §3.9: the probe goes out only after Terminal.Gui's cursor-position request has been answered |

Low items applied as well:

- default-ignorable code points removed from the wide key, with an HFS+ test (C-02);
- Alt+. read from Terminal.Gui's swallowed `ESC .`, with the Actions menu as its plain route (I-07);
- the nits: the Decision page's own rule replaced by its title's rule (§3.3), Find results out of H-14's list of
  pages with text fields, and a startup Esc wait of about 3 s.

**Round 17** (8 December 2026, against revision 17). Verdict: not accepted, with one High item and one Medium. The
reviewer confirmed the round-16 answers in the document: the C-02 cases walked safe, and every reply FileCat asks for,
cut after every byte, matched no key pattern beyond the two prefixes allowed. All 412 path references, 94 anchors and 48
evidence links resolved, every §3.4 and §3.6 value reproduced, and the Terminal.Gui facts held in a fresh disassembly.
Revision 18 answers:

| Round 17 item | Answer in revision 18 |
|---|---|
| A held key could still submit a review when its first repeat came after the one-second guard (High) | C-01: no timing guard; a review that becomes current or ready without the user's own key press asks a question on Enter, and only Y starts the job, so a held or repeating key never starts one; typed words stay where a plan needs them; tests hold Enter after initial delays up to 5 s. The suggested 300 ms gap was not taken, because Windows' slowest repeat rate repeats only about every 400 ms |
| Rows outside aligned lists overflowed and wrapped on terminals that draw ambiguous-width characters wide (Medium) | M-66 and §3.9: every row that shows such characters counts them as two cells, prompts and panning included, and is rewritten whole on any change; autowrap is off while FileCat owns the screen |

Low items applied as well:

- canonical caseless matching (D145) for the wide key, with a Greek test (C-02);
- on mounts whose file IDs do not count, the listed entry a lookup resolves to is found by type, size and modification
  time and held back (C-02);
- a 250 ms start in place of "discards keys already queued", which FileCat cannot do (C-01);
- H-07's confirm key acting through the question of C-01;
- tab stops counted in displayed cells, and from the row's start where the viewer has not read the line's start, and
  emoji sequences in file content following M-66 (H-08);
- the order of candidates on a measured palette (§3.6);
- lookups skipped in created folders, run 16 at a time with progress, and a scale check (C-02);
- the nits: `TERM=tmux*`, every network and FUSE file system probed per folder, the plan exception still to be recorded,
  the hold rule named, a unit test for the key-pattern check, roles resolved per theme and color depth, both cells
  repainted after the width probe, and no Esc as §3.11's late key.

Not changed: Terminal's `MarkedBackground` fails the row gate only through its margin, so its marks keep the amber text
and `*`; the margin applies to every theme alike.

**Round 18** (8 December 2026, against revision 18). Verdict: not accepted, with two High items and one Medium; the
reviewer would accept revision 19 once they are fixed. The round-17 answers were in the document; all 412 path
references, 94 anchors and 48 evidence links resolved; every §3.4 and §3.6 value reproduced; and the C-02 walk found no
rule that pairs two different files. Revision 19 answers:

| Round 18 item | Answer in revision 19 |
|---|---|
| On reviews that submit with Y, one held Y both opened and answered C-01's question (High) | C-01: the question is answered only by a key that cannot have opened it (Y, or Enter when Y opened it); the Windows grant and removal, Linux ACL and permission-mode reviews, which switch in after their preparation, are in scope; tests hold Y |
| `!` quoted names as mc does, which cmd.exe still expands (`%NAME%`) on Windows (High) | I-12: `!` goes through the existing Run a command for each item tool: `cmd.exe /d /v:off /s /c`, `%` escaped outside the quotes, and batch files refusing cmd metacharacters |
| Startup treated as once per process, while every handoff and screen restart starts Terminal.Gui again (Medium) | §3.9: startup means every start and resume; the modes are sent again, the guard covers Terminal.Gui's repeated queries, and FileCat's own queries go out again on every start; M-66 and §3.11 test handoffs and a suspend |

Low items applied as well:

- Esc exempt from the 250 ms start, the scope of C-01 defined in two exhaustive cases, the page an editor
  handoff returns to included, and the question naming its action;
- found while answering: the cleanup confirmation, the archive recovery review and the hex editor's interrupted-save
  page also switch in by themselves, so they are in the scope of C-01, and a test covers every such place;
- rows split into panels follow the aligned-list rule, and the review helper of H-12 counts ambiguous
  characters as two cells (M-66);
- a role whose every index fails on a measured palette takes its non-color fallback (§3.6);
- roles gated on `StatusBackground` too, with two outcomes changed on the status and prompt rows (§3.3, §3.4,
  `palette_math.py`);
- clusters such as `❤️`, which Terminal.Gui measures as one cell, treated like ambiguous characters under mode 2027
  (M-66);
- bright blue folders in Windows Terminal without an OSC 4 answer, as today (§3.6);
- the `System` resolver in the background, with a one-second limit (§3.7);
- autowrap queried and restored as found (M-66, §3.9);
- the nits: the ZFS `formKC` example under counting file IDs, the closed Check on whole-row writes (`Program.cs:510-522`),
  XTGETTCAP as §3.5 step 10 sends it and not under `NO_COLOR`, Alt+Shift+P excluded from §3.11's late key,
  M-58 in milestone 1, the wording of M-45 on red marks, and one reviewer per round in the scope.

**Round 19** (8 December 2026, against revision 19). Verdict: not accepted, with two High items and one Medium. All 415
path references, 94 anchors and 48 evidence links resolved; the §3.4 and §3.6 values, the status-row values and the
H-02 ranges reproduced; every reply FileCat asks for matched no key pattern beyond the two prefixes allowed; and
the C-02 walk found no rule that pairs or removes the wrong file. Two of the items are product defects that no earlier
round had seen; they are new findings, numbered after the existing ones so that no ID moves. Revision 20 answers:

| Round 19 item | Answer in revision 20 |
|---|---|
| A server question from a background connection takes the screen, and a bare O or R trusts a new host key; a password prompt takes text typed for another page (High) | new finding H-18: such questions wait in Operations, a new key or certificate needs the typed `trust`, and every question ignores keys for 250 ms; milestone 1 |
| Replies to a start's queries can reach the shell or editor of a handoff that follows at once (High) | §3.9: FileCat queries only at the first start and reuses the answers, waits before a handoff or suspend until nothing is outstanding, and ends its batch with a DA1 sentinel; §3.11 tests a handoff 50 ms after a start |
| I-12 relied on facts about Run a command for each item that are wrong, and that tool garbles quoted names through cmd.exe (Medium) | I-12 specifies `!` on its own: an interactive handoff, `%f` and `%s`, quoting per shell, the cmd.exe line passed raw, `./` before a leading `-`, and end-to-end tests; the tool's defect is the new finding H-19 |

Low items applied as well:

- C-01's cases restated as three conditions, with the copy, move and delete reviews after the Capturing page,
  the hex recovery detail page after a failed apply, and the read that ends before a remote or archive edit's commit; the
  question's answer is never a letter after a letter;
- M-73's test answers the question;
- M-44 covers the archive recovery review's removal of a retained previous version;
- the Windows Terminal folder rule excepted in §3.12 and M-45;
- the scale check of C-02 compares against SFTP rather than syncing to it;
- autowrap set before the first frame, and a full repaint after each answer (M-66, §3.9);
- bright black for separators and secondary text where a measured palette passes it (§3.6);
- M-58 raised to P1, as milestone 1 needs it;
- the nits: §3.7 for the `System` resolver, 0.003–0.006 in §1.1, `DiskUsage.cs:63` in M-31, the Linux ACL
  removal's start from the ACL page, and the percentage of M-13 held at 99% until the scan ends.

**Round 20** (8 December 2026, against revision 20, resumed after a power loss). Verdict: not accepted, with two High
items and one Medium; the reviewer expected to accept revision 21 once they are fixed. All 445 path references, 96
anchors and 48 evidence links resolved; the §3.4 and §3.6 values reproduced; the DA1 sentinel held against Terminal.Gui's
parser, and every reply FileCat asks for, the sentinel's in eight real formats included, matched no key pattern beyond
the two prefixes allowed; and the C-02 walk found no rule that pairs or removes the wrong file. Revision 21 answers:

| Round 20 item | Answer in revision 21 |
|---|---|
| Passed raw, `QuoteCmd` still leaves `\"` after a piece that ends in `\`, so a full path reaches the program split, and its second part names a file in the item's folder (High) | H-19: a quoted piece's trailing backslashes go after its closing quote; the test adds full paths with a folder that starts with `%`, a share root and a drive root; I-12 uses the same quoting |
| `!` ran in `$SHELL` but quoted for POSIX sh, so in fish a hostile name could run commands (High) | I-12: `!` runs through `/bin/sh -c`, or System32's cmd.exe on Windows, never `$SHELL` or ComSpec; tests with `'`, `\'`, `;` and `$(…)` |
| H-18 did not say how a question the page asked for is told from a background one; one waiting question would hold the user's own connection back; M-43's test had no route (Medium) | H-18: an interactive scope on the page's own provider calls replaces the session-wide flag, a queue replaces the semaphore, the page's own wait shows a waiting question at once, and the status line names a route that works; M-43's test reworded |

Low items applied as well:

- "trust once" kept for the session by host, port and key fingerprint, and M-72 in milestone 1 (H-18);
- C-01's test list covers pages that become ready to submit, the copy review's re-preparation and the third
  interrupted-save switch included;
- keys dropped, Esc excepted, while FileCat waits before a handoff, and FileCat's queries sent at the first start that
  reaches them (§3.9);
- the same wait before exit, with the residual extended (§3.9);
- the autowrap query at the first start only (§3.9, M-66);
- the sentinel trusted inside tmux, GNU screen and ConPTY only once a Check confirms the order (§3.9);
- the leading `-` prefixed only for `{name}` and `{stem}` at the start of a word, and refused elsewhere (H-19);
- `!` waits for a key after the command, `%%` is a literal `%`, and too long a line is refused (I-12);
- bright red for dark-table errors, which passes on all five dark palettes (§3.6, `palette_math.py`);
- the nits: the numbering note, the steps of §3.5 in M-40, and the deferral gate in H-18.

**Round 21** (8 December 2026, against revision 21). Verdict: not accepted, with one High item and one Medium; the
reviewer would accept revision 22 once they are fixed. The folder with earlier reviewers' disassemblies had been cleared,
so this reviewer disassembled Terminal.Gui again, and its facts held. All 455 path references, 96 anchors and 48
evidence links resolved; §3.4 and §3.6 reproduced, the bright-red check included; and the quoting of H-19 was
confirmed live through cmd.exe. Revision 22 answers:

| Round 21 item | Answer in revision 22 |
|---|---|
| Relative names, and the `.\-name` prefix, resolve against a working directory that cmd.exe swaps for C:\Windows on a UNC or `\\?\` folder, and that the executor swaps for FileCat's own folder when the item's folder is missing (High) | H-19: no fallback folder; cmd.exe refused on UNC and `\\?\` folders before anything runs; tests for a share folder and a removed folder. I-12 runs only in an ordinary local folder |
| M-43's test could not return to the copy review, because the route was "Esc first", which closes it (Medium) | H-18 and H-07: F12 or Ctrl+J opens Operations from every page as an overlay, and Esc returns to the page as it was; M-43's test uses that route |

Low items applied as well:

- a question raised without the interactive scope waits in the queue instead of failing, and job connections and pool
  refills suppress the scope's flow (H-18);
- I-12: placeholders case-sensitive and counted only before a non-word character, `%f` never the parent row, `%s`
  the visible marks with their count shown, and the key wait discarding the rest of the key;
- the nits: the share-root example in H-19, Nord's newer bright black in M-45, and the wording of
  C-01's typed-text test.

**Round 22** (8 December 2026, against revision 22). Verdict: not accepted, with two High items and three Medium; the
reviewer would accept revision 23 once they are fixed. All 447 full-path and 37 short references, 96 anchors and 48
evidence links resolved; §3.4 and §3.6 reproduced; and harmless live checks confirmed the quoting of H-19 and
cmd.exe's move to C:\Windows. Revision 23 answers:

| Round 22 item | Answer in revision 23 |
|---|---|
| The interactive scope of H-18 named no page, so a page's own question could arrive while the user typed elsewhere, an archive password for example (High) | H-18: a question shows at once only while its page instance is current and no key has been pressed since its call began; every other question waits; a test types a ZIP password while a server's question arrives |
| cmd.exe named as the program in program mode still ran in C:\Windows on a share (High) | H-19: refused whenever cmd.exe would run in a UNC or `\\?\` folder, in either mode; a planner test |
| Without the kitty protocol, Ctrl+J arrives as Ctrl+Enter, so F12 was the only route to Operations (Medium) | H-14: Ctrl+Enter is taken as Ctrl+J, Operations is in the Actions menu and the page-actions menu, and the chords that share a byte with another key are listed; a PTY test |
| Operations as an overlay had no rules for the pages it opens (Medium) | H-07: they nest and unwind with Esc; leaving for the panels closes the stack through each page's close logic, or is refused while a review holds work; I keeps the Interrupted page; W opens Operations above Quit's page |
| Windows PowerShell 5.1 merges a value that ends in `\` with the next argument, so the PowerShell leg of the test of H-19 could not pass (Medium) | H-19: the planner's PowerShell path, which the dialog never offers, is removed; the test covers cmd.exe and `/bin/sh` |

Low items applied as well:

- the refusal points to running the program directly, or a mapped drive; the desktop command line and Open terminal
  refuse cmd.exe on a share; name insertion and `QuoteForDisplay` share the quoting tests (H-19);
- F12's exceptions (Key capture, the too-small notice, remote and archive edit, archive add), and the footer of a page
  without a status line (H-18);
- Enter in the page-actions menu sends the action's own key, and that menu is an overlay (H-14,
  H-07, C-01);
- "trust once" now says that it trusts the key until FileCat exits (H-18);
- M-12 raised to P1 and moved into milestone 2, which the test of M-01 needs;
- the modes restored on an abnormal exit too (M-66);
- removed and added roles for file diff's two sides (§3.3, §3.6, H-08);
- no bold on the location row in `ANSI` (§3.6);
- the nits: program mode's refusal only at the start of a token, "no startup query outstanding" in H-14, and a
  planner test for the share case.

Not changed: a Windows Terminal rule that would draw separators in index 8, as folders keep bright blue. In Windows
Terminal's built-in Solarized Dark, index 8 (`#073642`) is 1.15:1 against the background (`#002B36`), so the panel
divider would all but vanish there, which is the defect of M-45.

**Round 23** (8 December 2026, against revision 23). Verdict: not accepted, with one High item and three Medium; the
reviewer would accept revision 24 once they are fixed. All 467 full-path and 21 short references, 96 anchors and 48
evidence links resolved; §3.4 and §3.6 reproduced; the Ctrl+J decoding held in Terminal.Gui's IL; and harmless live runs
confirmed cmd.exe's move to C:\Windows from UNC and `\\?\` folders. Revision 24 answers:

| Round 23 item | Answer in revision 24 |
|---|---|
| The desktop command line runs cmd.exe inside Windows Terminal when the shell is `auto`, the default on Windows 11, and H-19 exempted that route (High) | H-19: the command line is refused on a share on both routes; only Open terminal's `wt -d` keeps a Check; a test for `auto`, `cmd` and `wt` |
| A confirmation word typed while a page still checked counted once the page was ready (Medium) | C-01: every word field is cleared when its page becomes ready, so `delete` typed during the delete review's checks deletes nothing; a test |
| Operations could reopen a page already on the stack, dropping a hex recovery apply or leaving a dead Decision page (Medium) | H-07: such a page is returned to as it was; a page in a guarded write keeps deferring F12; the validity check of H-09 runs on every overlay return; tests |
| wsl, bash and other shells named as the program could leave a UNC folder too (Medium) | H-19: in a UNC or `\\?\` folder, every program on the planner's shell list except Windows PowerShell and pwsh is refused, with `wsl rm {name}` in the planner test and WSL's landing folder a Check |

Low items applied as well:

- a share root only as `{target}` in the test of H-19, the `.\` prefix added before quoting, and `-a b.txt` in
  both tests (H-19, I-12);
- Ctrl+H's byte decoded as Ctrl+Backspace, taken as Backspace in every text field while the kitty protocol is off, with
  a fixture that sends 0x08 (H-14, H-06);
- Ctrl+Enter and Ctrl+J both open Operations in the terminal, Help advertises Ctrl+J, and the command line of
  I-12 inserts names with Alt+Enter;
- the waiting hint names a route the host delivers, a question belongs to the page that shows its call's result, and
  "no input" covers clicks and pastes (H-18);
- the server transfer review and the other load sites in the third condition of C-01;
- path and location fall back to no attribute in every theme, not bold (§3.3, §3.4, `palette_math.py`);
- Zellij treated like tmux for the sentinel, and listed among the hosts (H-14, §3.9);
- the nits: Windows Terminal's Solarized Dark in the round-22 note, and the residual after SIGKILL (M-66).

**Round 24** (8 December 2026, against revision 24). Verdict: not accepted, with two High items and two Medium; the
reviewer would accept revision 25 once they are fixed. All 462 path references, 96 anchors and 48 evidence links
resolved, every Critical, High and Medium section had its five parts, §3.4 and §3.6 reproduced, and the reviewer
confirmed live that Windows PowerShell 5.1 and pwsh keep a `\\?\` folder. Revision 25 answers:

| Round 24 item | Answer in revision 25 |
|---|---|
| Windows Terminal parses everything given to `wt.exe` again, splitting at `;` and quoting only arguments with a space, so an inserted name could run commands and a folder named `a;calc` starts calc.exe (High) | H-19: with `auto` and `cmd`, the command line starts System32's cmd.exe directly; with `wt`, a line goes through `wt.exe` only if a model of its parsing gives the line back unchanged; Open terminal refuses a folder with `;`; tests |
| A backslash that the template puts before a placeholder's opening quote still escapes it, so `{dir}\{stem}.tmp` reaches the program as two arguments (High) | H-19: such a backslash run is doubled, and no backslash stands before any quote FileCat adds; the template case joins the test |
| A word typed before Help or Quit, then a held Enter that closes them, submits the word page (Medium) | C-01: every word field is cleared whenever an overlay closes onto its page; a test |
| The page-actions menu's key fell inside the 250 ms start of C-01 and was always dropped (Medium) | C-01: that menu is not one of the overlays of the second condition, and its key skips the 250 ms start; a test queues through it |

Low items applied as well:

- in UNC and `\\?\` folders, relative placeholders are refused for every program, with the residual of programs that
  start cmd.exe themselves stated; the command line's `powershell` and `pwsh` settings and `\\?\` folders named
  (H-19);
- a completion updates its own page's entry on the stack, and "work pending" replaced by "holds an admission or a
  typed word" (H-07);
- the bold that painted themes keep, in place of the removed path fallback (§3.6);
- the hex recovery and cleanup tests restated for once M-44 has landed (C-01);
- H-15 restated for VT input on Windows, where these characters most likely arrive unmodified, with the
  ESC-prefixed form as the case to catch;
- Alt+Enter, which Windows Terminal takes, joined by an Actions-menu route in I-12;
- a ConPTY host without `TERM_PROGRAM` treated as Windows Terminal (§3.6, a Check);
- Ctrl+Backspace taken as Backspace wherever Backspace acts (H-14);
- the nits: M-12 in the numbering note, the fallback wording in M-37, and xterm's `backarrowKey`.

**Round 25** (8 December 2026, against revision 25). Verdict: not accepted, with two High items and one Medium, all in
H-19. All 477 path references, 96 anchors and 48 evidence links resolved; §3.4 and §3.6 reproduced; the C-02,
§3.9, C-01, H-07 and H-18 walk-throughs held; and harmless live checks confirmed every H-19 example through
`CommandLineToArgvW` and cmd.exe's `/K` rule. Revision 26 answers:

| Round 25 item | Answer in revision 26 |
|---|---|
| The backslash rule covered only backslashes the template writes, and its two examples had each lost a backslash to a generator escape (High) | H-19: before every opening quote FileCat adds, the whole run of backslashes ending there is doubled, whoever wrote it; the examples are corrected; drive and share targets join the test |
| The desktop command line starts `cmd.exe /D /K` without `/S` and `/V:OFF`, so two inserted names run the wrong batch file, and `!` expands where delayed expansion is on (High) | H-19: `cmd.exe /D /V:OFF /S /K "<line>"` on every route; tests |
| The `wt` model left out the `-d` folder and the `\;` step (Medium) | H-19: the model covers the whole `wt.exe` argument string, `\;` included, and a `;` in the folder refuses the line under `wt` |

Low items applied as well:

- destructive-page titles in the error color, not the warning color (§3.3, §3.6);
- the page-actions menu leaves a typed word as typed, a key dropped below 60×18 counts as the third condition, the
  question takes its answer in either case, and the Decision page's safe defaults stated (C-01);
- xterm's `backarrowKey` polarity (H-14);
- a ConPTY host counts as Windows Terminal only outside SSH (§3.6);
- the registry's Ctrl+. and Ctrl+H for hidden files only under the kitty protocol (I-07);
- `!tool C:\x\%f` in the test of I-12, `\\?\` folders refused there when cmd.exe would run the line, and name
  insertion moved off Alt+Enter, which opens Properties;
- the nits: the full residual after SIGKILL (M-66), the settings to which Open terminal's `a;b` test applies, the
  round-24 note on "work pending", and how `LS_COLORS` extensions match letter case (§3.8).

**The loop closes here.** After round 25 the owner decided to stop and implement. The rounds show why: the spec's own
mechanisms converged early (C-02's last High was round 16, C-01's round 18, §3.9's round 19), while from round 19 on
the Highs came mostly from fresh reviewers reading code next to the scope; in rounds 22–25, seven of eight sat in
H-19, one layer deeper into Windows command-line parsing each time. Revision 26 is the implementation spec.
H-19 and the `!` of I-12 are checked by their end-to-end tests against the real parsers (cmd.exe,
`CommandLineToArgvW`, Windows Terminal's model), not by further review rounds.
