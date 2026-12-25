# G-EX10-STRERROR: the system's error texts on a machine with message catalogs

2026-12-23. The gate of package L-B1 ([`TESTS.md`](../../design/localization/TESTS.md) §12): is `strerror` text localized inside
FileCat on a system that has message catalogs?

**Answer: sometimes.** The .NET runtime alone gives English. As soon as a native library in the process sets the locale, the
system's texts come in the language of the environment. GTK does so when it starts, and FileCat's desktop app loads GTK for page
views on Linux. The design keeps its default: foreign text may be in any language, and it is always a quoted detail. Nothing
changes.

## The machine

A Hyper-V machine made for this work from the official image `ubuntu-24.04-server-cloudimg-amd64.img` (signature and SHA-256
checked), kernel 6.8.0-155, .NET runtime 10.0.16 and GTK 3 from Ubuntu's archive, with `language-pack-de` and `language-pack-cs`. The
catalogs work there: Python gives "Keine Berechtigung" for error 13.

## The run

A small console program asked .NET for the same errors before and after the locale was set, once by `setlocale(LC_ALL, "")` and once by
`gtk_init_check`.

| Asked for | `LANG=de_DE.UTF-8`, runtime alone | After `setlocale` or GTK | After `setlocale`, `LANGUAGE=cs:de` |
|---|---|---|---|
| Error 13, `Marshal.GetPInvokeErrorMessage` | Permission denied | Keine Berechtigung | Operace zamítnuta |
| Error 28 | No space left on device | Auf dem Gerät ist kein Speicherplatz mehr verfügbar | Na zařízení není volné místo |
| Error 2, `Win32Exception` | No such file or directory | Datei oder Verzeichnis nicht gefunden | Adresář nebo soubor neexistuje |
| Starting a program that does not exist | English, ends with "No such file or directory" | English, ends with the German text | English, ends with the Czech text |
| Deleting `/proc`, writing `/proc/version` | .NET's own English sentence | The same English sentence | The same English sentence |

`LC_ALL=de_DE.UTF-8` over `LANG=C.UTF-8` gives the second column as well.

## What follows

- FileCat's language and the system's can differ on one screen: a FileCat in French on a German system quotes German details after the
  first page view, and English ones before it. The frame around the detail is FileCat's own message (`Core.Errors.Foreign`, from L-B16 on).
- Code must never recognize such a text by its words. After L-B1 none does.
- macOS was seen in the experiment ([EX10]): English under every setting.

[EX10]: ../../design/localization/EXPERIMENTS.md
