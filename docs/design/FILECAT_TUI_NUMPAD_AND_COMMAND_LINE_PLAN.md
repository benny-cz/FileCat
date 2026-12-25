# filecat-tui: numpad keys and an always-open command line

**Planned for the next release after 1.2.0.** The owner asked for this plan on 22 December 2026 and accepted every
recommendation in it the same day. Both sections are built, and [the live checks](#live-checks) are done as far as they
could be. It covers items 20 and 21 of the [implementation status](../IMPLEMENTATION_STATUS.md#resume-here-next-slices-in-order).
Code references are to `main` at f3eabf930; paths are under `src/` unless they say otherwise.

1. **Bug.** In the command line, numpad Enter types `\u{E046}` instead of running the command. The main Enter works.
2. **Request from a user.** A setting that keeps the command line available, so `;` is not needed first.

Both were seen on Windows. The code is shared, so both changes reach Linux and macOS too.

## 1. Numpad Enter

### What happens

| Where | Numpad Enter today |
|---|---|
| Command line, Location, filter, rename, new folder | Adds an unwanted character, shown as `\u{E046}` |
| Copy and move reviews | Adds it to the destination path (`FileCat.Terminal/LocalTerminalSession.cs:2867`) |
| Password prompts | Adds a hidden character, so the password is wrong |
| Panels, and lists without a text field | Nothing |

### Cause

Terminals that support the kitty keyboard protocol report numpad Enter as its own key, number 57414 (hex E046).
FileCat's toolkit, Terminal.Gui 2.6.0, does not know that number and passes it on as the character U+E046. FileCat then
takes it for typed text (`FileCat.Terminal/TerminalKeyTranslation.cs:23,50`; `TerminalTextField.cs:98`;
`TerminalInput.cs:82`).

- **Reproduced** without a terminal, with FileCat's own compiled key and text-field code: `echo a` followed by
  `ESC [ 57414 u` shows `echo a\u{E046}`. A five-character password became six characters long.
- **Why now:** Windows Terminal 1.25 added the protocol, and 1.25.2733 (2 October 2026) corrected its numpad Enter
  ([#20551](https://github.com/microsoft/terminal/pull/20551)).
- **No toolkit update to take:** 2.6.0 is the newest release, and its
  [development branch](https://github.com/tui-cs/Terminal.Gui/blob/develop/Terminal.Gui/Drivers/AnsiHandling/KittyKeyboardPattern.cs)
  has the same gap.

Other keys have the same fault. The Menu key, Pause, and the media and volume keys also type unwanted characters. Numpad
digits type correctly but are not recognized as digit keys, so 1 to 9 in the hotlist ignore them
(`LocalTerminalSession.Hotlist.cs:57`).

### Change

What was planned; [what was built](#what-was-built) follows the tests. In `TerminalKeyTranslation.cs`, while the terminal
uses the protocol:

| Code | Key | Becomes |
|---|---|---|
| 57414 | Numpad Enter | Enter, with any Ctrl, Alt or Shift |
| 57399–57408 | Numpad 0–9 | The same key and text as the main digits |
| 57409–57413, 57415, 57416 | Numpad `.` `/` `*` `-` `+` `=` `,` | The same key and text as the main character |
| 57363 | Menu | `Apps`, which opens the Actions menu |
| Any other code in U+E000–U+F8FF that brings no text | Pause, media, volume, numpad 5 without NumLock | A named key that types nothing |

- **Do not** name the numpad operators `Add` or `Divide`. `Num/` is the shared chord for "Open terminal here"
  (`FileCat.Core/Commands/CommandRegistry.cs:499`), so numpad `/` would open a shell instead of the filter.
- `Program.cs:534-537` notes whether the protocol is on only after translating the key. Swap the two, so the first key is
  right too. Without the protocol, a character from that range (a Nerd Font symbol, say) stays text.
- In `LegacyKeyPattern.cs`, also read `ESC O M` as Enter. Terminals in keypad mode without the protocol send that, the
  toolkit drops it, and .NET turns keypad mode on under Linux and macOS (`Program.cs:107`).

### Tests

Raw key bytes through the existing `HostKeys` helper:

- `echo a` and numpad Enter runs the command, with NumLock on and off.
- Every numpad key gives the same key and text as its main-keyboard twin; numpad 1 opens the first hotlist entry.
- Numpad Enter submits a password prompt and leaves the password unchanged. In a copy review it acts as Enter and leaves
  the destination unchanged.
- Menu opens the Actions menu. Pause and the volume keys type nothing in a field.
- Without the protocol, a private-use character is still text. `ESC O M` is Enter.

### What was built

Every row of the table above, in a different place: `KittyPrivateUsePattern.cs` and `LegacyKeyPattern.cs` read the escape
sequence itself. There a key's number and a typed character of the same value look different, so FileCat does not need to
know whether the protocol is on, `Program.cs` stays as it was, and a Nerd Font symbol is text with the protocol on, too.
Where a terminal sends a key's character once more after the key, it is still typed once.

The Menu key opens the Actions menu only where the terminal passes it on. Windows Terminal opens a menu of its own by default.

Testing the raw bytes turned up four more faults, all fixed here:

| Fault | Cause |
|---|---|
| Numpad 5 without NumLock could end the session | `ESC [ 57427 ~`, one of its two forms, made the toolkit throw |
| Characters from a dead key, an input method, or Option on a Mac were lost with the protocol on, and so was a key that types two characters | They arrive as text under key number 0, which FileCat dropped |
| In keypad mode, numpad 4 copied (F5), and most other numpad keys did nothing | The toolkit reads `ESC O t` as F5 and knows few of the others |
| `ESC O M` never reached the key code | The toolkit takes any sequence ending in M or m for a mouse report |

FileCat now also turns keypad mode off at every start (`ESC >`), since .NET turns it on under Linux and macOS. The codes
are still read, for a terminal that stays in that mode.

`TerminalNumpadKeyTests` replays the bytes.

## 2. Command line always open

### What exists

`;` opens a command line for one command. After it runs, the panels are back and the next command needs `;` again
(`LocalTerminalSession.Commands.cs:74,181`). The terminal app has no settings page: command settings are in
`terminal-commands.json` (`TerminalCommandSettings.cs:19`). The desktop app already shows a command line by default
(`FileCat.Core/State/StateModels.cs:97`).

**The conflict.** On the terminal's panels almost every letter is a command: D is disk usage, F finds, W opens working
sets. If the line is always ready for typing, those letters have to type instead.

### Behavior with the setting on

It is off by default, and nothing changes while it is off.

- **The line** is one row above the key row, with the active folder as its prompt. The file list gets one row less.
  Terminals smaller than 60×18 browse as today.
- **Typing** goes into the line. A pasted single line does too.
- **While the line is empty**, keys that type nothing act on the panels as today: arrows, Tab, Insert, F-keys, Ctrl and
  Alt chords, Enter (opens) and Backspace (goes up). So do Space, `+`, `-` and `*` (marking), `?` (Help) and `!` (reviews
  one command). `;` does nothing, so the old habit is harmless.
- **Once the line has text**, Enter runs it, Esc clears it, and Left, Right, Home, End, Backspace, Delete, Space and the
  Ctrl editing keys edit it. Up, Down, PgUp, PgDn, Tab, Insert and the F-keys still act on the panels.
- **Letter commands** move to the Actions menu, opened with Ctrl+G, Shift+F10 or the Menu key. In the terminal app Ctrl+G
  already lists the actions on review pages (`LocalTerminalSession.cs:601`) and does nothing on the panels. In the desktop
  app it runs a command for each item (`FileCat.Core/Commands/CommandRegistry.cs:352`), so the two apps would differ.
- **`cd folder`** moves the active panel, as in the desktop app. Today it runs in a shell that exits at once, so nothing
  visible happens.
- **After a command**, FileCat waits for a key, as `!` does, so the output can be read. `waitAfterCommand` turns that
  off.
- **Where commands cannot run** (a server, an archive, the Registry, a phone), typing still goes into the line. Enter says
  why it cannot run and keeps the text.
- **Vi keys**, if also on, keep working on every page except the panels, where letters now type.
- **Screen readers:** the cursor stays on the focused file while the line is empty and moves into the line with the first
  character.
- **Held keys:** an Enter held past the end of a command must not open the focused folder. A Backspace held past the start
  of the line must not leave the folder.

Elevated sessions do not run commands, so they ignore the setting.

### The setting

- In the app: an Actions menu entry, "Command line: always open" or "Command line: opens with ;". It applies at once and
  is saved.
- In the file: `"commandLineAlwaysOpen": true` in `terminal-commands.json`. Saving changes only that value, so hand-written
  openers and comments stay.
- FileCat 1.2.0 rejects settings it does not know (`TerminalCommandSettings.cs:13`). If it shares the profile, it reports
  the file and uses its defaults, with Enter-to-open off.

### Change

| File | Work |
|---|---|
| `TerminalCommandSettings.cs` | The new value and its save |
| `LocalTerminalSession.CommandLine.cs` (new) | The standing line. One check in `OnKeyCore` before vi keys (`LocalTerminalSession.cs:490`), so no letter command can act first, including Z (529) and `?` (562) |
| `LocalTerminalSession.Commands.cs` | Enter hands the line to the existing prepare and launch steps, so every folder and selection check stays (74, 132, 174) |
| `LocalTerminalSession.Display.cs` | The row, the panel height (16, 416) and the key rows |
| `LocalTerminalSession.Actions.cs` | The switch, and the panel commands the menu lacks today: O, T, R, Y, E, V, M, U, Z, `=`, `+` `-`, `*`, `,` `.` and `[` `]` |
| `FileCat.Core` | The desktop's `cd` parser moves here, so both apps share it (`FileCat.App/ViewModels/MainViewModel.CommandLine.cs:96`) |
| Help, Key capture, release notes | The setting, and where the letter commands went |

### Tests

- Off: the existing panel key tests pass unchanged.
- On: every plain-key panel command types its character and does nothing else, and each has a menu entry.
- Empty line and line with text: each key above does what this plan says, and the text survives a panel or folder change.
- Enter runs in the active folder. A refused or replaced folder keeps the text.
- `cd ..`, `cd "a b"`, `cd /d D:\x`, and a folder that does not exist.
- Held Enter and held Backspace.
- Saving keeps comments and openers, and refuses a file it cannot read.
- Screens at 60×18 and 80×24, and below 60×18; vi keys on; the cursor position for screen readers.

### What was built for the line

Everything above, with these choices the plan left open:

- **`:` on an empty line also opens the Actions menu.** Some terminals keep both Ctrl+G and Shift+F10, for example Zellij
  inside GNOME Terminal. Without a plain key, the menu could not be reached there, and neither could the entry that turns
  the setting off. The key row names the first of the three keys that the terminal and the key file leave free.
- **A letter command** is the menu's key, the letter, Enter: a single typed key puts its own entry first. If no command has
  that key where the panel is, nothing is chosen, so Enter cannot run another command by surprise.
- **`cd` reads its folder as the platform's shell does:** quotes, escapes, `%f`, inserted names, and environment variables.
  A line that does more, such as `cd src && make`, goes to the shell. A folder that does not open keeps the text. A line
  reviewed with `!` still goes to the shell as it is.
- **Earlier commands** (up to 100) are also two entries in the menu, for a terminal that keeps Ctrl+P, and `!` and `;`
  commands are among them. While the setting is off, nothing is kept.
- **A held key** counts as held until 1.2 seconds pass after its first press and 0.6 seconds after each repeat, or until
  another key comes. The key that ends the wait after a command is treated the same way.
- **While FileCat checks the folder**, Enter again waits and any other key gives the command up, so a key never changes a
  command that is about to run.
- **Every message, Help and Key capture** name the keys that work: "Ctrl+G, R, Enter" instead of "R" while letters type.
- **An unsaved change** (no settings folder, or a file FileCat cannot read) lasts until FileCat exits, and says so.

`TerminalCommandLineTests` and `CdCommandTests` cover it, and one test runs the packaged host in a real terminal on Linux
and macOS.

## Decisions for the owner

All five were decided as recommended on 22 December 2026.

| # | Question | Recommended | Otherwise |
|---|---|---|---|
| 1 | Letters while the line is always open | They type; commands are in the menu | Letters stay commands and the line is only shown, so `;` is still needed |
| 2 | After a command | Wait for a key, so the output can be read | Return at once, as `;` does today |
| 3 | `cd` | Moves the active panel, also after `;` | Leave it as it is |
| 4 | Earlier commands | Ctrl+P and Ctrl+N recall them until FileCat closes, since commands can hold passwords | Save them, as the desktop app does; or leave recall out |
| 5 | Release | Both together | Numpad fix first, as 1.2.1; it is a separate commit either way |

## Order of work

1. Numpad fix and its tests, as its own commit.
2. The missing menu entries, and Ctrl+G on the panels, as their own commit. Both are useful with the setting off.
3. The setting, the standing line, `cd`, the wait and recall.
4. Help and release notes.
5. One merge request with the full pipeline.
6. Live checks with the packaged app, below.

**Windows 11 and Windows 10 VMs**, each in Windows Terminal 1.25.2733 or later and in the classic console:

- Numpad Enter in the command line, on a folder, in Location, in a copy review and in a password prompt.
- Numpad digits in the hotlist; the Menu, Pause and volume keys.
- With the setting on: `dir`, `mkdir x`, `cd ..`, a command that fails, and a restart to see that the setting is kept.
- A Czech keyboard layout: the digit row, and `@`, `\`, `[` and `]` with AltGr.
- NVDA reads the focused file while the line is empty, and the typed text afterwards.

**Linux and macOS:** numpad Enter and the always-open line in GNOME Terminal, in one terminal with the kitty protocol, and
in macOS Terminal.

### Live checks

On 23 December 2026, with builds of the branch, everything in the Windows list but NVDA passed on Windows 11 and Windows 10,
in Windows Terminal 1.25.3131, which speaks the kitty protocol, and in the classic console. GNOME Terminal on Ubuntu 24.04
passed too. Not checked: NVDA, macOS Terminal, and a terminal with the kitty protocol on Linux.

## Not known yet

- What NVDA reads while the line stays open, and whether a terminal with the kitty protocol on Linux and macOS Terminal behave
  as the bytes in the tests say.

## Not included

Tab completion, PowerShell as the command shell, a general settings page, and a fix in Terminal.Gui itself. No report of
the gap turned up in its issue list; reporting it would be a public post, so that is the owner's call.
