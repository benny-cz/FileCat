# Terminal P6: macOS local mode review

Source checkpoint: `62240eb20e6384e0541d9ee8ff87bd88a3aaa673` on `codex/filecat-terminal-frontend`.

The terminal's `M Mode` action now uses the same reviewed Darwin permission operation and journal as desktop. It accepts one ordinary local file or directory from Properties, binds its listed native identity, shows the exact old and proposed octal mode, native call and route caveat, then submits only after `Y`. The existing desktop qualification switches, `FILECAT_QUALIFY_MAC_PARENT_WRITES` and `FILECAT_QUALIFY_MAC_DESCRIPTOR_WRITES`, control the terminal writer as well. With neither switch set, the Mac editor shows the writer's release-qualification refusal and cannot prepare a job. Linux keeps its existing bound mode route.

The Mac recovery reader now inspects the current path without writing. It compares native identity and the available owner, mode, ACL and flags revision with an interrupted permission intent. It shows the current mode, owner and extended ACL state and explicitly identifies a replacement. Recovery does not replay a call.

## Checked on the source checkpoint

- Windows `dotnet build src/FileCat.Terminal/FileCat.Terminal.csproj -c Release --no-restore`: success, zero warnings or errors after a locked restore refreshed Windows paths overwritten by the WSL build.
- Isolated WSL Linux terminal mode review: 3 passed, 0 failed. This covers cancel, verified mode and journal, interrupted read-back and replacement refusal on the existing Linux route.
- Isolated WSL desktop permission regressions: 81 passed, 0 failed, 83 skipped because those cases target other platforms.
- Self-contained macOS arm64 human-check tar from this commit: SHA-256 `ab50c064d953e7135e332931875ec02df8d9958a5c33a6b40cf99f9de78b45f5`. Hash matched after transfer. The host was macOS 27.2.1 arm64; the private fixture was on `/System/Volumes/Data` (local APFS). No other FileCat app or terminal session was running.
- A real Mac PTY drove Properties and Mode at 80×24 and 60×18. With qualification off, the writer refused and left the file and journal untouched. With the parent route enabled, the review displayed `fchmodat`, the name-replacement caveat and the full source path; Esc made no write or journal; `Y` changed only the requested mode, kept file bytes, and completed the private permission journal. Removing the journal's final `end` simulated an interrupted receipt; `F12`, `I`, `R` matched the current original native identity and mode. Replacing the path made the next read report a different native identity without changing the replacement. With only the descriptor route enabled, an executable fixture reviewed `fchmod` on the retained descriptor and applied the requested mode while preserving bytes. All PTY assertions passed and every spawned terminal exited normally.
- At 60×18, the `Check`, `Receipt`, parent-route warning, complete wrapped path, and `Y Apply` remain legible. Scrolling reveals both ends of the full binding caveat while the approval footer stays visible.

This is a human-check payload with a private account guard, not a signed installed Mac release. The Mac writer remains off by default. An installed, quarantine-marked Developer ID/notarized clean launch, the mixed-version live-device interlock, and final Mac package qualification remain open gates; this check does not clear them.
