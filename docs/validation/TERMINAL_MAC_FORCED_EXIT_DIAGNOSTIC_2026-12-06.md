# Mac forced-exit diagnostic — 6 December 2026

## Question and method

A baseline Mac `LANG=C` 1,006-file F5 review assertion at source `98302963` left the Python harness and FileCat child in the OS exiting state for about six minutes after TERM/KILL. This diagnostic repeated a deliberate assertion immediately after the F5 review on the current exact-source arm64 human-check build `569cd83a80b0ea73bf24867ef9c8daa34b927b4d`. Each run used an owner-only private stage and fixture, low-priority process, a harness with a four-second TERM/KILL reap window, and a 25-second independent supervisor cap. The tested Mac archive SHA-256 was `84c2396d4c4fb5e77d90b7633c398f48c9c4ae2d1ed0f0909e08230b678d59c5`; source identity and strict ad hoc signature matched.

## Observations

Three forced-assertion runs reached the reviewed 1,006-item F5 screen and reported `ABORT_REAPED False` after the harness window. The supervisor returned within its cap on every run. The third run sampled the exact app PID `27572` by `ps -p` and `kill(pid, 0)`: around 3.2 seconds it was sleeping in the active app command; from 3.4 through 7.2 seconds its state contained `E` and its command was `(filecat-tui)`; at 7.43 seconds the PID was absent. The native Mac `ps` manual defines `E` as “The process is trying to exit” and says a process blocked while trying to exit is shown as `<exiting>`. The trace is `.tmp/human-check/mac-569cd83a-process-samples3.log`; the harness and supervisor logs are `.tmp/human-check/mac-569cd83a-forced-abort3.log` and `mac-569cd83a-abort3-supervisor.log`. Earlier bounded runs are preserved as `mac-569cd83a-forced-abort{,2}.log` and corresponding supervisor/process-sample logs.

No transfer was submitted in these runs. After each child vanished, an independent native read checked all 1,006 original one-byte files, an empty target and no journal; then the exact private fixture and stage were removed. Normal F5 cancellation, Escape/F10 and the later 1 MiB Operations copy exited cleanly on this Mac at their reviewed source revisions.

## Disposition

The diagnostic established a macOS forced-exit process-state delay after TERM/KILL, rather than a FileCat UI still accepting input or transferring bytes. It does not reproduce on normal FileCat exit. No product change can make a process run application cleanup after SIGKILL while macOS holds it in `E`; the six-minute baseline duration was not repeated by the bounded runs. The abnormal-exit diagnostic is closed with this OS teardown observation. It is not evidence that a Developer ID/notarized clean install or other release gate has passed.
