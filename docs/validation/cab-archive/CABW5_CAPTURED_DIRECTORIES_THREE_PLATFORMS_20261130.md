# Captured CAB directory planning on three platforms

The test added at commit `661c43afd78fa6837cdd65b17c64c472491826f5` passed **1/1** on Windows x64, Apple Silicon macOS and Ubuntu x64. It exercises the captured-input workflow, including a directory kept by an existing CAB file, one kept by an added file, one omitted because no output file uses it, and one omitted after deleting both files under its path. A directory-only request against an existing CAB is refused with `CAB-OP-09` before planning. The plan retains all captured directory owners and identifies only the omitted IDs.

The [receipt](runs/WP-W5-captured-directories-661-three-platforms.json) binds the test source and assembly hashes to the retained local TRX files. Windows ran commit `661c43afd`. The Unix snapshots started at commit `15c300060` with the [previously recorded test-only overlays](runs/WP-W3-W6-callers-22d-three-platforms.json) and the new test file overlay. The CAB production scopes listed in the receipt are identical between the base and candidate. Each run used Release, `--no-restore`, one MSBuild worker, and the named test filter. The new selection passed on each platform with no skips or failures.

This covers a previously open captured-directory branch of WP-W5. The rest of the `TESTS.md` §5.3 matrix and the Quantum planner case still need their own evidence; WP-W5 and G-WRITE remain open.
