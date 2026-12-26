# Windows first start (O23)

**Built for the next release after 1.2.0 (23 December 2026).** 1.2.0 ships O23 as a known limitation ("First start on
Windows" in the release notes). [What the measurements say](#phase-1-what-the-measurements-say) and
[what was built](#phase-2-what-was-built) come first; the sections after them are the plan as it was decided.

## Phase 1: what the measurements say

**The cause.** Windows' code integrity check holds each program file that is new to the PC when something first loads it, for up
to about ten seconds, while Windows asks whether the file can be trusted. A start loads about thirty such files one after
another, and the waits add up to a minute or more. Smart App Control works through this check. Windows 10, which does not have
it, showed no such waits.

`Measure-WindowsFirstStart.ps1` measured FileCat 99.0.0, an unsigned build of this branch, in a Hyper-V VM: Windows 11
Enterprise Evaluation 26H2 (26300.9457), 4 processors, 6 GB, Defender with its defaults, Smart App Control in its evaluation
mode, as on every new Windows 11. Each run started from the same checkpoint. Seconds from the request to start until the
window:

| Package | Window, each run | Longest UI stall | Warm start |
|---|---|---|---|
| Setup, as 1.2.0's | 28.9 / 41.6 / 68.9 / 80.7 | 9.7 | 1.4 at most |
| **Setup, with both fixes** | **1.0 / 1.0 / 1.1 / 1.2 / 1.2 / 1.2** | none | 1.3 at most |
| The same, over an installed 1.1.1 | 1.0 / 1.1 | none | 1.3 at most |
| The same, after the first restart of Windows | 4.0 / 4.5 / 9.1 / 11.2 / 11.6 / 20.9 / 26.0 | none | 1.8 at most |
| The same, after the second restart | 1.5 / 2.4 / 2.9 | none | 1.0 at most |
| Portable ZIP, as 1.2.0's | 46.2 / 72.4 | 26.1 | 1.0 at most |
| **Portable ZIP, with the load-ahead** | **7.0 / 10.4 / 14.2 / 17.0 / 20.6 / 20.7** | 1.2 | 1.5 at most |
| Prototype: FileCat as one file, ZIP | 8.5 / 12.7 / 22.1 | none | 0.7 at most |

The same builds in a VM with Windows 10 Pro 22H2 (19045.3803), 4 processors, 8 GB:

| Package | Window, each run | Longest UI stall | Warm start |
|---|---|---|---|
| Setup, as 1.2.0's | 1.9 / 2.1 / 2.3 | none | 1.2 at most |
| **Setup, with both fixes** | **0.9 / 1.8 / 2.3** | none | 1.0 at most |
| The same, over an installed 1.1.1 | 0.9 / 1.2 | none | 0.9 at most |
| Portable ZIP, with the load-ahead | 1.0 / 1.7 | none | 1.0 at most |

So both meet the gate, and on Windows 10 the present Setup does too.

**Where the time goes.** The present Setup's run of 68.9 s, by FileCat's own timeline:

| Part | Seconds |
|---|---|
| Windows starts the process | 0.6 |
| The .NET host and runtime, until `Main` | 1.3 |
| FileCat's launch checks | 25.9 |
| Avalonia's start with its native libraries | 20.9 |
| Its XAML | 9.7 |
| FileCat's services | 8.1 |
| The window | 2.4 |

The parts differ from run to run by tens of seconds, because the waits fall on whichever file comes next. They are waits and
not work: on 4 processors FileCat used 6 s of processor time in all and Defender 9 s. The UI stalls after the window are the same
waits, for files that load later.

**Which check.** The call stacks of a Windows trace say it. In a start of 29.1 s, FileCat's main thread stood in Windows' code
integrity check (`CI.dll`) for 23.7 s, at most 8.0 s at a time; all threads together waited 2.1 s for Defender's own file
filter. Smart App Control's evaluation policy (`VerifiedAndReputableDesktopEvaluation`) is in force in this VM, and it looks at
every program file. Defender asks the cloud for it and counts the same waits under the reason `TrustCheck`. Not known: why
1.2.0's rc.4 started in under 8 s on an ARM64 VM where Smart App Control is in the same mode.

**Which files.** In a run of 76.7 s, Defender's own report counts 81 checks with the reason `TrustCheck`, 74.5 s together:
Avalonia.Markup.Xaml 20.1 s in two checks, FileCat.Recovery 10.8, Avalonia.OpenGL 10.5, Avalonia.HarfBuzz 7.4,
Avalonia.Win32.Automation 7.3, FileCat.Core 2.2, FileCat 1.6, Avalonia.Base 1.3, the others 1 s or less. No check took much more
than ten seconds, which looks like a time limit. Defender's ordinary scans of the same files took 5 to 380 ms each. A Windows
trace shows Microsoft's own files, about sixty, pass in 35 to 60 ms each.

**About one check in ten gets no answer.** That decides how long the portable ZIP takes, and why its runs differ so much. Four
probes in the same VM had Windows check those of FileCat's files that are not Microsoft's, 199 checks in all, one at a time or
sixteen at a time: 21 of them hung for ten seconds, different files each time, and most of the others took half a second. The
thread that asked gives up after eight seconds and asks again, which is mostly answered in half a second. In the probes, any
other question about the same file was held back until then. Defender works on eight files at a time there. The VM's network
hardly causes it: 120 small requests from there to two of Microsoft's servers, one of them Defender's, took 0.2 s at most.

FileCat needs 27 such files before its window, so a start almost always meets one or more of these waits. That is why it asks
about all of them at once, in its first moments: the waits then overlap. Where the second question hangs too, or Windows waits
for `FileCat.exe` or `FileCat.dll`, which come before `Main`, a start takes 20 s or more. The first three of the ZIP's six starts
above asked about the same files in another order.

**After the first restart of Windows** the answers are forgotten, and the files are checked again, whether FileCat has been
started before (three of the seven runs) or not. One wait can be far longer than the rest: in the run of 11.2 s
FileCat.Platform.Windows.dll was held for 10.4 s. After the second restart Windows still knew the files, and the start took only
as long as a cold disk makes it. Not known: why it remembers them from then on.

**A second start meanwhile.** A long wait invites a second double-click. In four more runs of the ZIP, FileCat was started again
three seconds after the first start. Each time there was one window and no message, after 8.7 / 9.3 / 12.4 / 27.5 s:
whichever start gets through its checks first keeps the window, and the other hands its request over and ends. In the slowest
run the second one gave up after ten seconds, while the first was still loading.

**New files wait longest.** 1.1.1's signed Setup, public for eleven days and without these fixes, took 5.7 and 5.9 s on the
same machine; 1.2.0's rc.4, signed but new, took about 56 s ([below](#the-problem)). So it seems to be how well Microsoft's cloud
knows a file that counts, not its signature.

**Controls.**

- Scanning the folder with Defender before the start does not help: 65.0 and 33.0 s. So Setup asking for a scan (fix A) is out.
- Having every program file mapped once as Windows' loader maps it, sixteen at a time, does: the start then took 1.3 and 1.8 s.
  The mapping itself took 17 and 21 s.
- Not run: the folder excluded from Defender, cloud protection off, real-time protection off, Smart App Control off. Defender
  in the VM blocked the script that added the exclusion, and turning a protection off, even in a test VM, needs the owner's
  word. The trace shows the cause without them.

**How far to trust the numbers.** Windows Update and the Store's updates were paused in the VMs. The Windows 10 VM had Defender's
current definitions, but its program from 2019 (4.18.1909.6); a PC that gets updates has a newer one. The ZIPs carried no
download mark, because Windows asks before it starts an unsigned program that has one. The PC ran other work during some runs;
each result records how much. The three controls' times count from the process's creation, half a second or so less than
from the request. The runs on Windows 10 came before the last change to the order in which FileCat has its files checked.

## Phase 2: what was built

- **Setup has the files checked before its last page** (instead of A). FileCat's launcher maps every program file of the
  installation once, sixteen at a time and for two minutes at most. Setup runs it from its own temporary folder, says what it
  is waiting for, took about 20 s longer in the VM, changes no setting, and goes on whatever the result (ADR-15).
- **FileCat has the files it is about to load checked side by side** (`StartupLoadAhead`), all of them from the first moments of
  `Main`. This is the only help for the portable ZIP, and for an installation whose files Windows has forgotten.
- **Not built: FileCat as one file** (C). The check of the one large file happens before the process exists, and took 8 to 21 s.
  The packaging stays as it is.
- **Not built: loading less before the window** (B), and a small window that says FileCat is starting (D). After Setup nothing is
  left for them to do. For the ZIP, and after the first restart of Windows, they are what is left: B would have fewer files to
  wait for, and only D would show something at once.

## The problem

The first start of FileCat on a Windows PC that has never run its files takes up to about a minute before the window
appears. Later starts take a few seconds. The Windows payload is self-contained and ReadyToRun: the Setup installs 403
files, and the portable ZIP holds 247 PE files.

| Build and route | Machine | First log line | Window | Notes |
|---|---|---|---|---|
| rc.1, unsigned payload, fresh copy | W11 x64 VM | not recorded | about 55 s | A dump taken afterwards shows the UI thread in Avalonia's message loop: no deadlock |
| rc.1, the same files copied again | W11 x64 VM | not recorded | 28.2 s | |
| rc.1, fresh copy in a folder Defender excludes | W11 x64 VM | not recorded | 9.8 s | Defender real-time, cloud (MAPS) and block at first sight on |
| rc.1, warm start | W11 x64 VM | not recorded | 5.8 s | About 2 s of it the launch through a session task |
| rc.2, unsigned payload | W11 x64 VM | +30 s | about 45 s | "The UI thread was unresponsive for 10952 ms" |
| rc.4, signed Setup, clean install, started by the finish page | W11 x64 VM, 26300.9457 | +34.4 s | about 56 s | UI-thread stalls of 6,555, 1,208 and 1,021 ms; Defender (`MsMpEng`) the busiest process |
| rc.4, the same install, warm start | W11 x64 VM | +0.9 s | 2.8 s | |
| rc.4, signed Setup over 1.1.1 | W11 x64 VM | +4.5 s | under 10 s | Most vendor files unchanged since 1.1.1 |
| rc.4, signed portable ZIP, zone-marked and extracted by the shell | W10 x64 VM, 19045.3803 | +0.95 s | under 9.3 s | No SmartScreen prompt |
| rc.4, signed ARM64 Setup, clean install | W11 ARM64 VM (CI runner) | +2.9 s | under 8 s | |

Times are from the process's creation. FileCat's first log line comes from creating its services, after the .NET host
and runtime have started, after `Program.Main`'s admission and instance checks, and after Avalonia's platform start
and the XAML load.

**Known:** the delay comes with the first load of files the machine has not seen; signing does not remove it (rc.1
unsigned and rc.4 signed took about the same); a Defender exclusion removed most of it in rc.1; after the first log line
the UI thread still stalls for several seconds.

**Not known:** where the 34 s before the first log line go (host and runtime start, FileCat's code before the window,
Avalonia's native libraries); which files Defender spends its time on; and why the Windows 10 and ARM64 machines started
the same build quickly (their Defender settings were not recorded, and the portable copy was scanned while it was
extracted). FileCat has no startup timeline in release builds: its `TraceCheckpoints` exist only in test-hook builds.

## Goal: the next release's gate (W-FIRST-START)

On a fresh Windows 11 x64 machine with Defender's defaults (real-time and cloud-delivered protection on, network up),
after a clean install with the signed Setup:

- FileCat's window appears within 10 s of its start: the median of three runs, each on a fresh restore of the same
  checkpoint, and no run over 15 s;
- no UI-thread stall over 2 s in the first minute;
- no regression: warm start within 3 s, the first start after an upgrade within 10 s.

The same bounds on Windows 10 x64 and Windows 11 ARM64. The portable ZIP (downloaded, zone-marked, extracted by the
shell) is measured and reported; its bound is set after Phase 1. The owner confirms the numbers before work starts.

## Phase 1, as planned: measure before fixing

1. **A startup timeline in release builds.** Keep stamps in memory from `Program.Main`'s first statement (with the
   process's creation time from the OS) and write one line to the diagnostics log once logging starts: process created,
   `Main` entered, admission done, single-instance check done, Avalonia platform started, XAML loaded, services created,
   main window shown, first frame rendered. A few clock reads and no file access before the log exists; every platform
   gets it. Unit tests cover the order and that nothing is written early.
2. **A measurement script** (`eng/validation/Measure-WindowsFirstStart.ps1`) driving a Hyper-V VM through PowerShell
   Direct, as the 1.2.0 checks did by hand. It restores a named checkpoint; copies the Setup or ZIP in and checks its
   SHA-256; installs it (Setup as an administrator, or the ZIP extracted by the shell as the user with a zone mark);
   starts FileCat as the user at medium integrity; records when the main window appears (UI Automation), the timeline
   line and the UI-thread warnings; and repeats on three fresh restores. It writes JSON beside the screenshots.
3. **Attribution.** For one run of each configuration, Microsoft Defender's performance analyzer
   (`New-MpPerformanceRecording`, then `Get-MpPerformanceReport -TopFiles 30 -TopScansPerFile 5 -TopProcesses 10`) gives
   the scan time per FileCat file. An ETW trace (`wpr -start GeneralProfile -start FileIO`) gives image loads and the UI
   thread's waits.
4. **Controls**, on the same build and checkpoint:
   - the install folder excluded from Defender;
   - cloud-delivered protection off;
   - real-time protection off (test VM only);
   - an on-demand scan of the install folder before the start (`MpCmdRun.exe -Scan -ScanType 3 -File <folder>`);
   - the unsigned payload against the signed one.

   Record `Get-MpPreference` and `Get-MpComputerStatus` on every machine used (W11 x64, W10 x64, W11 ARM64).

Output: a short report that splits the first start into host and runtime, FileCat before the window, Avalonia and its
native libraries, and the UI thread after the window, and names the files Defender spends the time on.

## Phase 2, as planned: fixes, chosen by Phase 1's numbers

In order of cost and risk:

- **A. Scan at install.** Setup asks Defender to scan the installed folder before its finish page, and its progress page
  says so, so the verdicts exist before the first start. The scan is bounded (about two minutes) and skipped when
  Defender is absent, off or refuses. Setup never changes Defender's settings. It helps the Setup routes (install and
  upgrade), not the portable ZIP. Only if Phase 1 shows that a scan before the start removes the delay.
- **B. Less before the first window.** Work that is not needed to show the panels moves after the first frame, so that
  fewer assemblies and native libraries load, and are scanned, before the window. Candidates are named from the
  timeline and the image-load list, not guessed.
- **C. Fewer files to load.** Evaluate a single-file self-contained FileCat.exe (runtime and managed assemblies inside,
  native libraries beside it) and composite ReadyToRun. Weigh first and warm start, size, the Setup and portable
  layouts, signing (fewer files to sign), the SBOMs, updates, the helper processes FileCat starts from its own
  executable, crash dumps, and how antivirus heuristics treat large single-file executables. A packaging change of this
  size is the owner's decision.
- **D. Say that it is starting.** If the first start still takes more than a few seconds: Setup's finish page and
  DOWNLOAD.md say so, and, only if B and C leave a gap, a small native window shows before Avalonia starts.
- **Not a fix:** Defender exclusions or any other security setting. FileCat never adds them and never asks users to.

## Phase 3: build and qualify

- Each chosen fix comes with its tests: the timeline's unit tests; for A, Setup script tests that the scan is bounded
  and skipped when Defender is absent; for C, the package, signing and SBOM checks the new layout needs.
- The next release's plan gets the W-FIRST-START gate, measured with the script on the candidate's signed Setup and
  portable ZIP on W11 x64, W10 x64 and W11 ARM64.
- When the gate passes, the release notes drop "First start on Windows"; otherwise they keep it with the new numbers.

## Decisions for the owner

- The gate's numbers.
- Whether Setup may ask Defender for a scan (A), and whether FileCat's Windows packaging may change (C).
