| Host | Run | 1.1.0 | 1.0.0 and the device |
|---|---|---|---|
| desktop | No 1.0.0; then 1.0.0 started during the scan | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (FileCat); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |
| desktop | A: 1.0.0 running first | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| desktop | B: 1.0.0 started at startup-before-write | refused before the device opened | its census at startup-before-write: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at before-consent | refused with the device held, before any read | its census at before-consent: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at after-consent | refused with the device held, before any read | its census at after-consent: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at before-open | refused with the device held, before any read | its census at before-open: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at after-open | refused with the device held, before any read | its census at after-open: running (FileCat); device unchanged |
| desktop | Census uncertain, no root census | refused before the question | device unchanged |
| desktop | The other 1.1.0 host started during the scan | second host refused before writing | the tui host: refused at startup, no files; device unchanged |
| desktop | A renamed 1.1.0 copy running | 1.0.0 sees the renamed copy | its census renamed 1.1 desktop running: running (nerd-gui); device unchanged |
| desktop | A: 1.0.0 running first, as root | refused at startup | device unchanged |
| desktop | A: 1.0.0 running first, as root and renamed | started; scan refused before the question | device unchanged |
| desktop | No 1.0.0, under strace | scanned | strace: 2 opens, 19 reads, the first after the after-open release; device unchanged |
| desktop | B: 1.0.0 started at after-open, under strace | refused with the device held, before any read | strace: 2 opens, 0 reads, the exclusive descriptor closed unread; device unchanged |
| desktop | A: 1.0.0 running first (1.0.0 in 1.1.0's own profile) | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| desktop | B: 1.0.0 started at after-open (1.0.0 in 1.1.0's own profile) | scanned: 1.0.0 had exited at once (one instance per profile) | its census at after-open: running (FileCat); 1.0.0 exited at once (one instance per profile); device unchanged |
| desktop | No 1.0.0; then 1.0.0 started during the scan (1.0.0 in 1.1.0's own profile) | scanned; 1.0.0 started later exited at once (one instance per profile) | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (FileCat); its root census (1.1 scan open): running; 1.0.0 exited at once (one instance per profile); mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan exited at once; mount and udisksctl, after both exited: mounted; device unchanged |
| tui | No 1.0.0; then 1.0.0 started during the scan | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (filecat-tui); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |
| tui | A: 1.0.0 running first | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| tui | B: 1.0.0 started at startup-before-write | refused before the device opened | its census at startup-before-write: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at before-consent | refused with the device held, before any read | its census at before-consent: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at after-consent | refused with the device held, before any read | its census at after-consent: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at before-open | refused with the device held, before any read | its census at before-open: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at after-open | refused with the device held, before any read | its census at after-open: running (filecat-tui); device unchanged |
| tui | Census uncertain, no root census | refused before the question | device unchanged |
| tui | The other 1.1.0 host started during the scan | second host refused before writing | the desktop host: refused at startup, no files; device unchanged |
| tui | A renamed 1.1.0 copy running | 1.0.0 sees the renamed copy | its census renamed 1.1 tui running: running (nerd-tool); device unchanged |
| tui | A: 1.0.0 running first, as root | refused at startup | device unchanged |
| tui | A: 1.0.0 running first, as root and renamed | started; scan refused before the question | device unchanged |
| tui | A: 1.0.0 running first (1.0.0 in 1.1.0's own profile) | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| tui | B: 1.0.0 started at after-open (1.0.0 in 1.1.0's own profile) | refused with the device held, before any read | its census at after-open: running (filecat-tui); device unchanged |
| tui | No 1.0.0; then 1.0.0 started during the scan (1.0.0 in 1.1.0's own profile) | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (filecat-tui); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |
