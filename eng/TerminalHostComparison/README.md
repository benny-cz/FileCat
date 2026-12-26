# FileCat terminal prototype

The implementation branch is `codex/filecat-terminal-frontend`. The fetched `origin/main` and starting commit were both `6cb9f81cfa64ff9f5db921ac382d3a5d8065d236`. The design was read from the original checkout at `E:\FileCat\docs\design\FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md`.

## Run the private copy demo

Both experiments use the same local `ListingModel`, copy draft, device scheduler, `JobManager`, and journal contracts. The desktop ordinary filesystem F5 command uses the same draft. Terminal.Gui 2.6.0 uses the ANSI driver. The Consolonia 12.1.4.18 project uses curses and an in-process clipboard.

The terminal prototype expects an ordinary Linux account, an interactive terminal and a disposable mode-0700 directory under `/tmp`. The two directories inside it are the prototype's browse and copy scope. FileCat records journals beside them. A session lock prevents concurrent use of the same fixture.

```sh
fixture=$(mktemp -d /tmp/filecat-terminal-XXXXXX)
mkdir "$fixture/src" "$fixture/dst"
printf 'A\000a' > "$fixture/src/a.bin"
./filecat-tui --fixture "$fixture"
```

Tab switches panels. Arrows move focus, Space marks a row, and Ctrl+A marks all visible rows. `/` filters the active listing; S finds a visible name fragment without hiding rows, and N/P find the next/previous match in its captured display order. Ctrl+L opens a literal path field; a relative path starts from that panel's directory, and the private fixture accepts only existing directories under its src/dst scope. On a panel, F2 reviews an ordinary-file rename and F5 opens the copy review. Inside Copy, Ctrl+U clears the literal destination field, F2 selects folder semantics and F3 selects the exact name. F4 toggles hidden marks. F8 starts the reviewed copy and F9 queues it. F12 opens Operations over classic SSH. A conflict stays in Operations until opened, with Skip as the default. `NO_COLOR=1` uses terminal defaults and keeps reverse-video focus.

Each private panel now has bounded Back and Forward visits (64 each) with the previously focused name. Alt+Left/Right use the shared navigation commands, while `[` and `]` work over plain SSH input. Backspace or Ctrl+PgUp opens Parent. A history target must still be an ordinary in-fixture directory; a vanished one stays in history with a visible refusal. The active panel footer shows its history counts. A WSL ext4 fixture exercised two locations, both directions, Parent and a vanished history target without destination or journal writes; the terminal project passed 19/19.

Each panel now keeps up to eight private tabs. The shared Ctrl+T, Ctrl+W, Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+Up commands open, close and switch them; plain `,`/`.` move to the previous/next tab on classic SSH. The first row shows the active and target roles with clipped tab names. Locations, marks, sort, viewport and Back/Forward history belong to each tab. Closing the last tab is refused, as is closing a tab still referenced by an active copy; the job's final origin update releases that reference. A pending decision remains visible beside a tab refusal. Disposable WSL ext4 tests checked independent tab state, both plain-key switches, focused-folder opening without writes, and a real F5 conflict that kept the source tab until Skip retired the job, leaving both source and destination bytes unchanged. The Linux terminal project passed 28/28 after the later duplicate slice; Windows ran its 13 applicable rendering cases with 13 Linux fixture skips before that slice.

F7 now reviews one literal folder name under the active private panel. The parent identity and Linux mount are captured on the device worker; acceptance submits a journaled `CreateDirectory` through the same account owner as F5. On local ext4, the executor opens the reviewed parent without following links and uses descriptor-relative `mkdirat` without replacing an existing entry, then syncs the parent before recording success. A changed parent is refused. A WSL fixture created a name with a literal backslash and trailing space, observed the new panel row and completed journal, then substituted the parent in a separate case and observed a failed journal with both old and new parent folders untouched. The Linux terminal test project passed 21/21. The shared Core job/scheduler/account-owner group passed 46 with three platform skips, and the desktop create-folder prompt passed 1/1 on Windows after this executor change. Interrupted creation remains inspection-only: an open intent grants no automatic cleanup authority. Installed launch and other OS/filesystem routes are still gated.

T on a private panel now reviews one new empty file using the same captured parent and literal-name screen. The local ext4 executor uses `openat` with create-new, no-follow flags, syncs the held empty file and its parent, and checks the named inode before closing the journal. Escape creates no file or job; an occupied name retains its bytes and ends the single-item journal as failed. WSL ext4 tests covered both create kinds, literal backslash/trailing-space names, cancel, occupied name and parent substitution against actual files and journal states; the terminal project passed 24/24. The changed shared job engine passed 30 with one Windows platform skip, and the desktop create-folder prompt passed 1/1. Native create receipts deliberately withhold automatic undo until its pathname-based inverse can be bound to the created inode against external writers. Installed and non-ext4 routes remain gated.

Shift+F5 now offers a private same-folder duplicate for one focused ordinary item when no marks are set. It proposes a literal `.copy` sibling, pins exact-name mapping, and uses the same shared source capture, destination review, guarded copy executor and journal as F5. Escape before submission leaves no output or journal. Disposable WSL ext4 file and folder fixtures then accepted the review, checked the original and duplicate bytes, an empty target panel and completed journals. The terminal project passed 28/28. Other provider and filesystem duplicate routes remain gated.

F2 now reviews an ordinary Linux file's new name in its existing folder. It proposes a literal `.renamed` sibling and submits only after the shared Move draft has confirmed the same parent; a path in the other panel is refused before a job or journal exists. Escape leaves the source untouched. An occupied sibling waits for an Operations conflict decision, with Skip preserving both files and ending the journal as CompletedWithIssues. Disposable WSL ext4 fixtures checked a successful rename's bytes and Completed Move journal, a cross-folder refusal, and the occupied-name Skip against actual files. The full terminal suite passed 36/36, the Linux shared draft group passed 12/12, and the desktop transfer-destination adapter group passed 17/17 on both Windows and WSL. This remains a private, ordinary-file Linux route; folder rename and other hosts still require their own admission.

Operations now uses P to pause or resume a running copy through the existing job checkpoint gate. A disposable WSL ext4 4 MiB copy with the reviewed 1 MiB/s rate reached Paused, held its reported byte count and kept the destination unpublished, then resumed to matching source/destination bytes and a completed journal. The terminal project passed 29/29. Native-call stall and direct PTY-disconnect retirement still need their final-stage qualification.

F1 opens a scrollable key atlas with the current shared keymap gestures for help, view and copy, plus the terminal's review, Operations, viewer and transport controls. It uses the same accent tones and textual markers as the panels. Closing help from F5 starts a fresh review probe; a Linux fixture confirmed the reviewed copy stayed available without a destination write or journal during help. Ctrl+F3/F4/F5/F6/F7 use the shared sort commands for name, extension, modified time, size and provider order. O opens a plain-key sort menu for SSH transports that do not relay modified F keys. Repeating a field reverses its direction; the panel header shows the selected order. A focused WSL ext4 fixture passed the shared size chord, plain-key reverse and time selection with the other panel's order and the journal unchanged.

Terminal.Gui mouse events now reach the private panel model. A row click focuses the item and makes that panel active, Shift+click toggles a mark, and the wheel moves the viewport three rows while keeping focus visible. The mapping ignores the divider, unused edge, status area, small-screen refusal and every review/decision page, so mouse input cannot approve a transfer. A WSL ext4 fixture checked 80×24 two-panel cells, 70×20 single-panel mode, a 50×15 refusal, visible mark/focus changes, wheel scrolling and no journal after a review-page click. The full terminal project passed 37/37. Live emulator/SSH mouse negotiation and resize behavior remain final-stage qualification.

On a panel, F3 opens an ordinary local file for read-only text or hex inspection, and Alt+F3 requests hex. The private viewer uses a no-follow Linux path walk, an `O_PATH` inode pin and a verified procfs reopen; it reads through the shared bounded page cache. Page Up/Down navigate the displayed byte windows, Left/Right pan long text lines, Home/End reach the boundaries, Tab switches text/hex, F8 cycles encodings, and R checks the held file's revision and displayed name. `/` opens a bounded text or hex-byte search field; N/P repeat the search in either direction. G accepts a text line number, `@` decimal byte or `0x` hex byte offset. Line lookup uses Core's sparse index and can be canceled without closing the held view. Search and line lookup refuse a result if the held file changed during the scan. A background check detects held-content and displayed-name changes about once a second, retires stale cached pages and reports when the name no longer refers to the held inode. Text escapes terminal controls. A changed listing size or modification time requires a panel refresh before opening. This is an incremental Package 2 surface: nonseekable sources and a daily-use provider adapter are still to implement.

The private Linux host now watches only the active panel through Core's coalescing `ChangeMonitor`, falls back to a three-second folder poll if the watch cannot start, and catches up when an inactive panel becomes active. It refreshes after a change during the watch setup gap only when the directory's native change facts differ; an unconditional setup refresh had invalidated a simultaneous F5 review. A disposable ext4 fixture observed a new file in the active panel, kept an inactive panel's listing unchanged, then showed its new file after switching back. The Linux terminal test project passed 18/18 after the F5/watch fix. Large-folder churn, vanished directories, network mounts and a live SSH PTY remain final-stage qualification.

Terminal.Gui uses the desktop Terminal theme's charcoal, slate blue, warm warning, and muted success colors when `COLORTERM=truecolor` or `24bit` advertises support. Classic ANSI uses indexed accents and the terminal's default foreground and background.

Printable Unicode filenames remain visible. Rendering clips and wraps by terminal cells and grapheme clusters. Controls, invisible formats, malformed UTF-16 and complex emoji joiners have explicit escape evidence. The copy review shows scalar values for non-ASCII source and target names, so visually normalized or similar glyphs remain distinguishable from the exact pathname.

## Verification

Build and publish the candidates with SDK 10.0.101 and the repository's serviced runtime setting. Both dependency locks restored from a populated local NuGet cache using an empty source directory. The private Linux x64 self-contained outputs use .NET 10.0.14.

```sh
dotnet publish src/FileCat.Terminal.PrivateHost/FileCat.Terminal.PrivateHost.csproj -c Release -r linux-x64 --self-contained -o .tmp/terminal/linux-x64
dotnet publish eng/TerminalHostComparison/Consolonia/ConsoloniaComparison.csproj -c Release -r linux-x64 --self-contained -o .tmp/consolonia/linux-x64
python3 eng/TerminalHostComparison/pty-copy.py --out .tmp/terminal-evidence/terminal-gui -- "$PWD/.tmp/terminal/linux-x64/filecat-tui"
python3 eng/TerminalHostComparison/pty-copy.py --out .tmp/terminal-evidence/consolonia --case small --case rename-literal --case skip -- "$PWD/.tmp/consolonia/linux-x64/ConsoloniaComparison"
```

The Python runner uses `paramiko` and `pyte`. It starts a throwaway loopback listener with generated keys and a fixed command. OpenSSH `-tt` talks to a real controlling PTY. The harness keeps the fixtures on Linux ext4, unsets the display variables, captures the client VT stream, and reads files and journals in the parent process. The optional tmux test uses a socket inside its own fixture. Test only with disposable data.

The Terminal.Gui copy cases verified same-name and 1 MiB copies, literal Unix naming, explicit exact-name and folder mapping, hidden scope, Escape, resize, framed control-byte paste, default Skip, Keep both, guarded ext4 Replace and stale-target refusal, source and destination substitution, cancellation, and read-only review of interrupted journals. An earlier named-stage test substituted a stage during its active write, and the executor retained the original stage and refused publication of the substitute. Reviewed Linux staged copies now use an unnamed file and descriptor-bound no-replace publication; the updated target-claim, cancellation and interruption fixtures exercise that route. The target-claim test also resolved the resulting I/O decision with the terminal's default Skip, confirmed a normal failed journal end and preserved the target's sentinel bytes. The private tmux reattachment test retained the same pane PID and pending journal. A direct SSH PTY-loss fixture exited with no committed target and returned private scratch to its baseline. Retirement of a stalled native mutation or helper still requires qualification.

Consolonia passed the same-leaf and boundary copies, literal rename, resize, and default Skip. Its framed-paste test lost the embedded escape sequence. The comparison used the common terminal presenter in both candidates. The current host entry files have 135 nonblank Terminal.Gui lines and 99 Consolonia lines; Consolonia is 26.7% shorter in those files, excluding the common presenter and shared application code. It does not satisfy the plan's mandatory transport gate, so Terminal.Gui 2.6.0 with its ANSI driver is the selected implementation host. This selects the host for continued private development, not a public release row. Reuse of the existing desktop controls remains unevaluated.

The comparison project explicitly pins Wcwidth 5.0.2 because it links the current terminal text renderer, which uses that version's grapheme string-width API. Consolonia's transitive Wcwidth 3.0.0 lacks it. Its lock restored from the local cache and the comparison project built with no warnings after the compatibility-launcher split. This preserves the comparison as a buildable diagnostic; the earlier transport result still selects Terminal.Gui.

Loopback OpenSSH on Ubuntu 24.04 WSL2 used OpenSSH 9.6p1, kernel 6.18.58.1 and ext4 fixtures. At 80×24 with 100,000 actual entries, one mark, and 100 warm samples, Terminal.Gui measured 79.28 ms p95 navigation, 78.34 ms to first review, and 125.05 ms to Start-ready. Consolonia measured 62.72, 69.06 and 108.53 ms respectively. After the Unicode renderer change, Terminal.Gui measured 80.5, 76.4 and 121.78 ms with 1,332,964 client-output bytes across 100 navigation/review cycles and 114,940 KiB peak resident memory. These are loopback SSH observations, not the required local PTY or controlled 50 ms link measurements. Spill and dense-mark cases, and 10,000-root preparation need further runs. The current renderer suppresses Terminal.Gui's default whole-viewport clear, redraws changed rows and their visual roles, and forces five full paints around a viewport change because the ANSI driver can clear its buffer after the first resize draw. The same small-copy PTY case emitted 16,193 bytes versus 21,831 bytes with the full renderer (25.8% fewer), with equal fixture path lengths. Resize, small copy, dense marks, Unicode, cancellation, Skip, Keep both, framed paste and interrupted review passed over SSH. The `NO_COLOR` small-copy case passed with no indexed or truecolor foreground sequences; `COLORTERM=truecolor` passed with the desktop Terminal theme's RGB foregrounds. This is a byte comparison for those fixtures, not the required client latency or scale gate.

The Windows headless transfer regression run passed 93 tests with one case-sensitive-filesystem skip. The shared transfer suite passed six tests; the terminal rendering suite now passes ten tests, including wide and combining characters at cell boundaries. The targeted Core run passed 428 tests. After the source-descriptor and mount-binding changes, the shared application suite passed six tests and the desktop transfer-destination validation suite passed 17 tests. A published Linux x64 Core test host passed the mount-transition refusal fixture under WSL: a destination reviewed at `/` refused the `/proc` child mount. The SSH Unicode fixture copied a decomposed, CJK-containing name byte-for-byte; the 80×24 client showed a readable name and the exact source-name scalars. The ordinary copy fixture still passed. The broader Windows desktop suite had permission, native rename, and shell failures before it was interrupted to return to implementation. A build from the starting commit reproduced representative junction, ACL, native edit-copy, and replacement-undo failures using the same fixture root. A complete suite run remains a final-stage gate.

The shared review captures ordered source roots, filters that capture by visible marks, validates the target revision off the UI loop and submits it once. Linux regular roots have an opened-source identity check. Reviewed Linux copies retain the opened source descriptor, compare its native identity, mount instance and metadata with the reviewed item, and hash that held descriptor for Read back verification. A source change while copying refuses publication. The executor opens new artifacts relative to a pinned destination directory and records their native creation identity before writing bytes. A reviewed destination captures its Linux mount instance; held directory traversal and created child folders refuse a different instance. New reviewed destination folders and child folders use descriptor-relative creation and have durable identity receipts. Later file writes check their created parent identities. The Linux origin attribute and ordinary file mode are copied through held file handles. New-name staged publication links an unnamed inode from its held descriptor into the pinned destination directory and syncs that directory; a failed or canceled copy closes its unnamed inode without leaving a stage pathname. Direct small copies still create at the target. Reviewed Linux link roots are refused in the draft; links found while traversing a copied folder are skipped before any destination conflict or link write. Relative-folder mappings are refused until their destination creation is bound. Both recovery presenters display named, unnamed and created-folder receipts, with path and identity on separate lines. A new copy uses a fresh panel review. Focused SSH checks passed for an ordinary copy, a created folder, literal Unix naming, origin metadata, and the earlier named-stage refusal. The updated ext4 fixtures passed the 1 MiB boundary, Read back, direct small file, exact literal name, target-name claim, paced cancellation, process interruption, nested folder copy, child-folder substitution, nested-link refusal, source substitution during copy and in-place source mutation checks. A paced 512 KiB direct copy changed its source after the durable `copy-artifact` receipt: the copy retained its named output, the journal had no commit/end, its receipt matched the output's device and inode, and restart showed that exact artifact for review. A killed unnamed-stage copy left no target and restart showed its receipt. The desktop created-folder and unnamed-copy report check passed.

A reviewed Linux folder copy now holds the reviewed source root, enumerates from a held directory, and opens regular children relative to their held parent. It compares each child and mount identity before reading and checks that the original root name still identifies the reviewed folder around traversal and publication. A paced SSH PTY fixture renamed the source folder after the nested file's durable creation receipt and put a same-path sentinel in its place: the job failed with no committed step or journal end, both sources retained their bytes, and the partial direct artifact contained only original-source bytes. The neighboring folder, nested-folder, child-folder substitution, and nested-link SSH fixtures passed. Two Linux Core tests passed for same-content child replacement and root replacement. After the shared copy change, the application draft suite passed 7/7 and the desktop transfer-destination suite passed 17/17. Dynamic mount swaps and all crash-recovery paths still need qualification.

Guarded Replace is now offered only for a reviewed regular, single-link target on Linux x64/ext4. Before retiring the target, the executor records a durable replace intent and exact recovery name, reopens and checks the reviewed inode, size, time and available content hash through a held parent, then moves that name with `RENAME_NOREPLACE`. It links the already verified unnamed incoming inode into the vacant name without replacement. The previous destination stays at the recorded recovery name, and the completed job warns about it. A target changed before the answer is refused. Focused native tests substituted a same-size, same-time target at the retirement boundary and claimed the new target name after retirement: the first sentinel was restored to its name without publication, and the second claimant stayed at its name while the reviewed original stayed at the recovery name. Both uncertain outcomes keep the journal open. The journal scanner now retains uncertain and partly applied intents so the terminal and desktop recovery reports can show the recorded recovery name. A separate Linux crash process was killed before retirement, after retirement and after publication; the second process found the expected OLD and incoming bytes at the recorded names, the exact open recovery intent and no completed journal end in all three cases. The real SSH PTY small, Skip, Keep both, Replace, and stale-target fixtures passed; the Linux Core replacement and journal scan set passed 6/6, the crash set passed 3/3, and the desktop recovery-report and destination-validation set passed 23/23. A qualified recovery mutation and broader platform/filesystem crash matrix remain open.

Offline restore probes with `FileCat.Remote` succeeded for both candidates. The Terminal.Gui probe resolved `Microsoft.Extensions.Logging.Abstractions` 11.0.0, and Consolonia's probe resolved 8.0.3. The desktop lock kept 8.0.3. Those probes establish NuGet selection. Runtime compatibility with the remote provider and the full license and native-load audit still require qualification for each artifact.

The NuGet inventory recorded declared licenses and native assets for 29 Terminal.Gui dependencies and 19 Consolonia dependencies, including the toolkits. Terminal.Gui's package graph includes Onigwrap 1.0.11. Its ordinary copy process had no mapped Oniguruma or curses library. Consolonia loaded `libncursesw.so.6.4` and `libtinfo.so.6.4` and ships a bundled GuiCS assembly. The release audit still needs the bundled and nested native notices.

A read-only interrupted-copy observation walks held, no-follow Linux parent directories and compares the current leaf against its durable artifact identity. The terminal and desktop report a matching object, a different object, or an unavailable path without granting cleanup authority from the snapshot alone. A focused Linux Core test passed all three states, including leaf and parent symlink substitution. The direct SSH restart fixture observed the original artifact, then replaced its name with sentinel bytes and observed the different object while retaining both files. The desktop recovery-report tests passed 6/6.

New Linux direct-copy receipts also record the statx birth stamp and the reviewed source length before the first byte is written. A completed or legacy receipt cannot authorize deletion. On the qualified Linux x64/ext4 fixture, the interrupted terminal review offers a separate cleanup confirmation only for a shorter file with the same inode and birth stamp. The action claims the unfinished journal exclusively, checks its exact receipt and held parent again, records a private retirement name durably, and moves the candidate with `RENAME_NOREPLACE` into a newly created mode-0700 directory before unlinking it there. A file substituted after review is retained, and one substituted at the final retirement boundary is restored without replacing another name. An interrupted retirement keeps its private path in the journal and both recovery presenters disclose it. A second explicit review can complete the recorded private retirement only when the original name remains absent and the held private inode, birth stamp and incomplete size still match. The journal stays open after successful cleanup so other effects still require review. The WSL kernel refused descriptor-only `unlinkat(..., AT_EMPTY_PATH)` with `EINVAL`; this private retirement path is therefore scoped to ordinary ext4 concurrency. A death after the private unlink but before its durable result still needs manual reconciliation, and the broader crash matrix remains open.

The release-test-only receipt barrier stopped a real SSH PTY copy after the durable record and before writing bytes. The harness killed the process, restarted with the same private profile, approved the exact incomplete artifact, and verified the source hash, absent destination, `copy-cleanup-intent` and `copy-cleanup-result`, and no ordinary journal end. The focused Linux Core tests covered birth-stamped observation, removal, same-content substitution after review, retirement-boundary substitution and a retained private path after interrupted retirement. The desktop recovery-report suite passed 6/6; transfer destination and interrupted-intent UI regressions passed 34/34. The test hook is compiled only with `FILECAT_TEST_HOOKS`; ordinary published binaries do not wait on its environment variable.

A second release-test-only barrier held cleanup after the no-replace retirement and before unlink. The SSH PTY fixture killed that process, restarted the same profile again, showed the exact pending private path, approved its revalidated cleanup and observed a durable `copy-cleanup-result` with the original name still absent. Focused native tests replaced the retained file with matching apparent bytes and reclaimed the original target before the second approval; both were refused without removing either object. The two-crash SSH fixture and eight focused Core cleanup tests passed. The second hook is also excluded from ordinary builds.

A third Release-test-only barrier stopped a real SSH PTY copy after the final name was created but before an identity receipt could be written. The process was killed with a zero-byte artifact. Restart showed the durable direct-copy source and destination folder mapping as candidate evidence, but no owned artifact or cleanup action. Pressing C left that file and the journal untouched. This is the required fail-closed boundary for an unrecorded creation; the candidate still needs manual inspection.

Large shared F5 reviews report source-identity preparation progress to both presenters in at most 64 updates per revision. A late worker from an invalidated review cannot overwrite the next revision's progress. The blocked-second-root test confirmed a 1/2 progress state with no accepted job or destination write; the shared draft suite passed 7/7 and the desktop destination-validation regressions passed 17/17. The 10,000-root real preparation timing remains an open gate.

Interrupted-copy scans now disclose when the bounded named or unnamed receipt lists are truncated, or a record is damaged or has an unsupported version. Seeing any copy receipt keeps the journal on the reviewed-copy path even if its payload is invalid. The Linux 1,001-receipt fixture passed and confirmed that generic incomplete-copy cleanup remains unavailable. The desktop recovery-report tests passed 6/6; the terminal build passed. A cap or damaged record still requires manual journal inspection and does not restore cleanup authority.

Dense F5 mark capture now freezes the mark bits and leases the current store and display index on the owner loop, then projects visible-first roots on a cancellable worker. The completed projection is accepted only if the listing, marks, focus and applied view still match; a canceled or stopped terminal session releases the borrowed roots. Sparse marks retain the direct visible-index lookup. The terminal shows an explicit preparing screen with Escape cancellation, and the desktop ordinary local F5 adapter uses the same asynchronous draft contract. The spilled-index Core listing test passed 29/29, the shared draft tests passed 9/9 (including cancellation and a changed mark revision before owner admission), and desktop destination-validation regressions passed 17/17. A normal Linux x64 build passed real SSH PTY `dense-capture` (81 marked roots, cancel with no write or journal) and ordinary `small` (hash-matched file and completed journal). The million-entry, controlled-RTT and 10,000-root preparation thresholds remain open.

## Package and release status

| Gate | Status |
|---|---|
| Package 0 host choice | Terminal.Gui 2.6.0 ANSI was selected because Consolonia lost an embedded escape in the framed-paste fixture. Real WSL/Mac PTY workflows, the Ubuntu 10,000-root review, two million-row synthetic models with filtered and hidden marks, UI latency, memory and scratch retirement passed as recorded below. Per-RID release gates remain separately tracked. |
| Bound local mutation and recovery | Ordinary Linux file copy holds a native destination directory for creation and no-replace publication. Staged new-name copies use `O_TMPFILE` plus descriptor-bound `linkat` on qualified ext4. Reviewed folder sources are held for traversal and regular-child opening, with child and mount identity checks. Created destination child folders have held-parent creation and identity receipts; a substituted child folder leaves the journal open. Static child-mount traversal is refused with `statx` mount identity; a dynamic mount swap still needs a race fixture. Reviewed Linux links are refused until their ownership can be bound. A journaled, retained-original Replace path passes focused Linux x64/ext4 races and three process-death boundaries. Guarded direct-artifact cleanup passes before-receipt refusal, a receipt-bound SSH crash, a second crash after private retirement, and native substitution cases; death after unlink before durable result, dynamic mount races, broader crash boundaries and qualified recovery continuation remain open. |
| Package 1 mixed-version launch interlock | The paired Linux terminal and desktop GUI now use a shared guarded launch admission and a legacy process census before opening account state. The desktop `.deb` stages a tmpfiles fragment for two root-owned `/run/lock` endpoints and provisions them at `postinst configure`; a disposable WSL root verified owner, mode and inode stability on repeated creation. No clean `.deb` install or removal has run, and the endpoints are absent on the current WSL host. Live-device scan exclusion, dormant legacy writers, namespace qualification, Windows/macOS backends, complete launch-order write traces and independent legacy versions remain open. The mechanism does not authorize public terminal release or physical-device scanning. |
| Package 1 startup write inventory | `AppPaths.PlanStartup` now lists the selected `--data` or override layout, portable Data and user fallback candidates, a root-session parent when applicable, portable write probe, scratch/retained originals and runtime temporary storage without creating any of them. A normal-account override test caught and corrected a private-scratch mismatch before check-in. The desktop live-device write check consumes the selected inventory and includes Windows runtime temporary storage. Focused Core tests passed 3/3 on Windows and WSL; the affected desktop temp-folder refusal passed on Windows. The planner is not wired before `SingleInstance.TryForward`/`AppPaths.Resolve`, so it is not a launch interlock. Broader desktop `RecoverySafetyTests` still has environment-limited failures: the Windows drive fixture cannot obtain a backing disk identity here, and tests writing normal `%AppData%` profiles are denied by this sandbox. |
| Package 1 journal ownership slice | Interrupted-job discovery is now read-only by default; the old pathname-based `prune: true` path refuses until an owned retention path is implemented. Ordinary closure opens the journal with an exclusive descriptor, checks the live Unix `flock`, inode and mount, limits Linux to local ext4, checks local-volume status on Windows/macOS, parses CRC-checked durable records from that descriptor, and matches the scanned begin ID/kind/title. It refuses torn, already ended, replaced, live and archive-recovery histories. Source manifests remain as evidence after closure. Windows focused Core tests passed 137 with one skip; Linux ext4 ownership tests passed 10. The full recovery-action claim, safe retention, cross-process continuation reservation/lineage, mutation owner, and shared state locks are still open. |
| Package 1 workspace autosave slice | The desktop now claims a kernel-held local workspace slot for its session before loading the saved layout. A concurrent session writes to a uniquely named workspace visible in the existing workspace list, and a missing/unsafe slot pauses only that session's workspace autosave with an explanation. Unix saves recheck private directory and lock inode/mount identity; Windows uses an exclusive non-delete-sharing file handle. The Workspaces child directory is tightened to mode 0700 on Unix when it is an ordinary directory. Focused Core tests passed on Windows and Linux ext4, and the affected desktop workspace tests passed 18 with one skip. This does not yet coordinate shared settings, history, keymaps, trust, older binaries, or cross-profile mutation authority; redirected Windows roots, macOS and clean-install behavior remain release checks. |
| Package 1 shared settings/history slice | A cooperating desktop session takes a short owner-checked local lock for history on all platforms and settings on Unix, rereads the primary revision, merges only its changed JSON fields, and reports a same-field conflict instead of replacing another session's value. Sparse older JSON and unknown compatible fields in a healthy primary survive a nested edit. The first autosave still creates missing files; a repaired primary keeps its known-good backup. Windows settings now use the same changed-field comparison under their existing profile mutex; appearance replacement still requires an exact whole-file revision. Windows appearance/settings tests passed 8 with one high-integrity skip, Settings dialog tests passed 10/10, and the shared JSON merge tests passed 10/10 on Windows and WSL. This is a partial coordination slice: trust, disconnected legacy versions, local-root qualification on every supported install, and a user-facing conflict reconciliation flow remain open. |
| Package 1 working-set revision slice | Working sets save through the same short owner-checked lock and revision check. The `Sets` array now merges by stable set ID: separate additions survive both sessions, changed fields on one record preserve compatible unknown fields, and a same-set edit or deletion conflict leaves the committed file intact. The focused Core working-set and shared-state group passed 17/17 on Windows and WSL ext4, with one additional deletion-conflict case passing on Windows; the desktop working-set UI passed 1/1. A live session still needs an in-app refresh/reconciliation screen to show another session's new set; the uncoordinated legacy writer remains a mixed-version blocker. |
| Package 1 trust decision slice | FileCat's host-key and FTPS certificate files now take a short verified local writer claim, reread the exact prompt before replacing an atomic bounded text file, merge unrelated servers, and refuse a changed same-server pin. SFTP rechecks accept-once and remembered decisions before credentials. A missing trust parent is not created by a prompt. Windows focused Remote tests passed 32/32 and the additional five trust cases passed 5/5 on Windows and WSL. The full WSL Remote project passed 2,491 with 333 skips and no failures before the final no-parent fixture, which then passed separately. In the desktop SFTP selection, two cases passed, one secret-leak case skipped, and the F4 edit-session case failed after connection with `Cannot edit "remote.txt": The handle is invalid.` on both E: and the sandbox C: temporary roots. This edit-session failure needs separate qualification. Legacy uncoordinated trust writers and Windows `--data` ACL qualification remain open. |
| Package 1 account mutation-owner slice | A pre-existing private local coordination root can supply one kernel-held owner to `JobManager`. Admission retains a lease from before scheduling through queued jobs, pending decisions, native worker and journal retirement; synchronous cancellation and a sync group's children release their own claims. A peer profile gets an explicit refusal before any destination write. The coordinator retains the OS handle if its host is disposed while jobs remain, and Unix verifies the named inode before work. Windows focused Core tests passed 6 with one Unix-only skip; WSL ext4 passed 7/7. The desktop adapter test passed 1/1, and the affected Windows sync, job engine and scheduler classes passed 46 with one environment skip. The private terminal fixture now supplies its root as a mutation owner and shows a retryable F5 refusal if a peer owns it. A WSL fixture held a peer lease, observed no destination or journal after F8, released it, then copied matching bytes with one journal; the Linux terminal test project passed 14/14. Its SSH PTY harness could not rerun here because WSL lacks `paramiko` and `pip`; the earlier SSH receipts predate this owner wiring. Production startup still does not inject a single account root across `--data`; installed launch-guard ordering, edit commits, cleanup/recovery authority transfer, cross-process death, and other non-job mutations remain gates. |
| Package 1 continuation-lineage slice | A reviewed local Copy/Move now takes the configured account mutation owner and an exclusive predecessor journal claim before cleanup. A canceled review releases that unreserved claim, allowing a fresh review. At child admission it durably reserves the exact child ID, prepares a child journal with predecessor ID/name, writes and flushes the predecessor disposition/end while both claims are held, and only then schedules the worker. For scopes beyond the journal header, the claim also holds the complete, terminated source manifest and checks its header prefix and name/inode through admission. An abandoned post-reservation claim, failed admission, torn record or unproved predecessor blocks another transfer; the desktop disables cleanup/closure controls on uncertain rows and its report names the lineage. Focused Core tests passed 10 with one Unix skip on Windows and 11/11 on WSL ext4; affected desktop transfer-review tests passed 18/18. Cross-process crash injection, durable source/parent identity expectations, cancellation after cleanup, and macOS filesystem qualification remain open. Production startup still does not inject the mutation owner or machine guard, so this is not a release authorization. |
| Package 1 ordinary cleanup claim | Desktop ordinary interrupted cleanup now acquires the configured account mutation owner, then an exclusive local journal descriptor claim before reviewing or changing any partial or temporary rename. The action verifies both through every review and mutation check and writes its end on the same held descriptor. A second claimant cannot close or clean up that journal while the first review is open; canceling releases an unclosed claim for fresh review. The affected Core group passed 22 with two Unix skips on Windows; focused WSL ext4 cleanup-claim tests passed 3/3, including held-name replacement. The affected desktop cleanup, rename and interrupted-transfer group passed 131 with two POSIX-only skips on Windows. Archive-specific cleanup, other recovery actions, production mutation-owner injection, cross-process death and Mac qualification remain open. |
| Package 2 local inspection slice | F3/Alt+F3 open a held ordinary Linux file into bounded paged text/hex screens inside the private fixture. A loopback SSH PTY observed escaped control bytes, exact hex, long-line panning, a background text hit and line go-to. A same-size in-place rewrite with restored mtime refreshed the held view automatically; replacing its pathname warned while the viewer kept showing the held inode's bytes. Panel S/N/P use Core's cancellable visible-order search; an SSH PTY found successive and preceding names and left a failed search's focus unchanged. Ctrl+L reached a nested fixture directory with a relative path, then refused an escape from the src/dst scope. No destination or journal writes occurred. Focused Linux Core held-content and terminal viewer tests cover native revision, UTF-8/UTF-16 boundaries, text/hex search and sparse line lookup. Full daily-local surfaces, editing and cross-platform qualification remain open. |
| Package 2 private local Move slice | F6 now opens the same captured-source, reviewed-mapping and one-shot submission contract as F5, with a Move job kind. The private review admits ordinary Linux files on the destination's mount and an existing destination directory; folder and cross-mount moves remain gated. Escape created no journal or destination. A WSL fixture then moved `41 00 61` from source to destination and observed one completed Move journal. The shared transfer group passed 11/11 on WSL: a directory was refused before admission, an existing target offered a conflict, Skip preserved both files, Replace was unavailable because the Unix adapter does not qualify reviewed replacement, and Keep Both moved the source to the offered sibling while preserving OLD. The full terminal suite passed 34/34 on WSL. The affected desktop copy-adapter group passed 22/22 on Windows and 22/22 under WSL. This private slice does not qualify a public F6 route or the Package 1 launch gates. |
| Package 3 clean installs | The exact-source `.29` Linux tar/deb passed 100/100 package lifecycle checks on clean Ubuntu 24.04, with verified notices and SBOMs. The Windows ZIP passed its clean-extract refusal and PTY lanes but is unsigned and its positive AppContainer worker lane is unavailable on this host. The Mac ad hoc signed private payload passed PTY and encrypted edit lanes; Developer ID notarization and a quarantine-marked clean launch remain open. |
| Package 5b Linux archive writer | The installed Ubuntu `.29` writer passed delegated user-service and tmux publication with verified cgroup limits, worker role, seccomp and journal; direct SSH and independent Landlock-denied lanes refused before mutation. WSL's undelegated cgroup and ABI 7 continue to refuse writer admission. The VM test receipts and limits are recorded below. |

The installed Linux account owner path is now fixed at `/run/user/<uid>/filecat-mutation-v1`, independent of profile and `--data`. Its opener requires a held shared machine permit, creates one directory relative to a pinned private runtime parent, and binds later claims to that inode and mount. The selected startup write inventory includes this location. Windows focused guard/account tests passed 9 with five Linux skips; WSL ext4 fixtures passed 14/14, including expired and exclusive permits, replaced guard endpoints and account roots, and a live mutation lease that retains the machine lock through host disposal. At this checkpoint the desktop GUI entry used this owner while the terminal entry still awaited its adapter; WSL also lacked the installed guard endpoints.

A separate Linux process fixture now checks both cooperating guard launch orders: a live peer prevents exclusive scan, killing that peer releases its kernel lease, and a later launch refuses before its marker write while the scan owns the lock. A second fixture holds the installed-style account claim in a child, observes peer refusal, kills the child, then checks that the recovered claim keeps the machine scan excluded even after its host guard is disposed. The affected WSL guard/account classes passed 14/14 twice; Windows ran 7 applicable cases with 7 Linux skips. The previously immediate same-process release assertion failed in parallel with child startups but passed alone; it now verifies prompt release within two seconds, and the combined group passed twice. These are private user-owned fixture results, not proof of `/run/lock` installation, legacy exclusion, physical-disk scan admission or clean packages.

A separate `FileCat.Terminal.CompatHost` candidate now publishes one `filecat-tui` apphost whose embedded entry binding is `FileCat.dll`, the exact name the fetched legacy scanner searches. `FileCat.Terminal` is now an implementation library with no managed entry point; a separate `FileCat.Terminal.PrivateHost` preserves the internal SSH prototype. The paired payload contains `FileCat.Terminal.dll` and no runnable `filecat-tui.dll` or unpaired apphost. Offline locked restores from an empty source succeeded for both launchers. Published Linux x64, Windows x64 and macOS ARM64 paired payloads each contained the legacy binding; Linux x64 under WSL and Windows x64 loaded `--version`, while direct `dotnet FileCat.Terminal.dll` in WSL failed with no entry point. The macOS artifact was built but not launched or signed. The paired `FileCat.dll` remains a runnable managed entry, so direct `dotnet FileCat.dll` is a distinct launch form. Public startup and live-device scan remain gated.

A read-only copy of an existing Windows desktop payload's `FileCat.dll` was loaded in the implementation worktree and its actual `IsFileCatAppHost(Stream)` method returned `true` for the newly published `filecat-tui.exe`. This checks the old scanner's byte classification, not a live process census or scan helper.

A separate Linux-native build of fetched `origin/main` inside this worktree ran its actual old `SingleInstance.OtherFileCatRunning` implementation against the paired candidate in a disposable WSL tmux socket. After renaming the only apphost to `nerd-filecat`, the targeted census and full inventory both returned `true` and named that PID as a match. The old privileged `--filecat-recovery-process-census` entry, run as WSL root with that process live, exited 0 with its `running` reply. A direct managed `dotnet FileCat.dll --fixture` process was also reported as a match, though the old scanner classifies any `dotnet` process conservatively. All private sockets and fixture trees were removed after each run. Ordinary WSL inventory logged many inaccessible root process images; a negative ordinary-user census remains unproved. Neither launch order with an active scan reader, a dormant legacy writer starting later, Windows/macOS helpers, nor package-level exclusion has passed. These remain mixed-version release gates.

The Linux desktop GUI entry now opens the installed machine permit, requires a clear legacy process census, creates the account-wide owner under that permit and holds its first mutation claim through framework startup. It supplies the owner to the desktop services, including jobs and the shared settings/history/working-set/trust writers. Three WSL ext4 admission fixtures passed: a legacy or unknown census left the account root absent, and a clear census held then released the startup claim while the machine admission stayed live. With the installed `/run/lock` endpoints absent in WSL, a launched desktop with a disposable `--data` root exited 1 with a plain guard refusal and created no profile directory. Linux desktop worker entry modes still precede this GUI path, and the installed endpoints, full write-root audit and exclusive scan integration are outstanding release gates. This change intentionally refuses the normal Linux GUI until its installed guard is provisioned and the process census can be completed.

The machine permit → legacy census → installed account owner → first startup claim sequence now lives in `FileCat.Core.State.LinuxLaunchAdmission`; the desktop adapter delegates to it. At the first paired safety checkpoint, the legacy-recognizable terminal apphost rejected `--fixture` and every other writable command with exit 65 before creating fixture state. Only the separate `FileCat.Terminal.PrivateHost` retains the disposable SSH workflow. The paired host still answers read-only `--help` and `--version`; its installed census, state root and session adapter were not connected at that checkpoint. The Windows paired-entry test observed unchanged source bytes, an empty destination and no fixture lock, journal or scratch after refusal. The desktop adapter built on Windows, with its four Linux-only admission tests skipped there; the newly published Linux x64 desktop test payload passed those four cases on WSL ext4. A self-contained Linux x64 paired apphost refused a real `/tmp/filecat-terminal-*` source/destination fixture at exit 65, leaving the source bytes `41 00 61`, destination empty and no fixture lock, journal or scratch. The desktop archive worker modes verify parent lifetime, a startup nonce, cgroup and confinement before parsing, and the picture worker writes only its bounded stdout response; they do not establish an independent GUI profile or job writer. Their packaged helper and runtime write roots still need the complete startup trace before release.

The terminal presenter now consumes `ITerminalSessionPaths`, so the private fixture and a guarded local state layout drive the same panels, reviewed draft, job engine and Operations screen. `InstalledTerminalPaths.Open` requires an already admitted Linux launch, an ordinary account, an owned private pre-existing data root and two ordinary local directories. It keeps the first account claim through listing scratch and job retirement; one session-specific scratch directory is removed only after the session drains. Its WSL ext4 fixture used real `src` and `dst` directories, accepted F5, observed `41 00 61` at both source and destination and one completed journal, while a second account claimant remained excluded. A mode-0755 data root was refused before any profile or scratch directory appeared. The complete Linux terminal test project passed 32/32 after the path abstraction. At this checkpoint the paired command still could not enter this adapter; the production census and installed guard endpoints were absent.

The legacy apphost binding classifier now lives in `FileCat.Core.State.FileCatProcessImage`. Desktop `SingleInstance` delegates its unchanged bounded image check to that shared class. The Windows desktop renamed-apphost regression passed its real apphost, split bindings, negative names and oversized/incomplete reads. At this checkpoint the Linux process inventory and visibility check had not moved into the terminal; sharing the byte classifier alone did not clear a paired launch.

The paired Linux command now parses real local `--left`, `--right`, `--profile` and `--data` options (with current-directory/home panel defaults). It opens the installed machine guard, runs `LinuxLegacyProcessCensus`, obtains the shared account owner and keeps its first claim through the terminal session before `AppPaths.Resolve` or listing scratch can write. The census uses held `/proc/<pid>` directories, the shared bounded apphost binding matcher and `LinuxProcessVisibility`, extracted from the desktop checker; an unreadable image or incomplete inventory remains unknown. The desktop visibility suite passed 23/24 on Windows with one Linux skip and 25/25 under WSL. The Core renamed-running-image census fixture passed 2/2 on WSL; the full terminal suite passed 32/32 there and 14 applicable cases on Windows with 18 Linux skips. A self-contained paired Linux apphost under a disposable local PTY exited 65 at the absent pre-provisioned `/run/lock` endpoint, leaving `41 00 61` at the source, the destination empty and the explicit data root empty. Its read-only `--help` and `--version` commands load. A positive installed launch, default state-root path, privileged negative census, live-device exclusion of dormant legacy writers, full write-root tracing and clean packages remain unqualified; this candidate is still not a public release row.

The paired apphost and private host restore normal Unix terminal keyboard mode on exit. A fresh Linux x64 paired publish under a disposable WSL PTY showed .NET emitting `ESC[?1h ESC=` on startup; both `--version` (exit 0) and the missing-guard refusal (exit 65) ended with `ESC[?1l ESC>`. The refusal fixture again kept the source at `41 00 61`, destination empty and explicit data root empty. A locked restore initially failed because Wcwidth became centrally managed while four terminal project lock files still recorded it as transitive; those locks were regenerated with the pinned 5.0.2 version, then the self-contained publish succeeded. This is a local PTY control-byte check, not an installed SSH test.

Before selecting the installed terminal's default or explicit state layout, the guarded path adapter now inventories the planned write folders without creating them and refuses an existing link in any path. A WSL ext4 fixture placed `data/profiles` as a link to a sibling directory, then verified that an admitted launch refused before creating a profile or writing into that sibling. The rebuilt Linux terminal suite passed 33/33. This path check handles existing links; descriptor-bound creation and a concurrent link-swap witness are still required for the release write-root gate.

Desktop operation-report export now acquires the injected account mutation owner after file selection and holds it through stage creation, publication and stage cleanup. With a competing owner, a focused fixture left an existing report unchanged and created no stage; after release it wrote the report and left no stage. The directly affected desktop owner suite passed 3/3 on Windows and 3/3 under WSL. This covers the report-export writer; other direct desktop write routes still need the Package 1 inventory and their own authority checks.

Windows virtual clipboard-file staging now acquires the same owner before creating its private tree; disposing the prepared selection reacquires it for cleanup and defers removal when a peer owns mutations. A competing-owner fixture created no staging folder; after release it staged the expected bytes, retained them when a new peer held cleanup, and removed a second selection with a clear owner. A completed copy reports deferred cleanup, which relies on the owned stale-sweep route. The Windows clipboard intent class passed 52 with one case-sensitive-filesystem skip. Benchmark JSON export also takes the owner through its file write and returns failure when output cannot be saved. Windows production still needs its machine-wide launch interlock and owner injection; these changes qualify only compositions that supply that owner.

Desktop archive drag export now acquires the account owner before staging a bounded member copy and reacquires it for each unhanded discard. A peer owner refuses before the drag folder appears. If ownership changes after staging, a failed conversion or canceled drag retains the private copy and reports that the next owned stale-temp sweep must remove it; an ordinary clear-owner discard removes it. The focused real-ZIP drag class passed 14/14 on Windows and 14/14 under WSL. This is a cooperating-host write-ownership slice; the drag payload, external handoff and every startup write root still need their own release qualification.

Desktop Settings text exports, file-list exports and checksum manifests now take the configured account mutation owner before opening their output and keep it through publication and cleanup. An existing text-export fixture under a peer owner kept its old bytes and created no stage, then successfully replaced the bytes after the peer released the claim. The directly affected desktop group passed 14 with one opt-in EFS skip on Windows and 14 with one EFS skip under WSL. The checksum dialog regressions are included in that group. Analysis private scratch and native owned stores can keep writing after preparation returns, so their Package 1 owner boundary remains a lifetime-wide design task rather than a short open-time lock.

Desktop report windows now receive the configured job manager from file details, file lists, interrupted and undo reports, Operations, supplementary values and storage-call pages. Save acquires its direct mutation lease after the picker returns and holds it through output, native replacement where applicable and close. A competing-owner fixture preserved the existing report bytes and created no new output; releasing the peer allowed the same window to save. The focused report-window group passed 34 with four opt-in storage/EFS skips on Windows and 34 with four skips under WSL. After tightening detached Operations views to require their main owner, the affected Windows report/storage-call group passed 32 with four skips. General Unix report replacement still writes the selected pathname directly and needs reviewed identity-bound output before a public cross-process claim.

The directly affected desktop account-owner adapter tests passed 2/2 on Windows and 2/2 on WSL ext4. A wider Windows temporary-sweep run passed 5 and failed 4 while creating directory symlinks in `TemporaryLinkFixture.FolderLink` with `Access is denied`, before the changed admission code ran. That environment limitation remains separate from the focused admission result.

An installed-owner Linux desktop composition now refuses live-device recovery at the review and reader boundaries. The direct reader refusal was exercised without opening any device; the four focused admission/refusal tests passed on WSL ext4. Image recovery remains the available read-only tier until an exclusive scan lease and the legacy-writer exclusion are proven.

Desktop interrupted Copy/Move continuation now binds its held predecessor claim to each reviewed cleanup check. The affected interrupted-transfer UI class passed 18/18 on Windows. The existing Core continuation tests cover claim replacement and durable lineage, but a cross-process death during the desktop cleanup window is still a release-gate fixture.

The desktop's approved "mark interrupted recovery reviewed" path now takes `JobManager.BeginRecovery` before saving its report or closing tracking. It holds the account mutation owner and exact exclusive journal claim through the closure receipt. The two directly affected desktop cases passed, then the interrupted rename, transfer-intent and archive-recovery desktop group passed 77/77 on Windows. The ordinary Core claim group passed two with the Unix inode-replacement case skipped on Windows. The larger recovery and archive paths still need the same ownership audit before Package 1 is complete.

The private terminal's incomplete direct-copy cleanup now takes the account mutation owner and an exclusive claim on the exact reviewed-copy journal before it checks the artifact. It keeps both claims while the deletion prompt is open and reuses the held journal descriptor during the approved native cleanup. Escape releases them without changing the source, artifact or journal; a second claimant is refused during the prompt. The Linux ext4 Core cleanup group passed 10/10, including claimed pending-retirement completion, and the terminal presenter owner group passed 2/2 on WSL. These are focused fixture results; a fresh SSH PTY and public installed launch path still need qualification.

Desktop edit-session actions now ask `JobManager` for the same account owner before direct private-copy creation, retained-copy publication/removal, discard, legacy retirement, session acknowledgment and temporary-copy cleanup. Ordinary and native archive/remote commit snapshots keep that claim through job submission, so a queued job takes its own lease before the caller releases it. Save Copy keeps one claim from capture through publication and temporary cleanup. The focused account-owner group passed 7 with two Linux skips on Windows and 9/9 on WSL. The Windows legacy edit preparation, commit, save-copy, demand and publication classes passed 266/266. A broader selected edit run had 112 passed, 12 skipped and 100 failed; the native edit-store cases hit `NtFile.Rename` with `The handle is invalid` during fixture creation before the changed view-model paths, matching the earlier SFTP F4 blocker. Native edit-store qualification and installed owner injection remain open.

Desktop hex Save, Save As, in-editor interrupted recovery, the Tools recovery action and journal discard now acquire account mutation authority through their native write calls. The earlier affected Windows hex editor/recovery group passed 10 with four platform or EFS skips.

Hex recovery finish/rollback and discard now take one short private directory claim, recheck the reviewed journal's identity, digest and current name, and refuse a competing claimant. The Tools discard button passes its reviewed record; unreadable journals stay available for inspection instead of being deleted by pathname. On Windows EFS-capable local volumes the existing transacted held-file removal retires the exact journal; other volumes still use a checked pathname retirement and need native exact-delete qualification. Focused Windows platform journal tests passed 15 with four EFS-dependent skips, including changed/replaced journals, claim contention and successful discard; desktop hex editor tests passed 10/10. Public account-owner injection and the non-transactional retirement boundary remain Package 1 gates.

Named desktop workspace Save now takes a short owner-checked local writer claim around the final reviewed revision check and publication. A second cooperating writer can no longer publish between those steps. The Windows workspace save/restore group passed 19/19, and a new competing-writer case passed with no workspace file created and the original draft offered again; the earlier save-safety class passed 14/14.

Named desktop workspace deletion from the chooser now captures the displayed file digest before Ctrl+Del, then takes the same short writer claim and checks that digest before removing the file. A changed file or competing writer leaves it in place with a visible refusal. The Windows save-safety class passed 17/17, including changed, contended and unchanged deletion outcomes. Older uncoordinated binaries and external writers remain outside this cooperative state lock.

When a desktop composition has an account mutation owner, its asynchronous startup sweep now acquires that owner before deleting stale drag, clipboard and preview scratch. A competing session defers the sweep; the next admitted startup can remove the same stale fixture. The two directly affected Windows desktop sweep tests passed. Four link-fixture tests in the broader class could not create Windows junctions in this sandbox (`Access is denied` in `TemporaryLinkFixture.FolderLink`), before reaching sweep code. Production startup still does not inject this owner, and startup writes before the sweep remain part of the launch-interlock gate.

Desktop settings, history and delayed working-set publication now also take the injected account mutation owner around each short state save. Under a competing peer lease the settings and history files remained byte-for-byte unchanged and no working-set file appeared; after release the same pending in-memory changes saved. The focused Windows desktop adapter group passed 2/2 and the Core working-set regression group passed 8/8. This only governs compositions that inject the owner; production startup and other direct state writers still need the same authority audit.

Remembered SFTP host keys and FTPS certificate pins in the desktop composition now take the same account owner before their existing short trust-file claim and approval recheck. A peer lease left both files absent; after release both exact approvals persisted and were recognized. Focused Remote trust tests passed 19 with two existing platform skips, and the affected desktop adapter group passed 2/2 on Windows. The production owner-injection gate remains open.

Desktop registry raw-data export now holds account mutation authority through its temporary file and publication. Bulk-rename editor handoff holds it while creating and later removing its private name list, and reports a retained list if cleanup cannot acquire authority. The affected Windows bulk-rename and registry-bounds group passed 11 with one skip; the editor round-trip scope group passed 9/9. These are narrow direct-writer changes; the native publication and conflict contracts still require their package-specific review.

A stopped ordinary cleanup now reacquires the account owner and exact journal claim before retaining its cancellation report. Archive retained cleanup acquires the account owner before the native archive review lease and verifies it through execution, report saves and native closure. The affected Windows desktop interrupted rename, transfer-intent and archive recovery group, including retained cleanup UI, passed 94/94. Production startup still has not injected the installed account owner, and other non-job mutation routes need an authority audit.

Packages 1 through 6 remain incomplete and their release dependencies are open. The viewer is an independently verified private Package 2 slice; it does not bypass the Package 1 interlock. The release matrix still needs clean Ubuntu Server, Windows and macOS results. The prototype keeps its state within the private fixture.

The Linux desktop Debian payload now installs `filecat-launch-guard.conf` under `/usr/lib/tmpfiles.d` and its `postinst configure` runs `systemd-tmpfiles --create` before any GUI launch. The package declares a tmpfiles provider dependency. `eng/TerminalHostComparison/test-launch-guard-tmpfiles.sh` used a disposable WSL `/tmp` root to verify both endpoints are root-owned mode 0644 ordinary files and a second create preserves both inode identities; the packaging script passed `bash -n`. This has not exercised a built `.deb`, a clean install, a boot transition, or a terminal package. The current WSL machine endpoints remain absent by design until an isolated install gate.

Linux desktop report-window saves now write UTF-8 bytes to an unnamed stage in a held local ext4 directory and claim only a free final name. Existing targets and linked or replaced parent paths refuse before an output name is created; a late competing leaf preserves its bytes. The new Core filesystem fixture passed 4/4 under WSL ext4, covering byte output, late name claim, parent substitution/link and cancellation. The affected desktop report-window group passed 28 with four existing opt-in skips on Windows and under WSL. This changes Linux Save As behavior for an existing report name: the user must choose a new name. macOS still uses the older pathname output, and a reviewed identity-bound replacement policy remains open.

The Operations report now streams through that same Linux held-directory, unnamed-stage and free-name publication without materializing its potentially large retained-detail report in memory. An existing report stays intact when the selected name is occupied; the user must choose a new name. The Core output group passed 5/5 on WSL ext4, including a streaming producer failure that left no visible prefix. The affected OperationReport desktop tests passed 9 with one existing EFS opt-in skip on Windows and WSL; the WSL report-window group remained 28 passed with four opt-in skips after the shared output refactor. Other Unix direct writers and macOS report publication still need the same review.

Settings advanced-text export now sends its already bounded UTF-8 bytes through the Linux held-directory, unnamed-stage and free-name claim. The dialog reports that Linux preserves an existing selected file and asks for a new filename; a name that appears after the picker is also refused by the native claim. The affected desktop exchange tests passed 4 with one existing EFS opt-in skip on Windows and WSL, and the WSL report-window group remained 28 passed with four opt-in skips after the byte-writer refactor. Other Settings, list and checksum output routes keep their own owner checks but still need their per-platform publication review.

Desktop checksum manifest saves now use the same held ext4 parent and unnamed-stage free-name publication on Linux, preserving the existing manifest even when a replacement was requested before the save. The manifest keeps its exact UTF-8 bytes without a BOM. An occupied name, an account-owner conflict and a linked destination all refused without changing the prior bytes; a free name published a complete manifest. The affected desktop checksum and dialog group passed 12/12 on WSL and 11 passed with the Linux-only fixture skipped on Windows. macOS and the remaining direct output routes still need publication review.

Windows checksum manifests now use the existing native metadata-output stage rather than direct truncation. The native saver accepts an explicit no-replace policy for a name that was not approved at the dialog; its atomic new-name path refuses a later occupant. A focused Windows fixture preserved an unapproved occupied manifest and published the exact UTF-8 bytes of a separately approved replacement, with no sibling stage retained. The affected checksum group passed eight with the Windows-only fixture skipped on WSL, and the focused Windows output fixture passed with its Linux-only counterpart skipped. macOS still uses its older pathname output; the Windows native replacement's platform limits remain governed by the metadata-output qualification.

The developer `--benchmark-out` JSON path now takes the Linux held ext4 free-name publisher under its existing direct-mutation owner; an occupied output name is refused. The desktop Release build passed with zero warnings. A live benchmark run and non-ext4 output behavior remain qualification work, not release evidence.

Desktop diagnostics ZIP export now holds the account mutation owner and builds a complete archive in a Linux unnamed ext4 stage before claiming a unique visible name. An owner-contended WSL fixture left the export directory empty; the admitted bundle reopened with its environment and settings entries. The diagnostics and security-route group passed five tests with four Windows-only skips on WSL; the affected diagnostics group passed two with the Linux-only fixture skipped on Windows. The preview and redaction behavior remain covered by those groups. Other direct ZIP/output routes and macOS publication need review.

Terminal Operations now opens a paged detail for a selected job (`D`): it reads individual root receipts and bounded issue slices, shows the reviewed destination base and the exact requested target for a single local Copy/Move source, and scrolls the selected source or issue evidence. Home/End reach the first/last job. A WSL fixture copied bytes, inspected its committed root and requested target, repeated the copy, chose the bound default Skip, then inspected the failed/skipped root and issue against two durable journal outcomes and unchanged files. A second fixture canceled after observing nonzero transfer progress and confirmed source bytes, absent final destination and a Canceled journal end. Windows Core journal/job regressions passed 64 with two platform skips, the shared copy-draft tests passed 9 with three Linux skips, and desktop transfer/progress regressions passed 49 with one high-token skip. Finished jobs keep the same first 64 source paths already stored in the journal header. For larger selections, an account-owned background pass streams exact names to an unnamed Linux ext4 scratch inode with a sparse 128-root index, releases the listing lease, and retains only three decoded blocks. The inode disappears when the history row retires, the session exits or the process dies. A 140-root WSL fixture inspected the last root beyond both the header sample and the first sparse block, confirmed source and destination bytes, found no named scratch file, and observed an empty scratch directory after exit. The WSL terminal project passed 40/40; the native anonymous scratch fixture passed its no-name, link and shared-directory cases. If this private receipt cannot be built, Operations says that later source names are unavailable while keeping their outcome indices. Million-root latency, memory and scratch peaks, other filesystems and non-Linux hosts remain Package 2 qualification gates.

The selected Operations job now shows accounted work using Core's desktop progress estimator, current item, observed transfer rate and an ETA only after final scope and enough pace samples exist. The bar is labeled accounted because skipped or failed planned work can advance it; the separate committed/skipped/failed and physical byte counts remain visible. A paced 4 MiB WSL copy fixture saw the live file and rate, verified the pause held its byte count and unpublished destination, resumed to identical bytes and a completed journal, then displayed 100% accounted. The complete WSL terminal project passed 40/40 after this change.

Plain `z` on Panels or Operations now calls Terminal.Gui's Unix suspend driver only when an interactive parent shell in the same session can bring its foreground process group back. A controlling-PTY harness keeps a shell-like supervisor in another process group: on WSL it observed SIGTSTP, canonical input and echo before the stop, raw input and a full FileCat redraw after foreground continuation, then a clean F10 exit with the shell modes restored. A second PTY without a parent shell displayed a suspend refusal, stayed responsive and restored the shell modes on exit. The complete WSL terminal project still passed 40/40. The harness covers local PTYs; SSH/tmux, macOS and a disconnect while stopped remain qualification rows.

Current source inspection corrects older notes above about Linux production owner injection: the desktop entry passes `LinuxDesktopAdmission.MutationOwner` to `AppServices.Initialize`, and its job manager receives it. This has not passed a clean installed launch. The paired Linux terminal now releases its account startup claim after path/session setup while keeping the machine permit through exit. A WSL private admission fixture proved a second cooperating launch and peer owner can coexist during idle browsing, a copy attempted while that peer owns mutations creates neither a destination nor a journal, and a fresh review after peer release commits matching bytes and a Completed journal. Session exit returned its private scratch directory to baseline. The focused paired path group passed 3/3 and the full Linux terminal suite 40/40. Listing spill in the unique private session scratch remains under the machine permit but is not separately account-owned; linked-path/substitution, very large spill and installed cross-host qualifications remain Package 1 gates. Windows and macOS production owner composition are also open.

The paired Linux terminal now pins its mode-0700 ext4 session scratch and gives large listing spill writers a `/proc/self/fd` path to that held directory. A WSL fixture forced `EntryStore` and external sort/view spills, moved the visible scratch name and replaced it with a symlink: subsequent spill files stayed with the held inode, and the linked outside directory remained empty. Empty scratch retirement now opens the parent without following links, renames the exact held directory to a private name without replacement, verifies its identity and emptiness, then removes it relative to the parent; a test-time substitution immediately before rename refused and preserved both the held directory and outside target. The focused Core fixture passed 3/3 and the full WSL terminal suite passed 40/40, including a spill while a peer owned mutations and removal after session exit. Same-account adversarial races around final directory unlink, installed state-root swaps, giant spill limits, and clean installed launch remain release qualifications; the terminal still requires a local ext4 scratch root.

Session scratch creation now also takes the held-parent route. A WSL test moved the parent and replaced its visible name with a symlink after the parent was pinned but before creation: the new directory appeared only under the held original parent, the linked target stayed empty, and startup refused when the visible path no longer matched. The focused native fixture passed 5/5. This covers the session child, while `AppPaths.Resolve` still creates its broader state layout by path; concurrent substitution of those earlier write roots remains a release gate.

The paired Linux terminal now selects an `AppPaths.PlanStartup` candidate without running `AppPaths.Resolve`'s pathname creation or portable write probe. It creates the selected state folders through held no-follow parent descriptors, tightens each owned folder with `fchmod`, and requires the held/named directory to agree on local ext4. An existing link refused before writing its target; moving a parent and substituting a link between pinning and creation left the new folder on the held original and refused startup. A second cooperating creator of the same private leaf was accepted only after reopening and checking owner and mode. The WSL Core layout/AppPaths group passed 5/5, the terminal suite passed 40/40, and the Linux desktop admission group passed 4/4. A read-only portable state candidate now refuses the terminal launch and needs an explicit private `--data` root; there is no silent fallback to the user's normal profile. Later journal and state file operations still use visible paths, and default-home, multi-process installed, and clean-install qualification remain open gates.

The paired Linux terminal now holds its private ext4 journal directory for the session. Ordinary job journals and large-selection `.sources` sidecars are created beneath that held descriptor, with a separate visible path retained for recovery; each live journal record checks the held file against that durable name. A WSL F5 fixture replaced the visible journal directory with a link before submission and observed a Failed job, empty destination, empty replacement target and no journal created in the moved directory. Another guarded F5 copied 140 exact files, verified source and destination bytes, a Completed visible mode-0600 journal and no finished sidecar. A Core fixture replaced a live journal leaf and saw the next intent refuse before changing replacement bytes, confirmed the old scanner reports a held writer as in use, and recovered all 65 names from an interrupted visible manifest after both holders closed. The focused Core journal/transfer group passed 341/341 before the last recovery fixture, then the held-directory class passed 4/4; the full WSL terminal suite passed 42/42. The desktop transfer/journal/owner group passed 40 with one Windows-only skip on WSL; the affected Windows owner group passed 3/3. That desktop group exposed an older Linux test expecting overwrite of an occupied report, so its peer-owner case now uses a free Linux name and verifies the old file remains intact. Same-account namespace substitution after a journal check, installed cross-process recovery, giant manifest latency and complete write-root tracing remain release gates.

Terminal interrupted-job discovery now checks that the visible journal directory still names its held inode before and after the scan. Cleanup review and the final approved cleanup action repeat that check. The substituted-directory WSL fixture showed a visible recovery-scan refusal; the full terminal suite remained 42/42. The underlying recovery claimant still needs a held-directory design for multi-process namespace races, and no clean installed recovery test has passed.

An opt-in WSL runner now gives the guarded default-home tests a disposable `/tmp` HOME, XDG config/data roots and .NET CLI home. `Guarded_default_layout_resolves_inside_an_isolated_home` passed 1/1 and confirmed the selected owned folders remain private under that home. `Guarded_default_home_F5_uses_isolated_state_and_commits_matching_bytes` passed 1/1 through the installed terminal paths and local session adapter: it copied `41 00 61`, confirmed matching destination bytes and a Completed journal under the isolated default state. The runner removed its temporary home. These fixtures use private guard/account endpoints and an in-process session; a packaged launch through installed machine endpoints and a real SSH PTY remain separate gates.

Terminal reviewed-copy cleanup now passes its held journal directory into the shared recovery claim. The claim opens the exact journal leaf with `openat` and `O_NOFOLLOW`, verifies its inode, owner, mode and visible durable name, and retains that descriptor through review and action. The desktop adapter still uses its existing claim route. On WSL ext4 the focused Core cleanup/held-journal group passed 16/16, including an active-reader claim refusal, an intact reviewed artifact and outside journal after leaf-link and directory-name substitutions, plus a successful owned cleanup with a durable `removed` result. The terminal suite passed 42 with one opt-in isolated-home skip; selected Windows desktop recovery, destination and ownership regressions passed 38/38. Same-account substitution during the later cleanup mutation, cross-process installed recovery and complete clean-install evidence remain release gates.

A terminal job manager's continuation claim now uses the same held journal directory. It opens the predecessor journal and, for a scope beyond the journal header, its source manifest with `openat` and `O_NOFOLLOW`, checks both held files against their visible durable names after claiming, after the durable reservation and after the disposition/end write, and reads the child journal's lineage through the held directory. A WSL ext4 fixture replaced the predecessor's 65-root manifest with a symlink to a same-content copy: the claim refused, the copy kept its bytes and no reservation was written. After the manifest was restored, the continuation reserved the assigned child, wrote its disposition and end, and the canceled child left the destination empty. On WSL ext4 the continuation, held-journal, direct-copy cleanup and claim classes passed 28/28; on Windows at medium integrity they passed 23 with five Linux-only skips. The full WSL terminal suite passed 42 with one opt-in skip, and that isolated-home case passed 1/1 under its runner. The desktop interrupted-transfer and rename classes passed 56/56 on Windows at medium integrity, and the wider interrupted cleanup, archive recovery, selection, destination-validation and background-decision group passed 85 with two POSIX-only skips. The terminal still offers no continuation action, and the death-before-reservation, after-reservation and after-child-start crash witnesses remain open.

Cross-process continuation crash witnesses now run a separate `FileCat.CoreCrashHarness` process that admits a continuation through the real `JobManager` (worker concurrency 0) and kills itself at one boundary: after the exclusive claim, after the durable reservation, after the assigned child's journal exists, or after the predecessor's disposition/end. The test process then acts as the restarted owner. In every case the source keeps `41 00 61`, the destination stays empty, and the account mutation owner can be reacquired. Death after the claim leaves the predecessor bytes unchanged and a fresh continuation claim succeeds. Death after the reservation leaves one reservation naming the printed child, no child journal, and a blocked predecessor that refuses generic closure and another continuation. Death after the child journal leaves both records: the reserved predecessor, and a child whose begin names its predecessor but whose lineage is unproved, so neither can start another transfer. Death after the disposition leaves the predecessor ended and the queued child as the only interrupted job with proven lineage. The harness must exit by the selected kill (SIGKILL on Linux, `TerminateProcess(-1)` on Windows) with no unhandled exception. WSL ext4 passed all eight plain and held-journal-directory cases; Windows at medium integrity passed the four plain cases with the held route skipped. The affected Windows job engine, scheduler claim, retirement, cancellation, recovery-job and multi-source admission classes passed 142 with three environment skips. These witnesses use private fixtures and the shared job engine; installed terminal crash recovery and a terminal continuation action remain open.

Package 2 now has reviewed Trash and permanent deletion. F8/Delete and Shift+F8/Shift+Delete open a shared `LocalDeleteDraft` over the frozen effective selection; hidden marks stay out unless F4 includes them. Preparation captures each root's identity and Linux mount on the device worker, classifies Trash availability, refuses a root that is itself a mount point, and for a permanent folder deletion counts files, folders, links and bytes within a 4 s / 2,000,000-entry budget, reporting a lower bound when it stops early and the mounts it will keep. Trash accepts on Enter; permanent deletion requires the typed word `delete`, so a held or repeated key cannot approve it. The submitted job carries the reviewed identities. The executor refuses a root whose metadata or identity changed. A Trash root moves with a no-replace `renameat2` into the user's trash on the same file system, and a substitute that took the name is renamed back with its trash record removed. A permanent folder deletion walks held no-follow descriptors, sets each name aside, checks its identity and only then unlinks it, never following a link or entering another mount. There is no pathname fallback: a file system without no-replace renames refuses. Desktop delete and recycle routes, which supply no reviewed identities, are unchanged. On WSL ext4, seven focused Core removal/trash/job cases (including set-aside substitution of a file, a nested file and a trash item, a replaced root, links to an outside folder and a declined read-only file), the seven existing trash tests and three terminal flows passed: a focused-file Trash through Escape and the Delete key, hidden marks left out until F4, and a counted folder deletion that waited for the typed confirmation and kept its symlink target. The full WSL terminal suite passed 45 with one opt-in skip. On Windows at medium integrity the affected Core job, sync, retry and recycle groups passed 50 with 11 platform skips, and the desktop administrator, sync, recycle-place, drawer and capacity groups passed 35 with six administrator-token skips. Mount refusal inside a tree and bind mounts are implemented but not exercised (WSL offers no mount privilege); macOS, Windows and non-ext4 routes are unqualified, and Trash restore or undo is not wired into the terminal.

Reviewed deletion and Trash moves now refuse file systems other than ext4, XFS, Btrfs and tmpfs before creating a Trash folder or touching an item, and the deletion review reports that refusal per root. An opt-in Core test pointed at WSL's 9p `/mnt/e` (`FILECAT_TEST_UNQUALIFIED_DIR`) saw Trash, file and folder removal refuse, the item and folder keep their bytes, and no trash folder appear; the removal and trash classes passed 15/15 on WSL ext4 with that case enabled.

A separately compiled human-check build (`dotnet publish src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj -c Release -r linux-x64 --self-contained -p:FileCatHumanCheck=true`) adds `filecat-tui --human-check` for a person's hands-on check on an ordinary Linux account such as WSL. It is not a release: its machine guard lives in the account's private `/run/user/<uid>/filecat-human-check` folder, so it coordinates only that account's FileCat processes, and its legacy process census is shown on the first screen instead of refusing. The release entry is unchanged and fail-closed. On WSL Ubuntu 24.04 the real census, run as an ordinary account, met 52 root-owned processes whose images it cannot open, so the release census is always incomplete there; an installed ordinary-account terminal cannot start on such a host until the paired-deployment design settles the census policy. A local PTY driver in WSL ran the published self-contained check build with a disposable HOME, XDG roots and `--data` folder: it showed the notice, copied `41 00 61` with matching bytes, moved a file into the isolated Trash, held a permanent folder deletion until the typed word and then removed the folder, quit with exit 0 and restored keyboard mode and the main screen. The packed tarball (SHA-256 `9367b3ec34c428e623fb9a826e03ee30a5dc8b7446c656a20caa9800b6a6fe77`) extracted with ordinary modes and identified itself as a human-check build. The terminal suite passed 45 with one opt-in skip.

Reviewed moves now include ordinary folders on the destination's Linux mount, and F2 renames a folder through the same route. The shared draft refuses links, other mounts, unqualified file systems, and an existing destination name for a folder, because a reviewed move does not merge or replace. The executor renames a reviewed root only through `MoveIdentified`: it holds both parents, renames with `renameat2` and `RENAME_NOREPLACE`, and checks that the destination name now binds the reviewed identity. A substitute that took the source name is renamed back, and the root fails before any change. On WSL ext4, the Core identity-bound move case passed (folder moved, occupied destination never replaced, set-aside substitute put back). The Application draft tests passed 13/13, including the folder-merge refusal, a folder move that left a link to it pointing at the old path, and a link refusal. The terminal suite passed 47 with one opt-in skip, including an F6 folder move and an F2 folder rename whose occupied name was refused before any job. On Windows at medium integrity the Core job engine, transfer revalidation and removal classes passed 119 with 10 platform skips, the desktop transfer-destination and interrupted-transfer classes 35/35, and the Application tests 9 with four Linux skips. Moves to another mount (verified copy, then identity-bound removal of the source) remain unavailable.

F4 now hands the focused local file to the terminal editor and Ctrl+O (or the shared `terminal.open` gestures) opens an interactive shell in the active folder. The editor comes from `VISUAL`, then `EDITOR`, then `sensible-editor`, `editor`, `nano` or `vi`; values with quotes or other shell syntax are refused rather than parsed. A program must be absolute or found on an absolute `PATH` entry, and it and every folder on its resolved path must belong to root or this account and not be writable by others (a sticky folder excepted). Arguments are structured, the working folder is the panel's folder, and no shell interprets the command. The editor holds the account mutation lease until it exits; a shell holds none and is documented as an unreviewed external writer. The host now stops and disposes the Terminal.Gui application for a handoff, runs the child in the foreground while FileCat ignores SIGINT and SIGQUIT (as `system(3)` does), then opens a fresh application over the same session; owner-loop posts queue while no application is attached, jobs keep running, and their decisions wait in Operations. A real local PTY in WSL drove the published human-check build: a reading fake editor received the whole typed line, which was appended to the file; Ctrl+C ended only the editor, and FileCat stayed up and reported exit code 130; `/bin/sh` received every keystroke, ran in the active folder and created its marker file, which the rechecked panel showed; F10 then exited 0 and left the alternate screen. The earlier copy/Trash/permanent-delete PTY check still passed, and the suspend harness passed both the parent-shell and parent-less cases on the restructured loop. Two new session tests passed in a WSL terminal suite of 49 with one opt-in skip: F4 resolved the trusted editor with structured arguments and held mutations from a peer until the handoff finished, shell syntax and a peer-owned mutation lease refused, and Ctrl+O used the trusted shell without holding mutations. Handoff over SSH and tmux, a stopped child (vim's Ctrl+Z stops the shared process group), editors that return before the file is saved, and macOS/Windows consoles remain unqualified. The repacked human-check tarball has SHA-256 `8329e9101cfd4069654c2d9f7f2381f23baea8b24691ab47319a1fa0727f9e02`.

Reviewed moves to another mount now use the verified copy route, and each source is removed by identity. Before the full byte comparison the executor records the source's identity, which must match the reviewed root identity for a root file; it must be unchanged after the comparison, and removal goes through `DeleteIdentifiedFile`, with no pathname fallback. A refused removal keeps both copies and reports them. On WSL, a reviewed Move from ext4 `/tmp` to the separate tmpfs `/dev/shm` mount moved a file and a nested folder: both sources were gone, the destination bytes matched, and the journals had two `delete-source` intents and two Completed ends (Application tests 14/14 on WSL; 9 with five Linux skips on Windows). The terminal suite passed 49 with one opt-in skip; on Windows at medium integrity the Core job engine, transfer revalidation and skip/retry classes passed 121 with one skip, and the desktop transfer-destination and administrator groups 20 with six administrator-token skips. Links inside a moved folder are skipped and keep their source folder, and an emptied source folder is still removed by an ordinary `rmdir`.

Guarded Undo now reaches the terminal. Ctrl+Z on panels reviews the most recent undoable job, and U in Operations reviews the selected one. The review reserves the job's recorded inverse plan, lists each step newest first (Trash restore, move or rename back, created item removal), counts what cannot be undone, and warns when newer finished operations are not covered. Enter admits exactly that reservation, and the shared Undo executor applies a step only while the item still matches what the operation left. Panels refresh when an Undo finishes. In WSL terminal tests, a Trash move undone with Ctrl+Z restored `41 00 61` and removed the private trash file and its record; Escape first left it trashed. A same-mount folder move undone with U from Operations came back with its content while a newer copy stayed in place, and U on that copy reported that copies have no Undo. The suite passed 51 with one opt-in skip. On a real PTY the human-check build received raw `0x1A` as Undo rather than suspend and restored a trashed file; the copy/Trash/permanent-delete and editor/shell PTY checks also passed. The repacked human-check tarball has SHA-256 `1e528e44c35a6d0ee27474a1d8c07a17cba3ba75ecad454977ac9534b662e2a9`. Undo of a Trash move restores by pathname without replacing, which is the desktop's existing Unix route; identity binding of the restore is not yet added.

The terminal now runs as a macOS check build. On macOS arm64 the identity-bound route uses `renameatx_np` with `RENAME_EXCL`, `unlinkat` with `AT_REMOVEDIR` 0x80, Darwin's 64-bit-inode `dirent` layout, and an `fstatfs` file-system name of `apfs`. The Trash there is Finder's per-volume folder, which keeps no records. Reviewed deletion and same-mount or cross-mount moves are enabled on macOS. The viewer opens files through a new `MacHeldContentSource`, which walks the parent without following links, opens the regular leaf with `O_NOFOLLOW|O_NONBLOCK` and requires the opened descriptor to be the regular file just observed under that name. `filecat-tui --human-check` on macOS keeps the account mutation owner in the private per-user temporary folder and opens ordinary state folders; it takes no machine launch guard or process census, and its startup notice says so. Testing on the Mac (macOS 27.2.1, arm64, APFS, .NET 10.0.14) found two real defects. A 256-byte `fstatfs` buffer was overrun by Darwin's roughly 2 KiB `struct statfs` and crashed the test host; the buffer is now 4 KiB. More seriously, `WorkspaceAutosaveSlot` passed `open(2)`'s variadic creation mode in a register, so on Apple arm64 the account and workspace locks were created with arbitrary permissions (the Mac's lock showed `----r-xr-x`) and a later session could not reopen them. It now pads registers x2–x7 so the mode travels on the stack, as Core already does for `openat`. After the fixes the Mac passed 15 of 17 identity-bound removal, trash, move and content-pin cases (the two skips are the Linux trash record and the opt-in 9p case), the new lock-mode regression, and 13 of 14 Application draft cases (the `/dev/shm` cross-mount case is Linux-only). A self-contained osx-arm64 check build, ad-hoc signed on the Mac, passed the same local PTY checks as on Linux: copy, Trash into an isolated `HOME/.Trash`, Ctrl+Z Undo, permanent deletion only after the typed word, F4 editor and Ctrl+O shell handoff with all keystrokes delivered, Ctrl+C ending only the child, and a clean exit. WSL passed the lock regression with the coordinator and workspace-slot classes (13/13) and the terminal suite (51 with one opt-in skip). Each Mac run used its own `~/filecat-terminal-check-*` folder and `/private/tmp/filecat-hc-*` fixtures, which were removed. Terminal.app, iTerm, tmux and SSH sessions on the Mac, quarantine-marked launch, Developer ID signing and notarization, and a macOS launch guard and census remain open.

Shared commands can now be remapped for the terminal alone in `terminal-keys.json` in the profile's settings folder, a JSON object of command id to its complete chord list (comments and trailing commas allowed, at most 64 KiB, no link). An unknown command, a chord the shared parser rejects, or a non-object file leaves the defaults in force and says why on the first screen, as does any binding conflict the keymap reports. K in the F1 atlas opens key capture: each delivered chord with its text and its panel and global resolution, paste shown only by length, and nothing runs; two Escapes in a row return. The terminal's own plain-key alternatives (S, N/P, O, T, brackets, comma and period, Ctrl+L, Ctrl+O, z) are not yet remappable. In WSL the override loader resolved `Alt+C` to Copy beside F5 and refused an unknown command, an invalid chord and a JSON array, and key capture listed F5, F10, End and F8 with their commands and a paste length while leaving the file and journals untouched. The terminal suite passed 53 with one opt-in skip three times in a row after an Undo test was made to drain trailing completion posts before reading a refusal.

The owner chose the paired-deployment launch rule on 1 December 2026, and both installed Linux admissions (terminal and desktop) now use it. Installed packages replace older FileCat packages, so startup refuses only when it actually finds a FileCat process that is not a cooperating peer. A process is recognized by its program image binding when that image can be opened, otherwise by its process name (`FileCat`, `filecat-tui`) or entry arguments (that program, or `dotnet` with `FileCat.dll` or `FileCat.Terminal.dll` among its first arguments). Another account's image, or one of this account's with elevated capabilities such as the systemd user manager, cannot be opened by an ordinary account. A FileCat process is a cooperating peer when it, or a parent within four generations (a host's helper worker), holds a lock on the installed guard's active endpoint, matched by device and inode in `/proc/locks`. The remaining risk, accepted by the owner, is a renamed portable copy of an older FileCat running under another account. The earlier strict census remains for recovery scans. On WSL the paired-census cases passed: pure lock parsing and decisions; a real `/proc` run that refused a copied `sleep` named `FileCat`; and acceptance of the same image when it ran under `flock(1)` on a fixture guard's active endpoint. The class passed together with the strict census, machine guard and account-owner classes (20/20), and the Linux desktop admission tests passed 4/4. The first real run found that the account's own systemd user manager has an unreadable image, which an own-image-or-unknown rule would refuse on every logind system; such images are now judged by name. On the new Hyper-V guest `FileCat-TUI-Ubuntu2404` (Ubuntu 24.04, kernel 7.0.0-1017-azure, ext4, logind session over SSH), the packaged tmpfiles fragment provisioned both `/run/lock` endpoints as root-owned 0644 files. The release (non-check) self-contained `filecat-tui` then passed the PTY copy, Trash, Ctrl+Z Undo and typed permanent-delete check with a disposable HOME and data root. A fake legacy FileCat made a launch exit 65 with no profile written, and two installed sessions with separate data roots ran together and exited 0. This is a private payload copied onto a provisioned guest, not a clean `.deb` install; dormant legacy writers, live-device scan exclusion and the package's `Breaks` relation remain Package 3 and release gates.

Package 3 has its first Linux artifacts. `eng/package-terminal-linux.sh` publishes the compatibility host as a self-contained ReadyToRun build with startup hooks off. It writes two payloads: the `filecat-tui-<version>-<rid>.tar.gz` server tarball (which carries the launch-guard tmpfiles rule, `install-launch-guard.sh`, the manual page and a README) and the `filecat-tui_<version>_<arch>.deb` package. The package installs `/opt/filecat-tui`, `/usr/bin/filecat-tui`, `filecat-tui(1)`, `/usr/share/doc/filecat-tui/copyright` and its own copy of the guard rule, and its postinst runs `systemd-tmpfiles --create`. Its control file declares `Breaks: filecat (<< <release>~)`, the package half of the owner's paired-deployment rule. Each payload gets an SPDX SBOM. Notices come from a new terminal-only snapshot, `licenses/terminal-dependencies`, whose package set is exactly the 29 packages of the compatibility host's lock. `eng/TerminalNotices/make-terminal-notice-snapshot.py` writes the snapshot and `--check` verifies it offline. It retains archive license and notice members and, where an archive has none, the license file at the package-declared commit, as for Terminal.Gui, Markdig, Wcwidth, the TestableIO packages, Testably, TextMateSharp and Onigwrap, plus `LICENSE.TXT` from `dotnet/dotnet` for the eleven 11.0.0 Microsoft packages. ColorHelper and JetBrains.Annotations declare no source commit, so their SPDX MIT text is retained. TextMateSharp.Grammars' embedded third-party grammars are a recorded gap. The SBOM tool now reads a renamed launcher's binding (`filecat-tui` bound to `FileCat.dll`). Two clean packages built in WSL from `db047a995` (1.1.0-dev.terminal.4 and .5, SHA-256 of the .5 package `9dfc5e79…ccdb04`, of its tarball `ccb135fa…075712`) passed `eng/TerminalHostComparison/test-terminal-deb.sh`, with 68 checks and none failing, on the new Hyper-V guest restored to its clean checkpoint (Ubuntu 24.04.5, kernel 7.0.0-1017-azure, ext4), driven over SSH as an ordinary sudo account with the PTY coming from the harness. The package refused to configure next to a stand-in `filecat` 1.0.0 package (Breaks). apt installed .4, its PTY workflow passed, and .5 was installed over it with the guard inodes unchanged (6 and 7). A .5 session with the same disposable HOME then passed its workflow with all eight job journals kept. The checks then covered the command on PATH linking into `/opt/filecat-tui`, `man -w`, root:root 0644 guard endpoints, no group- or other-writable payload file, `--version` naming the build, `--help` naming the manual and a no-TTY exit 2. `eng/TerminalHostComparison/test-installed-terminal.py` passed twice over a real PTY, once with state in the disposable HOME's usual folders and once with `--data`. Each run checked copied bytes, exactly one copy journal ending `Completed`, Trash and its Ctrl+Z Undo, a typed permanent deletion, exit 0 with keyboard and alternate-screen restoration, refusal with exit 65 and no state written next to a FileCat-named process outside the guard, and two sessions started together. Every native library the process mapped from outside the payload (glibc, libgcc_s, libstdc++ and ICU 74) belongs to a declared dependency; no OpenSSL was loaded on this path, so none is declared. apt remove deleted the payload, command and rule and kept the guard inodes, and purge left no package record. The tarball unpacked, provisioned the guard with its script, passed the same PTY workflow, and `--remove` deleted its rule. The first lifecycle run found two startup races that refused one of two sessions started together. The fix waits up to 30 seconds in the terminal (10 in the desktop) for another session's startup or short job to release the account owner, with a message. A census that finds an uncoordinated FileCat now looks again for up to 3 seconds, and opening the guard retries admission for up to 2 seconds, which a scan holds for its whole run. WSL tests passed for these changes: installed terminal paths 8 with one opt-in skip; the guard, account owner and paired census 19/19; desktop admission 4/4. A session still cannot start while another session of the same account runs a job longer than the wait; startup writes need finer ownership to lift that. Still open for Package 3: an arm64 build, the macOS console archive (it needs a macOS launch guard and census first), the Windows console ZIP (it needs the Windows terminal host), signing and notarization, CI jobs, and qualification over SSH from a second client and in tmux.

Package 4 has three terminal workflows so far, all read-only and on the shared engines. **Find files** (Alt+F7, the shared `FindFiles` command) runs `SearchSession` under the active folder with name masks, optional text (case, whole words, regular expressions), subfolders and hidden items. Matches stream into a results page that shows found, folder and file counts, unread items and completion. S skips the folder being read and C stops. Enter opens a result's folder in the active panel with the result focused, and F3 reads a file result through the panel viewer's changed-since-listing check. **Checksums** (H) hashes the marked or focused files from held no-follow handles, with SHA-256 by default and Alt+A adding CRC-32, MD5, SHA-1 and SHA-512. It refuses files that changed since they were listed or while they were read. A typed or pasted value marks the row that matches. V submits the shared read-only `VerifyChecksums` job for a focused manifest, and Operations' issue rows now lead with the item's name. **Compare directories** (Ctrl+F10, or `=`) compares the two complete listings by name, size and time at the coarser file system's precision, plus content from held handles when chosen. It marks differing and one-sided items in both panels, counts undecided pairs as marked, and leaves the marks alone if a panel changed during the run. On WSL Ubuntu 24.04 the terminal suite passed 61 with one opt-in skip eight times in a row. That count includes Find (names, text without hidden items, F3, go-to, invalid regex), Checksums (SHA-256 and every-kind values for known inputs, MATCH and differs, and a manifest with one match, one mismatch and one missing file), and Compare (size and time, then content). Every case checks that no journal was written and the files are unchanged. Two existing tests waited on transient status text and were hardened. Not yet in Package 4: the recursive compare preview and Update/Mirror sync review, working sets, bulk rename, the storage table, and local hex patches. These workflows have not been qualified at the client (real PTY, SSH, tmux).

**Bulk rename** (M, because the shared Ctrl+M arrives as Enter in a terminal) renames the marked or focused items of one folder by the shared rules: name and extension masks with tokens, search and replace, case and counter. The full old-to-new preview is computed off the terminal loop with on-disk collision checks. Enter captures every changed item's identity and submits the shared Rename job with `ExpectedSources`. For such a request `BulkRenameRunner` now always sets each item aside under a FileCat temporary name. The path must still match the review, and the staged object's identity is verified when it is set aside and again before it takes its new name. An object that fails either check goes back under its old name. Operations without native identities refuse every item. Ctrl+Z reviews the Undo. Evidence: Core bulk-rename and rename tests 15/15 on WSL and on Windows at medium integrity. They include a reviewed item replaced after review (same size and time) that keeps its name while the other item renames, and a staged object that fails verification and goes back. The Windows run also covers the no-identity refusal. The desktop's bulk-rename and related dialog tests passed 101 with one Unix-only skip at medium integrity on Windows. The terminal checks were the counter preview, three renames with bytes kept, Undo restoring the names, a collision refused with nothing renamed, and a 1→2, 2→3 chain through temporary names with no leftovers.

**Archives (Package 5a, first part).** The terminal registers the shared ZIP and archive providers, so Enter opens ZIP, TAR (also compressed), 7z, RAR, ISO/UDF images and compressed files as read-only folders. An archive is admitted by its own local path under the usual link refusal. Members spool only into the session's private scratch, which is removed at exit. F3 reads a member; commands that would change files say that archives are read-only. F5 inside an archive reviews an extraction of the marked members into the TARGET folder with Ask or Skip for existing names. The review captures the destination's `DestinationPathReview`, and the shared `StreamTransferExecutor` now refuses a reviewed destination that changed, before any write and at every publication. The executor already staged members, kept names inside the folder and skipped link members. On WSL a .tar.gz test browsed in, read a member and extracted everything with Skip: the existing file kept its bytes, the new member arrived byte for byte, no `.fc-` staging was left, and the journal says Extract, CompletedWithIssues. A ZIP test extracted exact bytes with the archive unchanged and a Completed journal. The terminal suite (65 tests, one opt-in skip) then passed 12 runs in a row after an Undo test flake was fixed. The terminal notice snapshot now covers the archive graph (34 packages): the DiscUtils license comes from its declared commit, LTRData.Extensions (whose declared tree has no license file) uses the SPDX text, and the packages ship the SharpCompress, rardecode and XADMaster texts verified as the desktop does. Not yet in 5a: encrypted archives (typed secret requests), searching inside archives, nested archives over the terminal route, provenance receipts against the existing corpus, and the shared edit-session and trust contracts.

Before Package 5b, the original checkout's uncommitted Linux archive-writer changes were compared, read-only with `--no-optional-locks`, with its HEAD `20515d664` (equal to `origin/main` on 2 December 2026; this branch's merge base is still `6cb9f81cf`). They touch four files (+83/−12). `LinuxArchiveCgroup` gains a preflight, `DelegationProblem()`/`MissingControllerProblem()`, which names each missing cgroup v2 controller (CPU, memory, processes) in the systemd user session. `LinuxArchiveIsolation.RuntimeProblem()` adds the Landlock ABI ≥ 8 requirement to it. `LinuxArchiveJobBackend` availability then reports bundle, delegation and Landlock problems before any worker starts, and a theory in `LinuxArchiveCgroupTests` covers the combinations. The terminal's 5b writer route needs exactly this kind of actionable refusal before any archive or stage mutation, so 5b depends on it. The changes were not copied. When they land on main they arrive through the main sync; otherwise 5b must implement an equivalent preflight on this branch. Main itself has also moved past this branch's base, so the branch needs a sync before any push.

A full Core regression compared the branch start with the current head in the same environment. Running from a published copy did not work: on `/mnt/e` (DrvFs) several suites' own fixtures break, and from a `/tmp` copy the archive-worker, Matroska and crash-harness suites cannot find the checkout (`FileCat.slnx`, `FileCat.WorkerProbe`). The suites were therefore built in Release, together with `FileCat.WorkerProbe` and `FileCat.CoreCrashHarness`, inside real checkouts on WSL ext4 and run one after the other with `-parallel collections`. `6cb9f81`: 12,610 tests, 1 failed, 559 skipped. `e82bfacf5`: 12,736 tests, 2 failed, 562 skipped. The shared failure, `UnixEditSaveCopyPublicationTests.A_group_writable_destination_keeps_the_copy_unpublished`, depends on the WSL account's groups and fails at the branch start too. The new failure was a real defect, caught by `LinuxOpenFlagPolicyTests`. Two Package 1 sites, `LinuxReviewedTextOutput` and `LinuxCopyArtifact`, spelled O_TMPFILE as x64's `0x410000`, which ARM64 would read as O_DIRECT plus O_LARGEFILE. Both now take `0x400000 | LinuxOpenFlags.Current.Directory`. Afterwards the policy test passed with the affected classes (reviewed text output, copy mount and replacement, account owner), 47/47.

The package lifecycle now also drives the installed command's new workflows with what a terminal actually sends: xterm sequences for Alt+F7, Ctrl+F10 and the F keys, ESC-prefixed Alt+letters and bracketed paste. Its driver, `eng/TerminalHostComparison/test-installed-workflows.py`, parses the screen with pyte and checks the files. Its first run found two problems. The test's own expectation was wrong: Compare correctly marks three one-sided items. The other was a real keyboard gap: the shared Unselect-all gesture is Ctrl+Num-, which terminals seldom send, so the terminal now also unmarks everything with plain U. An earlier unit run had found that the hash rows split a SHA-256 over two lines at 80 columns, so rows now lead with the verdict (MATCH or DIFF) and a SHA-256 stays whole. Packages 1.1.0-dev.terminal.8 and .9, built cleanly from `83b8706ac` (SHA-256 of the .9 package `3f52cc62…2477a4`, of its tarball `2a38b71e…67149d`), passed `test-terminal-deb.sh` on the clean Hyper-V checkpoint with 93 checks and none failing. That run includes the Breaks refusal, the upgrade from .8 with the guard inodes and eight job journals kept, both PTY state modes, the tarball, removal and purge, and the workflow driver end to end. The driver covered Find streaming two matches, H hashing with a pasted value marked MATCH and Alt+A adding MD5, Ctrl+F10 Compare marking the one-sided items, U unmarking and Space marking, M renaming the file on disk, and Enter into a .tar.gz, into a folder there and F3 on a member. F5 extracted the member byte for byte, and Backspace returned to the folder with the archive focused.

**Synchronization (Package 4).** Compare gains Include subfolders, which runs the shared `TreeCompare` with removal reviews and opens a sync review on the shared `SyncPlanner`. Every proposed step is listed with its reason; D sets the direction, M Update or Mirror, Space includes a step, and P removes permanently instead of to the Trash. Enter submits the chosen steps as one `SubmitSyncGroup`. Folders that overlap, also through their final paths, are compared but not offered. On Linux a differing file is listed as kept: by the owner's policy only local Windows drives replace files bound to what was compared. Mirror removals had been refused with "cannot bind the Trash operation to the exact compared object". The terminal now passes each removal's compare-time root `SourcePathReview` (from its `FileTreeReview`) as `ExpectedSources`, and the shared `RecycleExecutor` takes the identified route for compared items that carry one. Other compared removals, including all of the desktop's, refuse as before. Compare also waits up to five seconds for a panel that is still refreshing, since switching panels refreshes the one that becomes active. Evidence on WSL: an Update test copied a new file and a new folder with their bytes and kept a newer-in-source differing file and a target-only file. A Mirror test moved the target-only file into the fixture's Trash. An overlap test was compared but refused with no job. The terminal suite passed 67 with one opt-in skip three times, and the affected Core classes (sync, link publication, recycle and identified removal, job engine, content evidence) passed 603 with 4 skips from the ext4 checkout, and the same classes passed 594 with one mount-fixture skip on Windows at medium integrity.

On the Mac (macOS 27.2.1, arm64, APFS), an osx-arm64 self-contained check build of `c3fe56a86`, ad-hoc signed, passed `test-installed-workflows.py` end to end through a wrapper that adds `--human-check` and the per-user `TMPDIR`. The run covered Find, Checksums with a pasted value and Alt+A, Ctrl+F10 Compare, U and Space marks, M bulk rename on disk, and a .tar.gz browsed, read and extracted byte for byte. The editor/shell handoff check passed. The copy, Trash, Undo and permanent-delete PTY check passed too; on the first run its startup-notice step read the screen before the status line was drawn, which a second run did not repeat. This is a check build in a private folder, not an installed macOS artifact. A macOS release still needs a launch guard and census. macOS has no `/proc/locks`, so telling cooperating peers apart there needs a design decision before a console archive can ship.

Real SSH PTY on the VM: `test-installed-workflows.py --ssh USER@HOST` starts the command through `ssh -tt` and sets the size on the client's terminal before exec, so sshd allocates a remote PTY of that size. Fixtures and checks stay on the machine being driven. On the clean Hyper-V checkpoint the 1.1.0-dev.terminal.9 package (`filecat-tui 1.1.0-dev.terminal.9+83b8706ac…`) was installed with apt, and the driver ran there with `--ssh qa@localhost`, so every key and screen crossed OpenSSH's server and its PTY. All 24 checks passed: Find, Checksums with a bracketed paste and Alt+A, Ctrl+F10 Compare, U and Space marks, bulk rename on disk, the .tar.gz browse, member read and byte-exact extraction, and exit 0 with the alternate screen left. Earlier installed runs used a PTY of the harness's own over a non-PTY SSH command; this is the first installed run through an sshd PTY. tmux and a second client remain open.

tmux: `test-installed-workflows.py --tmux` starts the command in a private tmux server (its own `-L` socket, `-f /dev/null`, status line off) and drives it through an attached client. After the Find results it detaches the only client with C-b d and attaches a new one. On the VM with the installed 1.1.0-dev.terminal.9 package and tmux 3.4, all 25 checks passed: the reattached client showed the same session and results, and the later keys reached the app through tmux. Those keys included Alt+F7, Ctrl+F10, ESC-prefixed Alt+A and bracketed paste. The session ended when the app quit, and only the private socket was used. Not covered: the plan's staged-transfer detach at a worker barrier and direct PTY loss.

Windows launch guard backend: `WindowsLaunchGuard` uses named kernel objects in the Global namespace, `FileCat.LaunchGuard.v1.Admission` and one `FileCat.LaunchGuard.v1.Peer.<pid>` marker per host. Taking or refusing admission writes nothing to any disk, and the kernel deletes a marker when its process ends. A scan holds admission and refuses while another process holds a marker; a later cooperating start then waits two seconds and refuses before any write. `WindowsLegacyProcessCensus` applies the owner's paired-deployment rule of 1 December 2026 as on Linux. It reads the kernel process list. This account's processes are judged by their image; for a PE apphost only the writable data section that holds the `FileCat.dll` binding is read, which cut one census on this workstation from 11.4 s to 79–161 ms. Other accounts' and system processes are judged by name and, where readable, command line. A FileCat process cooperates when it or a parent within four generations, each started no later than its child, holds a marker. At medium integrity 149 of 487 processes here could not be opened, all of them system services. The installed account owner lives under `%LOCALAPPDATA%\FileCat\Coordination\mutation-v1`, and its folder chain is checked for junctions before anything is created. That test first found the folder created through a junction before the check; the order is now fixed. Windows medium-integrity runs: the Core guard and owner classes passed 14 with 9 Linux skips, covering cross-process marker death, scan refusal of a later start before its marker file and owner recovery after a holder was killed. The census suite passed 7/7, including renamed live processes (a copied `cmd.exe` named `filecat-tui.exe` running a copied `PING.EXE` named `FileCat.exe`) classified as matches and then as cooperating peers. After the shared `LaunchAdmission` rename, WSL ext4 passed the Core guard classes (16 with 7 Windows skips), the terminal suite (66 with one opt-in skip) and the desktop admission class 4/4. Open: neither the Windows desktop nor a Windows terminal entry takes this guard yet; the desktop's live-device scan does not call `TryEnterScan`; and a hostile local account can squat the Global names (FileCat refuses) or a marker (the census then counts that process as cooperating).

First independent Unix UX review (`c9caa3709`, WSL Ubuntu 24.04, a real PTY read with pyte at 80×24, 60×18, 120×40, 50×15 and live resizes; default, NO_COLOR and truecolor palettes; TERM xterm/tmux/linux/vt100/dumb and LANG=C): 2 critical, 3 high, 7 medium and 6 low findings plus nits. Both critical findings had toolkit-level causes. Terminal.Gui's `KeyCode` is a flags enum, so the host's key names read `-` (45) as Enter|Space, `;` as Esc|Space, `(` as Backspace, `)` as Tab and `,` as Clear. Typing `a-b` into F7 created `a`. Names now come only from exact special-key values or the typed character (`TerminalKeyTranslation`). Terminal.Gui 2.6.0's `AnsiKeyboardParserPattern.GetKey` throws NullReferenceException for an unmapped `CSI n ~` (urxvt's Home and End at 7~/8~, the rxvt/PuTTY/Linux-console Shift+F3 to Shift+F10 at 25~–34~, any other code), which ended the session. `LegacyKeyPattern` is inserted ahead of the toolkit's patterns in the running parser and decodes those keys, rxvt's `$ ^ @` modifier suffixes and the xterm `;m` form; an unknown code becomes an ignored empty key. A test keeps the unpatched toolkit's failure visible so a toolkit update is noticed. The host also opens a fresh screen for the same session after an internal error, at most three times a minute, instead of exiting. The other fixes:
- Every prompt is a cursor-editable field with readline keys and a real terminal cursor. Rename proposes the current name with its stem selected, duplicate proposes Keep both's `name (2).ext`, and Enter starts a ready transfer review.
- Unreadable folders say why, below the parent row and in the status line. The viewer appends strerror's reason, and Find's L lists unsearched paths with reasons.
- Panels show size and time columns when the panel is wide enough, plus `ls -F` markers read off the loop in batches (`/ @ | = *`). The focused line shows size, local time, mode, owner and group, and a link's target; Enter follows a link to its real folder.
- A filter shows `filter MASK shown/total` in the header. Its prompt starts from the active mask, plain text matches anywhere in a name, Esc on an emptied prompt clears it, and hidden marks are counted.
- Single-panel layouts name the TARGET first. Prose wraps at spaces and after `/`, and a footer that is too narrow keeps its Esc hint.
- The viewer starts a hit at its line and shows it in reverse video, numbers lines while the top line is known, keeps its place across Tab, and labels every key.
- A completed Linux guarded replacement records its kept previous version as information. The job completes; a failed cleanup stays a partial change. The decision page says what Replace keeps, and G in an issue list opens the item's folder.
- U clears both panels and reports the count. Operations focuses the job that waits and shows feedback; Quit lists waiting jobs and Esc returns to the page it came from.
- Too-small screens drop every key but Esc and F10. Ctrl+R repaints the whole screen. An idle screen sends nothing. A shell or editor handoff gets normal cursor-key mode.
- Startup refusals name the option and path. TERM gets its own message. Job states and kinds are words, and decision times are local.
- Control characters are refused in new names. LANG=C gets ASCII symbols and escaped non-ASCII names. The truecolor focus row uses the theme accent, tab labels use the room they have, N/P says when the focused name is the only match, and sort status uses the header's words.

Core gains the stat file type and group (`UnixStat.FileType`, `UnixStat.Group`) and `BoundReplacement.KeptByDesign`. Evidence: Windows ran the key translation suite (23), the text-field suite (5) and the terminal suite (44 with 52 Linux-only skips), plus the Windows Core replacement classes (731 with one environment skip) and the platform replacement and census classes (16/16) at medium integrity. WSL ext4 ran the full terminal suite (96 passed, 1 opt-in skip, including a new Replace test that checks the kept `.filecat-replaced-*.bak` bytes, the Completed journal and G) and the full Core suite: 12,743 tests with one failure, `UnixEditSaveCopyPublicationTests.A_group_writable_destination_keeps_the_copy_unpublished`, which also fails at the branch-start baseline in this environment. Not yet re-reviewed independently, and not yet run as an installed package.

Windows console host (private development, not an installed row). `src/FileCat.Terminal.WindowsHost` publishes one `filecat-tui.exe` apphost whose embedded binding is `FileCat.dll`, as the Linux paired host's is. A self-contained win-x64 publish has 241 files (105.6 MB). WebView2, which the platform project uses only for the desktop HTML viewer, contributes no assets, and its DLL is left out of publish, with a build error if it returns. The entry checks that the console supports virtual-terminal output, refuses an elevated token, and takes the Global launch guard with the paired census before anything else. Start folders must be on a local fixed or removable drive, with no reparse point on the path. The check build (`-p:FileCatHumanCheck=true`, `--human-check --data DIR`) uses session-local guard names and an account owner inside `DIR`. The session reaches the shared contracts through the Windows adapters:
- listing comes from `WindowsFileSystemProvider` and copies from `WindowsFileOperations`;
- the viewer, checksums and compare read through `WindowsHeldContentSource` (no reparse follow, identity from `FileIdInfo`);
- F7 calls the new `IFileSystemOperations.CreateReviewedLeaf`, which creates relative to a held, link-free parent that must still be the reviewed folder, with `FILE_CREATE`, so it never replaces;
- the delete review reads each item's kind from its own reparse tag. A symbolic link, junction or mount point is a link, never entered; a cloud placeholder is the file or folder it stands for. Permanent deletion counts a folder without entering links.

The identity-bound removals behind that review are new on Windows:
- `DeleteIdentifiedFile` opens the name in its held folder and deletes by handle only while it is the reviewed object;
- `DeleteIdentifiedTree` walks from the volume root without following a link (`SecureFileOps`), checks the root's identity on its own handle, and removes links inside as links;
- `RecycleIdentified` checks the item by handle and lets the Shell recycle it by name. The Recycle Bin item must then have the reviewed identity; anything else that took the name is restored to its place and reported.

`ReviewedRemovalRoute` refuses network locations and a link above the item before the review completes. A Shell recycle that turned into a permanent deletion is now reported as a completed removal with a warning, not as a failure with no reason. On Windows the terminal names the Recycle Bin where Linux and macOS say Trash. A reviewed move (F6) and the shell/editor handoff still refuse on Windows.

Evidence at medium integrity on this workstation:
- `WindowsIdentifiedRemovalTests` 14/14 together with `WindowsFileOperationsTests` (32 in all). They cover a substitute file or folder kept, a folder at a file's name, a junction removed as a link with its target kept, a junction inside a deleted folder never entered, a folder reached through a junction refused, declined read-only files kept, network paths unbound, a substitute refused before the bin is used, a recycle and restore by identity, and a substitute that took the name during the Shell move put back.
- The Recycle Bin cases use only the test's own items and purge them. A check afterwards found no test record in this user's bin.
- `eng/TerminalHostComparison/conpty.py` drives the check build through a real pseudo console, and `test-windows-terminal.py --human-check --recycle-bin` passed 21/21. It checked copied bytes and a Completed journal, viewer search, legacy CSI keys, F7 with `a-b;c(1),d` edited mid-line, Shift+F8 refused without the typed word and then deleting, and F8 moving a file to the Recycle Bin. The bytes were read back from `$R…` and the job ended Completed; the item was then purged.
- Windows Core (`JobEngineTests`, `UndoLifecycleTests`, `UndoSafetyTests`, `UnixIdentifiedRemovalTests`: 68 with 10 platform skips) and Application (14 with 5 Linux-only skips) passed.
- WSL ext4 passed the full terminal suite (97, 1 opt-in skip), the Application suite (14) and the same Core classes (59, 3 skips).

Open: the installed Windows UI row (FileCat-FQ-W11 access is unverified), a Windows package, and the desktop's adoption of the Windows guard.

Package rerun on the clean VM checkpoint: 1.1.0-dev.terminal.11, built from `0c218770f` with `wsl-package.sh`.
- Setup: the Hyper-V guest was reverted to `clean-before-terminal-packages`. Its address moved to 172.23.106.235, and SSH checked the recorded host key through `HostKeyAlias`.
- Lifecycle: `test-terminal-deb.sh` with .10 as the older package passed 97/97 with no failure. It covers Breaks next to desktop 1.0.0, the clean install, the upgrade from .10 with the same account state, the guard rule, the no-TTY refusal, the PTY workflow, the mapped native libraries against Depends, removal and purge, and the tarball.
- Workflows: with .11 installed again, `test-installed-workflows.py` passed 28/28 three times: locally, through `ssh -tt qa@localhost` (a fresh loopback key made in the guest), and in a private tmux server with a detach and reattach.
- Installed-terminal driver: `test-installed-terminal.py` passed 21/21.
- Logs are in `.tmp/packaging/evidence` (`lifecycle-1.1.0-dev.terminal.11.txt`, `run11-*.txt`).

**Disk usage (Package 4).** D runs the shared `AnalysisCoordinator` on the active local folder, through `UnixAnalysisBackend`, or `WindowsAnalysisBackend` from the Windows host through a new `ITerminalSessionPaths.AnalysisBackend` seam. It shows the shared `AnalysisTree` as a table of the scope's children: value, share and a 10-cell `[###-------]` bar from 64 columns.
- Measures: M switches between on disk, file size, unique file size (hard links once) and file counts.
- Navigation: Enter opens a folder; Backspace goes up with the folder just left focused. A chosen row keeps its focus by item key when the measure or a growing scan reorders the table; until a row is chosen, the largest leads.
- The scope line counts unreadable folders and the mounts and links not entered.
- Stop and close: C stops the scan and keeps what it read; Esc closes, and disposing the session releases the source once a running native request returns.
- G rebuilds the item's path from exact names only (lossless text, no separators) and focuses it in the active panel, where F8 or Shift+F8 review its removal. Nothing in Disk usage writes.
- Fix found on the way: a panel already showing the target folder now focuses the named item (Go to from an issue, a search result or a disk usage row) before it rereads.

Evidence:
- `TerminalDiskUsageTests` on WSL ext4 (3/3) checks file-size order and shares (55.5 %, 44.4 %), drill-down shares (75 %/25 %), file counts, focus kept across a measure change, `1 unreadable` for a mode-000 folder, Go to focusing `photos/`, help text and zero journals. The full terminal suite passed 100 with one opt-in skip.
- On Windows the ConPTY driver passed 19/19 at medium integrity with a disk usage step: D, Done, M and a.bin at 16.0 KiB by file size.

Second independent Unix UX review (`eaa801499`, a human-check build, WSL Ubuntu 24.04, a real PTY read with pyte at 80×24, 60×18, 120×30/40 and other sizes; default, NO_COLOR and truecolor palettes; TERM and LANG variants; tmux). It confirmed every earlier critical and high finding fixed and found 4 high, 6 medium and 14 low new ones, plus nits. Not covered there: ssh (no sshd in that distro), GNU screen (simulated byte-exact), cross-mount moves.

High findings and fixes:
- X10 mouse reports leaked into keys. A terminal that honours mouse tracking but neither SGR (1006) nor URXVT (1015), such as GNU screen 4.9, reports the mouse as `ESC [ M` and three bytes. The pinned toolkit swallowed the prefix and typed the bytes, so pointer motion over a conflict page chose Keep both. `LegacyKeyPattern` now marks the prefix, and `X10MouseReportFilter` drops the three bytes that follow it within 100 ms. The toolkit feeds input one character at a time, so the bytes arrive right after the prefix. The host also switches any-motion tracking (1003) to button-event tracking (1002), and leaves the mouse off inside GNU screen (STY set, not in tmux).
- Text Find hung on a FIFO and left FileCat as the pipe's reader; S and C could not stop it. Content search and duplicate hashing now open a candidate only after `stat` shows a regular file, with O_NONBLOCK, and read it only if the opened descriptor is still that regular file (`SearchContentFile`). Pipes, sockets and devices are never opened.
- Links could not be trashed, deleted or renamed, and one link refused a whole selection. The drafts checked each item's full path for links. They now check its folder, and the identity-bound routes act on the link itself. F2 renames a link within its folder by identity. A reviewed Linux copy now admits a selection with links: the review says they stay at their source, and the job copies the rest and reports each link (it cannot yet create a link it can prove it made). Moving a link elsewhere still refuses.
- One name that is not valid UTF-8 made its whole folder unlistable. The local listing now leaves such names (and U+FFFD names, which they can alias) out before any of their metadata is read, and reports how many. The panel shows `! N name(s) not listed: …` below the entries.

Medium findings and fixes:
- The focused item's line was hidden behind messages. Moving the focus now clears a message, and the pending-decision note stays on the marks line only.
- The help atlas lost word fragments: `WordWrap` kept the break space, so a full line was one cell too wide.
- Find, Checksums and Bulk rename fields were append-only. They now edit like every other prompt (`TerminalTextField`, a real cursor).
- Viewer:
  - Up/Down and the wheel scroll one line (three for the wheel).
  - PgUp is a page of lines, the mirror of PgDn, and PgDn never shows an empty page past the end.
  - End shows the last lines with an end-of-file marker.
  - Tab and F8 keep the place at the start of its line.
  - The text gutter shows line numbers only: after a jump it shows an ellipsis until `LineIndex.LineAt` (new, bounded, cancellable, reusing checkpoints) counts the number off the loop.
  - The status row shows `line N · 0xOFFSET`.
- A completed Linux guarded replacement now moves the kept previous version to the Trash through the identity-bound route (`BoundReplacement.RetainedIdentity`). Only where no Trash can take it does it stay beside the target as `.filecat-replaced-….bak`, with its full name. This changes the desktop's Linux replacement too.
- The filter status repeated the previous filter's counts. It now points at the header's live count.

Low findings and fixes:
- Footer and layout:
  - a fitted footer covers its whole row, which fixes the garbled 60-column Location footer;
  - Find's notes, the undo remainder and the panel's listing error wrap or fit;
  - the bulk-rename token line fits 80 columns;
  - the suspend refusal is shorter.
- Metadata:
  - an entry whose metadata cannot be read (a folder listed but not searchable) shows unknown size and time instead of 0 and 1601;
  - a loop of links is named as a loop.
- Signals and creation:
  - SIGHUP and SIGTERM exit 129 and 143;
  - the Interrupted page lists the jobs that ended in the last day when nothing is interrupted;
  - T creates files 0666 less the umask, as F7 creates folders.
- Operations, review and keys:
  - Operations opened from the panels drops the panel message;
  - a multi-root review says how many targets already exist;
  - Enter on a file says what opens it;
  - Find's counters say folders read and files searched;
  - Ctrl+Q quits only when pressed twice within 3 s (F10 at once).
- Mouse: a right click marks and a double click opens.
- Terminal and prompts:
  - a light COLORFGBG background keeps the terminal's own palette;
  - the Location prompt expands `~` and ignores a pasted line ending;
  - the human-check entry gives TERM its own message and names argument problems;
  - `--help` works anywhere in the arguments;
  - `--data` on a file says so.

Evidence for these fixes:
- WSL ext4: the full terminal suite passed 110 with one opt-in skip. New tests cover X10 reports through the toolkit's own parser, links trashed, deleted and renamed and kept by a copy, undecodable names, the viewer's line navigation, the replacement's previous version in the Trash and Disk usage. The Application suite passed 14.
- WSL ext4, the full Core suite: 12,745 tests with one failure, `UnixEditSaveCopyPublicationTests.A_group_writable_destination_keeps_the_copy_unpublished`, which also fails at the branch-start baseline here, and 569 skips. It includes `SearchSpecialFileTests` (a FIFO, a socket and a link to the FIFO: the search finishes and no reader is left) and the updated `UnixAmbiguousFilenameTests`.
- Windows at medium integrity: `WindowsIdentifiedRemovalTests`, `WindowsFileOperationsTests` and `BoundReplacementJobTests` (41), Core classes on the changed paths (93, one skip) and desktop App classes on recovery review and transfer destinations (44). The ConPTY driver passed 24/24 with the Recycle Bin step and Disk usage.

**Windows console ZIP (Package 3).** `eng/package-terminal-windows.ps1 <version> win-x64` publishes the Windows host self-contained and ReadyToRun, without startup hooks and with an embedded PDB.
- Notices: the generator's new `--host windows` mode keeps a separate reviewed snapshot, `licenses/terminal-windows-dependencies`, for the Windows host's lock (37 packages, 43 retained texts). It adds System.CodeDom, System.Management and WebView2 to the Linux set, and its notices file is `eng/TerminalNotices/THIRD-PARTY-NOTICES-windows.md`. Writing it reuses the Linux snapshot's upstream texts, so nothing was fetched; `--check` verifies it offline in the script.
- Payload texts are copied and verified as on Linux: `LICENSE`, the notices, `licenses/dependencies`, and the XADMaster, rardecode and SharpCompress texts with their pinned hashes. A README and an SPDX SBOM (`ArtifactSbom` kind `terminal-zip`) are added, and the zip has one top folder, with SHA256SUMS beside it.
- WebView2 is left out entirely. Its DLL and its native `WebView2Loader.dll` are removed from publish. The platform assembly's reference to it is removed from the resolved references, so `FileCat.deps.json` no longer names it. A build error stops a payload that would carry any WebView2 file. Only its license text remains, as the resolved graph's notices list it.

Evidence on this workstation, from uncommitted inputs (the SBOM names `21bf2a630+dirty.3406e3e8…`):
- 1.1.0-dev.terminal.12 built a 63.8 MB ZIP, a 262 KB SBOM and checksums that verify.
- Unpacked, it has 296 files and no WebView2 file. `filecat-tui.exe --version` names the version and commit, and `--help` describes the Windows console.
- A manual CI job, `package-terminal-windows`, builds, unpacks and checks the same on a hosted runner. Hosted runners are elevated, which filecat-tui refuses, so the interactive row still needs an ordinary Windows session: FileCat-FQ-W11 access remains unverified.
- The archive is not signed.

Clean rerun of the Windows ZIP from `57016a6cf` (no uncommitted input):
- The SBOM's namespace names the commit; it lists 47 packages and 296 files.
- SHA-256 of `filecat-tui-1.1.0-dev.terminal.12-win-x64.zip`: `1ad4d443c76b735281ae7ec3eacd50832f6fdc21bbc6d361136689f73a1e8754`.

macOS check (macOS 27.2.1, arm64, APFS). An osx-arm64 human-check build of `57016a6cf` ran from a private folder on the Mac, ad hoc signed, through the drivers:
- First run: `verify_pty.py` and `verify_handoff.py` passed, and `test-installed-workflows.py` passed 27 of 28. F7 failed: the reviewed create was Linux-only and refused on macOS ("The reviewed item name or parent is unavailable for native creation"). It had not been driven on the Mac before. Also, `--version` after `--human-check` was refused as an unknown option.
- Fix: the reviewed create now runs on macOS too. It pins the parent with the no-follow walk (`UnixArchiveNative.PinDirectory`), requires local APFS (as the identity-bound removals do), and uses Darwin's open flags. `--version` and `--help` work anywhere in the arguments.
- Rebuilt, all three drivers passed, including F7 creating `a-b;c(1),d` with its exact name.
- On WSL ext4 the terminal suite passed 110 (one opt-in skip) and the Application suite 14 after the change.

Windows desktop launch and scan admission (Package 1):
- Before any FileCat-controlled write, the Windows desktop now takes the same admission as the Windows terminal: the machine marker, then the paired-deployment census, then the account owner. The administrator window takes it too. A refusal goes to standard error and, unless error output is redirected, to a message box.
- A drive or disk scan enters the exclusive machine scan before its question is shown. While the question is open, and for the rest of that FileCat's life once a device has been scanned, no other cooperating FileCat may run or start. The scan repeats the paired census under that hold. This matches how the Shell and GnuPG writes are already held off. A declined or refused question releases the scan.
- Both guards can now end a scan. Linux turns its active lease back to shared while it still holds admission, then releases admission.
- The scan owner's own file changes are admitted during its scan: every other host is excluded, and its write folders and recovery destinations were checked against the scanned disk. Changes admitted before a scan still refuse it.
- The Windows account owner is now a named kernel object (`Global\FileCat.AccountOwner.v1.<SID>`), not a lock file under `%LOCALAPPDATA%\FileCat\Coordination`. Once the desktop took it, the file would have been created on the profile's disk at every start. A desktop started with `--data` on another disk could then no longer scan the profile's disk without writing to it. The kernel releases the object when its holder ends. Another account that takes the name first can only make FileCat wait and refuse.
- The Windows paired census now judges a process by its name when its command line or image cannot be read, as Linux already does. This follows the owner's rule that startup refuses only on an actual find. Before, another account's `dotnet.exe` (an IIS application pool, for example) would have stopped every Windows desktop start. Only an unreadable process list stays unknown.

Evidence:
- Windows, medium integrity: Core guard and owner classes 16 passed (3 Linux skips); desktop admission, recovery safety and account-owner classes 52 (10 skips); terminal suite 49 (61 Linux skips); census 7/7.
- WSL ext4: Core 21 (9 Windows skips); desktop 47 (15 skips); terminal 109 (one opt-in skip).
- These are fixture results. No installed Windows desktop was launched here, because that would write this account's real state. The installed Windows UI row stays blocked on FileCat-FQ-W11 access.
- The Linux desktop still refuses live-device scans.

Open:
- An older FileCat started during a Windows scan does not take the guard (the mixed-version release gate).
- File changes the scan owner starts from its own panels during a scan are not yet checked against the scanned disk. Only its write folders and recovery destinations are.

Scan owner's own writes (Package 1). While a FileCat holds a live-device scan (asked about or scanned), its job manager checks every file change before admitting it. The change hands in what it writes, with moves and deletions naming their sources too. Each place must be a local path, or the local file an archive lives in, that is known to lie on another disk than every held device, or else a remote location. A place on the scanned disk, a place whose disk cannot be told, an unbounded scope ("all locations", as storage changes use) and a direct change that names no writes are all refused before any job, journal or write exists. The refusal says so and suggests another disk or closing FileCat. This also applies without a machine guard (macOS), where only this FileCat's own writes are kept off the disk. Evidence: a Core class covers refusal leaving no job, journal or folder, an admitted change completing, direct changes, and move and delete scopes. A desktop test confirms a scan, then sees a folder on the scanned disk refused, an unknown disk refused, a direct change refused, a remote write admitted, and a folder on another disk created. Windows at medium integrity: Core 10 (3 skips) and desktop recovery, owner, write-trace and administrator classes 56 (13 skips). WSL ext4: Core 24 (9 Windows skips) and desktop 49 (15 skips). Still open: direct changes that could name their writes are refused during a scan rather than checked; most are rare during a recovery session.

macOS launch guard (Package 1, first part). `MacLaunchGuard` uses two pre-provisioned, root-owned files under `/Library/Application Support/FileCat/launch-v1`, which FileCat only ever opens for reading, so taking or refusing admission writes nothing to any disk.
- Admission: a brief exclusive `flock` on the admission file serializes startups, and a scan holds it for its whole run.
- Markers: each host keeps an `fcntl` read lock on the byte of the peers file at its process ID. The kernel drops it when the process ends. Any account that can read the file can ask which process holds a byte (`F_GETLK`), so the census can tell a cooperating peer of another account apart, which Linux does through `/proc/locks`.
- Scans: a scan takes admission, then refuses while any other process holds any lock in the peers file. Both kinds of lock are taken on read-only descriptors.
- Account owner: the macOS account mutation owner is a read lock on this account's byte of the same file (2^40 plus the user ID), taken under admission so that two processes never both take it. Like the Windows kernel-object owner, it writes nothing to any disk.
- Census: `MacLegacyProcessCensus` applies the owner's paired rule through libproc. This account's processes are judged by their program image, and a managed host by its arguments (`KERN_PROCARGS2`). Other accounts' processes are judged by their program's name. A process is cooperating when it, or a parent within four generations started no later, holds a marker.
- Endpoints are verified like Linux's: owner, not writable by others, regular, one link, still named by the held directory. A missing guard says to run the installer script.

Running the Core suite on the Mac also found a macOS bug in the file-based owner lock: it took the Linux EWOULDBLOCK value (11) for macOS's 35. A busy lock threw an error instead of reporting another session; this is fixed.

Evidence:
- On the Mac (macOS 27.2.1, arm64), the guard, owner and write-admission classes passed 18 with 2 Linux skips. They used fixture endpoints and harness child processes: a marker held by another process and gone when it was killed, a duplicate marker refused before its write, a scan refusing a later start before its write, work admitted during a scan, the owner waiting for another process's holder, unsafe, missing or linked endpoints refused, admission ordering, and the census rule. A real census of the Mac's processes came back clear in 231–398 ms.
- Windows: 17 with 9 skips. WSL: 25 with 15 skips.

Still open for macOS: the installer script and console archive, the terminal's macOS entry on this guard, the desktop's adoption (a drag-installed `.app` cannot provision root-owned endpoints; that needs a package installer or a privileged helper), and an installed qualification.

Rendering note: after the main merge, `AnalysisRenderingTests.FastNtfsDiscoveryOrdinaryMeasurementsRequireNativeIdentityAndExactSpelling` failed here because its fixture sits under the test's output folder. This whole worktree inherits NTFS compression from `E:\FileCat\.tmp`, and compressed files' named streams are not measured. A copy of the same binaries run from an uncompressed folder passed (named-stream allocation 20480). An `OpenWithTests` chooser case failed once and passed on two reruns.

Third independent Unix UX review (`57016a6cf`, WSL Ubuntu 24.04, real PTY with pyte, 60x18 to 250x30, every palette and TERM). It found 0 critical, 4 high (one a re-check), 5 medium and 18 low findings, plus nits. Every low-or-higher finding is now fixed:
- **H1, X10 mouse reports (not fixed before).** The toolkit parses a whole read before its plain characters reach the key handler. A press and its release written together therefore marked two reports before any of their six bytes was handled, and the filter's count of three was reset by the second prefix. Each prefix now adds three bytes to drop; the count is capped and expires with its window. A parser test feeds one read of press+release, a decision's letters and a 50-report drag, and nothing is typed.
- **N1, compare with subfolders.** It finished without a repaint. The result now draws when it is ready, and the progress line counts folders read a few times a second.
- **N2, sync on Linux.** Sync does not replace changed files off a local Windows drive: that is the owner's accepted safe refusal of AC-31. The review now says so above the list, in full ("N changed files are NOT updated…"), and the mode reads "UPDATE/MIRROR (no replacements)". Extending the guarded F5 replacement to sync remains future work.
- **N3, busy folders.** An unrelated write in the folder (a log) refreshed the listing, which expired open reviews: F8 and Shift+F8 did nothing, and F2 and F5 stayed blocked. Automatic refreshes (folder watch, finished jobs) now wait while a review page holds the panels and run when it closes. A review asked for during a refresh opens once the listing settles. A review that did expire says so and names the key to start it again. Test: F8 then F5 work while a writer appends every 100 ms.
- **N5, mouse modes.** `?1002l ?1000l` are now sent before every restore: exit, signal, Ctrl+O handoff and suspend.
- **N6, Disk usage headline.** An item counted as a boundary (mount, link, FIFO) is no longer also counted as unreadable. The headline counts each problem once, and I lists every problem with its path and reason.
- **N7, pastes.** A trailing line ending is dropped, so hash, sha256sum and BSD tag lines all match. Several lines, or too many characters, are refused with the reason in every field and prompt.
- **N8, second session.** The census line names cooperating sessions ("file changes take turns"). The owner refusal is shorter so it fits.
- **H4 rest, non-UTF-8 names.** A folder copy goes on past such names and reports each one. The permanent-delete review counts them as "cannot be deleted here". Compare marks them "not compared" instead of failing the folder.
- **M5 catch, replaced versions.** A replaced file's previous version goes to the Trash under its own name and original path (`.trashinfo`), not as `.filecat-replaced-*.bak`.
- **Partly fixed before.** The Interrupted page now names each job by its title. The next session says when jobs were left interrupted or stopped by a signal, and C on the Interrupted page says when nothing is left. Operations shows a fitting status after the Quit choice. Find no longer reads link targets, and counts only files whose contents it read. A light background (COLORFGBG, or the terminal's own OSC 11 answer) gets a light 16-colour palette without white, yellow or cyan text.
- **Clipped lines.** Find, Compare, undo and Operations notes, the focus-line listing error, and the delete review now fit or wrap at 80 columns. The undo summary names only the outcomes that happened.
- **Lows.** Ins, Space and Shift+arrows mark and move on. + and - mark or unmark by mask, and * inverts. Disk usage stays open after G (D returns, R reads again); grouping rows explain themselves; equal sizes sort by name; names are escaped once; the measure says folders' own blocks are not counted. Enter on a FIFO, socket or device says what it is. F3 on a link result explains why it does nothing. F2 on a link no longer opens with a link error. Unreadable sources are warned about in the copy review, and the decision says why. On Linux the viewer calls its fallback "single-byte Western text", and its search footer names N and P. A starting folder named through a link opens its real folder and says so. The Expected checksum value starts empty for new files. Moving, renaming or deleting a folder that holds the session's own journals and scratch is refused. Permanent deletion needs exactly "delete".

Evidence:
- WSL ext4: the terminal suite passed 116 (one opt-in skip), Application 14, and the touched Core classes 22 (one skip). New tests cover X10 in one read, a busy folder, marking, pastes, a non-UTF-8 folder copy, a FIFO, Find links, a linked start folder and the Trash name.
- Windows, medium integrity: terminal 50 (67 Linux skips), Core 42 (3 skips), Windows platform 19, App 11 (1 skip).

macOS terminal on the macOS launch guard (Package 1 second part, Package 3). The installed macOS entry now opens `LaunchAdmission.OpenInstalledMac`: the root-owned endpoints, the paired census, then the kernel-lock account owner. `MacTerminalPaths` holds that admission for the session, and its first claim covers startup writes. Root is refused. `eng/macos/filecat-tui-install-launch-guard.sh` provisions the endpoints: root:wheel folders 0755, two empty root:wheel files 0644. It refuses links and non-root callers, and `--remove` takes them away. The human-check build keeps a private stand-in guard in the account's own temporary folder (0700, files 0600). Its first screen names other FileCat processes as on Linux and Windows.

A lost terminal on macOS (found while driving this on the Mac). A check script crashed mid-run and closed its PTY masters. Two orphaned sessions then ran at about 99% CPU under launchd, and neither SIGHUP nor SIGTERM ended them: both handlers post a stop to the toolkit loop, which a dead terminal leaves stranded. On Linux a 100 ms endpoint monitor ends such a session (exit 129, after up to 2 s if a job is still cancelling). It was Linux-only, because it polled with no events requested, and macOS reports nothing that way. A probe on both systems:
- Linux: a slave whose master has closed reports POLLERR|POLLHUP even with nothing requested.
- macOS 27.2: it reports nothing with nothing requested. Requesting POLLIN on standard input gives POLLIN|POLLHUP, and POLLOUT on standard output gives POLLHUP. The process did receive SIGHUP.

`UnixTerminalEndpoint` now polls input for POLLIN and output for POLLOUT on Linux and macOS. Polling reads nothing, so typed input stays for the driver. A unit test opens a real PTY pair and checks that the slave is not lost while live, nor with typed input waiting, and is lost once the master closes.

Evidence:
- Mac (macOS 27.2.1, arm64, APFS), osx-arm64 builds of the uncommitted tree. `verify_pty.py`, `verify_handoff.py` and `test-installed-workflows.py` passed through the human-check wrapper. `verify_pty.py` now waits for the startup notice instead of reading the first frame; a freshly signed first launch drew the panels before the status line.
- Mac, `verify_mac_guard.py`, all passed:
  - The installer is valid sh and refuses a non-root caller (exit 1).
  - The installed build's `--version` works, and `--help` names the guard installer.
  - With no guard on the Mac, a start under a PTY exits 65, says to run `install-launch-guard.sh` with sudo, and leaves its HOME empty. Without a TTY it exits 2.
  - The human-check guard is 0700 with empty 0600 endpoints. A second session counts the first as a cooperating peer.
  - A real `filecat-tui` session on a different private guard is named "outside the launch guard" by PID. A renamed copy of `/bin/sleep` cannot stand in: macOS launch constraints kill Apple binaries run from another path.
  - Every session quits with 0 and leaves the alternate screen.
- Mac, `verify_hangup.py` (close the PTY master; with the panels idle, and with a copy review open). The unfixed build was still running after 15 s, twice. The fixed build exits 129 in 0.1 s. WSL's Linux build exits 129 in 0.2 s, both before and after the change.
- Tests: WSL ext4 terminal suite 118 (1 opt-in skip). Mac terminal assembly 118 (67 Linux-fixture skips; the PTY endpoint test ran and passed). Windows at medium integrity: terminal 118 (68 skips). The busy-folder test's writer now runs on its own thread (no analyzer warnings).

Still open for macOS:
- Installed qualification on root-owned endpoints. sudo on the Mac needs the owner's password, which this work does not type: the owner can run `sudo ./install-launch-guard.sh` from a build folder, or a later package installer can provision the endpoints.
- The console archive script, signing and notarization, and the desktop's adoption.

macOS console archive (Package 3). `eng/package-terminal-macos.sh` builds `filecat-tui-<version>-osx-arm64.tar.gz` on macOS. The archive holds the self-contained ReadyToRun terminal, its notices and licenses, `install-launch-guard.sh`, a macOS manual page (`eng/macos/filecat-tui.1`) and a README, plus an SPDX SBOM and SHA256SUMS. Every Mach-O file must verify as published (the SDK signs the apphost ad hoc; the runtime's libraries come signed), and nothing is re-signed. The tar is written in byte order, as root:wheel, with no AppleDouble files, extended attributes, ACLs or flags.

On macOS, .NET 10 maps both application-data folders to the account's real `~/Library/Application Support`; `HOME` does not move them, though the Trash follows `HOME`. The workflow driver had relied on a disposable HOME. Its macOS runs (this and earlier stages) had left 14 job journals in the Mac account's FileCat journal folder, all naming the drivers' `/tmp` fixtures; they were removed, and the driver now gives macOS sessions a private `--data` root. The manual pages name the 129 and 143 exits.

Evidence, from commit `5c0f83f90`:
- Built on the Mac (macOS 27.2.1, arm64, SDK 10.0.101) from a depth-1 clone of the committed branch, so the SBOM names a clean commit. Version 1.1.0-dev.terminal.6.
- The notice snapshot matched the lock (34 packages, 38 retained texts), with 40 verified dependency notices. The SBOM covers 288 exact files; the launcher was traced to the reviewed `Microsoft.NETCore.App.Host.osx-arm64` 10.0.14 template.
- Tarball SHA-256 `4e9e0cf0…8dc90fb` (54,165,432 bytes); SBOM `d6369082…675f664`.
- `verify_archive.sh` passed:
  - checksums, root:wheel entries, no group- or other-writable entry, one top folder, no AppleDouble or `.DS_Store`, byte order;
  - executable `filecat-tui` and installer, all 16 Mach-O files verifying after unpacking;
  - `--version` naming the build, `--help` and the README naming the guard installer, the manual page rendering with mandoc;
  - `verify_mac_guard.py` against the unpacked command.
- The workflow driver passed 28/28 on the Mac with its private data root, leaving the account's journal folder empty.

Open for macOS:
- Installed qualification on root-owned endpoints (needs the owner's sudo).
- Developer ID signing and notarization: the Mac has no code-signing identity.
- An x64 build, CI jobs and the desktop's adoption.

macOS installed desktop and terminal qualification (2 December 2026; supersedes the installed-guard and desktop-adoption
items immediately above). Desktop startup now uses the same `LaunchAdmission.OpenInstalledMac` path as the terminal, and
the desktop ZIP carries the shared root-owned guard installer plus first-launch instructions inside its signed bundle.
The opt-in desktop test checks the actual installed guard without opening a GUI or creating a profile.

Evidence on the Mac (macOS 27.2.1, arm64, APFS):
- Source was exported from implementation branch commit `eb252542e` into a temporary Mac checkout. Its archive SHA-256
  matched on Windows and Mac: `2c30a911f72b54ed49db5100499f5999f9e40f2938e5e22a5ce7a07d6d354eae`. The
  temporary checkout's local commit was `02cd4884a7ce8cd508a9dd9f99acd370cf38a714`; its artifact SBOMs identify that
  validation snapshot, not the implementation branch commit. An earlier temporary checkout under `/tmp` failed the
  desktop SBOM check because project references appeared as external references. A fresh export with Git attributes
  under canonical `/private/tmp` passed; the release producer still needs its own clean-checkout gate.
- `eng/package-macos.sh 1.0.0-dev.terminal.7` passed, producing a desktop ZIP (SHA-256
  `6876ffacdf3d6554fecfc7a30f95ff194e5a552aeb3ea0971453d55e4121e817`) and SBOM
  (`87a888d49709638d4b517f657283d2439bdf4d36ec0a45c41d3a376461a36fa7`, 395 exact files). `ditto`
  extraction, `codesign --verify --deep --strict`, version, executable installer, script identity and syntax, and the
  bundled instruction file passed. Without an installed guard the packaged desktop exited 1 before making its
  disposable `--data` profile; its error named the installer.
- The packaged installer created `/Library/Application Support/FileCat/launch-v1`: both folders are root:wheel 0755;
  its two endpoint files are root:wheel 0644 and zero bytes. The opt-in desktop test entered the installed guard,
  released startup ownership, entered an exclusive scan and left both endpoints empty (2 Mac tests passed, 5 other-OS
  skips in the focused App class). The Mac machine guard is deliberately still installed for later qualification.
- `eng/package-terminal-macos.sh 1.1.0-dev.terminal.7` passed. The archive SHA-256 is
  `e8f3be78288e74c8dfb9ba91473208ad3d33cd92d9b78958f8edde57e7bbab42`; its SBOM is
  `8fe2088b995f8ebb38dfcb671a79d71b78fb5e67eeaf878b8769e1a2edbc9343` (288 exact files). Checksums,
  extraction, executable signature and version passed. The extracted command under the installed guard passed the
  28-check workflow driver and the 22-check installed PTY driver: byte and Completed-journal copy, Trash and Undo,
  typed permanent delete, terminal restoration, refusal beside an ad-hoc-signed uncoordinated `FileCat` process before
  state writes, and two cooperating sessions. Both drivers used private `--data` roots. No terminal process remained.
  `lsof` scoped to the process reported `/usr/lib/dyld` as the only Mach-O outside the payload; dyld's shared cache is
  not individually enumerated by that receipt.

Still open: an interactive Finder-launched desktop UI check, quarantined CLI launch under Developer ID/notarization (no
identity on this Mac), an independent clean Mac install image, the mixed-version live-device interlock, and separate
macOS x64/CI qualification. The installed root guard and private Mac validation folder are retained until the owner
authorizes final cleanup.

Linux archive-writer prerequisite for Package 5b (2 December 2026). The cited preflight changes were still uncommitted
in the original checkout at `20515d664b5630e3fb6eb3bb5f1e607ce2f8f89f`, which was also `origin/main`; they were
absent from this branch. Their six product/test files were applied only in this worktree. The backend now checks its
bundle, systemd user-session CPU/memory/process delegation, and Landlock ABI ≥ 8 before worker startup. The desktop Pack
dialog displays the specific refusal before a password prompt, job, journal or archive write. The original checkout
remained read-only. Its unrelated uncommitted `docs/DOWNLOAD.md` note was not taken as a terminal release claim.

- Windows: `LinuxArchiveCgroupTests` 15 passed, 5 native skips; the focused desktop refusal test passed, and the affected
  `ArchiveCreationWorkflowTests` group passed 24 with 30 platform/worker-lane skips.
- WSL Ubuntu 24.04, run at low priority in the implementation worktree: `LinuxArchiveCgroupTests` 15 passed, 6 native
  qualification skips. The read-only environment probe found uid 1000's systemd user cgroup owned by that account,
  mode 0755, with `cpu memory pids` delegated. The kernel reports Landlock ABI 7. The live preflight test confirmed
  that it returns the ABI 8 refusal. A confined archive worker cannot be qualified in this WSL environment; no worker
  was started and no cgroup was created.

Package 5b still depends on 5a's shared edit-session and typed trust/secret contracts, a supported Linux kernel with
Landlock ABI 8 and a delegated cgroup worker lane, plus artifact and retained-recovery tests. The desktop's preflight
message does not by itself qualify a terminal archive mutation route.

Package 5a corpus check (2 December 2026): the terminal's read-only archive route opened the existing
`Tar.ContainsRar.tar` corpus through its nested `Rar.rar`, entered `exe/`, and extracted only the reviewed `test.exe`
member. The output was 45,056 bytes and SHA-256 `8557928804F57ECC340B3BB38B095A3607474EC8DEB0076F316FCFE02B562106`,
independently obtained with 7-Zip from that corpus. The outer TAR hash remained unchanged and the Extract journal ended
Completed. The focused WSL Ubuntu 24.04 archive class passed 3/3 tests (compressed TAR, ZIP and nested RAR), from the
implementation worktree at low priority. Shared edit custody and typed trust/secret requests are the next 5a work.

Terminal Find now exposes an explicit member-name search under local archives. Its result keeps the provider's member
identity, so F3 reads the selected occurrence and Enter focuses that occurrence in its archive folder. The search uses
the existing bounded `ProviderArchiveMembers` path; text plus archive search is refused with a reason because member
contents are not searched. WSL focused Find/archive classes passed 7/7. A ZIP result was viewed, navigated to and
extracted with exact bytes and a Completed journal while the ZIP hash stayed unchanged. A duplicate ZIP name fixture
confirmed that the second occurrence remained selected after Enter and read as the second occurrence in F3.
The Core listing/archive-result regression group passed 42/42 on WSL; after a locked Windows restore and a short
worktree-local TEMP for the native helper build, desktop QuickSearch/NativeSearchPredicate UI tests passed 13/13.

Shared provider-question contract (2 December 2026): `FileCat.Application` now distinguishes trust questions from
secret questions and gates both before a presenter is called. The desktop SFTP/FTP adapter uses it for host keys,
certificates, plaintext FTP consent, passwords/passphrases and keyboard-interactive questions. Its Pack adapter uses
the secret route when taking an existing archive password or handing a new archive password to the job. A stopped host
refuses an answer; an owned archive password returned during shutdown is disposed. A canceled question returns no secret,
and an admitted password stays with the caller until it transfers ownership. The focused Application contract tests
passed 4/4. Windows desktop SFTP connection and archive workflow tests passed 25 with 30 platform/worker skips.

One desktop SFTP F4 test failed while creating a private edit copy with `The handle is invalid.` after the connection
and credential questions succeeded. It failed identically with the previous committed SFTP adapter temporarily restored
in the same worktree, so this question-gate change is not the cause. The worktree-local TEMP was set to a short path and
uncompressed before the repeat. This test remains an open environment or edit-storage issue; shared edit creation and
discard custody and their regression gate are not claimed complete.

Shared edit-commit custody (2 December 2026): `FileCat.Application` now registers a private snapshot and optional
archive readback password before a job can finish, permits a single completion claim only for a terminal job, and
releases both after the host has inspected the outcome. A native archive `CompletedWithIssues` can update its edit
baseline only with a publication receipt; canceled, failed and unreceipted jobs keep the previous baseline. The
desktop legacy archive and SFTP commit paths use this owner, and desktop tests now observe it through a narrow
read-only seam. Application custody tests passed 3/3. Windows legacy desktop edit tests passed 2 fast-registration,
12 queued-snapshot and 2 active-upload cases. On WSL Ubuntu 24.04, the desktop native edit cases passed 4
fast-registration/active-upload and 12 queued-snapshot cases. The WSL run used low priority and private fixtures.

The corresponding Windows native fast-registration cases failed before job submission while creating the edit session:
`WindowsEditDirectoryLease.PublishNewFile` calls `NtFile.Rename`, which returned Win32 `The handle is invalid.` for both
the ZIP and SFTP fixtures under an uncompressed worktree-local TEMP. This matches the earlier Windows SFTP F4 failure
with the old prompt adapter; it remains a Windows native edit-storage gate to diagnose separately. The two legacy
fast-registration cases in that same run passed.

Package 5a shared private edit lifecycle (2 December 2026). `FileCat.Application` now holds the preparation rule used by
desktop F4: check for an existing session, acquire the mutation owner, check again, then create through a source provider
whose reads observe the host's stop check. It also holds an immutable discard review; after the host obtains mutation
admission, it re-reads the working copy before deletion and returns a stale-review outcome if bytes changed. The desktop
adapter uses both contracts. The Application tests exercised creation, reuse, source and owner disposal on cancellation,
changed bytes, and canceled and successful discard (3/3 on Windows, 10/10 focused custody/prompt/preparation tests on
WSL). The desktop native preparation, demand, publication and discard groups passed 186/186 on WSL with private fixtures.
The corresponding Windows desktop run passed 178/184; all six failures are the native discard UI scenarios, each failing
in `WindowsEditDirectoryLease.PublishNewFile` → `NtFile.Rename` with Win32 `The handle is invalid` while creating its edit,
before the discard presenter is called. The Windows native edit-storage gate remains open. Terminal private F4 commit and
discard presentation will use these contracts after archive writer and remote provider admission; they are not shipped yet.

Archive-local Find now starts from the folder open in the terminal's archive panel, including nested archive folders.
The shared search engine accepts that archive location as its root, lists members through the existing provider path,
honors the Subfolders setting, retains member occurrence identity, caps the search at 200,000 members and records partial
coverage and unreadable archives. The terminal form names the current archive folder and prevents text-content search
there. F3 and Enter continue to use the exact result. WSL focused Find/archive tests passed 8/8, including an opened ZIP
with a same-name sibling on disk: only the member appeared, its content was viewed, and no journal was created.

At the archive-local Find checkpoint, Package 5a still needed a terminal secret presenter and lifetime for encrypted
archive reads, cross-platform packaged corpus extraction receipts, and terminal adapter tests of private edit lifecycle
once writable providers were admitted. The encrypted reader has since been implemented below.

Windows native edit-storage recheck (2 December 2026; supersedes the sandbox-only blocker above). With no source changes
and the same short, uncompressed worktree-local TEMP, the native discard `success` scenario passed outside the restricted
sandbox. A second unsandboxed run passed all six native discard UI scenarios (6/6). The earlier `NtFile.Rename` invalid
handle is specific to the restricted sandbox's native-handle path; it is not a failure of these six product scenarios in
the normal Windows test lane. Future Windows native edit gates must run outside that sandbox. This does not qualify a
published Windows artifact or replace the final full-suite run.

Package 5a encrypted read route (2 December 2026). The terminal now opens RAR5 and 7z readers through the same bounded
`ArchiveProvider.OpenReadView` primitive used by desktop, with an intentional friend seam for the terminal host. A typed
`ArchiveReadPassword` request gates the submitted answer. The password screen masks every entered character, accepts a
single pasted line, provides retry/clear/cancel, and zeroes its input buffer on submission, cancellation and shutdown.
The provider's credential-bearing read view stays with the tab while it remains inside that archive (including a nested
archive), then is released on leaving or closing the tab. Cancellation returns to the source folder. The focused WSL
terminal test generated actual RAR5 and 7z archives with encrypted data and encrypted names, entered a wrong password,
retried, extracted exact bytes and checked a Completed Extract journal and zero retained archive indexes after exit.
Those five scenarios passed 5/5. A sixth fixture opened an encrypted 7z inside an encrypted RAR5, extracted the exact
inner bytes, kept the outer read view while leaving the inner one, and released both on returning to the filesystem.
The archive, Find and password groups passed together 14/14. The existing read-only
archive mutation boundary remains in place. Artifact and cross-platform encrypted-reader qualification remain open.

Package 5b worker-entry checkpoint (2 December 2026). The Linux launcher and worker roles and the macOS worker role
now dispatch through one shared `FileCat.Archives` entry from both the desktop and terminal hosts. Terminal dispatch
precedes help, profile creation, launch admission and Terminal.Gui startup; the Linux launcher and worker still enforce
the existing nonce, descriptor, parent-liveness and confinement checks before a fixed archive role can parse input.
The WSL terminal host built without warnings. Two focused Linux entry tests passed and the macOS case skipped there;
malformed launcher and worker requests with `--help` and a nonexistent `--data` root returned 65 without creating it.
The existing desktop worker-entry group passed 10/10 on Windows after a locked restore and worktree-local TEMP. This
checkpoint only supplies entry composition. Archive mutation UI, payload manifest and positive release confinement
qualification are still open; the terminal's archive panel remains read-only except for reviewed extraction.

Package 5b route-composition checkpoint (2 December 2026). Runtime architecture and mounted-filesystem classification
now come from one Core implementation used by desktop and terminal. The installed Linux/macOS terminal session composes
the same qualified archive formats and filesystem routes as desktop with its own executable as the worker payload, the
Unix target admission, and its existing account mutation owner and held Linux journal directory. Private terminal
fixtures and Windows console sessions still use their earlier job manager. The terminal has no archive mutation command
yet, so composing the backend does not expose a write action. A WSL private ext4 test confirmed the TAR route covers its
target but the non-bundled test process is unavailable before creating an archive or journal (1/1). Core route tests
passed 10/10 on WSL; desktop production-composition tests passed 6/6 on Windows. The positive installed release worker,
SSH cgroup session and payload manifest gates remain open.

Package 5b Pack review checkpoint (2 December 2026). Alt+F5 now opens a terminal review of selected local roots, the
TARGET folder, an exact new archive name and an unencrypted ZIP, TAR, compressed TAR, 7z or RAR5 profile. F2 changes
the format and suffix; the name is a single literal path component in the reviewed target folder. The review excludes
hidden marks, refuses special/link roots and duplicate root names, and checks a folder identity, name availability and
the shared native worker route before enabling Enter. Approval rechecks panel and mark revisions, folder identity, name
absence and fresh worker availability; the shared archive job then owns staging, verification and the journal. An
existing archive is left untouched for a separate, complete update review. Long worker refusals wrap across four rows
and PgUp/PgDn scroll them, preserving the actionable Landlock or cgroup reason at normal terminal sizes.

The focused WSL review fixtures passed 2/2: an unqualified writer created no archive or journal, and an existing ZIP
kept its original bytes with no job. Adjacent archive browse/extract passed 3/3 and Help passed 1/1. This is a safe
admission and new-archive UI path, not positive writer qualification. Existing-archive additions, archive edit commit,
passworded writes, full format/profile controls, artifact manifest and positive Linux SSH/macOS worker gates are open.

Package 5c remote read/trust checkpoint (2 December 2026). The installed Linux and macOS terminal now compose the
desktop's SFTP, FTP/FTPS provider and job executor graph with session-only typed-address profiles, FileCat's own SSH
known-host and TLS certificate stores, and a memory-only credential store. Ctrl+L accepts full `sftp://`, `ftpes://`,
`ftps://` and `ftp://` addresses without embedded passwords. Remote listing, tabs, history and read-only F3 content
use the provider's background connection and held content; local path and archive checks no longer misclassify remote
locations. The owner-thread prompt bridge serializes trust and credential questions, refuses startup and stopped-host
questions, and cancels pending waiters at session exit. Unknown fingerprints can be trusted once or remembered;
changed keys or certificates require a visible `CHANGE` confirmation, while unencrypted FTP requires `PLAIN`.
Revoked or unverifiable SSH keys stay refused by the shared connection layer. Secret input is masked and its terminal
buffer zeroed after answer or cancellation. F5/F6 explicitly refuse remote endpoints while reviewed transfer admission
is built; remote Find is held at its local/archive boundary. WSL focused prompt tests passed 6/6; prompt, history,
tabs, archive and Find groups passed together 17/17. The installed remote path, real protocol fixture, F5/F6, mkdir,
rename, delete and private F4 commit still need positive qualification. The archive-worker and release gates above remain
open.

Package 5c remote mutation checkpoint (2 December 2026). F7 in a listed server folder reviews one literal new folder name;
F2 reviews a single selected file or folder rename; F8 and Shift+F8 review permanent server deletion with a required
`DELETE` confirmation and an explicit no-Trash/no-Undo warning. Each review captures the complete listing revision,
location, marks and focused item, refuses a stale or partial listing and rechecks the exact name before admission.
The shared remote executors now compare a selected root's known link/kind/size/time with a fresh server entry before
rename or removal, and check a new folder name is still absent before creation. Server protocols do not always provide
a stable object ID, so these checks are conservative and entry-bound operations retain the server's own guarantee.
The terminal test drove trust, masked password, F3, mkdir, rename and delete through a fake SFTP server and checked
the server contents and Completed journals (2/2); the focused terminal remote group passed 10/10, including changed
SSH/TLS identity review, keyboard-interactive masking and embedded-password refusal. Shared SFTP job regressions passed 41/46 on WSL (five platform skips),
including a replacement with different bytes kept from delete and rename. Desktop remote edit/conflict adapter regressions
passed 53/53 on WSL. Real server qualification remains open; remote F5/F6 and private F4 commit remain to implement.

Package 5c reviewed F5 checkpoint (2 December 2026). F5 now captures the exact ordinary roots, hidden-mark subset,
complete source/target listing revisions and both panel locations before a local-to-server, server-to-local or
server-to-server copy. The terminal review shows both locations, paged root names, conflict choice (Ask, Skip, Keep both,
Replace), Native or Read back verification, and Start/Queue. Local roots and a local target folder get background
`SourcePathReview`/`DestinationPathReview` evidence; the shared upload executor checks those local roots when the job
starts and again before source open and publication. Server roots get a grouped fresh listing check at job start through
`ISelectedSourceReview`, and a reviewed server target must still be a traversable ordinary folder with no linked path
component. A same-profile destination nested below a selected server folder is refused. These are conservative
path/metadata checks: SFTP/FTP may offer no stable object ID, and a server can change an object during a request.

The focused WSL fake-server terminal tests passed 9/9: byte-exact upload, download and server-to-server copy; Skip and
Replace against existing server bytes; changed local and remote selected roots refusing with a Failed journal and no
published output; a destination changed to a link refusing without following it; and Operations cancellation during an
upload keeping the local source and leaving no published server name or stage. The shared SFTP job suite passed 41/46
(five Windows-only cases skipped). Desktop edit, conflict-lifetime and transfer-destination adapter regressions passed
70/70 on WSL. The
journal's cross-provider `transferIntentProblem` currently states that an interrupted server transfer cannot be
continued by the local-copy recovery path. Real SFTP/FTP/FTPS fixtures, server-stage crash recovery, F6 server moves,
private remote F4 commit and installed artifact qualification remain open.

Package 5c same-server F6 checkpoint (2 December 2026). F6 now presents a separate reviewed move only when both
panels name the same connected server; a local/server or cross-profile move still explains the unavailable route and
points to F5 copy. The move is a server rename, has no byte verification or replacement policy, and refuses an occupied
target name. The shared move executor rechecks the selected root against a fresh server entry before moving and checks
the reviewed destination path for linked components before the first move and each subsequent root. The terminal review
keeps exact roots, hidden-mark inclusion, location/listing revisions and Start/Queue semantics from F5. Help names these
limits. The focused WSL terminal suite passed 14/14: successful byte-preserving same-server move, occupied target with
both files kept, changed selected source kept at its original path, and a destination changed to a link with no move.
The shared SFTP job suite passed 41/46 on WSL (five Windows-only skips) after the move and cleanup changes.

The F5 upload path now rechecks a reviewed server parent before nested folder creation, file staging and publication.
If the parent changes during upload, the published name is withheld. Cleanup refuses to follow the changed path; it
retains a partial stage and leaves the journal unresolved for explicit recovery instead of deleting a coincidentally
named item elsewhere. A fake-server race replaced the destination folder by a link after stage creation; the one-case
WSL test passed with no new file under the link target and no ordinary journal end. The stage remains in the old server
folder and is not automatically recoverable by the local-copy continuation path. This is a release gate for server
crash/recovery work, not a claim that the remote stage can already be cleaned after a path swap. Real server and
artifact qualification remain open.

Package 5c private F4 checkpoint (2 December 2026). A typed server connection now has a stable, endpoint-bound
terminal profile ID; typed addresses do not reuse another user's temporary connection as if it were a saved profile.
F4 on an ordinary listed server file creates or resumes a retained private edit through the desktop's shared
`EditSessionPreparation` and the qualified Unix edit-storage route. Enter deliberately hands the private working file
to `$VISUAL`/`$EDITOR`; editor exit rereads its complete bytes. Enter on a modified copy reviews the current server
directory entry, link-free path components, revision and complete SHA-256. A changed server version requires the literal
`OVERWRITE`, a missing name requires `CREATE`, and the upload job checks the reviewed destination again before
publication. The journal's begin record names the reviewed edit target decision and, for replacement, its revision
and SHA-256. The terminal and desktop build the same `EditSessionStore.RemoteCommitRequest`; the registered sealed
snapshot survives until the finished job's journal and remote readback, then its acknowledged baseline advances only
after the published bytes match. A failed, canceled or unacknowledged job keeps the private working file and old
baseline. F5 on the edit screen saves a separate local copy through the shared capture/publish path with an atomic
no-replace claim; F8 deletes a freshly re-reviewed private copy only after `DISCARD`. E from Panels or Operations lists
retained edits, including unsupported records, and resumes a connected server edit across terminal restarts.

The focused WSL fake-server F4 tests passed 7/7: server bytes stayed unchanged during editor work, a reviewed Commit
finished a Completed journal and acknowledged its private baseline, changed server bytes could not be overwritten by
an empty confirmation, Save copy created a new local file but refused to replace it, Discard removed the reviewed
private file without changing the server, a terminal restart found and resumed the retained edit, and a server name
changed to a link refused commit review, a selected source changed after its panel listing refused F4, and a missing
server name required literal `CREATE` before an acknowledged new publication. The terminal
remote/help/handoff group passed 34/34. Desktop edit-store, remote edit/ack and conflict regressions passed 78/80
on WSL; after the explicit missing-name contract the focused desktop edit rerun passed 66/68. The EFS and real-SFTP
cases skipped in this environment.
Real Linux SSH PTY, FTP/FTPS and macOS functionality/UX qualification, interrupted server-stage recovery, archive
member F4 commit, full installed-artifact and mixed-version gates remain open. The terminal currently lists retained
archive edits but does not open or commit them; the list says so explicitly.

Package 5b private archive F4 implementation checkpoint (2 December 2026). The terminal now binds ZIP and general
archive listing revision/availability to the same JobManager used for archive jobs. F4 on one ordinary member of a
qualified outer archive requests a complete native target assessment and exact member identity through the new
`ArchiveEditHost` adapter. The adapter calls the same Core `CreateArchive`, `ReviewArchive`, `CommitArchivePlan` and
`CommittedArchive` contract as desktop. It keeps a private working copy, requires an explicit `REBASE` when the archive
changed but the member bytes and metadata still match, seals the edit before registering a job, and advances its
baseline only after native publication plus complete member readback. The editor only changes the private copy.
F5 publishes a separate new local file without replacement, F8 discards only a re-reviewed private file after the
literal `DISCARD`, and E can resume native archive edits across restart. Existing archive member rename/create/delete
commands are still unimplemented in the terminal.

One Core adapter fixture passed on WSL with the real Unix retained archive publication path and scripted assessment,
transform and verification children: the original TAR bytes stayed unchanged before Commit; the completed job wrote
the edited member; native readback advanced the private baseline; and its journal ended Completed. This fixture uses
test worker children, so it does not qualify the installed confined worker. The focused terminal archive/password,
pack, handoff, Help and retained remote edit group passed 22/22; the ordinary prototype ZIP F4 refused before any
journal or archive change when no writer route was composed. The installed WSL archive worker remains unavailable on
Landlock ABI 7; ABI 8 and actual Linux SSH session/cgroup attach evidence are still required for a positive Linux
artifact claim. Encrypted archive F4 and the terminal presenter still need a positive installed-artifact run, as do
Mac and Hyper-V Ubuntu functional/UX checks. The shared Core archive edit group passed 48/48 and the desktop legacy
and native edit commit ownership regressions passed 82/82 on WSL. The desktop native archive UI class skipped 11/11
because its platform-specific host was unavailable in this run; it is not counted as a passing UI gate.

A terminal F4 presenter fixture also passed on WSL against the real Unix archive publication path with scripted worker
children. It opened a private TAR member, handed only the private file to the editor, left the archive byte-identical
until Commit, resumed the modified edit through E after a terminal restart, and rejected an empty decision after another
member changed the archive. Literal `REBASE` produced a Completed journal and retained the other member; full readback
made the working copy Unchanged. Save copy created a separate new file but refused its occupied name on retry, and
`DISCARD` removed the private file without altering the saved archive. This is a functional presenter fixture, not an
installed confined-worker qualification or an interactive PTY UX pass. After the final presenter feedback change, the
focused terminal archive/password, pack, handoff, Help and retained edit group passed 23/23 on WSL.

Package 5b archive F7 checkpoint (2 December 2026). F7 on a qualified outer archive now reviews its complete native
catalog and currently selected folder, accepts one bounded relative folder name, checks exact name/path collisions and
the native worker's fresh availability, then submits a single `CreateFolderEntry` plan through JobManager. The screen
masks an existing archive password and makes refusals explicit. A terminal TAR fixture with scripted worker children
passed on WSL: no archive or journal changed during review; the Completed job added one directory entry and preserved
the original file bytes; a duplicate name was refused before any new job; an archive changed after review produced a
Failed journal and no folder publication. The existing compressed TAR fixture refused F7 without a qualified writer
and left the archive unchanged. These are native contract and presenter checks, not installed confined-worker proof.
Archive member removal remains unavailable pending exact-scope terminal review and recovery verification.

Package 5b archive F2 checkpoint (2 December 2026). F2 on one focused ordinary file or folder in a qualified outer
archive now resolves the listing's archive revision, reviews the complete native catalog, binds the selected file
occurrence or complete folder subtree, and refuses occupied destinations before a single native rename plan is queued.
The focused WSL TAR presenter fixtures passed 2/2 with scripted worker children: exact file rename preserved the sibling
bytes, folder rename carried the explicit directory and child while retaining a sibling, an occupied name produced no
new journal or archive change, and replacing the archive after the original listing was shown refused F2 before a job.
Installed confined-worker, encrypted and cross-platform qualification remain open.

Package 5b archive F8 checkpoint (2 December 2026). F8 and Shift+F8 inside a qualified outer archive now capture
visible and hidden marked roots in one leased listing snapshot (or one focused member). Visible roots are the default;
F4 explicitly includes hidden marks and rebuilds the exact native scope. The complete archive assessment and listing
revision bind every selected file occurrence or folder subtree. The screen reports physical entry count and logical
bytes, pages the frozen roots, states that archive members have no Trash, and requires literal `DELETE` before the
single registered native job. A fresh worker availability check and panel/mark revision check precede submission. The
archive panel footer now labels F5 Extract and F8 Remove, with the established terminal palette.

WSL presenter fixtures with scripted assessment, transform and verification workers passed: an empty confirmation left
the TAR and journals untouched; F4 toggled two marked roots to one visible root; the Completed job removed only the
visible member and retained the hidden sibling byte for byte; removing an explicit folder also removed its child while
keeping a sibling; and changing the archive after review produced a Failed journal with no deletion. A compressed TAR
without an available native worker refused F8 before a job. The terminal archive/Help group passed 16/16 and the Core
member-scope/native archive job group passed 44/44 on WSL. This does not qualify the installed confined worker or
encrypted, Windows and macOS archive mutation paths.

Package 5b existing-archive F5 checkpoint (2 December 2026). When the source is a complete local listing and the target
is a qualified outer archive folder, F5 now opens a native addition review immediately from the target location. It
freezes visible and hidden local marks (4,096-root limit), excludes hidden roots by default, checks the complete archive
catalog and destination folder, and captures each selected local root's metadata, identity, final path and Linux mount
ID. F4 recomputes the hidden subset and source evidence; F2 cycles Ask, Skip and Replace. An incoming collision under
Ask or Replace still pauses in Operations for an explicit choice, while Skip keeps the prior member. Enter starts and
F9 queues. A shared optional `ArchivePlan.ExpectedSourceRoots` contract freezes the source reviews at submission, and
the native backend rechecks them before input capture; directory descendants are walked under the existing native
archive rules when the job runs. The source files stay. F6 into an archive and standalone stream replacement remain
separate work.

Two focused terminal TAR fixtures passed on WSL with scripted native workers: addition preserved the old member and
local source; Skip left an occupied member byte-identical with a CompletedWithIssues journal; Replace required a second
Operations decision before its bytes changed; a source changed after review and an archive target changed after review
each produced Failed journals without publishing; F4 toggled two marks to one visible root; and F9 submitted that one
root. The shared Core archive update group passed 65/65. The desktop archive caller group passed 59, with 30
platform-specific UI cases skipped on WSL. The terminal archive/Pack/Help group passed 18/18 after the final footer
wording change. Installed confined-worker, encrypted-add, other formats and cross-platform qualification remain open.

Package 5b existing-archive F6 checkpoint (2 December 2026). F6 from a complete local listing to a qualified outer
archive folder now uses the same frozen source roots, native target review, conflict policy and JobManager registration
as F5 addition, with `MoveSources` set in the native archive plan. The screen requires literal `MOVE` for Enter or F9,
clears that consent when hidden marks or conflict policy change, and explains that only roots confirmed in the published
archive may be removed; skipped or failed originals remain. Core already journals identity-bound post-publication
removal, rechecks the published archive before each source removal and does not provide automatic inverse or Trash for
these moves. Closing a submitting review directs the operator to F12 because a job may have registered.

Two terminal TAR fixtures passed on WSL with scripted native assessment, transform and verification children. An empty
MOVE confirmation submitted nothing. Changing a local file after review produced a Failed journal without altering the
archive or deleting the file; a fresh review completed, preserved the existing archive member and removed only the
verified moved file. In a separate two-root run with Skip, the occupied archive member and its conflicting local file
remained byte-identical while a new member was published and its local original removed; the journal ended
CompletedWithIssues. The focused terminal archive/Pack/Help group passed 23/23, shared Core archive move/update group
passed 92 with one environment skip, and desktop archive caller group passed 34 with ten platform UI skips on WSL.
These tests verify the native contract through scripted worker children, not the installed confined worker, live PTY
presentation, encrypted archive write or Mac/Windows archive mutation paths.

Package 5b standalone replacement checkpoint (2 December 2026). F5 from a complete local listing to the outer folder
of a qualified `.gz`, `.bz2` or `.zst` stream now reviews exactly one ordinary local file and the complete native
compressed target. It builds the same `ArchivePlan` used by the desktop standalone route: an exact synthetic payload
`Replace` change with a retained source-root observation. The screen requires literal `REPLACE` for Enter or F9, shows
the old payload's publication boundary and keeps the local input. Multiple effective roots receive the one-file/TAR
explanation without a job; F6 to a standalone stream refuses source removal. Panel footers label F5 Replace at this
target and omit unsupported member mutations when the compressed stream is active.

The focused WSL Gzip presenter fixture used native assessment, transform and verification test children. Empty
confirmation produced no journal or byte change. A source changed after review and a separately changed compressed
target each produced a Failed journal without overwriting the external bytes. A fresh review published the replacement,
readback decoded the exact source bytes, and the source remained. Multiple marked files and F6 left the finished
compressed stream byte-identical with no new job. The terminal archive/Pack/Help group passed 24/24. The desktop
standalone UI class passed four cases and skipped three cases on WSL; its native format/caller behavior
remains covered there only to the extent those cases ran. The installed confined-worker and Mac/Windows artifact gates
remain open.


Package 5b new compressed-stream Pack checkpoint (2 December 2026). Alt+F5 now offers gzip, bzip2 and Zstandard
single-file formats after the archive formats. On entry, switching to one of these formats suggests the full source
filename plus the compression suffix; selecting more than one file or any folder gives the TAR alternative before a
target or job is created. A `.tar` plus compressed suffix is refused under the single-file format. The asynchronous
Pack probe now binds every selected local root's metadata, identity, final path and Linux mount ID, and the same
`ExpectedSourceRoots` native plan contract rechecks those roots before worker capture. This strengthens existing
multi-root archive Pack as well as compressed singles. Rapid F2 changes also exposed a disposed probe-token race when
closing Pack; the screen now severs and safely cancels its own token before disposal.

On WSL a focused gzip Pack fixture with scripted native assessment, transform and verification children refused a
source changed after review with a Failed journal and no output, then published a verified new `.gz` after fresh review;
decompression matched the reviewed local bytes, and the source stayed. A separate two-file fixture refused the single
stream with no journal or output. The terminal Pack review class passed 4/4 after the probe-token fix. This is native
contract evidence with test worker children, not an installed confined-worker or cross-platform artifact qualification.
The focused terminal archive/Pack/Help group then passed 26/26.

Package 4 working-set reference checkpoint (2 December 2026). The terminal now opens the shared `WorkingSets` state
through the same account-owned `AppPaths.WorkingSetsFile` as desktop on Linux, macOS and Windows. W lists named sets;
Ctrl+Shift+W collects visible marked local or archive items, the focused item, or one focused Find result as references.
F7 creates a set, F2 renames it, Enter opens its members or takes a collected selection, and F8 removes either a
reference or a set with explicit wording that originals stay. Removing a set requires typing its exact name. Enter on a
member opens its original folder. A read-only or newer state can be inspected without being overwritten, and a failed
save is surfaced. On narrow screens the item name keeps its own column and the parent path takes the remaining cells.

The focused WSL fixture passed 2/2: a local reference survived a terminal restart; F8 removed the reference and the
set while original bytes and journals stayed unchanged; and a completed Find result could be collected without
copying it, then returned to the results page. Shared Core `WorkingSetTests` passed 8/8 and desktop
`WorkingSetUiTests` passed 1/1 on WSL. This is a reference-management checkpoint. Starting an F5/F6 transfer directly
from a working-set result, multi-root relative-path review and collections of nonlocal provider references remain to
be adapted before Package 4 working-set parity can be claimed.
The focused terminal working-set/Find/Help group passed 8/8 after the final help wording change.

Package 4 one-reference F5 follow-up (2 December 2026). F5 on one working-set member now opens its original in the
source panel, waits for a complete fresh listing, checks exact name/type/occurrence and the metadata recorded when
collected, and enters the same local F5 draft or archive extraction review as a panel source. It refuses an original
changed since collection and refuses a source panel that has marks, so one reference cannot silently broaden into
another marked selection. The WSL terminal working-set class passed 5/5: the reviewed F5 copied `41 00 61` into the
target and ended a Completed journal while preserving source bytes; changed originals and unrelated panel marks
submitted no job or target write. Multi-root set transfer with relative paths and F6 from a set remain separate work.
The focused terminal working-set/Find/Help group passed 11/11 after this addition.
An additional WSL ZIP-member reference fixture passed: F5 reopened the member's archive listing, entered the existing
extraction review, wrote `41 00 61` to the local target and ended one Completed extraction journal. The result remains
a one-reference route; it does not infer a broader archived selection from the set.
The Find footer now advertises Ctrl+Shift+W Collect, and the set's short status keeps its useful beginning on long
paths. The focused terminal working-set/Find group passed 11/11 after these presentation changes.

Package 4 marked local working-set F5 checkpoint (2 December 2026). P on an open set now places its references in
the active panel. Marking local references from different folders and pressing F5 enters the shared `LocalCopyDraft`
with one frozen selection and one reviewed destination mapping per original; F6 from the set is refused. The local
draft accepts a working-set source only with an absolute destination, checks every source and target, and refuses two
roots that would map to the same target name. Working-set result rows carry their collected metadata through selection
instead of silently substituting fresh listing metadata. Review and queued execution recheck it; changed originals
cannot be copied merely because a result list was refreshed. The review names the set, while mapping pages show each
original path and destination. F8 in the set panel removes references only; Shift+F8 refuses deletion of originals.

The focused WSL terminal fixtures passed 9/9. They collected two byte-distinct files from separate folders, inspected
both F5 mapping pages, completed one journaled copy with exact decoded bytes, and left both originals unchanged. A
changed collected file was refused before a journal or target write; F8 removed only membership and Shift+F8 refused
original deletion. Shared `LocalCopyDraftTests` passed 14/14, Core `WorkingSetTests` 9/9, and desktop
`WorkingSetUiTests` 1/1 on WSL. This checkpoint covers local references; archive, remote and mixed-provider multi-root
set transfers, relative-path handling, and per-reference F6 outcomes remain open.

Package 4 focused Find F5 checkpoint (2 December 2026). F5 on a selected Find result now uses the same one-reference
route as a working set: it opens the original in a fresh source listing, checks exact kind/occurrence and collected
size/time, and enters the normal local copy or archive extraction review into a local TARGET. When the original folder
was already in the active panel, a fresh load preserves the queued exact result focus; an ordinary refresh previously
restored the parent row before the copy check. The Find footer and Help now name F5 Copy one.

The focused WSL Find and working-set classes passed 16/16. One Find result copied `41 00 61` into the target through a
review and a Completed journal while preserving source bytes; a changed original produced no job or target write.
The archive Find fixture now calls F5 directly on its ZIP result and verifies exact extracted bytes, unchanged archive
hash and a Completed journal. Multi-root Find results and remote result transfers still need their own mapping and
provider-specific review contracts.

Package 4 completed-Find panel checkpoint (2 December 2026). P now adopts a completed Find result set as a panel
location; an unfinished scan must finish or be stopped first, and a partial scan is labeled. The panel shows relative
folders beside names and the focused item's full original path. It marks refreshed rows whose collected size or time
changed, or whose original disappeared. Marked local results enter one shared F5 draft with captured original metadata,
fully shown source/destination pages, and `Flatten` in the same reviewed request and job. The current reviewed Linux
backend cannot bind nested relative-folder creation, so this route explicitly maps each root to a flat target name;
duplicate target names fail before any job. F6 from results waits for per-reference outcome tracking. F8 removes only
result references, and Shift+F8 refuses deletion of originals. Reopening last results from the Find form rereads the
result membership after removal.

The focused WSL terminal Find/working-set classes passed 19/19. Two files found in different folders copied as two
flat target names with exact bytes and one Completed journal; two same-named results were refused before submission,
then F8 removed their references while keeping both originals and no journal. A changed original appeared as
`[changed]` and F5 refused it before a target write. Shared local draft tests passed 14/14, Core result/working-set
tests 26/26, and desktop Find, working-set and transfer-destination adapter tests 22/22 on WSL. Native reviewed
relative-folder creation, mixed archive/local result copies and remote result transfers remain open.

Package 4 result-set F6 checkpoint (2 December 2026). Marked local working-set and completed Find references now enter
the shared reviewed Move draft with the same flat source/destination pages as F5. At job completion the terminal reads
`CompletedRootIndices` before releasing the frozen source snapshot. It follows only those originals to their new local
folder; skipped and failed references retain their old parent. A moved Find result clears its old relative-folder
presentation, and a persistent working set saves its updated references. A newer or otherwise read-only working-set
state refuses F6 before it can move an original. `ResultSet.ReplaceRange` applies completed replacements in one pass
with one change event so a large marked set does not cause a quadratic finish-time scan; an existing destination
reference and its note take precedence over a duplicate moved one.

WSL terminal Find/working-set fixtures passed 22/22: two marked working-set originals moved with exact bytes and a
Completed journal, then survived terminal restart as destination references; a conflict decision explicitly Skipped
one original and kept its occupied target while the peer moved, with a CompletedWithIssues journal and persisted
source/destination references matching the actual files; a moved Find result no longer displayed its old relative
folder. Core batch/working-set fixtures passed 17/17, including 12,000 ordered references and one change event.
Desktop Find/working-set adapter fixtures passed 5/5 on WSL. This is a local flat mapping route; nested relative-folder
creation, cross-provider result moves, interrupted job recovery and installed cross-platform behavior remain open.

Package 4 desktop result-set follow-up (2 December 2026). Desktop completed Rename and Move jobs now pass their successful
root replacements to the same `ResultSet.ReplaceRange` operation as the terminal. The result membership changes once,
and skipped or failed roots retain their original reference. A flattened move clears the obsolete relative-folder label.
The focused WSL Avalonia.Headless fixture moved two marked results through the desktop F6 review into a real folder,
verified both destination contents and empty original folder, checked two completed job roots, and observed one set
change with both references at the new parent. The existing working-set UI fixture also passed (2/2 class total).

Package 4 reviewed relative-folder copy checkpoint (2 December 2026). F5 from a marked Find or working-set panel now
defaults to flat target names and offers F5 inside the copy review to keep relative paths on Linux. The shared draft
maps and displays each original to its complete destination, counts new relative directories, rejects a pre-existing
folder under that mapping, and refuses keep-folders moves and non-Linux hosts until their destination binding is
qualified. On Linux the executor creates each new folder through the held destination descriptor, journals its
identity, reuses only directories it created and verifies, and refuses a directory inserted after review. The
destination self-copy check now evaluates the full nested target path.

WSL terminal fixtures proved two same-named results copied into separate one-level folders with exact bytes and two
`copy-directory` receipts, a shared two-level folder used by two roots with two receipts, an occupied relative folder
refused before job submission, and an external folder appearing after review refused with a Failed journal and no
committed copy or changed sentinel. The shared local draft suite passed 14/14; terminal Find/working-set suite passed
25/25 before the additional nested-folder fixture passed 1/1; desktop transfer-destination/working-set regressions
passed 19/19. Existing relative folders, non-Linux relative-folder copying, kept-folder moves, cross-provider result
sets and installed-package behavior remain open.

Package 4 reviewed existing result-folder checkpoint (2 December 2026). A Linux F5 review from a Find or working-set
panel can now reuse an ordinary destination folder below the selected target. The shared `LocalCopyDraft` records each
existing relative component's path, final path, mount and native identity alongside the new components it plans to
create. The job rechecks that evidence and binds each existing folder with a no-follow directory descriptor before
copying; a replaced folder fails that root without a committed output. Newly required child folders still use the
descriptor-bound mkdir and journal receipt. The review distinguishes reused folders from folders to create.

Linux desktop F5 from an all-local result set toward a local panel now enters the same shared draft. Its Flatten checkbox
invalidates and rebuilds the exact target mapping and request; the desktop review also names reused and new relative
folders. Other provider routes retain their existing handling. WSL terminal Find fixtures passed 16/16, including an
existing folder with an unchanged sentinel, a reviewed existing parent plus one new nested folder reused by two roots,
and a same-path folder replaced after review with a Failed journal and no committed copy. Shared local draft tests
passed 14/14. Desktop transfer-destination and working-set fixtures passed 20/20, including a real result-set F5 review
that toggled Flatten twice and completed into the reviewed existing folder; the targeted fixture passed 1/1 after final
wording changes. Non-Linux kept-folder copying, kept-folder moves, cross-provider result sets, crash recovery of this
specific nested route and installed-package qualification remain open.

Package 4 Linux desktop result-set F6 checkpoint (2 December 2026). When all selected references are local and the
other panel is local, the desktop now uses the shared `LocalCopyDraft` for F6 as well as F5. The Move review fixes flat
target names visibly and passes that choice into the request, while the shared draft rechecks each displayed source,
native identity and destination before the guarded move. The existing completed-root follow-up updates only successful
result references. Other platforms and mixed-provider or nonlocal-target routes retain their prior presenter until
their equivalent binding is qualified.

WSL Avalonia.Headless working-set fixtures passed 4/4, including two marked result references moved in one completed
job and a Skip conflict policy that left one occupied target and its original unchanged while the other root moved.
The set changed once; the moved reference lost its stale relative-folder label and the skipped reference kept its
original folder and label. The two F6 variants passed 2/2 after the relative-folder metadata assertions were added.
The shared draft's focused 14/14 and terminal Find 16/16 runs from the preceding checkpoint remain the supporting
local contract evidence. Cross-platform result-set F6 admission and installed-package tests remain open.

Package 4 typed desktop target follow-up (2 December 2026). The Linux all-local result-set F5/F6 route also uses the
shared draft when no panel is designated as target. The review starts with an empty literal path field, requires an
absolute local destination for the collection, and maps each original before submission. A WSL Avalonia.Headless
fixture added a third panel with no target binding, typed an absolute folder into F5, reviewed one new relative folder,
then checked exact copied bytes, one `copy-directory` receipt, an unchanged original and a Completed journal. The
desktop working-set/result adapter class passed 5/5. Other OS and provider routes retain their prior admission paths.

Package 4 reviewed folder-recovery observation (2 December 2026). Interrupted local-copy journals already retained
`copy-directory` receipts for folders the job created. Core now observes each recorded folder at its current path using
no-follow directory descriptors, checks a second binding before reporting, and distinguishes matching identity,
different folder and unavailable/linked path. This observation grants no cleanup or replay authority. The terminal's
Recovery page computes it off the owner loop and shows the result beside the exact path and identity; the desktop
interrupted-job report names the same state.

WSL Core observation and existing artifact observation fixtures passed 3/3. A separate child process was killed after
the descriptor-bound relative-folder mkdir wrote its durable journal receipt: the scanner found one reviewed copy,
one created folder and no end record; the new directory was empty, the source and sentinel bytes were unchanged, and
the observer reported Matching, then Different after replacement (process-death and observation fixtures 2/2). The
terminal Recovery page fixture passed 1/1 for matching and replaced states; desktop recovery-report fixtures passed
6/6. Automatic cleanup or replay of such folders remains intentionally unavailable; installed runtime and other
release gates are still open.

Package 4/5c collected server-reference F5 checkpoint (2 December 2026). A complete connected server listing can now
collect references into a working set. F5 on one ordinary reference, in the set's item view or focused/singly marked
in its opened result panel, reopens the original through the same endpoint, refreshes the exact item and compares its
collected kind, size and timestamp before entering the existing provider-owned remote F5 review. A disconnected
reference stays a reference and cannot copy until its endpoint is reconnected; reconnecting the same profile after a
terminal restart restores the route. The same one-reference result-panel dispatch admits an archive member through
its already reviewed extraction path. Batch local result transfers keep their shared draft; mixed or multiple
nonlocal roots still need provider-specific batch contracts.

WSL terminal fake-server fixtures covered fresh and changed server originals from the set and result panel, a singly
marked result, and a persisted reference refused while disconnected then copied after reconnect. The successful cases
checked exact download bytes, unchanged server bytes and a Completed journal; changed originals produced no target or
journal. Archive reference fixtures covered set and result-panel F5, including a marked member, with exact extracted
bytes and a Completed journal. The focused remote-transfer and working-set groups passed 33/33. Real SFTP/FTP/FTPS
transport and installed artifact qualification remain release gates.

Package 4/5c collected server-reference F6 checkpoint (2 December 2026). F6 on one connected SFTP reference in a
working-set item view or its opened result panel reopens the original, refreshes the exact entry, compares the
collected kind, size and timestamp, and enters the same-server reviewed move. The selected original and target folder
remain bound to that review. Admission checks that the original still belongs to the result set and that a persistent
set can save its new location. Only a completed move root advances its reference to the target folder; a failed
conflict leaves the source and collected reference unchanged. The successful reference survives terminal restart.
F5 can also copy that one collected server reference into a connected server target without changing its original.
WSL fake-server fixtures covered item and result-panel F6, successful and occupied-target outcomes, a source changed
after collection, restart persistence, and server-to-server F5. The private fixture verified exact bytes, source
presence or removal, no journal before approval, final journal state and the reference row. Real transport,
cross-provider and multi-reference batch moves, and installed-artifact qualification remain open.
The focused terminal remote-transfer and working-set group passed 39/39 after the asynchronous collected-F5 review
assertion waited for the refreshed source listing.

Package 4/5c same-folder server-reference batch checkpoint (2 December 2026). Marking two to 64 collected SFTP
references from one original server folder in an opened result panel now captures their order and visible/hidden
subset once, reopens that server folder, and checks every collected name, kind, size and timestamp against a fresh
complete listing before entering one provider-owned F5/F6 review. The review uses those exact roots and its normal
local/server destination preparation. F6 requires a writable persistent set and a target on the same server;
completed move indices advance only their matching references, including when another root failed on an occupied
target. F5 into a local target keeps both server originals. Mixed providers, different source folders and selections
above 64 receive an explicit refusal; they do not silently narrow the selection.

WSL fake-server fixtures passed for a two-root server-to-local F5 with exact copied bytes and unchanged originals,
two-root same-server F6 with both moved, and an occupied target for one root with a CompletedWithIssues journal,
unchanged conflicting original and reference, and the other root moved and followed. A changed collected original
was refused before submission, target write or journal. The focused remote-transfer and working-set group passed
43/43. Real SFTP transport, mixed-origin batch contracts, installed artifacts and the release gates remain open.

Human-check slice for an owner review (2 December 2026). The Linux x64 self-contained check build was published from
`53a4c5aacde157249685b8bffe7c2146fcde7e71` with `FileCatHumanCheck=true` and an explicitly embedded full source
revision. WSL cannot use Git through this Windows worktree's `.git` pointer, so an implicit SourceLink suffix had
otherwise named an older commit. `filecat-tui --version` now reports the exact full commit and the human-check label.
The runnable build is at `.tmp/human-check/builds/53a4c5a/filecat-tui-linux-x64/`, matching the owner's existing
check-build layout. Its original apphost, now named `filecat-tui-real` after the direct-launch correction, has SHA-256
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; `FileCat.Terminal.dll` has
`cae29d9e8945fb3bc145598f635c1cf4a3ab539951c5264503f40a53b93c255b`. The copied build reports the
exact commit from that requested location. The temporary tarball and staging under `artifacts/terminal` were removed
at the owner's request. The `verify_pty.py` copy/Trash/Undo/delete smoke was rerun directly from the requested
builds folder and passed. A disposable real PTY run of `test-installed-workflows.py` passed
Find, checksum, Compare, bulk rename, archive extraction, create and terminal restoration. The separate real PTY
`verify_pty.py` and `verify_handoff.py` passed copy bytes/journal, Trash, Undo, typed permanent delete, editor and
shell handoff, Ctrl+C child handling, mode restoration and exit. The artifact includes a short WSL guide. This check
build neither installs nor qualifies a release artifact; the mixed-version, clean-install, real-protocol and confined
archive-worker gates remain open.

Package 4/5c multi-folder server-reference batch checkpoint (2 December 2026). Marked references from up to 64
original folders on one connected SFTP server now enter one F5/F6 review. The first source panel reopens with a fresh
listing; an asynchronous preflight checks every selected source folder before Start becomes available, and the review
shows each full original path beside the single target folder. Duplicate destination names are refused before a job,
since the batch maps each original to its name in that target. F5 also checks that the collected references still
belong to the result set; a read-only working set remains usable for copying. F6 still requires a writable set and
advances only completed move roots. The shared executors check the selected server sources again at job start.

WSL fake-server tests checked two-folder F5 into local storage with exact bytes and unchanged originals; two-folder
F6 with both moved; F6 with one occupied destination, a CompletedWithIssues journal and only the successful root's
reference advanced; a changed original in the second folder refused before submission; and duplicate target names
refused without a journal. The focused remote-transfer and working-set group passed 48/48. The full terminal project
passed 222 tests with two existing opt-in skips. Real SFTP transport and installed-artifact qualification remain open.

Human-check direct-launch correction (2 December 2026). A person launched the first check build's `filecat-tui`
without `--human-check` and reached the installed machine guard, which refused the missing endpoints. The separate
`FILECAT_HUMAN_CHECK` build now defaults to its private per-account admission with no flag; `--human-check` remains an
alias. Release builds continue to use installed admission. The older `53a4c5a` folder received a local launcher
that passes the human-check flag to its original apphost. A fresh, self-contained ELF apphost from
`35c1c1bb80aeacffcfffaa9031eb951783f71061` is directly runnable at
`.tmp/human-check/builds/35c1c1bb/filecat-tui-linux-x64/filecat-tui`; its SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927` and its `FileCat.Terminal.dll` SHA-256
is `016aef10894eb21153f5231f850a3808597d2ea83b8cfc828f331d2ff68dbb31`. `--version` names that exact full
commit. The no-argument launch opened panels and exited with F10 in a disposable WSL PTY. The full isolated PTY
workflow passed startup notice, exact copy bytes, Trash, Undo, typed permanent delete, completed journal, keyboard
mode restoration and alternate-screen exit. Its README gives the direct WSL command and a private `--data` example.
It remains a human-check build; the mixed-version, clean-install, real-protocol and confined archive-worker release
gates remain open.

Package 5c full-path transfer review checkpoint (2 December 2026). The server F5/F6 review now keeps a visible
selected-row marker in its summary and opens F3 details for each frozen root. The detail view wraps the complete
source and proposed destination paths into cells, pages through long paths, and uses Left/Right for another root;
F3 returns to the list. This lets a person inspect the entire mapping at 80 columns even when the header or list
must shorten a path. The conflict policy and review admission remain visible while details are open. Help now names
the new keys and same-server multi-folder working-set route. The separate human-check build's `--help` describes its
private guard and direct entry instead of telling the person to provision an installed guard.

WSL tests used a source path with ten 72-character components: the first detail page showed the complete path's
beginning, PageDown reached the proposed local destination, and Escape left both target and journal untouched.
The two-folder copy/move fixtures inspected both roots' details before submitting; the focused remote-transfer,
working-set and Help group passed 50/50. The self-contained Linux x64 check build from
`43b4e62c272d9c973caaea41bfe7d2f2a51e5add` is directly runnable at
`.tmp/human-check/builds/43b4e62c/filecat-tui-linux-x64/filecat-tui`. Its ELF apphost SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; its `FileCat.Terminal.dll` SHA-256
is `9044b5ad54b17942dcb76bcf2cbf21b619f48b6215dc99e3d6f12f288458d903`. `--version` named the full
commit, `--help` named the private guard, and a no-argument disposable WSL PTY launch reached the panels and
exited with F10. The isolated PTY copy, Trash, Undo, typed delete, journal and terminal restoration workflow
passed. This is a check build; real protocol and release-artifact gates remain open.

Package 4/5a collected archive extraction checkpoint (2 December 2026). ZIP and read-only TAR/7z/RAR providers
now implement the selected-source listing review contract. An extraction checks each selected row against a fresh
enumeration before the review becomes ready and again when the job starts. It compares exact parent/name/occurrence,
kind, captured size/time and safety flags; provider index admission also checks the opened archive and its path.
The contract is listing evidence, not an atomic content snapshot. Replacing a reviewed ZIP or TAR before job start
left the destination untouched and ended its journal Failed. No publish record was written.

Marked result/working-set references from multiple archives can now enter one F5 extraction review. The review
shows ordered originals and the local target, F3 wraps the complete source and proposed destination paths for each
root, F2 chooses Ask or Skip for occupied names, and admission checks result membership. A ZIP+TAR working-set
fixture copied the available member's exact bytes, explicitly skipped an occupied destination through Operations,
kept both archives and the occupied bytes unchanged, and ended CompletedWithIssues. A member changed after
collection was refused in review without a target write or journal. Mixed local/archive batches remain open because
the generic stream executor does not yet bind local sources to the qualified local F5 contract. Source metadata
equality alone cannot qualify that route. The focused terminal archive/working-set group passed 20/20, relevant
Core archive tests passed 44 with one skip, and desktop archive adapter tests passed 27/27 under WSL Ubuntu 24.04.
Real protocol, installed-artifact and confined archive-worker release gates remain open.

Updated human-check ELF for archive review (2 December 2026). The self-contained Linux x64 build from
`5614dd77d4b4547e6ffcc261be91dc01fe047855` is directly runnable in WSL at
`.tmp/human-check/builds/5614dd77/filecat-tui-linux-x64/filecat-tui`, with no launcher or flag. Its ELF apphost
SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; its
`FileCat.Terminal.dll` SHA-256 is `ce3f765ccd02bbde0a7aca43069aad8f582239a9ad59b2d5f9c4588a7737def7`.
`--version` names the full source commit and `--help` describes the private guard. A no-option WSL PTY launch reached
the panels and F10 exited. A separate disposable PTY run passed exact copy bytes, Trash, Undo, typed permanent
delete, journal outcome, keyboard-mode restoration and alternate-screen exit. The README in the build gives the
exact command and a private-data sample. The build remains a human-check candidate, not an installed release row.

Human-check build retention (2 December 2026). At the owner's request, keep only the latest runnable WSL build in
`.tmp/human-check/builds/`; historical paths above are test receipts, not downloads to maintain. After verifying
`5614dd77`, the nine older Linux build directories, the loose Linux build and its older tarball were removed. The
macOS and Windows test artifacts were left for their separate platform work. The root human-check README now points
to the retained build. Future WSL check publishes replace this retained version after their own PTY checks pass.

Package 4 dense result capture checkpoint (2 December 2026). Result panels with more than 64 marks now bypass the
synchronous provider-batch inspection and enter the shared asynchronous selection capture. A 65-reference local
working set reached a prepared F5 review with all 65 roots and no journal before approval. A 65-member archive set
received a provider-batch limit in that same asynchronous review, with no destination write or journal. The
application draft reports the limit where a nonlocal source is encountered. Review preparation still applies the
normal local path and destination evidence for a large all-local result set. A stopped terminal owner no longer
receives the archive review worker's late post. The focused terminal working-set, remote-transfer and archive group
passed 58/58; shared application draft tests passed 14/14; desktop working-set and destination-validation tests
passed 22/22 under WSL Ubuntu 24.04. A measured 100k/1M result projection remains an open scale gate.

Mixed local/archive F5 remains dependent on a bound local source read and owned staging/publication in the stream
executor. Its current path opener and cleanup do not honor `ExpectedSources` the way the qualified local F5 executor
does. Combining roots into that executor would weaken the existing local review. The provider-mixed route therefore
remains closed until it can preserve ordered roots and the same mutation/recovery contract.

Updated retained WSL check build (2 December 2026). Source commit
`e404d6dc43f68d1c1bd3425447812600a3c9174e` published a directly runnable Linux x64 ELF at
`.tmp/human-check/builds/e404d6dc/filecat-tui-linux-x64/filecat-tui`. The ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; the terminal assembly SHA-256 is
`80d03c55b77d81e604eaae46b21c05aa204e686232571f67846f2ecb720a9f3c`. `--version` named the full source
commit. A disposable WSL PTY passed bare launch/F10 and exact copy, Trash, Undo, typed permanent delete,
keyboard-mode reset and alternate-screen exit. After that verification the preceding `5614dd77` directory was
removed. This is the only retained runnable WSL check build.

Real SSH/SFTP and destination admission checkpoint (2 December 2026). The terminal now accepts
`sftp+agent://user@host/absolute/path` for a session using an already loaded SSH agent. A private WSL agent carrying
the owner's existing test key connected to the Mac at `192.168.0.199` after an independent ED25519 fingerprint
check. The test used only `/private/tmp/filecat-tui-sftp.dPAl5K` in the `benny` account. Under a real 80×24 PTY,
the terminal copied `A\0a` from Mac to WSL, copied `B\0b` within the server while retaining its source, moved
`C\0c` within the server, and left both source and destination bytes unchanged when an occupied server move failed.
The accepted copy and move had Completed journals; the occupied move had a Failed journal. A browsable alias to the
target folder was refused during review, before job submission, with no new journal or target write. The ordinary
server-target check now shares the job executor's no-follow directory walk. A first PTY attempt sent F8 while this
asynchronous check was pending and did not submit; the corrected script waits for the visible Start cue and the full
sequence passed. The focused WSL terminal remote/Help tests passed 55/55; shared SFTP job/provider tests passed
56 with five opt-in skips; Windows desktop SFTP connection/native-edit/destination tests passed 20 with one skip.

The retained self-contained WSL human-check build is now from source commit
`3029686de2a67ed70ea1744aa7aacace3a6e3546` at
`.tmp/human-check/builds/3029686d/filecat-tui-linux-x64/filecat-tui`. Its ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; its terminal assembly SHA-256 is
`d169d6365610da67a22dc59593022157386e602d423a4ffae00ea60046bdde6b`. `--version` reported the exact
source commit. The real Mac SFTP sequence and a separate disposable WSL PTY test of exact local copy, Trash, Undo,
typed permanent delete, completed journal, keyboard restoration and alternate-screen exit passed on this ELF.
The previous `750881e5` Linux build was then removed, leaving one WSL build plus separate Mac and Windows artifacts.
The build is a human-check candidate, not an installed release row. Multiple full terminal-suite runs still fail
different timing-sensitive tests under load, despite the focused test groups passing. The full-suite gate is open;
installed-package, mixed-version live-device and Linux archive-worker confinement gates are also open.

Terminal completion and refresh checkpoint (2 December 2026). A full 233-case terminal run exposed two distinct
owner-loop timing gaps. `HasActiveWork` could turn false after a job reached its terminal state but before its
`JobFinished` update followed moved result references and refreshed the affected panels; exit-when-idle now also
waits for registered origins and queued completions. A second full run found that the new Pack review omitted the
normal deferred panel-refresh policy, so a watcher could expire its frozen selection mid-review. Pack now holds
automatic panel refreshes until it closes; the reviewed source and destination still revalidate before a write.
The Find move test waits for the refreshed result row before checking focus, and the archive tests wait for explicit
Ctrl+R listings rather than treating an idle job queue as a settled listing. Three focused formerly failing cases
passed 3/3. The subsequent complete WSL terminal project passed 231 tests with two opt-in skips and no failures.
The broader repository suites and installed release gates remain open.

Pack review admission cue (2 December 2026). The archive-new review now uses one current-panel predicate for both
the Enter handler and rendering. While its worker check is pending, the format is unavailable, or either captured
panel has changed, the footer says `Pack unavailable`; `Enter Pack` appears only when the exact captured review can
be submitted. The four focused Pack review cases passed 4/4 under WSL. This change followed the full terminal run
above; the next retained ELF will include it.

Updated retained WSL check build (2 December 2026). Commit `d5499d5585e0877b7b3044e94b5ae59835e43f33`
published `.tmp/human-check/builds/d5499d55/filecat-tui-linux-x64/filecat-tui` as a directly runnable ELF.
`--version` named that full commit; the ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927` and the terminal assembly SHA-256 is
`ddc4720f58796ccc5a94ea1b4a351f00944fa04a16e952a3eca65122b1a75340`. The isolated real Mac SFTP PTY
sequence passed download, server copy/move, occupied-name and linked-target refusals, exact filesystem bytes,
journal/no-journal checks and clean exit on this build. A concurrent local PTY attempt restored a trashed file,
then asked to permanently delete another item before Undo had released its mutation lease; the terminal correctly
refused the overlapping write and preserved the folder. The harness now waits for Undo's Completed owner update.
Its rerun passed exact local copy, Trash, Undo, typed permanent delete, visible Undo completion, keyboard restoration and
alternate-screen exit. Only then was `3029686d` removed. The root and packaged human-check guides point to
`d5499d55`, the sole retained WSL build. This is still a private check build, not a clean installed release row.

Real FTP/FTPS terminal checkpoint (2 December 2026). The existing `TestFtpServer` dependency was installed only
under ignored worktree test directories: pyftpdlib 2.2.0, pyOpenSSL 26.5.1, and its declared Python 3.12
`pyasyncore`/`pyasynchat` modules. No system Python packages or network service were changed. The real FTPS pin
test initially refused to remember a certificate because its test state directory was not mode 0700; that is the
intended trust-store guard. The fixture now creates its state directory privately on Unix. The three real
FTP/FTPS consent, pinned/changed certificate and trust-once provider tests then passed 3/3. Four real upload,
download and partial-move provider job cases passed 4/4, covering plain FTP, explicit FTPS and implicit FTPS.

The reproducible `eng/TerminalHostComparison/pty-ftp.py` harness starts an owned pyftpdlib server on loopback with
disposable files and drives the retained `d5499d55` ELF through a real 80×24 WSL PTY. Both `ftp` and `ftpes` modes
passed typed location entry, `PLAIN` consent for FTP or an independently computed certificate fingerprint for FTPS,
a masked password, a reviewed local-to-server F5 upload, a reviewed server-to-local F5 download, exact `A\0a` bytes
at both destinations, two Completed transfer journals and exit 0. The Python import path needs pyte, pyftpdlib,
pyOpenSSL and, on Python 3.12, pyasyncore/pyasynchat. The private command used this worktree's test module path;
`python3 eng/TerminalHostComparison/pty-ftp.py <human-check-filecat-tui> ftp` and the same command with `ftpes`
rerun it in a Python environment with those modules installed. Disconnect/recovery and installed-artifact protocol
gates remain open.

Real FTP/FTPS dropped-connection checkpoint (2 December 2026). With the same owned loopback server and a partial
8 MiB upload, six provider job cases passed 6/6: for FTP, explicit FTPS and implicit FTPS, both Cancel and Skip after
the connection dropped kept the source hash unchanged, left no published destination and retained the unpublished
server stage with a recorded issue. Three reconnect/Retry cases passed 3/3: each server restarted on its original
port, a 2 MiB move resumed to a complete destination with the original hash, removed its local source only after
publication, and left no stage. These are shared provider/job-engine receipts; terminal Operations decisions during
a live transport loss, clean installed artifacts and the full release recovery matrix remain open.

Admission and listing settlement checkpoint (2 December 2026). A failed `JobAdded` observer after the terminal
registered an F5 origin used to leave `HasActiveWork` true forever because submission rollback emits no `JobFinished`.
`JobManager` now sends an explicit `JobAdmissionRolledBack` notification; the terminal drops its origin and result
reference ownership on the owner loop. A private Linux regression injected the failure, checked unchanged `A\0a`
source bytes, no target and no journal, then removed the failing observer and completed the same reviewed F5 with
matching destination bytes and a Completed journal. The corresponding Core ownership test passed.

Two loaded terminal runs then exposed archive reviews that could capture a local listing between a partial refresh
swap and its completion, or between completion and an already requested follow-up refresh. `ListingModel.IsRefreshing`
now stays true through both phases and sends a final settled-state notification to consumers waiting to open a
review. An existing partial-refresh test now asserts that the listing remains unsettled after its early row swap;
the new test checks the queued-follow-up gap. The complete WSL terminal project passed 232 with two opt-in skips;
Core listing tests passed 30/30 and job-retirement tests passed 30/30. Desktop transfer destination tests passed
17/17 and workspace transfer tests passed 10 with one environment-gated skip. At that checkpoint, the retained
WSL human-check ELF was `d5499d55`. Release gates above remain
open, including installed artifacts, mixed-version live-device interlock and Linux archive-worker confinement.

Updated retained WSL human-check build (2 December 2026). Source commit
`1ff785bf02e160da0daf336ac7d4a9d88dfed768` was published self-contained for `linux-x64` at
`.tmp/human-check/builds/1ff785bf/filecat-tui-linux-x64/filecat-tui`. WSL Git cannot resolve this Windows
worktree's `.git` pointer; the first publish inherited a stale main-checkout source revision and was replaced
before use with an explicit informational version. `--version` now reports the exact worktree source commit.
The ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`;
`FileCat.Terminal.dll` SHA-256 is `c91e829055ad2bfde9e348abcd2b57b557e6d40470294bf671ab7348c3ad2279`.
An isolated WSL PTY passed direct no-flag startup and F10 exit. A second 80×24 PTY passed exact `A\0a` local F5
copy, Trash, Undo, typed permanent folder deletion, exit 0, keyboard mode reset and alternate-screen restoration.
The root and packaged human-check guides point to this build. After those checks, the prior `d5499d55` WSL build
was removed; macOS and Windows test artifacts remain separate. This still does not satisfy clean-install or
mixed-version release gates.

Terminal local file comparison checkpoint (3 December 2026). Commit
`7a487ad11a58d3112b764b8b35fa288a9d613498` connects the shared Compare files command to a read-only
terminal screen. Plain I avoids the Ctrl+I/Tab ambiguity in traditional SSH and tmux terminals. The screen selects two marked
ordinary local files or a focused file and a namesake in the other panel, shows their full paths on P, compares
bytes exactly through held no-follow descriptors and Core's binary diff, and offers bounded text hunks with line
endings and a labelled heuristic/incomplete result. Tab switches text and hex; Esc cancels or closes. It checks
listed metadata before opening and held revisions and names again after reading. Remote and archive file comparison
still need a provider-aware read-only path; the local screen tells users to copy such files locally first.

WSL Ubuntu 24.04 focused comparison tests passed 2/2; the full terminal project passed 234 with two opt-in skips,
zero failures and zero warnings. A prior full run failed its own new namesake test because it pressed I before the
other panel had finished listing; that test now waits for both names. An earlier loaded run failed a working-set F5
test that passed in isolation and in the final full run. `eng/TerminalHostComparison/pty-file-diff.py` drove the
committed human-check ELF in a real 100×30 WSL PTY: text and line-ending hunks, changed lines, exact hex, both
paths, return to panels, exit 0, terminal-mode restoration, unchanged file bytes and no job journal all passed.
Bare no-flag startup/F10 passed separately. The retained self-contained WSL build is now
`.tmp/human-check/builds/7a487ad1/filecat-tui-linux-x64/filecat-tui`, with full source commit in `--version`.
The ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`, terminal DLL
SHA-256 `5025cc6dbb3427f1757599461a0e3a4e7a47be9aed6b9cf522b9d006b04b79f8`, and repacked tarball
SHA-256 `60269eeece2d52a2b4b20bb3c1ead71344fa9238239a8471cdb816221c02bd8b`. After validation the old
`1ff785bf` WSL build was removed; Mac and Windows artifact directories remain. This is a private human-check build,
not an installed release row. Installed-package, mixed-version live-device, Linux archive-worker confinement and
provider file comparison gates remain open.

Connected-server file comparison checkpoint (3 December 2026). Commit
`9b34a9c16a00100e7626cad4460d37103c9ec69c` extends I to an ordinary file from a connected SFTP, FTP or
FTPS panel paired with a local or same-server file. The provider opens content off the terminal loop; its opened
revision must match the listed size/time, and a final revision check runs after exact byte and optional text
comparison. Local files still use held no-follow descriptors. Archive members remain gated because their progressive
content has no revision and reopening an archive by member name could silently select a replacement catalog.
The focused WSL fake-server comparison group passed 3/3, including unchanged bytes and journals and refusal of a
server file changed since listing. The complete terminal suite has not been consistently green under load: the first
237-case run failed one archive-add test that passed alone; a diagnostic rerun passed that test but failed one
working-set F6 test after an asynchronous SSH host-key prompt appeared before its final row assertion. Each run
passed 234, skipped two opt-in cases and failed one. The loaded-suite timing/prompt issue remains an open test gate.

The self-contained WSL human-check build now comes from `9b34a9c16a00100e7626cad4460d37103c9ec69c` at
`.tmp/human-check/builds/9b34a9c1/filecat-tui-linux-x64/filecat-tui`. `--version` names that exact commit;
the ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`, terminal DLL
SHA-256 `864c33d2c929a11ebe43ec941c31e4c446241e037d48857ab658436526ec3b6c`, and repacked tarball SHA-256
`923492edefb73c0c03819f8bcf0d77d5411cee237447de8014dde5847991f33b`. Bare no-flag F10 startup and the
13-check local file-diff PTY run passed when run separately. Running them simultaneously first caused FileCat's
account guard to refuse the second process, its intended behavior. The root and packaged guides now name the new
build. After the sequential PTY pass, the older `7a487ad1` WSL build was removed. It is the only retained WSL
build; separate Mac and Windows artifact directories remain.

Prompt retirement and archive admission checkpoint (3 December 2026). Commit
`9404f6db7db7985d793449c243990e67a647b3f2` counts pending remote trust/secret questions as active
terminal work, posts owner-loop settlement after an answer, and cancels those questions when the foreground PTY is
lost. The focused interaction cases passed 3/3 and a lost-PTY fake-server question drained without a journal or
server change. The archive-add review now defers F12 during submission until the exact job is registered; on
refusal it keeps the error on the review screen. Preparing, submitting and failed screens have distinct key cues.
This addresses a loaded test where F12 displayed only old Operations jobs before admission. The affected native
archive-add workflow passed in isolation after the cue change. The complete WSL terminal project then passed 236,
with two opt-in skips, zero failures and zero warnings. Desktop/Core contracts did not change in this checkpoint.

The only retained runnable WSL build is now
`.tmp/human-check/builds/9404f6db/filecat-tui-linux-x64/filecat-tui` from that full source commit. The ELF
SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`, terminal DLL SHA-256
`4ac276a41029c62d2a6dece17a8f9e535f1af75e0d93840e1797767bd075f36c`, and guide-bearing tarball
SHA-256 `614f921f235bd785843c9c43a5a292d6cab49953270fefb7c6effd55c179cdf3`.
The 13-check local file-diff PTY run and separate bare no-flag F10 startup passed sequentially. The root and
packaged guides point to this build, and the previous `9b34a9c1` WSL build was removed after verification.
Mac and Windows test artifacts remain separate. This still does not satisfy clean-install, mixed-version
live-device, or Linux archive-worker confinement gates.

Package 4 local hex checkpoint (3 December 2026). Commit
`2b7a1424b6e423a4338176e2237d5e398e60c376` adds X from an ordinary local-file panel to a fixed-length
hex patch editor. It reuses the desktop's protected file, 8 MiB overlay and durable range journal: E reviews up
to eight original/replacement bytes before staging, U/Y undo and redo, S reviews an in-place save, and A freezes
the create-new destination for a scrollable full-path review. The in-place screen discloses non-atomic writes and
the Linux/macOS concurrent-writer limitation. An interrupted save for the focused file is inspected and offers
Finish or Roll back; a blocked journal stays in place. The shared page reader now invalidates its cache after a
rollback whose overlay revision does not change, also correcting the desktop editor's display. The test fixture
for desktop journal provenance now creates a private Linux state folder, matching the recovery claim requirement.
Commit `2e291ed7326abbd5a02de63da38b35113d7e271f` updates the compat host's locked graph.

On WSL Ubuntu 24.04, seven focused terminal tests passed: stage/undo/redo/discard, reviewed save, source-byte and
name substitution refusals, create-new Save As, and injected interruption followed by both Finish and Roll back.
They checked actual file bytes, the post-recovery screen, and journal removal. The full terminal project passed
242 with two opt-in skips after the working-set test waited for its visible Start cue. The desktop platform hex
engine/provenance group passed 11 with 18 OS/EFS skips, and the Avalonia Posix/smoke hex group passed 4/4.
`eng/TerminalHostComparison/pty-hex-edit.py` passed 16 real 100×30 PTY checks on the committed self-contained
ELF, including staged versus disk bytes, save reviews, create-new copy, clean exit and mode restoration. The
separate `pty-bare-exit.py` confirmed no-flag WSL startup and F10 exit. No visible user terminal was opened.

The retained runnable WSL build is
`.tmp/human-check/builds/2e291ed7/filecat-tui-linux-x64/filecat-tui` from the full source commit above.
The ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`, terminal DLL
SHA-256 `8da96f6f21378878c9d4cdab3857ea02a480ec0b60d61c66904989d164d5efe7`, and guide-bearing tarball
SHA-256 `98c97ce724dc20fab09624648c8685ee33d282e4e55450db6bc23abe641f5708`. Only after the PTY pass was
the former `9404f6db` WSL build removed; Mac and Windows test artifacts remain separate. The terminal's reuse
of `FileCat.Platform.Windows` adds WebView2 and System.Management to its locked closure and about 4.0 MB to this
Linux payload; splitting a narrow hex assembly or qualifying these extra assets is open before release. Package 4
hex is still partial: journals for files that cannot be selected in a panel need an independent recovery list, and
the Linux/macOS/Windows installed-artifact and filesystem qualification gates remain open. Mixed-version live-device
interlock and Linux archive-worker confinement remain release gates.

Independent hex recovery and retained build (3 December 2026). Commit
`3350197b906de6d934b70299dbe9327388a75060` adds Y from the panels or
Operations to inspect interrupted hex-save journals without selecting their
target file. The list retains a journal when the target is missing and disables
Finish/Roll back; a valid journal is revalidated under the direct-mutation
claim before recovery retires it. Two new filesystem tests passed, and the full
WSL terminal project passed 245 with two opt-in skips and no failures. The
committed ELF passed 18 checks in the 100×30 hex PTY script, including opening
the empty recovery list without a selected file, correct file bytes, clean
exit, mode restoration and no orphan journal. A separate no-flag F10 PTY run
passed. The retained WSL human-check build is now
`.tmp/human-check/builds/3350197b/filecat-tui-linux-x64/filecat-tui`.
Its `--version` names the full source commit. The ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `3a48acdb6c8b1633aa7bd5ae280a49226e563317309063b9c86d494b7542bf22`,
and guide-bearing tarball SHA-256
`06d8c0df84baeade992a984f9d2d29de4b474f0a7a0ccd48429443096ca0b9e0`.
After the PTY pass the former `2e291ed7` WSL build was removed; separate Mac
and Windows artifact directories remain. The terminal reference graph and
the installed-artifact, mixed-version live-device, Linux archive-worker
confinement, and provider/archive comparison gates remain open.

Outer archive file comparison checkpoint (3 December 2026). I can now compare
one ordinary member of an outer ZIP or read-only TAR/7z/RAR archive with a local,
server or second archive file. A shown member carries its archive index's opened
source identity and change token in memory; the comparison checks that evidence
and re-enumerates the selected occurrence before opening content and after all
bytes, text hunks and hex samples have been read. Progressive archive members
have no content revision, so the outer source evidence and listed length are
required instead. Members above 64 MiB or from nested archives still ask for
local extraction. A missing native change token or identity refuses this path.
The provider selection contract also checks these captured archive values when
available; job persistence does not treat them as authority. Focused terminal
ZIP and TAR comparisons and same-member-metadata archive replacements passed
4/4 with unchanged comparison inputs and no job journal. The complete terminal
project passed 249 with two opt-in skips after the hex fixture waited for a
settled listing. Core archive revision and transfer revalidation cases passed
106 with five environment skips; desktop archive caller regressions passed
20/20. These are WSL source-tree tests. A committed ELF PTY and clean installed
artifacts have not yet qualified this new comparison route.

Committed archive comparison PTY and human check (3 December 2026). The
reproducible `eng/TerminalHostComparison/pty-archive-diff.py` drove the
self-contained `29bd111724bee43895f642467fc1c1cd64f053f5` ELF through two
separate 100×30 WSL PTYs. ZIP and TAR each passed 12 checks: member selection,
text and exact hex difference, both complete paths, return to panels, exit 0,
keyboard and alternate-screen restoration, unchanged archive/local bytes and
no job journal. The separate no-flag F10 PTY passed. The retained runnable WSL
build is `.tmp/human-check/builds/29bd1117/filecat-tui-linux-x64/filecat-tui`;
its `--version` names that source commit. The ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `c906829d76ca21dd50af693383fb1a1b1fd9bdd0abc00638e43c5a55d3db42d8`,
and guide-bearing tarball SHA-256
`82d7ddf88e2b3354dd202eded63ffd2b09d544b64676c5f4137b25006045b86c`.
The root and packaged guides name this build. The previous `3350197b` WSL
build was removed after verification; Mac and Windows artifact directories are
separate. Clean installed artifacts and the machine release gates remain open.

Hex review interaction follow-up (3 December 2026). A loaded terminal run
exposed an Enter press while a protected file's first byte page was still
loading. The editor now keeps that one requested value, opens the original and
replacement review when the page arrives, and clears the request if the input
changes or the person leaves. It never stages the bytes without the next
explicit Enter. The selected byte is emphasized in both the hex and ASCII
columns using the existing theme tones. Independent recovery shows a verified
Finish/Roll back outcome on its own row, with the rescan count below it, so
the success and empty-list messages both fit at 80 columns. Focused hex tests
passed 9/9; the complete WSL terminal project passed 249 with two opt-in skips.
The preceding human-check ELF does not contain this follow-up yet.

Updated WSL human-check ELF (3 December 2026). Source commit
`6579a2b53416aa10a7519684aa244e751655501b` was published self-contained
at `.tmp/human-check/builds/6579a2b5/filecat-tui-linux-x64/filecat-tui`.
Its direct no-flag F10 startup passed. The committed ELF passed the 18-check
hex edit/recovery PTY and both 12-check ZIP/TAR comparison PTYs sequentially,
including actual bytes, review paths, journals, exit and terminal restoration.
`--version` names that exact full commit. The ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `534cb222e1bd36ba9b448738808e422218d9db58767a40667704143d2dc1282d`,
and guide-bearing tarball SHA-256
`06aadffdd2838c1a5f1c6c8dcddcc4742e6b53a735c0261958761a5e95c7e160`.
The root and packaged guides name this build. Only after the PTY pass was the
older `29bd1117` WSL build removed; separate Mac and Windows artifact
directories remain. It is a private check build, not a clean installed release.

Image-based undelete implementation checkpoint (3 December 2026). A focused
raw/fixed-VHD image can be scanned with R into a new tab; the recovery provider
lists volumes and NTFS/FAT/exFAT deleted items without opening a device.
Enter on a file and F3 on a folder show its full surviving evidence, including
uncertain names and explicit zero-fill behavior for partial data. F3 reads
available file content; F5 reuses the reviewed stream transfer and its
destination-folder binding, conflict policy, stage, journal and Operations
outcomes. The selected rows now carry a non-persisted image identity and
change token. The provider rechecks both, the exact occurrence and metadata
before submission and again in the executor; a content open refuses a
different image. The shared copier now asks providers for a child location
from the selected item, preserving occurrence ordinals in deleted folders.
The terminal refuses live-device locations before registration/admission;
the mixed-version machine guard remains a release gate for that later route.

Four focused WSL terminal image fixtures passed: exact deleted file bytes and
read-only F3, reviewed source/destination and completed journal, existing-name
Skip with unchanged output and issue outcome, cancellation before submission,
image replacement after review refused with zero output and a Failed journal,
and a deleted folder's two exact descendant files. The full terminal project
passed 253 with two opt-in skips. Core image/recovery/job regressions passed
71 with five environment skips. Windows desktop archive and recovery UI
regressions passed 27/27 after a Windows-specific restore; the same worktree's
NuGet assets were then restored for WSL. The reproducible
`eng/TerminalHostComparison/pty-image-recovery.py` is ready for the next
committed self-contained WSL build. This is a Package 6 disk-image slice,
not qualification of live devices or the full native/visual package.

Committed image-recovery PTY and latest WSL human check (3 December 2026).
The host lockfiles were updated in `d48b78e852e5c50ca0aad1e0c97d4c77c1919485`
after a locked publish caught the new Recovery project reference. Its
self-contained ELF then passed all 16 checks in the private 100×30 image
recovery PTY: scan, exact item and evidence, read-only F3, reviewed F5,
cancel without a journal, exact output bytes, Completed journal, unchanged
source image, visible Operations outcome, exit 0 and terminal-mode restoration.
The same ELF passed the 18-check hex PTY, both 12-check ZIP/TAR comparison PTYs
and no-flag F10 startup. `--version` names that exact full source commit.
The retained runnable WSL build and updated root/packaged guide are at
`.tmp/human-check/builds/d48b78e8/filecat-tui-linux-x64/`. ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `7ae13c8383683085d3de9a9bd86cf8072b465230fc0f87e54bce868c3233521a`,
and guide-bearing tarball SHA-256
`1fd4a060f0d344b5f53cb58706b0d9381da26ace7aa5664053c0405883bf0b58`.
After the pass the superseded `6579a2b5` runnable WSL build was removed.
The separate Mac and Windows artifact directories were not removed. Only
this latest runnable WSL build remains. Installed release and machine gates
are still open.

Hex Save As destination binding (3 December 2026). The terminal now captures
the existing destination directory on a worker before enabling Enter on its
Save As review. On Linux ext4, publication pins that exact reviewed directory,
writes edited bytes into an unnamed file, copies the source origin xattr through
held file descriptors, verifies the source and destination again, and claims
the new name without replacement. A replaced directory or late competing name
is refused with zero writes to the replacement or competing file. WSL terminal
tests passed 255 with two opt-in skips; the five held-directory Core tests
passed. Windows hex adapter regressions passed 14 with five environment skips.
The focused terminal fixtures inspected output bytes, unchanged source, origin
mark, empty failed destinations and absence of job journals.

Committed hex Save As human check (3 December 2026). Source commit
`6bf8d4b61811acb2d7a7c184bf3aed4a4ee0810d` was published as the private
self-contained Linux x64 build in `.tmp/human-check/builds/6bf8d4b6/`.
Its direct no-flag F10 test passed; the committed ELF passed 18/18 hex,
16/16 disk-image recovery and 12/12 each ZIP/TAR comparison checks in
separate private WSL PTYs. `--version` names that exact source commit.
The ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `83d072667a680bbc9acd1a0f5d2978a1768892aaa4f1aed0db1322e0bd873c85`,
and guide-bearing tarball SHA-256
`bf1d90ae0425f74a50234bd8310dd001e476582a79a6d199a32351b921094042`.
The root and packaged guides name this build. Clean installed release and
machine-level gates remain open. After verification the older `d48b78e8`
runnable WSL build was removed; only `6bf8d4b6` remains beside separate Mac
and Windows artifact directories.

Desktop hex output review follow-up (3 December 2026). The shared
`HexOutputReview.Prepare` now captures the Linux destination directory before
the desktop confirmation, so desktop Save As and patch export use the same
held ext4 parent and no-replace unnamed publication as the terminal. Real WSL
fixtures replaced the reviewed parent before each action; neither the new
parent nor the moved original received an output. A successful patch fixture
read back its exact original/replacement range and found one final file with
no temporary sibling. The Linux desktop POSIX hex tests passed 2/2, terminal
hex tests 11/11, and Windows adapter hex regressions passed 14 with eight
environment skips.

Latest WSL human-check build (3 December 2026). Source commit
`1393048713d90dae2aaae3daea0d0ae7f43500db` was published self-contained
at `.tmp/human-check/builds/13930487/filecat-tui-linux-x64/`. The private
PTY checks passed: 18/18 hex edit and recovery, 16/16 disk-image recovery,
12/12 ZIP comparison, 12/12 TAR comparison, and no-option F10 startup/exit.
`--version` names that exact full commit. The ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `eb8b3b75183cc6463e185003eefc4817fad37d7aff5000ddffef83c533d5b4f5`,
and guide-bearing tarball SHA-256
`0cb131b43e9c4e21dd9d413ec5e1424339f34dab5792c8702c4067583ceefe60`.
The root and packaged guides match byte for byte. The previous `6bf8d4b6`
runnable WSL build was removed only after the new pass. Only `13930487`
remains beside separate Mac and Windows artifact directories. This is a
private check build; clean installed release and machine gates stay open.

Origin mark publication follow-up (3 December 2026). Linux hex Save As now
refuses publication when an origin xattr is present but cannot be carried to
the unnamed output stage. A real ext4 fixture set an unusable origin value,
attempted the edited copy, and found no output or stage and unchanged source
bytes. The four Linux desktop adapter output fixtures and eleven terminal hex
fixtures passed. On platforms that can still return `HexOriginMark.Lost`, the
terminal now states that outcome explicitly after a copy.

Latest origin-mark human check (3 December 2026). Source commit
`fd3ffbda768fe5cf850900de23e8fcf6122f359f` was published self-contained
at `.tmp/human-check/builds/fd3ffbda/filecat-tui-linux-x64/`. The private
hex PTY passed 18/18 and the direct no-option F10 PTY passed 2/2; the other
image/archive PTYs had passed on the immediately preceding `13930487` build
before this hex-only change. The new executable's `--version` names that
source commit. ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256 `a3eb74199e052140a34f78c607f93a7629e19185450ab10e5d17cc2cffd21068`,
and matching-guide tarball SHA-256
`a85e71eb8a5bf8427e5561c8f46b9029760519bdb63088f88714aba28431cdff`.
Only after those checks was the superseded `13930487` runnable WSL directory
removed. Separate Mac and Windows artifact directories remain.

Current-source private SSH F5 retest (3 December 2026). A separate
`FileCat.Terminal.PrivateHost` from branch commit
`62f3e856fb5d90ad30861dfc7bcc95c3c2f68c11` ran under disposable loopback
OpenSSH PTYs at 80×24. Eight cases passed: ordinary F5 byte/hash and Completed
journal, Escape before submission with no journal, a replaced source refused
with Failed outcome and empty destination, a replaced destination during the
conflict question preserved the sentinel and old file with zero committed
records, Keep Both retained OLD and created exact incoming bytes under the
new name, running cancellation ended Canceled without a committed record, a
killed decision retained an interrupted journal without an end record and
was inspected on restart, and a queued destination swap refused its write.
The recorded process/SSH exits, destination hashes, journal records and VT
screens are under `.tmp/pty-copy-current/evidence/` in this worktree. The
fixture's pending-decision assertion was updated to the present singular UI
footer. The test-only private host is removed after this run; the retained
human-check build remains the single runnable WSL build.

Failed Operations status and refreshed WSL check build (3 December 2026). A
failed job with zero committed roots previously drew `Accounted 99%` because
the running progress estimator correctly caps its fraction below one. The
Operations row now says `Failed · D details; check committed roots above`, or
directs an interrupted job to its recovery review, while successful jobs keep
their completed progress bar. A real changed-source image-recovery fixture
asserted the failed screen, unchanged source, absent output and Failed journal;
a paced local F5 fixture still reached `Accounted 100%` with matching bytes
and a Completed journal. Both focused WSL tests passed 2/2. Source commit
`04a63284897237e6edfaec93eff110815e75293e` was published to the one
retained runnable WSL human-check directory,
`.tmp/human-check/builds/04a63284/filecat-tui-linux-x64/`. A disposable
80×24 PTY passed reviewed F5 bytes, Trash, Undo, typed permanent delete,
journal outcome, keyboard-mode restoration and alternate-screen exit; a
separate no-flag PTY reached panels and exited with F10. `--version` names
the exact commit. ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
terminal DLL SHA-256
`81280e26ba5f0d3ec9197c7492751381447885c777079e410dc733b164bd00a3`,
and matching-guide tarball SHA-256
`67c5db434d35edee7814dd38eeb505fd9beedaccb3605b9c52d68400edee40b6`.
Only after these passes was the superseded `fd3ffbda` runnable WSL directory
removed. Separate Mac and Windows artifact directories remain. This is a
private check build; clean installed release and machine gates stay open.

Batch archive origin binding (3 December 2026). The shared stream executor
now reads the origin mark separately for each selected archive/server root and
carries it through that root's descendants. An origin read error fails
that root with an issue before its output is opened. Previously the first
root's mark was reused for every root, including unmarked archives. A real
Linux xattr Core fixture extracted three ZIP members from differently marked,
unmarked and differently marked archives and checked exact bytes and per-file
marks. It passed with the existing single-ZIP origin fixture (2/2). The
terminal's two-archive working-set F5 fixture checked complete path review,
conflict Skip, OLD bytes kept, the TAR member's own origin on the new output,
unchanged archive bytes and a CompletedWithIssues journal (1/1). Selected
desktop archive-member and destination-validation regressions passed 35/35 in
WSL. Windows restore for that desktop project lacked the Avalonia 12.1.4
package; the same tests restored and passed from WSL's cache. This does not
open mixed local/archive F5: its stream source opener and staging publication
still need the held local contract.

The refreshed private WSL check ELF comes from source commit
`1300da79a1c24870651b1cbffd034826b2bfc2f2` at
`.tmp/human-check/builds/1300da79/filecat-tui-linux-x64/filecat-tui`.
A no-flag 80×24 PTY reached panels and exited with F10. A separate PTY
passed exact F5 bytes, Trash, Undo, typed permanent delete, journal outcome,
keyboard-mode restoration and alternate-screen exit. An initial parallel
smoke attempt was refused by the expected account-wide guard; the successful
workflow ran alone, and its aborted disposable fixture was removed. The
ELF SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Terminal DLL SHA-256
`17fec32081ca93b6fad3f5123523cd9bf8d89d155d95a711d6944a227e37de50`,
Core DLL SHA-256
`ddccfb7671650b620dee9e0b70ae44db2447bcac626e897d06a1762bf9d17555`,
and matching-guide tarball SHA-256
`5a82fcc7ab30c6e27fe0d577b7c0a06a4b042fc9a13aaf5a42f2c4437e4c5ff8`.
`--version` names that exact commit. The previous `04a63284` runnable WSL
build was removed after the passing checks; separate Mac and Windows artifact
directories remain. Clean installed release and machine gates stay open.

Mixed local/archive F5 qualification (3 December 2026). Commit
`a5e276c28` added a Linux held local content source: the opened regular-file
identity, mount, size and time must match the reviewed local root, and its
path must still name that inode during reads and before publication. Commit
`d0cd26c563c9be09a9907281b9e51c698fac5ebc` limited the terminal route
to flat ordinary files from local paths and archives into an existing reviewed
Linux folder. The shared stream executor uses an unnamed `O_TMPFILE` under a
held destination parent, journals the anonymous receipt, verifies through
the held file, and publishes with no-replace or guarded ext4 replacement.
The six WSL Core fixtures passed: same-size/time queued source substitution
refused, exact mixed bytes/origin xattrs with read-back, Skip kept OLD and
copied the archive peer, Replace published the new bytes and moved the exact
old file into private Trash, destination-folder substitution during staging
published into neither folder, and cancellation discarded the unnamed stage.
The terminal working-set suite passed 18/18 with F3 source/destination paths,
no journal before approval, exact bytes and a Completed journal. Selected
desktop archive-member and destination-validation regressions passed 35/35.

Unix key and current human-check follow-up (3 December 2026). Commit
`407470020bfa7d0253253cc321e991b61f90284d` added Alt+W collection for
legacy SSH/tmux input where Ctrl+Shift+W is not distinguishable from Ctrl+W;
the terminal working-set suite passed 18/18 again. The self-contained Linux
x64 check build at `.tmp/human-check/builds/40747002/filecat-tui-linux-x64/`
reports that exact revision. A disposable real WSL PTY delivered both CSI-u
Ctrl+Shift+W and legacy Alt+W, collected a ZIP member plus a local file,
showed each exact source and destination on the mixed F5 review, and copied
both byte streams correctly. A separate no-option PTY reached panels and
exited with F10. The executable SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Terminal DLL `168e96afdb747ef29d4b775ec8ddff7d86e57a53d827ca64afd8ccd77dde224e`,
Core DLL `900919003a6ceb54eeb01522e0b0154afcbdf94835fb75d730442c10acd7ec59`,
and check tarball `c24ad34d0ba168fda3c549c8fe691ee2ce15896857e856f54e6f3acc2fd13266`.
Only `40747002` remains as a runnable WSL build; separate Mac and Windows
artifacts were not removed. The mixed route refuses folders, nonflat mappings,
unreviewed or unsupported destinations, and unsupported Linux filesystems.
This is a private check build. Mixed-version live-device exclusion, Linux
archive-worker confinement, clean installs and final platform qualification
remain release gates; neither main sync nor publishing is done.

Windows console F4/Ctrl+O checkpoint (3 December 2026). Source commit
`c045717de251436e083f7188ef2217fca17b815f` allows the same foreground
handoff on Windows. VISUAL/EDITOR resolve an ordinary local `.exe` through an
absolute PATH entry or a quoted absolute path; quoted arguments are passed
separately, without a command shell. Ctrl+O uses an absolute checked ComSpec.
Only foreground console editors are defaults: a GUI launcher that exits before
save cannot safely delimit the retained private edit lease. The first private
ConPTY run showed that stopping Terminal.Gui could discard a scheduled owner
callback. FileCat still accepted keys after handoff but disk analysis and a
reviewed create stayed pending. Reattaching the screen now forces a fresh
owner-dispatch wake for queued work; a unit fixture also drops the old wake
and confirms that each item runs once. The repeated ConPTY run passed all
checks: exact F5 bytes and Completed journal, F3 search, PowerShell editor
changed only the focused test file, cmd.exe wrote only in the active folder,
FileCat resumed after each child, disk analysis completed after both handoffs,
reviewed F7 and typed permanent deletion completed, and F10 exited 0. No
desktop editor window or Recycle Bin operation was used. The complete WSL
terminal test project passed 257 with three skips; after the final Windows
command/help edit its focused handoff/dispatcher group passed three with one
Windows-only skip. The corresponding focused Windows unit group passed 2/2.
This is private Windows console evidence, not an installed/signed ZIP or a
Windows 11 VM qualification.

The refreshed self-contained WSL human-check build comes from that exact
commit at `.tmp/human-check/builds/c045717d/filecat-tui-linux-x64/filecat-tui`.
Its real local PTY passed 12 editor/shell checks including Ctrl+C child
handling and alternate-screen restoration, the mixed ZIP-member/local-file F5
probe checked both output byte streams, and a no-option 80x24 PTY reached
panels and exited with F10 (2/2). `--version` names the full commit. The ELF
SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Terminal DLL `76299b4f88a5b9d646921439b8899da52de9609899115ccc314ef54eb5220c29`,
Core DLL `b7d72cf9372ec4a91707d7ae59bca56b3ace504e90185ab483446a66af153209`,
and guide-bearing tarball
`c90ce383ab7c99601d5794dca0c573a44e98a515598d6528bd9ecd3638162abe`.
Only after those passes was the superseded `40747002` WSL runnable directory
removed. Separate Mac and Windows artifacts remain. Mixed-version live-device
exclusion, positive Linux archive-worker confinement, clean installed artifacts
and final platform qualification remain release gates; main sync/push is held.

Windows child-interrupt follow-up (3 December 2026). The ConPTY driver now
starts the same console-only editor a second time with a twelve-second wait.
It sent Ctrl+C through the pseudo console, saw the child hand control back to
the active FileCat panels within six seconds while FileCat stayed alive, then
passed the shell, disk analysis, reviewed create/delete and clean exit steps
again. The private fixture cleans its own files and never opens a desktop
editor window. This does not qualify an installed or signed Windows artifact.

Windows local F2 checkpoint (3 December 2026). The terminal now admits a
same-folder F2 review only when its Windows file adapter advertises a native
parent-bound move. Review captures the source folder identity as well as the
source entry and destination folder. At execution, the Windows adapter pins
both folder chains from their drive roots without following links, checks all
three identities, and renames the open source handle into the held destination
with no replacement. A changed source, changed folder, late target, network
path or cross-volume destination is refused without a path-based fallback.
Case-only rename is supported. For a reviewed Windows move, Replace and
moving the existing target aside refuse before touching it; Skip and Keep
Both for the incoming item use the shared conflict and journal contract.
Windows F6 is still gated because its cross-volume copy/delete and replacement
routes need separate object-bound qualification.

The focused Windows native/shared test group passed 11/11 outside sandbox
filesystem virtualization. It checked exact file/folder identities and bytes,
case-only spelling, substitute entries and folders, held parent names, a late
target, Completed Move journal, and all four conflict policies against disk.
The platform's portable adapter advertises no bound move and its Windows
review refused before submission. `LocalCopyDraftTests` passed 10 with five
Unix skips on Windows and 14 with one Windows skip in WSL. The Linux terminal
F2/F6 group passed 5/5 after the shared executor change. A private ConPTY
human-check build passed F5 and F3, then F2 typed an exact sibling name and
produced the exact original bytes, absent old name and second Completed job;
its disk analysis, reviewed create/delete and F10 also passed. The sandbox's
redirected Windows temp folder returned `ERROR_INVALID_HANDLE` for the native
rename and cannot provide Recycle Bin or junction tests; the same focused
native and ConPTY cases passed on the ordinary local filesystem without
opening a desktop window. This is a private Windows console check, not an
installed/signed artifact or final VM qualification.

The refreshed WSL human-check artifact comes from
`b92188c3d0030ed9fa7b8b897852b23b0d6a0e1a` at
`.tmp/human-check/builds/b92188c3/filecat-tui-linux-x64/filecat-tui`.
It uses the paired `FileCat.Terminal.CompatHost` and embeds that exact commit
in `--version`; a first prototype-host publish and a paired publish that
inherited `origin/main` as its version were discarded before delivery. The
final private PTY reached panels with no flags and exited on F10 (2/2). Its
longer disposable PTY run passed F5 exact bytes, Trash and undo, typed
permanent deletion, journal outcomes, F10, and terminal mode restoration.
The ELF SHA-256 is `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Terminal DLL `9c6183cec3c402b6859a3b142536b1f237aa33e14f830698f0509c5886f9ddc7`,
Core DLL `5d826a2045ffe3ca0f87d0ba4a5ea632cc64749bc066092191f8be7bedaa202a`,
and guide-bearing tarball
`6b63c61dbea9b5d95d8135d03e87ced874c488c4fe29347532514cb556984db1`.
Only after these passes was the superseded `c045717d` WSL runnable directory
removed. Separate Mac and Windows test artifacts remain.

Windows local F6 same-volume follow-up (3 December 2026). A Windows adapter
with the parent-bound move capability now admits an ordinary local F6 source
only when its destination is an existing, reviewed folder on the same volume.
The target must be directly in that folder, and a filtered move is refused
during review. The shared executor rechecks that a reviewed Windows move will
use a same-volume rename; if not, it reports failure before the path-based
copy/delete branch. The native rename then compares the actual volume serials
of its held source and destination parents. F2 retains its same-parent rule.
The Windows platform move group passed 13/13 on local files, including a
simulated cross-volume job that kept its source, created no destination and
never reached source deletion; cancellation after all identities were pinned
also kept the source. The desktop transfer-review class passed 10 with five
Unix skips on Windows and 14 with one Windows skip in WSL. Linux terminal
F2/F6 regressions passed 5/5. A private ConPTY run passed F5 exact bytes and
Completed journal, F3 search, same-folder F2 exact bytes and Completed journal,
then F6 exact bytes from left to right with the old name absent and a third
Completed journal. Disk analysis, reviewed F7 and typed deletion, and F10
still passed in that same disposable fixture. Cross-volume Windows F6,
replacement and moving an occupied destination aside remain unqualified;
this checkpoint does not clear clean-install or mixed-version release gates.

The sole current runnable WSL human-check build was refreshed from
`f3c8c4b07db1967de058ba55e55dbd9d830dfb1c` at
`.tmp/human-check/builds/f3c8c4b0/filecat-tui-linux-x64/filecat-tui`.
It is the paired host with that full source commit in `--version`. In a
private PTY, a no-flag 80x24 launch reached panels and F10 exited 0 (2/2);
the disposable full check passed F5 exact bytes, Trash, undo, typed permanent
deletion, journal outcomes, clean exit and terminal mode restoration. The
guide is beside the binary and inside the tarball. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Terminal DLL `ca3fae22e216db66a5d5d33cbd789ab3ec069bc472c2b07baadc3a4f5da6c6b2`,
Core DLL `437abe5c92277011d82ef3d5ba23000e84f59aa2d1a08a04de09ac78c63f8b00`,
and tarball `1048a43c90f8231e3678448201b65cc6fe756a1053ed02b22df284e3bbd55f37`.
After those checks, the older `b92188c3` WSL runnable directory was removed;
separate Mac and Windows test artifacts remain.

Windows reviewed F6 Replace checkpoint (3 December 2026). A conflicting
same-volume F6 move now uses the shared replacement journal and the Windows
adapter's handle-bound, no-replace move for publication. The adapter first
checks the reviewed target and destination folder through held handles, moves
the old target to its recorded recovery name, then publishes only if the
source entry and both reviewed parent identities still match. If publication
fails, it restores the old target by handle or reports the retained recovery
path as a partial outcome. An unreviewed desktop replacement keeps its
existing route. Cross-volume Windows F6 and moving an occupied destination
aside remain unqualified.

The focused native Windows group passed 12/12 on actual local files: exact
source identity and bytes, source substitution after target retirement,
destination folder substitution, late target collision, retained old bytes,
Completed and PartiallyApplied journal outcomes. The preexisting bound
replacement job group passed 9/9. Shared desktop `LocalCopyDraftTests` passed
10 with five Unix skips on Windows and 14 with one Windows skip in WSL; Linux
terminal move/rename regressions passed 5/5. A hidden ConPTY human-check run
passed F5 exact bytes, F2, F6 conflict review and `R Replace`, exact target
bytes, no source or backup left, Completed journal, navigation back to panels,
disk analysis, reviewed create/delete and F10. The ConPTY driver follows the
terminal's Operations > Enter decision path; its first attempt waited for a
decision on the panels, and its second attempt stayed in Operations after the
answer. The corrected full run passed. This is a private console test, not
an installed/signed Windows release gate. Mixed-version live-device exclusion,
positive Linux archive-worker confinement, clean installs and final platform
qualification remain open; main sync/push is held.

The sole current runnable WSL human-check build was refreshed from
`36a92013042612ddb29772db0225302c8c89413e` at
`.tmp/human-check/builds/36a92013/filecat-tui-linux-x64/filecat-tui`.
It is the paired Terminal.Gui 2.6.0 host and embeds that full source commit in
`--version`. In a private PTY, a no-flag 80x24 launch reached panels and F10
exited 0; a disposable full check passed F5 exact bytes, Trash, undo, typed
permanent deletion, journal outcomes, clean exit and terminal mode restoration.
The guide is beside the binary and inside the tarball. The tarball has explicit
Unix 0755 executable and 0644 guide modes. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `f888ca712d9256f892952f5db394290edbee5ca07d75b5a86ed44987cdd7f0d1`,
Terminal DLL `7d0606c0cf1178ad3e8bc4d4783feefbbc6d2c8b2ad34925d0a519299efd10c7`,
and tarball `55fd1cd1c05c74c2a948c495cd81a0af3548de6d4cf1602fc2844c92671a830a`.
Only after these checks was the superseded `f3c8c4b0` WSL runnable directory
removed. Separate Mac and Windows test artifacts remain.

Windows replacement decision follow-up (3 December 2026). The terminal
conflict review now says that a successful Windows Replace removes the old
file after publishing the incoming file and that Undo cannot restore the old
bytes; Operations identifies any retained recovery file. The warning uses the
terminal's warning tone and keeps Skip as the default. The Linux replacement
review and its retained-original wording stay as before. The Linux terminal
replacement regression passed 1/1. The hidden Windows ConPTY run again passed
the complete F5/F2/F6 conflict flow, and this time asserted the warning on the
decision screen before pressing `R`; exact bytes, journal and post-decision
navigation remained correct.

The single current runnable WSL human-check build now comes from
`e29934f6627f3c94652a72421b477a6a88ebc8a6` at
`.tmp/human-check/builds/e29934f6/filecat-tui-linux-x64/filecat-tui`.
It embeds that full commit in `--version`. The private no-flag 80x24 PTY
reached panels and exited 0 on F10; the full disposable PTY passed F5 exact
bytes, Trash, Undo, typed deletion, journal outcomes, terminal restoration and
clean exit. The guide is beside the binary and in a tarball with 0755 binary
and 0644 guide modes. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `b7d4e915db7f1b2627fac70b055be14759bb110db7a9dbe8cb6f0e87098fbe2a`,
Terminal DLL `ee905d68f31f02a2cff23444df9a785a1f5763de5876cfec970369489f41ba84`,
and tarball `66a5b7fb454918d1a19a67f02d6930dbdac63db594a97835af28651aaa9788fb`.
The superseded `36a92013` WSL runnable directory was removed only after
those checks. Mac and Windows artifact directories are distinct.

Plan dependency audit against the inspected `origin/main` at `15429b10f`
(3 December 2026). The cited original-checkout working-tree changes to
`LinuxArchiveCgroup.cs`, `LinuxArchiveIsolation.cs` and
`LinuxArchiveJobBackend.cs` are not on main: the three files on this branch
match those working-tree versions byte for byte via checkpoint `0684caea5`.
The associated branch tests include the working-tree cases plus a runtime
ABI refusal case. The original checkout's `docs/DOWNLOAD.md` edits are still
uncommitted there and were not copied into this branch; this branch instead
describes its terminal artifacts separately. `MainViewModel.Archives.cs` on
current main also has newer dropdown/compression text changes that must be
reconciled at the final main sync. Positive cgroup worker attach/confinement
remains unproved in WSL (Landlock ABI 7 and no delegated controllers), so
Package 5b's Linux archive-writing release gate remains open.

Windows desktop result-set F6 follow-up (3 December 2026). When all selected
Find or working-set references are local and the target panel is local, the
desktop now selects the shared local Move draft on Windows only when its file
adapter advertises parent-bound moves. That draft records the exact source
entries and destination folder before submission; the native adapter still
refuses cross-volume or changed objects. Windows result-set F5 keeps its
existing route until its copy publication has an equivalent native binding.
The existing Avalonia.Headless two-root F6 fixture ran with the real Windows
file adapter: both completed roots moved with exact bytes and one result-set
update, while the Skip variant kept the occupied target and original and
updated only the committed reference. Both requests carried `ExpectedSources`
and `ExpectedDestinationPath`; the two cases passed on Windows and Linux
(2/2 on each). This is an adapter contract, not installed Windows release
qualification.

ConPTY timeout diagnostics now escape screen characters that the calling
Windows code page cannot print. The failure path was exercised with strict
CP1252 stdout and a box-drawing character: it emitted `\u2502` and exited
without losing the timeout evidence to a Unicode encoding exception.

Windows F6 Keep Existing checkpoint (3 December 2026). An occupied regular
file on a reviewed same-volume move can now be kept under a free sibling
name. Before that first rename, the executor records a durable
`rename-existing` intent. The Windows adapter pins both reviewed parents,
opens the old file by handle, checks its native identity and reviewed full
bytes (or length and last-write time beyond the review budget), and renames
without replacing a late occupant. It offers both changed directory entries
for write-through before the committed journal step. The incoming file then
uses the same parent-bound native move as F6. If it cannot publish, the old
file remains at the named sibling, with a committed first step and a refused
second step. The terminal conflict page offers `E Move old aside` for this
qualified route and explains that failure outcome. `K` continues to keep
the incoming file under a sibling instead.

Windows native/shared tests passed 30/30 on disposable local files, including
exact incoming and retained identities/bytes, same-length changed bytes after
the conflict question, and an injected incoming publication failure with
both filesystem and journal outcomes checked. The desktop shared draft tests
passed 10 with five Unix skips; Avalonia.Headless result-set tests passed
three with two Linux-only skips. WSL ext4 passed the terminal move/folder/
rename group 5/5 and the shared desktop draft group 14 with one Windows
skip. A hidden ConPTY human-check run passed F5 exact bytes and journal, F6
with the visible `E` decision and exact old/new files, the completed journal,
F3 search, disk analysis, F7, typed delete and F10. Cross-volume Windows F6,
installed/signed artifacts, mixed-version live-device exclusion and positive
Linux archive-worker confinement remain open.

The sole runnable WSL human-check build was refreshed from
`7767c4107a7810e43dac83f8ab313b86f81d88c4` at
`.tmp/human-check/builds/7767c410/filecat-tui-linux-x64/filecat-tui`.
Its paired Terminal.Gui host reports that full commit in `--version` and
starts without `--human-check`. A private 80x24 PTY reached panels and F10
exited 0; a separate disposable PTY passed F5 exact bytes, Trash, Undo,
typed permanent deletion, journal outcomes, terminal restoration and exit.
An independent PTY passed editor and shell handoff, child Ctrl+C and screen
restoration. Two overlapping fixture launches contended on the account owner;
the full workflow passed when run alone, and no FileCat process remained from
the overlap. The tarball has the current guide, 0755 launcher and 0644 DLL.
SHA-256: ELF `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `16073c010daf3d057e12797f245bb839df11188c6200dc53fa0c4f9e6b082a8b`,
Terminal DLL `8889b0db7e96faeec1564eb92a5cbe89d79c191c1695a7a016b76cb5061130b1`,
tarball `ba0853ffca35b3d1b1fc9dbc093d8556929ebbf65c50c72d78bcbd6401708e69`.
Only after those checks was the superseded `e29934f6` WSL runnable directory
removed. Separate Mac and Windows artifact directories remain.

Windows F5 reviewed-source checkpoint (3 December 2026). The shared local
copy draft already supplied a reviewed root to `FileCopyOptions`; the Windows
`CopyFile2` adapter now uses it. It holds the ordinary source and each parent
component against rename, compares the held source identity, size and modified
time with the review, and checks each stream-start source handle against the
held identity before CopyFile2 reads that stream. It verifies the held source
again on successful return. A changed source entry or parent refuses before
creating an output. Native tests passed 5/5 on the local Windows filesystem:
ordinary and alternate streams, an empty file, changed source and parent
entries, and attempted rename/write during a copy callback. The shared
desktop draft regression passed 10 with five Unix-only skips. A private hidden
ConPTY run passed the complete F5/F6/operations flow with exact output bytes
and journal outcomes. This checkpoint binds the input only. Windows F5 output
creation, cleanup and publication are still pathname-based, and desktop
result-set F5 remains on its existing route pending a held output artifact and
recovery contract. The current WSL runnable remains the Linux-functional
`7767c410` build; this checkpoint changes only Windows adapter code and tests.

Reviewed small-copy route correction (3 December 2026). The ordinary fast
path for small new copies had returned before constructing the reviewed
`FileCopyOptions`, so it bypassed the source binding above on Windows.
Reviewed sources or destinations now take the careful route. A real Windows
job integration test checks that a three-byte F5 passes its reviewed source
to the native adapter, lands exact bytes, and closes its journal Completed.
The focused Windows group passed 6/6. A freshly published private Windows
check host passed the hidden ConPTY F5/F6 fixture, including copied bytes,
Keep Existing conflict files, and both Completed journals. This still does
not establish Windows output ownership or crash-safe recovery.

The sole runnable WSL human-check build was refreshed from
`85fa802adacc7a43f763ac1b43149cfcae8ff20e` at
`.tmp/human-check/builds/85fa802a/filecat-tui-linux-x64/filecat-tui`.
It identifies the full commit and Terminal.Gui 2.6.0 in `--version`. In a
private 80x24 WSL PTY, launched without `--human-check`, it passed panels,
F5 exact bytes, Trash, Undo, typed permanent deletion, Completed journals,
F10 exit and keyboard/alternate-screen restoration. The archive has a 0755
launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `f583d564c4bd6ccff85e8639a30cebd7c5571bca2603bd61df1a5816745fe826`,
tarball `d40dd0ab65e4895d61827594114b5c7b0c87397afb36ab1aed2199ebf543cd8d`.
No WSL FileCat process was running; after verification the older `7767c410`
directory was removed. Mac and Windows artifact directories are distinct.

Windows F5 reviewed-output checkpoint (3 December 2026). The careful local
copy route now passes the reviewed destination root to the Windows adapter.
It pins that root and the output's parent against rename, compares the root
identity with the reviewed folder, and at every CopyFile2 stream start opens
the output as a child of the held parent and compares it with CopyFile2's
actual output handle. The first child's handle stays open through CopyFile2's
return so its native file ID cannot be reused during the final name check.
Zero file IDs and changed output roots are refused. CopyFile2's output handle
does not permit a reparse query, so the no-link check uses the relative child
handle; both handles must identify the same object. Windows native tests
passed 8/8, including ordinary and alternate streams, a replaced destination
root, and an attempted parent rename during copying. The desktop shared draft
regression passed 10 with five Unix-only skips. The private hidden ConPTY
fixture passed F5 exact bytes and Completed journal, F6 Keep Existing exact
files and Completed journal, plus viewer, search, disk analysis, F7 and typed
deletion. The held output handle currently ends with CopyFile2; durable
artifact receipts, bound staged publication, failure cleanup and recovery
remain required before Windows result-set F5 can use the qualified route.

Windows F5 held-output and journal checkpoint (3 December 2026). Reviewed
copies now retain the actual CopyFile2 output handle and its parent until
the executor verifies the final name. The first stream callback syncs a v3
creation receipt containing the local file ID, creation time and expected
length before data is written. A staged copy publishes through the native
parent-bound no-replace or reviewed-replace move, with a durable intent; a
direct copy is checked through its held handle. F5 Keep Existing also uses
the native rename of the exact reviewed old conflict. Unconfirmed artifacts
and cancellation retain an unresolved journal for inspection. The scanner
parses v3 receipts, and its Windows observation checks an ordinary local
file's ID and creation time without following links. This observation does
not authorize deletion: Windows recovery cleanup still needs a native claim
and content validation before it can be offered. Desktop result-set F5 stays
on its existing route until the full Windows recovery contract is qualified.

The focused Windows native/job group passed 14/14 on disposable local files:
small direct F5, staged publication, Replace and Keep Existing conflicts,
same-length and same-time changed old bytes, output-name substitution,
cancellation, receipts, and exact filesystem and journal outcomes. The Linux
v2 receipt observation group passed 2/2 under WSL after the shared parser
change. The desktop shared draft group passed 10 with five Unix-only skips.
A newly published private Windows host passed the hidden ConPTY workflow:
F5 exact bytes and Completed journal, F6 Keep Existing exact old/new files
and Completed journal, viewer, search, disk usage, create, typed delete and
clean exit. These checks do not close the mixed-version live-device, Linux
archive-worker confinement, clean-install, Mac or Hyper-V release gates.

The sole runnable WSL human-check build was refreshed from
`705d193b896d136ba7668383bb9e51af89a22752` at
`.tmp/human-check/builds/705d193b/filecat-tui-linux-x64/filecat-tui`.
It identifies that full commit and Terminal.Gui 2.6.0 in `--version`.
Launched without `--human-check` in a private 80x24 WSL PTY, it passed
F5 exact bytes and Completed journal, Trash, Undo, typed permanent delete,
settled fixture journals, exit 0, keyboard mode restoration and alternate
screen restoration. The archive has a 0755 launcher and 0644 guide.
SHA-256: ELF `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `d0e92217d1bf72b17d87d14f0e611730260f015a0de80e31ae18351d50c25fef`,
tarball `10e01dc0a9affe3f9a54d43f8c8500e3e51df3c4b9aee16c6adb53a82304b6f4`.
Only after verification was superseded WSL runnable `85fa802a`
removed. Separate Mac and Windows artifact directories remain.

Interrupted-copy evidence follow-up (3 December 2026). Windows v3 receipts
now show their creation timestamp as such, and Windows/macOS screens say
native copy-artifact cleanup is unavailable rather than advertising the
Linux-only cleanup key. Pressing the key there gives an explicit inspection
message without starting cleanup admission. A new zero-byte job case proves
the Windows CopyFile2 stream callback still produces a durable receipt and
a Completed journal for an empty source. The focused Windows group passed
15/15 on real local files; the Windows terminal host compiled without warnings.

Windows F5 pre-stream refusal (3 December 2026). If a reviewed CopyFile2
attempt fails while its output name exists but no stream callback recorded
the creation identity, the executor now retains that name and an unresolved
journal. It does not retry, ask a conflict question about the unowned name,
or remove it. A disposable Windows job fixture injects that exact boundary
and verifies the source, artifact bytes, absence of a false receipt/end
record, the Uncertain issue and interrupted-journal scan. The focused
Windows group passed 16/16; the desktop shared draft group passed 10 with
five Unix-only skips. Native cleanup of Windows v3 receipts remains open.

The sole runnable WSL human-check build was refreshed from
`d15456a490307d1b29bfc77363c9f436f7da81f3` at
`.tmp/human-check/builds/d15456a4/filecat-tui-linux-x64/filecat-tui`.
It identifies the full commit and Terminal.Gui 2.6.0 in `--version`.
Its no-flag private 80x24 PTY passed F5 exact bytes and Completed journal,
Trash, Undo, typed permanent delete, settled fixture journals, exit 0,
keyboard restoration and alternate-screen restoration. The archive has a
0755 launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `47a02ee9559f8fec07b965a0527ecdf267546d10d5926bf34bb1983ef456d54b`,
tarball `a7f85d50b54db03084eca25b9e84adcecc3056339854a53b9534697433a482f6`.
Only after verification was superseded WSL runnable `705d193b`
removed. Separate Mac and Windows artifact directories remain.

Windows incomplete-copy cleanup checkpoint (3 December 2026). A claimed
Windows v3 receipt now offers native cleanup for an incomplete (<64 MiB),
single-link ordinary output on writable fixed local NTFS. The held journal's
begin record must still match the interrupted job, its complete source roots
must be in that record, and the artifact must match the recorded destination
or a same-folder staged name for that job. The account mutation owner and
exclusive journal claim remain held across review and deletion. The native
adapter pins source/output parents, claims both files without following links,
checks the output's file ID, creation time, length and copied prefix against
the original source, records durable intent, then disposes the exact held
output. A pending intent can be re-reviewed and finished after restart.
Windows receipt inspection remains explicitly read-only; it does not claim
that copied bytes were verified before cleanup approval.

Real local Windows tests passed 23/23 for source receipts and reviewed cleanup,
including changed bytes, replaced names, partial staged output, account-owner
exclusion, and restart after durable intent. The shared desktop draft group
passed 10 with five Unix-only skips. Desktop interrupted-copy UI regressions
passed 38 with two skips. A freshly published Windows host passed the hidden
80x24 ConPTY cleanup workflow: receipt and review text, Escape preservation,
then exact artifact removal with source bytes intact and intent/result records.
The first private smoke invocation used the Unix compatibility host and was
rejected at Windows startup; the passing run used FileCat.Terminal.WindowsHost.

Cleanup remains inspection-only for complete or >=64 MiB outputs, multi-link
files, non-NTFS or remote volumes, missing/changed original sources, and jobs
whose full source roots were not captured in the begin header. This checkpoint
does not close the mixed-version live-device, Linux archive-worker confinement,
clean-install, Mac or Hyper-V release gates.

The sole runnable WSL human-check build was refreshed from
`2360a0d81e16357f54fc78745dab65e84f9661a4` at
`.tmp/human-check/builds/2360a0d8/filecat-tui-linux-x64/filecat-tui`.
It identifies that full commit and Terminal.Gui 2.6.0 in `--version`.
Its no-flag private 80x24 PTY passed F5 exact bytes and Completed journal,
Trash, Undo, typed permanent delete, settled fixture journals, exit 0,
keyboard restoration and alternate-screen restoration. The archive has a
0755 launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `7c8468895b9730afa40c6d7a44d8c6813d8e6c61eb904b7dcaac8f6c09ce5f42`,
tarball `f23cbfc354605ce96ef651fb87810e4418c2f8712e2fca641276e7b7f3d2c2c6`.
Only after verification was superseded WSL runnable `d15456a4` removed.
Separate Mac and Windows artifact directories remain.

Windows large-selection cleanup follow-up (3 December 2026). The previous
Windows cleanup claim inspected only jobs whose complete source selection fit
in the 64-path begin header. It now exclusively holds a local ordinary
`.sources` manifest for larger selections, checks its expected name, complete
terminated rows, count and header prefix, and retains that claim through
review, durable intent and native artifact disposition. A missing, nonmatching,
oversized (>16 MiB) or unclaimable manifest refuses cleanup before deletion.
The public read-only receipt observation still cannot authorize a large
selection without that held manifest. The common held-manifest reader now
caps its row count at the journal's one-million-source limit.

Real Windows cleanup tests passed 10/10: the 65th source was absent from the
header but present in the held manifest; its incomplete output was removed
with the source unchanged and a durable journal result. A missing manifest
left the output and journal intent untouched. Pending-intent restart passed
for both header-sized and 65-source jobs. Combined Windows source/cleanup
tests passed 26/26. The hidden 80x24 ConPTY driver passed both the original
small job and a 65-source manifest job through Escape, approval, exact bytes
and intent/result records. Linux ext4 cleanup and continuation tests passed
32/32 after the shared parser change. Windows continuation tests passed 15
with five platform skips, and desktop interrupted-copy UI regressions passed
38 with two skips. The first new Linux Core test attempt used `--no-restore`
in a fresh artifact path and found no assets; the restored rerun passed.
This does not prove a million-source cleanup's memory or latency budget.

The sole runnable WSL human-check build was refreshed from
`319739c01412d42e9c3fab763f8f451685fa1488` at
`.tmp/human-check/builds/319739c0/filecat-tui-linux-x64/filecat-tui`.
It identifies the full commit and Terminal.Gui 2.6.0 in `--version`.
Its no-flag private 80x24 PTY passed F5 exact bytes and Completed journal,
Trash, Undo, typed permanent delete, settled fixture journals, exit 0,
keyboard restoration and alternate-screen restoration. The archive has a
0755 launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `c69817262a31b44103fa6bf5239be8cb4185d6fa24edb67a7d49679a5ff0a183`,
tarball `b131370ea2af81bc23be68010328781cda274a4a46db5f1ee42694c899a03ee4`.
Only after verification was superseded WSL runnable `2360a0d8` removed.
Separate Mac and Windows artifact directories remain.

Linux v2 copy-receipt scope follow-up (3 December 2026). Native ext4 cleanup
now checks that the receipt's source is one of the recorded roots or a child
of a still-ordinary recorded folder, and that its direct output lies below
the recorded local destination. The claimed begin record must still match
the scanned ID, kind, title, source sample/count and destination. For a job
with more than 64 roots, the same exclusive claim holds and verifies the
complete local `.sources` manifest through review and deletion or pending
cleanup; a missing or unclaimable manifest leaves the output untouched.
This changes cleanup authority, not the read-only interrupted-job scan.

WSL Ubuntu 24.04 ext4 cleanup tests passed 18/18, including unrelated target
and unselected source refusals, exact cleanup of the 65th manifest root
through the installed terminal's held directory, missing-manifest refusal,
pending-retirement completion after restart with that held manifest, and a
legitimate file inside a reviewed folder root. The Windows source/cleanup
group passed 26/26 after the shared claim change. Linux terminal
mutation-owner UI tests passed 2/2; desktop
interrupted-copy UI regressions passed 38 with two platform skips. The
positive Linux archive-worker cgroup attach, mixed-version live-device
interlock and final clean-install/platform gates remain open.

WSL human-check refresh after the Linux scope checkpoint (3 December 2026).
The only runnable WSL build is now
`.tmp/human-check/builds/15275712/filecat-tui-linux-x64/filecat-tui`, from
`15275712b3bbbc4315d478cc3126ade7af9c31e5`. Its `--version` reports
that full commit and Terminal.Gui 2.6.0. The private 80x24 PTY with the
installed guard path passed F5 exact bytes and Completed journal, Trash,
Undo, typed permanent delete, settled fixture journals, exit 0, keyboard
restoration and alternate-screen restoration. The archive contains a 0755
launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `0b6822d19b1933d53dd7c838467c2b44f1fe1f3a08dbac4b1d64c11fb85fc1be`,
tarball `ff4270f67c82243b5f01e6034a214589eeaeffc46b7f1a0cb1b187fad356697e`.
Only after verification was superseded WSL runnable `319739c0` removed.
Separate Mac and Windows artifact directories remain.

Loaded WSL terminal-suite correction (3 December 2026). A Release test run
using `UseArtifactsOutput` initially passed 244, failed 13 and skipped three.
Twelve archive mutation failures shared one harness cause: `ProbeChild` looked
under `tests/FileCat.WorkerProbe/bin` while MSBuild had put the referenced
probe in the same artifacts tree as the test assembly. It now resolves the
sibling project output for that layout and refuses a missing current probe
explicitly. The remaining failure exposed a completion-order race: the
interrupted-copy screen posted its "removed" result while its journal and
account claims were still being disposed. It now disposes those claims
before posting the result. The focused archive-edit group passed 11/11;
the complete WSL terminal suite then passed 257, skipped three platform or
opt-in cases, and failed zero. No desktop or shared application code changed.
The Hyper-V control query from this host returned "computer could not be
resolved" and the local `vmms` service was absent, so this run did not claim
the guest archive-worker or installed-package gates.

WSL human-check refresh after the loaded-suite correction (3 December 2026).
The only runnable WSL build is now
`.tmp/human-check/builds/e391704d/filecat-tui-linux-x64/filecat-tui`, from
`e391704d8ccacb8ef4c98e062132ae1aef5eb948`. Its `--version` names that
full commit and Terminal.Gui 2.6.0. The private 80x24 PTY passed F5 exact
bytes and Completed journal, Trash, Undo, typed permanent delete, settled
fixture journals, exit 0 and terminal-mode restoration. The archive has a
0755 launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `ce3d577d58b278743ca24c61904ce1349ccf8f789fd0823792c31e53babc014f`,
Terminal DLL `5d6d1430c759b03e431abaa4422e414ccf6c4ead686e246347ce663bfd57fc51`,
tarball `a934673188bebcd2161c6dc6c015510b296bb3bfbcd63debad37961ccb756327`.
Only after verification was superseded WSL runnable `15275712` removed.
Separate Mac and Windows artifact directories remain.

Core test-child artifacts follow-up (3 December 2026). Six Core test callers
had the same fixed `tests/<project>/bin/<configuration>/net10.0` assumption as
the terminal archive fixture. A shared test-only resolver now selects the
referenced `FileCat.WorkerProbe` and `FileCat.CoreCrashHarness` from either
MSBuild's project output or the current `UseArtifactsOutput` sibling folder;
it refuses a missing current child instead of starting an unrelated binary.
On WSL ext4 with artifacts output, archive-assessment tests passed 16/16,
archive-proxy tests passed 9/9, and the 16 process-kill boundaries of the
Unix archive exchange test passed 16/16. Product assemblies did not change,
so the sole runnable WSL human-check payload above remains current.

Local Properties and account-idle follow-up (3 December 2026). The terminal
now opens a read-only local-entry Properties screen with A, the plain key that
works through a legacy SSH PTY; the registered Alt+Enter still works when the
terminal transmits it. It reads the focused item or one mark off the UI loop
on the device I/O lane, reports the entry's own type, link target, size, mode,
owner, device/inode, link count and live timestamps, and checks that its stat
facts did not change during the read. R reads again. A broken link is reported
without following it. Three WSL tests passed for a changed file, a broken
link and marked-item selection. The complete WSL terminal suite passed
260/263 with three platform/opt-in skips before the plain-key addition; its
focused properties tests passed 3/3 after that addition. An existing guarded
F5 test caught a short interval where a finished job still held its account
mutation lease. JobManager.HasActiveWork now includes leases being released.
The focused guarded and properties tests passed 4/4; Windows desktop
admission, account-owner and interrupted-copy regressions passed 45/53 with
eight platform skips.

The sole runnable WSL build is now
`.tmp/human-check/builds/40b5e9c1/filecat-tui-linux-x64/filecat-tui`, from
`40b5e9c10754cca24aaf190c9ed856b825b20ce1`. Its `--version` names that
commit and Terminal.Gui 2.6.0. In a private 80x24 PTY with disposable HOME and
data, A opened Properties and returned to panels; F5 copied exact bytes and
finished a Completed journal; Trash, Undo, typed permanent deletion, exit 0,
and keyboard/alternate-screen restoration passed. The archive has a 0755
launcher and 0644 guide. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `f66c2ccd4f77b6dc1174c3e2cffea693f04bed5070db94ba0e43b90ee84a37ec`,
Terminal DLL `5b7bba8d5561b20dc9e73c3072b98be27d9760103718859150e7c96a53566b07`,
tarball `a0af832c7462e63b5a88319cbcb77cc4da220a528787859047ef8972ff2ac873`.
After PTY and archive verification, the superseded `e391704d` and unverified
`5564fff7` WSL build directories were removed. Mac and Windows test artifacts
remain separate. This does not close the mixed-version live-device interlock,
positive Linux archive-worker confinement, clean installs or final platform
and release gates.

Provider actions menu follow-up (3 December 2026). Plain C, or Shift+F10 when
the terminal delivers it, opens an active-location FileCat Actions menu. It
lists the existing reviewed command routes for local files, result references,
archive members, connected servers and deleted-file recovery, and omits local
Trash from archive actions. Enter dispatches the selected route back through
the panel, where current selection and authority are rechecked. The 80-column
local key bar now advertises C Menu. WSL menu tests passed 2/2, and the full
terminal suite passed 262/265 with three platform/opt-in skips. A private
80x24 PTY opened Properties with A, opened the menu with C, selected F5 from
it, and passed exact copied bytes, Completed journal, Trash, Undo, typed
permanent deletion, settled journals, exit 0 and terminal-mode restoration.
The sole runnable WSL build is now
`.tmp/human-check/builds/477bc0d5/filecat-tui-linux-x64/filecat-tui`, from
`477bc0d55bd4967546270421d391eccd3441d51d`. Its `--version` names that
commit and Terminal.Gui 2.6.0. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `9a13f69c8d21ff3173f59d42ba6bf08f0fa8985771d115df0623ae81f2c1aa53`,
Terminal DLL `6908c837e5e30f7ed0c63af5ee6cb5ce64391ac553b061282daca11e221e0d4a`,
tarball `c701e1f4ee058010a2c9d3fadf727c361afb68f1a89a9fc4e967e975fe55290f`.
The archive has a 0755 launcher and 0644 guide. No FileCat PTY process was
running when the superseded `40b5e9c1` WSL directory was removed. Mac and
Windows test artifacts remain separate; this is a human-check build, not a
release qualification.

Internal clipboard follow-up (3 December 2026). Ctrl+C and Ctrl+X capture a
local folder's marked roots (or the focused item) into a session-only leased
selection. A large marked projection is captured off the owner loop; replacing
or closing the clipboard releases the old store lease. Ctrl+V in an ordinary
local target opens the same shared F5/F6 draft and native source/target review,
with a pinned root set that survives source-panel navigation. Escape before
admission creates no journal or output. A changed source refuses the fresh
review; a successful cut removes only the reviewed original. File paths pasted
as terminal text on panels remain inert. The Actions menu exposes the buffer
commands where local selection and target routes exist. WSL focused tests
passed 3/3 for cancel, exact copy and Completed journal, successful cut,
changed-source refusal and inert pasted text. The complete WSL terminal suite
passed 265/268 with three platform/opt-in skips. Windows shared LocalCopyDraft
tests passed 10/15 with five Linux-only skips; desktop clipboard intent,
destination validation and account-owner regressions passed 72/73 with one
platform skip. A private 80x24 PTY delivered real Ctrl+C and Ctrl+V, completed
the second reviewed copy with exact bytes and journal, and again passed
Properties, menu-driven F5, Trash, Undo, typed permanent delete and keyboard/
alternate-screen restoration.

The sole runnable WSL build is now
`.tmp/human-check/builds/ab9fa9a3/filecat-tui-linux-x64/filecat-tui`, from
`ab9fa9a32073419c4e088c0c367f64a60dffa886`. Its `--version` names that
commit and Terminal.Gui 2.6.0. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Application DLL `4e0bbc35d825efe0e91b13063e851535f3a4bb2125d109c2574231cb92a88cc3`,
Terminal DLL `6e934c336eafc64a4cb24cff60a875f8eaa688d6188f006ca614b54ba32d0028`,
tarball `d7f7c0fdac8f097350215f90acf408a8b912960a22fdbc321a1db7758cbbeb13`.
The archive has a 0755 launcher and 0644 guide. No FileCat PTY process was
running when the superseded `477bc0d5` WSL directory was removed. Mac and
Windows test artifacts remain separate. This still does not qualify clean
installs, mixed-version live-device exclusion or positive Linux archive-worker
confinement.

Linux mode review follow-up (3 December 2026). A on one local file or folder
opens Properties; M reads a bound Linux permission snapshot off the UI loop,
accepts a three- or four-digit octal mode and prepares one reviewed permission
job. The second screen shows exact before/after rights, its native held-
descriptor call, security and identity checks, and any set-ID clearing. Y is
the deliberate submit key; Esc releases the binding without a write. The
shared Linux permission executor rechecks the original mount, inode, ACL and
security revision before the native call, reads back the original object and
writes a private permission intent, outcome and end. F12 shows the verdict.
An interrupted or uncertain permission journal appears in F12 > I with its
historical call outcomes; the terminal never replays a permission call from
that screen. The installed Unix job composition now creates the same private
permissions journal as desktop and corroborates the held parent journal
directory. Windows and macOS terminal mode changes remain unqualified.

Disposable Linux tests passed 5/5 for live facts, link refusal, review cancel
with zero journal, exact mode/bytes with a Verified private receipt, recovery
from an intentionally interrupted permission journal, and a replaced path
that was refused before a native write. The whole WSL terminal suite passed
267/270 with three platform/opt-in skips before the held-journal correction;
the 7/7 mode and Actions subset passed again after it. The shared Core
permission selection passed 67/271 with 204 platform/fixture skips when the
unrelated ext4-only `AnalysisPrivateStorageTests.UnixNativeRefusesLinksBroadPermissionsAndMovedAncestry`
was excluded. That test fails from this 9p-mounted worktree because its own
fixture is created below `Environment.CurrentDirectory` and the private
analysis store requires ext4 or XFS. It was reproduced alone and fails before
the new permission adapter is reached. Windows desktop permission tests
passed 81/164 with 83 platform skips. Windows terminal endpoint/properties
selection compiled and skipped all six Linux-only cases.

The first installed PTY caught an existing `JobJournal.Create` guard that
rejected all permission jobs with a held terminal journal parent. The
corrective commit `ea387f4f5be776a5704306944fdf76a06d06dec6` narrows
that refusal to native storage journals and verifies the held directory
around private permission-journal creation. The corrected self-contained
build passed a private 80x24 PTY with disposable HOME and data: mode was
unchanged at review, changed only after Y, Properties read the new mode, F12
showed Verified and the native call, and the private journal contained intent,
Verified outcome and end. Menu F5, exact copies, internal clipboard, Trash,
Undo, typed permanent deletion, exit 0 and terminal-mode restoration passed
in the same run (`.tmp/human-check/ea387f4f-pty.log`).

The sole runnable WSL build is now
`.tmp/human-check/builds/ea387f4f/filecat-tui-linux-x64/filecat-tui`, from
`ea387f4f5be776a5704306944fdf76a06d06dec6`. `--version` names that
commit and Terminal.Gui 2.6.0. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `eb5695e5598c88ea45d1c2a902b83249e5616a09570447b57aca4142c53d33d0`,
Application DLL `f8cabc887d3c76d72686ac943238759dad75d0df5c60160ce1ae0f3f729a7d12`,
Terminal DLL `fc7946202aa82cbc62453b7c0cd94d7036219739e0636427486b8128b374d2f1`,
tarball `a9366db90486b86d0ec729cbaebfddfc58b0f8ecb25305af0691759fdd27e66a`.
The archive has a 0755 launcher and 0644 guide. No FileCat process was
running when the superseded `ab9fa9a3` and failed `8e7eb84d` WSL directories
were removed. Mac and Windows artifacts remain separate. Mixed-version live-
device exclusion, positive Linux archive-worker confinement, clean installs,
new Mac/Hyper-V UX qualification and final release gates remain open.

Main sync and renewed human check (3 December 2026). Fetched `origin/main` at
`15429b10fefebdbe710a479a84fd3f7fda8273a7`, then merged it as
`88545df860ebc91a556a735f2039c76ca6e2f1cc`. The conflict resolution
preserves main's batched, flushed delete and recycle journal intents while
keeping per-object intent and native identity checks for explicitly reviewed
deletion. It also retains all three new desktop archive tests and the terminal
branch's archive-plan refusal test. Main is the merge base; no fetched main
commit is left behind. The focused Windows archive selection passed 54/84
with 30 platform skips. The new Linux delete-journal batch suite passed 3/3.
The full WSL terminal suite passed 267/270 with three platform/opt-in skips.
Windows Core delete-batch and job-engine regressions passed 33/34 with one
platform skip after a locked restore into the isolated worktree artifacts.

The synced self-contained WSL build passed the disposable 80x24 PTY again:
reviewed mode change and private Verified receipt, menu-driven F5, exact copy,
internal clipboard paste, Trash and Undo, typed permanent deletion, exit 0,
and terminal mode restoration (`.tmp/human-check/88545df8-pty.log`). The sole
runnable WSL build is `.tmp/human-check/builds/88545df8/filecat-tui-linux-x64/filecat-tui`;
its `--version` names the full merge commit and Terminal.Gui 2.6.0. SHA-256:
ELF `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `9521b48175d52f2ee3d771842430d0e88eec9ef4e8eea31aa5c98e3269164d6b`,
Application DLL `00ccc234d6a3afbc904368aba00b3e4941ba88671afc148c8f52dcdb0b62b90d`,
Terminal DLL `a56ca96a1bfa3c71b9273ab154b3256c3018d00e61524dae843a7b6bf08e147f`,
tarball `e6becbc0af0e8f6ec7755497692bc2cb2e14c4319ce582d9068207cc3a827669`.
The tarball carries a 0755 launcher and 0644 guide. No WSL FileCat terminal
process was running when the superseded `ea387f4f` build was removed; Mac and
Windows artifacts remain separate. The mixed-version live-device, positive
Linux archive-worker confinement, clean-install, Mac and Hyper-V Linux release
gates remain open.

Literal terminal path evidence (3 December 2026). The shared word wrapper now
retains a space at a line break and never emits a row wider than its cell
budget. The Linux mode-change review shows its complete escaped original path
in a scrollable region below the before/after rights. The WSL renderer and
Properties selection passed 17/17; the full WSL terminal suite passed 269/272
with three platform/opt-in skips. The Windows renderer and Properties selection
passed 11/17 with six Linux-only skips. A private 80x24 WSL PTY then repeated
the reviewed mode change, exact copy, internal clipboard, Trash/Undo, typed
permanent deletion, settled journals and terminal restoration. It additionally
created a long filename containing a literal space, inspected the complete
original path in the mode review, and canceled with its mode and journals
unchanged (`.tmp/human-check/d1091d18-pty.log`).

The sole runnable WSL build is now
`.tmp/human-check/builds/d1091d18/filecat-tui-linux-x64/filecat-tui`, from
`d1091d18f3d1070ffea72f085e2ddd1a4f5b4702`; `--version` names that
commit and Terminal.Gui 2.6.0. SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `1368a11e2923443104fd4d681d45be381503d4f3d360b10c9ee646c170fae708`,
Terminal DLL `895a38c406f265a60b686367a187fc03c8e88bc486abe97c1bde7ecf8eac0bc1`,
tarball `e6dfcfb4b22ab2884cee8a5018504e8b09dd3e32ab74288de6c64ffa914f4cf0`.
The tarball carries a 0755 launcher and 0644 guide. No WSL FileCat terminal
process was running when the superseded `88545df8` runnable was removed;
Mac and Windows artifacts remain separate. This does not close the mixed-
version live-device, positive Linux archive-worker, clean-install, Mac or
Hyper-V Linux gates.

Windows local Properties (3 December 2026). Before this slice, fetched
`origin/main` again; it remained `15429b10fefebdbe710a479a84fd3f7fda8273a7`,
the merge base, with zero commits to take. The terminal's A/Alt+Enter screen
now obtains a lightweight Windows `FileDetailsReport` through the platform's
existing native metadata-only, final-reparse-no-follow handle. It displays
the entry type, exact logical and allocated bytes, file system, volume/file
identity, hard links, attributes, stored link name when present, four native
times and observation time. R discards the old report and reads the path again.
M on Windows explains that the mode editor is Linux-only. No payload or job is
needed to inspect the entry; the desktop summary continues to use the same
native reader.

The focused Windows native-details suite passed 2/7 with five prepared-volume
skips. The Windows terminal suite passed 57/272 with 215 Linux-only or opt-in
skips; the desktop details suite passed 19/23 with four environment skips.
The WSL Properties suite passed 6/6. A hidden 100x30 ConPTY check build passed
25/25 assertions: it showed native metadata, left the file and journal alone,
read a replacement file's new exact size after R, returned to panels, and
repeated exact F5 copy, viewer/search, disk usage, F7 and reviewed Shift+F8.
The fixture's one copy journal ended Completed. This check build is private
development evidence, not an installed release row. The mixed-version live-
device, positive Linux archive-worker confinement, clean-install, Mac and
Hyper-V Linux gates remain open.

Windows flat result F5 desktop adapter (3 December 2026). Fetched main before
this slice; `origin/main` remained `15429b10fefebdbe710a479a84fd3f7fda8273a7`
with zero new commits. When a Windows Find or working-set F5 selects only local
references with no relative folder, the desktop now uses the same captured
`LocalCopyDraft` and native reviewed-source/destination copy contract as its
ordinary F5 and the terminal. The dialog fixes the flat mapping on this route.
The existing result-set metadata check also derives flatness on its worker,
avoiding another selection scan on the UI loop. Results with relative folders
still use their existing desktop route until Windows can bind creation and
publication in those nested folders.

A Windows Avalonia.Headless fixture copied two flat references with exact
source/destination evidence in the request, unchanged original bytes, matching
output bytes and a Completed journal. It passed together with both existing
reviewed result F6 fixtures (3/3). The Linux desktop result-copy and result-
move selection passed 4/4 after the shared metadata-check refactor. This is
desktop adapter evidence; it does not qualify clean Windows installs or close
the mixed-version, archive-worker and cross-platform release gates.

Main sync after the flat-result checkpoint (3 December 2026). Fetched main
again after it advanced to `f239f8a6154e07454c814f49450e1bee656cb5a4` and
merged its two APT-publication commits. They add
`.github/workflows/filecat-apt.yml` and `eng/apt/build-snapshot.sh` for the
desktop `filecat_*_amd64.deb` pool; the snapshot script requires `Package:
filecat` and does not publish `filecat-tui`. The merge had no conflict or
product-code change. Terminal clean-install and repository publication gates
remain separate.

Current WSL human-check refresh (3 December 2026). The only runnable WSL
build under `.tmp/human-check/builds/` is now
`.tmp/human-check/builds/232a88e9/filecat-tui-linux-x64/filecat-tui`, from
`232a88e9f31a34bb3428afd79d5f0a38a7d77e51`. `--version` names that full
commit, Terminal.Gui 2.6.0 and the human-check label. A no-flag 80x24 PTY
with disposable HOME and state passed 17/17 checks: startup notice, F5 exact
bytes, Trash and Undo, typed permanent deletion, exit 0, keyboard mode
restoration and alternate-screen restoration. The fixture held four journal
files before cleanup (`.tmp/human-check/232a88e9-pty.log`). SHA-256: ELF
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`,
Core DLL `8db6a1fbdea441af99fc4f50524521a628fea362d2eafdb19145cf92e8dd3cd`,
Application DLL `638b11f23dcc493c0f75e332b83d1d048f21951f4d2cdfec9eb6400b27aebba1`,
Terminal DLL `46fd506370db4f6cb3292cf6df76d81ce756927acd8ac4d698788416ff21d7b4`.
The human-check guide points to this build. No FileCat terminal process was
running when the superseded `d1091d18` WSL directory was removed. Mac and
Windows artifacts remain separate. This is a human-check build, not a clean
installed release row; the mixed-version live-device and positive Linux
archive-worker confinement gates remain open.

Windows existing result-folder F5 desktop adapter (3 December 2026). Fetched
main before this slice; it remained `f239f8a6154e07454c814f49450e1bee656cb5a4`
with no incoming commits then. Ordinary local-file results, including those
with relative folders and a typed destination with no target panel, now use
the shared `LocalCopyDraft` review. The dialog keeps the relative mapping by
default and allows Flatten. A missing relative Windows folder is refused in
the review with a create-it-or-flatten explanation before a job is submitted.
Existing folders have a reviewed native identity, checked by the executor and
again against the held CopyFile2 output parent. The target panel may refresh
its listing during the modal without invalidating the destination path; its
tab and location remain bound, and the native folder review is rechecked.
Windows result links and new relative folders still need qualified native
creation/receipt routes before they can use this review.

Avalonia.Headless copied exact bytes into an existing relative folder without
changing its sentinel, source, or flat sibling; the journal ended Completed
without a `copy-directory` record. It also checked a target-listing refresh,
Flatten on/off mapping, typed destination with no target, and missing-folder
refusal before any job. Windows WorkingSetUiTests passed 6/6 and shared
LocalCopyDraftTests passed 10/15 with five Linux-only skips. WSL
WorkingSetUiTests passed 5/6 with one Windows-only skip. Windows native
WindowsReviewedCopySourceTests passed 18/18: swapping the reviewed nested
folder before job admission or before the native destination lease creates
no output in either folder, leaves both sentinels intact, and does not journal
a copy artifact. Conflict, cancellation and recovery checks in that class
also remain green. This is adapter evidence, not a clean-install release row;
the mixed-version live-device, positive Linux archive-worker confinement,
Mac and Hyper-V Linux gates remain open.

Windows reviewed result-folder creation (3 December 2026). Before this slice,
fetched and merged `origin/main` at `27964179e77918d7c2051608f1028e9c41f0fc01`
(Debian APT documentation only). This supersedes the missing-folder refusal
in the preceding checkpoint. A reviewed Windows F5 now creates missing typed
destination roots and result subfolders one segment at a time through the
native adapter, relative to a held no-link parent whose identity matches the
review or the preceding creation receipt. Each new folder is identified and
durably recorded while its no-delete creation handle is held; a failure after
creation retains the journal for recovery inspection. Existing relative
folders still use their captured identities, and CopyFile2 checks its held
output parent against the reviewed or newly recorded folder. The generic
pathname `Directory.CreateDirectory` path no longer runs for a reviewed
destination that disappears before transfer. Windows interrupted-copy folder
observation now reads the native folder identity twice without following a
reparse point and is read-only, with no removal authority.

The desktop F5 fixture reviewed a typed missing destination root plus one
missing result folder and copied exact bytes. Its journal recorded two
`copy-directory` entries and ended Completed; the Windows working-set suite
passed 6/6 and the shared draft suite 10/15 with five Linux-only skips. A
native job created a two-segment destination root and two result subfolders,
then checked their four journal identities against actual directories and
confirmed that all folder receipts preceded the copy artifact. A canceled
nested copy left its source intact and retained a matching created-folder
receipt in interrupted recovery; replacing that folder changed observation
to Different. The native reviewed-copy suite passed 20/20. WSL desktop
working-set tests passed 5/6 with one Windows-only skip; the later typed
missing-root fixture passed 1/1 after rebuild. Result links and result-root
directory copies on Windows still need their own qualified adapter paths.
Mixed-version live-device, positive Linux archive-worker confinement,
clean-install, Mac and Hyper-V Linux release gates remain open.

Terminal local-target refresh parity (3 December 2026). Fetched main before
this slice; `origin/main` remained `27964179e77918d7c2051608f1028e9c41f0fc01`
with no incoming commits. A local F5/F6 review and the internal paste review
now keep their target suggestion when only that same folder's listing
generation changes. Switching the target panel or navigating its tab still
expires the suggestion. The shared draft verifies the destination's native
identity during preparation and the job rechecks it before writing. The
private WSL terminal clipboard, working-set and Find F5 regression selection
passed 23/23. This is a review-lifetime correction, not a release gate result.

Main sync and archive dependency audit (3 December 2026). Fetched main before
the next slice. It advanced two commits to `d8df787682cb5c584cd41357e7c93a0107e88469`;
merge `968ad490e05311ba4efa237543684cc41e8c4674` retained the branch's
additional runtime Landlock-ABI test at the one test-file conflict. The three
Linux archive cgroup/isolation/backend files cited by the original plan now
match `origin/main` byte for byte. Main's desktop archive presenter has newer
text changes while this branch still carries separate terminal integration.
The focused cgroup test class passed 15/21 on Windows and WSL with six native
environment skips on each. WSL still lacks delegated controllers and provides
Landlock ABI 7, so this is not a positive confined-worker qualification.

Private WSL human-check refresh (3 December 2026). Published commit
`2a8f33319a41457d1d616bb1471b5f60566ed620` with Terminal.Gui 2.6.0 to
the sole runnable WSL directory, `.tmp/human-check/builds/2a8f3331/`.
`--version` names that exact commit. An isolated no-flag 80x24 PTY reached
panels and F10 exited 0; the full disposable file/property/copy/Trash/Undo/
typed-delete/permissions/journal PTY and editor/shell handoff PTY both ended
`RESULT PASS`. An initial parallel PTY attempt was refused by the expected
per-account writer guard. The full PTY was then run alone, after its private
driver waited for the initial listing before sending navigation keys. The
tarball SHA-256 is `b4fc2ee62a5fd1f5d2735fbebe16f23f42baf2d1ba9a3d4ea390a91c6deb3b3f`.
The matching ignored human-check guide points to this build. No process used
the superseded `232a88e9` executable when its WSL directory was removed;
separate Mac and Windows artifact directories remain.

Windows result-folder admission (3 December 2026). A reviewed local Copy
draft now refuses a Windows folder root before job submission because the
recursive source needs a bound native tree and each created output folder
needs a durable native receipt. Desktop F5 on a local result set containing a
folder or link now stops before its older pathname transfer dialog and reports
the ordinary-file limitation. The desktop's reviewed ordinary-file result
copy and Windows native folder-destination creation remain available. A
Windows shared draft fixture proved the folder, child bytes, target and
journal unchanged; that suite passed 11/16 with five Linux-only skips. The
headless desktop working-set suite passed 7/7, including refusal before any
dialog/job and existing file copies. WSL shared draft and desktop working-set
suites passed 14/16 (two Windows-only skips) and 5/7 (two Windows-only skips).
The native Windows bound-directory copy and link-creation routes remain
unfinished; clean installed artifacts, mixed-version live-device interlock,
positive Linux archive-worker confinement, Mac and Hyper-V Linux release
gates remain open.

Terminal semantic-emphasis palette (3 December 2026). Fetched main before this
slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. Bold warning and success runs now retain the desktop
Terminal theme's muted red and green (or the detected light terminal's red and
green) instead of taking the blue focused-row background. Actual focused rows
and no-color displays keep the existing reverse-video focus treatment. The
Windows terminal frame test group passed 11/11. A private WSL PTY and the
refreshed human-check build verified the rendered host after the commit as
recorded below; this is a visual refinement, not a release gate result.

Rendered palette qualification (3 December 2026). The sole runnable WSL
human-check build now comes from `7378d49402feae0c89838e520ab71a5e6d5cb82a`
at `.tmp/human-check/builds/7378d494/filecat-tui-linux-x64/filecat-tui`.
`--version` names that commit, Terminal.Gui 2.6.0 and the human-check label;
no-flag startup reached panels and F10 exited 0. The full isolated 80x24
workflow passed in both standard 16-color and truecolor PTYs, checking actual
copy bytes, permissions, Trash/Undo, typed deletion, settled journals and
terminal restoration. The emphasized permanent-delete title was bold red on
the terminal background in 16-color mode; in truecolor it was bold `#E1A6A9`
on the existing `#202223` theme background. Editor/shell handoff also ended
`RESULT PASS`. The tarball SHA-256 is
`60ec94e9c5721922893cd71fef89e39c933051b53a544ec080c315ff4e1f165f`.
The ignored guide points to this build, and the previous `2a8f3331` WSL
directory was removed after confirming it had no running process. Separate
Mac and Windows artifact directories remain. Clean installed artifacts and
the machine release gates remain open.

Windows reviewed result-tree copy (3 December 2026). Fetched main before this
slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. A desktop result set containing an ordinary folder
now prepares a complete, identity-bound source tree of at most 1,000 items
with no links. The Windows adapter holds each reviewed source directory and
each newly created destination directory against rename while copying its
children. Native folder creation records a durable identity receipt before
any child bytes are written; timestamps and attributes are applied through a
held destination handle. A destination folder with the same name is refused
during review because a native-qualified merge route is still missing.
Mixed file/folder results use one shared F5 draft and journal. A test exposed
that the metadata handle alone did not prevent a destination-folder rename;
the adapter now also retains a traversal handle, and the direct rename test
passes. Native Windows reviewed-copy tests passed 23/23, desktop working-set
tests 9/9, desktop destination validation 17/17, and shared draft tests 11/16
with five Linux-only skips. The desktop tests checked flat and relative
folder mapping, nested exact bytes, mixed roots, complete journals, and two
or three native folder receipts. Native tests checked child substitution
before creation, cancellation with two matching recovery receipts, folder
rename resistance and metadata on actual Windows filesystem objects. WSL
shared draft tests passed 14/16 with two Windows-only skips; WSL desktop
working-set tests passed 5/9 with four Windows-only skips, and WSL terminal
working-set tests passed 18/18. Windows result links and existing-tree merge
remain unqualified. Mixed-version live-device, positive Linux archive-worker
confinement, clean installs, Mac and Hyper-V Linux release gates remain open.

Private WSL human-check refresh (3 December 2026). The sole runnable WSL build
now comes from `cd596cc0a731276ddebc5fc8bdfcc7ef6d6c7837` at
`.tmp/human-check/builds/cd596cc0/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0. An isolated bare
80x24 PTY reached panels and F10 exited 0; the full disposable file,
permissions, copy, Trash/Undo, typed delete and journal workflow ended
`RESULT PASS`, as did editor/shell handoff. The tarball SHA-256 is
`55340fee814c4e2af6c2579a8aaf6f164eaa8bffe048b5d6c585ff40ee151974`.
The ignored human-check guide points to this build. No `filecat-tui` process
was running when the superseded `7378d494` WSL build was removed; separate
Mac and Windows artifact directories remain.

Windows reviewed result-tree merge (3 December 2026). Fetched main before
this slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. A result-folder F5 review now captures the native
identity of every existing destination directory that its bounded source
tree will enter. The executor checks each one again and holds its name and
ancestors during child copies; an unreviewed new folder or a replaced folder
is refused. New descendants still receive durable creation receipts. The
review reports exact existing/new folder counts and labels a root mapping as
a reviewed merge. Existing files use the selected conflict rule; a skipped
conflict preserves both originals and leaves a matching partial copy receipt
for recovery, while Keep Both preserves the old file and completes the
journal. A queued destination-folder substitution produced no copy artifact
or folder receipt in either the old or replacement tree. Windows native
reviewed-copy tests passed 26/26, desktop working-set and destination tests
27/27, and shared draft tests 11/16 with five Linux-only skips. WSL shared
draft tests passed 14/16 with two Windows-only skips; terminal working-set
tests passed 18/18, and desktop working-set tests passed 5/10 with five
Windows-only skips. A file or link where a reviewed merge directory belongs
still requires the user to resolve that name before retrying; result links
remain unqualified. The mixed-version live-device, positive Linux archive
worker confinement, clean installs, Mac and Hyper-V Linux release gates
remain open.

Private WSL merge human-check refresh (3 December 2026). The sole runnable
WSL build now comes from `3fc8181be02e4031c3d52c5f48fc6089e7466a15`
at `.tmp/human-check/builds/3fc8181b/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0. Bare 80x24 PTY
startup reached panels and F10 exited 0; the isolated filesystem, permissions,
copy, Trash/Undo, typed delete and journal workflow ended `RESULT PASS`.
Editor/shell handoff also ended `RESULT PASS`. The tarball SHA-256 is
`ddac9283c19f7d3eed90ee3bc040cd81b952364097f66507b54fd3b2beccd73c`.
The ignored human-check guide points to this build. No `filecat-tui` process
was running when the superseded `cd596cc0` WSL build was removed; separate
Mac and Windows artifact directories remain.

Windows reviewed merge Replace qualification (3 December 2026). Fetched main
before this slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. The nested conflict fixture now checks Skip, Keep
Both and Replace against actual source and destination bytes and the native
identity of the original target. Skip and Keep Both keep that identity; Replace
publishes the incoming bytes under a different native identity and records a
committed replace intent. The focused three-case Windows native run passed
3/3. No terminal executable code changed after the `3fc8181b` human-check
publish; the guide remains pointed at that sole runnable WSL build.

Linux reviewed folder-merge binding (3 December 2026). Fetched main before
this slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. A Linux F5 copy of a folder into an existing folder
now captures the destination folder's native identity and mount with the
shared draft. The review labels it as a reviewed merge. The executor checks
that identity when it binds the destination before copying any children. A
queued replacement of the destination folder was refused without adding a
copy artifact or directory receipt; the original and replacement sentinels
and source bytes remained intact. The WSL terminal 80x24 fixture checked the
review text, F8, exact copied bytes, an unrelated destination file and the
Completed journal. WSL shared draft tests passed 15/17 with two Windows-only
skips, WSL terminal folder-copy test passed 1/1, WSL desktop working-set tests
passed 5/10 with five Windows-only skips, WSL desktop destination validation
passed 17/17. Windows shared draft tests passed 11/17 with six Linux-only
skips, and the focused Windows desktop merge
regression passed 1/1. This root binding does not pre-review every nested
Linux merge directory: those descendants are bound as the copy traverses.
Mixed-version live-device, positive Linux archive-worker confinement, clean
installs, Mac and Hyper-V Linux release gates remain open.

Private WSL folder-merge human-check refresh (3 December 2026). The sole
runnable WSL build now comes from `f67c910a98ac1794d2026e5d3adb9d4989c96a02`
at `.tmp/human-check/builds/f67c910a/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0. Bare 80x24 PTY
startup reached panels and F10 exited 0; the isolated filesystem, permissions,
copy, Trash/Undo, typed delete and journal workflow ended `RESULT PASS`.
Editor/shell handoff also ended `RESULT PASS`. The tarball SHA-256 is
`453934e753a312a503a1cf91e7d5fed9a799d2769377e089ff9bb515d178914b`.
The ignored human-check guide points to this build. No `filecat-tui` process
was running when the superseded `3fc8181b` WSL build was removed; separate
Mac and Windows artifact directories remain.

Linux reviewed folder-name presence (3 December 2026). Fetched main before
this slice; `origin/main` remained `d8df787682cb5c584cd41357e7c93a0107e88469`
with no incoming commits. The shared F5 draft now records which Linux folder
targets were free when reviewed. A queued copy refuses a file or folder that
appears at one of those names; a reviewed existing merge folder that vanishes
also refuses before creation. The native destination binding from the previous
checkpoint continues to refuse a substituted folder. Tests inspected the
source bytes, the late file/folder or missing path, and the absence of copy
artifacts and directory receipts in the journal. Four focused WSL presence
and substitution cases passed 4/4; the full WSL shared-draft class passed
18/20 with two Windows-only skips. The WSL terminal folder-copy test passed
1/1, WSL desktop working-set tests passed 5/10 with five Windows-only skips,
and Windows shared-draft tests passed 11/20 with nine Linux-only skips.
Mixed-version live-device, positive Linux archive-worker confinement, clean
installs, Mac and Hyper-V Linux release gates remain open.

Private WSL reviewed-name human-check refresh (3 December 2026). The sole
runnable WSL build now comes from `879ee146db0192750989861e4cad4e80cea5a914`
at `.tmp/human-check/builds/879ee146/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0. Bare 80x24 PTY
startup reached panels and F10 exited 0; the isolated filesystem, permissions,
copy, Trash/Undo, typed delete and journal workflow ended `RESULT PASS`.
Editor/shell handoff also ended `RESULT PASS`. The tarball SHA-256 is
`9a2de113b32987fe95e3e2bd532d25fc155ed3fc2cb6be61a4f53a3d475761b5`.
The ignored human-check guide points to this build. No `filecat-tui` process
was running when the superseded `f67c910a` WSL build was removed; separate
Mac and Windows artifact directories remain.

Clean Ubuntu package and installed archive-worker qualification (3 December
2026). Main was fetched and the documentation-only `a931a7fa` merged before
this slice. The terminal notice generator initially omitted the desktop
snapshot's reviewed WebView2 Core reference and copied-file attribution,
which stopped the clean tar SBOM. The terminal Linux and Windows snapshots
now preserve those records only when the NuGet content hash and package
archive hash match the desktop snapshot. Both offline snapshot checks passed
(38 locked packages, 44 retained texts). The clean `1.1.0-dev.terminal.13`
tar and deb SBOMs passed with 306 and 308 exact payload files respectively;
`sha256sum -c` passed for both packages and both SBOMs. The deb SHA-256 is
`baa3b0cf4f4d53c4c68330049d17ddf6dd2a955e6a708af8c8b222f872597e34`.
It was built from `df09839ed8e52d035d0728df5ae9b4167cd78089` and
cleanly installed after purging the previous version on the disposable
Hyper-V Ubuntu 24.04 guest. `dpkg-query` reports
`filecat-tui 1.1.0~dev.terminal.13`, and `--version` names that exact source
commit and Terminal.Gui 2.6.0. Both machine guard endpoints are root:root
0644.

The guest's `7.0.0-1017-azure` kernel reports Landlock ABI 8 and delegates
`cpu memory pids` to ordinary user 1000. A plain `ssh -tt` login placed the
installed FileCat in `/user.slice/user-1000.slice/session-353.scope`. The
previous `.12` build falsely called this Pack route ready. The `.13` preflight
checks its own cgroup and instead shows why the worker cannot migrate from
that sibling scope. Enter created no archive, stage or journal and left the
32-MiB source unchanged. The session exited normally.

The installed `.13` command, run through `systemd-run --user --pty --wait
--collect`, entered `user@1000.service/app.slice/run-u0.service`; Pack
produced a ZIP whose member SHA-256 equals the source and one Completed
archive journal. The actual `--archive-linux-worker` process was observed
inside its fresh `filecat-archive-<nonce>` cgroup with `memory.max=805306368`,
`memory.swap.max=0`, `pids.max=128`, and depth/descendant limits zero. The
same PID was subsequently observed with `NoNewPrivs: 1` and `Seccomp: 2`;
its exe link became unreadable to the peer after it made itself
non-dumpable. The cgroup was removed after the process and systemd-run
exited. The same positive Pack result passed through a private tmux pane;
on this guest an attached pane was placed in
`user@1000.service/tmux-spawn-<id>.scope` even without an explicit
systemd-run wrapper. The tracked
`eng/TerminalHostComparison/test-installed-archive-worker.py` reproduces the
three routes with private fixtures and a disposable-machine opt-in.

The `.13` installed terminal regression passed copy byte/journal checks,
Trash/Undo, typed deletion, terminal restoration and paired launch behavior.
The installed tmux regression passed search, checksums, compare, bulk rename,
archive browse/extract and reattachment. The package is qualified for the
observed Ubuntu service/tmux writer routes and explicitly refuses the
observed direct SSH route. Other Linux installs and independent
capability-removal fixtures, mixed-version live
device exclusion, and final Mac/Windows qualification remain release gates.

Ubuntu native archive-worker enforcement follow-up (3 December 2026). Main
was fetched before this slice and remained `a931a7fab0a50102581665a21b52eaff53b67d4b`.
The repository's `FileCat.WorkerProbe` was published self-contained for
Linux x64 inside this worktree, checksum
`dfbf5bb99dcddb45a911c6d644fe5aea942bcc0cdd676339e83375ce604cc718`,
and extracted as the ordinary user on the guest's ext4 `/tmp` (no links).
The guest needs no .NET SDK for these test-only entry points. Under
`systemd-run --user --pipe --wait --collect`, the authority probe reported
all 15 filesystem, network, process, descriptor and parent-control denials
true, left its source bytes and target state intact, exited 0 and removed its
cgroup. The CPU probe started a busy child, then observed exit 137 after
1,020.944 ms of CPU time and removed the controller. The memory probe first
touched a healthy 64 MiB, then an unmanaged over-limit allocation ended the
child at exit 137; native `memory.peak` was exactly 805306368 bytes and
`memory.events` reported `oom_kill 2`. The controller was removed. The main
thread lifetime guard separately printed `MAIN-EXIT-DENIED=True`.

The tracked `eng/TerminalHostComparison/test-linux-archive-parent-death.py`
ran the repository probe under the user service, held a pidfd for its exact
worker and checked that a deliberate parent `_exit(90)` killed that child.
It verified the controller had no process or populated event, rechecked its
native identity, then removed only that empty private cgroup. The same test
passed against the revised probe bundle. These observations qualify
parent-death, CPU and charged-memory enforcement and the tested authority
boundary on this Ubuntu service lane. A broader distro/kernel matrix and
independently induced capability-removal fixture remain release work.

Linux nested folder-copy review checkpoint (3 December 2026). Main was
fetched before this slice and remained
`a931a7fab0a50102581665a21b52eaff53b67d4b` with no incoming commits.
The shared F5 draft now captures the native identity, mount and metadata of
each selected Linux source folder and each nested source folder, plus the
presence and identity of every mapped destination folder. A 10,000-folder,
100,000-entry and 512-level review budget keeps preparation bounded. The
executor rechecks every source folder before its copy, refuses a newly
occupied destination name and refuses a disappeared or substituted merge
folder before it writes into that folder. Existing-folder counts in the
terminal review include nested merges. A root folder that conflicts with a
file can still take Keep Both: its fresh sibling is claimed through the
reviewed native parent, and descendants may be created only beneath that
owned root, while a later occupant at a descendant name is refused.

WSL Ubuntu 24.04 ext4 shared-draft tests passed 24 with two Windows-only
skips, including exact nested merge bytes, queued destination replacement,
late file/folder occupants, nested source replacement with an unchanged
root, and Keep Both under the approved new name. The new terminal 80x24
folder-merge fixture passed with the previous root fixture (2/2), observing
the two reviewed existing folders, exact source/destination bytes, an
unchanged destination sentinel and a Completed journal. Windows shared
draft tests passed 11 with 14 Linux-only skips. Windows desktop transfer
destination and working-set adapter regressions passed 27/27. WSL desktop
transfer destination and working-set regressions passed 22 with five
Windows-only skips. Final installed Ubuntu and Mac package checks need a
fresh package built from this
checkpoint; the installed `.13` gate above describes the earlier source.

WSL human-check refresh after nested folder binding (3 December 2026).
The requested fetch of `origin main` was attempted before this slice but
the remote returned `ERROR: Your account is suspended`; it did not update
`origin/main`, which remains `a931a7fab0a50102581665a21b52eaff53b67d4b`.
The isolated WSL clone published the self-contained Linux x64 human-check
apphost from `1741af47caf83b23f9de039255e3011ba8b3af65` at
`.tmp/human-check/builds/1741af47/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0; the tarball
SHA-256 is `0a333c6c713bf82d39bfb19aa51992d981c1f27a7d0f6e0c43c3e6dd4870c00b`.
The bare 80x24 PTY startup and F10 exit passed. The isolated copy,
Trash/Undo, typed delete, permission and journal workflow ended `RESULT
PASS`, as did editor/shell handoff and terminal restoration. No
`filecat-tui` process was running when the superseded `879ee146` WSL build
was removed. The ignored human-check guide points to the new executable;
separate Mac and Windows artifact directories remain.

Keep Both conflict-name binding checkpoint (3 December 2026). The requested
fetch of main was attempted again before this slice; the Git remote returned
`ERROR: Your account is suspended`, so no new main commit was available.
The shared transfer executor now retains the exact sibling names displayed
in a conflict question. If the suggested name is taken while the worker
waits, Keep Both refuses before copying or renaming an item, instead of
quietly choosing a different name. Automatic conflict policies still choose
the first available sibling when they execute because they showed no
individual name. This applies to incoming copies and moves, existing-item
renames, and folder conflicts. WSL shared-draft tests passed 26 with two
Windows-only skips; two new delayed-answer cases checked unchanged source,
original destination and late occupant bytes, only the two expected target
files, and no copy-artifact or rename receipt. Windows shared-draft tests
passed 13 with 15 Linux-only skips. Windows desktop transfer, working-set
and background-decision tests passed 35/35; WSL terminal folder-copy tests
passed 2/2. Native binding of an existing Unix conflict object during a
Keep Both rename is a separate follow-up; this checkpoint binds its new
name, not yet that object's identity.

Native Unix Keep Both existing-item binding (3 December 2026). Main fetch
was attempted before this slice and failed with the same account-suspended
remote response. A conflict question now captures the existing Unix item
before it waits. On a reviewed Linux or macOS transfer, Keep Both Existing
requires that item's metadata and native identity still match, resolves its
parent from the reviewed destination or a created-folder receipt, and uses
the Unix adapter's no-replace, identity-bound rename with both native parent
identities checked through held directory handles. There is no pathname
rename fallback on this route. A parent or item changed during the question
refuses before the rename intent. A native rename that cannot prove rollback
now marks its journal outcome uncertain and requires recovery. The existing
rename intent remains durable for every platform.

On WSL ext4, the shared draft class passed 28 with two Windows-only skips,
and the additional nested-folder Keep Both Existing case passed 1/1 with
exact old/new bytes and a Completed journal. The native Unix removal/rename
class passed nine with one opt-in non-native-filesystem skip; its new case
refused a wrong parent identity and then moved the same item under the
approved parent. A substitution while the conflict waited left the reviewed old
file at its retired name, the substitute at the original name, and the
source unchanged with no rename intent. Windows shared draft tests passed
13 with 18 Linux-only skips. Native Windows reviewed-copy/removal tests
passed 57/57. Windows desktop transfer, working-set and background-decision
tests passed 35/35; WSL desktop equivalents passed 30 with five
Windows-only skips. Mac native behavior and a current clean installed
artifact remain qualification gates.

Latest WSL human-check refresh (3 December 2026). The requested main fetch
was attempted and again refused by the suspended Git account. The isolated
WSL clone published the self-contained Linux x64 apphost from
`d1dd6215c17019734d47626735b086b3b3608e0c` at
`.tmp/human-check/builds/d1dd6215/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit and Terminal.Gui 2.6.0; the tarball
SHA-256 is `f12dd70d61c051c6dc184506b17054dadc1f22d4595e4d849e4e76602e8e1f51`.
The bare 80x24 PTY startup and F10 exit passed. The isolated filesystem,
permissions, Trash/Undo, typed delete and journal workflow and the
editor/shell handoff both ended `RESULT PASS` with terminal mode restored.
No `filecat-tui` process was running when `1741af47` was removed. The
ignored human-check guide points to this sole runnable WSL build, with
Mac and Windows test artifacts kept separately.

Ubuntu 24.04 installed archive-worker negative capability gate (3 December
2026). In the disposable Hyper-V guest, the installed `1.1.0~dev.terminal.13`
terminal ran under a delegated user service with
`SystemCallFilter=~landlock_create_ruleset` and
`SystemCallErrorNumber=EPERM`. Independent syscall probes in unfiltered and
filtered user services returned Landlock ABI 8 and `-1/EPERM`, respectively.
The 80x24 PTY Pack workflow reported `Archive writing requires Landlock ABI 8
or later. Landlock is unavailable.` and `Pack unavailable`; the source bytes
remained intact, and no archive, stage or journal was created. The terminal
and user service exited normally, and no archive cgroup remained. The gate
driver's `--deny-landlock` lane ended `RESULT PASS`. This verifies capability
loss induced by an independent syscall filter on the installed build; it does
not substitute for a clean install of the final candidate or a kernel whose
native Landlock ABI is below 8.

Linux nested file-source binding (3 December 2026). The requested main fetch
was attempted before this slice; GitHub refused it with `Your account is
suspended`, so `origin/main` remained `a931a7fab0a50102581665a21b52eaff53b67d4b`.
The shared folder-copy review now retains each ordinary child or link's
identity, mount and metadata, plus a bounded set of exact child names for
each source folder. The Linux executor compares membership and child reviews
before it creates an output folder, then compares each item again before
copying. Its held source descriptor is checked against the review before
bytes are written. A same-size, same-time replacement with a different
inode and a newly added child, with the folder timestamp restored in both
cases, left the destination empty and created no copy artifact or directory
receipt. A folder containing a link still copied its ordinary child and
reported the link as skipped. Source-tree review retains the existing
100,000-entry, 10,000-folder and 512-level bounds; child-name lookup uses
sets so one wide folder does not make execution quadratic. The WSL ext4
shared draft class passed 32 with two Windows-only skips, terminal folder
copy passed 2/2, and WSL desktop destination, working-set and background
decisions passed 30 with five Windows-only skips. Windows shared draft
passed 13 with 20 Linux-only skips, and desktop adapter regressions passed
35/35. Reviewed cross-volume F6 keeps its existing separate route. This
checkpoint does not clear final installed-package, mixed-version or
Mac/Windows release gates.

Latest WSL human-check refresh (3 December 2026). The isolated WSL clone
published the self-contained Linux x64 apphost from
`72868c36f8be3f06ac7690156996e34bdf574d0d` at
`.tmp/human-check/builds/72868c36/filecat-tui-linux-x64/filecat-tui`.
`--version` names that exact commit, Terminal.Gui 2.6.0 and the human-check
label. Its tarball SHA-256 is
`8f03089d9e25a075d81f91a9d75d22c253fd106f2cf6e55039ca60c2cd0a37b0`.
The bare 80x24 PTY reached panels and F10 exited 0; the isolated copy,
Trash/Undo, typed delete, permission and journal workflow ended `RESULT
PASS` with terminal mode restored, as did editor/shell handoff. No
`filecat-tui` process was running when the superseded `d1dd6215` WSL build
was removed. The ignored human-check guide points to this sole runnable
WSL build; Mac and Windows artifact directories remain separate.

WSL build-output location correction (3 December 2026). A clean WSL checkout
of this branch now lives under this worktree at `.tmp/wsl-source`, with its
Linux `obj`/`bin` outputs there. Against real ext4 test folders, its shared
draft class passed 32 with two Windows-only skips, terminal folder copy 2/2,
and desktop destination, working-set and background decisions 30 with five
Windows-only skips. The ignored human-check
scripts now use the same worktree-local checkout and publish staging under
`.tmp/human-check`; their syntax checks passed. Earlier isolated `/tmp`
builds supplied the wider WSL results above, while all source edits and
commits stayed in this worktree. The failed mixed-OS MSBuild output probes
were removed from the primary checkout after each target path was verified.

Worktree-local WSL human-check refresh (3 December 2026). The requested main
fetch again returned `Your account is suspended`; cached `origin/main` stayed
at `a931a7fab0a50102581665a21b52eaff53b67d4b`. The corrected helper
built the self-contained Linux x64 apphost from
`1bc8f44b4e672f0ef5f90a54c3a077d54c064a94`, with restore, `obj`,
`bin`, publish staging, tar staging and the final runnable all under this
worktree. `--version` names that exact commit and Terminal.Gui 2.6.0; the
tarball SHA-256 is
`b499fada4dda91aabfef94ffc14fde8fe3d7330f790c8cc80652d3a5444bf530`.
The bare 80x24 PTY reached panels and F10 exited 0; the isolated copy,
Trash/Undo, typed delete, permission and journal workflow and editor/shell
handoff both ended `RESULT PASS` with terminal mode restored. No terminal
process was running when the superseded `72868c36` WSL runnable was removed.
The ignored guide points to the sole WSL runnable at
`.tmp/human-check/builds/1bc8f44b/filecat-tui-linux-x64/filecat-tui`;
Mac and Windows artifacts remain in separate directories.

Real 10,000-root identity-preparation gate (3 December 2026). The new
`pty-copy.py --case identity-prepare-10k` fixture created 10,000 ordinary files
on WSL Ubuntu 24.04.4's ext4 `/tmp` (`/dev/sdd`), waited until End displayed
the final real provider row, marked all 10,000, and opened F5 100 times through
an 80×24 loopback OpenSSH client and a real Linux PTY. The private Release host
was built from source commit `1bc8f44b4e672f0ef5f90a54c3a077d54c064a94`
in this worktree's `.tmp/wsl-source`; it identifies Terminal.Gui 2.6.0 and ran
with the local .NET 10.0.1 runtime. The first review showed the exact count,
destination suggestion and disabled Start while source identities were being
prepared. Each ready review showed the first exact source/target mapping;
Escape left the destination and journal empty. Normal exit removed session
scratch. The 100-sample evidence in `.tmp/scale-evidence/identity-prepare-10k.json`
records cold F5-to-first-review 178.43 ms, cold Start-ready 832.51 ms, warm
first-review p95 156.25 ms, warm Start-ready p95 673.11 ms and worst ready
832.51 ms. Peak process RSS was 152,080 KiB. This meets the plan's ≤8 s real
10,000-root preparation threshold on this filesystem. The transport is
loopback SSH without controlled 50 ms RTT; it does not clear that transport
gate or the two parallel million-entry generated-model cases. The run did not
submit or copy 10,000 roots, so it tests review identity preparation, not
large-job execution.

Large-directory panel header (3 December 2026). Unfiltered panels now show a
running item count while the listing loads and a settled item count afterward;
the filtered heading retains its existing shown/total count. At 80×24 a real
10,000-file ext4 SSH PTY screen displayed `Name [name↑] 10,000 items` beside
the intact first visible filename, and the empty destination displayed `0
items`. The private Release host rebuilt inside `.tmp/wsl-source`; the SSH PTY
`small` fixture passed matching copy bytes and a completed journal, while the
10,000-root review passed two samples with Escape leaving destination and
journals empty. The 100-sample timing above precedes this header-only change;
its gate is not being re-claimed from the two-sample rerun.

Latest WSL human-check refresh after the panel-header change (3 December
2026). The self-contained Linux x64 build from
`ecb1038f6743b149e904e3b223cb3ae599938a39` lives at
`.tmp/human-check/builds/ecb1038f/filecat-tui-linux-x64/filecat-tui`.
Its tarball SHA-256 is
`a96568ce530a7afa9f1371b8cc1da73509e854ffa98fea6a8a54896a1cc9c4c9`.
The worktree-local WSL clone supplied source and `obj`/`bin`; restore cache,
CLI home, publish and tar staging also remained beneath this worktree. The
packaged executable reported the exact commit and passed the bare 80×24 PTY
launch/F10 check, disposable copy and completed-journal workflow, Trash/Undo,
typed permanent deletion, permission review, editor and shell handoff, and
alternate-screen/keyboard-mode restoration. No process used the old WSL
`1bc8f44b` runnable when it was removed. The ignored human-check guide now
points at `ecb1038f`, the only WSL runnable under `builds`; separate Mac and
Windows artifacts remain.

Controlled SSH round-trip latency (3 December 2026). The package-0 PTY harness
can now relay the loopback SSH byte stream through an isolated 25 ms hold in
each direction (`--rtt-ms 50`); it changes no host networking. The existing
100,000-real-entry sparse-mark case now waits for the completed listing and
returns focus to its marked file after Space, whose mark action advances focus.
That correction prevents a stale next-row frame from becoming a timing sample.
On WSL Ubuntu 24.04.4/ext4, the private Release host built from
`ecb1038f6743b149e904e3b223cb3ae599938a39` (Terminal.Gui 2.6.0, local
.NET 10.0.1 runtime) ran one cold and 100 warm client-observed samples at
80×24. With the 50 ms configured relay, navigation p95 was 118.93 ms, F5
first-review p95 102.94 ms, and Start-ready p95 138.60 ms; cold times were
79.64, 130.74 and 169.14 ms. The run emitted 635,189 bytes with 133,860 KiB
process peak RSS in `.tmp/scale-evidence/rtt50-sparse/`.
The matching zero-delay 100-sample control gave 73.99, 50.19 and 89.79 ms,
respectively, in `.tmp/scale-evidence/rtt0-sparse/`. Both cancelled without
destination or journal writes. The real 10,000-root case at the same 50 ms
relay passed one cold and 100 warm reviews: cold first review 187.58 ms, cold
Start-ready 1,023.76 ms, warm first-review p95 210.61 ms, warm Start-ready
p95 783.04 ms, worst ready 1,053.22 ms and peak RSS 149,620 KiB. Every review
showed the exact first source/target mapping and cancelled without writes;
session scratch was removed on exit. Its record is
`.tmp/scale-evidence/rtt50-identity/`.
These pass the plan's sparse SSH navigation, first-review and ready limits and
the 10,000-root preparation threshold on this runner. The relay controls
round-trip delay on one host; it does not model packet loss or qualify a
physical remote link. Local-PTY dense/spilled model latency, the two parallel
million-entry generated models, filtered/hidden-mark distributions, formatting
counts, UI-stall and full memory-budget comparisons remain open before the
complete package-0 scale claim.

Direct local PTY latency (3 December 2026). The same client-side 80×24 screen
and key driver can now launch the private host on its controlling PTY without
SSH (`--local-pty`), checking that its keyboard modes are restored on exit.
On the WSL Ubuntu 24.04.4/ext4 runner and `ecb1038f` Release host, the
100,000-entry sparse-mark case passed one cold and 100 warm samples:
navigation p95 41.31 ms, F5 first-review p95 49.54 ms, Start-ready p95
88.64 ms; cold times 42.06, 73.89 and 83.27 ms. It emitted 635,189 bytes
with peak RSS 134,376 KiB (`.tmp/scale-evidence/local-sparse/`). The real
10,000-root local case passed one cold and 100 warm reviews: cold first
review 105.24 ms, cold Start-ready 755.20 ms, warm first-review p95
131.70 ms, warm Start-ready p95 958.33 ms, worst ready 1,462.52 ms and
peak RSS 150,552 KiB (`.tmp/scale-evidence/local-identity/`). Every review
showed the exact first source and target; Escape left destination and
journals empty, normal exit removed session scratch, and the local PTY modes
were restored. These real-fixture local navigation and F5 timings pass the
plan thresholds. They do not establish the still-open generated-model,
filtered-mark, UI-stall or aggregate memory gates.

Two parallel million-row terminal models (3 December 2026). The private
`FileCat.Terminal.PrivateHost` can now generate exactly 1,000,000 descending
names in each panel while using a 16 MiB per-listing store budget and a shared
1 MiB index budget. The installed entry does not use this private provider.
On Ubuntu 24.04.4 WSL/ext4, the 80×24 client observed both panels settle in
5.33 s locally and 5.18 s over the controlled 50 ms SSH relay. Each had a
spilled store; six external index files were present, with 238,000,120 bytes
of named scratch at the settled sample. The generated names have no filesystem
entries. All F5 reviews refused their absent source, left destination and
journals empty, and normal or early exit removed all session scratch.

`eng/TerminalHostComparison/pty-scale.py` ran no marks, ten sparse marks and
500,000 even-name marks on each panel, with and without filters hiding marks,
one first attempt and 100 warm navigation/F5 samples per case. The filters
showed the expected visible names; reviews counted exactly 1, 10 or 500,000
roots and the hidden-mark review named all 500,000 hidden marks. Local PTY
navigation p95 ranged 39.58–41.30 ms; sparse first review p95 was at most
49.75 ms and dense first review p95 at most 208.57 ms. The corresponding
controlled-SSH maxima were 127.12, 126.30 and 245.28 ms. Missing-source
validation finished with Start/Queue disabled; its worst warm p95 was
348.49 ms locally and 387.55 ms over SSH. Worst observed arrow response was
73.42 ms locally and 131.92 ms over SSH. Per-case byte counts and cold
attempts are in the ignored
`.tmp/scale-evidence/synthetic-local/two-million-terminal.json` and
`.tmp/scale-evidence/synthetic-rtt50/two-million-terminal.json` records.
Early-navigation records under `synthetic-early-local` and
`synthetic-early-rtt50` show Down, PageDown and a safe F5 wait while enumeration
was still running, followed by empty scratch, destination and journal after
F10. The PTY driver checked terminal mode restoration.

The terminal process reached 372,352 KiB resident locally and 372,596 KiB
over SSH. A two-model `eng/ListingScale` control with the same 16 MiB/1 MiB
budgets and 32-character names reached 345.2 MiB peak resident, so the
terminal's measured increment was below the plan's 128 MiB UI/selection
allowance. `ListingModel.Retirement` now makes cancelled worker cleanup
awaitable; terminal shutdown drains it. The focused Windows Core retirement
group passed 14/14 and desktop panel-lifetime/transfer regressions passed
31/31. Linux Core retirement and listing groups passed 12/12 and 30/30.
The full Linux terminal suite passed 271 with three platform/install skips.
Two Find review tests had expected an older folder-summary phrase; their
assertions now match the displayed destination-folder summary while still
checking the exact copied bytes and completed journal.

The subsequent UI slice makes the active panel's refresh explicit in the
header and status line, with its sort marker retained. F5 says it waits for
the listing to settle. Filtered headings keep the exact visible/total count
at the right edge at 80 columns, including `500,000/1,000,000`, while
truncating the mask first. The rendering test confirms a full 80×24 frame
formats 18 visible rows per panel, including after paging; the draw loop
cannot exceed the panel height. Non-UTF-8 terminals map the refresh glyph to
`R` without changing the layout.

Updated `pty-scale.py` records the active target refresh separately from a
settled first F5 and samples scratch every 100 ms through listing, refresh and
exit. With 100 warm samples in all 12 cases, local navigation p95 was at most
41.67 ms, sparse first F5 p95 49.12 ms, dense first F5 p95 178.28 ms and
missing-source readiness p95 321.32 ms. The corresponding 50 ms SSH maxima
were 126.31, 125.20, 244.25 and 386.69 ms. The first row appeared in
2.12 s locally and 2.00 s over SSH; both panels settled in 5.59 s. Activating
the target visibly refreshed it in 2.38 s locally and 2.67 s over SSH, before
the cold F5 sample. Continuously observed scratch peaked at 353,000,172 bytes
during a refresh, above its 238,000,120-byte settled sample, and returned to
zero on exit. Peak resident memory was 368,940 KiB locally and 372,392 KiB
over SSH. Per-case input-to-client latency, bytes emitted, scratch counts and
cleanup are in ignored `.tmp/scale-evidence/ui-local-100/` and
`.tmp/scale-evidence/ui-rtt50-100/`.

`pty-crash-scratch.py` killed only a disposable private fixture with SIGKILL
after both million-row panels settled, inspected the 10 regular listing files
left in its one private scratch session (238,000,120 bytes), removed those
specific files, reopened the fixture, and confirmed scratch, journal and
destination at baseline after normal exit. Its ignored record is
`.tmp/scale-evidence/ui-crash-cleanup/crash-cleanup.json`. The full Linux
terminal suite then passed 274 tests with three platform/install skips. A
one-line heading correction to retain the sort marker during refresh was
followed by a rebuilt Release host and all 12 live local PTY smoke cases.

Current clean Ubuntu package and installed worker lanes (3 December 2026).
The source for the installed candidate is
`b5e7de73bc2faf4aed5562f2d33d9df7f9208f78`. The first worktree-local
package build on WSL's ordinary `/mnt/e` view failed its mode gate because
DrvFS reported staged files as 0777 despite `chmod`. A second, isolated
metadata-enabled E: view preserved Linux modes while keeping every build
output physically inside this worktree. The package script now normalizes
regular payload files to 0644 and makes only the apphost, `createdump` and
native `.so` files executable. Both the tar and deb show the expected 0644
managed assembly/license and 0755 launcher/native modes.

Clean `1.1.0-dev.terminal.15` tar and deb SBOMs passed with 306 and 308 exact
payload files, 38 locked NuGet packages, 44 retained notice texts and 224
runtime files matched to their restored archives. All four entries in
`SHA256SUMS-terminal-1.1.0-dev.terminal.15-linux-x64` passed. The deb SHA-256
is `2073cf8e0bd7be68c9a69333f100280fe8c9fa689b794931fe2ae689d7e4b57b`;
the tar SHA-256 is
`b318e5e14552570a4d89461709aab4c0d952e8003fb408b453c6e945c083a123`.
Windows OpenSSH reached the dedicated Hyper-V Ubuntu 24.04 guest using its
pinned key; WSL's NAT route to that guest timed out. The transferred package
hashes matched. After purging the guest's earlier `.13` package, the clean
deb/tar lifecycle passed 92 checks and zero failures: the older desktop
Breaks relation, guard provisioning, command and no-TTY behavior, reviewed
copy bytes and journal, Trash/Undo, typed deletion, search/compare/archive
workflows, native dependency mapping, two cooperating sessions, uninstall,
and the tarball's real PTY workflow. The ignored evidence is
`.tmp/packaging/vm-run15/install.log`.

The `.15` deb was reinstalled on that disposable guest for archive worker
qualification. Direct SSH refused Pack before creating an archive, stage or
journal. A delegated user-service PTY and a private tmux pane each published
the reviewed ZIP with matching source bytes and a Completed journal. The
observed worker PID occupied its private cgroup with memory.max 805306368,
memory.swap.max 0, pids.max 128 and zero child/depth limits; the same PID was
observed with `NoNewPrivs: 1` and `Seccomp: 2` after its explicit
`--archive-linux-worker` role had been read. The first service run missed
the short role-reading window and failed that one observer assertion; an
unchanged rerun captured both facts and passed. An independent user-service
syscall filter made Landlock return EPERM, and the installed app refused Pack
without an archive, stage or journal. All routes left no archive cgroup on
exit. The four ignored lane logs are under `.tmp/packaging/vm-run15/`.
The guest and installed `.15` package are retained for further qualification;
no VM cleanup has been performed. Mixed-version live-device exclusion,
Mac/Windows final artifacts and broader Linux kernel qualification remain
open release gates.

Mac terminal UX check (3 December 2026). A self-contained osx-arm64 human-check
host from `ecc37ef0f66bdc6a56e41b605bf9d91d9fb99b42` was cross-published
inside this worktree, transferred to a private `/tmp/filecat-tui-ecc37ef0`
directory on the Apple silicon Mac, ad hoc signed for local execution and
verified with `codesign --verify --strict`. The 80×24 PTY checks passed with
both the terminal's indexed palette and `COLORTERM=truecolor`: real copy and
internal-clipboard bytes, Trash and Undo, typed permanent-delete consent,
long-path properties, completed journals, no stray permission journal,
normal exit and terminal mode restoration. The truecolor warning header used
the Terminal theme's `e1a6a9` warning tone on `202223` charcoal. A separate
PTY handoff check passed editor save, child Ctrl+C, shell return and terminal
restoration. macOS Properties now says read-only and omits the Linux-only
mode-edit action. Ignored client evidence is under `.tmp/human-check/mac-run726/`.
This ad hoc signed human-check executable is a UX candidate, not a clean
quarantine-marked or notarized macOS release package.

Source-bound Linux package and installed Ubuntu rerun (4 December 2026).
The first later package, `.16`, was disqualified: its SBOM named the worktree
source while its installed `--version` named local `main` because SourceLink
could not resolve this Windows worktree's gitdir through WSL. The Linux package
script now supplies `SourceRevisionId` explicitly and stops before packaging
unless the published apphost reports that exact full commit. Corrected `.17`
reports `1.1.0-dev.terminal.17+fa375e85af51dab373336cadefa216625efaf34a`
and Terminal.Gui 2.6.0. Its tar/deb mode, locked restore, SBOM, retained
license, runtime-file and SHA256SUMS checks passed. The Ubuntu guest's clean
install and `.16` to `.17` upgrade lifecycle passed 98 checks with no failures,
including guard identity, real PTY copy bytes and Completed journal, Trash and
Undo, typed deletion, archive inspection and uninstall/purge. Evidence is in
ignored `.tmp/packaging/build17.log` and `.tmp/packaging/vm-run17/install.log`.

The installed `.17` archive worker refused a direct SSH Pack without a stage,
archive or journal. A delegated user service and tmux pane each published the
reviewed ZIP with matching bytes and a Completed journal under the observed
private cgroup limits (805306368 bytes memory, zero swap, 128 PIDs) and
`NoNewPrivs: 1`/`Seccomp: 2`. The first tmux observer missed the short role
transition; an unchanged rerun captured it and passed. Denying Landlock in the
service route refused Pack before a stage, archive or journal. The four lane
logs are under ignored `.tmp/packaging/vm-run17/`. The dedicated VM retains
the installed `.17` package for review and will be removed only after the
owner's cleanup approval. The archive-writer changes cited by the terminal
plan are present on local `main`; this branch's additional Linux cgroup fix
was exercised by the installed worker routes.

The exact `99e690f0bb776cc3fb2270924b4251c34713d565` human-check source
passed fresh private PTY checks in WSL, on the Apple silicon Mac and in the
Hyper-V Ubuntu guest. They covered 80-column panels and help, 60-column F5/F6
reviews and cancellation, source/target labels, real copy bytes and journals,
Trash/Undo, typed deletion, clean terminal restoration and editor/shell
handoff. The Mac also passed indexed and truecolor palettes, including the
desktop Terminal theme's charcoal background and warning tone; its private
binary was ad hoc signed for the test. At that checkpoint, the WSL build
directory contained its Linux runnable under `.tmp/human-check/builds/99e690f0/`.
Ignored receipts are `.tmp/human-check/99e690f0-*.log`,
`.tmp/human-check/mac-run99/` and `.tmp/human-check/vm-run99/`.

Final regression and UX pass (4 December 2026). The Windows App regression
run, excluding Git and one ordinary long-path case for the physical-path
fixture, passed 3,852 tests with 328 platform skips. Those excluded cases then
passed separately on the short `T:` fixture: 148 passed, seven skips. The
other Windows xUnit projects passed Application 23/21, Core 11,299/1,508,
Platform.Windows 1,658/1,065, Remote 2,607/220, Rendering 994/11 and
Terminal 59/219 (passed/skipped; zero failures in each final run). After a
locked Linux restore, the current-head WSL Terminal suite passed 275 tests
with three platform skips. The logs are in ignored `.tmp/final-suite/`.

The E: worktree drive has compressed ancestors and its native Windows storage
query refuses some test fixtures. The initial Windows native suites therefore
reported environment failures. Focused native fixtures and full Core,
Platform.Windows and Rendering suites passed when their disposable temp roots
were on the local C: NTFS volume; test commands, build outputs and logs stayed
in this worktree. The temporary changes to ancestor directory compression
flags were restored to their original values. Git for Windows' MSYS named
objects were denied in a sandboxed App subset run; the same cases passed with
native subprocess permissions. Neither environment failure was counted as a
product pass. A fresh read of the captured 60x18 F5/F6 review, 80x24 panel and
help frames, indexed/truecolor warning tones and ASCII/NO_COLOR fallbacks
found no low-or-higher UX issue on those tested surfaces.

Release status remains narrower than the passing daily-use checks. A
mixed-version, machine-enforced interlock against a dormant legacy live-device
writer has not been proved, so live-device scan remains unavailable in this
terminal route. The Windows 11 VMware guest is unusable, and a signed,
installed Windows console ZIP has not passed its clean artifact checks. The
Mac test used an ad hoc signed private host; Developer ID signing,
notarization and quarantine-marked clean launch have not passed. The Ubuntu
24.04 x64/ext4 clean `.17` install and archive-worker confinement checks pass
on the dedicated guest, but other Linux kernels and session policies are not
qualified. Local `main` (`83d6c571d4cb884348da2770c6f46cb915c29db7`)
is an ancestor of this branch. Remote fetch/push remains unavailable because
the Git server reports `Your account is suspended`; no merge or publication
has been performed. The guest VM remains available for review until the owner
approves cleanup.

Windows and Mac artifact source binding (4 December 2026). The two remaining
terminal package scripts now pass their full Git source commit to MSBuild's
`SourceRevisionId` and refuse to package if the published executable's
`--version` names a different commit. PowerShell parsing and bash syntax
checks passed. The Windows builder produced the unsigned
`1.1.0-dev.terminal.18` win-x64 ZIP from
`99ef310ab33ebaf5b8ae06317ca1fee341fa27fe`. Its executable named that
exact commit and Terminal.Gui 2.6.0; both SHA256SUMS entries passed. A fresh
extraction contained exactly the 300 files named in its SPDX SBOM, and every
extracted SHA-256 matched the SBOM. The extracted executable returned its
version and help without a guard, and a redirected no-PTY launch refused with
exit 2 before opening state. `Get-AuthenticodeSignature` reports `NotSigned`,
so this is an internal package check, not a Windows release pass. The build
and extraction evidence is in ignored `.tmp/packaging/windows18-build.log`
and `.tmp/packaging/win18-clean-extract/`. The macOS package script has only
a syntax check for this source-binding change; a Mac-built and notarized
artifact remains an open release gate.

Narrow terminal key-bar pass (4 December 2026). A separate review of the
60x18 render found that several review and navigation pages clipped their
rightmost Esc action. Their key bars now select a shorter line at narrow
widths while keeping the fuller 80-column instructions where they fit. This
covers Help, Actions, Find, bulk rename, delete, archive operations, remote
transfers, disk usage, sync, checksums, viewer, working sets and recovery.
A private Linux fixture rendered the actual 60x18 last row across Help,
Actions, bulk rename, checksums and Find and confirmed the exit action remains
visible, with no file or journal change. The full WSL terminal suite passed
276 tests with three platform/installed-path skips and no failures after the
last footer correction; the log is ignored under
`.tmp/final-suite/terminal-linux-final.log`.

WSL human-check refresh at that checkpoint (4 December 2026). Local `main`
was already an ancestor. The WSL runnable at this checkpoint came from
exact commit `182dd6607de34e79a3dc3d4a0d218b16faf7a1f0` at
`.tmp/human-check/builds/182dd660/filecat-tui-linux-x64/filecat-tui`;
its `--version` names that commit and Terminal.Gui 2.6.0. The private
self-contained tarball SHA-256 is
`2b4dc1649cd3ee2626f9a9de5cc00bb861ad1afcf4b5c387d1e7a1de35b814fd`.
The bare WSL launch, full PTY workflow, editor/shell handoff and 60x18 Help,
F5 copy and F6 move reviews all passed with clean exits. The two narrow
reviews visibly named the source, destination and Esc cancellation; neither
cancellation wrote a target file or journal. No FileCat process was running
when the older `99e690f0` WSL runnable was removed. The ignored human-check
guide now points to `182dd660`; the distinct Mac/Windows check folders were
left in place. Receipts are ignored under `.tmp/human-check/182dd660-*.log`.

Latest Mac and guest UX rerun (4 December 2026). The Mac human-check host was
cross-published from `7ef40a4b41f812d33dce1944e241c2a68a4cd857`, whose
only change after the Linux build's `182dd660` was this evidence document.
Its transferred tarball SHA-256 matched
`9b541f4d5dbd4371684e53b0594128aba49bf1c3d1adc0c8561319d350262d00`.
The apphost was ad hoc signed, passed strict signature verification and
reported that exact source commit. With the Mac-aware PTY harness, indexed
and truecolor workflows, editor/shell handoff, 80x24 and 60x18 Help, and
60x18 copy/move reviews and cancellation all passed. The first run used the
Linux-only harness and falsely expected permission-mode editing on macOS;
its platform-aware rerun passed. The dedicated Hyper-V Ubuntu guest, reached
over its pinned SSH identity at Hyper-V's current dynamic address, ran the
`182dd660` private Linux tarball with the matching hash. The same seven PTY
lanes passed there. Both hosts showed the theme's truecolor warning
`e1a6a9` on `202223`, and the indexed warning used red. A fresh visual read
of the 80x24 panel and 60x18 copy/move captures, together with the rendered
footer test, found no remaining low-or-higher issue on those inspected
surfaces. Mac and guest receipts were copied into ignored
`.tmp/human-check/mac-run7ef/` and `.tmp/human-check/vm-run182/`.
The Mac build is still a private ad hoc signed candidate; Developer ID,
notarization and quarantine-marked clean launch remain open. The guest's
installed `.17` package and VM were not changed or removed.

Narrow panel mark-count follow-up (4 December 2026). A separate 60x18 panel
read found that the target-path line could clip the right panel's marked
count even with no marks. The line now budgets cells for the target path,
both counts and any pending F12 decision, with compact count wording only
when needed. Hidden-mark statistics are computed once per panel render.
A Linux fixture checked the actual 60x18 row before and after marking one
item on each side; the full WSL terminal suite passed 277 tests with three
platform/installed-path skips and no failures. The new private human-check
build from exact commit `c7b7c2ea8bb18d19a25634f2c7b7394cc511986b`
reports that revision and Terminal.Gui 2.6.0. Its tarball SHA-256 is
`49ed30d5163338977cff9aac78a83994f19cd8981ee3bc92b6c29a8fc184da38`.
Its bare launch, PTY byte/journal workflow, and editor/shell handoff passed;
real 60x18 PTY copy and move runs showed target, left count, right count,
source, destination and cancellation without writes. The ignored guide now
points to `.tmp/human-check/builds/c7b7c2ea/filecat-tui-linux-x64/filecat-tui`.
After checking that no WSL FileCat process remained, the older `182dd660`
WSL runnable was removed. The Mac and guest PTY captures above predate only
this platform-neutral count-row adjustment. The current-head Windows
Terminal tests passed 59 with 221 platform skips. A fresh remote `main`
fetch still failed with `Your account is suspended`; local `main` remains an
ancestor, and no push or merge was performed.

Current Windows internal ZIP and ConPTY rerun (4 December 2026). Local `main`
was already included before this slice. A locked restore and
`eng/package-terminal-windows.ps1` built unsigned
`1.1.0-dev.terminal.19` from exact commit
`8b4b6b276a8eb8471b3b247cb281b7ea32f1e279`. The ZIP and SBOM matched
their SHA256SUMS; a fresh extract had exactly the SBOM's 300 files, and every
file SHA-256 matched. The extracted apphost reported the same full commit,
returned help successfully, and was `NotSigned` under Authenticode. The
private Windows human-check host from that commit then passed the real
ConPTY replacement lane (46 checks) and the separate keep-old-aside lane
(28 checks), including reviewed move bytes, completed journals, properties,
editor/shell handoff, typed deletion and exit. The first combined run failed
one contradictory expectation because both mutually exclusive conflict
outcomes were requested in the harness; its parser now rejects that pair,
and the separate reruns passed. Neither lane touched the user's Recycle Bin.
Evidence is ignored under `.tmp/packaging/windows19-build.log`,
`win19-clean-extract/` and `windows-current-conpty-*.log`. The Windows
certificate inventory has no usable release signing identity, and the Mac
reported zero valid code-signing identities. A signed Windows installed ZIP
and Developer ID/notarized Mac archive therefore remain open release gates.

Native Mac archive rerun (4 December 2026). A clean source snapshot of
`ee826c5fe1cccd60774b368d6c9314d96d020e04` was staged under a private
`/tmp` directory on the Apple silicon test Mac. The first native `.19` build
published all DLLs, but its dependency manifest mislabeled the ten FileCat
project references as loose `reference` assemblies, so `ArtifactSbom` correctly
refused the archive. Building the same commit from physical `/private/tmp`
passed, isolating the `/tmp` path alias as the cause. Both Unix terminal
packaging scripts now resolve their source root with `pwd -P` (commit
`987c8a764a1f66a5de3b9fa17259d65841bdfd12`). A clean `.20` build from
logical `/tmp` then passed natively at reduced priority. Its manifest names
all ten FileCat dependencies as `project`; the SBOM covers 304 exact files,
38 reviewed NuGet packages and the 10.0.14 runtime pack. A fresh extraction
matched all 304 SBOM hashes and SHA256SUMS, held 402 root:wheel tar entries
with no unsafe paths or writable entries, verified all 16 Mach-O signatures,
reported the full source commit from `--version`, and passed help and manual
checks. The extracted production apphost passed 34 Mac PTY checks for copy,
journals, Trash/Undo, properties, cancellation and terminal restoration, then
28 installed-workflow checks for search, hash, compare, rename, archive
extraction, exact-name creation and exit. The tarball SHA-256 is
`845a611255b8e7dc142ce7ba37d41b0fdbd7826d2d002b7fc20eecf2b191b66b`;
the SBOM SHA-256 is
`90455cdac2b864384e9c7ad6a100afeaf4994848d37ae53367d93d4b6f45adea`.
Logs are ignored under `.tmp/packaging/mac20-evidence/`. The executable has an
ad hoc signature with no Team ID; `spctl --assess --type execute` rejected it
(exit 3). The Developer ID/notarization and quarantine-marked clean-launch
gate remains open until a release signing identity is available.

Current Linux package and Ubuntu install gate (4 December 2026). Local `main`
was an ancestor before this slice. A reduced-priority build in a private WSL
metadata mount produced `1.1.0-dev.terminal.21` from exact commit
`3dbfc082f0bdb698eb2929fde01beb77ffb41636`. All four SHA256SUMS entries
passed, the executable reported that full commit, the tar and deb SBOMs covered
306 and 308 exact files respectively, and both matched 38 reviewed NuGet
packages and the 10.0.14 runtime pack. The deb SHA-256 is
`8caf12562796fe5405729306dcc340eff6fa108ad8d7c53434a16c9870246d77`;
the tar SHA-256 is
`41c3118b089ca9f426894e2b55f46dddb6b25f24c0d87a9d93add182860d21430`.
Windows OpenSSH transferred those exact hashes over the pinned key to the
dedicated Hyper-V Ubuntu 24.04 guest. After purging its `.17` test package,
the clean lifecycle tested `.17` to `.21` upgrade with the same private state,
guard identity, no-TTY refusal, real PTY bytes and Completed journals, native
library dependencies, uninstall/purge, and the standalone tarball: 98 PASS,
zero FAIL. The verified `.21` deb was reinstalled for worker checks; `dpkg -V`
reported no changed installed files, and no FileCat process or archive cgroup
remained afterward. Direct SSH refused Pack before archive, stage or journal;
delegated user-service and private tmux PTYs each published the reviewed ZIP
with matching source bytes and a Completed journal. The observed worker occupied
its own cgroup with memory.max 805306368, memory.swap.max 0, pids.max 128 and
zero child/depth limits; the same PID reached `NoNewPrivs: 1` and seccomp 2.
Independently denying Landlock in the service route refused Pack before any
mutation. The four worker lanes passed 8, 13, 13 and 11 checks respectively.
Evidence is ignored under `.tmp/packaging/build21.log` and
`.tmp/packaging/vm-run21/`. The guest keeps `.21` installed for review and its
VM remains until the owner's explicit cleanup approval.

Installed narrow UX audit (4 December 2026). The extracted native Mac `.20`
archive and installed Ubuntu `.21` deb each passed 60×18 F5 Copy and F6 Move
reviews in a real PTY. All four screens showed the target plus both mark counts,
the reviewed source and destination, and `Esc Cancel`; cancellation left the
target and journal empty, and F10 restored the terminal. The current Mac
archive also passed the full installed PTY fixture with truecolor enabled; its
warning used the existing Terminal theme's `e1a6a9` tone on `202223` charcoal.
The captured 60-column screens were read independently after the runs and show
no remaining low-or-higher layout issue on these audited surfaces. Logs are
ignored under `.tmp/packaging/mac20-evidence/` and
`.tmp/packaging/vm-run21/`. The mixed-version live-device interlock, broader
Linux kernel/session matrix, signed Windows install and Developer ID/notarized
Mac clean launch remain separate release gates.

Windows native edit-storage qualification rerun (4 December 2026). Local
`main` was already an ancestor before this slice. The earlier SFTP F4 and
`NtFile.Rename` invalid-handle failures occurred in restricted subprocess
runs; a locked restore and normal-permission rerun used private
worktree-local E: fixtures. All 21 native directory-lease cases passed,
including new-record publication and collisions. The exact desktop SFTP F4
create/edit/commit test passed. Native desktop preparation passed 31/31; the
commit, save-copy, demand, publication and discard group passed 243/243; and
the full SFTP connection plus edit-store composition group passed 5/5, with
no skips or failures in these runs. This qualifies the tested Windows native
edit-storage route and its desktop adapter on this machine; it does not prove
other Windows filesystems, ARM64 or an installed signed release. Logs are
ignored under `.tmp/packaging/windows-edit-baseline.log`,
`windows-sftp-f4-baseline.log`, `windows-edit-preparation.log`,
`windows-native-edit-lifecycle.log` and `windows-edit-composition.log`.

Installed Ubuntu real-root preparation (4 December 2026). The disposable
Hyper-V Ubuntu 24.04 guest's verified `.21` deb ran the reproducible
`eng/TerminalHostComparison/pty-real-prepare.py` fixture in a real 80×24
Linux PTY. It created 10,000 one-byte ordinary files under its private
`/tmp` root, marked the complete set, and measured five F5 reviews. The
first usable review took 112.51–151.94 ms; Start-ready took 553.63–716.57
ms (five-sample p95 716.57 ms), below the plan's eight-second real-root
threshold. Each Escape left the destination and journal empty, normal F10
exited cleanly, and all 10,000 source files remained until fixture cleanup.
The host emitted 52,555 PTY bytes and peaked at 138,784 KiB RSS. Run with
`FILECAT_DISPOSABLE_MACHINE=1 FILECAT_PYTE_PATH=<private-pyte-dir> python3
eng/TerminalHostComparison/pty-real-prepare.py /usr/bin/filecat-tui` on a
guard-provisioned disposable Ubuntu machine. The guest record is ignored at
`.tmp/packaging/vm-run21/real-prepare-5.log`. This guest run measures direct
PTY input, while the earlier WSL records above cover 100-sample local PTY
and controlled 50 ms SSH relay performance. Neither run submits a 10,000-root
job or qualifies another Linux kernel/session configuration.

Mac terminal archive worker correction (4 December 2026). The earlier
native `.20` console archive had no `FileCatArchiveWorker` helper, and the
shared macOS worker admitted only the desktop and probe image names. The
terminal compatibility host now builds the same small App Sandbox C launcher
as the desktop, the parent and launcher admit only the exact additional
`filecat-tui` image name, and the Mac package refuses a missing helper.
Windows compilation and macOS package Bash syntax passed before the native
build. A clean native `.22` build from
`1de6a4783e982d269aa9eda6fc4d08fee4884e4c` reported that full commit;
its SHA256SUMS, 403 safe root:wheel tar entries, 305 exact SPDX file hashes,
17 strict Mach-O signatures, App Sandbox helper entitlement, help and manual
all passed. The tarball SHA-256 is
`c683412bda10b8a771b6f17d38fc5d17a83f816a89b905e21ce7e995dbc51a47`.
The extracted archive passed `test-installed-mac-archive-worker.py` in a
private real PTY: Alt+F5 admitted Pack, both launcher and worker roles were
observed, the ZIP bytes matched the unchanged 32 MiB source, one journal
ended `Completed`, no stage remained, and F10 exited cleanly. The native
`MacArchiveProcessTests` passed 14/14, including sandbox read/write/socket
and service denials, memory sampling, CPU limit, cancellation, parent death
and direct-worker refusal. A second private extraction with the launcher
withheld displayed the actionable missing-launcher reason, refused Enter
without an archive or journal, and exited cleanly. The fixture uses
`FILECAT_MAC_PRIVATE_TEST=1` and optional `FILECAT_PYTE_PATH`; receipts are
ignored under `.tmp/packaging/mac22-evidence/`. This qualifies the internal
ad hoc signed Mac worker route on the tested Apple silicon host. Developer ID
signing, notarization and quarantine-marked clean launch remain release gates.

Final narrow Pack review and human-check refresh (4 December 2026). The
native Mac `.24` archive was built from exact commit
`7d06b2f994e4011082e8efc4dbb7732fcc4298ec` in a clean private checkout.
Its SHA256SUMS passed; the tar contained 403 safe root:wheel entries, all 305
SPDX file hashes matched the extraction, and 17 Mach-O signatures passed
strict verification. The tar SHA-256 is
`b9aa4a6f87c1e17a19c9625112cfb665bb783ae5a708e84f218e8784d2cd2ff3`.
In a real 60×18 Mac PTY, Alt+F5 opened Pack, F3 displayed both complete long
paths with no clipped guidance, F3 detail could not submit, and Esc left no
target or journal. A separate installed PTY run published a ZIP whose bytes
matched the unchanged 32 MiB source, with one Completed journal, no staging
residue, observed launcher and worker roles, and clean F10 exit. No low-or-
higher layout issue remains on that audited screen. A WSL human-check build
from the same runtime commit was verified at `.tmp/human-check/builds/7d06b2f9/`.
Its bare launch, copy, Trash/Undo, typed permanent delete, private permissions
journal, editor and shell handoff, and terminal restoration passed. The older
WSL runnable was removed after checking it was not running. The Mac host has
zero valid Developer ID signing identities and `spctl --assess` rejects this
ad hoc signed archive (exit 3); release signing and notarization remain open.

Current-main dependency check (4 December 2026). Local `main` at
`83d6c571d4cb884348da2770c6f46cb915c29db7` is an ancestor of this
branch. The original checkout has no remaining uncommitted changes in the
plan's cited archive-writer files. The cited Linux isolation and backend
preflight changes are now on local `main` (the latest relevant main commit is
`270c700a9`); this branch additionally preflights whether the login can enter
the delegated user-service cgroup, with tests. The Linux archive worker
dependency is resolved in branch code and on the dedicated Ubuntu guest. A
fresh fetch from the remote still cannot be used while the Git account reports
`Your account is suspended`.

Final Linux and Windows candidate qualification (4 December 2026). Local
`main` was an ancestor before both package slices. The Linux `.24` tar and
deb were built from clean commit `a3b9e9d3ab25c8b258996e13c5d1e1f72b0c733b`
in a private WSL metadata mount. All four SHA256SUMS entries passed, and the
tar/deb SBOMs covered 306/308 exact files. The tar SHA-256 is
`49c7a50a5f4aaed47280b87cfa376901060aafd8fa8d0869bbdbcf30a67713dc`;
the deb SHA-256 is
`353f00c2f2dbaea7c1b73a53935108afd68ffd361aa7942ac9eb4b9aecc45e16`.
The dedicated Hyper-V Ubuntu 24.04 guest first purged `.21`, then passed the
`.24` clean deb/tar lifecycle (92 PASS, zero FAIL) and the separate `.21` to
`.24` upgrade with the same private state and unchanged guard inodes (98 PASS,
zero FAIL). It was left with the verified `.24` deb installed. On that exact
package the direct SSH, delegated user-service, private tmux and independently
Landlock-denied archive-worker lanes passed 8, 13, 13 and 11 checks with zero
FAIL. Positive lanes produced matching ZIP bytes and Completed journals under
the observed cgroup limits; refusal lanes left no archive, stage or journal.
Receipts are ignored under `.tmp/packaging/vm-run24/`. The actual older
desktop scanner/writer and a supported mixed-version live-device lane remain
unqualified; live-device scanning stays unavailable.

The Windows `.24` console ZIP was also built from clean `a3b9e9d3a` at reduced
priority. SHA256SUMS, clean extraction and all 300 SPDX file hashes passed;
the ZIP SHA-256 is
`4a74474e97d581d9e547dd23c447446d1c59b9f8573b00323c9583e16ef8e7a8`.
The extracted executable reported the full source commit and its Authenticode
status is `NotSigned`. The initial installed ConPTY fixture checked a private
journal folder without passing that folder to the installed app, so its one
journal assertion failed while the copy bytes and UI actions passed. The
fixture now passes `--data` for both installed and human-check builds. Its
installed default, replacement with properties/editor/shell handoff and
keep-old-aside lanes then passed 19, 46 and 28 checks respectively, zero FAIL,
including matching bytes, Completed journals and clean exits. Logs are ignored
under `.tmp/packaging/windows24-build.log`, `win24-clean-extract/` and
`win24-conpty-*.log`. A signed Windows clean install remains a release gate.

Actual legacy desktop interlock audit (4 December 2026). The original checkout
contains the 1.0.0 rc.10 Linux desktop deb, SHA-256
`1b38ebe3ab9a3c5bf144fe53e0423816ee1d50c4cd4094b20b2c74091f8669d3`.
It was inspected read-only and extracted into an ignored private worktree
folder. A small private .NET harness invoked that package's actual
`FileCat.App.SingleInstance.OtherFileCatRunning()` in WSL: it returned `true`
while the candidate terminal apphost ran in a real PTY, also after the
apphost was renamed in a separate payload, and for a live framework-dependent
`dotnet FileCat.dll` launch. All three sessions exited cleanly on F10. The
old image helper returned `true` for both the apphost and renamed apphost and
for the exact Linux `.24` published apphost bytes,
`false` for `/usr/bin/ls` and the dotnet host, and conservatively returned
`true` for the terminal's managed sidecar DLLs. Its idle WSL census returned
`unknown` because WSL has a non-system PID namespace; the positive live
results are still meaningful, but an absent-process result cannot be proven
there. The private harness and extracted package are ignored under
`.tmp/legacy-census/`.

The actual old deb was then transferred by pinned SSH to the dedicated
Ubuntu guest. With `.24` installed, `dpkg -i filecat_1.0.0_amd64.deb` exited
1 and named `.24`'s `Breaks`, but had already unpacked the old desktop payload
into `/opt/filecat`. Thus `Breaks` blocks configuration, not the presence of
a dormant executable. The unconfigured old package was immediately purged;
`/opt/filecat` disappeared, `dpkg --audit` was empty and `dpkg -V filecat-tui`
still passed. Receipts are ignored in `.tmp/packaging/vm-run24/`. This is a
concrete unresolved mixed-version live-device release gate. The terminal's
live-device route remains disabled; no public package or push is claimed from
these internal artifact tests.

Final desktop regression and fixture check (4 December 2026). At runtime
source commit `7d06b2f994e4011082e8efc4dbb7732fcc4298ec`, all seven Windows
test projects passed from an ordinary, uncompressed C: temporary root:
Application 23 passed/21 skipped, Terminal 59/222, Remote 2,607/220,
Platform.Windows 1,658/1,065, Rendering 994/11, Core 11,299/1,508, and
App 4,000/335. That is 20,640 passed, 3,382 skipped and zero failed across
24,022 discovered cases. The full App run took 41m03s. The same runtime
passed the Linux Terminal project with 278 passed, three platform skips and
zero failed. Mac's opt-in native archive-process group passed 14/14 after the
`.24` package was built. Receipts are ignored in `.tmp/final-suite/` and
`.tmp/packaging/mac24-evidence/`.

The first full App attempt exposed an environment-dependent layout fixture:
its `Path.GetTempPath()` incorporated the unusually long private runner
prefix, turning a test intended to represent an ordinary long name into a
much longer one. The full App suite passed under a short private C: root. The
layout-only fixture now constructs a stable synthetic path under the current
volume root and never creates that path. Its focused test passed again under
the original long private runner prefix and on Linux (one pass each). This
test-source change does not affect the shipped runtime. The live-device
mixed-version gate, signed
Windows and Developer ID/notarized Mac install gates, and blocked remote Git
fetch/push remain open. The dedicated Ubuntu VM is retained for review until
the requested explicit cleanup approval.

Debian pre-unpack legacy exclusion (4 December 2026). The actual desktop
1.0.0 rc.10 package exposed a limitation in the `.24` `Breaks` relationship:
an old deb could unpack its executable after a new terminal installation.
The Linux terminal deb now declares the same version bound in `Conflicts` as
well as `Breaks`. A private repack probe on the disposable Ubuntu 24.04 guest
confirmed that, with the terminal package installed, `dpkg -i` refuses the
actual old desktop deb before `/opt/filecat` is created. The original `.24`
package was restored and verified after that probe.

The clean `.25` Linux tar/deb was built from exact source commit
`e8aa18148beff89ea0164783dfdca3d4d7ec038c`. All four SHA256SUMS entries
passed; its tar/deb SBOMs cover 306/308 exact files. The deb SHA-256 is
`7844d9984a45a4cc76966167214137286b14f85c2aca94602202c6355bef409b`;
the tar SHA-256 is
`8ef092c22bfb1cce16f35551171e918d2a5f54dd9d088ff471979c8e7727ff9d`.
The clean deb/tar lifecycle passed 100 checks, zero failures, including both
install orders, the actual legacy deb, copied bytes, journals, no-TTY refusal,
dependencies, removal and tar startup. The separate `.24` to `.25` same-state
upgrade passed 106 checks, zero failures. On the exact installed `.25` deb,
archive-worker direct SSH refusal, delegated user-service and tmux publication,
and independent Landlock-denied refusal passed 8, 13, 13 and 11 checks,
respectively, with zero failures. The positive lanes matched ZIP bytes and
one Completed journal under the observed native cgroup limits; refusal lanes
left no archive, stage or journal. The guest is left with the verified `.25`
package installed and no FileCat process or archive cgroup. Receipts are
ignored under `.tmp/packaging/vm-run24/*25.log`.

This closes the demonstrated Debian package-unpack hole on the tested guest.
It does not exclude manually copied old binaries or independently installed
legacy formats, and it does not prove both live-device scan launch orders on
a supported physical device. The terminal live-device scanner stays disabled
and the broader mixed-version release gate remains open. This metadata-only
Linux package change does not alter the WSL human-check runtime or the Mac
and Windows console archives.

Earlier WSL human check (4 December 2026). The self-contained Linux x64
runnable was refreshed from committed branch source
`0156e926d0826050a02312f7fe5076d921c63fda` at
`.tmp/human-check/builds/0156e926/filecat-tui-linux-x64/filecat-tui`.
Its bare PTY launch, private copy/journals, Trash/Undo, typed delete,
permissions review, editor and shell handoff, child Ctrl+C and terminal
restoration passed. The tar SHA-256 is
`5aeee76e915d839d29a6138abf31ba4ece7296c7b805c641773539db08e80474`.
The older WSL runnable was removed after checking that it was not running;
this build was later replaced by the one recorded below.

Installed encrypted edit qualification (4 December 2026). The exact `.25`
Ubuntu deb also passed `test-installed-encrypted-edit.py` under a real user
service PTY with the 288-byte public `fixtures/EncryptedEdit.7z` vector
(SHA-256 `0986cea8be657b1806ea6b494de81a217693cf6cfab7f827112e14f6d28818d3`).
Its password is the synthetic string embedded in the fixture. The test
confirmed the masked password entry and member listing, then F4 prepared and
edited only a private working copy. The archive and journal remained untouched
through the full Commit review. Commit changed the encrypted archive with one
`Completed` journal. The old password view was retired; reopening the archive
requested a fresh password, and installed F3 showed the exact committed member
text. F10 exited cleanly and the opposite panel remained empty: nine PASS,
zero FAIL. A separate read through FileCat's archive provider decrypted the
result to `encrypted archive F4 after\n` (content SHA-256
`032fc944287b0e458b51ae4044ceb893b92c8a63201f8f980e27ef75d9850c6d`).
The tracked test is reusable on a disposable, guard-provisioned Ubuntu user
session with `FILECAT_DISPOSABLE_MACHINE=1 FILECAT_PYTE_PATH=<pyte-dir>
python3 eng/TerminalHostComparison/test-installed-encrypted-edit.py
/usr/bin/filecat-tui eng/TerminalHostComparison/fixtures/EncryptedEdit.7z`.
Receipts are ignored at `.tmp/packaging/vm-run24/encrypted-edit25-tracked.log`
and `encrypted-readback25.log`. The complete native Mac Terminal project also
passed 60 tests with 221 platform skips and zero failures from the `.24`
runtime source. The same tracked encrypted-edit fixture then passed nine
checks, zero failures, against the cleanly extracted, ad hoc signed Mac `.24`
archive in its own 100×30 PTY and private temporary tree. It checked the
same before-Commit archive and journal invariants, one `Completed` journal,
fresh-password reopening and exact F3 readback. The tracked fixture was rerun
on the Ubuntu `.25` deb after adding the Mac lane; both exact runs again passed
all nine checks. The Mac invocation uses `FILECAT_MAC_PRIVATE_TEST=1` and the
extracted apphost path. Receipts are ignored at
`.tmp/packaging/mac24-evidence/encrypted-edit-mac-tracked.log` and
`.tmp/packaging/vm-run24/encrypted-edit25-cross-platform.log`. These runs
qualify the tested Ubuntu user-service deb and extracted Mac archive paths;
Developer ID signing, notarization and quarantine-marked clean launch remain
open.

Narrow encrypted-edit UX and latest human check (4 December 2026). An
independent 60×18 PTY audit of the Mac `.24` archive found clipped F4 archive
paths, Commit consequences and the encrypted-view reopening guidance. The
terminal now wraps those consequences and guidance. F3 on the private archive
edit screen opens a scrollable, read-only evidence page with the complete
archive and member paths, private copy path, member baseline and reviewed
archive SHA-256. Enter cannot commit from that page. A second audit found
mid-name path wrapping and a clipped F3 hint; path lines now break at directory
separators, hashes are shown in readable 32-digit halves and the hint fits
60 columns. The exact source commit is
`333f89efffce15d6a7479599781755326d1165bd`.

The clean private Mac `.27` console archive from that commit passed its
SHA256SUMS and exact-source version check; its tar SHA-256 is
`82e58cea343c94b78aad0feabc850dbd7d004a901d38d5569d7e9094f5e803f8`.
The extracted archive passed nine encrypted F4 checks in a 60×18 real PTY:
private preparation and editing left the archive and journal untouched,
Commit review named the complete outcome, F3 evidence could not submit, one
`Completed` journal followed Commit, the retired password view gave full
reopening guidance, and fresh F3 showed the exact committed member bytes.
No low-or-higher layout issue remained on the audited F4, path evidence or F3
screens. Its log is ignored at
`.tmp/packaging/mac24-evidence/encrypted-edit-mac27-narrow.log`. The final
Terminal project passed on WSL (278 passed, three platform skips), Windows
(59 passed, 222 platform skips) and native Mac (60 passed, 221 platform
skips), with zero failures. The narrow archive-edit Linux fixture passed
11/11; Windows compilation had zero warnings or errors.

The latest self-contained WSL human-check executable is now
`.tmp/human-check/builds/333f89ef/filecat-tui-linux-x64/filecat-tui` from the
same runtime commit. Its bare launch, private copy and journals, Trash/Undo,
typed permanent delete, private permissions journal, editor and shell
handoff, Ctrl+C child handling, and terminal restoration passed in real PTYs.
The human-check tar SHA-256 is
`58a5b8eed43131f3febcdb5ec7ea1f2b9f8a5af5415b99416a2524d2e76c3671`.
After confirming no old process was running, the previous WSL runnable was
removed. This is the only WSL runnable under `.tmp/human-check/builds/`;
older Mac and Windows internal build folders remain there. The Mac archive is
still ad hoc signed, and Developer ID signing, notarization and a
quarantine-marked clean launch remain release gates.

Latest installed Linux candidate (4 December 2026). Local `main` remained an
ancestor before this slice. The clean `.26` Linux tar and deb were built
directly in the implementation worktree in an isolated WSL metadata mount
from exact source commit `95c35170b1b9c1b9cb22348b943877b12d740cdf`.
All four SHA256SUMS entries passed locally and after transfer to the dedicated
Ubuntu 24.04 VM. The tar SHA-256 is
`989ce640174086159241b7570e11ebb389855f5369287ad283ae6db7edcd142c`;
the deb SHA-256 is
`59e0c7f1fbbfa66d7b6e60e099ad47b62c2301ca758c6affbd4ace00bf953091`.
The tar/deb SPDX SBOMs cover 306/308 exact files. The deb declares the tested
native dependencies and `Conflicts` plus `Breaks` for pre-1.1.0 desktop
packages.

On the disposable VM, the `.25→.26` same-state upgrade passed 106 checks and
the separate `.26` clean deb/tar lifecycle passed 100, both with zero failures.
They checked actual old desktop deb refusal before unpack, unchanged guard
inodes during upgrade, command and manual, dependency-mapped native libraries,
no-TTY refusal, real PTY copy/journals, Trash/Undo, search, compare, rename,
archive browse/extract, removal and tar startup. On the final installed `.26`
deb the direct SSH archive-worker refusal, delegated user-service publication,
private tmux publication and independent Landlock-denied refusal passed 8, 13,
13 and 11 checks, respectively, with zero failures. Positive lanes produced
matching ZIP bytes and one `Completed` journal under observed cgroup limits;
negative lanes left no archive, stage or journal. The tracked encrypted F4
fixture now supports 60×18 PTYs and checks that F3 full-path evidence cannot
submit. It passed nine checks with zero failures on both the installed Ubuntu
`.26` deb and extracted Mac `.27` archive, including a fresh password and
exact committed-member readback. The VM was left with an intact `.26` deb,
root-owned guard endpoints, and no FileCat process or archive cgroup. Receipts
are ignored at `.tmp/packaging/linux26-build.log`,
`.tmp/packaging/vm-run24/{upgrade26,clean26,archive-*26,encrypted-edit26-narrow,final26-state}.log`
and `.tmp/packaging/mac24-evidence/encrypted-edit-mac27-narrow-tracked.log`.
The supported live-device mixed-version lane, manually copied legacy images,
signed Windows package and Developer ID/notarized Mac clean launch remain
release gates; live-device scanning stays disabled.

Latest Windows console candidate (4 December 2026). Local `main` remained an
ancestor before this slice. The clean `win-x64` `.27` console ZIP was built
from exact source commit `fdf0eb2fdd0b509e1e7d24350c78a82c7c306c5a`
in the implementation worktree. Its SHA256SUMS and a fresh extraction passed;
all 300 extracted files matched the SPDX SBOM hashes and file set, and the
executable reported the full source commit. The ZIP SHA-256 is
`bb92d88411433b066ee56c874d237278b7491cee6bdf4523e85d216059b75cf6`.
Its Authenticode status is `NotSigned`. On this ordinary-user Windows host,
the extracted executable passed the private ConPTY default, replacement with
properties/editor/shell handoff and keep-old-aside move lanes: 19, 46 and 28
checks respectively, zero failures. They verified physical copy/move bytes,
conflict decisions, Completed journals, typed delete and clean exits. All
fixture temporary files were under the worktree and retired; the user's
Recycle Bin was untouched. The unavailable Windows 11 VMware VM was not used.
Receipts are ignored under `.tmp/packaging/windows27-build.log`,
`win27-verify.log`, `win27-clean-extract/` and `win27-conpty-*.log`.
Authenticode signing and a signed clean install remain release gates.

Windows archive console composition checkpoint (4 December 2026). The Windows
console now gives its JobManager the same qualified NTFS archive backends and
native private edit store as desktop, and the same ZIP/7z readers receive native
path and opened-file identities. The console apphost recognizes the six fixed
archive worker roles before launch admission or profile writes; an ordinary
direct launch is refused before parsing archive input. The Windows ZIP carries
`FileCat.terminal-worker` so a user-owned portable extraction can grant its
restricted worker read access to exactly the runtime files named by the bound
`FileCat.deps.json`. This marker leaves the shared account state under
`%LOCALAPPDATA%\FileCat`, unlike `FileCat.portable`.

The focused Windows runtime-access class passed 8/8; the complete Windows
Terminal project passed 59 with 222 platform skips; desktop worker-entry and
archive review regressions passed 26/26. The new installed encrypted 7z ConPTY
fixture passed seven safe-refusal checks at 60×18: all six worker roles
refused ordinary direct launch, malformed arguments returned 64, encrypted
browsing listed the exact member, F4 reached private edit, and the unavailable
worker left archive, journal and opposite panel unchanged before clean exit.
The ordinary Windows ConPTY property, editor, rename, move/conflict, analysis,
create and delete run passed 46/46 outside the command sandbox. In the command
sandbox its low-level NTFS rename was refused; the same fixture passed at
medium integrity without that sandbox.
The full Linux terminal project passed 278 with three platform skips in the
private WSL mount namespace, using ext4 for its temporary mutation fixtures;
its builds and test binaries remained in the worktree. The first run put those
fixtures on DrvFS and failed six local-storage preconditions, so it is not
counted as product regression evidence.

Positive Windows archive publication remains unqualified on this host. The
confined AppContainer child exits before its protocol greeting with NTSTATUS
`0xC0000142` in a worktree-local Windows runtime, and a tiny independent
self-contained .NET child launched through the same AppContainer from the same
worktree exits with the identical status. The positive encrypted F4 fixture is
kept in `test-installed-encrypted-edit-windows.py` for an available Windows
package environment; until it passes, the Windows archive worker is an open
release gate. Diagnostic logs stay ignored under `.tmp/packaging/`.

Clean Windows archive-console package (4 December 2026). Local `main` was
already an ancestor before packaging. The `.28` win-x64 ZIP was built from
committed source `2517ef82a15e87f1f729227e12f5d48c09d6229e` in the
implementation worktree, then extracted into a fresh private folder. Both
SHA256SUMS entries passed; the ZIP SHA-256 is
`74651a93e93ff5b719f9405d4c56a0338d39370e3c305249af99ba9a2e2cf59b`.
All 301 extracted files matched the SPDX SBOM hashes and exact file set. The
extracted apphost reported the source commit and Terminal.Gui 2.6.0; it
carried `FileCat.terminal-worker` and the bound `FileCat.deps.json`, with no
misnamed `filecat-tui.deps.json`.

The exact extraction passed the seven-check 60×18 encrypted archive ConPTY
safe-refusal lane and the 46-check Windows panel, copy, journal, viewer,
editor, shell, rename, conflict, move, analysis, create and delete lane. The
archive lane verified that a missing confined worker leaves the encrypted
archive, journal and opposite panel unchanged. `Get-AuthenticodeSignature`
reports `NotSigned`. Positive AppContainer publication, Authenticode signing
and a signed Windows clean install remain release gates. Receipts stay ignored
under `.tmp/packaging/win28-*`.

Earlier Unix human-check and Mac UX rerun (4 December 2026). Local `main` was
already an ancestor before this slice. An exact-source self-contained Linux
human-check build from `f6c41ca1cbae4ff9d6a8286d2d3852982e631816` is
the WSL runnable at that checkpoint under `.tmp/human-check/builds/`; its tar SHA-256 is
`07c5829794b52b3d1b4df7cc6b166a672417df98d5db00cac4e940b7bc8dfc8b`.
It passed a bare launch in the user's normal WSL mount, 40 real-PTY file and
journal checks, and 12 editor/shell handoff checks, all with clean exits. The
previous WSL runnable was removed only after no process used it.

The matching osx-arm64 human-check build was cross-published inside this
worktree, transferred with SHA-256
`956af924e1a3e838796adca1fe1d1b365c773155d5ff6bf8ae6ec8478291119e`,
and its apphost was ad hoc signed and strictly verified in a private Mac
stage. The Mac passed 34 PTY checks in indexed color and 34 in truecolor,
12 editor/shell handoff checks, the 80×24 and 60×18 key atlas, and both
60×18 copy/move reviews and cancellations. The first run used the Linux-only
permission-mode harness and failed its Mac expectations; the platform-aware
rerun passed. The captured narrow review showed source, destination, conflict
mode and Esc cancellation with no target or journal change; no low-or-higher
issue remained on the inspected surfaces.

The native archive launcher was byte-identical to the already qualified `.27`
launcher (its source did not change) and retained its valid sandbox signature.
With the existing root-owned Mac guard, the latest-source apphost passed the
nine-check 60×18 encrypted archive F4 fixture: the private copy and review
left the physical archive and journal unchanged, Commit ended one Completed
journal, and a fresh password reopened the exact edited member bytes. The
guard endpoints remained root:wheel 0644 with unchanged inodes, and no test
frontend remained running. The Mac stage and receipts remain private and
ignored under `/private/tmp/filecat-tui-f6c41ca1/` and
`.tmp/human-check/mac-runf6/`. Developer ID signing, notarization and a
quarantine-marked clean launch remain release gates.

Earlier installed Ubuntu package (4 December 2026). Local `main` was already
an ancestor before this slice. The clean `.28` Linux tar and deb were built
from exact committed source `ebf6d2d11a01d563cfb809da8ebf8be4751da22b`
in the private WSL metadata mount. All four SHA256SUMS entries passed locally
and on the Hyper-V Ubuntu 24.04 guest. The tar SHA-256 is
`18db75c4b9ce77cb3f1411897876ebbf76d5b335563828c975716ebf9ea4f161`;
the deb SHA-256 is
`5923105f76c18019b7e8d6971d9d1c675b6052e932e470832ab73268f628442d`.
The tar/deb SPDX SBOMs cover 306/308 exact files.

The disposable VM passed 100 package-lifecycle checks with zero failures:
pre-unpack old-desktop conflict, `.26→.28` upgrade preserving guard inodes
and eight same-account journals, installed PTY copy/Trash/Undo and archive
workflows, native-library dependencies, remove/purge, and server tar startup.
The final `.28` deb then passed direct SSH archive-worker refusal 8/8,
delegated user-service publication 13/13, private tmux publication 13/13,
independent Landlock-denied refusal 11/11, and the 60×18 encrypted archive F4
fixture 9/9. Positive lanes produced matching bytes, one Completed journal,
the required cgroup limits and seccomp; negative lanes left no archive, stage
or journal. The VM retains the verified `.28` deb and root:root 0644 guard
endpoints with inodes 6 and 7; no test frontend, archive cgroup or tar rule
remained. Receipts stay ignored under `.tmp/packaging/linux28-build.log` and
`.tmp/packaging/vm28-*.log`. Supported live-device mixed-version scanning
remains an independent release gate.

Current exact-source Unix and package checks (4 December 2026). Local `main`
at `83d6c571d4cb884348da2770c6f46cb915c29db7` was already an ancestor
before the final build slice. Commit
`317f200278f79ffaa9aba13739d27bec4b510508` excludes the terminal's
browsing-provider hosts from the standalone archive writer assembly; its
focused writer build and the complete Windows solution build succeeded with
zero errors and zero warnings. The WSL human-check tar from that commit has
SHA-256 `a7e0cd8dd2212c038f143e65bafd7670257a719a55574031959bdad464ccc735`.
As an ordinary user on the normal WSL mount it passed bare launch, 40 real
PTY file and journal checks, and 12 editor/shell handoff checks. The matching
Mac arm64 tar has SHA-256
`d1baf991b1ab3b60052e561f3dab4bc3b0d57b4047dcaad8be9f1c9676a8bc64`.
Its apphost was ad hoc signed and strictly verified; indexed and truecolor
PTY flows, handoff, the 80×24 and 60×18 key atlas, narrow copy/move reviews
and cancellations all passed. With the unchanged, strictly signed native
archive helper, encrypted F4 passed 9/9 with a private review, one Completed
journal and exact F3 readback. The only directories under
`.tmp/human-check/builds/` are now `317f2002` and `317f2002-macos`; older
payloads were removed after checking they were unused. Mac test receipts
remain in `/private/tmp/filecat-tui-317f2002/` until approved cleanup.

The exact `.29` Linux tar and deb from the same commit have SHA-256
`a2118d526719cceffb5360f1be65b25c5cf08b9b4b26eed73274bea59c62d11e`
and `302a78bed866a1a5aec3078ebaf5cd2c1f1c06511e5fc3896f73a988238d9007`;
their SPDX SBOMs cover 306/308 exact files. All four hashes passed locally
and on the disposable Hyper-V Ubuntu 24.04 guest. Its clean install and
`.28→.29` lifecycle passed 100/100 checks, preserving root-owned guard
inodes 6 and 7 through the upgrade. The final installed `.29` passed direct
SSH worker refusal 8/8, delegated-service publication 13/13, private tmux
publication 13/13, independent Landlock-denied refusal 11/11 and encrypted
archive F4 9/9. Positive lanes produced matching bytes, a Completed journal,
the specified cgroup limits and observed seccomp; negative lanes left no
archive, stage or journal. The first tmux observation missed the worker's
short-lived command line because the disposable observer cached a PID before
`exec` populated it. A repeated run showed the same miss; after the observer
also keyed on role and executable, the same lane captured the exact worker
role before confinement and the same PID under seccomp 2. No product code
changed for this rerun. The VM retains the verified `.29` deb and guard;
no frontend or archive cgroup remained. Receipts stay ignored under
`.tmp/packaging/linux29-build.log`, `.tmp/packaging/vm29-logs/` and
`.tmp/human-check/317f2002-*.log`. The supported physical live-device
mixed-version interlock, positive Windows AppContainer archive worker in a
clean supported environment, signed Windows install and Developer ID Mac
notarized/quarantine launch remain release gates. The VM remains available
until the requested cleanup approval.

Current Windows dev ZIP (4 December 2026). Local `main` was already an
ancestor before this package slice. The `win-x64` package from committed
source `0134d329cb40eb6886d5daf19cf9e982eeec6ded` has ZIP SHA-256
`4da8d5f10590c05868058819c4dae9129b8c277b56430794c11eba15a776aea2`
and SPDX SBOM SHA-256
`74446641f9bc951621a87699a6a26258d753e5e1791f50b78167496f655efe10`.
Both manifest entries matched, and all 301 files in a clean extract matched
their SBOM hashes with no unlisted file. The extracted apphost reported the
exact source revision; a redirected launch exited 2 with an actionable
console diagnostic and created no state. The ConPTY panel, copy, conflict,
journal, viewer, editor, shell, rename, move, analysis, create and delete
fixture passed 46/46 checks. The encrypted archive safe-refusal fixture
passed 7/7, including direct denial of all worker roles and no archive,
target or journal write. A positive F4 attempt still reached the private edit
refusal, `FileCat stopped processing this archive safely`, before the next
password prompt; its journal list stayed empty and the disposable fixture
was removed. `Get-AuthenticodeSignature` reports `NotSigned`. Positive
AppContainer publication in a clean supported Windows environment,
Authenticode signing and a signed clean install remain release gates. Logs
stay ignored under `.tmp/packaging/windows29-build-escalated.log` and
`.tmp/packaging/win29-*.log`.

Current bounded image-facts slice (4 December 2026). Commit
`103c781d0192b9d93be519f2da1c271096f1573f` adds `I` inside the held
F3 byte viewer to show format and dimensions from the same bounded image
header. Esc returns to the held bytes. The view does not decode or change the
image, launch a worker, or create a journal. The 60-column view keeps the exact
filename and dimension facts visible. The Linux x64 self-contained check tar
has SHA-256
`18cb2bb17873fbd9bea08e25c861bc4ff81407f1595eee84c4206e4ea601ed2e`;
its ordinary-user WSL launch, 40-plus real PTY workflow and editor/shell
handoff all passed. A separate real PTY image check passed at 80×24 and 60×18,
including the same held byte view on return, unchanged PNG bytes, no journal
and the existing indexed terminal color tones. Full terminal suites passed
279/3/0 (pass/skip/fail) under WSL and 59/223/0 on Windows.

The matching Mac arm64 tar has SHA-256
`b1e54716c421b2b6b137cafd477b5f45937d30a11f25048f47acd8e1ef529073`.
Its apphost was ad hoc signed and strictly verified. On the Mac, the same
image facts check passed through a real PTY in indexed color and again in
truecolor, showing the existing dark slate, blue and amber tones. Both
layouts retained the exact filename and dimensions; the image and journal
checks passed. The private test stage is
`/private/tmp/filecat-tui-103c781d/`. The latest local human-check folders
are `103c781d` for WSL and `103c781d-macos` for Mac; older local payloads
were removed after verifying they were unused. These are check builds, not
new clean-install qualification. The release gates above remain open.

Current supplementary-data inspection (5 December 2026). Commit
`bcb99987351a54ab6f2c57bcbfce765184816ff5` adds `H` from local
Properties for a bounded, names-and-sizes-only xattr/stream inventory, with
scope and exact-name views. It does not read values, mutate a file or create
a journal. Linux uses a held object; macOS discloses a path-only lower-bound
view. Windows EAs remain outside this names-only view because the native EA
query returns values. The wording follow-up
`6b7c16458462c66b44bbec458d87876724c16ae9` distinguishes exact zero,
observed lower bounds and an uninspected scope. Its Linux x64 check tar has
SHA-256 `6b6652f5b97cb211d920b068ad769650d31875b21bd0bf70051f7e556be35808`.
As an ordinary WSL user, the exact-source build passed bare launch, the
transfer/journal PTY fixture, editor/shell handoff and a separate 80×24 and
60×18 xattr fixture. That fixture verified refresh after an inode replacement,
unchanged bytes, no journal and indexed color tones. The full terminal suite
at the preceding source commit passed 280/3/0 (pass/skip/fail) under WSL and
59/224/0 on Windows; the wording commit passed its focused tests 7/7 under
WSL and compiled on Windows.

The matching macOS arm64 tar has SHA-256
`688cf2f63041a36bc547a244b6cd21a3c6e5b2d08260bf65d00f380f77fa53ea`.
Its apphost was ad hoc signed, strictly verified and reported the exact
source revision. Indexed and truecolor real PTY runs passed the extra-data
fixture at 80×24 and 60×18, including the path-only lower-bound label, scope,
exact name and size, replacement refresh, unchanged bytes and no journal.
The private Mac stage is `/private/tmp/filecat-tui-6b7c1645/`. The only
local runnable check folders are now `6b7c1645` and `6b7c1645-macos`;
earlier folders were removed after confirming they were unused. These are
human-check builds, not clean-install qualification. The physical-device,
Windows AppContainer/signing and Mac Developer ID/notarization release gates
above remain open.

Windows native extra-data and desktop notice check (5 December 2026).
`FileCat.Terminal.WindowsHost`, published self-contained from
`8b460c71b1b94fdbdde9139fb2f1324e06ef817e`, reported the exact revision.
Its apphost SHA-256 is
`c989f3e9a4fe31c1f15199f8bd8e838c102095d48cd4f6426d91a275590dcd47`;
its `FileCat.dll` SHA-256 is
`cddd42babb2671ed98c30444480dabfec745c00ed762666548cf3435be5134f`.
The reusable `pty-extra-data-windows.py` drove ConPTY against a real NTFS
alternate stream. Indexed and truecolor runs passed 13/13 checks each:
Properties entry, held names-and-sizes inventory, scope, 60-column exact
name and size, exact-zero refresh after replacement, unchanged bytes, no
journal and palette. The Windows host must be used for this check; the Unix
compatibility launcher correctly refuses a Windows human-check session.
The desktop native edit-discard UI regression passed all six focused cases
after the retained-edit notice stated its recovery outcome. A new complete
Windows App suite run is still needed; the previous run had one failure in
that notice assertion among 4,335 cases. The release gates above remain open.

Final extra-data key-atlas check (5 December 2026). Commit
`91cf8404f4ab5872c0494efac8407f1a660f8443` places sorting with the
panel keys, gives inspection/actions their own F1 section and documents `H`
from Properties. The Linux x64 human-check tar has SHA-256
`67e24a79f3535bad752988ae12c7b5a6f64359e1ac9abb7235c4f65fcb8a02f1`;
its ordinary-user WSL PTY passed F1 navigation, the visible shortcut and
section heading, the 80×24 and 60×18 extra-data views, replacement refresh,
unchanged bytes, no journal and indexed color. The matching Mac arm64 tar has
SHA-256 `eec8f3c2ce1102fb75bd54da057a03ff75ce3309726c9f306b1f84ea71ed6736`.
Its apphost was ad hoc signed, strictly verified and reported that exact
revision. The same F1 and extra-data PTY fixture passed on Mac in indexed and
truecolor modes. Visual review found the help section and wrapped shortcut
legible at 80 columns, and the exact attribute name and size visible at 60.
The only local runnable check folders are `91cf8404` and `91cf8404-macos`;
old local payloads were removed after confirming no FileCat terminal process
used them. The Mac private stage `/private/tmp/filecat-tui-91cf8404/` remains
until approved cleanup. These check builds do not close the release gates.

Windows paired archive-worker checkpoint (5 December 2026). Local `main`
remained an ancestor. Commit `b603e6579a47fed3391053c3dc8a47f83909e673`
adds a windowless archive worker apphost beside the console apphost and refuses
archive writing before staging if that worker image is missing or has the wrong
PE subsystem. The clean `.31` win-x64 ZIP has SHA-256
`66ca5a10c7f0b62a0479053501a502c317e939323b8994bd0b889d0be0231889`.
Its 302-file SBOM and checksums passed; a fresh extraction had subsystem 3 for
the console and 2 for the worker. From that extraction, a real confined TAR
assessment and a real TAR creation/verification job passed with exact member
bytes, unchanged input, one committed journal and no pending recovery or stage
residue. The extracted-package guard and runtime-inventory filter passed 6/6,
the nearby Windows runtime-access filter 11 with two environment skips, and
the desktop archive and transfer adapter filter 45/45. The exact record is in
`docs/validation/TERMINAL_WINDOWS_ARCHIVE_WORKER_GATE.md`.

A private 80×24 ConPTY archive-add attempt was refused at launch with
`Another FileCat process is running or the legacy process census is incomplete.`
No user process was changed. That end-to-end screen, a clean Windows 11
installed/portable run, Authenticode signing and supported token/session
qualification remain release gates. The Win11 VMware VM is unavailable.

Archive-add exact-path and Windows package follow-up (5 December 2026).
The private Windows census identified two existing `FileCat.exe` processes
outside its guard during the earlier refusal; they were left alone. Once they
had exited, the exact `.31` extraction passed normal guarded 80×24 ConPTY F5
with both ZIP member bytes, unchanged source, a `Completed` journal and clean
exit. Commit `957d924029e97fa150905bfab2437d48e52db69a` adds F3 complete
source/archive/member evidence to archive-add review. Its Linux 60×18 focused
test and archive edit class (11/11) passed; WSL human-check bare launch, PTY
copy/journal and handoff passed. The new only WSL runnable is `957d9240`
(tar SHA-256 `32a37f3dbf5ba69c8c7794797e78ef70064072673a566051ed27cb24d884b571`).
After a host power interruption, a locked restore and repeat package build
produced the clean `.32` Windows ZIP. Its SHA-256 is
`a5d59e7519e9d2b4e815a6994d38d70ae0b8efa283c2e1fce911ec61461ee8de`;
its SBOM SHA-256 is `47c6cc2a82f11ebbc19a052619b8280c92111546efa8f5374670cf79df607988`.
All 302 extracted files matched the SBOM, with none extra. The exact package
passed a normally guarded 80×24 ConPTY F3 inspection of complete literal
paths, a safe return without a journal, then F5 archive mutation with verified
old/new bytes, unchanged input, one `Completed` journal and normal exit. The
Windows ZIP is unsigned. Signed clean install, packaged conflict/cancel and
retained-recovery qualification, physical mixed-version live-device evidence
and Mac notarized clean launch remain open. The detailed receipt is
`docs/validation/TERMINAL_WINDOWS_ARCHIVE_WORKER_GATE.md`.

Current Ubuntu archive-worker package gate (5 December 2026). Local `main`
remained an ancestor. The clean Linux x64 `.33` tar/deb was built from exact
runtime commit `9f407cd9df85ba85ab06465c0c44c7b028e13a9a`; both payloads
and both 306/308-file SBOMs passed SHA-256 checks locally and on the dedicated
Ubuntu 24.04 ext4 Hyper-V VM. The `.29→.33` same-state upgrade and a separate
fresh `.33` install/tar lifecycle passed 100 and 94 assertions, respectively,
with no failures. The final installed `.33` passed direct SSH archive-worker
refusal (8/8), delegated user-service and private tmux ZIP publication (13/13
each), independent Landlock-denied refusal (11/11), and encrypted F4 at 60×18
(9/9). Published ZIP bytes and the Completed journal matched the reviewed
source; the same worker PIDs were observed with the required cgroup limits and
seccomp 2. A race in the tracked observer, which could miss the role before
`exec`, was fixed in test-only commit `6d8eef59675a5e85fcc6b280c8f84ba6688e1193`.
The VM retains the verified `.33` deb, root-owned guard and no FileCat process
or archive cgroup. The full receipt and artifact hashes are in
`docs/validation/TERMINAL_LINUX_ARCHIVE_WORKER_GATE.md`. The latest WSL
human-check build is `9f407cd9`, with its Mac arm64 counterpart from runtime
commit `f3c685ad`; older runnable folders were removed. The physical
mixed-version live-device, packaged archive conflict/cancellation/recovery,
signed Windows and notarized Mac clean-launch gates remain open.
