# Terminal P6: macOS extended ACL inspection

Source checkpoints: `45e55e1b7a93d0100d45f012ff459609ae9a3a0a` (bound read-only adapter and screen) and `f3c685ad26e0681e87dc8b7aa587c00b4b6f5cb6` (readable `everyone` label and explicit ACE flag wording) on `codex/filecat-terminal-frontend`.

On macOS, `L` in local Properties reads the selected regular file or directory's ordered extended ACL. The read uses the listed native identity and does not follow a symbolic link. It shows the full original path, filesystem and object binding, octal mode, numeric owner/group, allow/deny order, exact principal UUID, decoded rights and inheritance, and raw rights/ACE flags. The well-known `everyone` UUID has a readable label while its UUID remains visible. `R` rereads only the same listed identity; a replaced path does not silently become the new object. The screen offers no ACL writer and creates no operation journal.

## Checked on the final source checkpoint

- Windows locked restore and Release build of `FileCat.Terminal.csproj`: passed with zero warnings and errors.
- Self-contained macOS arm64 human-check archive: SHA-256 `bf062b63b3e9f3caac6ad4b93c73275d6dd757483a898d80e330ba1c121bbce0`. The hash matched after transfer, and the extracted Mach-O arm64 executable reported `f3c685ad26e0681e87dc8b7aa587c00b4b6f5cb6`, Terminal.Gui 2.6.0 and the ANSI driver.
- A private macOS 27.2.1 arm64 PTY on local APFS drove 14 passing assertions at 80×24 and 60×18. Native `chmod` fixtures had ordered `everyone deny delete` and `everyone allow read` rules. The terminal preserved their order, showed decoded rights, raw values and the principal UUID, and kept the exact path accessible at 60 columns with a visible return footer. A directory rule displayed `add file` rather than the file right's `write` label.
- Native `ls -le`, mode `0640` and file bytes were unchanged after viewing. Removing the ACL and pressing `R` showed its absence on the same object. Replacing the path and pressing `R` reported the original binding unavailable and left the replacement bytes untouched. The terminal exited normally and created no `.fcj` journal.
- Isolated, low-priority WSL desktop permission regression filter: 81 passed, 0 failed, 83 platform-specific skips.

This verifies a read-only human-check slice. The macOS archive is not a signed, notarized installed release. Clean quarantine-marked launch, mixed-version live-device interlock, and final Mac package qualification remain release gates. The private fixture and PTY stage were removed after the run.
