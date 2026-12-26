# ADR-06: Worker isolation — Shell handlers and picture decoding

**Status:** Shell-host decision retained (P7, TV-16, 2026-09-28); current implementation clarified 2026-10-11.
The earlier scope described the Shell host as the only worker and reserved separate processes for future native
engines. FileCat now also decodes pictures with native Skia codecs in a separate FileCat process on every platform.
The implemented boundaries below supersede that obsolete description. Other archive, inspector and recovery
boundaries remain in ADR-07/ADR-08 and their release evidence; this document does not qualify them collectively.
I08 remains open for Unix policy, broader native permissions/lifetimes and installed-candidate qualification.

## Decision

**Shell handlers never run in FileCat.** Thumbnail and icon handlers are third-party native code that parses file
content. They run only in `FileCat.ShellHost.exe`, a helper beside `FileCat.exe` that FileCat starts on first use.
The helper answers one request at a time over its standard input and output with a length-checked binary protocol:
a kind, a size of at most 1024 pixels, and a path in; a status and premultiplied BGRA pixels out. In FileCat itself,
icons still come from file types only (`SHGFI_USEFILEATTRIBUTES`).

**The helper is restricted where Windows allows it.**

- It runs at low integrity. FileCat duplicates its own token, lowers it to S-1-16-4096, and starts the helper with
  `CreateProcessAsUser`. If Windows refuses, fallback requires a positively queried process token at most medium
  integrity, and the log reports the ordinary fallback. An elevated or unqueryable parent refuses to start the
  helper rather than passing administrator rights to a parser or handler. I312 records the controlled original
  high-integrity fallback and its correction; job limits alone did not prevent an administrator-protected write.
- A job object ends the helper with FileCat and allows it no child processes. It caps the helper's memory at 1 GiB
  and denies it the clipboard, global atoms, and desktop, display, system-parameter, and shutdown changes.
- It starts suspended and joins the job before any of its code runs. It inherits exactly two handles, its pipe ends
  (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`). Its environment turns off .NET diagnostics endpoints.
- At startup it refuses DLLs from network paths and low-integrity files, prefers System32 DLLs, and disables legacy
  extension points and non-system fonts. It also turns off error dialogs.

**Failures stay in the helper.** Each request has a deadline: 3 s for icons and 8 s for thumbnails. A helper that
misses one, crashes, or breaks the protocol is ended, and the next request starts a new one. The item that caused the
failure is not asked for again that session. Three failures within two minutes turn Shell pictures off until FileCat
restarts; Settings → Privacy shows why.

**What reaches the Shell.** `ShellPreviewPolicy` decides before anything is sent. It refuses shortcut-like types whose
handlers follow paths stored inside them: `.lnk`, `.url`, `.website`, `.library-ms`, `.searchConnector-ms`,
`.search-ms`, `.scf`, `.pif`, `.appref-ms`, and themes (`.theme`, `.themepack`, `.deskthemepack`, `.msstyles`), among
others. It also refuses `desktop.ini`, folders, and cloud placeholders, which would be downloaded. Files on network
and removable drives, including `\\server\share` and `\\?\UNC\` paths, are refused unless the user opts in.

**Where pictures appear.** Quick view (Ctrl+Q) shows the Shell's thumbnail for binary files, with the bytes a key away
(F3). Programs, icon files, and similar types show their own icons in lists. Both can be turned off in Settings →
Privacy. Shell property handlers and context menus are not part of this decision.

The helper executable has a second mode. Started with `--verify-trust`, it answers one request by calling Windows'
signature verification for one cabinet file (no user interface, no network) and exits. That API is a native parser of
untrusted data, so it stays out of FileCat's process; and its answer must not come from a process that has loaded
Shell handlers, so it does not run in the picture helper.

## Picture decoder boundaries

`PictureDecoder` starts FileCat with `--picture-worker` for each picture. The entry point reads encoded bytes from
standard input and returns bounded dimensions, format information and BGRA pixels on standard output. It uses
native Skia codecs. Admission permits four active decoders and 32 waiting requests; the parent applies a 30-second
deadline and checks returned fields and pixel extents. These are application controls, not a whole-process memory
ceiling across all viewers or a guarantee against native parser side effects.

- **Windows:** the decoder uses `SandboxedWorker`/`RestrictedProcess` with the same token, inherited-handle and
  job-start rules as the Shell host, a 1536 MiB per-process memory limit and one active process per job. Normal
  low-integrity launch and ordinary fallback are distinct states. I312 prevents elevated or unknown fallback;
  medium fallback retains ordinary-user access. Low integrity and job limits do not establish file-read or
  network isolation.
- **Linux and macOS:** the decoder uses `Process.Start` with redirected standard streams and diagnostics disabled.
  It inherits its parent's Unix UID and permissions; the launch route does not lower privileges. Its launch
  environment is cleared, then supplied only the diagnostic-port refusal and private parent-lifetime channel.
  **Linux x64** applies an all-thread seccomp process-creation filter before reading encoded input or entering native
  decoding. It refuses direct fork/vfork/exec calls and non-thread clone; clone3 returns ENOSYS so libc can create
  ordinary runtime threads through the checked clone path. Failure to install the whole filter refuses decoding.
  I332 observes the real worker's kernel state, complete healthy pixels, production-policy process/exec refusal,
  healthy threads and input left unread on forced installation failure. This is not a filesystem/network sandbox,
  a memory ceiling, a UID drop or containment of indirect influence through other processes. **Linux ARM64 and macOS**
  retain their existing policy; an observed deprecated/unsupported Mac C API is not shipped from a feasibility probe.
  Cancellation and disposal request termination of the live process tree and await the worker. I313 qualifies
  attached live-child cleanup. A dedicated parent-owned lifetime pipe also terminates the launched decoder root
  when FileCat dies, even if encoded stdin remains open elsewhere. Its reader starts before Linux’s all-thread
  policy and encoded input; normal completion marks the reader as stopping without blocking on its pipe read.
  I349 qualifies actual parent kill, Kill/Dispose, complete healthy pixels, failed starts and input-unread refusal.
  This is a cooperative root-lifetime control, not containment of detached/reparented descendants or malicious
  native code inside that process. Exited roots and broader Unix containment remain separate scopes.
  Process separation limits the immediate effect of a decoder crash.

[Current Windows controls](../release/1.0.0/evidence/E-I08-current-windows-worker-boundaries.md),
[ordinary-user Unix controls](../release/1.0.0/evidence/E-I08-current-unix-worker-boundaries.md),
[Unix environment correction](../release/1.0.0/evidence/E-I08-unix-worker-environment.md),
[I312 fallback controls](../release/1.0.0/evidence/E-I312-elevated-worker-fallback.md) and
[I349 parent lifetime controls](../release/1.0.0/evidence/E-I349-unix-picture-parent-lifetime.md) retain their exact producers
and finite observations. Synthetic permission helpers are not parser exploits or sandbox certification. Unix
containment remediation or an approved threat-model/scope decision remains a release gate; these clarifications
do not accept that risk or freeze the contract.

## TV-16 evidence

Windows integration tests start the real helper (`ShellHostTests`) and check the following:

- It reports low integrity. It cannot start a program or write a file in the user's temp folder.
- It still produces thumbnails through Windows' own image handler.
- A hang costs only its deadline. A crash is replaced by a new helper that answers normally. Neither item is retried.
- Repeated crashes turn pictures off.
- Excluded types, placeholders, and network paths never start the helper.
- Identical requests share one answer.

A headless UI test shows a thumbnail in quick view through the helper. Copy hooks were already disabled for Shell file
operations (`FOFX_NOCOPYHOOKS`, ADR-03).

## Consequences

- Low integrity means Windows' thumbnail cache cannot be written, so thumbnails are regenerated when needed. FileCat
  keeps its own in-memory cache of recent pictures instead.
- A handler can still open files that its own type refers to. The exclusion list and the local-drives default are the
  mitigation; network contact from other types is a residual risk documented here.
- The helper ships in every build, including the portable ZIP. It needs no privileges beyond the user's own and runs
  with fewer.

## Proposed amendment: archive workers (not decided)

Recorded 2026-11-10 for the [archive writing plan](../design/FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md), whose
hostile-input requirement includes enforceable time and memory containment. It describes boundaries that exist on the
archive-writing branch and are exercised by its tests; it qualifies nothing, and ADR-07's ZIP route stays in-process.

- **Roles.** Assessment, transformation and fresh verification are separate short-lived FileCat processes started with a
  fixed role argument, a random nonce and a cancellation pipe. They speak a nonce-bound frame protocol on standard input and
  output (1 MiB control frames, 64 KiB data frames, finite cumulative totals) and receive numeric read grants for the
  archive and captured inputs and one write grant for the stage; they never receive a path.
- **Parent enforcement.** The parent alone opens files, answers each read or write within its grant and IO allowance, and
  stops a worker after 30 seconds without useful progress, beyond its CPU allowance (derived from the real input bytes and
  members, at most 2 hours) or after 12 hours. One archive worker runs at a time; at most eight requests wait, and one
  profiled archive job prepares at a time, so the parent's retained preparation state has one job's bound.
- **Windows.** The worker runs in a less-privileged AppContainer with a restricted token inside a job object that limits
  committed memory and CPU, with an exact inherited-handle list and bounded error output.
- **Linux.** The worker runs in a delegated cgroup with memory and process limits, with seccomp and Landlock applied to all
  threads, a parent-death signal and a pidfd for exact reaping.
- **macOS.** No enforceable hard memory ceiling is available to an unprivileged process (RLIMIT_AS is refused, the footprint
  setter is not permitted), so macOS cannot meet the plan's memory gate as worded and stays read-only unless that gate is
  re-scoped by the user.
