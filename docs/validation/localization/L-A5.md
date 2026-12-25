# L-A5: old translation hook becomes a desktop setting; tests pinned to English

2026-12-22 and 2026-12-23. Branch `l10n/MR-A2-language-choice`. Three commits, of which the last is the package's state:

| Commit | Holds |
|---|---|
| `5f495257b311645a657d91e276bfd59f93ff2ed2` | The removal of `lang/<culture>.json`, by itself, so that it can be taken back alone |
| `b4ff43723c8414d448a210f2d22b7491db5a701b` | `tests/PinUiLanguage.cs` with its tests, the scripts and the workflows |
| `5cfb1ba76a8aee8dbdf308b5a168f7e6054c3e22` | The same file as a setting of the desktop application, after the owner's answer |

## Result

The package is done. FileCat has one way to translate, its own catalogs. No test, tool or script depends on the language or the
regional format of the machine it runs on.

**A person's own command labels stay** (the owner's answer to question Q5 of the plan, §9.2.1). `lang/<culture>.json` is read
from the settings folder and no longer from beside the executable. The file keeps its form, so a person only copies it; the
release notes say where to (`docs/release/UNRELEASED.md`, "Changed").

- The desktop application alone reads it (`CommandLabelFile.Read`, called by `AppServices`). An elevated or root process, the
  terminal, the helpers and the workers do not.
- The language that chooses the file is the system's, as .NET knew it before FileCat set its own (`Loc.SystemUICulture`).
- Read are regular files of at most 1 MiB that are no link. A label that breaks a line, holds another control character or one
  that turns the direction of the text, or shows nothing, is left out. An unknown command ID changes nothing.
- A label changes what is displayed. IDs, keys and search words stay.
- New for people: a label may hold an underscore. Menus read a single one as the mark of an access key, so FileCat writes it twice
  there; before, "Copy_all" lost its underscore in a menu.

## Commands

On `b4ff43723`, unless the row names another commit. Every row ended without a failed test. The seven projects of the last rows are the whole test projects with the
filter `Gate!=release`.

| Command | Where | Passed | Skipped |
|---|---|---|---|
| `BUILD` | Windows 11 x64 | 0 warnings, 0 errors, 111 s | |
| Builds of the seven programs outside the solution (`eng/Screenshots`, `tests/FileCat.Screenshots`, `tools/FileCat.InstanceSmoke`, `FileCat.PageEngineSmoke` and the three harnesses of `FileCat.NativeAcceptance`) | Windows | 0 warnings, 0 errors each | |
| `CHECKS`: `generate --check`, `validate` | Windows, Linux, macOS | 0 errors, 0 warnings, 0 notes | |
| `L10N-TESTS` | Windows, elevated shell | 1,852 | 0 |
| `TEST FileCat.Core.Tests Command` | Windows | 224 | 5 |
| `TEST FileCat.Core.Tests Command` on `5cfb1ba76` | Linux | 228 | 23 |
| `CommandLabelFileTests` and `CommandTests` of `FileCat.Core.Tests` on `5cfb1ba76` | Windows | 44 | 2 |
| `TEST FileCat.App.Tests` with `OwnCommandLabels`, the context menus and the command search on `5cfb1ba76` | Linux | 97 | 21 |
| `TEST FileCat.App.Tests` with `OwnCommandLabels`, the menus, the command search and the start (160 tests) on `5cfb1ba76` | Windows, medium integrity | 149 | 11 |
| `L10N-TESTS` on `5cfb1ba76` | Linux | 1,852 | 2 |
| `python eng/ci/gitlab/generate.py --check` and its unit tests | Windows | files match; 36 tests, 3 of them skipped | |
| Localization.Tests | Linux x64 (WSL, Ubuntu 24.04, `LANG=C.UTF-8`) / macOS 27.2 arm64 (`en_US.UTF-8`) | 1,850 / 1,850 | 2 / 2 |
| Core.Tests | Linux / macOS | 13,582 / 13,508 | 665 / 739 |
| App.Tests | Linux / macOS | 4,136 / 4,109 | 492 / 519 |
| Terminal.Tests | Linux / macOS | 1,084 / 434 | 37 / 687 |
| Application.Tests | Linux / macOS | 46 / 26 | 2 / 22 |
| Remote.Tests | Linux / macOS | 2,497 / 2,757 | 342 / 82 |
| Rendering.Tests | Linux / macOS | 1,153 / 1,150 | 12 / 15 |

The pin changes the regional format of the Linux run from the invariant one of `C.UTF-8` to `en-US`; no test depended on it. The
Windows run of every test project belongs to the whole-solution run of MR-A2, after its last package.

**The skips of `L10N-TESTS`** on Linux and macOS are the two tests of the languages that Windows keeps for each process. Those of
the other projects are the tests of another operating system, of a service that the machine does not have, or of an account with
other rights; the pin adds none.

## Evidence

**The old way is gone.** `git grep CommandTranslations` finds nothing in `src/` and `tests/`. The literal `"lang"` has three hits
in `src/`: the folder in the settings (`CommandLabelFile.FolderName`), and in `src/FileCat.Core/Localization/StoredText.cs`
(lines 85 and 199) a member of a stored text's JSON, written by L-A3. Nothing reads a label from beside the executable.

**Tests of the label file:** `CommandLabelFileTests` (the retained reader tests and a file of the old form in the new place; what is
no label; the closest culture; a link, a pipe and a file above the limit; an elevated process), `OwnCommandLabelsTests` (menus,
key bar and an elevated window of the desktop application), `OwnLabelsTests` (a search of `src/`: one caller, the desktop
application) and `LocStartTests.The_systems_language_stays_known`.

**The scripts that set `FILECAT_UI_LANGUAGE=en`** start FileCat or filecat-tui and read its words:

- `eng/Screenshots/capture-terminal.py`, `eng/video/record_mac_tui.sh`
- `eng/validation/flatpak-bridge-app-startup-test.py`, `eng/validation/terminal-gate1/gate1_trace.py`
- `eng/TerminalHostComparison/`: `pty-archive-diff.py`, `pty-bare-exit.py`, `pty-copy.py`, `pty-extra-data-windows.py`,
  `pty-file-diff.py`, `pty-ftp.py`, `pty-hex-edit.py`, `pty-image-recovery.py`, `pty-local-commands-windows.py`,
  `pty-real-prepare.py`, `pty-suspend.py`, `test-elevated-read-only.py`, `test-elevated-read-only-windows.py`,
  `test-installed-archive-contract.py`, `test-installed-archive-recovery.py`, `test-installed-archive-worker.py`,
  `test-installed-encrypted-edit.py`, `test-installed-encrypted-edit-windows.py`, `test-installed-mac-archive-worker.py`,
  `test-installed-terminal.py`, `test-installed-workflows.py`, `test-mac-archive-exchange-recovery.py`,
  `test-mac-archive-recovery.py`, `test-terminal-deb.sh`, `test-windows-copy-cleanup-pty.py`, `test-windows-terminal.py`,
  `vte-m65-check.py`, `vte-m66-check.py`

**Those that need nothing:**

- `pty-crash-scratch.py` and `pty-scale.py` start filecat-tui through `pty-copy.py`, which sets the variable; `conpty.py` is the
  library of scripts in the list.
- `eng/fedora/build-rpms.sh`, `eng/package-terminal-linux.sh`, `eng/package-terminal-macos.sh` and `eng/nix/test.nix` read the
  version, and the last one the title of the window, which is the product's name.
- `Measure-Startup.ps1` reads JSON, `eng/validation/broker-startup` exit codes, and `test-launch-guard-tmpfiles.sh` no program's words.
- `run-elevated-read-only-linux.sh` starts a script of the list. The scripts that start test projects and probes start programs
  with the pin compiled in.

**The twelve workflows** under `.github/workflows/` have `FILECAT_UI_LANGUAGE: en` in their `env` block. The generated
`eng/ci/gitlab/workflows.json` holds it; `.gitlab-ci.yml` did not change.

## What differs from the plan's text

- **The pin asks for the invariant mode in the environment too**, not only in the program's settings, as .NET does: a sandboxed
  archive worker gets it as `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, and `en-US` does not exist there.
- **`Child_process_is_English`** covers an ordinary and an elevated child and has a control without the pin. `ProbeProcess` got
  `RunPinned` for it, because `Run` keeps the pin's variable from a child.
- **The 225 hand-run scripts of `tests/FileCat.NativeAcceptance`** are outside `eng/`, and the plan names no change for them. Most
  start a program and read its words, so the folder's `README.md` now tells its reader to set the variable first.

## For later packages

- **A test of another language** gives the child process its environment (`ProbeProcess.Run`), and **one of another regional
  format** uses `Loc.UseForTest`.
- **A new program that tests or tools start** and that is not under `tests/` compiles `tests/PinUiLanguage.cs` by an item of its
  own; `PinnedLanguageTests` lists the two that do.
