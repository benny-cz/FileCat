# Independent review of the FileCat localization plan

## Evidence and limits

I reviewed `main` at `2ba513f3a9a69a9e2e2d46c9a433c622a6394031`, the revision on which the plan was written.
At entry there was no tracked diff. The main plan, planning prompt, review prompt, localization appendix folder
and an empty `dotnet` file were untracked. I stayed on the branch and did not stage or commit anything.

The review covered the main plan, the eleven normative appendices, the EX14 method and results, and the sample
where an issue depended on it. It included the package and cross-package rows of §9.2.2. I checked the planning
requirements, architecture plan §18.3, D-25 and A-04, `docs/CAPABILITIES.md`, `docs/IMPLEMENTATION_STATUS.md`,
`docs/design/cab/UI_TEXT.md`, the build instructions, `LICENSE`, the GitHub workflow, GitLab generation, test
partitions and the relevant publish, packaging and signing paths under `eng/`. Two reviewers independently
traced runtime and conversion, and language and platform behavior. I formed the package and product findings
before consulting §9.6 and the prior dispositions in the planning scratch area.

We used Git, ripgrep, PowerShell 7, Python and the installed .NET SDK 10.0.101 on unelevated Windows. One small
MSBuild fixture used exported baseline build inputs. It reproduced stale resources after input deletion and
a failed compile after output deletion, qualified ten synthetic RID/publish combinations with a portable tool,
and loaded Roslyn via both supported invocation forms. A separate scratch probe used Windows ICU to check
mixed Hebrew paths and .NET to inspect regional output. These were fixture results. The owner’s workstation
settings, external runners and distribution channels were untouched.

One initial probe failed to enter its scratch directory and briefly wrote in the checkout. The reviewer
removed its eight new scratch files and restored `Directory.Build.targets`, `FileCat.slnx` and `NuGet.Config`
byte-for-byte. The tracked diff against HEAD is empty. The sandbox status command still flags the latter
two paths even though their bytes match HEAD. The retry checked its absolute scratch directory before writing.

The review did not publish or test the actual localized product, use elevation, run Linux or macOS hardware
or Nix builds, run the installers, sign packages, open native graphical or assistive technology sessions,
or commission new translations. The planning results in EX1–EX16 remain the planner's evidence. No native
reviewer certified the draft wording. The Chinese installer language file was not independently obtained and
compiled in this review. A failed fetch was treated as missing verification.

## Verdict and package readiness

The original plan was **not implementation-ready**. Binding answers contradicted package instructions in ways
that affected clean builds, persistence, launch admission, UI direction and release evidence.
The corrected plan is **ready to implement in Stage A–D dependency order**. The L-C4 documentation follow-up
supplied the dialog fixture design and closed the remaining design blocker. Stage W retains its original
prerequisites. The review found **8 blockers, 9 major findings and 1 minor finding**. The eight blockers
now have document corrections.

| Stage | Before review | After corrections |
|---|---|---|
| A | Build-host, output invalidation and language admission contracts could fail on normal entry paths. Package wiring had forward uses. | L-A6 can start. L-A1 through L-A9 have an implementation path under §7.2. L-A2 needs real product build and publish evidence, L-A8 needs both offline Nix derivations, and L-A4 opens the elevation and GUI gates. Q5 remains the decision on L-A5's documented capability removal. |
| B | Stored text could be reinterpreted, a conversion could replay at the wrong site, and terminal confirmation and evidence paths would lose existing behavior. | L-B1 through L-B16 can proceed after Stage A and the 1.2.0 fix-branch condition. L-B16 needs actual three-system solution totals. G-EX10-STRERROR is open. |
| C | A title-based sweep could conceal an untested branch, path order could change, and the Welsh and platform checks had incomplete inputs. | L-C1 through L-C12 have a path in dependency order. L-C4 is ready after L-C3 with the branch fixtures and acceptance criteria in DIALOG_COVERAGE.md. The platform gates retain their defaults. |
| D | Draft and second-pass evidence did not bind reliably to the version reviewed. Sampled review could accept incomplete evidence. | L-D1 through L-D6 have a path as their prerequisites land. Reviewers and the Chinese and Hebrew promotion checks are additional inputs for L-D4. |
| W | L-W1 through L-W4 were blocked. | They still require a Reviewed language, owner scheduling and their own planning step. G-STORE is open. |

These are design and sequencing judgments. §9.5 and `TESTS.md` §12 keep the remaining acceptance checks
open. In particular there is no evidence from this review to admit an installer or polkit language, add a
terminal to the Hebrew allow-list, mark Hebrew Reviewed, or claim a release payload or startup budget passed.

## Blockers

**L10N-R01 — Host build and incremental resource membership.** Main plan §4.14 gave the tool a target-RID
build path and used a stamp with input globs. `Directory.Build.props` supplies five RIDs, and some producers
pass runtime properties globally. The review fixture retained a deleted PO's catalog and reported CS2001
when the index disappeared while the stamp survived. L-A1, L-A2 and L-A8 now specify the portable DLL,
restore property handling, common effective source directory, input manifest and successful output list.
The acceptance packet covers unchanged, removed and missing files, flavor switches, a real embedded
accessor and the actual producer builds. EX3b retains its measured result with the review erratum.
**Disposition — corrected.** [Microsoft MSBuild incremental build semantics](https://learn.microsoft.com/en-us/visualstudio/msbuild/incremental-builds).

**L10N-R02 — Language selection at entry points.** §§4.7.1, 4.9–4.10 and Q-L-A4-2/11 disagreed on whether
the first or last language argument wins. The native bootstrap and apphosts also use actual decoded argument
vectors, so a separate raw command-line scanner creates a second interpretation of quoted arguments. L-A4 and
L-B16 now use the same explicit slot and consume it once per launch role. The bootstrap uses its existing
`CommandLineToArgvW` vector, and the two forwarding Windows launchers use CRT arguments for inspection.
The final MUI decision distinguishes an explicit English preference from fallback and preserves the worker
protocols. Tests check ordinary quoted values, invalid options and untouched downstream arguments.
**Disposition — corrected, native launch gate open.** [Win32 argument API](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-commandlinetoargvw), [MSVC argument grammar](https://learn.microsoft.com/en-us/cpp/c-language/parsing-c-command-line-arguments?view=msvc-170), [Windows process UI languages](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-setprocesspreferreduilanguages).

**L10N-R03 — Durable argument interpretation.** §4.12.1 checked the JSON kind of each argument. Reordering
two strings or changing the meaning of a numeric argument would silently reinterpret an existing journal or
helper record. The previous depth fallback also wrote a fifth level that the reader rejected. L-A3, L-B5 and
L-B7 now bind the reference to a versioned descriptor fingerprint, define compatible encodings and stay
within the size and depth limits including the encoded JSON envelope. The old English fields and existing
byte-bound records are preserved. Tests use an old/new reader pair and deliberately incompatible descriptors.
**Disposition — corrected.**

**L10N-R04 — Mixed-direction paths and terminal evidence.** The whole-path isolate in D-L42 and
`FORMATTING.md` §9 could swap adjacent Hebrew components. The scratch ICU test reproduced that swap for
`C:\אב\גד.txt`. Separately, using generic escaping at terminal sentence sites would lose the handling of
trailing whitespace, delimiters and normalization twins in `TerminalText` and its callers. L-A3, L-B12–L-B14,
L-C5, L-C7 and L-C8 now specify path syntax before escaping, independent component direction, atomic terminal
evidence, clipping outside the segment and explicit base-level rules. Native control and terminal rendering
still need qualification. **Disposition — corrected.** [Unicode UAX #9, path boundary example](https://www.unicode.org/reports/tr9/tr9-52.html#HL4_Example_3).

**L10N-R05 — Typed confirmation coverage.** `UI_AND_PLATFORMS.md` §5.6 specified seven inputs.
`LocalTerminalSession.ArchiveAdd.ArchiveAddWord`, the remote edit commit path and the remote trust prompts
use six more. A same-spelling translation could also satisfy the wrong outcome in `TypedHexOutcome` or the
sequential Sync checks. L-B12–L-B14, L-D2 and V-18 now cover all 13 actions, preserve the exact English
aliases and defining keys, and reject collisions across accepted spellings. Tests drive the actual action paths.
**Disposition — corrected.**

**L10N-R06 — Evidence for the text actually drafted and checked.** `CONVERSION_RULES.md` §8.6 overwrote
the exported prior value in its result file. L-A8 then had no independent prior value for a replay after
merge. In the safety pass, a reused run-local number could acquire a ledger entry for different text.
The guide and tool now pair results with immutable exports, compare source contracts and prior values,
bind safety verdicts to a specific export and exact text, and require a fresh pass after a safety edit.
Complete seeds use the same import rules. Incomplete seed tables only supply context. This changes
L-A8 and L-D2 through L-D4. **Disposition — corrected.**

**L10N-R07 — Reviewed promotion and late edits.** The §8.6 sample acceptance counted the rows present.
A truncated sample could pass, and a late redraft could clear Needs review without counting toward the
tolerance. L-A8, L-D4 and L-D6 now record the population and exact draw, require the selected verdicts and
current approvals, check changed drafts against the frozen population, and use zero pending drift at
promotion. Sample failure has the existing full-review route. The release acceptance tolerance continues to
apply only outside tier A and safety. **Disposition — corrected.**

**L10N-R08 — Dialog coverage lacks a fixture design.** `UI_AND_PLATFORMS.md` §2.3 could treat different
builders with the same title as one covered dialog, ignore parameterized titles and send an arbitrary ten
misses to the native gate. The source has 160 `ShowCustomAsync(` occurrences including declarations and
forwarders. The nested history actions and the one-item/many-item Apply paths exercise distinct views.
**Disposition — corrected in the L-C4 documentation follow-up.**
[DIALOG_COVERAGE.md](localization/DIALOG_COVERAGE.md) maps the 156 application call sites to concrete
fixtures and branch assertions, covers shared renderers and tool windows, and names the exact checks for
system-owned surfaces. L-C4 is ready after L-C3. Its fixture implementation, sweep and native qualification
remain pending.

## Major findings

**L10N-R09 — Package contracts were spread across conflicting layers.** A3 consumed a benchmark registration
in `parts.json` before A7 created it. The L-B4 row also pointed a test helper at a registry file that the
plan never created. L-C2's menu theme use preceded L-C9, and L-C9's width test preceded the cap from L-C3.
An unqualified screenshot command could rebuild the test assembly in release form. The package checklists,
graph, helper paths, build aliases and applicable dry-run rows now assign the first writer and consumer.
Each package has section-level reading in §7.3 and the launcher uses it. Retained dry-run rows are safe to
use as package-specific contracts when read with their cited sections. The review sampled them and corrected
material conflicts found. It does not certify every retained row. **Disposition — corrected.**

**L10N-R10 — Shared choice and restart could lose state.** Atomic replacement alone did not serialize the
read/edit/replace in §4.7.4. One front end could erase the other's Preview answer. The disabled-choice
row also conflicted with keeping the stored language. Q-L-C1-14 would restore the startup workspace instead
of a newer non-primary autosave. L-A4 reuses `WorkspaceAutosaveSlot.WithShortWriterLock` and rereads under
the claim. L-C1 records the disabled notice separately and restarts from the fresh autosave. A failed save
cancels restart. Relevant baseline paths are `SharedStateFile.SaveClaimed`, `MainViewModel.SaveWorkspace`,
`MainViewModel.OpenArgumentsInWorkspaceAsync` and `SingleInstance.TryForward`. **Disposition — corrected.**

**L10N-R11 — Conversion identity and merge replay.** `CONVERSION_RULES.md` §§2.2 and 8.6 could merge equal
English with incompatible options or safety metadata, and replay an accepted replacement at the wrong
occurrence after an identical statement was inserted. L-A7 and Stage B now compare the full source entry
and replay only at a unique unchanged declaration and binding context. Ambiguity produces a proposal for
review. **Disposition — corrected.**

**L10N-R12 — Platform generators and consent evidence.** Q-L-C11-3 and §9.1 selected different macOS
language sets. The installer plan asked for custom forms absent from the source and could leave a stale
administrator shortcut after retiring a language. `consent.c` checks the combined detail payload with
`strlen`, so a gate requiring every detail at capacity was impossible. L-B16 and L-C11 now specify one
bundle iterator, the real Inno uninstall surfaces, exact historical shortcut names, and a bounded
1,024-byte presentation fixture for both polkit questions. The existing per-kind admission default remains.
**Disposition — corrected, native gates open.** [Apple code signing technical note](https://developer.apple.com/library/archive/technotes/tn2206/_index.html).

**L10N-R13 — Source packaging, notices and size coverage.** The Nix desktop restore list lacked the
`Wcwidth` version the L-A8 tool would require. The terminal package scripts have separate notice snapshots,
and the Windows desktop installer alone could not prove download budgets for other compression and metadata
forms. L-A2, L-A8, L-C11 and L-D6 now carry the full CLDR notice, include the existing exact Nix pin and
compare full same-commit installed trees and produced package files. EX3's extrapolation is 25.2 MB
including English, so the real added payload must come from the release comparison. **Disposition — corrected.**
[Unicode License v3](https://unicode.org/license.txt).

**L10N-R14 — Regional formats and trusted control characters.** The .NET probe accepted a synthetic
`xx-YY` culture. The documented precedence also skipped an explicit C locale. Arabic percent output
contained U+061C and a Hebrew negative-number pattern contained U+200E, even though neither string came
from a translation. L-A3 now uses predefined cultures and honors C at its precedence rank. It filters
`Bidi_Control` from trusted regional number/date output. L-B12, L-B14, L-C8 and L-C10 test the display
boundaries without weakening escaping. Fixed de-CH and invariant ungrouped decimal expectations are literal
fixtures. **Disposition — corrected.** [.NET predefined cultures](https://learn.microsoft.com/en-us/dotnet/api/system.globalization.cultureinfo.getcultureinfo?view=net-10.0#system-globalization-cultureinfo-getcultureinfo(system-string-system-boolean)), [Linux locale categories](https://man7.org/linux/man-pages/man3/setlocale.3.html).

**L10N-R15 — Welsh proof lacked required evidence.** The count-only capture could never produce the
required File-menu image. The baseline's `TabViewModel.StatusMarked` is empty with no selection, and a
Welsh `test` registration has no platform names. L-C12 now separates the six direct category assertions
from actual UI captures, adds the File-menu invocation and traces generated native and platform outputs
with explicit fixtures. Welsh remains data-only on its proof branch. **Disposition — corrected.** L-C12
retains the implementation dependencies in §7.2.

**L10N-R16 — CI totals and test equivalence.** The workflow and generated pipeline did not run the terminal
or application test projects. The original Stage B receipt treated a partitioned matrix as whole-solution
coverage. A substring exclusion could suppress a second test. The plan now distinguishes local full
solution results from matrix receipts, keeps pre-existing failures visible, and uses exact, evidenced
exceptions only under the existing owner decision. Combining L-D3's catalog-only parts saves one matrix
run without increasing the conversion-branch limit. The earlier table implied 19 merge requests and 36
runs. The default is now 18 and 35, plus one request and two runs per Reviewed language. There is no
measured conversion rate to establish a smaller safe Stage B grouping. **Disposition — corrected.**
[VSTest filter syntax](https://learn.microsoft.com/en-us/dotnet/core/testing/selective-unit-tests).

**L10N-R17 — Product removal and spending assumptions.** `docs/CAPABILITIES.md` documents the hook read by
`CommandTranslations.Load` and `AppServices`. An installation need not ship sample files for a user to supply
them. D-L65 and Q5 now name the removal and the profile-based compatibility alternative. Q6 makes the
drafting cost explicit. Recalculation from EX14 gives 413.77 million tokens and 839.7 agent-hours for
drafting. The second pass is an additional roughly 2,555 tokens per safety entry per language at pilot rates.
There is no controlled batch-size comparison to support a savings number or a factor-of-two confidence
interval. **Disposition — plan corrected, owner decisions open.**

## Minor finding

**L10N-R18 — Hint-row census.** The baseline has 267 `FitKeys(` matches, including the one declaration in
`LocalTerminalSession.Display.cs`. §2.3 now distinguishes the count from the earlier variant measures.
Conversion exits use regenerated part units and a zero ratchet result. **Disposition — corrected.**

## Implementer dry run

| Scenario | Trace and remaining condition |
|---|---|
| Stage A clean start | L-A6 supplies the reference. L-A1 owns the portable tool and data files. L-A2 defines the scratch accessor and resource proof, followed by L-A4 entry startup. Test language fixtures and PO support arrive in the packages that first use them. Product build evidence remains planned. |
| Stage B plural, split sentence, inserted phrase, exception, stored value and merge | `CONVERSION_RULES.md` §§3 and 8 leads to whole messages, deferred values, the record rules of §4.12 and declaration-bound accepted conversions. An ambiguous merge has an explicit proposal outcome. |
| L-B1 typed state and old keys | `Formatters.SizeCell` currently compares `DriveType` to “Not responding”. T-01 and the typed-replacement table give the new state and owning part. T-31, the key-display fixtures and `KeyChord.TryParse` cover compatibility and storage names. |
| Terminal hint row at 80 × 24 | L-B12 defines the widths, key segments and required items. L-C8 specifies Russian cell measurement, Hebrew base ordering and the one English notice for an unchecked terminal. The test matrix and real allow-list gate are separate. |
| German elevation and Hebrew administrator window | §4.7.1 defines the consumed slot at all three relevant stages. §§4.9–4.10 cover the validated ID, managed consent and early native refusal. A locale run has not qualified their real native presentation. |
| Main window in Hebrew | §4.5, `FORMATTING.md` §9 and `RIGHT_TO_LEFT.md` trace the list, mixed path, Hebrew units, key bar and dock geometry. The L-C4 scene design is available. L-C5 still depends on the layout implementation in §7.2. |
| Add Welsh | `TRANSLATION_GUIDE.md` §10 and L-C12 identify the count and menu outputs and the platform test inputs. The native no-code proof is planned and follows the package dependencies in §7.2. |
| Draft a batch and promote | The immutable batch, safety key and promotion sample now provide the input and comparison contracts. The release record still needs a reviewer and the applicable acceptance results. |

## Concerns resolved by the original design

- Embedded resources and the build-only, product-independent tool are a reasonable architecture. The accepted
  build fixes concern restore and invalidation. The English fallback, technical tokens and earlier versions'
  English fields remain useful compatibility boundaries.
- The code supports the sixteen fixed-direction `FormattedText` occurrences in eight files, the existing
  native launchers and the two error classifiers. The typed drive-state and binding-migration ordering still
  makes sense. The rewriter uses existing logical types before changing their presentation.
- The integer CLDR categories checked for this wave and Welsh, first-strong Hebrew number-unit phrases, and
  the reviewed fixed polkit variable tail are sound in their defined scopes. The independent edits address
  adjacent path components, trusted bidi marks and the gate's actual byte constraint.
- No competing FileCat desktop registration was found for Ctrl+Shift+M in the supported ReviewMarks contexts.
  The terminal does not bind that action. Its host can use the chord for Mark Mode. K-13 now records the
  physical punctuation limitation without treating an AltGr-generated character as a safe automatic remap.
  [Windows Terminal actions](https://learn.microsoft.com/windows/terminal/customize-settings/actions#toggle-mark-mode).
- The Mac seal result is consistent with Apple's documentation about removing localized resources. The actual
  producer signs nested code inside out and deep-verifies. The experiment's ad hoc deep signing stays
  labelled as experiment evidence. [Apple code signing technical note](https://developer.apple.com/library/archive/technotes/tn2206/_index.html).
- Flathub's policy distinguishes AI content in manifests from other disclosed generated material submitted
  for reviewer assessment. Disclosure and sampling alone do not assure acceptance. The repository's
  development Flatpak path is outside first-release publication. Other channel findings remain subject to
  rechecking at submission. [Flathub requirements](https://docs.flathub.org/docs/for-app-authors/requirements).

## Files, owner decisions and next step

The editing scope is the main plan and its eleven appendices under `docs/design/localization/`, with this new
report. The EX14 sample and the planning and review prompts were left in place. The governing and release
documents were read as source. Their proposed changes remain drafts inside the plan.

The limited follow-up traced the fixes through their calling package, normative appendix, test and ledger
references. It corrected the remaining seven-word count in L-B12, the typed path examples and segment contract,
the runtime precedence check for invariant mode, the review ledger's source fingerprint and the admission
wording. The package graph check found 43 Stage A–D packages in valid dependency order and verified the
18-request, 35-run default and the six-package blocked chain. The document check verified all 72 decision IDs,
370 dry-run answers, 43 A–D reading entries and 18 findings. All 13 edited or added documents pass UTF-8
without BOM and LF checks. The tracked diff against HEAD is empty, with the three temporarily touched paths
verified byte-for-byte. At that point L-C4's fixture design was the remaining blocker.

The subsequent L-C4 documentation follow-up wrote the coverage table and aligned the package checklist,
sweep, source reconciliation and native gate. The source census and table checks qualify the design inputs.
All product test runs and platform qualification remain open.

| Question | Recommended default and what it affects |
|---|---|
| Q1. Who can review each language? | Assume no reviewer is available until named. A qualifying language can ship as Preview. A named reviewer activates L-D4 and the per-kind platform review path. |
| Q2. May system default automatically choose Preview? | Keep the one-time opt-in. The alternative removes the offer and requires English safety text until review. |
| Q3. Should English also follow regional grouping? | Keep region-based formatting for English across the terminal, CAB and onscreen reports. The alternative preserves their previous invariant English numbers. |
| Q4. Is sampled review sufficient for Reviewed? | Keep full tier A and safety review plus validated B/C samples. A 100% alternative changes V-15, promotion and upkeep and increases the review from roughly 25,000 to 200,000 source words per language. |
| Q5. May the old command-label hook be removed? | Remove it with a release notice for users who provided their own files. If compatibility is required, apply the profile-only migration delta before L-A5 and L-B2. |
| Q6. What draft allocation can the owner commit? | Retain all eleven languages and all checks. Measure the first two L-D2 batches and use the measured effort and separate safety-pass rate for L-D3 staffing. |

Start with L-A6 from the reviewed revision and the bounded package reading list. Use the L-C4 coverage
specification after L-C3 lands. Stage C and D packages downstream of the layout work proceed according to §7.2.
