# L-B5: stored text

2026-12-23. What FileCat writes into files that it reads again keeps English for older versions and gets the message beside it, so that a
later window shows the record in its own language. The package has no part in `parts.json`; its rows are those of plan §4.12.3.

## The records

| Record | English, as before | New | Shown |
|---|---|---|---|
| Journal of an operation, first line | `title`, `transferIntentProblem` | `titleText`, `transferIntentProblemText` (only when there is a problem) | the message in the window's language, else the English |
| Its last line | `state`, `summary` | `summaryText`; `summaryState`, when the summary is the name of a state | the same |
| Journal of a permission change | `title` | nothing: its reader words the title itself | in the window's language |
| Report of the administrator helper | the refusal, the message of each step | `Kind` (None, Declined, Refused), `RefusedText`, `MessageText`, each with the helper's own rendering | the message, else the helper's rendering, else the English |
| Reviewed recovery (`reviewed/review-….json`) | `Title`, `Action`, `Report` | `TitleText`, `ActionKind` | title and action in the window's language; the report as recorded, in English, under one line |
| Retained review of a storage change | the whole document | nothing | in English under one line |
| Cache of checksum results | nothing (rule R4) | key version 7 since L-B2 | in the window's language |
| Record of an edit session | the file as before without its three display members (since L-B3) | nothing | in the window's language |
| Saved comparison of two scans | the label "Previous observations" or "captured inventory" | nothing: the label is a token now (`AnalysisPreviousLabel`) | in the window's language; a label that a person gave stays |
| Column profiles in the settings and the workspace | "Details", "Brief", "Full", "Media", "Links" | nothing: tokens now (`ColumnProfile.BuiltInNames`) | in the window's language while the profile has its own columns |

The line above a recorded document reads "Recorded in English on {date}." An English window does not show it. Its message
`App.Reports.RecordedInEnglish` is the first of FileCat.App.

An older FileCat reads every new record: it finds the fields it knows, in English. A newer one reads every old record.

## Typed replacements

| Row | Before | Now |
|---|---|---|
| T-39 | The terminal compared a journal's `summary` with "Stopping" | `JournalEnd.SummaryState`, from `summaryState`; an old journal is recognized by its English summary |
| T-48 | The token "declined" stood in the field that otherwise holds a refusal's sentence | `RefusalKind` (None, Declined, Refused) |
| T-58 | The action of a reviewed recovery was stored as an English phrase only | `RecoveryReviewAction` with nine members; the phrase stays beside it for older versions |

The three comparisons of T-45 (claim, continuation, copy scope) compare the stored English title, which does not change with the language.

## Captured documents (rules R2 and R2a)

- `RecoveryReviewRecord.Capture` is the only place that renders a document for a record; it does so inside `Loc.EnglishScope()` and is in
  `englishScopeSites`.
- `englishDocuments` names the builders: the reviews of four archive cleanups, `InterruptedRecoveryReport`, `StorageHistoryReport`,
  `StorageCallEvidenceText.EfsConsent` and `InterruptedJobText.TransferReview`. Rule A-16 finds nothing in them: they take texts and values, no
  string that was rendered before.
- The review of a transfer was made once for the window and copied into the saved report. It is made again for the report now.

## Early renderings that were corrected

L-B2 and L-B3 had left places where a title or a reason was rendered before it reached a journal, which would then have held the
window's language: the titles of the four "Synchronize: …" copies, of a checksum run, of a comparison beside a target, of a bulk rename and
of link creation; the refusals of a tool's command line; two reasons about Unix modes; two texts of file details; one of an edit on a
server. They reach `main` together with those packages, so no version ever wrote such a journal.

## Decided

- The message of a step that succeeded has no second text: nothing shows it. When a helper's report would grow over its limit of 32 MiB,
  the second texts of all steps are left out and the English stays.
- The kind of a reviewed action that this version does not know reads as none, and the stored phrase is shown. A record of a later FileCat
  stays in the list.
- filecat-tui shows none of the documents of rule R2 (checked in the code: it opens no reviewed record and no retained review). So there is
  no message `Terminal.Recovery.RecordedInEnglish` and no test of it; the plan's rows are corrected.
- The passing phrase "Archive cleanup completed; closing tracking" is gone; the record gets the final phrase at once.
- Rows for storage changes among the reviewed recoveries are made from the retained review and saved nowhere.
- A built-in column profile keeps its shown name while it has its columns in their order; another width does not count.
- The fixtures of the old formats were written by a small program that links the program before localization (`52f172d05`), not by a test
  with `FILECAT_WRITE_BASELINE=1`: the records come from the old classes themselves.

## The other files of INVENTORY.md §7.4

The text-flow report over the files that declare, write and read them has 40 rows; none stores, compares or cuts a sentence.

| File or record | Result |
|---|---|
| `.fcdsa`, `.fcdsc`, `AnalysisCapturedComparisonReport` | codes, tokens, identities, names that people give, and the one label above |
| `WindowsPermissionJournalRecovery` | words only what it shows; converted with L-B7 |
| `terminal-bookmarks.json`, `terminal-history.json`, `terminal-commands.json` | folders, prompts and programs of the person |
| `SearchCriteria`, `Associations` | tokens (L-B2) |
| `SpokenReport` | values for the screen reader; nothing is stored |
| `StorageCallEvidenceText`, `PermissionOperationReport` | reports on the screen (rule R5, L-B9a); the consent about EFS is a part of the retained review and in `englishDocuments` |
| `VerificationReport` | converted with L-B2 |
| Standard error of the Windows context-menu host | goes into the log only; L-B9a lets the host write English |
| Standard error of the macOS archive worker | for the tests of the archive work only, never shown |

## Exemptions of the ratchet

- FileCat.App, 0 → 8 (its first): `[Technical]` on the stored members and parameters of a reviewed recovery and of the retained review, on the
  recorded document and its shown form, and `[return: Technical]` on the English phrase of an action.
- FileCat.Core, 661 → 668: `[Technical]` on the stored English members of the journals and of the helper's report, `[Tokens]` on the names of
  the built-in column profiles and on the two labels of a saved comparison. Three markers `stored-form` went away with them.

## Tests

- New: `JournalTitleTextTests`, `VerificationCacheVersionTests` (Core), `JournalSummaryStateTests` (Core and Terminal),
  `StoredRecordCompatibilityTests` (Core and App), `RecoveryReviewRecordTextTests`, `CapturedDocumentTests`, `ColumnProfileNameTests` (App),
  `ElevationResultKindTests` (Platform.Windows).
- The frozen copies under `Baseline/` are of `52f172d05`. Old code reads what the new code writes in "qps-ploc" and finds English in every field;
  new code reads what the old code wrote.
- The whole solution on Windows with ordinary rights: 30,230 tests, 26,085 passed, 4,140 skipped, 5 failed. The five:
  - `BrokerRequesterLifetimeTests`, two cases: they looked for the word "declined" in the refusal; they check the kind now.
  - `ElevationResultKindTests`, one case: the class did not make the catalog known; it does now.
  - `RecoveryReviewStoreTests.Durable_records_are_atomic_…`: a loaded record held the time of its file and no longer equalled the saved one.
    Corrected in the program: only a record without a time of its own takes that of the file.
  - `WindowsFileSecurityPipeTests.A_request_with_a_different_nonce_…`: a time-out after 7.6 s beside two other builds; it passed alone.

  Their classes ran again with their neighbours: 173 tests, no failure.
- The whole solution on Ubuntu 24.04 in WSL and on macOS 26 (`e6d2d955e` without the corrections below), the first whole runs there since
  Stage A, so they hold L-B1 to L-B8 too:

| Tests | Linux passed | skipped | failed | macOS passed | skipped | failed |
|---|---:|---:|---:|---:|---:|---:|
| FileCat.App.Tests | 4,375 | 501 | 0 | 4,347 | 529 | 0 |
| FileCat.Application.Tests | 48 | 2 | 0 | 28 | 22 | 0 |
| FileCat.Core.Tests | 13,933 | 669 | 2 | 13,832 | 771 | 1 |
| FileCat.Localization.Tests | 2,339 | 6 | 1 | 2,339 | 6 | 1 |
| FileCat.Remote.Tests | 2,576 | 344 | 0 | 2,838 | 82 | 0 |
| FileCat.Rendering.Tests | 1,163 | 12 | 0 | 1,160 | 15 | 0 |
| FileCat.Terminal.Tests | 1,230 | 41 | 3 | 572 | 702 | 0 |

- The failures and what was done:
  - `LocStartTests.First_texts_of_a_process_keep_the_last_system_error`, both systems: the first number of a process makes .NET read its culture
    settings there, which replaces the last system error. A fault of the program, corrected (`KeptSystemError`, rule C-10 item 10).
  - `DesktopPortalTests`, two cases, and `MetadataTests.Unix_origin_column_…`: expected texts that a rule of §6 had changed.
  - `TerminalChecksumTests` and `TerminalReplaceTests`, one case each: the same (E-06, E-04).
  - `JournalSummaryStateTests` of filecat-tui: the new test used a folder before the fixture had made it. On Windows it is skipped.
  - All corrected tests passed in the next whole runs on Linux and macOS (see [L-B7](L-B7.md)); the one of `TerminalReplaceTests` needed a second correction (`00e0730dc`).
