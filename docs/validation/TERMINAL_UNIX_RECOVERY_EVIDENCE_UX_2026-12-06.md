# Unix image-recovery evidence UX — 6 December 2026

This scoped receipt covers the terminal's disk-image undelete workflow on Unix. It runs from R on an image, through the deleted-item list, the evidence page and the recovered-content viewer, to the F5 recovery review and its details page. The review page is shared with archive extract, device copy and working-set copy. The final reviewed product source is `cc24934b191c65b2fa734bb39c8755080eceaf6a`, which also merges local main.

## Findings and changes

**Baseline, `60eadebd`.** That commit kept the escaped recovery separator (`\u{203A}`) whole and named the evidence page's keys. Its real WSL 60×18 `LANG=C`/`TERM=vt100`/`NO_COLOR=1` check confirmed both, with the image hash unchanged, an empty target and journal, and a clean F10 exit (`.tmp/human-check/recovery-60eadebd-ascii-wsl.log`). Capturing every screen of the workflow (`.tmp/human-check/recovery-frames-60eadebd-baseline-{ascii60,color80}-wsl.log`) then found more:

- the evidence page clipped its warnings and guidance; the partial-recovery warning was cut even at 80 columns;
- an item without notes showed an empty "SURVIVING EVIDENCE" section;
- the status after R lost its guidance behind the image path;
- the review clipped its summary, policy and readiness lines, and said `^v Select`;
- counts used the current culture, the class of bug that showed `1?006` on a `LANG=C` Mac;
- the ASCII volume line showed FileCat's own separator as `\u{B7}`.

**First fix, `c386cd22`.**
- **Evidence page.** Lines wrap at words, an item without notes says so, and the footer names Home/End.
- **Statuses and the shared review page.** They fit the width; the review's verdict wraps, its keys are named, and its counts are invariant with real plurals.
- **Provider seam.** `RecoveryVolumeFacts` and `RecoveryEntryTag.DetailsWith` let a host format the numbers itself and escape only the label read from the image. The desktop's text is unchanged; a Core test rebuilds it exactly from the parts.

**First independent review (of `c386cd22`), fixed in `56561271`.**
- **H1.** A partly lost file was listed and reviewed exactly like a whole one. Lists now tag partly lost, uncertain and guessed-name items in the warning tone. The review shows each root's size and state, and says before Enter how many roots are partly lost or uncertain.
- **M2.** F3 and F5, named on the evidence page, did nothing there. They now act on that item, and the viewer returns to the page.
- **M1, M3, M4.** The footer follows the focused row; F3 has one name per mode (Details, then List) and F2 is spelled out; the body is sized after the verdict.
- **M5.** The size and recorded times now show on the focus line and the evidence page.
- **Lows.** A one-volume image opens straight into its volume, as on the desktop. Tabs take the provider's name. The roots line has no zero counts and no "marked". Only a problem's text is escaped. FileCat's own `·` falls back to `|` in ASCII, as the static-facts view already did.

**Second independent review (of `56561271`), fixed in `0e902db2`.**
- **Folder contents.** Partly lost or uncertain files inside a recovered folder were invisible before Enter. The provider now counts them below folders and volumes, and the review's caution counts them.
- **Lost amount.** It was clipped off the focus line, which now leads with it ("24.0 KiB of 40.0 KiB lost"). Review rows show "[24.0 KiB lost]".
- **Viewer.** It never said content was zero-filled; its state line now warns PARTLY LOST or UNCERTAIN in the warning tone. Its footer used `^v` and `<>`, its header used current-culture numbers, and it escaped its own ellipsis in ASCII; all three are fixed.
- **Evidence page.** One quoted string mixed the image path, FileCat's label and the item path; the page now gives Image, Volume (with its file system) and Item apart. It also lists the zero-filled byte ranges and states the time basis ("FAT records local time with no time zone; modified times to 2 seconds").
- **Smaller fixes:**
  - Esc from a review opened on the evidence page returns there.
  - On `..` the footer offers only what works there.
  - The details page drops a duplicate line, so DESTINATION fits at 60×18, and the verdict names no F3 while the details are open.
  - From and To are quoted alike, and the verdict has no jargon.
  - The duplicate zero-fill sentence is gone, and the state line is coloured by state.
  - Deleted folders are tagged.

**Third independent review (of `0e902db2`), fixed in `3726f262`.**
- **High.** The viewer's PARTLY LOST warning was a message, so the next key replaced it; the reviewer saw Tab clear it. It is now a caution line that stays while the viewer moves, and it names where the zeros are ("PARTLY LOST: bytes 0x4000-0x9FFF are zeros" at 60 columns).
- **Mediums.**
  - Overwritten, name-only and unreadable-volume rows read `[gone]`. They now say `[overwritten]`, `[name only]` or `[unknown fs]`.
  - Review rows dropped "uncertain" and the damage inside folders. They now carry the whole state, for example `[24.0 KiB lost, name?]` or `[2 partly lost inside]`.
  - A long name pushed the lost amount off the focus line. The name now gives way in its middle, and a folder's line shows what it holds.
  - The details page put DESTINATION after a long evidence paragraph, off a 60×18 screen. It now follows the source.
  - The evidence page gave no data runs. It now lists each run's image offsets and what holds that place now (the provider exposes the first 64 runs).
- **Lows.**
  - A volume has its own evidence page, and labelled values wrap under their value, not under the label.
  - The status after R says what Enter, F3 and F5 do on a file.
  - F5 on a single overwritten or name-only item says why nothing can be recovered. It no longer asks to clear a mark that was never set.
  - In ASCII, FileCat's `·` separator is now `-`; `|` read as a pipe beside the viewer's gutter.

**Fourth independent review (of `3726f262`), fixed in `f83ed2a9`.** The reviewer checked every displayed fact against the fixture script and every colour against the desktop palette; the facts and colours were right apart from the items below.
- **High.** A deleted folder's evidence page said "No file content is available for F3 or F5" above an F5 that recovers it: FAT classifies every directory as name-only, and the page tested that state before the folder case. Folders now come first. The page and the focus line say what the folder holds ("holds 2 deleted items") and that F5 recovers it, because the provider now counts a deleted folder's contents as it counts a live folder's.
- **Mediums.**
  - FileCat's own separator `›` was escaped as data in every ASCII panel (`\u{203A}`), so it read like a look-alike in a name. A new `GetDisplayParts` gives the terminal the image path, volume and folders apart. The terminal escapes each name read from the image and joins them with its own symbol (`>` in ASCII).
  - The review's SOURCE was one quoted pseudo-path mixing the image, FileCat's "deleted items" and the item. From now quotes the image alone. Details give the item's volume, its path inside the volume, and where its zeros will be ("Zeros  0x4000-0x9FFF (24.0 KiB)").
  - Tab and F8 in the viewer replaced "Read-only recovered content" with "Read-only held file". The viewer keeps its own words, and its messages name what it shows. A guessed name, which only that message had stated, is now a caution line.
  - The disk notice was clipped, pointed at the desktop's Tools menu (the terminal had no such search), and said 7 MiB where the search reads 8. Gaps under 4 MiB were left out of the count, though the search reads every gap of 64 KiB or more. The provider now reports what the search reads, a host can word its own hints, and the terminal's fit one 60-column row ("8.0 MiB is in no partition; G searches it.").
  - An image file's "R Scan" hint was cut off behind mode and owner. It now leads the focus line.
- **Lows.**
  - One size format per screen: the provider exposes a file's loss as numbers, and its sentence now says whether the bytes are in use by other data or unreadable.
  - One Esc label on every evidence page, "N/P Hits" in the 60-column viewer footer, "Enter Up" on `..`, and "Tab Switch" in the narrow panel footer.
  - A focused warning row kept no cursor bar in colour. An emphasized warning now renders as a bar in the warning colour, as focus does in the accent; NO_COLOR keeps reverse video.
  - Notes and hints are toned by state; a deleted folder whose list survives is no longer a warning.
  - A volume's page gives its position, exact size, how it was found and what it holds.
  - Leaving an image's top closed nothing: it turned the image's tab into a second tab on the same folder. It now closes the tab R opened and focuses the image.
- **Nits taken.** "FileCat has no further notes"; "F3 views its bytes"; an unquoted "Volume 1"; the evidence page says that a review closed with nothing written; "line 1 at 0x0" instead of a separator that read as a minus in ASCII.
- **New with this fix.** G in a recovery panel offers the desktop's two read-only deeper searches: a FAT volume's free space, and a disk's space in no partition. A page first says what each reads. Progress shows on the panel's message line, and Esc stops a search while keeping what the scan found.

**Fifth independent review (of `f83ed2a9`), fixed in `51720eaa`.** The reviewer decompressed both fixtures, confirmed their hashes, and checked every size, offset, count, time and the 142 KiB of free space against their bytes.
- **High.** The "lost" bytes were not lost. The fixture writes frag-a.bin in two pieces around two files that still exist. FAT keeps no list of a deleted file's pieces, so FileCat reads one continuous run from the first cluster, and that run runs into those files. The file's real second piece is intact in free space, yet every screen called those 24 KiB lost.
  - FAT now marks such a run as a guess (`RunGuessed`), and the loss carries that fact (`RecoveryLoss.Guessed`).
  - The focus line, review rows and notes say "not found", and the provider's sentence says the run continues into space other data uses now.
  - FAT's note on pieces adds that the rest may still be intact elsewhere in free space.
- **Mediums.**
  - Neither search said what it found. Each now reports what it covered and found, comparing the level's item count before and after (`ItemCount`): "Free-space search: 142 KiB read, nothing new." and "Partition search: 8.0 MiB checked, none found." A searched volume keeps a muted notice.
  - At 80 columns, each panel's notice row is 39 cells and cut the hint off. The hints now fit ("8.0 MiB in no partition: G searches"), and a finished search's notice is muted, without "!".
  - The partition search's page said it reads every megabyte. It checks every megabyte boundary and every old cylinder boundary, where partitions start, and now says so, along with how long a search takes at that size.
  - R after a search silently dropped what the search had found. R now asks to be pressed again first.
  - Only a deleted folder was tagged "[deleted]", which implied that untagged deleted files were not. The list now tags the exception ("[not deleted]"), and volume rows name their file system.
- **Lows.**
  - The 60-column viewer caution keeps "read back as zeros".
  - Review zeros are labelled as file offsets.
  - The verdict promises each root's "source and state", which is what the details show.
  - G shows in item footers where it fits.
  - A (or Alt+Enter) opens a deleted item's evidence page.
  - A folder "holds no file data of its own".
  - Creation times keep FAT's 10 ms.
  - A whole file's notes say its space is unallocated now.
  - A heading never ends an evidence screen; it moves down with its lines.
- **Nits taken.** `..` reads "Enter Up" on the focus line as in the footer, a search page states the time for its size, and the 60-column viewer says "G Go to".
- **Not taken.**
  - The review page's mark colour for its current root, which every review page shares.
  - Naming the MBR entry, type and start sector on the volume page; the provider does not record them.
  - A data-run line for a deleted folder's own cluster. The next round added it.

**Sixth independent review (of `51720eaa`), fixed in `579f0512`.** The reviewer parsed the FAT12 fixture's clusters itself; every displayed figure, time (to the hundredth) and colour was right, and 24 of the frames had no Low-or-higher issue.
- **High.** "No lost partition found" read as a verdict. The search recognizes only FAT, exFAT and NTFS boot sectors, and reads a damaged first sector only from FAT32, exFAT or NTFS backups, so a lost ext4, XFS, Btrfs, APFS or HFS+ partition would also give "none found". The page and the result now name what the search recognizes and what it does not: "Partition search: no FAT/exFAT/NTFS in 8.0 MiB."
- **Mediums.**
  - FAT's guessed run was shown as fact. The data runs now note that FAT recorded only the first cluster and the rest is FileCat's guess of one run. An overwritten FAT file says its first cluster is in use and so is the rest of the guessed run, and F5 on it says its start is overwritten.
  - R's question hid its five-second window and said "G's finds go"; it now reads "R again within 5 s rescans, dropping G's results."
  - A long list hid the notice row, so a G hint or a scan's warning showed only when a blank row was left. Notices now keep up to two rows of their own below the entries, the second counting any more, and paging and clicks follow.
- **Lows.**
  - One word, "zero-filled", for the bytes FileCat fills.
  - The review details lead with a one-line state ("Partly lost: 24.0 KiB not found, zero-filled at 0x4000-0x9FFF"), and the review-wide caution leaves its row to it.
  - A whole file's caveat shows in the details too.
  - A guessed run's notes explain the run before what it did not find, and say FileCat does not search for a file's other pieces.
  - A deleted folder's page gives where its list of contents starts.
  - A folder or file that was not deleted has its own page title.
- **Nits taken.** Focus-line states read like the list's tags ("[partly lost]"); ".." reads "Enter Up closes this tab"; the 80-column open notice fits; the 60-column hex footer says "G Go to".
- **Not taken.** An ls-style "20K" size column beside "19.5 KiB" (the panel's shared format), "G to search" for "G searches", the volume list's "deleted items" path label, the MBR entry and start sector and a deleted entry's own offset (the provider records neither), the review page's "To" tone, and the ASCII form of the separator inside a volume's facts.

**Main merged.** `260ccdbf` merges local main (`8c92df123`, 611 commits including the CAB archive branch) into the branch after `579f0512`. Twelve files conflicted in shared Core, App and archive code; each resolution keeps both sides, and the shared archive-cleanup policy gains CAB as main's inline check had it. The merged solution builds on Windows with no errors. `82996d33` then fixed the three follow-ups the merged suites found: an obsolete guard that blocked main's no-replace edit copies on Windows, the Pack text that a CAB test pins, and the archive friend list. Their tests are under the exact-source evidence below.

**Seventh independent review (of the merged `82996d33`), fixed in `aa98e4bd`.** No High. The reviewer again matched every figure and colour to the fixtures and the palette. The Ubuntu and Mac captures differed from WSL only in path length.
- **Medium.** frag-a.bin was still "partly lost" while the same screens said its bytes were "not found" and might be intact. The missing 24 KiB lies intact in free space right after frag-c. A partial file whose gap is only where FAT's one-run guess met other data is now **Incomplete**: in its tag, focus line, evidence page, review summary and caution ("1 file incomplete: bytes not found are zero-filled."), and viewer caution ("INCOMPLETE: bytes 0x4000-0x9FFF not found, zero-filled"). Folders count such files apart (`RecoveryInside.Incomplete`). "Partly lost" stays for losses a recorded run list proves.
- **Lows.**
  - The partition search's result says no partition start was found, because it checks where partitions start.
  - One run is "this run".
  - The review summary's offsets are file offsets.
  - A finished search's notice carries a "-" marker, so it never reads as an entry when there is no colour.
  - The terminal's word wrap keeps a number with its unit and a key with its verb ("142 KiB", "G finds") unless nothing else fits.
- **Nits taken.**
  - "Read-only disk image" for a multi-volume image.
  - Plain notes under a whole file's green summary.
  - An 80-column variant of the overwritten-start message.
  - One sentence on the guessed run instead of two.
  - The details no longer name G, which does nothing there.
- **Not taken.** The panel's ls-style "20K", the review list's own read-only line (the details and title carry it), a run line scrolled to the top without its heading, and the elision inside quoted From/To paths shared by every review page.

**Eighth independent review (of `aa98e4bd`).** One Low and nine Nits. 36 frames had no Low-or-higher issue, and every figure, time and colour again matched the fixtures and the palette.
- **Low, fixed.** A page scrolled to the end could start inside a section, with its heading off the screen above. A hex range then gave no sign of being an image or a file offset, and "these runs" pointed at nothing on screen. This is the edge the fifth round had fixed at the bottom of a page. A page that starts inside a section now repeats its heading on the first row ("DATA RUNS (offsets in the image), continued"). Paging steps by what was shown, and the last page may start one line later so that its last line still shows.
- **Nits taken.**
  - The 60-column partition result says "start found".
  - R's question says G's search, and anything it found, is dropped.
  - A search G offers is shown as an offer, "+" in the accent tone, not a "!" warning.
  - A FAT volume offers its free-space search before one runs ("Free space (142 KiB): G searches"), so G is named once focus leaves "..".
  - The guessed-run sentence is plain text, no dimmer than the warning it qualifies.
  - Volume rows give their size, not "<DIR>".
- **Nits not taken.** Mixed spellings of exact byte counts between the shared viewer and the evidence page, ">" as the ASCII form of FileCat's separator, and the shared viewer's encoding label, which comes from the first 4 KiB.
- **Fixed in `6f23022c`.**

**Ninth independent review (of `6f23022c`).** It confirmed the eighth round's Low is fixed: every end page repeats its section heading at both sizes. It found one new Low in that same paging code, which a still frame cannot show. The reviewer confirmed it by simulating the page layout; the simulation reproduced every captured line counter. Every frame at 80×24, and all but four at 60×18, had no Low-or-higher issue.
- **Low, fixed.** Page Up stepped back a whole screen while Page Down stepped by what was shown. A page under a repeated heading shows one line fewer, so Page Up skipped lines: at 60×18 it never showed overwritten.txt's only data run. Page Up now lays the previous page out backwards, ending on the line above the current top. A new test walks each evidence page down from Home and up from End and checks that the line counters cover every line both ways.
- **Nits taken.**
  - The last page never starts on the blank row between sections.
  - The spacer row holds one more line when that shows the whole page.
  - Row 1 names the item beside its state, so a scrolled page still says whose evidence it is.
  - A Home/End footer variant for 60 columns. It never showed, because an earlier variant without Home/End also fit; the tenth review caught it.
  - Several guessed runs read as one run ("the rest of this one run is FileCat's guess, split above by what holds each part now").
  - An overwritten FAT file's notes explain the run before saying it is taken.
  - A folder's F5 line counts its deleted items.
- **Nit not taken.** A top row that continues a wrapped sentence is not marked with "…"; under "…, continued" the continuation is clear.
- **Fixed in `a9b503c2`.**

**Tenth independent review (of `a9b503c2`).** It confirmed the paging fix. The reviewer rebuilt the page layout and reproduced all 18 captured evidence frames row for row. Paging down from Home and up from End then showed every line on every page at both sizes. Paging from every reachable top at five other sizes skipped no line either. Every 80×24 frame, and 30 of the 37 at 60×18, had no Low-or-higher issue.
- **Low, fixed.** The ninth round's 60-column Home/End footer could never show: the footer takes the first variant that fits, and a narrower one without Home/End came first. The variants that name Home/End now come first, so at 60 columns the footer reads "Up/Down PgUp/PgDn Home/End  F3 View  F5 Recover  Esc Back".
- **Nits taken.**
  - Page Up's page never opens on a blank row or on the continuation of a labelled value.
  - The spacer row stays when a message replaces the line counter, so the message never reads as page text.
  - The shared review details name PgUp/PgDn, which they already took.
- **Fixed in `2043edc6`.**

**Eleventh independent review (of `2043edc6`).** It confirmed the tenth round's fixes. The 60-column evidence footers name Home/End, the review details name PgUp/PgDn, and the spacer row stays above a message. The reviewer adapted the page-layout simulation to this commit, and it reproduced all 20 captured evidence frames row for row. Paging down from Home and up from End showed every line on all six pages at both sizes. At every size from 40 to 120 columns and 10 to 40 rows, no line was skipped and no Page Up page opened on a blank or continuation row. All 37 frames at 60×18 had no Low-or-higher issue, and 36 of 37 at 80×24.
- **Low, fixed.** The spacer kept above a message hid the last line of a page that otherwise fit. After Esc from F5's review at 80×24, tiny.txt's page lost "The source image is never changed by viewing or recovery." The message also hid the counter that would have said a line was missing. A message now keeps the line range beside it: "Recovery review closed; nothing was written.  Lines 1-18/19". A message with no room for the range gives the spacer row back to the page, so no line is hidden without a sign.
- **Nits taken.**
  - Every evidence page names its keys alike at one width, with words chosen for the most actions any page has. Three spellings across pages had read as three behaviours.
  - The viewer's 60-column text footer names Home/End, as the hex one does; G moves to the second row.
  - The shared review takes Home/End (the first or last root, the top or end of the details) and names them where they fit.
  - The guessed-run note no longer points "above", which may be off the page.
- **Fixed in `d53ecf32`.**

**Twelfth independent review (of `61a28974`).** It confirmed the eleventh round's fix at both sizes. After Esc from tiny.txt's review, the page reads "Recovery review closed; nothing was written.  Lines 1-18/19" at 80×24 and "…  Lines 1-11/21" at 60×18. Its simulation reproduced all 20 captured evidence frames. Its 68,416 page walks, at every size from 40 to 120 columns and 10 to 40 rows, with and without a message, missed no line. None of the 74 recovery frames had a Low-or-higher issue. It also took the first look at the new captures of the panel-level pages (see "Cross-cutting fixes" below). There it found one Medium and six Lows:
- **Medium, fixed.** The file diff stepped Page Down two rows past the rows it drew, so two rows of every page were never shown. Its offset was unclamped, and it showed no position. It now steps by the rows drawn and keeps a full last page, and its HUNK row says "Lines 1-6/40".
- **Lows, fixed.**
  - Bulk Rename and the static facts stepped past their rows the same way.
  - The permanent-delete total mixed scopes: "0 files, 0 folders, 0 links inside, 23 B in files" for one file.
  - Bulk Rename's 60-column footer said a bare "Up/Down", which read as moving between fields.
  - The chosen action on the Actions page was drawn in a dim grey, as if disabled.
  - The Trash review said "All 1 go to the Trash" for one item.
  - Bulk Rename's title lost its opening quote and shortened its path with room to spare.
- **Nits taken.**
  - "I Facts" in both viewer modes at 60 columns.
  - The diff's Pan key on a second key row.
  - The static facts' separator and their no-facts tone.
  - The permanent footer's "F4 Hidden marks".
  - Counted plurals on these pages.
- **Nits not taken.** The review's verbless "Home/End" at 60 columns, the 60-column panel footer's choice of "E Edits", and a status that stays on the panels after other pages.
- **Fixed in `6994d927`.**

**Thirteenth independent review (of `6994d927`).** It confirmed all seven of the twelfth round's findings fixed. Its simulation of the diff's paging ran 14,400 walks, at heights 13 to 60 with hunks of 1 to 300 lines, and missed no row either way. The recovery frames were unchanged apart from the intended "I Facts". The new captures of a real binary's facts and of the diff's other modes found one Medium and six Lows:
- **Medium, fixed.** The static facts wrapped report tables like prose, so a value landed under the next column's heading. A field's value also broke mid-phrase ("full (with" / "BIND_NOW)"). The report's lines now say which are table rows. The terminal keeps a table row whole, marks a cut edge with "‹" or "›" ("<" or ">" in ASCII) and pans it with Left/Right. A value that does not fit beside its name moves whole under it.
- **Lows, fixed.**
  - The ELF facts said "Dynamic linking (1 libraries)" and "1 checked functions used".
  - The ELF facts called the host's `true`, a PIE executable, a "shared object". They now say "PIE executable", as readelf and file(1) do.
  - A shortened quoted path lost its opening quote, in the diff and on about thirty other pages.
  - The static facts showed no position or end. Bulk Rename's last preview page also repeated a row without saying so.
  - The diff's hex rows were cut at 60 columns, inside their ASCII column, where "." means an unprintable byte.
  - The diff's pan had no limit, kept its offset across hunks, and was shown nowhere.
- **Nits taken.** "RUN" in hex mode, and PgUp/PgDn named in Bulk Rename at 80 columns and in the Trash footer at 60.
- **Nits not taken.**
  - Mach-O's two notations for one offset, and its version column alignment.
  - ELF's repeated header fields, and its unlisted null section.
  - Footer gap widths.
  - "items changed since stay put".
  - A status that stays on the panels.
  - The diff's blank rows at 60×18.
- **Fixed in `e87f111b`.**

**Fourteenth independent review (of `e87f111b`).** It confirmed all seven of the thirteenth round's findings fixed on all three hosts at both sizes, and the recovery frames unchanged. The new hex-mode capture and the code behind the new pan found one Medium and four Lows:
- **Medium, fixed.** Hex mode showed a fixed 32-byte sample of each run, starting eight bytes before it, and nothing said the run went on. Page Down did nothing there, so most of a long run could not be seen. Each run's sample now holds the run with eight bytes around it, up to 4 KiB, for the first 128 runs. Page Up and Down page through it, the RUN row says "Lines 1-3/15", and a run longer than its sample says how much is shown.
- **Lows, fixed.**
  - Hex mode marked no differing byte. Each one is now a bar in both columns of both rows: the warning tone in colour, reverse video without it.
  - The facts' left-cut marker also counted the first visible cell, so "‹" covered a real character when only an indent had scrolled off.
  - The ELF rule called glibc's libc.so.6 a PIE executable, because it has an interpreter. A library with a soname now stays a shared object ("Shared object, runnable (has an interpreter)"), as readelf and file(1) say.
  - The diff's pan counted characters, not the cells a line is drawn in. A line of tabs or non-ASCII letters is drawn escaped and far wider, so the pan stopped short of its end. It now counts and slices the drawn cells, and marks a cut edge as the facts do.
- **Nits taken.**
  - Only a table wider than the screen pans.
  - The facts' I/Esc keeps one name ("Back").
  - The diff names Pan only where a line is wider than the screen.
  - Both diff modes' footers have the same form.
- **Nits not taken.**
  - A value moved under its name can start the next page.
  - The 60-column permanent-delete footer's "Up/Down Scroll".
  - The Mac's format line wrapping.
  - The Mach-O version alignment.
- **Fixed in `99c0cdb8`.**

**Fifteenth independent review (of `99c0cdb8`).** It confirmed all five of the fourteenth round's findings fixed. The hex pages page through their runs ("Lines 1-3/15", then "4-6/15"). A longer run says how much of it is shown. The colour captures show bars on exactly the differing bytes, in both columns of both rows. The recovery frames were unchanged on every host. It found one Medium and three Lows in behaviour that no captured frame reaches:
- **Medium, fixed.** Past 4 GiB a hex address takes a ninth digit and shifts its row one cell right. The byte marks, drawn at fixed columns, then covered neighbouring digits and showed bytes that are not in the file. Every address now has the digits of the larger file's last offset, and the marks take their columns from the line drawn. A test checks the columns at 8, 9 and 16 address digits.
- **Lows, fixed.**
  - The static facts had one pan for the whole report, clamped to its widest table. A table only slightly too wide lost its symbol names, and the pan was named and counted where nothing moved. Each table now pans by its own overflow at most. Pan and its count show only while a wide table is on screen.
  - A binary pair named Tab, which did nothing there, and its refusal showed only on the panels later. Tab is now named only where a text side exists, and a refusal shows on the diff page.
  - A line-ending hunk's line could pan, but Pan was not named for it. The footer now tests the same room its rows use.
- **Cut at 60 columns, fixed with them.** The binary pair's note and the 64 MiB note now wrap onto the free row below. "More runs beyond the 10,000 shown" has a short form. A run header past 4 GiB drops "Offset" before anything else.
- **Nits taken.** "Tab Mode" in every 60-column diff footer, and one spacing for run headers and pan counts.
- **Nits not taken.**
  - J/K dropped from the 80-column footer that names Pan.
  - A hex page's blank rows at 60×18.
  - The tone of the cut markers.
  - R Refresh dropped at 60 columns beside Pan.
  - A moved value that starts the next page.
- **Fixed in `07889d8d`.**

**Sixteenth independent review (of `07889d8d`).** It confirmed all four of the fifteenth round's findings fixed, and the lines cut at 60 columns. Every 60-column row that reaches the last column holds complete text or ends in a cut sign. The recovery frames were unchanged on all three hosts. Two Lows came from that round's own fixes:
- **Low, fixed.** The diff drew any panel message on its row 1 as a warning. A cancelled delete's "Nothing was deleted." showed there, and so could a stale refusal or a finished job's result. The diff now keeps its own notice for its own keys. Opening it clears the panel message, as opening Operations does.
- **Low, fixed.** The facts' pan was one stored number, clamped to the report's widest table. Right with no wide table on screen stored a pan that moved a later table unseen, and each Right past a table's end cost a Left. The pan is now what the screen shows: at most the overflow of a wide table on screen, and Left/Right do nothing without one.
- **Nits taken.** A run header keeps "Offset" wherever it fits, and the viewer's hex footer is spaced as its text footer.
- **Nits not taken.**
  - R Refresh dropped beside Pan at 60 columns.
  - G on a different footer row in each viewer mode.
  - A field name split from its value across pages.
  - Mach-O's two notations for one offset.
- **Fixed in `dd144108`.**

**Seventeenth independent review (of `dd144108`).** It confirmed both of the sixteenth round's Lows fixed and found no Low-or-higher issue on any captured frame, on all three hosts.
- **The diff's notice.** Row 1 of the diff is blank in every footer capture, where `07889d8d` showed "Nothing was deleted." as a warning. In the code at the commit, only Tab on a pair with no text side sets the diff's own notice, and the next key clears it.
- **The facts' pan.** After Right, the binary's facts match the page before it on every host and width, with no "pan +N" and no Pan key named.
  - A simulation of the facts view at the commit reproduced the captured pages row for row.
  - Random walks of 400 keys at 42 sizes, in ASCII and UTF-8, found no pan wider than a table on screen, no Pan named without one, and no dead Left or Right.
- **Regressions.** Apart from the two fixes and the sixteenth round's Nits taken, the frames match `07889d8d`'s on every host. The recovery frames are unchanged, every colour run uses the palette, and every 60-column row that reaches the last column holds complete text or ends in a cut sign.
- **Nits.**
  - A run's 4 KiB sample starts on its row, before the run. "first 4.0 KiB shown" then holds fewer of the run's bytes: 4,088 in the capture.
  - Ctrl+Q's quit hint does not show on the diff, as on the viewer and facts, and can show on the panels after its 3 seconds.
  - At 60 columns, the end of a run's 4 KiB sample is many Page Downs away, because Home and End move between runs.
- **Fixed in `099586b3`:** the first two Nits. The third is not taken: Home and End keep moving between runs.

**Own audit of the pages no capture reached (`099586b3`, `1f274506`, `c6dda069`).** A static audit of the terminal's text, then the first real-PTY captures of more pages (`.tmp/human-check/review-more-pages-v1.py`), found:
- 43 counts that read "item(s)", and Core's note on undecodable names. Each now agrees with its number, and a source guard refuses "(s)".
- 92 sentences that `frame.Put` drew cut at 60 columns, among them password, deletion and replacement notes. Each has a narrow form or wraps, and a source guard checks every sentence a `frame.Put` statement draws.
- 226 panel messages wider than 60 columns. A long message now takes up to two rows from the bottom of the panel list until a key moves the focus; the marks row moves up and stays.
- Cut text on the new captures: the synchronize review cut every row's reason, even at 80 columns; the compare form cut two labels; the hex editor cut its message and its save review's warnings. Each is whole now.
- Under `LANG=C` an arrow between a before and an after drew as ">" ("62 > FF"); it is "->".
- On the Mac a refused mode editor offered "Enter Review", which did nothing; it names only Esc. The ORIGINAL row of nine permission pages kept the start of a long path and cut the object's own name; it keeps the end.

**Eighteenth independent review (of `c6dda069`).** It confirmed the two Nits taken and found no regression on any host. It also judged every narrow form and plural in the diff; five short forms were reworded. Four Lows:
- **Low, fixed.** Synchronize's permanent removal was a muted toggle labelled "P Delete", which also flipped unseen in Update mode, and Enter ran it. "P Permanent" is now offered only in Mirror. When it is on, the title says so in the warning bar, the rows say DELETE, the verdict says the removals are permanent, and Enter waits for "delete" typed, as the panels' permanent delete does.
- **Low, fixed.** Under `NO_COLOR` a staged hex byte looked unchanged, and the save review named only a count. A "*" follows each staged byte, and the save review lists every staged run.
- **Low, fixed.** At 60×18 the mode review's set-ID warning left the details one row and cut the exact path without a sign. On Linux the warning starts a row higher, and a scrolled detail area marks the lines it hides.
- **Low, fixed.** Properties showed FileCat's own hex device value and a grouped inode. The Identity row now reads as stat(1) and `find -inum` do: "device 8:48" on Linux, "device 1,17 (16777233)" on macOS, and a plain inode.
- **Nits taken.** Keys are no longer named where they act on nothing; "PgUp/PgDn Page"; "D Discard and leave"; "R Read again"; the key capture's "panel: ... global: none" and a clearer wire note; the sync title's arrow; macOS's mode refusal in plain words.
- **Nit not taken.** The sync reasons' double colon, Core wording the desktop shares.
- **Fixed in `c8a9459d`.**

**Nineteenth independent review (of `c8a9459d`).** It confirmed the four Lows fixed and found no regression on any host. One Low:
- **Low, fixed.** The hex save review's run lines cut the run's length at 60 columns and showed 6 of 8 bytes at 80. Five or more runs also pushed the target and its warnings off the first screen. Each run now names its offset and length first, then as many bytes as the width holds, after the target and warnings.
- **Nits taken.** Synchronize's key labels are alike in both modes; D, like M, turns permanent removal off; while "delete" is typed the list still scrolls, the field alone shows the focus, a paste fills it, and the note names folders. Detail areas mark hidden lines above as well. The empty hex recovery list and working sets name no idle keys, macOS's refusal reads alike on both pages, and the remote replace note keeps "backup".
- **Nits not taken.** The mode editor's raw Binding identity, which its review's details also carry; a key to jump within a hex run's sample.
- **Fixed in `472e2940`.**

**Twentieth independent review (of `472e2940`).** It confirmed the Low fixed and found no regression on any host. Two Lows, neither reached by the captures:
- **Low, fixed.** Synchronize's PgUp/PgDn stepped a fixed count of rows while the list, under the kept-file notice or while "delete" is typed, drew as few as 5. Some rows were never shown, and nothing said so. Paging now steps by the rows the list drew, and a longer list says "Rows a-b/N". The mode review's details paged the same way and now step by the rows drawn.
- **Low, fixed.** A paste reached a refused mode editor's hidden field and cleared the reason above "Editing is unavailable". A refused or unbound object now takes no paste, as it takes no keys.
- **Nits taken.** A pasted "delete" clears a wrong-word message; the confirmation names its scrolling keys, and one folder reads "the folder with all it holds"; "STAGED / N runs"; the 60-column replace note keeps "backup". Scrolled detail areas mark hidden lines in the column the wrap leaves free, so no line is shortened to make room.
- **Fixed in `4f9e331a`.**

**Twenty-first independent review (of `4f9e331a`).** It confirmed the paste Low fixed and found no regression on any host. The paging fix was incomplete:
- **Low, fixed.** Synchronize's list still skipped a row when paging. The notes above the verdict took one to three rows for the focused row's reason, so the list's height followed the focus while a page stepped by the previous frame's rows ("Rows 50-56/60", then "Rows 43-48/60"). The notes now keep three rows.
- **Nits taken.** The 60-column confirmation footer keeps "Esc Back to review"; detail marks are drawn emphasized, so `NO_COLOR`'s reverse video keeps them apart from text beside them, and a one-row area with lines hidden both ways shows "⋮" (ASCII ":"); the 60-column replace note names its subject.
- **Nit not taken.** The position counters' two formats ("HUNK 1 / 2" and "Rows a-b/N"), which are older than this round.
- **Fixed in `f8c9d1fb`.** A test fix there makes the Ctrl+Q diff test wait for both panels' listings to complete; under load it had pressed I while the other listing was still settling.

**Twenty-second independent review (of `f8c9d1fb`).** It confirmed the paging Low fixed: its model of the list paged 29,160 times both ways at six sizes without skipping a row, while the same runs against `4f9e331a` skipped one in 234 of 3,240 lists. It found no regression on any host. One older Low, in a state no capture reached:
- **Low, fixed.** The synchronize review's verdict was one row, so a long refusal was cut, and no key showed the rest. Enter on nested folders showed "Synchronize is not offered. The two folders overlap: one ..." at 60 columns. A refusal is now the note above the verdict, wrapped whole in the warning tone; one longer than three rows takes rows from the list, which keeps two, and Enter's refusal ends with the first move. An overlap's review is read-only, as its footer says: only the rows and Esc work, and the verdict reads "Synchronize is not offered; the note above says why." `434c0d9a` still put "Synchronize is not offered." before the cause on Enter, four lines at 60 columns; a measurement of every refusal's wrapped length found it before the next review, and `15384bbb` fixed it.
- **Nits taken.** The paging test draws three-line reasons, which it had not; the notes sit at the bottom of their rows, so a spare row parts a shorter note from the list; the 80-column confirmation footer names PgUp/PgDn; scroll marks are emphasized only in ASCII, because in colour an emphasized muted cell looked like the focus bar.
- **Fixed in `434c0d9a` and `15384bbb`.** The more-pages capture `-v4.py` adds a wrongly typed "delete", Enter with every row left out, and a second run whose right panel lies inside the left one.

**Twenty-third independent review (of `15384bbb`).** It confirmed the refusal Low fixed: every reachable refusal was drawn whole, and its model paged 56,503 times with a refusal standing without skipping a row. It found no regression elsewhere. Two Lows, and a question that proved a defect:
- **Low, fixed.** An overlap's cause had replaced the focused row's reason for good, so a cell the list cuts ("Only in the source: the fo...") could no longer be read whole. The cause now stands above the reason, which keeps its three rows; the cause takes rows from the list, which keeps two.
- **Low, fixed.** Only a move ended Enter's refusal: after "Nothing is included, so nothing would change.", Space included a row while the note still said so above "copy 1". Any key but Enter now ends it.
- **Fixed: a bind mount.** The review asked whether a bind mount escapes the overlap checks, which compared only paths and final paths. It did, in Synchronize and in the copy engine; see "A folder under another path" under the cross-cutting fixes.
- **Nits taken.** An overlap's rows offer no box; folders that match offer Esc alone, and an unfinished comparison that found no difference says so rather than "The folders match"; the 60-column confirmation names PgUp/PgDn; the overlap footer's hints have two spaces between them; the link refusal reads alike on Linux, macOS and Windows, capitalized, with the path quoted; a scroll mark is emphasized only in ASCII without colour, since under `LANG=C` in colour an emphasized muted mark looked like the focus bar.
- **Not taken.** The race in which a panel's folder becomes a link after it was listed; its note is drawn whole.
- **Fixed in `dc8580b6` and `cc24934b`.** The more-pages capture `-v5.py` adds Space ending Enter's refusal, the overlap with the next row's reason, and a third run on folders that match.

**Twenty-fourth independent review (of `cc24934b`).** It confirmed both Lows fixed and found no regression on any host, and no Low-or-higher issue on any captured frame. Its model of the list paged 79,760 times while Enter's refusal stood and moved 81,432 times in overlap reviews, at eight sizes and with four causes, without skipping a row or changing the list's height. Eight Nits, not taken in this round:
- At 60×18 the bind-mount cause is cut with "..." when the kept-files note or an unfinished comparison's summary takes three rows (1,000 or more changed files kept), because the reason keeps its three rows; the cause had six rows at `15384bbb`.
- The verdict "the note above says why" sits under the reason rather than under the cause, and the cause moves up a row while the reason takes two.
- An overlap's rows keep the included tone, though none can be included.
- "The folders match" names no criteria, so with size and time unchecked it rests on names alone.
- Under `LANG=C` in colour, a scroll mark beside a full muted line can read as part of it.
- One folder under two paths is told "one lies inside the other".
- The Windows paths' other refusals are still lower case, one with its path unquoted.
- Seven older pages separate footer hints with three spaces where most use two.

## Exact-source evidence at `cc24934b`

`cc24934b` is the reviewed product. It holds the recovery work and the fixes through the twenty-third review, and the cross-cutting fixes below. It also holds local main through `8c92df123` (merge `260ccdbf`) and the merge's follow-up fixes (`82996d33`). Private human-check builds, not signed release packages:
- Linux archive SHA-256 `1bbc81ec410b9010a1027601787950fc1d48a91746372e7f4f3a4b39082b2407` (`.tmp/human-check/builds/cc24934b/`).
- Mac arm64 archive SHA-256 `c15a88b135eff589351a49d4d46ea30b5a90f9f2acd3e07f9606ac56c6f67b3f` (`.tmp/human-check/builds/cc24934b-macos/`).

Tests at `cc24934b`:
- **Linux.** The full Terminal project passed 360, skipped 18, failed 0 (`.tmp/final-suite/recovery-cc24934b-terminal-full.log`). Every Core `Recovery*` class passed: 245 total, 7 environment skips. Core's listing classes, for the undecodable-name note, ran 135 with 6 skips and 0 failures.
- **Windows, medium integrity.** The Terminal project passed 86 and skipped 292, with 0 failures (`.tmp/medium/r28-exact-win/out.txt`). Before the commit, Core's `SyncTests` and `JobEngineTests` passed 45 with 3 skips, the junction overlap test 1/1 and the desktop's `DirectoryDiffTests` 5/5 (`.tmp/medium/r28-precommit-win/out.txt`).
- **Windows whole suite.** The one-command seven-project run at `cc24934b` restored and tested with exit 0, at below-normal priority and medium integrity, from 11:46 to 13:06 local on 7 December: App 4,097 passed/343 skipped; Application 23/21; Core 12,249/1,655; Platform 1,754/1,092; Remote 2,610/220; Rendering 996/11; Terminal 86/292; no failures. Its status records tempRemoved true and no error, both stderr logs are empty, and the private temporary root was checked absent (`.tmp/final-suite/windows-all-cc24934b-{status.json,test-stdout.log}`).
- **Earlier commits of the rounds** passed the same suites at their exact sources: `099586b3`, `1f274506`, `c6dda069`, `c8a9459d`, `472e2940`, `4f9e331a`, `f8c9d1fb`, `434c0d9a` and `15384bbb`. `dc8580b6`, which `cc24934b` follows directly, was tested before its commit on the Linux mirror (Terminal 377, 18 skipped). The one-command Windows suite also passed at `c6dda069`, `c8a9459d`, `472e2940`, `4f9e331a`, `f8c9d1fb` and `15384bbb`, each with all seven projects at zero failures. At `c6dda069` Windows also ran Core's `*Listing*`, `Recovery*`, `FatEntryTests` and `UnixAmbiguousFilenameTests` (391, 11 skips) and the desktop listing-notes, panel-status, recovery and viewer classes (10/10); at `c8a9459d`, Core's `*Permission*` and `Recovery*` (501, 222 skips). A whole-suite run at `1f274506` was stopped when the next round's source was edited in the worktree during it; its result is not counted.
- **Test-only follow-ups.**
  - `ebe02124` makes a 60-column footer test wait for the rename preview.
  - `512de536` runs `FileRecordReadTests` and `FileDetailsOwnershipTests` alone. They fill the process-wide details admission on purpose, and beside other classes their waits timed out twice and hung once in WSL exact-commit runs. The report classes then passed together three times in a row.
  - `1f274506` makes a Find test wait for the archive's own panel, which the results had already named.
- **Earlier candidates passed the same suites and lanes:** `aa98e4bd`, `6f23022c`, `a9b503c2`, `2043edc6`, `50ea24a0`, `61a28974`, `6994d927`, `e87f111b`, `99c0cdb8`, `07889d8d`, `dd144108`, `1f274506`, `c6dda069`, `c8a9459d`, `472e2940`, `4f9e331a`, `f8c9d1fb` and `15384bbb`. `434c0d9a` passed the suites and the WSL lanes; its native lanes were left to `15384bbb`. New tests since `aa98e4bd` cover:
  - the incomplete state in every place it shows, and the folder count that tells it apart;
  - the wrap that keeps a number with its unit and a key with its verb;
  - the searches' result, offer and notice wording;
  - a page that starts inside a section and repeats its heading;
  - paging each evidence page down from Home and up from End, every line shown both ways;
  - the 60-column footer that names Home/End, and the paging keys in the review's details;
  - a message that keeps the line range beside it, and Home/End in the review;
  - invariant numbers in a space-grouping culture, the culture clone, and source guards for number formats, arrow glyphs and glyphs with no ASCII form;
  - every delete-review sentence whole at 60 columns, and the one-item and mixed-scope wording;
  - paging that shows every row in the diff, Bulk Rename and the static facts, with their ranges;
  - fact tables kept whole and panned by their own overflow, values moved whole, the ELF PIE rule, and the report's typed lines;
  - hex runs paged and their byte columns at any address width, the pan counted in drawn cells, and the diff's own notice;
  - source guards for "(s)" plurals and for sentences wider than 60 columns, and a long panel message's rows;
  - Ctrl+Q's hint on every page, and a hex run's sample of its own bytes;
  - the synchronize review's reason, its permanent removal and typed confirmation, and paging a 30-row list;
  - the staged-byte marker, the save review's run lines at 60 and 80 columns, and the Properties identity;
  - the synchronize list's height while paging 60 rows of one- and three-line reasons, an overlap's whole cause and its read-only keys at both sizes, and a five-line refusal drawn whole with the page after it;
  - the overlap's cause above the focused row's reason, any key but Enter ending Enter's refusal, folders that match, and folders that overlap under another path, in Core and the terminal.

Tests on the merge `260ccdbf`, in a private WSL mirror at the exact commit:
- **Linux Terminal** passed 332, skipped 18, failed 0.
- **Linux App (full)**: 4,437 tests, 3,952 passed, 484 skipped. The one failure was a CAB test that pins main's Pack description, which the merge had extended.
- **Linux Core (full)**: 12 failures.
  - One was main's guard on which assemblies may see `FileCat.Archives` internals; it did not know this branch's terminal host and its tests.
  - The other 11 are native analysis and open-flag tests that create fixtures beside their binaries. In this run the binaries sat on WSL's drvfs, which lacks the unnamed-file and private-publication support they need ("Private analysis publication is unavailable on this filesystem"). The earlier full runs bound those folders to ext4.
- **Windows, medium integrity.** The Terminal project passed 74 and skipped 276. The focused Core classes (`Recovery*`, `EditSession*`, `ArchiveRetained*`, `FatEntryTests`) ran 345 with 11 skips and 0 failures. The focused desktop classes (archive cleanup, CAB, save copy, commit, existing target, password, target update, interrupted recovery, recovery UI) ran 330 with 2 failures: the Pack description, and a CAB save copy that was never written.
- **The cause of the CAB failure.** Main's Windows edit-copy publisher now publishes without replacing an existing file. The branch's older guard, written before that support existed, still refused the route. The auto-merge kept both lines.

`82996d33` fixes the three: it removes the guard, restores main's Pack text, and lets the guard test name the terminal assemblies. At that exact commit:
- **Linux Terminal** passed 332, skipped 18, failed 0.
- **Linux Core**, with fixtures on ext4 as in the earlier full runs, passed every class the merge run failed, plus `EditSession*` and `Recovery*`: 584 total, 25 skips, 0 failures.
- **Linux App**: the CAB and save-copy classes passed 109/109.
- **Windows, medium integrity**: those desktop classes passed 109/109, and Core's guard and `EditSession*` classes 89/89.

Logs: `.tmp/final-suite/merge-260ccdbf-*` and `merge-82996d33-*`, and `.tmp/medium/merge-260c-win/` and `merge-fix-win/`. The one-command Windows whole-solution suite did not run at the merge; it passed later at validation HEAD `ebe02124` (above), and gate 7 in the ledger tracks the final source.

Earlier commits of this slice passed the same Terminal and recovery suites on both platforms:
- `c386cd22` passed after its test fix `db4fb903`.
- `56561271`, `0e902db2`, `3726f262`, `f83ed2a9` and `51720eaa` passed as committed.
- Their PTY lanes passed too.
- Two pre-commit runs had one failure each in a new test's own expectation, corrected before the commit (`.tmp/final-suite/recovery-precommit-focused.log`).
- One pre-commit run before `56561271` had an intermittent `InstalledTerminalPathsTests` scratch-folder failure. It passed six isolated reruns and every later full run, so it is recorded as a reliability signal.

Real PTY lanes at `cc24934b`, from `tests/FileCat.Core.Tests/TestData/Recovery/fat12.img.gz` and `disk-mbr.img.gz`:

- **Scoped check, WSL 60×18 ASCII.** The `.tmp/human-check/review-recovery-evidence.py` check passed (`.tmp/human-check/recovery-cc24934b-ascii-wsl.log`).
- **Every screen, on all three hosts.** The `.tmp/human-check/review-recovery-frames-v7.py` capture passed in 60×18 ASCII and 80×24 truecolor on WSL, native Ubuntu 24.04.5/ext4 in the dedicated Hyper-V VM, and Mac arm64/APFS. At 80×24 it also records each row's colours. It captured:
  - the one-volume image after R, `..`, and the G free-space page and its Esc;
  - the incomplete frag-a.bin: focus line, review and details, evidence page top and end, and the viewer before and after Tab and PgDn;
  - docs/ (focus line and folder page) and photos/ (focus line and page);
  - old/overwritten.txt: row, focus line, F5 refusal, and evidence page;
  - tiny.txt: evidence page, viewer and return, review from the page, and its details;
  - the free-space search itself, and leaving the image, which closes its tab;
  - the MBR disk: volume list with its notice, the G partition search and its result, R's question after it, a volume's focus line, and its evidence page.
- **The panel-level pages, on all three hosts.** `.tmp/human-check/review-footer-frames-v4.py` passed at both sizes; the pages it records are listed under "Cross-cutting fixes" below. Every fixture file kept its bytes, both panels kept their entries, no journal was written, and F10 exited 0.
- **More pages, on all three hosts.** `.tmp/human-check/review-more-pages-v5.py` passed at both sizes. It records the order page, create file with a typed name, the mark mask, the clipboard's message, Ctrl+Q's hint on the diff and after its three seconds, the key atlas and key capture, and the working sets. It also records the hex editor with a staged byte, its value, save and exit reviews, and a set-user-ID file's properties and mode review; on the Mac the mode editor refuses, because its writer awaits qualification. Then the compare form, and the synchronize review in update, mirror and permanent mirror, its typed confirmation, a wrongly typed word refused, and Enter refused with every row left out until Space includes one; and the hex recovery list. A second run opens the right panel inside the left one: the review shows the overlap's whole cause above the focused row's reason and ignores every key but the rows and Esc. A third run compares two folders that match, and offers Esc alone. Every fixture file kept its bytes and the set-user-ID file its mode, no journal was written, and F10 exited 0.
- **Checks in every lane.** The image SHA-256 stayed `203dd41a9100d3d40c6c728cd3ce0add44214c60aa83642df82196aff24276e4` and the disk's `1a3ac0715c47056f95d8c878b84c8df6997eec08adc0ecf4682d77d17513c526`. The target stayed empty, no journal was written, and F10 exited 0. The Mac apphost passed strict ad hoc signature verification.
- **Logs.** `.tmp/human-check/recovery-frames7-cc24934b-{ascii60,color80}-wsl.log`, `footer-frames4-cc24934b-{ascii60,color80}-wsl.log`, `more-pages5-cc24934b-{ascii60,color80}-wsl.log`, `ubuntu-cc24934b-logs/` and `mac-cc24934b-logs/`. Earlier candidates' frames are kept beside them:
  - recovery v2 for `56561271` and `0e902db2`, v3 for `3726f262`, v4 for `f83ed2a9` and v5 for `51720eaa`;
  - v6 for the merged `82996d33`;
  - v7 for `aa98e4bd` through `15384bbb`;
  - footer captures v1 for `50ea24a0` and `61a28974`, v2 for `6994d927`, v3 for `e87f111b`, and v4 for `99c0cdb8` through `15384bbb`;
  - more-pages captures v1 for `1f274506` and `c6dda069`, v2 for `c8a9459d`, v3 for `472e2940` through `434c0d9a` and v4 for `15384bbb`. The Mac's first v2 run at `c8a9459d` still waited for the old refusal text; it is kept in `mac-c8a9459d-logs-run1/`. The first v4 run at `15384bbb` timed out at its own wait in 60 columns, where only the active panel is drawn; it is kept as `*-run1`, and every lane was rerun.

  All of their lanes also passed on all three hosts.

Cleanup: every owner-only VM and Mac stage was removed after its logs were copied, including two staged for the unlaned merge commit. No `fc-recovery-*`, `fc-footer-*` or `fc-more-pages-*` fixture remained on any host, and the Mac account's FileCat journal folder stayed empty. The superseded WSL runnables `469e8b95`, `60eadebd`, `c386cd22`, `56561271`, `0e902db2`, `3726f262`, `f83ed2a9`, `51720eaa`, `82996d33`, `aa98e4bd`, `6f23022c`, `a9b503c2`, `2043edc6`, `50ea24a0`, `61a28974`, `6994d927`, `e87f111b`, `99c0cdb8`, `07889d8d`, `dd144108`, `099586b3`, `1f274506`, `c6dda069`, `c8a9459d`, `472e2940`, `4f9e331a`, `f8c9d1fb`, `434c0d9a`, `15384bbb` and the merge's unlaned `260ccdbf` were each checked idle and removed; `cc24934b` is the only Linux WSL runnable. On 7 December the owner asked that `builds/` hold only the last working build, so the older macOS and Windows build folders (39 and 2, each holding only its app folder and archive) were checked idle and removed too; `.tmp/human-check/builds-removed-2026-12-07.txt` lists them. Only `cc24934b`'s Linux and Mac builds remain.

## Cross-cutting fixes in the same candidate

The candidate also fixes bug classes across the terminal, one in the shared Core, and what new captures of the panel-level pages found.
- **Invariant numbers (`160d2317`).** 244 terminal-owned counts, three decimals and one `ToString("N0")` followed the current culture. A Mac's region grouped them with no-break spaces, which LANG=C drew as "1?006". Every count now goes through `UiCount`. The session also clones the user's culture with invariant numbers, so Core's own messages match while names still sort in the user's culture. A source guard refuses culture-dependent number formats in the terminal, and fr-FR tests cover the clone and a converted status count.
- **A folder under another path (`cc24934b`, Core).** A bind mount shows one folder at two paths with no link on either, and `realpath` leaves both as they are. Synchronize's overlap check and the copy engine's into-itself check compared only paths and final paths: on WSL, with `data` bind-mounted at `view`, Synchronize offered `data` against `view/sub`, and a copy of `data/sub` into `view/sub` wrote `data/sub/sub/b.txt`. Both now also compare identities (device and inode, which a bind mount keeps): Synchronize says the folders overlap "under another path, such as a bind mount", and the engine refuses the copy or move as into itself. The desktop's compare uses the same check. Core tests check both with identities a double gives; a gated test (`FILECAT_TEST_BIND_MOUNT`) did both over a real bind mount on WSL, twice in one mount; with either check put back, its tests fail. `.tmp/bindmount/bind-check-cc24934b.log` holds a real-PTY frame of the refusal over a real bind mount.
- **Plurals and whole sentences (`099586b3` through `dc8580b6`).** Every count's noun agrees with its number, every sentence a page draws fits 60 columns or has a narrow form, and a long panel message or synchronize refusal takes the rows it needs; two source guards keep the first two. The own audit and the eighteenth to twenty-third reviews above have the details.
- **Named keys (`50ea24a0`).** 47 hints drew the arrow keys as glyphs, which LANG=C showed as "^v" (read as Ctrl+V) and "<>". Every hint now names Up/Down and Left/Right and keeps a form that fits 60 columns. A source guard refuses arrow-key glyph pairs.
- **The panel-level pages (`61a28974` through `dd144108`).** New real-PTY captures showed these pages to an independent reviewer for the first time. `.tmp/human-check/review-footer-frames-v1.py` came first. `-v2.py` added paging, `-v3.py` the diff's hex mode and a panned table, and `-v4.py` a binary pair's long runs and a line of tabs panned to its end. A first look at them, fixed in `61a28974`, found:
  - glyphs with no ASCII form, which LANG=C drew as "?": "•" in separators and password masks, "▶", "±" and "≥";
  - safety sentences cut at 60 columns in both delete reviews, and a cut Actions reminder and Bulk Rename token legend.

  The later reviews' findings on these pages were fixed in turn:
  - the twelfth's in `6994d927`;
  - the thirteenth's in `e87f111b`;
  - the fourteenth's in `99c0cdb8`;
  - the fifteenth's in `07889d8d`;
  - the sixteenth's in `dd144108`.

  A guard checks that every glyph on a terminal code line has an ASCII form.
- **Coverage.** The captures record each of these on all three hosts, at both sizes:
  - the panels, Actions, Checksums, and both delete reviews;
  - Bulk Rename of one item and of all seven, with Page Down;
  - the file diff of short and 20-line hunks, with Page Down, and in hex mode;
  - a binary pair's hex runs paged, one longer than its sample, and a line of tabs panned to its end;
  - the viewer and static facts of a text file and of the host's own `true` binary, with Page Down and a panned table.

- **More pages** (`review-more-pages-v1.py` to `-v5.py`, listed under the lanes above) record the order, create, mark-mask, clipboard, key, working-set, hex, mode, compare and synchronize pages, and the synchronize review's refusals.

  Pages that need Windows, a device, a server or a journal have the 60-column source guard and unit tests only. These are Registry, Windows permissions, MTP, the remote reviews, interrupted jobs, and hex recovery with a journal.

## Independent review

Twenty-four independent reviews read the real-PTY frames of each candidate, at 60×18 ASCII and 80×24 colour, on WSL, native Ubuntu 24.04 and the Mac. They checked the facts against the fixtures' own bytes. Where a frame could not show a behaviour, they read the code at the reviewed commit and simulated it.

Each round's Low-or-higher findings were fixed and verified, and the next review confirmed them; the findings and fixes are listed above. The recovery screens had no Low-or-higher issue in their last thirteen reviews. The panel-level pages, first reviewed in the twelfth, had none from the seventeenth on. The more pages were first reviewed in the eighteenth; the twenty-fourth's verdict is above. Each review lists its Nits, and which were taken.

This is scoped to the captured screens and the code the reviews read; "Not covered" below lists the rest.

## Not covered

- **Pages outside the captures.** The Windows-only, device, remote and interrupted-job pages, and hex recovery with a journal, have the 60-column source guard and unit tests, but no real-PTY frames. The reviews judged their narrow forms and plurals as text in the diff.
- **Not captured in real PTY frames.** These are covered by code paths and unit tests only:
  - uncertain-start items, guessed names and name-only items;
  - NTFS and exFAT images, and long or hostile labels;
  - Esc stopping a running G search, because the fixtures' searches finish at once.
- **Not marked in the viewer.** The hex view does not mark zero-filled ranges; the evidence page lists them, and the viewer's caution line names them.
- **Gated work.** Live-device recovery stays behind the launch-guard and mixed-version gates in the [gate ledger](TERMINAL_GATE_LEDGER_2026-12-05.md).
