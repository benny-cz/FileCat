# Disk usage and terminal UI UX spec: implementation notes

Branch `claude/ux-spec-implementation-5d0a3e`. Spec: [DISK_USAGE_AND_TUI_UX_REVIEW_2026-12-07.md](DISK_USAGE_AND_TUI_UX_REVIEW_2026-12-07.md),
revision 26. Every commit message starts with the finding ID it implements.

This file records each finding's status (done, deviated or deferred, with the reason), every place where the
implementation differs from the spec and why, and a short summary at the end of each milestone. The spec itself is
not edited.

## How tests run

- Most of `tests/FileCat.Terminal.Tests` needs Linux ("The private terminal fixture requires Linux"): on this Windows
  host it runs in WSL (Ubuntu 24.04, .NET SDK 10.0.101) from an rsynced copy of the worktree. Baseline before any change:
  378 tests, 0 failed, 18 skipped (Linux); 378 tests, 295 skipped (Windows). The helper script
  `.tmp/wsl/sync-and-test.sh` (untracked) rsyncs the worktree into WSL and runs a test project there.

## Status

Status values: **pending** (not started), **done**, **deviated** (done differently; see Deviations), **deferred**
(with the reason), **partial** (what is missing is said).

| ID | Pri | Milestone | Area | Finding | Status | Notes |
|---|---|---|---|---|---|---|
| C-01 | P1 | 1 | TUI (Critical on Windows, High on Linux and macOS) | A finished subfolder compare replaces Help or Quit with the Sync review, so the next Enter starts an unreviewed sync | deviated | Asks-first guard, question, 250 ms guard, word clearing (bfcfb94c9); see "C-01: where a submitting page becomes current or ready". The Windows grant held-Y case passes at medium integrity (ef2e1011d); Ctrl+G's page actions send their key through the same guard (28e88e2fc); the M-44 words are done. Not tested: a failed hex recovery apply with F held (no fixture builds a failing apply; the apply's completion uses `Become`, the kind tested). |
| C-02 | P1 | 1 | TUI and desktop (all platforms) | Compare and Sync pair names exactly on case- or normalization-insensitive file systems, so Mirror can remove the target's only copy | deviated | Built in a helper worktree and merged (e516df490): `NameEquivalence` decides per target folder, keys pinned to Unicode 16.0.0, platform lookups behind `IFolderNameFacts`, the planner honours the verdicts, the Mirror removal looks its folder up again. The sync review shows twins as two names (d536d6292). Not yet run on macOS, ext4 or tmpfs casefold, NTFS on Linux, xfs, real NFS, SMB, sshfs, ZFS or SFTP servers: the final three-platform run covers macOS. See Deviations (C-02). |
| H-01 | P1 | 2 | GUI disk usage | The results layout leaves the chart and table only leftovers | done | One navigation row, one summary line, a compact toolbar; chart and table share the rest (c7c565aab, test follow-ups b822bb66e). Helper branch, merged in a34e5f9bd. |
| H-02 | P1 | 2 | GUI disk usage | Chart colors carry almost no information, in every theme and every color mode | deviated | One fill set for every theme; the outline test rule changed (65a1eeb80). See Deviations (milestone 2). |
| H-03 | P1 | 1 | GUI disk usage | Esc closes the whole window, even while typing in a text box | deviated | Merged from a helper worktree (8c56f64f8): one Esc rule for memory, indexed and comparison tabs; a focused query clears, then leaves the field; the close key closes the current tab only, asking when it holds results. 7 tests pass at medium integrity. See Deviations (H-03). |
| H-04 | P1 | 2 | GUI disk usage (indexed view) | Clicking the chart does not move the table selection, so commands act on a different entry | done | An indexed chart click selects the table row (fe3f38607). Merged in a34e5f9bd. |
| H-05 | P1 | 2 | GUI disk usage (indexed comparison) | Every inspection disables the focused list, so keyboard navigation loses focus | done | Comparison lists keep focus while a row is read (d37d2261b). Merged in a34e5f9bd. |
| H-06 | P1 | 1 | TUI | Archive password prompts drop capital letters and ignore Backspace | deviated | One `TerminalSecretField` for all six secret prompts (archive open, folder, add, delete, edit, server question): Back, Ctrl+U, text with Shift or AltGr, zeroed buffer (a3297533f). End-to-end: the open prompt unlocks a 7z encrypted with "Secret1" typed with Shift and corrected with Backspace; the four archive-writing prompts are covered by the shared field's unit tests and a guard that every prompt holds it. See Deviations (H-06, H-15). |
| H-07 | P1 | 1 | TUI | Background results are dropped while Help or a remote prompt is open, leaving 27 load sites stuck | done | Page stack, IsLive/Become, per-entry fields, F12 over any page, Operations children, G with refusal (cf4f556f0); confirm keys act through the C-01 question (bfcfb94c9); the Windows permissions and Registry loads land under Help (a2637ec15, Windows). The MTP load sites need a device and are not in the test matrix. |
| H-08 | P1 | 3 | TUI | The text viewer and file diff escape file content like names: TAB shows as `\u{9}`, and every `\` is doubled | deviated | Content as itself in the viewer and file diff (541b2b5ea): 8-cell stops counted from the line's start, `\` once, FileCat's escapes in an underlined escape tone, C marks tab starts; file diff in the removed and added roles; `-x` sets the stops (3103611c7). Not testable yet: every theme and the ANSI tier (M-37, M-45). See Deviations (H-08). |
| H-09 | P1 | 1 | TUI | A remote-edit Discard that finishes while Help is open leaves a blank page that only F10 leaves | done | Model-gone check on every return; remote-edit discard under Help (cf4f556f0) and archive-edit discard under Help (15b702b1a) tested. |
| H-10 | P1 | 1 | TUI (Windows) | Help says Replace keeps the old file in the Recycle Bin; on Windows the old file is deleted | done | Help's Replace paragraph says, on Windows, that the reviewed replace deletes the previous file once the incoming one is in place (f5fed72e9); the review-side warnings came with M-44 (a6eec5b42). Test: `Help_says_what_replace_does_to_the_previous_file_on_each_system`. |
| H-11 | P1 | 1 | TUI | The recovery page says "No interrupted jobs found." while it is still scanning, and after the scan was refused | done | Scanning, Scan failed and Done states; C waits for the scan, and says when it failed (e63f9f799). Tests: `TerminalInterruptedScanTests`. |
| H-12 | P1 | 1 | TUI | Destructive and undo reviews cut paths and names at their end, hiding the part that tells them apart | deviated | One helper for review names and paths (a3f639c07): Delete (list and From line), Undo steps, Bulk Rename preview, copy review Source and plan path, server permanent-delete list. Default-ignorables, U+2800 and a name's own `…` escaped; UTS #39 look-alikes flagged on local and server deletes; F3 full names on each review. See Deviations (H-12, H-17, M-66). |
| H-13 | P1 | 1 | TUI | File diff prints exception text unescaped, and nothing at the frame level stops control characters | done | File diff escapes exception text where it is set; `TerminalFrame.Put` turns C0, DEL, C1 and the listed bidi controls into `\u{…}` escapes, and debug builds report each catch (7e196e0fd). Tests in `TerminalControlGuardTests`. |
| H-14 | P1 | 1 | TUI (all platforms) | Terminals' own key bindings swallow FileCat keys on every platform; the advertised Ctrl+Shift+W can close the host pane or a FileCat tab | deviated | Host table from environment variables and Terminal.Gui's kitty answer; Help, every key row and the copy review's mapping hint show a taken chord as its plain route; Ctrl+Shift+W no longer advertised without the kitty protocol; ? for Help, the C menu with Help, Key capture, Operations, Quit and the chords' actions; Alt+1…Alt+0 as F1…F10; Ctrl+G page actions; Shift+Home/End/PgUp/PgDn on macOS Terminal; Ctrl+Backspace as Backspace without the kitty protocol (28e88e2fc, a3297533f). Not run in the real terminals (the spec's Check). See Deviations (H-14). |
| H-15 | P1 | 1 | TUI (Windows, non-US keyboard layouts) | Text typed with AltGr may be dropped, and the plain-key fallbacks are not plain on non-US layouts | deviated | `TerminalInput.IsTypedText`: no modifier or Shift; on Windows Ctrl+Alt (AltGr) and Alt with a non-alphanumeric character (an ESC-prefixed AltGr chord); used by every text field and the panels' plain keys (a3297533f). Fixture tests cover unmodified, Shift, AltGr and ESC-prefixed deliveries; Windows Terminal and conhost with Czech and German layouts were not run (no windows on the owner's desktop). See Deviations (H-06, H-15). |
| H-16 | P1 | 1 | TUI (Windows) | Windows ACL rule removal identifies the rule only by number, raw SID and hex mask, so Y can remove a different rule | deviated | Merged from a helper worktree (396750652): the U form lists every rule of its capture (account and SID, rights in words, inheritance); the choice binds SID, mask, flags, its place among identical entries and the ACL digest; the approval shows the DACL before and after; a changed digest is refused. Removal tests pass at medium integrity. See Deviations (H-16). |
| H-17 | P1 | 1 | TUI (Windows) | On Windows, every path separator is shown as `\\` | deviated | Component-aware path evidence, Windows paths with single separators, archive members, MTP objects, server and Registry value names escaped by their own rules, separator look-alikes escaped; text fields on Windows show `\` as itself; the terminal plan records the exception (a3f639c07). Round trip and injectivity tested; Windows frame test for the panel row, copy and delete reviews. See Deviations (H-12, H-17, M-66). |
| H-18 | P1 | 1 | TUI | A server question from a background connection takes the screen from any page, and one stray letter trusts a new host key | deviated | Questions show at once only while the person waits on that server from the page in front with no input since; others wait, counted on the status line (or the title or key row), listed first in Operations, opened with Enter; Ctrl+L to a waiting question's server shows it; no deferral before the first Ctrl+L, no single semaphore; `trust`/`CHANGE` in either case, then O (until exit, remembered in memory by host, port and fingerprint) or R; 250 ms guard (5c357da3c). Matched by server, not by an AsyncLocal call token; see Deviations (H-18). |
| H-19 | P1 | 1 | Desktop (outside this review's scope; found while checking I-12) | Run a command for each item can hand its command the wrong file: cmd.exe garbles quoted names, a name starting with `-` acts as an option, and commands can run outside the item's folder | deviated | Merged from a helper worktree (97c21714c, 7 commits): end-to-end through cmd.exe, CommandLineToArgvW and /bin/sh with an argv probe; Windows Terminal model. 128 tests pass on Windows after the merge. See Deviations (H-19). |
| M-01 | P1 | 2 | GUI disk usage | No visual hierarchy: every action is an equal gray button, and Analysis actions is an inline row instead of the planned menu | done | With H-01 (c7c565aab); the entry menu of M-12 (349d98852). Merged in a34e5f9bd. |
| M-02 | P1 | 2 | GUI disk usage | After scanning one folder, results open at a synthetic "All locations" level whose table has a single row | done | A single scanned folder opens on its children (0748c5797). Merged in a34e5f9bd. |
| M-03 | P1 | 2 | GUI disk usage | Engineering wording on every surface slows reading | done | Plain wording (0fcfb8546). Merged in a34e5f9bd. |
| M-04 | P1 | 2 | GUI disk usage | The "Partial results" badge shows during every running scan, and on every scope after it | done | "Scanning · results so far", then the coverage of the scope on screen (26c5e59c8). Merged in a34e5f9bd. |
| M-05 | P1 | 2 | GUI disk usage | Coverage details lists counters, but never names what was not read, why, or what to do | done | Memory view (1d28f64e6); private-index view (cccbb7eb4, merged in 9e825c5f6). See Deviations (milestone 2) and the batch 2 section. |
| M-06 | P1 | 2 | GUI disk usage | The treemap stops after four levels and skips tiles under about 100×90 px, hiding large deep files | done | Treemap opens folders by area, 4x4 px tiles (328b74513). Merged in a34e5f9bd. |
| M-07 | P1 | 2 | GUI disk usage | The table lacks the basics of a disk-usage table | deviated | Memory view (557abc4bf); private-index view (7a6bbc9a4, merged in 9e825c5f6): a page of a longer level shows each row against the level's total. See the batch 2 section. |
| M-08 | P1 | 2 | GUI disk usage | The chart and the table show different levels, and arrow keys jump the selection to a top-level item | deviated | A deep tile click shows it among its siblings; the chart moves with the table (9226eaa89). See Deviations (milestone 2). |
| M-09 | P1 | 2 | GUI disk usage | A setup form comes before any result and speaks implementation | deviated | Disk usage on a panel folder scans at once; options fold away (e68188a41). See Deviations (milestone 2). |
| M-10 | P2 | 4 | GUI disk usage | The sunburst always reserves four rings, so a shallow scope is a small thin donut without labels | deviated | The sunburst draws as many rings as there are levels; wide segments carry their name, a narrow focused one a callout (helper, 93805d104). A dense or small chart names only the callouts that fit beside its rings (see "M-10, review rounds 3 and 4"). |
| M-11 | P2 | 4 | GUI disk usage | Table columns disappear between about 900 and 1080 px | done | The inspector shows only where the table keeps every column beside it (helper, 0099c0f95). |
| M-12 | P1 | 2 | GUI disk usage | Tiles, segments and rows have no context menu | done | One entry menu for tiles, segments and rows: right-click, Shift+F10, Menu key (349d98852). Merged in a34e5f9bd. |
| M-13 | P2 | 4 | GUI disk usage | A scan shows no progress bar or estimate, and the layout jumps while it runs | deviated | Progress in the summary line; a bar only for whole-volume scans; its test uses a stand-in capacity (helper, 5bfd04645). |
| M-14 | P2 | 4 | GUI disk usage | Rescan all drops the panel display filter in the original tab | done | A tab running Rescan all keeps its panel filter (helper, 06b263826). |
| M-15 | P2 | 4 | GUI disk usage | The chart/table splitter snaps back on the next refresh | deviated | The dragged split is kept per window for the session, not in settings (helper, 5c664293a). |
| M-16 | P2 | 4 | GUI disk usage | Save…, Compare…, Open saved…, History… and Export become disabled with no visible reason | deviated | Unavailable commands say why; the comparison views' own save and export buttons are not covered (helper, a188bf849). |
| M-17 | P2 | 4 | GUI disk usage | History rows do not say which location was scanned | deviated | History reads each inventory's manifest for its location; the catalog stays readable by 1.0.0 (helper, 1a44981e3). |
| M-18 | P2 | 4 | GUI disk usage | Typing a bare drive such as "C:" scans the current folder on C:, not the drive | done | "C:" scans the drive's root; a path that took a current folder is reviewed first (helper, b354c9b24). |
| M-19 | P2 | 4 | GUI disk usage | The memory table's mark checkboxes have no accessible name, and rows read as bare value lists | deviated | Mark boxes and rows have readable names; the NVDA spot check needs the Windows VM (helper, 08c4dc576). |
| M-20 | P3 | P3 | GUI disk usage | An invalid query leaves "· applying filter" in the headline forever | done | An invalid query shows its error in the headline (helper, 298b975d7). |
| M-21 | P3 | P3 | GUI disk usage | Enter in the Save name box cancels the save without a message | done | Enter in the Save name box says nothing was saved; both Open dialogs open by default (helper, c2a70b6a0). |
| M-22 | P3 | P3 | GUI disk usage | After the Save, Open saved, Compare or Export dialogs close, focus lands on the tab strip | done | The keyboard returns to the command once it is enabled again (d388b8d6e). |
| M-23 | P3 | P3 | GUI disk usage (indexed view) | Indexed tabs ignore most keymap commands | done | Private-index tabs resolve keys through the shared keymap (6b844cbfc). |
| M-24 | P3 | P3 | GUI disk usage (indexed view) | Enter does not apply an indexed query, and unrelated changes silently apply the typed text | done | Enter, Case sensitive and uncertain results apply the query; a "Not applied" marker shows while the box differs (a63d8644e). |
| M-25 | P3 | P3 | GUI disk usage (indexed view) | The indexed coverage chip doubles as the general status line | done | The coverage chip has its own line apart from the status line (40f0acad3, fea134534, f7cc4ecb0). |
| M-26 | P3 | P3 | GUI disk usage | History → "Open observations" creates a window FileCat does not track | done | History opens an entry as a tab of the managed Disk usage window (989b31ac8). |
| M-27 | P1 | 3 | TUI disk usage | Esc discards the finished analysis without asking, even from the issues list | done | Esc keeps the analysis for D; Esc in the issues list returns to the table; X discards after asking (8c33398b3). |
| M-28 | P1 | 3 | TUI disk usage | In deep folders the scope line hides the current folder, its total and the coverage | done | Total and coverage lead, the path keeps its end; tested at 60×18 and 80×24 (8c33398b3). |
| M-29 | P1 | 3 | TUI disk usage | Coverage counts are global, but printed on every scope's line | deviated | Per-scope counts and "(+N elsewhere)" (8c33398b3). See Deviations (M-27 to M-30). |
| M-30 | P1 | 3 | TUI disk usage | The hard-link group row always sorts last, while its members show 0 B | deviated | Group rows sort by value; members marked H with the size they share (8c33398b3). See Deviations (M-27 to M-30). |
| M-31 | P2 | 4 | TUI disk usage | Leaving disk usage leaves its status on the panels, with a wrong hint | done | Esc leaves no disk-usage hint on the panels; their focused item's line shows (c10756a60). |
| M-32 | P2 | 4 | TUI disk usage | Disk usage re-sorts the scope on every render and was never tried on a large folder | deviated | Rows sorted once per tree and scope, presorted off the loop (9e41b28ad). The memory-only analysis stops near 58,000 paths, so the million-path check read 56,886; the heading now says so. |
| M-33 | P1 | 3 | TUI | At 80×24 the dual-panel view shows names only, while 60–79 columns show more | deviated | Compact Size and Time columns at every width from 60, Alt+T for full, long and brief listings, the heading keeps its count (f4face359). See Deviations (M-33, M-34). |
| M-34 | P1 | 3 | TUI | Marked items show a count, but not their total size | done | The marks row totals marked files and counted folders and names the uncounted ones; Ctrl+Space counts folder sizes (f4face359). See Deviations (M-33, M-34). |
| M-35 | P1 | 3 | TUI | The viewer does not behave like a pager | deviated | less's keys, `?` backward search, `:` go-to, `-S` wrap, `-N` numbers, `-x` stops and `F` follow (3103611c7); PTY tests check each key's resulting top line and follow within one second. See Deviations (M-35). |
| M-36 | P1 | 3 | TUI | Prompts have no Tab completion and no history | deviated | Up/Down history in Location, destination, filter and masks; Ctrl+P/N in Find; Tab completion in Location and the destination; history in terminal-history.json (bc29ba456). See Deviations (M-36). |
| M-37 | P1 | 3 | TUI | The visual hierarchy is flat | deviated | One cursor bar, ruled titles, key chips, type colors, block bars; some call sites keep the default role mapping (look helper, merged in ec180be0d). |
| M-38 | P1 | 1 | TUI | A compare that finishes while Help is open leaves a stuck "Waiting…" page, and Esc then reports a cancel that did not happen | done | Compare status says "Compare finished: N differences marked"; finished under Help is tested (cf4f556f0). |
| M-39 | P1 | 3 | TUI | The terminal has one fixed look; the desktop has eight themes | deviated | Theme picker, precedence, System, user themes; no §3.9 reply guard; the desktop keeps its own palette, with a drift test (look helper, ec180be0d). |
| M-40 | P1 | 3 | TUI | Truecolor is detected only through COLORTERM, so Windows terminals, SSH and tmux usually get 16 colors | deviated | The §3.5 depth ladder except step 10 (XTGETTCAP is not sent) (look helper, ec180be0d). |
| M-41 | P1 | 1 | TUI | F1 on the Interrupted page resets it | done | Help no longer reopens the Interrupted page; job 4/5 kept under Help and a second Operations (cf4f556f0). |
| M-42 | P1 | 1 | TUI | The copy-cleanup outcome is clipped before its path, erased by the first arrow key, and swallowed under Help | done | The outcome no longer switches pages under Help (cf4f556f0); it shows whole in its own wrapped area with the kept path as path evidence, survives navigation keys, F3 shows it in full, the next action ends it (3835d4989). The test drives the outcome through `ShowCleanupOutcome`: a cleanup that keeps a path needs a pending copy whose artifact changed, which no fixture builds. |
| M-43 | P1 | 1 | TUI | A background remote question wipes the shared text field and drops pending results | done | The question has its own field (H-07, cf4f556f0) and waits instead of taking the screen (5c357da3c); the copy review under it keeps its field and plan. |
| M-44 | P1 | 1 | TUI | Destructive confirmations use different words and keys | done | One rule (Words.cs) on every review in scope, case-insensitive, then Enter; Sync asks delete then replace; apply-to-all replace; download replace; hex finish/rollback; cleanup and archive recovery delete (a6eec5b42). Not run end to end: the archive recovery removal of a retained previous version (no fixture builds that journal state) and MTP and Registry deletes on a device or a Windows medium-integrity run. |
| M-45 | P1 | 3 | TUI | The 16-color palette, which most terminals get, breaks on common color schemes | deviated | The ANSI theme with the §3.6 tables; the only measured palette is the Windows console's (OSC 4 not asked) (look helper, ec180be0d). |
| M-46 | P2 | 4 | TUI | Below 60×18 the whole interface is replaced by a resize notice | done | From 40 x 12 to 60 x 18 one panel browses and the viewer reads; reviews wait; PTY tests at the three sizes (3ebfe271d). |
| M-47 | P2 | 4 | TUI | Vi and Emacs navigation keys do not work, and single letters are commands that collide with them | deviated | Optional vi keys through "navigation": "vi", a translation layer, the : palette, remappable movement ids (vi helper, merged in 43b0366b8; c48145d7b). |
| M-48 | P2 | 4 | TUI | There is no type-ahead jump in the panels | deviated | S jumps to the first match as the name is typed, prefix before substring; Enter keeps, Esc restores (d7fa2dccc). Session tests, not PTY. |
| M-49 | P2 | 4 | TUI | Help is a long prose atlas that cannot be searched and always opens at the top | deviated | Help opens at its page's section, `/` finds text with n/N, each section starts with a key table (cc879e15e). Session tests, not PTY. |
| M-50 | P2 | 4 | TUI | Ctrl+C copies on the panels but cancels elsewhere, and nothing reaches the real clipboard | deviated | Copy path, Copy name, Copy hash; local routes, OSC 52 opt-in, escaped form, Ctrl+C named where it stops (c4c09a7fc). PTY test for OSC 52; live clipboard round trips at the final check. |
| M-51 | P2 | 4 | TUI | Checksums never compute SHA-384, although SHA-384 values parse | done | Every kind includes SHA-384 (8fca6cebf). |
| M-52 | P2 | 4 | TUI | Past 4 GiB the hex editor and viewer draw the cursor, marks and search hits one cell off | done | Every offset has its last offset's digits; the cursor, staged marks and hits follow (9a5ef27f2). |
| M-53 | P2 | 4 | TUI | Archive pages drop problem text after 2–4 wrapped lines without an ellipsis | deviated | A shared message area marks a cut with the cut mark and F3 shows the whole message in every stage (0c44c266f). See Deviations (M-53). |
| M-54 | P2 | 4 | TUI | Archive Add's REPLACE conflict choice behaves exactly like ASK | deviated | REPLACE takes a typed word, then replaces without asking (453f68b3f). See Deviations (M-54, M-61, M-62). |
| M-55 | P2 | 4 | TUI | Long working-set names lose the "> " selection marker, so under NO_COLOR the selection is invisible | done | The marker is drawn apart; only the title gives way, keeping its end (f5f29cf0c). |
| M-56 | P2 | 4 | TUI | Esc in a detail sub-view cancels the whole review on some pages and means "back" on others | deviated | Esc goes back one level everywhere; the ACL, mode and grant reviews re-read the object (a64b1aa42). See Deviations (M-56). |
| M-57 | P2 | 4 | TUI (Windows) | The clipboard hint says Ctrl+V, which Windows terminals turn into a text paste that the panels ignore | deviated | B pastes the file buffer; a paste on the panels says so (d0636acea). Not checked live in Windows Terminal. See Deviations (M-57). |
| M-58 | P1 | 1 | TUI | Quit → Stay returns to the panels from most pages, without closing the page it left | done | Quit is an overlay; Stay returns to the page as it was and closes nothing; tested over the cleanup confirmation (cf4f556f0). |
| M-59 | P2 | 4 | TUI | The cleanup confirmation, a destructive page, cannot scroll and inherits the previous page's scroll offset | deviated | Path evidence and a 60x18 test; the scrolling was already there (e699161c4). See Deviations (M-59). |
| M-60 | P2 | 4 | TUI | The Quit dialog has a dead hint, incomplete reasons, clipped text and a silent F10 | deviated | One ActiveWork record feeds HasActiveWork and Quit; F12 named; F10 during a cleanup says why (9337b5988). See Deviations (M-60). |
| M-61 | P2 | 4 | TUI | The Decision page shows line breaks in job messages as a literal `\u{A}` | deviated | A message's own line breaks start lines, each escaped (453f68b3f). See Deviations (M-54, M-61, M-62). |
| M-62 | P2 | 4 | TUI | A single Ctrl+Q on the host-key trust or password prompt rejects it and opens Quit | done | Two presses, as elsewhere; the first shows the hint and keeps the question (453f68b3f). |
| M-63 | P2 | 4 | TUI (Windows) | The Registry value edit approval never shows the old data | done | Old data beside the new; raw values as spaced bytes on both sides (adcbecf47). |
| M-64 | P2 | 4 | TUI | Operation details clip the failure counts | done | Counts lead with failures and skips, packed onto as many rows as needed (c20935dcf). |
| M-65 | P2 | 4 | TUI | Screen readers and magnifiers cannot follow the focused row: the cursor is parked at (0,0) | deviated | The cursor rests at the focused row as a steady underline; FILECAT_CURSOR=visible or hidden (66ed5545b). In a live VTE the cursor and VTE's accessible caret, which Orca reads, rest on the focused row (vte-m65-check.py); runs with Orca and NVDA themselves are open. |
| M-66 | P2 | 1 (twins) / 4 | TUI | Unicode beyond basic names is unexamined: emoji sequences, right-to-left names, ambiguous-width glyphs, conhost fonts | deviated | Twins in milestone 1 (a3f639c07); the rest in 8dfa39397, 1e2b85c94 and 9ad678ef6: modes, the reply guard, the width probe, right-to-left names, grapheme clusters; checked live in VTE. See M-66 (milestone 4). |
| M-67 | P2 | 4 | TUI | Long names are cut at their end with "...", hiding the extension | deviated | Names cut in the middle, keeping the extension (8b164a6d0). See Deviations (M-67). |
| M-68 | P2 | 4 | TUI | The Operations selection is an index, so C or P can act on a different job | done | Selection by job identity; a key on a job that left the list does nothing and says so (abd7e3d67). |
| M-69 | P3 | P3 | TUI | Find results copy the whole result set twice every 150 ms while it grows | done | ResultSet.SnapshotFrom and Rewrites in Core: a refresh copies only appended results, and reads the set again after a removal or replacement; at a million results the slowest refresh is 5.5 ms against 215 ms before (FILECAT_TEST_FIND_SCALE=1). The page already drew only its visible rows. |
| M-70 | P3 | P3 | TUI | Checksums have no file cap, and every redraw rebuilds all rows under the hashing lock | done | At most 10,000 files; a redraw builds only the rows on screen (7dae33c2f). |
| M-71 | P3 | P3 | TUI | Linux ACL: Esc on the rule form while the rule is being prepared leaves the ACL page stuck on "Reading…" | done | Esc while a rule is prepared reads the ACL again (c2a707ee4). |
| M-72 | P1 | 1 | TUI | On a changed host key, Shift+O and Shift+R are typed into the CHANGE field instead of acting | done | A changed identity takes `CHANGE` and a new one `trust`, in either case; O and R act with or without Shift once the word is complete (H-18 commit). Test: `A_changed_key_accepts_shift_o_after_change_typed_with_caps_lock`. |
| M-73 | P3 | P3 | TUI | Remote-edit commit with an unchanged server file: an invisible field takes typing, and Enter is then refused | done | The commit stage feeds typing and pastes to its field only where the field is shown (a changed or missing server file); an unchanged one commits on Enter, whatever was typed before. |
| M-74 | P3 | P3 | TUI | Remote-edit failure messages point to the desktop's "File → Edit sessions", and the kept path is clipped | done | A failed private edit names the kept folder whole and says "E lists retained edits", in the terminal's words; Core gives the message in parts beside the desktop's text, which is unchanged (`RetainedCreationPartsKey`). The server edit page wraps it on the rows below its field, F3 shows the rest; the archive edit page uses the same words (f402fb619). See Deviations (P3 terminal items). |
| M-75 | P3 | P3 | TUI | With LANG unset, names are escaped as ASCII and there is no override | done | --charset utf-8|ascii and FILECAT_CHARSET, named in Help, Key capture's glyph line, the usage line and the manual pages; a PTY test with no locale. |
| L-01 | P2 | 4 |  | Two path counts with two meanings | done | One count, files, split in its help (helper, 5bfd04645). |
| L-02 | P2 | 4 |  | At 380×430 toolbar buttons are cut in half, and below 640 px the chart controls stay active with no chart | done | Whole rows of buttons; below 640 px the chart switch says why it is off (helper, bdbf9faaa). |
| L-03 | P2 | 4 |  | Raw enum names reach visible text | done | Recorded states read as words (helper, 7ca2bb357). |
| L-04 | P3 | P3 |  | Analysis tabs look like hyperlinks and are all named "Analysis N" | done | Tabs named after their scope (the location's name, "+ N more"), with how they came ("rescan", "refresh", "saved", "imported", "comparison") and " · N" for a repeated name, numbers never reused; drawn as the panels' tabs, in every theme (b87ed2237). Renders: [l04-tabs-Classic.png](evidence/ux-p3-gui-20261210/l04-tabs-Classic.png), [l04-tabs-ClassicDark.png](evidence/ux-p3-gui-20261210/l04-tabs-ClassicDark.png). |
| L-05 | P3 | P3 |  | Dialog buttons say "Close coverage details" and "Close capacity" | done | Information dialogs (Coverage details, Volume capacity, Resource limits, the inspector) close with "Close" (f14047ee6); review dialogs keep their action labels. |
| L-06 | P3 | P3 |  | The desktop has no default shortcut for Disk usage | done | Alt+Shift+D, free in every context, opens Disk usage on the active panel's folder; the menu shows it (6ac5010e7). |
| L-07 | P3 | P3 |  | The same things have different names | done | "Disk usage" everywhere (window, commands, contexts, close question); both tab kinds say Up, Save…, Open saved…, Files, State, and the private-index table orders from its column headers (2613761f9; test follow-up 61b55db83). |
| L-08 | P3 | P3 |  | Volume capacity's difference sign reads backwards | done | "Reported used minus observed" (f14047ee6). Found along the way: since M-02 the figure never showed in a single-location analysis's default view; it does now (c40a200d1). |
| L-09 | P3 | P3 |  | "Other small items" shows the generic inspector text, and Mark current members then marks the whole folder | done | The inspector explains the bucket and what its commands do (e9e7b0376). Verified first: Mark current members already marked only the bucket's members; a test pins it. |
| L-10 | P3 | P3 |  | Units differ between surfaces | done | One formatter: binary units on every surface, Files as paths, exact bytes in the comparison rows', totals' and inspector's details and the cleanup review's details (a5d59ba9a). |
| L-11 | P3 | P3 |  | The indexed "Review marked entries" dialog names its page buttons "Previous/Next basket entries" | done | "Previous/Next marked entries" (e723c84fb). |
| L-12 | P3 | P3 |  | Setup messages mislead | done | Blank rows are left out (with their exclusions following their rows), the messages say what is wrong and "above", and the only row's Remove is off with its reason (5bf949030). |
| L-13 | P3 | P3 |  | The indexed view says "Applying the query…" for any rebuild | done | Each rebuild names its change ("Measuring by Files…", "Grouping ready…", "Order ready…"), several at once "Applying the changes…" (f49e266de). |
| L-14 | P3 | P3 |  | A long scope heading is cut with no tooltip | done | The cut heading is whole in its tooltip and accessible name, with the captured folders above it; the private-index view too (818bdcd52). |
| L-15 | P3 | P3 |  | Rescan, Refresh branch and Open recorded result each take two Tab stops | done | A command's frame takes the keyboard only while the command is off; Tab then reaches the command itself (a117ac07c). |
| L-16 | P3 | P3 |  | The comparison query box has a fixed 310 px width | done | Checked first: the old 310 px box did not clip at 360 px (it wrapped onto its own row) but stayed 310 px in a wide window. It now sits on its own row and stretches, at least 180 px (150244ea8). See Deviations, P3. |
| L-17 | P3 | P3 |  | Copy path, Copy details and Copy summary give no confirmation | done | Every copy of the window says "Copied the path/details/summary… to the clipboard." in its tab's status line (caaddc7c5). |
| L-18 | P3 | P3 |  | Closing the last tab leaves an empty window | done | The last tab's own button closes the window as the close key does; a tab still opening keeps it until it arrives (c7322d9bc). |
| L-19 | P3 | P3 |  | "Disk usage…" while the window is hidden ignores the current folder | done | A hidden window comes back on the tab holding the panel's folder, or with a new tab for it (ad69562fa). |
| L-20 | P3 | P3 |  | The same saved item shows local time in one place and UTC in another | done | Recorded times in local time with their offset on every surface; default filenames in invariant ISO digits, Gregorian under any calendar (b775033d3). |
| L-21 | P3 | P3 |  | Switching tabs re-projects the whole analysis, and comparison inspection scans snapshots on the UI thread | done | Verified: each tab switch forced a full re-projection (14.5 s of background work at 1,001,001 paths), and the bases scanned both snapshots on the UI thread (71 ms per entry). Tabs keep their projection unless their data changed; the bases are read off the UI thread (f3c65d521; test follow-ups 2f8d5a8da, 61b55db83). See Deviations, P3. |
| L-22 | P3 | P3 |  | The cleanup review shows a static "0 included · N kept" and dead-ends when recycling is unavailable | done | The counter is gone; the review offers "Show selection in results" where it cannot act, and says why (a5d59ba9a). |
| L-23 | P3 | P3 |  | Three selection concepts compete: focus, marks and the review basket | deviated | The spec's example model, kept as three sets: focus for inspection, marks for actions (the focused entry when none), the basket as a kept copy of marks. Named alike in both views, said once at the counts; the inspector no longer explains it (011b8b80e). See Deviations, P3. |
| L-24 | P2 | 4 |  | The issue detail says only "could not be listed", with no reason and no next step | done | The detail gives the reason, what to do and how it is recorded, under "Issue N of M" (e61050774). |
| L-25 | P3 | P3 |  | The column headings are one cell left of their data | done | The header is written with the rows' format, at every width (4800e4255). |
| L-26 | P3 | P3 |  | Smaller rough edges on the disk-usage screen | done | "314 files", the folder's own name for the scope, and the panels' ls -F markers read off the loop (4800e4255). |
| L-27 | P3 | P3 |  | Export rough edges | done | Extensions in any case and .htm (Core and terminal), local-time name, scroll hint only when it scrolls, Enter confirms, asking first under C-01 (7e50343b3). See Deviations, P3. |
| L-28 | P3 | P3 |  | Below 60×18 any key says "Approval paused", even on pages with no approval | done | "Approval paused" only on pages with an approval; elsewhere "Enlarge the terminal to continue" (3ebfe271d). |
| L-29 | P2 | 4 |  | Status messages linger long after they stop being true | done | A message belongs to the key that set it; outcomes that arrive on their own stay until the panels take a key (c10756a60). |
| L-30 | P2 | 4 |  | Dense or misleading footers | done | Footers list only the keys that apply, by rank, two spaces apart; Operations and disk usage build theirs from the keys in force (8c63da45a). |
| L-31 | P2 | 4 |  | With Shift or Caps Lock, single-letter keys silently do nothing on the panels, Operations, Decision, Interrupted, cleanup, Quit and Help | done | Shift and a letter act as the letter on letter-command pages (bb68ac851). |
| L-32 | P2 | 4 |  | The terminal never shows free space | deviated | Free space on the marks row and in disk usage (efd1fed75). See Deviations (L-32). |
| L-33 | P3 | P3 |  | The viewer spends 7 of 24 rows on chrome | deviated | The status joined the header: the place (line, offset, size, encoding) on its third row, a message on the rule's row while it is news; 18 rows of content at 80x24 where 17 showed. The encoding reads "UTF-8", "ASCII", "UTF-16 LE BOM". `-M` is less's minimal view (f402fb619). See Deviations (P3 terminal items). |
| L-34 | P3 | P3 |  | For .bin and .img files, the focused-file line starts with "R Scan … for deleted items" | done | A disk image's focus line leads with its facts; "R scans it for deleted items" comes last. |
| L-35 | P3 | P3 |  | The hex editor header "0 changed, 0 touched / 8 MiB" does not explain the 8 MiB | done | The header says "staging limit 8 MiB". |
| L-36 | P3 | P3 |  | The marks row spends space on "Back N  Forward N" counters | done | Back and Forward counts show only when there is history to go to, and give way before the free space and the marks. |
| L-37 | P3 | P3 |  | Opening the hex editor leaves "Opening a protected hex editor…" in the status line | done | The opening message goes when the open ends, done or given up. |
| L-38 | P3 | P3 |  | Following a link is silently dropped if the panel refreshes meanwhile | done | A follow the panel overtook says so: "... was not followed: the panel changed meanwhile. Enter follows it again." Not tested: the race cannot be held in the fixture. |
| L-39 | P3 | P3 |  | In file diff, plain `n` moves to the previous hunk, the opposite of the viewer | deviated | n goes to the next hunk and N to the previous one, as in the viewer; p stays Paths, which file diff gave it first. |
| L-40 | P3 | P3 |  | The Find results footer drops F3 View, L Gaps and S Skip at 80 columns | done | Two key rows below 87 columns; a stopped search says why (fd857c47d). |
| L-41 | P3 | P3 |  | Find wording and separators | done | "1 reference", and relative folders in the native separator (ec848595a). |
| L-42 | P3 | P3 |  | Inside an archive, Find advises turning off "Inside archives", which is itself refused there | done | Inside an archive the advice is to clear Text (ec848595a). |
| L-43 | P3 | P3 |  | A search keeps running hidden after the form is reopened | done | Esc from the form returns to a running search; its gaps list no longer claims every folder was read (ec848595a). |
| L-44 | P3 | P3 |  | Hex recovery opened from Operations returns to the panels on Esc | done | Hex recovery Esc returns to where Y opened it (Operations or the panels), with the page stack (cf4f556f0). |
| L-45 | P3 | P3 |  | Checksums draws every file-name row emphasized | done | File rows in the path role and MATCH rows as success text, no cursor bars (look helper, ec180be0d). |
| L-46 | P3 | P3 |  | Working sets: the title is shown unescaped, and the footer says "Esc Panels" even when Esc returns to Find results | done | The set's title is escaped in its header; the key row names Find results as the way back when the sets were opened there. |
| L-47 | P3 | P3 |  | Archive Delete and Add show at most min(6, height − 17) roots | deviated | The root lists use every row down to the stage line (nine or ten at 80x24, three or four at 60x18), PgUp/PgDn page by the rows drawn, and "Roots 4-9 of 12" shows the position (baaa1c1e1). See Deviations (P3 terminal items). |
| L-48 | P3 | P3 |  | Viewer panning has no right-hand limit | done | Right stops with the last character of the widest line of the last frame in view; Left always goes back at once. |
| L-49 | P3 | P3 |  | The cut buffer outlives the move | done | A move submitted from the cut buffer's review empties the buffer once it completes; while it runs, B names the job; a copy keeps the buffer (baaa1c1e1). |
| L-50 | P3 | P3 |  | Archive pages show stale actions | done | Archive Delete, Add and Folder draw their keys and field cursors from the stage on screen; Esc while submitting points to F12 (baaa1c1e1). |
| L-51 | P3 | P3 |  | File diff says "Ctrl+R refreshes a panel before retry", but there Ctrl+R only repaints | done | The hint says the refresh is the panels': "Ctrl+R in the panels refreshes them". |
| L-52 | P3 | P3 |  | "Leaving this inspection; waiting for its read to stop." is never replaced | done | The waiting message gives way to the journal list's once the read stops. |
| L-53 | P3 | P3 |  | With exactly one mark hidden by the filter, A shows that hidden item instead of the focused one | done | A uses the visible selection (baaa1c1e1). |
| L-54 | P3 | P3 |  | Every keystroke in Bulk Rename starts an uncancelled on-disk check of up to 10,000 targets | done | The on-disk check waits for a 150 ms pause in typing, and a new rule cancels the check under way (450632b79). |
| L-55 | P3 | P3 |  | In operation details, PgUp and PgDn move one row more than is shown | done | Job details page by exactly the rows they list (baaa1c1e1). |
| L-56 | P3 | P3 |  | The Operations footer hides keys and mislabels one | done | Every key named, on a second key row where one is short; "I Interrupted"; PgUp/PgDn page the job list, whose position shows on the title row (baaa1c1e1). |
| L-57 | P3 | P3 |  | Decision page details | done | A conflict's keys fall back to shorter labels before any key is lost at 60 columns; a question's default reads in words; Retry has its key R where offered (EFS key wait). |
| L-58 | P3 | P3 |  | Interrupted page details | done | R is offered for a retained permission job on macOS too; the archive note promises C only where it can act (Linux and macOS, a qualifying journal) and says otherwise why nothing is removed; calls, verdicts and sources past the shown ones are counted; copy-job paths are quoted path evidence; verdicts and parts read as words (PermissionWords, shared with the desktop's report). |
| L-59 | P3 | P3 |  | The server transfer review shows a raw enum and a stale footer | done | Conflict rules in words ("Keep both, rename incoming"); a shorter row keeps the verify mode at 60 columns; F4 is named only where marks are hidden. |
| L-60 | P3 | P3 |  | Rename prompts behave differently | done | Server, archive, device and Registry rename prompts open on the current name with its stem selected; an empty Registry value name is refused (450632b79). |
| L-61 | P3 | P3 |  | After Quit → W (exit when idle) there is no way back and no lasting indicator | deviated | "[quits when idle: F10]" stays on every page where no message replaces it; F10 then offers "Enter Stay open"; commands that would start work say why they wait (450632b79). See Deviations (P3 terminal items). |
| L-62 | P3 | P3 |  | Smaller remote-edit issues | done | The commit review text wraps; Esc while sealing says what happens and a commit accepted as the page closed is announced; Save copy refuses a control character in the proposed name (f402fb619). |
| L-63 | P3 | P3 |  | Plurals and units | done | Many in the conflict sizes, job details, the MTP delete and Registry key delete reviews; the ACL editor's count says entry or entries. |
| L-64 | P3 | P3 |  | Miscellaneous labels | done | Below 60 x 18 Key capture's notice says Esc twice and the theme picker's says Esc, not F10 Exit; the Actions entry for A names what A opens on this system; the ACL key row says what each remove key removes at every width; a retained edit row leads with the file's name. |
| L-65 | P3 | P3 |  | Bulk Rename shows enum names, and Up/Down behave differently between forms | done | Case choices in words ("First letter upper"); Up and Down move between fields as in Find, and the preview pages with PgUp/PgDn. |
| L-66 | P3 | P3 |  | The mouse works only on the panels and in the viewer's wheel | deviated | The wheel and clicks reach the list pages; a double click opens as Enter does; reviews and approvals ignore the mouse (f402fb619). See Deviations (P3 terminal items) for the pages. |
| L-67 | P3 | P3 |  | Shift+F8 shows "Checking each item's identity… 0/1" with no progress during long folder scans | done | The permanent-deletion review shows the items counted so far and the folder being read (450632b79). |
| L-68 | P3 | P3 |  | The terminal has no quick view or preview pane, and cannot create links | deviated | Q shows the focused item in the TARGET panel's place (text, hex or a folder's facts); Alt+F6 reviews symbolic or hard links in the TARGET folder through the shared Create link job (cbbf11c6c). See Deviations (P3 terminal items). |
| I-01 | P1 | 2 |  | GUI disk usage and TUI disk usage | deviated | The cause is kept in the issue's code, not a new field (5052ae590). See Deviations (milestone 2). Merged in a34e5f9bd. |
| I-02 | P2 | 4 |  | GUI disk usage | deviated | Scan <panel folder>, volumes with used and free bars, recent folders from the panels' folder history, Options folded (helper, merged in 7ea894a3e). See batch 3. |
| I-03 | P2 | 4 |  | GUI disk usage | deviated | Tree table in the memory view: rows open in place, share of parent, every data column sorts, in step with the chart; the private-index view keeps one paged level (helper, merged in 7ea894a3e). See batch 3. |
| I-04 | P2 | 4 |  | TUI disk usage | deviated | N/S/F/T sort, P groups, counts and times, a widening bar, the whole name, D through the panel's bin review, R of a folder below as its own analysis (ceee81916). |
| I-05 | P2 | 4 |  | TUI disk usage | deviated | Up to four finished analyses kept as snapshots, their scans released; exporting a kept one needs R (535f5c507). |
| I-06 | P2 | 4 |  | TUI | deviated | --choosedir, the panel following the shell's last folder (Linux and macOS, not Windows), FILECAT_TITLE (5c63e365a). |
| I-07 | P2 | 4 |  | TUI | done | Alt+. toggles hidden items (Esc-prefixed too); ' and the Bookmarks command open a saved hotlist (15ed2544d). |
| I-08 | P2 | 4 |  | TUI | done | The Actions menu filters fuzzily as you type, in every mode (vi helper, merged in 43b0366b8). |
| I-09 | P3 | P3 |  | GUI disk usage | partial | Tile labels were there (pinned by a test); an opened folder zooms out of its tile where motion is allowed; the memory view's breadcrumb takes a typed path ("Go to…") (61b9d2bba). Missing: typing in the private-index view's breadcrumb, which has no lookup by name. The owner moved that remaining part to a later release on 2026-12-10; see Deviations, P3. |
| I-10 | P3 | P3 |  | GUI disk usage | done | A stacked bar beside the figures: this analysis's allocation, other used, free, neither (c40a200d1); evidence render from synthetic figures, 617c568bb. Render: [i10-capacity-bar.png](evidence/ux-p3-gui-20261210/i10-capacity-bar.png). |
| I-11 | P3 | P3 |  | GUI disk usage | done | The chart and table share the spare height (16 : 9, never below 300 and 420 px), one aligned heading, and unread contents above the amount in both inspectors (7442cf09d). Render: [i11-indexed-tall.png](evidence/ux-p3-gui-20261210/i11-indexed-tall.png). |
| I-12 | P3 | P3 |  | TUI | deferred | Needs handoff machinery the terminal lacks (a whole-key wait and input flush after the command, cmd.exe lines passed raw) and choices the spec leaves open (the opener's rules, the command line's key); see Deviations (P3 terminal items). On 2026-12-10 the owner scheduled it for the next release after 1.1.0 (decision D-59; Ctrl+O opens a shell meanwhile). |
| I-13 | P3 | P3 |  | TUI | done | The panels' heading reads "12/1,006 items"; disk usage and Find results put "12/345" at the end of a row where the list is longer than its rows (f402fb619). |
| I-14 | P3 | P3 |  | TUI | deferred | The owner moved syntax highlighting to a later release on 2026-12-10. It needs a grammar engine and lexer state from the file's start, which the byte-offset viewer does not keep; the spec names no grammar source, languages or token roles; see Deviations (P3 terminal items). |
| I-15 | P3 | P3 |  | TUI | deviated | FILECAT_ICONS=nerd puts a Nerd Font icon before each panel name; the theme picker lists the theme file's user themes before System (cbbf11c6c). See Deviations (P3 terminal items). |
| I-16 | P3 | P3 |  | TUI | done | Operations reads bytes as sizes and estimates in hours and minutes; the server delete review counts what each folder holds, off the loop (f402fb619). |

## C-01: where a submitting page becomes current or ready

The spec asks the change to list every place outside a page's own key handler that makes a page with a submitting key
current, or ready to submit. Each goes through one of four kinds, and a test covers each kind:

| Kind | Places | Test |
|---|---|---|
| A completion moves its page's entry (`Become`) | Comparing → Sync review (`FinishTreeCompareCore`, condition 1); Capturing → copy or delete review (`ReceiveCapturedDraftAsync`, `ReceiveCapturedDeleteDraftAsync`); the Windows grant, Linux ACL and mode forms → their reviews (`Prepare…Async`); Interrupted → cleanup confirmation and archive recovery review; panels → hex editor or its interrupted-save page (hex open); hex save → interrupted-save page; hex recovery apply → detail page (condition 1); disk usage export → disk usage | `Enter_held_across_the_switch_from_comparing_to_the_sync_review_starts_nothing`, `Enter_pressed_during_a_capture_…`, `Y_held_during_the_mode_preparation_…`, `D_held_while_the_cleanup_check_…` |
| A page becomes ready in place | copy review preparation (`ReceiveReviewAsync`), delete checks (`ReceiveDeleteReviewAsync`), server transfer preparation, a remote or archive edit's commit read (condition 1), MTP and Registry evidence loads, the pack probe, hex Save As destination review | `Enter_pressed_while_the_delete_checks_run_…`, `Enter_held_through_a_remote_commit_read_…`, `A_word_typed_while_the_permanent_delete_checks_run_never_counts` |
| An overlay closes onto it (`ReturnedTo`) | Help, Quit, Key capture, the Actions menu, a server question, Operations (and the pages Operations opens, unwinding) | `Enter_held_while_help_closes_onto_a_review_…`, `A_compare_that_finishes_under_help_…`, `…_under_quit_…`, `A_word_typed_on_the_sync_confirmation_is_cleared_…` |
| The terminal grows back to 60×18 | `Render` and `OnKeyCore` note readiness while too small | `A_review_whose_enter_was_dropped_while_too_small_asks_first_…` |

Review round 2 found that the second row's MTP, Registry, pack and hex Save As loads were not yet covered: `ReadyToSubmit`
answered "ready" for them, so a key held through the load submitted at once and a word typed during it stayed (the
device delete accepted a pasted `delete`). Since 2274e231f they are: the device upload, delete, rename and create
reviews, the pack review, hex Save As, the seven Registry reviews that load (delete value or key, edit, rename value or
key, copy value or key), and the archive add, delete and folder reviews and the archive and remote edits while they
prepare or read. The Registry create and new-value reviews load nothing after they open.

Review round 3 added the last two (merged in 56dcf080f):
- The extract review (F5 in an archive, and recovery and device copies) is ready once its source and TARGET checks have
  answered, well or not; an Enter that arrives while they run asks first once it is ready
  (`An_Enter_held_while_the_extract_review_checks_asks_first_once_it_is_ready`).
- Bulk rename (M) is ready while no preview is being computed for the current rules; an Enter during a computation asks
  first once the preview shows (`An_Enter_held_while_Bulk_rename_computes_its_preview_asks_first_once_it_shows`).
- An Enter that closes a sub-view during a wait (a pack's or an archive's details, an edit's paths) counts as a
  submitting key: the page asks first once ready; only the 250 ms swallow is skipped
  (`An_Enter_that_closes_the_pack_details_while_the_probe_runs_makes_the_review_ask_first`).
- A paste notes the page's readiness first, so a word pasted before a late page's first frame never counts
  (`A_word_pasted_before_the_device_deletes_first_frame_never_counts`).
- Ctrl+J and Ctrl+Enter on the remote and archive edit pages keep the 250 ms guard that F12 keeps
  (`Ctrl_J_on_the_edit_page_keeps_the_guard_that_F12_keeps`).

Review round 4 added two (merged in adaaabee2):
- A check's late answer that makes a submitting page current (the extract review from F5 in an archive, the pack
  review from Alt+F5, the server transfer review from F5 or F6) makes the page ask first, because its submitting key,
  pressed while "Checking" showed, went to the page underneath
  (`An_Enter_typed_while_the_extract_reviews_opening_check_runs_makes_the_review_ask_first`).
- Hex Save As's review joins condition 1: Enter on the path page opens it, so it asks first
  (`A_held_Enter_that_opens_hex_Save_As_review_asks_before_creating_the_copy`).

Review round 5 added one rule (merged in 3231b9a5c): a submit that waits for its own check opens no question (the Sync
review after Enter or Y, the export review after Y). `CanSubmitNow` is false while it waits, so the page takes the key:
the Sync review's Esc cancels the submit, and the export's goes back
(`No_question_opens_over_a_submit_that_waits_for_its_check_and_its_Esc_cancels_it`,
`No_question_opens_over_the_exports_Y_while_its_check_runs`).

## Deviations from the spec

### H-19 (helper worktree, merged in 97c21714c)

All live checks used harmless commands (echo, an argv probe, `cd`). Deviations and additions:

1. **The Windows Terminal model has a fifth step.** Windows Terminal's source (`ConptyConnection.cpp`) expands
   `%variables%` in the rebuilt command line before starting it, so under `wt` a line with a defined `%VAR%` is refused.
   The source confirmed the spec's other four steps, and that `wt.exe` passes its arguments through (`wt/shim.cpp`).
2. **Under `wt`, a line without spaces is passed in its own quotes**, or "gives back exactly" would refuse lines like `dir`.
3. **Shell mode refuses placeholders where the command's own text would undo the quoting** (an addition: live,
   `x^"a&echo INJECTED&.txt"` ran `echo INJECTED`). For cmd.exe: inside the command's quotes, touching one of its quotes,
   after an escaping `^`, or after `\"`, `^"` or `""` inside quotes; for `/bin/sh`: inside quotes or backquotes, or after
   `\`, `$`, `${` or `~`.
4. **Stronger `%` handling for cmd.exe.** cmd.exe expands `%NAME%` before it reads carets: live, the value `a%` with the
   template `{name}OS%` printed `"a"Windows_NT`. A value that ends in `%` gets `""` after its last `^%`, and every value
   is quoted when the template itself writes `%`.
5. **QuoteCmd also handles a literal `"`** (possible in Linux or remote names), written `\^"`.
6. **Two quoted values side by side are joined**, not written as `""`, which `CommandLineToArgvW` reads as a literal quote.
7. **A leading `-` inside a word is refused**, as specified; stricter than program mode, and the message suggests `{file}`.
8. **WSL in a `\\?\C:\` folder is still refused**, though the Check showed it translates there: one rule for UNC and
   `\\?\`. The Check: `wsl.exe -e pwd` from `\\localhost\C$\...` prints "Failed to translate" and starts in the Linux
   home folder; from the `\\?\C:\...` form of the same folder it lands correctly.
9. **"Delayed expansion on" is simulated with `/V:ON` before the planned switches**, not by setting the Registry, which
   would change every cmd.exe the owner runs during the test; a control without `/V:OFF` shows the test can fail.
10. **Shell mode accepts only cmd and sh/posix**; other shells (powershell, pwsh, bash) are a plan problem instead of
    silently running `/bin/sh`.
11. **Paths with `%` are built under Temp**, because items need an existing folder and tests must not name a user's
    profile; the literal strings run in the quoting tests.
12. **Not run:** Windows Terminal's own profile shell opened in a share, because no terminal window may open on the
    owner's machine.
13. **Words a program parses again take only plain names** (an addition from review rounds 2 to 5;
    `CommandReaders`). Shell mode quotes a name for the shell that runs the line, and program mode passes it as one
    argument, but some programs parse a word again as code or as a command line of their own. There a name like
    `x;touch pwned` would run code, so such words take only plain names: letters, digits, `.`, `_`, `-`, `/`, `:` and
    `\`, and no `\` where the reader takes it as an escape. Each reader names its own way out, one that works.
    - **Which words:** only those a program parses again, found by parsing its options as it does: clusters (`-Bc`,
      `-pe`, `-lc`, `-oc`), values attached to their option (`-e'…'`) or given as `--opt=value`, long options
      shortened to a prefix, options after operands where the program reorders them (GNU sed, util-linux script, su, R,
      make), a lone `-` or `+` in a shell, and `--`. Where a grammar leaves doubt, the reading checks more words: bash's
      and zsh's readings of `-o` are both taken, csh's word after `-c` is code whatever it is, and an option the grammar
      does not know may take the next word, so scanning goes on where a code option follows. A shell's arguments after
      its `-c` code, a script's arguments and pwsh's `-File` (its default) pass names as they are. Round 3's version
      refused `python script.py {file}`; round 4's refused `sh convert.sh {name}` and missed `perl -pe`; round 5's
      missed `sh -c - …`, `bash -oc pipefail …`, `sed file -e …`, `--expr=` and `env -S "-i sh -c"`.
    - **Shell mode** splits the line as its shell does: commands start after `;`, `&`, `|`, `&&`, `||` and `(` (also
      inside a word, as in `cd .;ssh`), inside `$( )`, backquotes, `<( )` and `>( )`, also within `${ }` and
      `$(( ))`, and after assignments, `exec`, `command` and the keywords that start a command. bash and dash read
      `&>` and `$'…'` differently, so both readings are taken. A reader's words end with its own command: `scp` after
      `&&` is not ssh's. Under cmd.exe each word after `if` is read as the start of the command it guards, and
      `for /f` runs the text in `('…')` as a command line.
    - **Input:** a name the line sends into a program's input (a pipe, a here-string, a here-document) is refused where
      that program runs its input as code: a shell without `-c` or with `-s`, an interpreter given neither code nor a
      script, cmd without `/c`, PowerShell's `-Command -`, `awk -f -`, and ssh without a remote command. Even a plain
      name would run there as a command. Into xargs without `-0`, `-d` or `-a` only plain names without `\` go, as it
      splits its input at blanks and quotes. A script made by a process substitution (`bash <(echo {name})`) takes no
      name at all.
    - **Outside the readers, in shell mode:** a placeholder after `$'` is refused, because bash reads `$'…'` as one
      string with escapes and dash as `$` and a quoted string; a placeholder in a here-document is refused, because the
      shell expands `$( )` and backquotes there.
    - **On Windows:** a name holding a character the ANSI code page lacks and brings, by best fit, to ASCII punctuation
      or a space (U+02BC to `'`, U+02BA to `"`, U+01C0 to `|`) is refused in every command, because a program that reads
      its command line in the ANSI code page receives that punctuation. A character brought to a letter (`ř` to `r` in
      code page 1252) is not refused; such a program then opens another name than the item's.
    - **The readers:** POSIX shells, csh and tcsh (`-c`), fish (`-c`, `-C`), cmd (every word), Windows PowerShell
      (`-Command`, its default, and `-EncodedCommand`), pwsh (`-Command`, `-CommandWithArgs` and `-EncodedCommand`;
      both read the en dash, the em dash and the horizontal bar as dashes), wsl without `--exec`, ssh, autossh and rsh
      (the remote command, and options naming a command), inline code (python `-c`, perl `-e -E` and `-F -M -m` in their
      own word, ruby `-e`, node and bun `-e -p`, deno eval, php `-r -B -R -E`, lua `-e`, osascript `-e`, R and Rscript
      `-e`, julia `-e -E`), awk's program, `-e`, `--source` and `-W source=`, sed's script (also refusing `/`), make's
      operands with `=` (`$` only) and `--eval`, su, runuser and script `-c`, flock `-c`, sg's command, sudo `-s` and
      `-i`, watch without `-x`, env `-S` (whose string env reads again, options included), parallel's command, runas's
      program string, and in a shell line eval, trap and cmd's call. In Perl code a name must also stand inside quotes,
      since a bare `qx:id:` runs a program.
    - **Wrappers** run a command that is read the same way: env, nice, nohup, sudo, doas, pkexec, time, timeout,
      ionice, chrt, taskset, stdbuf, xargs, flock, unbuffer, caffeinate, setsid, chroot, sshpass, strace, ltrace,
      valgrind, xvfb-run, unshare, nsenter, firejail, systemd-run, torsocks, proxychains, catchsegv, busybox, exec,
      command, builtin, find `-exec`, docker and podman exec, kubectl exec, and cmd's start. Past eight wrappers, the
      rest is read as one command line.
    - **Beyond the planner** (the owner's stopping rule: no review round of this check after round 5; what it leaves
      is recorded here): any other program receives its words as they are. One that evaluates an argument itself is
      outside what the planner can know: a script that calls eval, `python -m timeit`, gdb `-ex`, vim `-c`, docker
      run's command, a legacy scp's or an old rsync's remote path, a program named by a variable or `$( )`, a wrapper
      not listed above, and an option a program adds in a later version. So is a program that reads its input as code
      by a path the planner does not model (`. /dev/stdin`, a script operand made by a process substitution after other
      operands). On the safe side, some ordinary commands are refused: a name inside `q( )` or a regex in Perl code
      (only quotes count), `/` in a sed script, a path that macOS's BSD sed would read as its script after `-i`, and a
      script's options named like its interpreter's code options after an option the grammar does not know.


### C-02 (helper worktree, merged in e516df490)

The full notes, with the Done-when table and every test count, are in the helper's hand-over note
(`side-session-notes/.../C-02-notes.md`); the deviations:

1. **One-way pairs.** Pairing can differ by direction (a plain NTFS source against a case-sensitive target, ext4
   against vfat), while the compare has one list of rows. Two spellings confirmed by one side's lookup only are one
   row; the other direction gets "one-way": files are planned apart (copy one, Mirror removes the other, as that
   target's exact names say), and a folder pair is held back with everything below it, reported, never lost.
2. **Normalization is FileCat's own** (`NameKeys`, Unicode 16.0.0, generated from the Unicode data compiled into Git
   for Windows' Perl 5.42.2), not `string.Normalize`, which runs the system's ICU (older Unicode on this Windows) and
   throws on U+FFFE, U+FFFF and unpaired surrogates that NTFS names can hold. "NFC alone" is the canonical
   decomposition, which merges the same names. The terminal's twins, default-ignorables and skeletons use the same
   tables since 92a6414a8.
3. **NTFS does not map dotless ı to I here** (the spec's Check): a lookup of `ı.txt` beside `I.txt` finds nothing. The
   wide key still reads them as one, which is safe but holds that pair back without need.
4. **File IDs over SMB do not count** on the Windows redirector and macOS smbfs (not checked); Linux cifs counts them
   only with `serverino`.
5. **Probe answers are reused per device** only for local file systems with one case rule; network, FUSE, SFTP,
   bcachefs and overlayfs folders are each probed. Probes and lookups run only where they can change the outcome.
6. **tmpfs without `FS_IOC_GETFLAGS`** (Linux before 6.0) counts as having no casefold folders.
7. **Names the target cannot hold** are neither grouped nor looked up; the planner's unsafe-name check reports them.
8. **A lookup that cannot run** (a lost SFTP connection) counts as found: the names are held back and the compare
   still completes.
9. **`SyncContext.IgnoresCase` and `Propose(targetIgnoresCase)` are removed**: the front ends no longer decide case.
10. **Display:** a paired row's reason names the right's spelling, and reasons quoting look-alike names add their
    code points; the terminal sync review escapes normalization twins (d536d6292).

Scale (100,000 source-only names, fake latency, 16 lookups at a time; floor 6.25 s at 1 ms, 187.5 s at 30 ms): SMB
1 ms 14.6 s (WSL) / 7.2 s (Windows), SFTP 1 ms 10.7 s / 7.2 s, SMB 30 ms 195.8 s / 202.7 s, SFTP 30 ms 193.1 s /
193.4 s. At 30 ms, 100,000 new names over a network take over three minutes before the review shows; the Comparing
page shows "Checking names in the target: n of N" meanwhile, and names in folders the plan creates cost no lookups.

### H-14 (28e88e2fc)

1. **The host is read from environment variables only.** Yakuake and Guake (which take F12) cannot be told from Konsole
   or other VTE terminals by their variables and are not in the table; Konsole's Ctrl+PgUp/PgDn and Alt+digit are the
   spec's "likely" and are listed. Every table entry is unverified in its host (the spec's Check): no terminal window may
   open on the owner's desktop.
2. **An unidentified host gets one Help paragraph** naming every plain route, instead of every chord shown with its route
   in place, which would have overflowed the 60-column key rows.
3. **What is filtered:** Help, every page's key row (through the frame's last row) and the copy review's mapping hint.
   Other inline hints name F2 to F9, which no host in the table takes.
4. **Ctrl+Shift+W keeps its binding.** Without the kitty protocol it arrives as Ctrl+W, which FileCat cannot tell from
   Close tab, so there is nothing to unbind; it is no longer advertised there, and Alt+W is named instead.
5. **The viewer's F-key actions** (F8 encoding) have no new plain-letter route yet; the viewer's other actions already use
   plain letters.
6. **Under Zellij** (which takes Ctrl+G) the page-actions menu has no route; its entries are reachable by their own keys.
7. **"Esc cancels at once"** after the startup queries is the existing behaviour and has no new test.

### H-18 (5c357da3c)

1. **A question is matched to the waiting page by its server, not by an AsyncLocal call token.** FileCat's I/O
   scheduler runs provider calls on its own threads without the caller's execution context, so a token would not reach
   the connection that asks. The key that starts a page's own call (Ctrl+L, entering or rereading a server folder,
   opening a server file) records the server, the page then in front and the input count; a question about that server
   shows at once while that page is still in front and nothing was typed or pasted since. A question from another
   connection to the same server during that wait shows too: the page's call waits on that server's single connection
   attempt anyway. Keys typed into a server question do not count as input for this rule.
2. **Trust until exit is keyed by host, port and fingerprint** across the session's profiles, so a second address for
   the same server (sftp:// after sftp+agent://) does not ask again either.
3. **The waiting count is on the panels' status line**, and on other pages at the free end of the title row or else
   the key row; it names F12 (a host that takes F12 is H-14's).
4. **Esc on an opened question rejects it**, as before; it does not put it back in the queue.
5. **Not tested:** a job's pooled connections asking three times (the trust-until-exit memory is tested on the
   interaction and through a reconnect), and the ZIP-password interleaving of the Done-when (covered by the rule that any
   input since the call makes a question wait, which the tests exercise with Tab and typing).

### H-16 (helper worktree, merged in 396750652)

1. **The choice binds the U form's capture, not M's read.** When the rules changed between M and U, the form and the
   approval say so and the person picks from the current list; any change after that list was read is refused (by the
   digest, by preparation's revision, or by the job before it writes).
2. **NTFS will not store two identical entries** (every write path tried dropped the duplicate on build 26320), so
   "which of the identical entries" is tested on parsed descriptors, not on a file.
3. **Additions:** Up/Down choose the next removable rule, PgUp/PgDn scroll, the chosen rule stays in view after a
   resize, and non-basic masks spell out every right (`DescribeRights`, `DescribeAppliesTo`).
4. **Account names show `DOMAIN\name` with one backslash** (as H-17 does for paths), also on M's page.
5. **Left as they were:** Help's line on U, Y as the approval key (not in M-44's list), C-01 and the grant (G) review.

### H-03 (helper worktree, merged in 8c56f64f8)

1. Only the four query boxes clear on Esc; location boxes, exclusion lists and read-only inspectors keep their text.
2. With no chart (Table view, narrow windows, Table-mode comparisons) Esc focuses the table; on the setup form, the tab
   header.
3. "Asks when that tab holds results" is read literally: saved, imported or history results also ask, with a "Close tab"
   default; temporary work keeps the preserving question. A setup tab closed at once at first; since review round 2
   (dd2e8275d) one whose typed locations or folder exclusions differ from what it opened with asks first ("Close
   Analysis 1?": "Discard and close" / "Keep open", the default), by key or by its close button, because a second Esc from
   a location box closed it and discarded that work. An untouched setup tab still closes at once. Closing the whole
   window by its title bar does not ask about typed setup work: that is a deliberate close of everything, as elsewhere in
   FileCat.
4. Closing the last tab by key closes the empty window; the "Close analysis" button (L-18) is unchanged.
5. A remapped close key acts inside a text box only if it is a function key; plain Esc there follows the text-box rule.
6. Clearing an indexed or comparison draft query does not apply it (M-24).
7. Indexed tabs now handle Esc (part of M-23).
8. Tests are in `tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Escape.cs`, where the disk-usage fixtures live.

### H-06, H-15 (a3297533f)

1. **The four archive-writing password prompts have no end-to-end test.** Reaching them needs an encrypted archive that
   the terminal fixture's archive backends can rewrite; the prompts now share one field whose keys are unit-tested, and
   a reflection test fails if any prompt keeps a buffer of its own.
2. **"Alt plus a character only AltGr produces" is approximated** as Alt plus a printable character that is neither an
   ASCII letter nor a digit, on Windows only. Reading the active layout (`VkKeyScanEx` with the console's layout) needs
   the console window's thread; a terminal session cannot load another layout without side effects on the owner's input
   settings. No FileCat command uses Alt with punctuation, so nothing is taken for text by mistake.
3. **Ctrl+Backspace counts as Backspace while the kitty protocol is off** (part of H-14), normalized once where keys
   enter the session, so every text field, the secret field, the panels' Parent and disk usage's Bksp get it.
4. **Not run:** Windows Terminal and conhost with Czech and German layouts (the spec's Check of what ConPTY sends for
   AltGr): no window may open on the owner's desktop.

### H-12, H-17 and M-66 twins (a3f639c07)

1. **Names on review pages are quoted** (`file    "a.bin"   3 B`), so a leading or trailing space shows; a delete test
   expected the bare name.
2. **Rows that still read alike are marked, not repeated on extra rows.** The spec allows either. A row whose visible
   cells (after NFC, as Terminal.Gui writes them) equal another's starts with `≈` (`~` in ASCII), and the list's last row
   says "Names marked ≈ differ beyond the visible part; F3 shows them in full." A list with a name cut in the middle says
   F3 shows it whole. Every review the finding names has F3 for its full names.
3. **The ASCII cut mark is `..`** (M-67's choice), not `…`, which an ASCII screen draws as one `.`, so `…tail` read as a
   dot file.
4. **Look-alike prototypes come from the ICU Windows ships** (ICU 72.1, Unicode 15.1), read through
   `uspoof_getSkeleton` by `eng/unicode/generate_terminal_confusables.py`; nothing was downloaded. Default-ignorables and
   the skeleton's NFD are C-02's Unicode 16.0 tables, so characters new in 16.0 have no look-alike prototype (a
   residual).
5. **Where look-alikes are flagged:** local deletes (Trash and permanent) compare each name with every entry of its
   folder, enumerated off the owner loop (at most 200,000 entries per folder); server permanent deletes compare with the
   listed server folder. A folder that cannot be read adds no flags and says nothing. Undo and Bulk Rename are not
   flagged: an undo step acts on an identity-bound effect of an earlier operation, and a rename deletes nothing.
6. **A `\` inside an archive member or MTP object name shows as `\u{5C}` where `\` also separates** (Windows); `\\` there
   read as two separators around an empty name, so a member ending in `\` and one starting with it rendered alike. Where
   only `/` separates, and for Unix, SFTP and FTP names and Registry value names, it stays `\\` as the spec says.
7. **Names shown alone use `NameEvidence`** (status lines, the detail line, Properties, Registry value names, server and
   member names): on Windows `PathEvidence` would have shown a `\` inside a server or archive name as a separator.
8. **Text fields on Windows show a typed `\` as itself**, with the same `u{` rule (an addition: the copy review's
   Destination field showed `C:\\Users\\…`).
9. **Normalization twins in panels** are found per listing as entries arrive; only non-ASCII names are kept, and an
   ASCII name finds a non-ASCII name whose canonical form it is (the Kelvin sign's `K`). Since 92a6414a8 twins use
   C-02's canonical key, so every system finds the same twins; only the detail line's "NFC" label asks .NET.
10. **"In the bytes written to the terminal"** is tested as the frame's rows differing after NFC, which is what Terminal.Gui
    writes; there is no byte-level harness of its output.
11. **The Registry undo step's text** (`RegistryChangeRunner.Describe`) stays one plain row, cut at its end; the frame
    tests are Linux-only and do not cover it.

### H-08 (541b2b5ea; `-x` in 3103611c7)

1. **Every theme, `ANSI` and monochrome** cannot be tested yet: the terminal has a dark and a light palette and
   NO_COLOR, but no theme set (M-37) and no ANSI tier (M-45). The tests check the frame's escape tone, and
   `Program.WithEscape` gives every palette the escape attribute: the secondary color, underlined (underline alone
   under NO_COLOR). M-37's attribute snapshots will cover it per theme.
2. **Widths.** Stops count cells as `TerminalText` counts them today: ambiguous-width characters as one cell, and ZWJ
   and VS16 inside an emoji as names count them. Counting ambiguous characters as two where M-66 says so comes with
   M-66's remaining part.
3. **"Configurable"**: no terminal settings file exists, so the stop is set with less's `-x` in the viewer (8, 4 or 2
   cells, M-35's option prefix) for the session, and file diff uses the same stop. It is not saved.
4. **The narrow glyph tier** does not exist yet (M-45): the marker is `>` wherever the screen is ASCII (a non-UTF-8
   locale), and a literal `>` is then escaped while markers show.
5. **File diff's pan limit** counted a tab as its old escape (6 cells); it now counts expanded cells, cached per hunk,
   tab stop and marker setting (`The_pan_counts_the_cells_a_line_is_drawn_in` caught it).

### M-35 (3103611c7)

1. **vi mode's `:` command palette** belongs to M-47; here `:` opens the go-to prompt.
2. **Additions**: `f` pages forward (less's own key), and `Q` closes too (M-47: command letters take either case).
   `p` keeps "previous", and every other key the viewer had stays.
3. **`n` after `?`** repeats the search in its own direction, as less does: after `/` that is "`n` next, `N`
   previous", the spec's wording; after `?`, `n` goes on backward and `N` forward. The found message and the search
   prompt's key row say which.
4. **Wrap mode.** `j`/`k`/`e`/`y`/`d`/`u` move by file lines (a part of at most 4 KiB of a longer line), not by
   screen rows; Space, `f`, `b`, `G` and the screen fill count wrapped rows. A line that does not fit fills the rows
   left and the next page goes on from there, as in less; a line's further rows leave the gutter blank (as `less -N`).
5. **Follow** reads the held file again four times a second (no change notification) and shows the last screen. Line
   numbers are not counted while following (the gutter shows an ellipsis until a key stops it). Esc and Ctrl+C only
   stop following; any other key stops it and then acts. Following stops when the viewer leaves the page stack.
6. **`?` and Help.** In the viewer `?` is the backward search (M-47: "in every mode"), so it no longer opens Help
   there (H-14's list of pages). On a terminal that keeps F1 and Alt+1 (GNOME Terminal) the viewer has no Help key;
   Help opens from the panels.
7. The key rows name `n/N` and `:` (and `-S Pan` while wrapped); Help's VIEWER section lists every key.

### Found along the way: exit teardown (437a4f581)

At exit the owner loop stops before the session is disposed, and a result it drops disposes its work's token source;
the session's teardown then cancelled that source and threw, which stopped `Dispose` halfway. The H-08 viewer test
hit it when it ended during a search. Every cancel of such a source now tolerates disposal (37 sites);
`TerminalTeardownTests` reproduces the exit (3 of 3 runs failed without the fix). No finding covers it, so its commit
message names the area instead of a finding ID.

### M-36 (bc29ba456)

1. **Compare has no text field**, so it has nothing to recall; its Tab and arrows keep moving between its toggles.
2. **"Open provider locations"** are completed from the provider locations open in the panels' tabs and the locations
   entered before; Tab does not list a server's folder.
3. **What is remembered:** a location once it opened (a local one as its full path), a copy or move destination once the
   job was accepted (rename and duplicate names are not), an applied filter, a mask, and Find's Names (unless `*`) and
   Text once the search started. Panel find (S) and the other prompts keep no history: the spec does not name them.
4. **Up and Down skip** entries equal to the text shown, so each press changes it; past the newest, the text typed before
   comes back.
5. **Local completion** lists at most 1,000 matches from the first 100,000 names, off the terminal loop; dot names only
   when the typed part starts with a dot; case as the platform's file systems usually compare (exact on Linux). Links are
   named in a destination but never completed into, and Location offers folders only.
6. **The file:** `terminal-history.json` in the settings folder (the private fixture's root in tests), at most 100 entries
   a prompt, saved through `JsonFileStore` (atomic, private) under the shared writer claim and merged with what another
   session saved. In memory only when elevated or root, without a settings folder, or when the file is newer, too large
   or unreadable (it is then never replaced).
7. The Find form's key row names Ctrl+P/N where it is wide enough (from about 100 columns); its note names them at every
   width.

### M-27 to M-30 (8c33398b3)

1. **M-27:** a scan still running when Esc returns to the panels goes on in the background. X works from the table only
   (in the issues list it would hide the question). The analysis is kept until X, R or a D in another folder replaces it.
2. **M-29:** counts under a folder come from the listed issues. Where the analysis lists only a sample, the unlisted ones
   count as elsewhere, so a folder's own count can be low; the analyzed folder itself always shows the totals.
3. **M-30:** the size a member shares is its file size; the shared row counts the bytes once in the chosen measure.
   Folders' own blocks ("Directory allocation") also sort by value now.

### M-33, M-34 (f4face359)

1. **Columns:** Size takes 5 cells and the time 6 below 52 and 66 cells of panel width (the full 7 and 12 above); they
   give way only below 12 name cells, which no panel of a 60-column or wider terminal reaches. The long listing's mode
   and owner come from the batched facts reader: blank until read, and only in local folders. The brief listing is one
   column of names, not mc's multi-column brief view. The listing mode is per panel and not saved.
2. **Heading:** where the compact columns leave the names little room, the heading drops the word "Name" before it cuts
   the item count (tests caught "1,006..." in the dual view).
3. **M-34:** the total is exact below a mebibyte and in binary units above; "at least" where a counted folder had
   unreadable parts. Folder sizes use the desktop's `DirectorySizer`, which does not stop at mount points; Ctrl+Space is
   mc's key, with the shared "Count folder sizes" command (remappable) and an Actions entry as other routes.
4. Tests that read names or the marks row at 80 columns changed with the narrower name column: the hostile-name diff
   test reads the panel at 200 columns, and the compare test checks each side's count.

### M-54, M-61, M-62 (453f68b3f)

1. **M-54:** the spec says REPLACE is "already behind a typed confirmation"; in the terminal it was not. It now asks for
   "replace" (or "move and replace" when the roots move) before Enter, and the job then replaces without asking. The
   change is in the shared archive backend, so the desktop's Replace choice also stops asking a second time.
2. **M-61:** lines split only where the request's own path holds no line break; otherwise the message stays escaped
   whole, so a Unix name with a line feed cannot start a line that reads as FileCat's. A link target or exception text
   inside the link-copy question is not covered by that check (its path is): a residual, listed for the review.

### M-59 (e699161c4)

1. The page already reset its scroll when it opened, scrolled with PgUp and PgDn, and kept the typed word, its field and
   the way out on the bottom rows (from the M-58 and M-42 work); the commit adds path evidence and the 60×18 test.
2. Trailing spaces show as `\u{20}` in every path and name evidence, not only on this page: as spaces they vanished at a
   row's end and where wrapping broke a line, and Windows' own APIs drop them.

### M-60 (9337b5988)

1. Each source of active work is covered on the shared `ActiveWork` record that both `HasActiveWork` and Quit read: a
   test sets each source alone and checks that Quit names it, in words no other source uses. A PTY test drives one
   source live (a running copy) with F12 and the 60×18 fit, and another checks that every source at once fits Quit's
   14 rows at 60×18, one reason to a row.
2. "Finished jobs are still updating the panels" is named only when no job is working or deciding: a working job holds
   its panel's origin until it ends, so the line would otherwise show beside every running job.
3. F10 or Ctrl+Q during a cleanup check, a cleanup removal or an archive recovery says why quitting waits on the page in
   front, in that page's own message line (the panels' status line is not shown there).
4. F12 already reached Operations from Quit through the global overlay keys (H-07); the key row now names it.

### M-57 (d0636acea)

1. Not checked live in Windows Terminal or conhost, because a terminal window cannot be opened on the owner's desktop.
   B is a plain letter that every terminal sends as itself; a Linux PTY test checks B and a bracketed paste. Whether
   conhost brackets a paste is still open, for the final check.
2. A paste on the panels also says that B pastes the file buffer and Ctrl+L takes a path; the spec asked only to keep it
   inert and to name B in the hint. Ctrl+V still pastes the buffer where the terminal sends it as a key.

### M-56 (a64b1aa42)

1. The Linux ACL, mode and Windows grant reviews have no F3 details. Their tests press Esc on the review and find the
   form, with the id, SID, rule number or mode typed and the kind, rights and scope chosen.
2. Going back from those reviews reads the object again: the prepared review consumed its capture (its native binding)
   and cannot be prepared again. The form shows at once and takes keys when the read lands; if the entry cannot be read
   again, Esc closes the flow as before. A default ACL removal (X) came from the ACL page, so Esc returns there.
3. In details, the key line says "Esc List" (or "F3/Esc Review") instead of offering to cancel; the three permission
   reviews say "Esc Back". Tests that pressed Esc on these pages expecting the old exit now walk back one level at a time.

### Milestone 2: desktop disk usage (helper branch, merged in a34e5f9bd)

The helper's own notes, with every test name and count, were kept beside the session's notes (M2-notes.md); the points
that differ from the spec:

1. **I-01:** the OS error's class is kept in the issue's code (`enumeration-access-denied`, `-not-found`, `-in-use`,
   `-device-unavailable`, `-link-loop`, `-name-too-long`, `-io-error`), not in a new field of `AnalysisIssue`, so saved
   inventories, history and the indexed store need no format change; `enumeration-unavailable` stays the unknown cause,
   and older records read as before. A file whose own details could not be read keeps its generic code.
2. **M-05, M-07:** done for the memory view. The indexed (private index) view's Coverage details and table read paged
   dataset queries and need their own readers: they are in the M4 desktop batch. Reveal of an unread scanned root is
   refused with a reason, as there is no captured parent to select it in.
3. **H-02:** the boundary test required every outline color to stand 3:1 against both the fill and the panel, which no
   single color can do with full-strength fills on dark panels. It now checks that the tile's edge stands 3:1 off its
   fill, the tile 3:1 off the panel through its edge or its fill, and focus and mark rings 3:1 off the panel, two-tone.
   The chart export's legend squares are in the M4 desktop batch.
4. **M-08:** a click on a deep tile brings the table to the tile's folder with the tile selected, and the chart moves
   with it (chart and table share one scope); Back returns. The spec's alternative, I-03's tree table, is not built.
5. **M-09:** the command starts the scan at once; the spec's alternative (a large "Scan ‹folder›" button) is not built in
   addition, and the form's Start keeps its "Start analysis" caption. "Always show options before scanning" is saved as
   `AnalysisPreferences.AlwaysShowOptions`, off by default.
6. **H-05:** 37 waits in the indexed comparison tests used an enabled list as "the read finished", which is no longer
   true; they wait for a test accessor, `DiskSpaceWindow.ComparisonReading`. H-04 and H-05 add test counters for
   inspections.
7. Not run in milestone 2: macOS, and the Windows real-input harness and warm-shell measurement, which run only in the
   disposable VM (the harness was updated for the new layout).

### M-53 (0c44c266f)

1. F3 shows the whole message through each page's own detail view where it has one: the archive edit's paths page (now
   offered whenever there is a message, with the notice first) and the archive addition's path details (notice first);
   elsewhere through the full-text overlay that reviews use for full names, wrapped at words.
2. The acceptance test reaches the Failed stage through a test hook, `ArchiveEditFailureForTests`, which makes the direct
   edit's preparation meet an access error as the reader words one. A real unreadable archive gave either that long
   .NET message or a short native "errno 13" one, depending on which layer read first, so it could not test the cut.

### M-67 (8b164a6d0)

1. "Keep the full name reachable with F3": on the panels F3 views the file, as before. The whole name is in Properties
   (A); the focused item's line now uses the same middle cut, so it keeps the extension too.
2. Disk usage cuts its names the same way and keeps a hard link's shared note whole. The unused three-dot middle cut was
   removed.

### L-32 (efd1fed75)

1. Where the marks row is short, the totals go first, then the free space; the marks, the history counts and the pending
   decisions keep their places. At 60 columns the single-panel row has no room for it; the active panel's free space
   joins its summary from about 70 columns.
2. Each panel's figure is read at background priority and kept for ten seconds or until the panel changes folder, so a
   slow network mount never holds a frame.

### Found along the way: a test race (f13c6ffc4)

Six tests pressed F5 and then F7 (the review's rate limit) at once. The capturing page takes no key but Esc, so under load
F7 was dropped and the wait for "1 MiB/s" timed out. They now wait for the review first.

### M-48 (d7fa2dccc)

The acceptance test asks for a PTY test; the session tests drive the same key handler and rendering that the PTY host
feeds (the host adds only key decoding, which other tests cover). They type `not`, see the focus on `notes.md` before
Enter, and see Esc return to the original row. A prefix match wins over a substring match.

### M-65 (66ed5545b)

1. The resting cursor is a visible steady underline by default, not a hidden one. Terminal.Gui parks a hidden cursor at
   (1,1) whatever FileCat asks, and a raw position write is overwritten by its next frame, so a hidden cursor could not
   sit on the focused row. FILECAT_CURSOR=visible shows the terminal's own shape there; FILECAT_CURSOR=hidden hides it in
   the corner. FileCat sends DECSCUSR 0 on suspend and exit, because the toolkit does not restore the shape.
2. The frame tests assert the cursor position on every list page. The NVDA check (Windows Terminal) and the Orca check
   need a screen reader on a desktop; they are part of the final check, on the test VMs.

### M-49 (cc879e15e)

1. The searches ignore case, as the viewer's do; n and N themselves keep their case (n next, N previous), the reading of
   "case-sensitive, as in the viewer" that M-47's letter-case rule gives.
2. Session tests instead of PTY tests, as for M-48.
3. Under F1 a search has its own field, so the page under Help keeps what was typed in its own field.

### M-50 (c4c09a7fc)

1. Keys: Copy path and Copy name are the shared registry's commands, Ctrl+Shift+C and Ctrl+Shift+N, so terminal-keys.json
   can move them; most terminals keep those chords for themselves, so the Actions menu (C) lists both as their plain
   route. Copy hash is F5 on Checksums, where Up and Down now pick a hash instead of scrolling a line.
2. Copy path covers local items (a search result's own folder included) and the server path on an SFTP panel. Inside an
   archive, on a device or in the Registry there is no path another program could open, so the action says so; Copy name
   works there.
3. The local writers run off the owner loop and report when done. The Win32 route opens the clipboard with a
   message-only window of FileCat's own, destroyed at once. Unix programs pass the editor handoff's trust check, and a
   refused one is named in the message.
4. Evidence: the PTY test runs the real host under util-linux script and sees exactly the path's and the name's OSC 52
   sequences over SSH with FILECAT_OSC52=1, and no OSC 52 byte without it. The test assembly replaces the default
   writer, so no test touches a real clipboard. The live round trips run only with FILECAT_TEST_LIVE_CLIPBOARD=1, and
   each pasted back exactly the path copied (accents and CJK in it): Win32 in the Windows runner VM's own session
   (PowerShell Direct), pbcopy in the Mac's CI account (not the owner's), xclip on a private Xvfb display and wl-copy in
   the Ubuntu VM's GNOME session (wl-clipboard unpacked into a private folder, not installed). The pbcopy run first pasted
   back "r√©sum√©": the clipboard programs now run in a UTF-8 locale (e02d11fec).
5. Without colour, MATCH rows on Checksums are no longer in reverse video, so only the picked hash is.

### Milestone 4, desktop disk usage (helper branch, merged in 0f7404d60)

1. M-13: the bar and percentage appear only for whole-volume scans, never go down and wait at 99% until the end; the test
   for them uses a stand-in capacity sample, because a test cannot scan a whole volume. Core's progress now carries
   ObservedBytes, ObservedFiles and ObservedFolders, and reports arrive in the order they were taken (one cause of two
   flaky tests; the other, Open recorded result during a preview rebuild, now waits for that rebuild).
2. M-15: the dragged split is kept per window for the session, not saved to settings.
3. M-16: unavailable commands say why in their tooltip and accessible help, and the status line says it when the keyboard
   reaches one; commands that can never work in a view are hidden. The comparison views' own save and export buttons are
   not covered.
4. M-17: the history catalog holds no location, and changing its format would break the released 1.0.0 reader, so the
   history page reads each listed inventory's first record (at most 256 KiB) for the scanned location.
5. M-19: the NVDA spot check needs the Windows VM; it is part of the final check.
6. Still open: I-02 (the start view has no source for recent folders: AnalysisPreferences is documented as holding no
   private scope data, and history locations must not become scan targets; this needs the owner's decision), I-03 (the
   tree table, a new control), M-05 and M-07 in the private-index view, and M-22 to M-26; the helper is on the last
   three groups.

### Terminal look package (helper branch, merged in ec180be0d)

1. §3.9 startup queries: only OSC 11 is asked, once per process; OSC 10, OSC 4, XTGETTCAP, the mode queries and the
   width probe are not sent, because without the full reply guard extra replies could arrive as typed keys. So the only
   measured palette is the Windows console's color table, step 10 of the depth ladder never upgrades, and the narrow
   glyph tier comes only from FILECAT_GLYPHS.
2. No 256-color output: a 256-color terminal gets the ANSI tables and 16-color codes, as §3.5 allows for now.
3. One palette source: the data was copied into FileCat.Application, and a drift test keeps it equal to the desktop's
   ThemePalette, which the desktop still uses.
4. The Windows console's own color table also decides a light background, between OSC 11 and COLORFGBG.
5. Some call sites keep the default tone-to-role mapping (other reviews' From and To lines, most refusals); the frame
   layer derives titles, the "!" of destructive titles and key chips (parsed from each key row's text).
6. Still needs a live check: Windows Terminal, conhost in a window, ssh with tmux, GNU screen 4.x, Solarized and Nord in
   a real terminal, macOS Terminal and iTerm2, gsettings for System, and bold under Windows Terminal's intenseTextStyle.

### M-70 (7dae33c2f)

Checksums refuse more than 10,000 marked items at once, as Bulk Rename caps its rows. A redraw copies each file's result
under the hashing lock and builds only the rows on screen. With 10,000 files H took 6.5 ms and, while they were hashed,
the median frame 1.7 ms and the median Down 0.1 ms; 10,001 marked items were refused in under 0.1 ms (Linux, WSL).

### M-32 (9e41b28ad)

1. The sorted rows and the issue counts are kept per tree (a rebuild or another measure is a new tree) and per scope, and
   the tree builder sorts the shown scope off the terminal loop. The host still renders a change twice (HasChanges, then
   the draw); with the rows cached both renders are cheap, so that stays.
2. Found by the check: the terminal's memory-only analysis stops near 58,000 paths (each entry reserves at least 2 KiB of
   a budget all scans share) and said "Done". The heading now says "Scan limit at N paths; totals partial", and until the
   tree built after the scan shows it says "Summarizing…" rather than "Done" over an earlier tree. The million-path check
   (100,000 children and 1,000 x 1,000 files, FILECAT_TEST_DU_SCALE and FILECAT_TEST_DU_TREE) therefore measured on the
   56,886 paths read: Down 0.43 ms, PgDn 0.46 ms, M at most 1.1 ms, the slowest frame as a measure arrived 21 ms. Reading
   a million paths needs the desktop's indexed scratch storage in the terminal: a follow-up of its own.

### M-46 and L-28 (3ebfe271d)

1. From 40 x 12 to 60 x 18 the panels, the viewer and its prompts, Help and Quit draw; the panels take only the arrows,
   PgUp/PgDn, Home/End, Enter, Backspace, Tab, F3, F1 and Ctrl+R (and the mouse), and any other key says it needs 60 x 18.
   Every other page waits behind the notice.
2. The PTY tests send F3 as CSI 13~: Terminal.Gui reads SS3 ESC O R as the reply to its startup cursor query, which a
   test PTY never answers. A real terminal answers it first, so F3 in SS3 form works there.

### I-04 (ceee81916)

1. ncdu's C and M are Stop and Measure here, so the file-count order is F and the time order T.
2. D in the table opens the item's folder in the ACTIVE panel and the bin review F8 opens there, then returns to the
   analysis; the analysis is not updated in place, and R reads it again.
3. R in a folder below the top reads that folder as an analysis of its own, keeping the whole one (I-05); ncdu refreshes
   the folder inside the whole tree, which the terminal's analysis cannot do.
4. Grouping uses the analysis's family for the type and fixed age bands (today, this week, month and year, 1 to 3
   years, older).

### I-05 (535f5c507)

Up to four finished analyses are kept. A kept analysis releases its scan, so the next scan gets the whole memory budget,
and keeps its final snapshot, from which it browses, lists issues and measures again; export needs the scan's own
snapshot lease, so a kept analysis says R reads it again. An unfinished analysis still stops when another starts.

### I-06 (5c63e365a)

1. --choosedir writes nothing for a server, device or Registry panel, and inside an archive the archive's folder.
2. The panel follows the shell's last folder on Linux (/proc) and macOS (proc_pidinfo); Windows has no such read, so
   there the panel stays. The shell's folder is read ten times a second while it runs; a change made within the last
   tenth of a second before exit can be missed. The macOS read runs first at the final check.
3. FILECAT_TITLE is recorded in the terminal plan as an exception to "no automatic titles".

### I-07 (15ed2544d)

1. Hidden items are shown by default, as before; the setting lasts for the session.
2. ESC . arrives through Terminal.Gui's swallowed-sequence event, which the host turns into Alt+.; the legacy key pattern
   decodes it too where the keyboard parser is asked. No startup reply is those two bytes.
3. The hotlist is kept in terminal-bookmarks.json beside the prompt history (no new path in the session's paths).

### L-40 (fd857c47d)

Below 87 columns the results take two key rows, as the viewer does, and the focused result's path moves up a row. The
upper row names chords as this host delivers them (H-14): a test found Ctrl+Shift+W shown where this host takes it.

### Found along the way: the PTY tests run one at a time (32628abc0)

The classes that start the real host in a PTY share one test collection that runs alone; several hosts starting beside
the session tests had slowed their waits until a Properties ACL test and the hex wide-offset test failed in full runs.
The hex tests also waited for a message, not for the bytes it announces.

### Vi keys and the palette (M-47, I-08; helper branch, merged in 43b0366b8)

1. Vi mode is "navigation": "vi" in terminal-keys.json; "default" is accepted too, and another value is reported like
   other key-file problems. A translation layer early in OnKeyCore turns vi keys into the keys the pages already take,
   on pages that take no text; prompts and fields get every letter as text.
2. q does nothing on the panels, and reviews close with Esc only. P (find previous) keeps working. Capital H does nothing
   in vi mode and points to the palette. The viewer's g acts at once, as in less, so gg there is the top twice.
3. Half a page is the line key repeated for half the page's rows; Operations (no paging) and file diff (Down steps hunks)
   have none. Only the movements are remappable (ten terminal-local ids, never added to the shared registry); q, /, n, N
   and : are fixed. On a Decision page in vi mode j and k answer nothing; Shift+J and Shift+K answer.
4. Below 60 x 18, : in the viewer opens its go-to prompt instead of the palette.
5. After the merge: the disk usage palette lists I-04's and I-05's keys, the hotlist is a list for vi keys, and without vi
   keys Ctrl+D is the shared Bookmarks command, so it opens the hotlist (c48145d7b).
6. Not checked live: Ctrl+D/U, ? and : on non-US keyboard layouts in real terminals, and the palette with a screen
   reader.

### M-66 after review round 1

1. A row of wide ambiguous characters keeps one blank cell at its end, not one per character: with autowrap off, every
   blank the screen writes past the row's end lands on the same last column. Readable rows (the viewer, file diff,
   prompts, the detail line) are laid out one cell short there, so nothing they drew is cut.
2. A character's width is judged on its composed form, as the toolkit writes cells in NFC: "e" with U+0301 counts as
   the wide é, "α" with U+0301 as the narrow ά.
3. Only FileCat's own rules and dividers (PutRule, PutStructure) change glyphs with the tier; a name or file content made
   of box characters keeps them.
4. Right-to-left names follow UAX #9's N0 for paired brackets, so "name (1).ext" keeps "(1)" whole.
5. A reply in progress stays so until its terminator or the guard's end, and only the finals of replies FileCat asks for
   (R, c, n, t, u, y) end one. A quit or SIGTERM replaces a suspend that waits for the guard.
6. On the Linux console (TERM=linux), the cut mark is ".." and FileCat's own ellipsis a dot, since its font lacks them.
7. Mode 2027 accepts only sequences that draw as one glyph: wide pictographs with skin tones joined by U+200D, flags and
   subdivision flags. A redundant U+FE0F or loose tags stay escaped.
8. PTY tests now cover a suspend under bash job control and an editor handoff. The live VTE check fails when a row with
   wide characters runs into its last column.

### L-41, L-42, L-43 (ec848595a)

P3 findings in the Find code that L-40 touched. Esc on running results already stopped the search and said so; the
search stayed out of sight only through Alt+F7, the form and Esc, which now returns to it. M-69 (an incremental result
snapshot) followed later, with a new Core result-set method.

### Milestone 4, desktop disk usage batch 2 (helper branch, merged in 9e825c5f6)

1. M-05 in the private-index view: a new bounded Core reader, AnalysisDatasetLease.ReadUnreadItemsAsync, lists the
   entries the capture could not read (the qualifying issues of the recipe "Unmeasured and unreadable locations" that
   name an entry, scan boundaries left out, one per entry, folders first) with their recorded ancestors for the path.
   Show in results selects a folder in its parent; the inspector's existing "Show in captured folder" still opens the
   folder's own contents. Rescan refreshes the folder, or a file's folder.
2. M-07 in the private-index view: shares add up to exactly 100% only when the list holds the whole level; one page of a
   longer level shows each row against the level's total, because a page cannot add up to 100%.
3. M-22: a first attempt in the dialog service did not help, because the command loses focus when it is disabled before
   the dialog opens; each view remembers the focused command and returns the keyboard to it once the work ends, when the
   keyboard sits on the tab strip or nowhere.
4. M-25: after a refresh only the progress messages ("Loading…", "Applying…") leave the status line; a refresh of a
   grouped view sets it to "Grouped view ready.". The native duplicate-review harness reads the chip too; it runs on the
   Windows VM, at the final check.
5. I-02 decision (not the owner's): the start view's recent folders come from the folder history the panels already
   keep (HistoryState.Folders). It is the user's own navigation, already offered as navigation targets, so no new data
   is stored; analysis-history locations stay display-only. I-02 and I-03 are the helper's batch 3.
6. A paging wait in IndexedNamespaceRowsExplainNontraversalAndKeepEveryColumnInsideThePane failed twice under load and
   passed alone; f7cc4ecb0 makes the wait print its state. Its cause is part of batch 3.

### M-66 (milestone 4: 8dfa39397, 1e2b85c94, 9ad678ef6)

1. Modes: right after the toolkit starts and before the first frame, explicit bidi (`CSI 8 l`) and autowrap off
   (`CSI ? 7 l`), and mode 2027 where FileCat turned it on. The first start asks how autowrap and mode 2027 are set
   (DECRQM), both in that early write, because both replies end in `y`, which no request of Terminal.Gui's takes; the
   spec puts the mode-2027 question in a later write. Every exit, suspend and handoff restores implicit bidi, autowrap as
   found (on when no answer came) and mode 2027 where FileCat set it. A resume and a return from the shell set them
   again without asking.
2. The reply guard is simpler than §3.9's. It is a fixed three-second window after every start and resume, not a
   deadline per question ended early by a DA1 sentinel; FileCat sends no sentinel. In that window a lone Esc (or
   Alt+Shift+P) is held until the next event. A swallowed part or a held key that starts a CSI, OSC or DCS reply starts a
   reply in progress, and what fits the rest of it is dropped up to its terminator. Only an answer that arrived whole is
   read. Quitting, suspending or handing over while the window lasts waits for it to end, with keys dropped and the
   status line saying so. Esc does not cancel that wait. OSC 10, OSC 4 and XTGETTCAP are still not sent (see the look
   package).
3. Ambiguous width: the probe goes through the toolkit's scheduler, which holds it until its own cursor question is
   answered or dropped. Where the terminal draws East Asian Ambiguous characters wide:
   - names are escaped in lists, and also in reviews and status lines;
   - only the detail line, fields, the viewer and file diff show them readable, counted as two cells, with a blank cell
     kept at the row's end for each;
   - the screen writes such a row as one run from its first column.

   Rules, dividers, the viewer's gutter, the hex columns, the cut mark, the arrow and the sort arrow are ASCII there.
   FileCat's other ambiguous glyphs inside text (·, …, •, ×, –) stay, counted as two cells, so rows stay aligned. They
   do not get an ASCII form at each of their roughly 300 call sites. The geometry also decides over FILECAT_GLYPHS=full
   or safe: their box glyphs would draw wide too.
4. Right-to-left names are put in visual order by FileCat, each name of a path its own isolate, with a left-to-right base
   (LRI), so an extension stays at the end. They show escaped inside tmux, GNU screen and Zellij, and in Konsole and
   mintty. macOS Terminal and iTerm2 are treated the same until they are checked. The viewer's own content is not
   reordered: in VTE's explicit mode a right-to-left line shows in logical order.
5. Mode 2027: emoji sequences whose base Terminal.Gui counts as two cells (and flags) show as one glyph. A narrow base
   with U+FE0F ("❤️") stays escaped everywhere, where the spec counts it as two cells outside lists.
6. Checked live in VTE 0.76.0 (eng/TerminalHostComparison/vte-m66-check.py, on the Ubuntu VM's private Xvfb display),
   with ambiguous width wide and narrow. Ten checks pass in each:
   - the probe's answer decides the names;
   - the panel divider sits in one column;
   - no row overflows;
   - no startup reply acts as a key;
   - the detail line reads the name;
   - the cursor ends after typed `é①…`;
   - the viewer shows the text with nothing stray;
   - autowrap is on after exit.

   Not checked live:
   - Windows Terminal and conhost;
   - VTE's drawing order for right-to-left names, and its bidi mode after exit (its text interface reads the buffer, not
     the drawn order);
   - suspend;
   - tmux.

   The PTY tests check the bytes for those modes.

### Milestone 4, desktop disk usage batch 3 (helper branch, merged in 7ea894a3e)

1. I-03, the tree table, memory view:
   - Folder rows open in place, indented, each with its share of its own folder; one folder's shares add up to 100.0% by
     largest remainder.
   - Every data column sorts both ways from its header, children staying under their folder.
   - A deep tile opens its folders and selects its row; the arrows move by shown rows, Right opens and Left closes or
     goes to the folder.
   - Rows offer the ExpandCollapse pattern, with the level in their item status (Avalonia 12.1 has no UIA Level).
   - Levels are ordered off the UI thread: at 100,000 children the UI thread's part is 2 to 4.5 ms.
   - M-08's Done when holds in tree form; the chart keeps its level.
2. I-03 deviations:
   - The private-index view keeps one paged level. Its reader, range marking, deferred selection and saved views
     address rows by position in one folder's order.
   - The Mark column does not sort.
   - Accounting groups (shared hard-linked files, directory allocation) do not open, so no entry is listed twice.
   - Within a folder sorted smallest first, equal rows give their left-over tenths to the last ones, so shares read in
     order.
3. I-02, the start view:
   - A large "Scan <active panel folder>" button.
   - Volumes from the panels' own drive source, with used and free bars; no pseudo filesystems, and not-ready and
     network drives left out.
   - Up to eight recent folders, as decided in batch 2: local, existing, without duplicates, the panel's own folder
     left out. Their existence is checked off the UI thread.
   - Options folded and reachable from the keyboard.
   - Every button scans through the same checks as a typed location, with the form's options but not its folder
     exclusions, which belong to the typed locations.
   - L-18's empty window, after closing the last tab, still has no start view.
4. The paging flake in IndexedNamespaceRowsExplainNontraversalAndKeepEveryColumnInsideThePane is a test race:
   - The explorer publishes a page when its rows are read; the view shows it only once the chart's part is read too.
   - Since M-25 the chip keeps its old text in between, so the test's ready check passed early, and a second Next read
     the same offset again.
   - Shown with a held chart read; the fix is test-only: the ready check also needs the list to show the explorer's rows.

### M-10, review rounds 3 and 4 (desktop batches 6 and 7, merged in c51c81239 and 443568a59)

Round 2 named every segment of 15° or more, in a callout where its ring was too thin. In dense charts those callouts
covered the rings and each other. Since 504cb83d5 they stand in a column on each side of the rings, in their segments'
order, and never cover the rings or each other. A long name is shortened with an ellipsis, to no fewer than 3
characters.

The deviation from M-10's "Done when": where a column cannot hold every callout, it names the focused segment first,
then the widest ones; the rest are named by their tooltip and in the table. The focused segment is always named: its
callout may move to the plot's top or bottom edge (11404ea38; before that a long scope name could leave it unnamed at
316×300), and both charts' accessible names add the selected entry and its amount.

Measured with the review's 5×2 fixture (30 segments of 15° or more) at the default window size, 1180×780. The table
gives the wide segments left unnamed, by type size; one more is unnamed where a narrow segment is focused:

| Chart | Fonts | 12 px | 14 px (default) | 15 px |
|---|---|---|---|---|
| Memory view, 856×336 to 856×343 | Linux (WSL) | 0 | 0 | 0 |
| Memory view | Windows | 0 | 2 | 4 |
| Private-index view, 674×300 | Linux (WSL) | 0 | 2 | 4 |
| Private-index view | Windows | 2 | 6 | 8 |

So even at the default size, Windows fonts leave some wide segments of a dense chart unnamed. The private-index
sunburst is 300 px high at every window size, and 316×300 at the window's smallest (360×360): there no wide segment
is named besides the focused one. The memory view shows no chart while its tab is narrower than 640 px, that is in a
window narrower than 664 px. Not checked: whether a screen reader announces the changed accessible name on each
selection.

### P3 terminal items (helper worktree `claude/release-1-1-0-p3-tui`: baaa1c1e1, 450632b79, f402fb619, cbbf11c6c)

The twenty P3 terminal items of the 1.1.0 release. Each test named in the commits fails on the base commit 5435acb46, or
with its change taken out where the base commit cannot build it (new test hooks and types); the spec's choices taken
here are the smallest ones.

- **M-74.** Core gives the retained edit's message in parts beside the desktop's text (`RetainedCreationPartsKey`: the
  words before the folder, the folder, the words after, the kind), so the desktop's message does not change and the
  terminal builds its own: the kept folder as path evidence, whole, and "E lists retained edits" for the desktop's
  "File -> Edit sessions". The server edit page shows it on the rows below its field, wrapped, with F3 for the rest.
- **L-33.** The status did not get a place in the title row: the header's third row names the place (line, byte offset,
  size, encoding), and a message takes the rule's row below it while it is news; a caution about the content keeps that
  row while the viewer is open. 18 rows of content show at 80x24 where 17 did. less's minimal mode is `-M` (in the
  viewer's `-` options and its `:` palette): no title, path or rule, content on every row but the last, which shows the
  place or the message.
- **L-47.** The position reads "Roots 4-9 of 12" (the rows shown) rather than "n/N", as several rows show at once; the
  typed word and the password moved to the row above the keys, so the list takes every row between.
- **L-61.** No single cancel key: F10, the key the notice names, shows Quit again, now with "Enter Stay open", so a
  stray key cannot undo the choice and the page explains both. "[quits when idle: F10]" stays on the panels' marks row,
  Operations' title, or the end of a free row on other pages.
- **L-66.** A click chooses a row in Operations (jobs and waiting questions), a job's details (issues or roots), Find
  results, disk usage, the hotlist, the Actions menu and retained edits; a double click acts as Enter there (D in
  Operations, which opens the job's details). The wheel moves three rows on those pages and in Help, file diff, full names
  and working sets' lists, as three Up or Down presses. The Interrupted page takes neither (its Up and Down choose an
  artifact and stop a permission read), and reviews, prompts and approvals ignore the mouse.
- **L-68.** Quick view is Q (the desktop's Ctrl+Q quits here): the TARGET panel's place shows the ACTIVE panel's focused
  item and follows the focus: a text file's first lines, a binary file's first bytes in hex (by TextDecoding's guess), a
  folder's counts and first names, a link's target, never followed; a FIFO, socket or device is named, not opened. It
  reads local items only, at most 32 KiB of a file, on the item's device lane; a server's, device's or archive's item
  says F3 views it. F5 and F6 still go to the TARGET folder; Q or Esc gives the panel back; it needs 80x24, where both
  panels show. Create link is FAR's Alt+F6 (also the shared Create link command and the Actions menu; GNOME and Xfce
  keep Alt+F6, so the host table routes it to the C menu): one review lists every link and its target with the desktop's
  `LinkPlanner` problems, F2 steps symbolic, hard (and junction on Windows), F3 stores a symbolic link's target relative
  to it, one link takes a typed name (stem selected), and Enter submits the shared Create link job only when every link
  can be made, through C-01's guard; Undo removes them. Where symbolic links need Developer Mode or an administrator,
  the review says so in the desktop's words; the desktop's administrator route is not offered in the terminal.
- **I-12 (deferred).** Three features in one item. The `!` command line is specified, but it needs handoff machinery
  the terminal does not have: after the command, a wait that reads a whole key and then discards pending input
  (`tcflush`, `FlushConsoleInputBuffer`), a setting to turn the wait off, System32's `cmd.exe /d /v:off /s /c` with the
  line passed raw, and end-to-end tests under dash, bash as `sh` and cmd.exe; built in a hurry, it would put Ctrl+O's
  shared handoff at risk. Enter-to-open needs a design the spec leaves open (mailcap, xdg-open or a rifle-like rule
  file, and where that file lives), and the mc-style command line's key is not chosen. Shipping only part of it would
  be a half-feature, so none of it ships in 1.1.0.
- **I-14 (later release, owner's decision 2026-12-10).** Bat-style highlighting needs a grammar engine and lexer state from the start of the file (block
  comments, strings, here-documents), while the viewer reads any file by byte offset and pages anywhere in it, hex
  included. The spec names neither the grammar source (Sublime or TextMate grammars, tree-sitter), nor the languages,
  nor how far back to scan for state, nor the theme roles of the token kinds (no theme has syntax tokens), and the
  repository has no grammar engine; a hand-written lexer for a few languages would be a half-feature.
- **I-15.** The gallery is the person's own: the theme picker lists the theme file's user themes before System, each
  checked as section 3.10 says (a refused one says so in the list and in its description) and previewed live; a user
  theme named like a built-in one is not listed twice. FileCat ships no Solarized, Gruvbox or Nord definitions, as the
  spec has them come from the ANSI theme or user themes. The icons show in the panels (Find results share their rows),
  chosen from the name's role and extension; they are Font Awesome 4 code points, which every Nerd Fonts release keeps.
- **I-16.** The server delete review counts each selected folder's descendants on the server's lane, never following a
  link; a row says "counting… n" until its count is done, and "at least" with the reason where a folder could not be
  read whole.

### P3, desktop disk usage and the terminal's disk usage screen (branch `claude/release-1-1-0-p3-gui`, from 8dc8fd6d1)

L-04 to L-23, L-25 to L-27 and I-09 to I-11, one or two commits each. Where the work differs from the spec, or found more:

1. L-08 and I-10: the check behind "Reported used minus observed" asked for the "All locations" scope. Since M-02 a
   single-location analysis opens on its one folder and never shows that scope, so the figure never showed in the default
   view of a whole-volume scan. The check, which I-10's analysis share uses too, now also accepts that folder, which holds
   the same totals (c40a200d1).
2. L-09: verified first. Mark current members on the bucket already marked only the bucket's members, and only the
   inspector text was missing; a test pins both.
3. L-16: checked first, on the old layout at the window's 360 px minimum (Linux, headless): the 310 px box did not
   clip there; it wrapped onto a row of its own and ended inside the window. It stayed 310 px in a wide window, though,
   and stretches now (at least 180 px), so the test pins the stretch.
4. L-18 supersedes batch 3's note: closing the last tab now closes the window, so the empty window and its missing start
   view are gone. A tab still opening keeps the window until it arrives.
5. L-19: a hidden window comes back on the tab that already holds the panel's folder (its scan, or a setup form with
   it), and adds a tab only when none does.
6. L-21: verified in code and by a test that fails on the old code: every tab switch forced a rebuild of the whole
   projection, and the comparison inspector's bases scanned both snapshots on the UI thread. Timed on a synthetic
   analysis of 1,001,001 paths (Linux, under load): a forced rebuild, that is each tab switch before, took 14.5 s of
   background work (the first projection 15.0 s); a tab switch now rebuilds nothing; one entry's bases scan took 71 ms,
   then on the UI thread.
7. L-23: the spec's example model, but the basket stays its own set: a kept copy of marks that changes only through its
   own commands, not a live view of the marks, because marks and the basket have different lifetimes in the selection
   state and in saved work. One name per command in both views ("Add to review basket" was "Add to review" in the memory
   view), the same counts line, and tooltip titles that match their buttons. The model is said once, as the tooltip and
   accessible help of the counts line; the inspector no longer explains it. Found along the way: the private-index
   view's selection buttons lost their explanations at their first availability update (M-16); they keep them now.
8. L-27 and C-01: with Enter as the export review's key, the path page's Enter that opens the review is the review's own
   submitting key (condition 1). The review asks first, as the Sync review does after the compare's Enter: Enter opens
   "Write the report? Y writes it, Esc goes back.", and Y writes. A held Enter writes nothing. The Core's report export
   takes the same extensions as the terminal (`AnalysisExportDestination.ReportFormatOf`); other outputs keep their
   exact extensions.
9. I-09 is partial; the owner moved its remaining private-index breadcrumb entry to a later release on 2026-12-10. Tile labels were already there (name, ellipsized, and size, on a chip of the tile's color), and a
   test now pins them. An opened folder grows from its tile to the whole chart in 180 ms, in both views, where motion is
   allowed: FileCat's "Animate theme effects" is on and the desktop's preference is known and does not ask for reduced
   motion; otherwise the folder shows at once. The memory view's breadcrumb takes a typed path ("Go to…"). Missing:
   typing in the private-index view's breadcrumb. That view reads its folders page by page and has no lookup by name, so
   typing there would need a name index in the captured store.
10. I-11: the plan's order for an unread folder (the outcome above the amount) applies to both inspectors, which share
    one reading control.

Renders from the Windows runs, the capacity bar from synthetic figures: [l04-tabs-Classic.png](evidence/ux-p3-gui-20261210/l04-tabs-Classic.png),
[l04-tabs-ClassicDark.png](evidence/ux-p3-gui-20261210/l04-tabs-ClassicDark.png),
[i10-capacity-bar.png](evidence/ux-p3-gui-20261210/i10-capacity-bar.png),
[i11-indexed-tall.png](evidence/ux-p3-gui-20261210/i11-indexed-tall.png).

## Review loop

After the milestones, independent pedantic reviews ran in rounds, each over the implementation's diff from 9e39c9a99,
until a round found nothing critical or high; every finding of every severity was fixed in its round. The reports, the
fixers' notes and per-finding statuses are kept with the session's notes (review-r1-*.md to review-r5-*.md).

### Stopping rule for H-19's reader check

Rounds 3 and 4 each found a high in the check that refuses names in words a program parses again (`CommandReaders` and
its use in `ApplyCommand`, H-19 item 13). On 2026-12-09 the owner approved a stopping rule for it, relayed by the
session that started this work. The question was "Should I give the implementation session that rule: no reviews of
this check after round 5?", and the owner answered "yes".

1. Core round 5 reviews the round-4 rewrite (bd8fc3019).
2. After round 5 there are no more review rounds of the reader check, whatever round 5 finds there.
3. Each round-5 finding in the reader check is fixed with a test that fails with the fix taken out, and with an
   end-to-end run through the real program, using the real shells and interpreters on Linux and Windows where they are
   installed.
   - For a missed form, a crafted name with a harmless payload (one that would create a marker file in a temp folder)
     is refused, and the payload does not run.
   - For an over-refusal, the ordinary command runs.
4. Whatever is still uncovered after that goes into item 13's "Beyond the planner" list as a known boundary, not into
   another round.
5. Everything else keeps the loop's rule. The terminal gets its round 5 after the Sync-review fix, and its rounds go on
   until one finds nothing critical or high. The other Core code in round 5 follows the same rule.

### Round 1

| Chunk | Findings (critical/high/medium/low/nit) | Fixed in |
|---|---|---|
| A, terminal core | 0/1/6/12/5 | helper branch, merged b52829db4 |
| B1, terminal infrastructure | 0/2/7/7/3 | 5bc3795bd, 9d4f0baff, e81bfbde2, 5b1a36cca, 12ca84440, 852984504 |
| B2, terminal session pages | 0/3/4/11/4 | helper branch, merged bda8955b1; follow-ups afd321540 (a message is escaped once, H-17) and c041bac69 (M-73, Find's P) |
| C1, desktop Disk usage | 0/1/7/6/3 | helper branch, merged 422efe556 (with the I-03 table rebuild race behind the Mac flake) |
| C2, Core, Application, other App | 0/1/3/7/3 | f84efa767, 3232d4a34, ca0487e22, eff7fb32a |

The high ones: the Ctrl+G page-actions menu swallowed the chosen key (C-01); a decomposed name counted narrower than the
terminal draws it, and pages lost text to the row's slack (M-66); Delete, Undo and Bulk Rename hid their last item when
the note row showed (H-12); D in the disk-usage table reviewed the panel's marks instead of the focused entry (I-04);
`\` doubled on Windows in Find, result-set rows and device reviews (H-17); a stopped or Fast NTFS capture read "Complete"
(M-04); shell mode ran a same-named program from the item's folder (H-19).

### Round 2

| Chunk | Round-1 fixes | New findings (critical/high/medium/low/nit) | Fixed in |
|---|---|---|---|
| A and B1, terminal core and infrastructure | 40 of 43 hold; infra #7 (an Esc in a split reply) and #14 (PTY tests) incomplete, #13 (the console's `…`) regressed | 0/1/2/8/3 | 5fdb1b717; helper branch, merged d541fe38c |
| B2, terminal session pages | 19 of 22 hold; #5 (link targets) and #12 (E on the issues pages) incomplete, #9 (F9 at 80×24) regressed | 0/0/3/10/4 | helper branch, merged d541fe38c |
| C1, desktop Disk usage | 16 of 17 hold; M-10's label fix incomplete | 0/0/2/8/3 | helper branch, merged 9367a1b53 |
| C2, Core, Application, other App | 13 of 14 hold; the panel compare's progress incomplete | 0/0/1/5/1 | c335b6c06 |

The high one: C-01's ask-first rule missed pages that finish loading after they open (the device, Registry and pack
reviews, hex Save As, archive and remote edits), so a held Enter submitted as soon as they were ready.

### Round 3

| Chunk | Round-2 fixes | New findings (critical/high/medium/low/nit) | Fixed in |
|---|---|---|---|
| Terminal (A, B1 and B2), at d541fe38c | core and infrastructure 9 of 14 hold (#1, #8 and #11 incomplete, #2 regressed in part); pages 14 of 17 hold (#3, #8 and #10 incomplete) | 0/0/4/9/4 | helper branch |
| C1, desktop Disk usage, at 5fdb1b717 | 12 of 13 hold; L5 incomplete (a group's tile opens no menu) | 0/0/1/3/4 | helper branch |
| C2, Core and App, at 5fdb1b717 | 6 of 7 hold; #4 incomplete and regressed | 0/1/1/3/0 | e22d23b68 |

The high one: round 2's fix for H-19 made program mode refuse ordinary interpreter runs (`python script.py {file}`,
where every Windows path holds `\`) and commands that merely named an interpreter. Only the words a program parses
again are checked now: a shell's whole line, ssh's remote command, an interpreter's inline code, and the command that
`su -c`, `watch`, `runas` or a wrapper such as `env`, `sudo` or `timeout` runs.

### Round 4

| Chunk | Round-3 fixes | New findings (critical/high/medium/low/nit) | Fixed in |
|---|---|---|---|
| Terminal (A, B1 and B2), at 56dcf080f | most hold; M1 and M4 incomplete, L6 incomplete and regressed, L13 in part, pages #3 incomplete | 1/0/7/4/3 | helper branch, merged adaaabee2 |
| C1, desktop Disk usage, at 80845ca45 | all 8 hold; L1's note was inaccurate | 0/0/0/3/1 | helper branch, merged 443568a59; notes 26b2fb805 |
| C2, Core and App, at 80845ca45 | H1 holds with side effects; M1, L2 and L5 incomplete | 0/2/2/3/2 | bd8fc3019 |

The critical one, a regression from round 3's fixes: the Sync review submitted whatever plan was on screen when TARGET's
check answered, so a plan changed during the check ran, and a permanent mirror deleted a file with no typed `delete`.
Every action deferred behind a check now acts only on the state its key saw. The two highs were in H-19's reader check,
in opposite directions: inline code in combined options was missed, and script runs were refused in both modes.

### Round 5

| Chunk | Round-4 fixes | New findings (critical/high/medium/low/nit) | Fixed in |
|---|---|---|---|
| Terminal, at adaaabee2 | the critical fix holds; #3 incomplete, #2 holds with a regression | 0/0/3/6/3 | helper branch, merged 3231b9a5c |
| Core: the reader check and the lookup clock, at 443568a59 | H-B, M-A and L-B hold; H-A and M-B incomplete | 0/5/4/2/3, and one outside the commit | 89f76558e; the final check's 0f9118530 |

The five highs were all in the reader check: option forms the programs read differently, commands its splitter missed,
names piped into programs that run their input, Windows best-fit letters, and make's operands. Under the owner's
stopping rule (above), each was fixed with a test and an end-to-end run through the real programs, and what the check
still leaves is item 13's "Beyond the planner".

### The end of the loop

The loop ended after round 5. The terminal's and the desktop's last rounds found nothing critical or high, the reader
check reached the owner's stopping rule, and the lookup clock's last round found only low findings. Every finding of
every round was fixed in its round, or recorded as a deviation or a boundary here. The final check's Mac run found one
more gap in the reader check (macOS's sed reads the word after `-i`'s suffix as its script), fixed in 0f9118530.

## Milestone summaries

### M1 (safety and Windows basics), ending at 0c5674d1a

| Platform | Suite | Result |
|---|---|---|
| Windows, medium integrity | Core | 14,063, 0 failed, 1,662 skipped |
| Windows, medium integrity | Rendering | 1,014, 0 failed, 11 skipped |
| Windows, medium integrity | App | 4,443, 0 failed, 351 skipped |
| Windows, medium integrity | Application | 44, 0 failed, 21 skipped |
| Windows, medium integrity | Platform.Windows | 2,866, 1 failed (a timeout under load in `NativePrivateFilesCoordinateOwnedChildrenThroughActualExit(crash: True)`; 2 of 2 alone), 1,092 skipped |
| Windows, medium integrity | Terminal | 467, 1 failed (the held-Y grant test pasted before the form was captured; fixed in dd6239d99, 3 of 3 alone), 350 skipped |
| Windows, elevated | Terminal | 462, 0 failed, 353 skipped |
| Linux (WSL Ubuntu 24.04) | Core | 14,058, 14 failed, 634 skipped: the crash harnesses' apphosts found no .NET because the WSL shell had no `DOTNET_ROOT`; with it, those five classes pass 29 of 29 |
| Linux (WSL Ubuntu 24.04) | Remote | 2,832, 0 failed, 336 skipped |
| Linux (WSL Ubuntu 24.04) | Terminal | 464, 0 failed, 21 skipped |
| macOS | | not run in M1; the final check covers it |

Every M1 finding has a status: C-01, C-02, H-03, H-06, H-12, H-14 to H-19 deviated, the rest done, and M-66 partial.
The exit teardown fix (437a4f581) was found by an M3 test.

### M3 so far (through dd6239d99)

Done or deviated: H-08, M-35, M-36, M-27 to M-30, M-33, M-34; from M4, M-54, M-61 and M-62, taken early because they
are correctness and safety fixes. Not started: the look (M-39, M-45, M-40, M-37), which implements the spec's §3 theme
design as one package. Linux (WSL): Terminal 494, 0 failed, 24 skipped. Windows, medium integrity: Terminal 494, 0
failed, 367 skipped.

### M4 so far (through a64b1aa42)

Done or deviated, in order: M-68, M-52, M-63, M-55, M-59, M-64, M-60, M-57, M-56. Linux (WSL): Terminal 508, 0 failed,
25 skipped. Windows, medium integrity: Terminal 508, 0 failed, 377 skipped (the Windows grant and page stack tests ran).

### M4 continued (through efd1fed75, and milestone 2 merged)

Done or deviated since the last summary: M-53, M-31 with L-29, M-51, M-67, M-71 (P3, in an area M-56 touched), L-31 and
L-32; milestone 2 merged (a34e5f9bd), with M-05 and M-07 partial for the indexed view. Linux (WSL): Terminal 516, 0
failed, 25 skipped, on the merged state. Windows, medium integrity: Terminal 513, 0 failed, 382 skipped (through M-67).
Two full Linux runs had one timing failure each under heavy machine load (another agent building), each passing alone.

### M4 continued (through fd857c47d, the look package and the desktop batch merged)

Done or deviated since the last summary: M-50, M-70 (P3), M-32, M-46 with L-28, I-06, I-07, I-05, I-04 and L-40 (P3,
in an area M-50 touched); the terminal look package (M-37, M-39, M-40, M-45, with L-45) and the desktop batch (M-10,
M-11, M-13 with L-01, M-14 to M-21, L-02, L-03) merged. Linux (WSL): Terminal 707, 0 failed, 28 skipped. Windows, medium
integrity: Terminal 674, 0 failed, 410 skipped, on the look merge. With helpers: M-47 and I-08 (vi mode and the palette),
and the desktop's M-05 and M-07 in the private-index view and M-22 to M-26. Open: I-02 (a decision), I-03.

### Final check, on all three platforms (at f5ee273e9)

After the review loop, every suite ran on Windows, Linux and macOS at f5ee273e9, the final code. 3e1d9cbae changed one
macOS-only test expectation after it, and was run on the Mac.

| Platform | Suite | Result |
|---|---|---|
| Windows 11, medium integrity | Rendering | 1,124, 0 failed, 11 skipped |
| Windows 11, medium integrity | App | 4,448, 0 failed, 351 skipped |
| Windows 11, medium integrity | Application | 44, 0 failed, 21 skipped |
| Windows 11, medium integrity | Terminal | 994, 0 failed, 608 skipped |
| Windows 11, medium integrity | Core | 14,100, 0 failed, 1,662 skipped (main at 9e39c9a99: 13,947, 0 failed) |
| Windows 11, elevated | Terminal | 994, 0 failed, 614 skipped |
| Linux (WSL Ubuntu 24.04) | Rendering | 1,124, 0 failed, 12 skipped |
| Linux (WSL Ubuntu 24.04) | App | 4,448, 0 failed, 488 skipped |
| Linux (WSL Ubuntu 24.04) | Application | 44, 0 failed, 2 skipped |
| Linux (WSL Ubuntu 24.04) | Terminal | 994, 0 failed, 34 skipped |
| Linux (WSL Ubuntu 24.04) | Core | 14,095, 0 failed, 638 skipped |
| macOS (arm64) | Rendering | 1,124, 1 failed, 15 skipped: OpeningAFolderOf100000FilesKeepsTheUiThreadResponsive, a timing test, passed 3 of 3 alone |
| macOS (arm64) | App | 4,448, 73 failed, 509 skipped: each also fails on main at 9e39c9a99 on the same Mac (114 there), environmental |
| macOS (arm64) | Application | 44, 0 failed, 19 skipped |
| macOS (arm64) | Terminal | 994, 0 failed, 636 skipped |
| macOS (arm64) | Core | 14,095, 778 failed, 706 skipped: 777 also fail on main on the same Mac (environmental); the other was a macOS-only test expectation, fixed in 3e1d9cbae, after which the Apply classes passed 68 of 68 there (6 skipped) |

The Mac's earlier Core run of this final round found the one gap the final check fixed: macOS's sed read the word
after -i's suffix as its script, unchecked (0f9118530).

### P3, desktop disk usage and the terminal's disk usage screen (branch `claude/release-1-1-0-p3-gui`)

Done or deviated: L-04 to L-23, L-25 to L-27, I-10 and I-11; I-09 partial (see Deviations, P3). The code is final at
61b55db83 (617c568bb after it changes only where one test file saves its evidence render; its two tests ran again on
Windows, 0 failed). App, Core and Terminal ran on Windows at 011b8b80e, which differs only in Rendering
test files.

| Platform | Suite | Result |
|---|---|---|
| Windows 11, medium integrity | Rendering | 1,155, 0 failed, 11 skipped (rerun at 61b55db83) |
| Windows 11, medium integrity | App | 4,452, 0 failed, 344 skipped |
| Windows 11, medium integrity | Core | 14,119, 0 failed, 1,662 skipped |
| Windows 11, medium integrity | Terminal | 998, 0 failed, 612 skipped |
| Linux (WSL Ubuntu 24.04) | Rendering | 1,155, 0 failed, 12 skipped |
| Linux (WSL Ubuntu 24.04) | App | 4,452, 0 failed, 484 skipped |
| Linux (WSL Ubuntu 24.04) | Core | 14,114, 0 failed, 638 skipped |
| Linux (WSL Ubuntu 24.04) | Terminal | 998, 0 failed, 34 skipped |
| macOS (arm64), changed and added classes | Rendering | 264, 0 failed, 5 skipped |
| macOS (arm64), changed and added classes | App, Core | 41 and 42, 0 failed |
| macOS (arm64), changed and added classes | Terminal | 46, all skipped: the disk usage fixture needs Linux |

The first whole Windows Rendering run, at 011b8b80e, had 93 failures: six test cases waited for the projection that
showing a tab no longer publishes (L-21), one read the private-index header as text (L-07), and the range tests' timeouts
left windows open, whose analysis slots and import reservations made 86 later tests fail the eight-analysis limit or the
import budget. 61b55db83 fixed the seven tests; the runs above are after it.
