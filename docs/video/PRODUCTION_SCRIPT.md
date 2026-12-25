# FileCat video production script

This is the recording and editing script for the README and filecat.eu videos. It is intentionally written around **actions and visible results**, so the same footage can be remade after controls move. Use the current command names and shortcuts from the app; do not try to reproduce old screen coordinates. The first three completed edits and their source captures are recorded below.

## Shared capture rules

- Record the shipping candidate or a clearly identified source build. Log its version and Git commit in the capture record below. Use English UI, ordinary user accounts, and disposable data. Keep passwords, private host names, personal files, and unrelated notifications out of frame.
- Capture 16:9 at 1920 × 1080 or higher, at a steady 30 frames per second. Keep the FileCat window large enough that filenames, review destinations, and results can be read at the webpage's normal width. Use one consistent pointer size and display scale within each platform.
- Use actual screen recordings of FileCat. Cuts may shorten waiting and theme-picker navigation; do not speed through a review or a result. Hold each theme for at least one complete, recognizable action, and identify it in the picker or captions. Start and end on live app footage; use no title cards.
- Sound: natural keyboard, mouse, and UI sounds, with no voiceover or music. Record a clean room or system track, then level it gently. Do not add clicks for actions that were not performed.
- Prefer a fresh FileCat profile or `--data` folder for each take. Recreate fixtures in a **new empty folder** using [`prepare_demo_fixtures.py`](../../eng/video/prepare_demo_fixtures.py). It refuses a nonempty destination, so a retake cannot silently inherit changed files. Put FileCat's profile state outside the demo file trees.
- Before a take, do a short rehearsal of each review and confirm the current package supports the intended action on that platform. If a command has changed, record the new route in the capture record and preserve the action and visible outcome below.

### Fixture preparation

Run the generator **on each recording system** so the Mac Update example keeps its fixed modification times. It uses only Python 3's standard library.

```text
python3 eng/video/prepare_demo_fixtures.py --root <new-empty-recording-folder>
```

On Windows, `python` may be the command instead of `python3`. The output contains `video1`, `video2`, `video3`, `sftp-demo`, and `fixture-manifest.json`. The manifest records sizes and SHA-256 hashes of the starting files. Never record the generator or the manifest as app content. For a retake, choose a new root, such as `take-02`; do not reset a used root in place. A recording folder on an ordinary local NTFS, ext4, or APFS volume is preferred.

For the SFTP scene, provision a separate, isolated OpenSSH server with an unprivileged `demo` account and copy `sftp-demo/Release` into that account. The server and all of its files are fictional. Give the Ubuntu client the local alias `files.filecat.test` through its hosts file, mapped to the server's private address; `.test` is intentionally not public DNS. Save a FileCat connection named **FileCat demo server**. Use a disposable key or password that is never shown or shipped. The connection must actually work during recording. On a fresh profile, the host-key review can be shown if it fits the edit; never pre-answer it with a cut that makes a trust decision look automatic.

## Video 1 — Everyday file work

**Target:** 85–105 seconds. **Platform:** Windows VM. **Themes, in order:** Classic Dark, Terminal, DOS Commander. **Starting panels:** `video1/windows/Source` on the left and `video1/windows/Backup` on the right. **Story:** keep reference material in a tab, take a few project files to a backup, then organize the remainder.

| Time | Picture and action | Result to hold |
| --- | --- | --- |
| 0:00–0:23 | Open with the two folders side by side in **Classic Dark**. Open `Reference` in a second tab of the source panel, switch to it, then return to the `Source` tab. Mark `brief.md` and `diagram.svg`; show the target panel is `Backup`. | Panels and tabs visible. |
| 0:23–0:32 | Switch through **View → Theme…** to **Terminal**. Press **F5**. Hold the copy review long enough to read the literal destination and both source-to-target mappings. | Literal source and destination paths. |
| 0:32–0:43 | Start the copy. Open Operations and hold the completed item results. Return to the panels and show the two files now in `Backup`. | Completed copy and destination files. |
| 0:43–1:15 | Switch to **DOS Commander**. Clear the two marks in `Source`. In `Backup`, create a `Final` folder with **F7**. In `Source`, rename `notes.txt` to `meeting-notes.txt` with **F2**, navigate the target to `Final`, then move that note with **F6**. Hold the move review and finished result. | Reviewed move and organized folder. |
| 1:15–1:29 | Back in `Source`, send `draft.tmp` to Trash with **F8**; show the outcome, then **Undo**. End on the restored file and two-panel workspace. | Restored file in the panels. |

The cut may omit routine navigation but must retain the copy and move reviews and their destinations. If the VM has no working Recycle Bin for this fixture, move the Trash/Undo scene to a volume that does; do not substitute permanent deletion.

## Video 2 — A larger project

**Target:** 5–6 minutes. **Platforms:** Windows VM, Ubuntu VM, macOS. **Themes:** the other five desktop themes, each during an actual task. This is a sequence of related demo jobs, not a claim that one directory is being passed between the three machines. The captions identify platform transitions. The 2026 edit is 5:09; its exact cuts are in [`video2.json`](edit/video2.json).

| Time | Platform and theme | Picture and action | Visible result |
| --- | --- | --- | --- |
| 0:00–0:30 | Windows · **Cyberpunk** | Arrange four panels. Keep `Packages`, `Extracted`, `Notes`, and the installed FileCat folder visible; open a second tab in at least two panels, switch between those tabs, and return to the four-panel overview. Hold long enough to see the panel boundaries and tab rows. | Four panels and tabs. |
| 0:30–0:44 | Windows · **Cyberpunk** | Select the FileCat program binary in its installed folder. Open **Info** from the viewer or Inspect command. Show recognizable PE structure, sections, and signature-presence wording without presenting it as a trust verdict. Return to the panels. | PE information and signature presence. |
| 0:44–1:50 | Windows · **Steampunk**, then **Cyberpunk** | Put `video2/windows/Packages` opposite `Extracted`, keeping the other panels and their tabs visible when possible. Enter `release-kit.zip`, then its `release-kit` folder, and open `README.md` with **F3**. Return to `Packages` and extract the archive to `Extracted` with **Unpack**. Show the review and the extracted tree. | Archive contents, review, extracted tree. |
| 1:50–3:27 | Ubuntu · **Classic**, then **High Contrast** | Put the saved **FileCat demo server** SFTP location opposite `video2/ubuntu/Incoming`. Connect, browse `Release`, mark `build-notes.md` and the `assets` folder, and copy both to `Incoming`. Hold the destination review and completed Operations result. Then switch the theme and navigate to `Disk-usage`. | Real SFTP copy and completed Operations. |
| 3:27–3:58 | Ubuntu · **High Contrast** | Open **Disk usage** on `video2/ubuntu/Disk-usage`. Let the scan finish; show the relative sizes of `media`, `exports`, and `notes`. Show treemap, sunburst, and table views. | Treemap, sunburst, and table. |
| 3:58–4:18 | macOS desktop · **Psychedelic** | Put `video2/macos/Project` on the left and `Backup` on the right. **Compare directories** with subfolders. Open **Synchronize…** and choose **Update: copy new and newer items**, left to right. Hold the source, target, the new `assets` folder in the included steps, and the completed result. | Reviewed Update and completed job. |
| 4:18–4:38 | macOS desktop · **Psychedelic** | Compare those local folders again. Show `retired-draft.txt` as the sole target-only difference. | One target-only draft. |
| 4:38–5:09 | macOS terminal · **filecat-tui** | Compare the same folders again in a separate TUI take. Switch the reviewed synchronization from Update to Mirror. Hold the explicit Trash warning and checked removal of `retired-draft.txt`, confirm it, then show the completed Operations result. | Mirror review and completed operation. |

The Mac `Project` and `Backup` folders must be ordinary **local** folders. Synchronization into a server or archive is not offered. The shared fixture files are identical: Update adds the new `assets` folder, and Mirror later removes the target-only draft. Run Update first, then compare again before Mirror; the second review should make that removal easy to understand. The 2026 desktop Mirror attempt skipped the removal with a Trash-binding warning, while `filecat-tui` completed the reviewed Mirror. The published edit labels the terminal switch and uses only the successful terminal Mirror take. For a future remake, use the desktop Mirror scene only after its result actually completes; keep the removal warning visible.

The Windows archive fixture is a valid ZIP generated from fictional content. The inspector should read an actual FileCat executable from the build being recorded; do not put a made-up binary in the fixture. The disk usage files contain synthetic bytes and are deliberately uneven in size.

## Video 3 — filecat-tui on a Mac

**Target:** 2–3 minutes. **Platform:** a macOS terminal window with truecolor support, running the release's `filecat-tui` as a regular user on local APFS. **Starting panels:** `video3/macos/Projects` and `video3/macos/Backup`. Use a window about 120 columns × 32 rows, with a large, legible monospaced font. Start with the terminal's default ANSI palette briefly, then use **Actions (C) → Theme…** to visit **all eight named TUI themes**. Each named theme stays on screen for a real operation. The order below is editorial; preserve the eight names if the picker order changes.

| Time | Theme | Terminal action and screen to hold |
| --- | --- | --- |
| 0:00–0:12 | ANSI opening | Launch with `--left`, `--right`, and a fresh private `--data` folder. Establish the two panels and F-key bar. |
| 0:12–0:24 | **Classic** | Open `Reference` in a second tab of the source panel, switch to it, and return to the `Projects` tab. Focus `brief.md` and mark it. Show the target `Backup` panel beside it. |
| 0:24–0:37 | **Classic Dark** | Use the name filter or type-ahead jump to reach `report.csv`; mark it as a second item. Clear the filter before copying. |
| 0:37–0:46 | **High Contrast** | Focus `brief.md` again and open it with **F3**. Search or move a page in the text viewer, then return to the panels. |
| 0:46–1:01 | **Cyberpunk** | Press **F5** on the two marks. Hold the complete copy review with the source-to-target paths; start the job. |
| 1:01–1:13 | **Psychedelic** | Open **Operations (F12)** and hold the item results. Return to the panels. |
| 1:13–1:41 | **Steampunk** | Press **U** to clear the copy marks in both panels. Create `Sorted` in `Backup` with **F7**, navigate the target panel into it, and move `report.csv` from `Projects` with **F6**. Hold the destination review and result. In `Projects`, rename `notes.txt` to `session-notes.txt` with **F2** and show that reviewed result. |
| 1:41–1:53 | **DOS Commander** | Enter `reference.zip`, then its `reference` folder, and view `README.md` with **F3**. Return to the archive list. Show that the archive is navigated within the panel. |
| 1:53–2:16 | **Terminal** | Return to `Projects`. Move `scratch.tmp` to Trash with **F8**, hold the review, then use **Ctrl+Z** to review and perform Undo. Use **Ctrl+O** to open the shell in that folder, run `pwd`, then return to filecat-tui. End on both panels with the copied and organized files visible. |

Theme changes may be cut between shots after the first picker interaction. Show each theme's actual palette and a complete action. The video need not demonstrate every TUI feature; the marked copy, review, Operations, viewer, archive, and shell handoff carry the typical keyboard-driven workflow. If F keys are intercepted by macOS or the terminal, configure the terminal to pass them through before recording; use the TUI's **Key capture** action to verify them during rehearsal. On macOS, an explicit `--data` directory must exist beforehand, be owned by the recording account, and have mode `0700`.

## Editing and publication handoff

- The untouched source clips live in [`captures/`](captures/). The edit decision lists are [`video1.json`](edit/video1.json), [`video2.json`](edit/video2.json), and [`video3.json`](edit/video3.json). Run `python eng/video/render_video.py docs/video/edit/videoN.json --ffmpeg <ffmpeg>` from the repository root to regenerate its 1080p master, 720p web MP4, poster and WebVTT captions. The renderer holds sparse screen-recording frames to the exact edit duration and rejects a mismatched export. It requires FFmpeg with FFprobe and Pillow.
- The README links to each poster, MP4, captions, scene guide and this script. The website builder copies the three MP4s, posters and captions to `/videos/`; the homepage embeds Videos 1 and 2, and `/filecat-tui/` embeds Video 3. Each video also has a dedicated watch page with a visible scene guide, canonical URL, poster preview, and matching `VideoObject` metadata. The watch pages appear in the sitemap. The videos use native controls, no autoplay, a responsive 16:9 box and a local caption track. Preserve the still poster and direct links for people who do not play video.
- For a remake, regenerate fixtures in new empty roots, record only the app windows, update the source paths and in/out points in the JSON edit lists, rerender, run `python eng/website/test_build_site.py`, build the site, and check its actual output. The capture helpers in [`eng/video/`](../../eng/video/) are starting points; update window IDs, display rectangles, theme-picker indices and binary paths to match the new guest layout.

## First capture record — 2026-12-13

| Field | Recorded value |
| --- | --- |
| Repository commit | `ae261a64f` (the fixture and video tooling changes are in the working tree for this capture) |
| Windows QA | `FileCat-FQ-W11`, Windows NT `10.0.26300.0`; FileCat `1.1.1+f2076f49bcb3f7a97980c4c36356cef7cabd0e81`; installed executable SHA-256 `5d8025a278a90dbbf3e540533703b2fa6298c038a0d6d44b032f756ad7e3e3e2`; fixture root `C:\Users\fcqa\FileCat-video\take-02`; manifest SHA-256 `a26951bd3ea106a704d695b25abad5c4b6bba3a6eb834a8f66282b1e328dbe09`. Guest capture was 1600 × 900 at 30 fps, scaled to 1920 × 1080. |
| Ubuntu QA | Ubuntu `24.04.5 LTS`; FileCat `1.1.0` executable SHA-256 `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`; fixture root `/home/benny/FileCat-video/take-01`; manifest SHA-256 `c5be4286c86f21c534998485cec6a12a7f6400e3b14ecf751d18ddeba8c0e7ab`. Xwayland main and Disk usage windows were captured separately at 30 fps. |
| Fictional SFTP | Ubuntu guest-local OpenSSH, `filecatdemo@files.filecat.test` mapped to `127.0.0.1`; ED25519 host-key fingerprint `SHA256:UeJys5LrKbfIVTAoZVRIjZh344WfGGWfFF5gTwC05oE`; disposable key, no credential in the video. Provisioning script: [`provision_ubuntu_sftp.sh`](../../eng/video/provision_ubuntu_sftp.sh). |
| Mac QA | macOS `27.2.1`, Terminal `2.15`; FileCat desktop `1.1.0` executable SHA-256 `a861ccc7a89e23fabb7a919bdd13eb7e87cf867e0df6cc68041aba62b5c69943`; `filecat-tui` `1.1.0` SHA-256 `833b7cc6c352f7786d1cb5b253a29dbe883ab5b589242c442ee9562d358e0339`; fixture root `/Users/benny/FileCat-video/take-03`; manifest SHA-256 `c5be4286c86f21c534998485cec6a12a7f6400e3b14ecf751d18ddeba8c0e7ab`. The screen was 2560 × 1600 Retina; desktop windows were captured by window ID, and the dedicated 860 × 497-point Terminal window by a fixed app-only rectangle. Mac source MOVs are variable-frame-rate. |
| Actual edits | Video 1: 1:29, 7 shots, Windows two-panel file work. Video 2: 5:09, 16 shots, Windows/Ubuntu/Mac advanced work. Video 3: 2:16, 9 shots, Mac terminal workflow and eight named TUI themes. Each edit has an untouched source clip set, JSON edit list, 1920 × 1080 H.264 master, 1280 × 720 H.264 web MP4, JPG poster and VTT captions. All frames come from live captures; there are no title cards. |
| Sound | The remote QA captures had no usable natural audio track. The three published MP4s are silent; no synthetic click track was added. For a future take with sound, capture real keyboard, mouse or UI audio at the same time as the picture. |
| Verified deviation | The Mac desktop Update completed and copied `assets/diagram.svg`. A later desktop Mirror review showed the one target-only draft but the job **skipped** its removal: FileCat reported `Not moved to Trash: this file system cannot bind the Trash operation to the exact compared object.` That failed run is excluded from the edit. The same local folders were compared and mirrored in `filecat-tui`; Operations showed 1 done, 0 skipped, 0 failed, and the target-only draft was absent. Video 2 labels the switch to Mac terminal. |
| Checks | `ffprobe` confirmed all six MP4s have 30 fps H.264 video, the expected 89/309/136-second lengths, and the 1080p/720p sizes. Source and final contact sheets were inspected; the website's 49 unit tests passed. |

## Capture record template for every remake

| Field | Value |
| --- | --- |
| Video and take | |
| Recording date and FileCat version | |
| Git commit / package hash | |
| OS and build | |
| Terminal app and version (Video 3) | |
| Display size, scale, frame rate | |
| Fixture root and `fixture-manifest.json` hash | |
| SFTP server image and host-key fingerprint (Video 2) | |
| Command names or paths changed since this script | |
| Source captures, edit project, master, web encode, poster, captions | |
| Reviewer and playback check | |
