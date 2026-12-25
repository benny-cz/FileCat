# L-C6: fonts

2026-12-24. Commit `8b138f26d`, made on `9f17cc125` (L-C2, with L-B9, L-B12 and `main`), and the correction `420bd1372`.

## Result

- **A font for Simplified Chinese is named** when the windows, or an offer in them, are in Chinese (`FontFallbackPlan`). Left to the system, Windows mixes a Japanese font with a Traditional Chinese one inside one word, and Fedora takes the
  Korean variant. On Linux a font for Hebrew is named in every language. In any other language nothing is registered, so a Chinese file name in an English FileCat looks as it did.
- **A language that no installed font can show** (`FontCoverage`) stands in the Language list under its English name and is not offered. When it is chosen, or FileCat runs in it, FileCat says once per language at the start what to install:
  the package on Debian, Ubuntu, Fedora and Arch Linux and what is made from them, otherwise the name of the font.
- **The packages suggest fonts** (Debian and Ubuntu `Suggests`, Fedora `Suggests`, Arch Linux `optdepends`). None is installed without being asked for. The recipes changed in this repository only; no package channel was touched.
- **The picture tool reports fonts** (`FileCat.Screenshots <folder> fonts`): for every list of fonts and every size, which font draws a text in each script, how many glyphs are missing, one picture per list.

## Which font draws what

Measured with that report. "Chinese" stands for the wide test language, which has the script of Simplified Chinese; Simplified Chinese itself is registered with L-D1.

| System | Hebrew | Chinese characters in an English FileCat | Chinese characters in a Chinese FileCat | Missing |
|---|---|---|---|---|
| Windows 11 | Segoe UI; in a list with fixed widths Cascadia Mono | Yu Gothic UI and Microsoft JhengHei UI, as before | **Microsoft YaHei UI** in all four lists | none |
| Ubuntu 24.04 in WSL, no Noto CJK | DejaVu Sans | Droid Sans Fallback | Droid Sans Fallback | none |
| Fedora 45, no fonts beyond the image's | none | none | none | the notice names `google-noto-sans-hebrew-vf-fonts` and `google-noto-sans-cjk-vf-fonts` |
| Fedora 45 with those two packages | Noto Sans Hebrew | Noto Sans CJK KR, as before | **Noto Sans CJK SC** | none; the notice is gone |
| macOS 27.2.1 | Lucida Grande | PingFang SC | PingFang SC | none |

The two Fedora rows come from a throwaway container on this computer. On Windows and macOS the report ran with the fonts of the machine.

## Where the plan's text did not hold

1. **macOS never says that no font has a character.** It names its font of last resort, whose glyphs are boxes, so a missing font would not have been noticed there. `FontCoverage` does not count that font. `FontCoverageRenderingTests`
   found it on the Mac.
2. **Hebrew was not thinner on Fedora.** The document says that Fedora draws Hebrew with the Light weight. The font only calls itself "Noto Sans Hebrew Light": the pictures with and without FileCat's list are the same in every Hebrew
   line, and have the normal weight. `UI_AND_PLATFORMS.md` §2.6 says so now. The list for Hebrew stays: it decides which of several installed fonts is used.
3. **The notice is one sentence with two placeholders** ("{language} ({englishName})") instead of one with a composed name: a translator can place both.
4. **The English name stands wherever a language's own name would be boxes**, not only in the list: also in "System default (…)", in the note below it, in the restart question and in the message under an override.

## Start-up

Measured together with L-B9, L-C1, L-C2, L-C7 and L-C10, because each alone is smaller than what the measurement can tell apart: `681c5fddc` (`main` after the merge of !15) against `5fc377444`, both published for Windows, 240 pairs in
turns, the first frame on a separate desktop. The median of the differences is **+6.9 ms** (95 % interval −3.2 to +15.8 ms), private bytes +342,016 (`artifacts/l10n/startup/run10.json`, not in git). The limit for one merge request is 10 ms.

Chinese against English (row Q-L-C6-1) is measured when L-D1 has registered Simplified Chinese.

## Tests

| Where | Result |
|---|---|
| Linux (Ubuntu 24.04 in WSL), tree of `8b138f26d` | `FileCat.App.Tests` 5,038 (4,537 passed, 0 failed, 501 skipped), `FileCat.Rendering.Tests` 1,176 (1,164/0/12) |
| Windows, ordinary rights, tree of `8d1c2a19c` | `FileCat.App.Tests` 5,057 (4,697 passed, 0 failed, 360 skipped), `FileCat.Rendering.Tests` 1,176 (1,165/0/11), `FileCat.Terminal.Tests` 1,429 (733/0/696), `FileCat.Localization.Tests` 2,402 (2,401/0/1), `FileCat.Application.Tests` 50 (24/0/26) | After the correction `FontCoverageTests` and `FontFallbackPlanTests` 37 of 37
| macOS 27.2.1 on ARM64, tree of `8d1c2a19c` | `FileCat.Localization.Tests` 2,402 (2,396/0/6), `FileCat.Terminal.Tests` 1,429 (712/0/717), the changed classes of `FileCat.App.Tests` 185 (177/0/8) | `FontCoverageRenderingTests` failed there and led to the correction; with it, on the tree of `420bd1372`, the `FontCoverage` classes 19 of 19 and 1 of 1
| Linux (Ubuntu 24.04 in WSL), tree of `420bd1372` | `FileCat.Localization.Tests` 2,402 (2,396/0/6), `FileCat.Terminal.Tests` 1,429 (1,388/0/41), the changed classes of `FileCat.App.Tests` 192 (189/0/3), `FontCoverageRenderingTests` 1 of 1 |
| `generate --check`, `sync --check`, `validate`, `docs --check`, `check --all`, `ratchet` | 0 errors each |

Skipped tests need another system, a separate desktop or a release gate; the reconciliation is the one of the merge request's whole run.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), numbers 72 to 75.

## Open

- Gate G-EX4-FONTS keeps what needs eyes: Chinese and Hebrew at FileCat's small sizes on real screens, judged by people who read them; Ubuntu with Noto CJK; a KDE session.
